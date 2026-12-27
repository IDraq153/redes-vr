#!/usr/bin/env python3
"""
reset_lab.py - POST /reset de bridge_api.py: deja el laboratorio de fábrica SIN redeploy.

Qué deja como recién instalado:
  - running-config y startup-config de switches, routers y switches L3 (ios_state vacío)
  - IP de las PC, ajustes de srv1 y srv2, FRR/keepalived, nftables, rutas (se reinicia
    cada contenedor con docker stop/start y se borran sus archivos persistentes)
  - cables (veth y bridge_links.json)
  - energía: los de reserva apagados y el resto encendidos

Orden (importa):
  1. comprobar Docker y contenedores (si algo falta NO se toca nada)
  2. respaldo en ios_state_respaldos/reset-<fecha> (se conservan 5) y marca reset_en_curso.json
  3. "cortar la corriente" a switches/routers/servidores: console_server descarta sus sesiones
     en memoria, así no pueden volver a escribir la configuración vieja
  4. limpiar y parar todos los contenedores
  5. borrar ios_state y la lista de cables
  6. encender lo que viene encendido de fábrica
Si el proceso muere a mitad, al arrancar bridge_api.py ve la marca y repite el reinicio
(solo si la marca es reciente; si la repetición falla, restaura energía y cables y la borra).
No se reinicia mientras otra tarea del laboratorio lo tenga (candado o reposición pendiente).
"""
import fcntl
import json
import os
import re
import shutil
import threading
import time
from concurrent.futures import ThreadPoolExecutor

import energia

RESPALDO_RE = re.compile(r"^reset-\d{8}-\d{6}(-\d+)?$")
CONSERVAR = 5
HILOS = 8
CADUCA_MARCA = 3600      # s: pasado este tiempo, un reinicio cortado ya no se repite solo

# Archivos que un docker stop/start conserva y que un equipo de fábrica no tiene.
LIMPIAR = (
    "rm -rf /tmp/rvr /etc/redesvr; "
    "rm -f /tmp/.ios_router_boot /tmp/vty-*.pid /tmp/relay.pid /tmp/redesvr-dhcp.leases "
    "/tmp/keepalived.data /tmp/dnsmasq.leases /tmp/dhcp.leases /tmp/servidor-dnsmasq.conf "
    "/tmp/servidor.dns /tmp/servidor.dhcp /var/log/remote.log /var/run/keepalived.pid "
    "/var/run/vrrp.pid /etc/frr/frr.conf.sav /etc/frr/ospfd.conf; "
    # un 'write' hecho en vtysh: se vacía solo si tiene configuración de verdad
    "if grep -qsE '^(router|interface|ip route) ' /etc/frr/frr.conf; then : > /etc/frr/frr.conf; fi; "
    "for f in zebra staticd mgmtd; do if [ -f /etc/frr/$f.conf ]; then : > /etc/frr/$f.conf; fi; done"
)
# PC: sin /etc/pc-cmd.mode, pc-mac.sh vuelve a vaciar resolv.conf al arrancar
LIMPIAR_PC = "; rm -f /etc/pc-cmd.mode /etc/resolv.conf.dhcp; : > /etc/resolv.conf"


