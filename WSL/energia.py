#!/usr/bin/env python3
"""
energia.py - Encendido y apagado de los equipos (lo usan bridge_api.py, console_server.py
y arrancar.sh). Solo biblioteca estándar.

"Apagado" = contenedor detenido (docker stop -t 0): se libera su RAM y se pierde de verdad
el estado del kernel (puertos, VLAN, rutas, procesos). Al encender se hace docker start.

El estado deseado se guarda en power_state.json (junto a este archivo, o $POWER_STATE):
  {"lab": "redes-vr", "nodes": {"sw3": {"on": true, "ciclo": 1, "hasta": 1766000000.0}}}
  "ciclo" sube en cada apagado; "hasta" = fin del arranque (antes de eso: "booting").
Un nodo sin entrada está como de fábrica: encendido, salvo los de RESERVA.

Uso:  python3 energia.py faltan    nodos de la topología que faltan (hay que desplegar)
      python3 energia.py huerfanos borra contenedores del laboratorio que la topología no declara
      python3 energia.py aplicar   deja los contenedores como dice power_state.json
"""
import fcntl
import json
import os
import re
import subprocess
import sys
import time
from pathlib import Path

BASE = Path(__file__).resolve().parent
LAB = "redes-vr"
RESERVA = ("sw3", "sw4", "mls2", "r3", "r4", "srv2")       # de fábrica: apagados
NODO_RE = re.compile(r"^(?:sw|mls|r[a-z]?|srv)[0-9]{1,2}$")  # los que se pueden apagar
SWITCH_RE = re.compile(r"^(?:sw|mls)[0-9]{1,2}$")
ROUTER_RE = re.compile(r"^r[a-z]?[0-9]{1,2}$")
ARRANQUE = float(os.environ.get("REDESVR_BOOT", "4"))        # segundos de "booting"

# Restos en /tmp y /var/run que un docker stop/start conservaría y un equipo real no.
# (En los switches y servidores lo borran además sus guiones de arranque.)
LIMPIEZA_ROUTER = ("rm -rf /tmp/rvr; rm -f /tmp/.ios_router_boot /tmp/vty-*.pid /tmp/relay.pid "
                   "/tmp/redesvr-dhcp.leases /tmp/keepalived.data /var/run/keepalived.pid "
                   "/var/run/vrrp.pid")


def ruta_estado():
    return Path(os.environ.get("POWER_STATE") or BASE / "power_state.json")


def _leer():
    try:
        data = json.loads(ruta_estado().read_text(encoding="utf-8"))
        nodes = data["nodes"] if data.get("lab") == LAB else {}
        return {n: v for n, v in nodes.items() if isinstance(v, dict)}
    except (OSError, ValueError, KeyError, TypeError, AttributeError):
        return {}


def info(node):
    d = _leer().get(node, {})
    return {"on": bool(d.get("on", node not in RESERVA)), "ciclo": d.get("ciclo", 0),
            "hasta": d.get("hasta", 0)}


def encendido(node):
    """True si el equipo tiene corriente (encendido o arrancando)."""
    return info(node)["on"]


def estado(node):
    """"on" | "off" | "booting"."""
    d = info(node)
    if not d["on"]:
        return "off"
    return "booting" if time.time() < d["hasta"] else "on"


def guardar(node, on, arranque=0.0):
    """Cambia el estado deseado (atómico y con bloqueo entre procesos)."""
    path = ruta_estado()
    with open(str(path) + ".lock", "a") as lk:
        fcntl.flock(lk, fcntl.LOCK_EX)
        nodes = _leer()
        viejo = info(node)
        nodes[node] = {"on": bool(on), "ciclo": viejo["ciclo"] + (0 if on else 1),
                       "hasta": time.time() + arranque if on and arranque > 0 else 0}
        tmp = Path(str(path) + ".tmp")
        tmp.write_text(json.dumps({"lab": LAB, "nodes": nodes}, indent=1), encoding="utf-8")
        os.replace(str(tmp), str(path))


def es_frr(topo, node):
    """True si el nodo es 'kind: frr' (su FRR tarda en responder tras encender)."""
    bloque = re.search(r"(?m)^    %s:\s*\n((?:      .*\n|\s*\n)+)" % re.escape(node),
                       Path(topo).read_text(encoding="utf-8"))
    return bool(bloque and re.search(r"(?m)^      kind:\s*frr\b", bloque.group(1)))