class Reinicio:
    def __init__(self, api):
        self.api = api                       # el módulo bridge_api en marcha
        self.guard = threading.Lock()
        self.thread = None
        self.active = False
        self.id = 0
        self.motivo = ""                     # por qué start() no lanzó
        self.candado = None
        self.state = self._nuevo("inactivo")

    # ---------- estado ----------
    def _nuevo(self, estado):
        return {"ok": True, "id": self.id, "estado": estado, "paso": "", "progreso": 0,
                "hecho": [], "fallos": [], "respaldo": "", "borrado": False}

    def status(self):
        with self.guard:
            return {**self.state, "hecho": list(self.state["hecho"]),
                    "fallos": list(self.state["fallos"])}

    def _paso(self, texto, progreso):
        with self.guard:
            self.state["paso"], self.state["progreso"] = texto, progreso
        print(f"[reinicio] {progreso:3d}% {texto}", flush=True)

    def _hecho(self, texto):
        with self.guard:
            self.state["hecho"].append(texto)

    def _fallo(self, texto):
        with self.guard:
            self.state["fallos"].append(texto)
        print(f"[reinicio] FALLO: {texto}", flush=True)

    # ---------- rutas ----------
    @property
    def base(self):
        return self.api.CONSOLE_STATE.parent

    @property
    def marca(self):
        return self.base / "reset_en_curso.json"

    # ---------- arranque ----------
    def start(self, resume=False):
        """True si se lanzó; False si no se puede (la razón queda en self.motivo)."""
        with self.guard:
            if self.active:
                self.motivo = "ya hay un reinicio en marcha"
                return False
            self.candado, self.motivo = self._tomar_candado()
            if self.candado is None:
                return False
            self.active = True
            self.id += 1
            self.state = self._nuevo("en_curso")
        self.thread = threading.Thread(target=self._run, args=(resume,), daemon=True)
        self.thread.start()
        return True

    def _tomar_candado(self):
        """El mismo candado que usa otra tarea del laboratorio, sin esperar. Devuelve (archivo, "") o (None, razón)."""
        raiz = self.base / "ios_state_respaldos"
        try:
            raiz.mkdir(exist_ok=True)
            f = open(raiz / ".trailer.lock", "a")
        except OSError as e:
            return None, f"no puedo abrir el candado del laboratorio: {e}"
        try:
            fcntl.flock(f, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except OSError:
            f.close()
            return None, "otra tarea del laboratorio lo está usando: espera a que termine"
        if (raiz / "REPOSICION_PENDIENTE").exists():
            f.close()
            return None, ("otra tarea del laboratorio lo dejó sin reponer: "
                          "complétala antes de reiniciar")
        return f, ""

    def caducar(self, razon):
        try:
            os.remove(self.marca)
        except OSError:
            return
        print(f"[reinicio] AVISO: se abandona el reinicio a medias ({razon}); no se repetirá solo. "
              "Si hace falta, pulsa REINICIAR TODO.", flush=True)

    def _cuando(self):
        """Momento en que empezó el reinicio que dejó la marca."""
        try:
            return float(json.loads(self.marca.read_text(encoding="utf-8"))["cuando"])
        except (OSError, ValueError, KeyError, TypeError):
            try:
                return self.marca.stat().st_mtime
            except OSError:
                return time.time()

    def pendiente(self):
        if not self.marca.exists():
            return False
        if time.time() - self._cuando() > CADUCA_MARCA:
            self.caducar("es antiguo")
            return False
        return True

    def al_arrancar(self):
        """Arranque de bridge_api: repite un reinicio cortado o restaura energía y cables."""
        if self.pendiente():
            if self.start(resume=True):
                print("[reinicio] había uno a medias: se repite", flush=True)
                return
            self.caducar(self.motivo)
        self._restaurar()

    def _restaurar(self):
        self.api.reconcile_power()           # p. ej. Docker reinició algo que estaba apagado
        self.api.restore_links()

    def _run(self, resume):
        try:
            self._reiniciar(resume)
        except BaseException as e:                   # nunca dejar el servicio bloqueado
            self._fallo(f"error inesperado: {e!r}")
        try:
            if resume and self.state["fallos"]:
                self.caducar("la repetición falló")
                self._restaurar()
        except Exception as e:
            self._fallo(f"no se pudo restaurar energía y cables: {e!r}")
        finally:
            with self.guard:
                ok = not self.state["fallos"]
                self.state.update(ok=ok, estado="listo" if ok else "error", progreso=100,
                                  paso="Listo" if ok else "Terminado con fallos")
                self.active = False
                self.candado.close()          # suelta el candado
                self.candado = None
            print(f"[reinicio] {'completo' if ok else 'con fallos'}", flush=True)

    # ---------- pasos ----------
    def _comprobar(self, nodos):
        api = self.api
        try:
            rc, out, err = api.run(["docker", "ps", "-a", "--filter",
                                    f"label=containerlab={api.LAB_NAME}", "--format", "{{.Names}}"])
        except Exception as e:
            self._fallo(f"Docker no responde: {e}")
            return False
        if rc != 0:
            self._fallo(f"Docker no responde: {err or out}")
            return False
        names = set(out.split())
        faltan = [n for n in nodos if api.container(n) not in names]
        if not nodos or faltan:
            self._fallo("el laboratorio no está desplegado (faltan: "
                        f"{' '.join(faltan) or 'todos'}); ejecuta arrancar.sh")
            return False
        return True

    def respaldar(self):
        """Copia ios_state, bridge_links.json y power_state.json. Devuelve la carpeta."""
        raiz = self.base / "ios_state_respaldos"
        raiz.mkdir(exist_ok=True)
        nombre = time.strftime("reset-%Y%m%d-%H%M%S")
        destino, i = raiz / nombre, 1
        while destino.exists():
            i += 1
            destino = raiz / f"{nombre}-{i}"
        destino.mkdir()
        estado = self.api.CONSOLE_STATE
        if estado.is_dir():
            shutil.copytree(estado, destino / "ios_state",
                            ignore=shutil.ignore_patterns("*.tmp"))
        for archivo in (self.api.STATE_FILE, energia.ruta_estado()):
            if archivo.exists():
                shutil.copy2(archivo, destino / archivo.name)
        viejos = sorted((p for p in raiz.iterdir() if p.is_dir() and RESPALDO_RE.match(p.name)),
                        key=lambda p: (p.name[:21], int(p.name[22:] or 1)))
        for p in viejos[:-CONSERVAR]:
            shutil.rmtree(p, ignore_errors=True)
        return destino

    def _paralelo(self, nodos, tarea, que):
        """Ejecuta tarea(nodo) en paralelo; devuelve los que salieron bien."""
        def uno(n):
            try:
                tarea(n)
                return n
            except Exception as e:
                self._fallo(f"{n}: no se pudo {que}: {getattr(e, 'message', e)}")
                return None
        with ThreadPoolExecutor(max_workers=HILOS) as pool:
            return [n for n in pool.map(uno, nodos) if n]

    def _docker(self, *args, timeout=30):
        rc, out, err = self.api.run(["docker", *args], timeout=timeout)
        if rc != 0:
            raise RuntimeError(f"docker {args[0]}: {err or out}")
        return out

    def _limpiar_y_parar(self, node):
        c = self.api.container(node)
        running = self._docker("inspect", "--format", "{{.State.Running}}", c) == "true"
        if not running:                      # un apagado también guarda archivos
            self._docker("start", c)
        guion = LIMPIAR + (LIMPIAR_PC if self.api.PC_RE.match(node) else "")
        try:
            self._docker("exec", c, "sh", "-c", guion)
        finally:
            self._docker("stop", "-t", "0", c)

    def _encender(self, node):
        api = self.api
        if energia.NODO_RE.match(node):
            api.power_on(node, False)        # start, limpieza del router, espera FRR y avisa
        else:
            self._docker("start", api.container(node))

    def _borrar_estado(self):
        """Vacía ios_state SIN borrar la carpeta (está montada en los switches)."""
        estado = self.api.CONSOLE_STATE
        estado.mkdir(exist_ok=True)
        n = 0
        for p in list(estado.iterdir()):
            try:
                if p.is_dir() and not p.is_symlink():
                    shutil.rmtree(p)
                else:
                    p.unlink()
                n += 1
            except FileNotFoundError:
                pass
            except OSError as e:
                self._fallo(f"no se pudo borrar ios_state/{p.name}: {e}")
        return n

    def _cortar(self, nodos):
        mudo = False
        for n in nodos:
            energia.guardar(n, False)        # sube "ciclo": toda sesión anterior queda inválida
            if self.api.notify_console(f"power {n} off") is False:
                mudo = True
        if mudo:
            self._fallo("console_server no confirmó el aviso: reinícialo (detener.sh y arrancar.sh)")

    def _fabrica_energia(self, nodos):
        for n in nodos:
            quiere = n not in energia.RESERVA
            if energia.encendido(n) != quiere:
                energia.guardar(n, quiere)

    def _vaciar_cables(self):
        api = self.api
        with api.lock:                       # espera a un POST /links en curso
            n = len(api.links)
            api.links.clear()
            api.save_links()
            api.sampler.invalidate()
        return n

    def _reiniciar(self, resume):
        api = self.api
        self._paso("Comprobando el laboratorio", 3)
        nodos = energia.nodos_topologia(api.LAB_FILE)
        if not self._comprobar(nodos):
            return
        equipos = [n for n in nodos if energia.NODO_RE.match(n)]

        anterior = ""
        if resume:
            try:
                anterior = json.loads(self.marca.read_text(encoding="utf-8"))["respaldo"]
            except (OSError, ValueError, KeyError, TypeError):
                pass
        if not anterior:                     # al reanudar ya hay respaldo del estado bueno
            self._paso("Guardando un respaldo", 8)
            try:
                anterior = str(self.respaldar())
            except (OSError, shutil.Error) as e:
                self._fallo(f"no se pudo hacer el respaldo (no se ha borrado nada): {e}")
                return
        with self.guard:
            self.state["respaldo"] = anterior
        cuando = self._cuando() if resume else time.time()
        self.marca.write_text(json.dumps({"respaldo": anterior, "cuando": cuando}), encoding="utf-8")
        self._hecho(f"respaldo en {anterior}")

        with api.lock:
            locks = [api.power_locks.setdefault(n, threading.Lock()) for n in equipos]
            locks += [api.pc_locks.setdefault(n, threading.Lock()) for n in nodos if api.PC_RE.match(n)]
        for lk in locks:                     # espera a encendidos / IP Configuration en curso
            lk.acquire()
        try:
            self._paso("Cerrando las consolas", 15)
            with self.guard:
                self.state["borrado"] = True     # desde aquí el laboratorio ya cambia
            cables = self._vaciar_cables()
            self._cortar(equipos)

            self._paso("Borrando lo que guardan los equipos", 25)
            parados = self._paralelo(nodos, self._limpiar_y_parar, "limpiar y parar")

            self._paso("Borrando configuraciones y cables", 55)
            n = self._borrar_estado()
            self._hecho(f"configuración de switches y routers borrada ({n} archivos)")
            cables = max(cables, self._vaciar_cables())
            self._hecho(f"cables quitados: {cables}")

            self._paso("Encendiendo los equipos", 65)
            encender = [n for n in nodos if n not in energia.RESERVA]
            listos = self._paralelo(encender, self._encender, "encender")
            self._fabrica_energia(equipos)
            pcs = sum(1 for n in listos if api.PC_RE.match(n) and n in parados)
            self._hecho(f"PC sin IP: {pcs}")
            self._hecho(f"equipos encendidos: {len(listos)}; de reserva apagados: "
                        f"{sum(1 for n in equipos if n in energia.RESERVA and n in parados)}")

            self._paso("Esperando el arranque", 90)
            time.sleep(energia.ARRANQUE)
        finally:
            self._fabrica_energia(equipos)
            for lk in locks:
                lk.release()
            with api.sampler.lock:
                api.sampler.reset()
        try:
            os.remove(self.marca)
        except OSError:
            pass