def nodos_topologia(topo):
    """Nombres declarados en la sección 'nodes:' del .clab.yml, en su orden."""
    nodos, dentro = [], False
    for line in Path(topo).read_text(encoding="utf-8").splitlines():
        line = line.rstrip()
        if line == "  nodes:":
            dentro = True
        elif line == "  links:" or line.startswith("  links:"):
            break
        elif dentro:
            m = re.match(r"^    ([a-z0-9]+):(?:\s*\{.*\})?$", line)
            if m:
                nodos.append(m.group(1))
    return nodos


# ---------- configuración: al apagar se pierde lo no guardado ----------
def restablecer_config(node, state_dir):
    """running-config = startup-config (o fábrica) y regenera lo que lee el contenedor."""
    if not os.path.exists(os.path.join(str(state_dir), node + ".json")):
        return                                    # nunca se configuró
    if SWITCH_RE.match(node):
        from ios_sim.session import IOSSession
        s = IOSSession(node, store=str(state_dir))
        s.running = json.loads(json.dumps(s.startup)) if s.startup else s._factory()
        s.running["model"] = s.model
        s._save()                                 # .vlan / .l3 / .proto / .cdp
    elif ROUTER_RE.match(node):
        from ios_common.cdp import router_publish
        from ios_router import IOSRouterSession, InterfaceMap, LinuxRouterBackend
        from ios_router.state import default_config
        backend = LinuxRouterBackend(InterfaceMap(ports=4, cable_prefix="nic"))
        s = IOSRouterSession(node, store=str(state_dir), backend=backend, link_aware=False)
        s.running = (json.loads(json.dumps(s.startup)) if s.startup
                     else default_config(s.ports))
        s._save()
        router_publish(s)


# ---------- Docker ----------
def docker(args, timeout=30):
    """argv de docker SIN shell -> (rc, stdout, stderr)."""
    p = subprocess.run(["docker", *args], capture_output=True, text=True, timeout=timeout)
    return p.returncode, p.stdout.strip(), p.stderr.strip()


def contenedor(node):
    return f"clab-{LAB}-{node}"


def situacion(node, run=docker):
    """True = corriendo, False = detenido, None = no existe el contenedor."""
    rc, out, _ = run(["inspect", "--format", "{{.State.Running}}", contenedor(node)])
    return None if rc != 0 else out == "true"


def faltan(nodos, run=docker):
    """Los que obligan a desplegar: sin contenedor, o detenidos debiendo estar encendidos."""
    out = []
    for n in nodos:
        s = situacion(n, run)
        if s is None or (s is False and encendido(n)):
            out.append(n)
    return out


def quitar_huerfanos(nodos, run=docker):
    """Borra contenedores de ESTE laboratorio cuyo nodo ya no está en la topología."""
    if not nodos:
        return []                                  # topología ilegible: no se borra nada
    rc, out, _ = run(["ps", "-a", "--filter", f"label=containerlab={LAB}",
                      "--format", "{{.Names}}"])
    if rc != 0:
        return []
    prefijo = contenedor("")
    sobran = [c for c in out.split() if c.startswith(prefijo) and c[len(prefijo):] not in nodos]
    for c in sobran:
        run(["rm", "-f", c])
    return sobran


def aplicar(nodos, state_dir, run=docker):
    """Tras un deploy (o un reinicio de WSL): apaga/enciende según power_state.json."""
    errores = []
    for n in nodos:
        if not NODO_RE.match(n):
            continue
        quiere, corre = encendido(n), situacion(n, run)
        if corre is None:
            continue
        if not quiere and corre:
            rc, _, err = run(["stop", "-t", "0", contenedor(n)])
            if rc != 0:
                errores.append(f"{n}: {err}")
                continue
            restablecer_config(n, state_dir)
            print(f"  {n}: apagado")
        elif quiere and not corre:
            rc, _, err = run(["start", contenedor(n)])
            if rc != 0:
                errores.append(f"{n}: {err}")
    return errores


def main(argv):
    topo = BASE / "redes-vr.clab.yml"
    if argv == ["faltan"]:
        print(" ".join(faltan(nodos_topologia(topo))))
        return 0
    if argv == ["aplicar"]:
        errores = aplicar(nodos_topologia(topo), BASE / "ios_state")
        for e in errores:
            print(f"ERROR: {e}", file=sys.stderr)
        return 1 if errores else 0
    if argv == ["huerfanos"]:
        for c in quitar_huerfanos(nodos_topologia(topo)):
            print(f"  {c}: huérfano, borrado")
        return 0
    print(__doc__, file=sys.stderr)
    return 2


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
