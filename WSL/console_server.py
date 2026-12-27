#!/usr/bin/env python3
"""
console_server.py - Servidor de consola de REDES-VR (Fase 3; tamano 5.4; IOS 6.3; router 6.4; PC 6.5)

Protocolo (TCP crudo, sin Telnet), puerto 5001:
  1. El cliente envia UNA linea con el nodo y, opcionalmente, el tamano:
     "r1\n"  o  "pc1 80 24\n"  (columnas filas). Sin tamano: 100 x 30.
  2. Desde ahi es un terminal (teclas -> equipo, salida ANSI -> cliente).

Segun el nodo:
  - mls* -> igual que sw*, modelo Catalyst 3560 (capa 3).
  - sw*  -> consola Cisco IOS emulada (ios_sim.IOSSession). El servidor hace el
            eco y la edicion de linea como un switch real: Backspace, Ctrl+Z (= end),
            Ctrl+C, '?' inmediato sin Enter, flechas arriba/abajo = historial.
            La config se guarda en ~/redes-vr/ios_state/<sw>.json y se exporta a
            <sw>.vlan, que el switch (sw-vlan.sh) lee al conectar un cable.
            Los cambios se aplican en vivo con "docker exec ... bridge vlan ..."
  - r1, ra1 (r*) -> consola Cisco IOS de router emulada (ios_router.IOSRouterSession,
            hito 6.4), con la MISMA edicion de linea que los switches. Estado en
            ios_state/<r>.json. Cada puerto GiX/Y es un bridge persistente ethN dentro
            del contenedor (MAC fija); el cable llega como nicN y bridge_api.py lo agrega
            a ethN, asi la config (subinterfaces, IPs) no se pierde al sacar el cable.
            Contenedor nuevo (redeploy) = encendido: running-config = startup-config.
            vtysh queda solo para depurar / OSPF (Fase 7):
                sudo docker exec -it clab-redes-vr-r1 vtysh
  - pc*  -> Command Prompt estilo PT (pc_cmd.PCSession, hito 6.5): prompt C:\\>,
            eco/edicion propios, Ctrl+C corta "ping -t"/"tracert", "exit" cierra.
            Depurar con el sh de antes: CONSOLE_PC_SHELL=1 sudo -E python3 console_server.py
  - srv*  -> sh en un PTY (servicios S1: srv1 = dnsmasq + httpd; ver /tmp/srv.log)
  - otros -> sh en un PTY

Paginacion (switches y routers): si el cliente envia sus filas, la salida larga se
detiene en " --More-- " (espacio = pagina, Enter = linea, otra tecla = salir).
'terminal length N' la cambia y 'terminal length 0' la quita. Sin tamano (ios_send.py,
scripts) no se pagina.

Equipo apagado (energia.py): la conexion se acepta y no responde nada; si ya estaba
abierta se queda muda. Al encenderlo, esa misma conexion muestra el arranque.

Canal de avisos (hito 6.3), 127.0.0.1:5002, una linea por aviso:
  "power sw3 on|off\n"       -> responde "ok\n"
  "link sw2 eth3 up|down\n"  -> responde "ok\n"   (lo envia bridge_api.py)
  "link ra1 eth1 up|down\n"  -> idem para routers (ethN = puerto logico GiX/Y)
  Actualiza el estado del puerto en ios_sim y muestra %LINK-3-UPDOWN y
  %LINEPROTO-5-UPDOWN en las consolas abiertas de ese switch.

Ejecutar:  sudo python3 ~/redes-vr/console_server.py
"""
import asyncio
import fcntl
import hashlib
import os
import pty
import re
import signal
import struct
import sys
import termios
from pathlib import Path

BASE = Path(__file__).resolve().parent
sys.path.insert(0, str(BASE))                          # para importar ios_sim/
from ios_common import netsvc                                         # noqa: E402
from ios_common.vty import SessionView                                # noqa: E402
import kernel_check                                                   # noqa: E402
import energia                                                        # noqa: E402
from ios_common.executors import DockerExecExecutor, format_command   # noqa: E402
from ios_common.pager import Pager, MORE, ERASE                        # noqa: E402
from ios_common.store import clone                                    # noqa: E402
from ios_sim.interfaces import PORTS, dev_to_port, port_to_dev        # noqa: E402
from ios_sim import console_glue, psec_lock                                    # noqa: E402
from ios_sim.session import IOSSession                                # noqa: E402
from ios_router import IOSRouterSession, LinuxRouterBackend, InterfaceMap   # noqa: E402
from ios_router.state import default_config as router_default_config       # noqa: E402
from pc_cmd import PCSession                                               # noqa: E402
from pc_cmd import DockerExecExecutor as PCDockerExec                      # noqa: E402

HOST = os.environ.get("CONSOLE_HOST", "127.0.0.1")  # solo local, a proposito
PORT = int(os.environ.get("CONSOLE_PORT", "5001"))
CTRL_PORT = int(os.environ.get("CONSOLE_CTRL_PORT", "5002"))
DOCKER = os.environ.get("CONSOLE_DOCKER", "docker")  # se cambia solo en pruebas
LAB = "redes-vr"
STATE_DIR = BASE / "ios_state"                       # NO usar "~": con sudo seria /root
ROWS, COLS = 30, 100                                 # tamano por defecto
MIN_COLS, MAX_COLS = 20, 200                         # limites del tamano pedido (hito 5.4)
MIN_ROWS, MAX_ROWS = 5, 80
NODE_RE = re.compile(r"[a-z0-9][a-z0-9_-]{0,31}")    # nombre de nodo valido
SWITCH_RE = re.compile(r"(?:sw|mls)[0-9]{1,2}")      # switches con consola IOS (ios_sim)
ROUTER_RE = re.compile(r"r[a-z]?[0-9]{1,2}")         # routers con consola IOS (ios_router): r1, ra1
ROUTER_PORTS = 4                                     # Gi0/0..Gi0/3 = P01..P04 de Router_1U
BOOT_MARK = "/tmp/.ios_router_boot"                  # no existe = contenedor recien creado
NODE_CMD = {}                                        # nodos sin emulador usan "sh"
CPR_QUERY = b"\x1b[6n"       # el shell pregunta: "donde esta el cursor?"
CPR_REPLY = b"\x1b[1;1R"     # respuesta fija (fila 1, columna 1)
HISTORY = 20                 # como "terminal history size" de IOS (por defecto 10..20)
TERM_LENGTH_RE = re.compile(r"^\s*ter\w*\s+(?:(no)\s+len\w*|len\w*\s+(\d{1,3}))\s*$", re.I)


def container(node):
    return f"clab-{LAB}-{node}"


PSEC_NAMES = {"nft": "nftables bridge", "lock": "puerto de bridge bloqueado (bridge link locked/mab)",
              "none": "NINGUNO (ni nftables bridge ni bridge locked): solo configuración"}
KERNEL_MISSING = set()                               # lo rellena main() (kernel_check)


def set_winsize(fd, rows, cols):
    fcntl.ioctl(fd, termios.TIOCSWINSZ, struct.pack("HHHH", rows, cols, 0, 0))


def crlf(text):
    """Salida de ios_sim ('\\n') -> terminal ('\\r\\n'), sin saltos finales."""
    return text.rstrip("\n").replace("\r\n", "\n").replace("\n", "\r\n")


# =========================================================================
#  Switch emulado: una IOSSession por switch, viva mientras corre el servidor
#  (el switch "sigue encendido" entre conexiones de consola).
# =========================================================================
class IOSDevice:
    """Equipo con consola IOS emulada: una sesion viva mientras corre el servidor
    (el equipo "sigue encendido" entre conexiones de consola)."""

    def __init__(self, node, session):
        self.node = node
        self.executor = DockerExecExecutor(container(node), docker=DOCKER)
        self.session = session
        self.lock = asyncio.Lock()          # una orden a la vez sobre la sesion
        self.consoles = set()               # IOSConsole abiertas (para %LINK)
        self.ready = False
        self.vty_sent = None                # puertos 22/23 que se pidieron al equipo
        self.ciclo = energia.info(node)["ciclo"]   # cambia al apagar: sesion nueva
        self.dead = False                   # se apago: esta sesion ya no guarda ni escribe

    async def docker(self, cmd, timeout=None):
        """Ejecuta un argv en el equipo; devuelve (rc, stdout, stderr). Nunca lanza."""
        try:
            return (await self.executor.run_async([cmd], timeout=timeout))[0]
        except (OSError, asyncio.TimeoutError) as e:
            return (1, "", str(e))

    def ignore_failure(self, cmd):
        return False

    async def apply_pending(self):
        """drain_commands() -> docker exec en el equipo (cambios IOS en vivo)."""
        await self.apply_commands()
        await self.sync_vty()
        await self.flush_syslog()

    async def sync_vty(self, force=False):
        """Escuchas telnet/ssh del equipo según la running-config."""
        running = self.session.running
        ports = netsvc.vty_ports(running, running.get("rsa_bits") or running.get("ssh_bits"))
        if force or ports != self.vty_sent:
            rc, _, _ = await self.docker(netsvc.listener_argv(self.node, ports))
            self.vty_sent = ports if rc == 0 else None

    async def flush_syslog(self):
        """'logging host': manda por UDP 514, desde el equipo, lo registrado desde la última vez."""
        msgs, self.session.outbox = self.session.outbox, []
        if msgs:
            for host in self.session.running.get("logging_hosts") or []:
                await self.docker(netsvc.syslog_argv(host, msgs[-30:]))

    def has_ip(self):
        cfg = self.session.running
        return any(i.get("ip") for group in ("interfaces", "svis") for i in cfg.get(group, {}).values())

    async def apply_commands(self):
        """-> [(cmd, error)] de los que fallaron."""
        failed = []
        cmds = self.session.drain_commands()
        if not cmds:
            return failed
        try:
            results = await self.executor.run_async(cmds)
        except (OSError, asyncio.TimeoutError) as e:
            print(f"[{self.node}] no se pudo aplicar: {e!r}", flush=True)
            return [(cmds[0], repr(e))]
        for cmd, (rc, _out, err) in zip(cmds, results):
            if rc != 0 and not self.ignore_failure(cmd):
                print(f"[{self.node}] fallo ({rc}): {format_command(cmd)}: {err.strip()}", flush=True)
                failed.append((cmd, err.strip()))
        return failed

    async def notify_all(self, msg):
        if msg:
            for con in list(self.consoles):
                await con.notify(msg)

    async def before_command(self, line):
        """Antes de ejecutar una linea (bajo el lock). Devuelve avisos a mostrar."""
        return ""

    async def after_command(self, console):
        """Despues de ejecutar una linea (bajo el lock): trabajos asincronos (ping)."""
        return ""


class SwitchDevice(IOSDevice):
    def __init__(self, node):
        super().__init__(node, IOSSession(node, store=str(STATE_DIR)))   # exporta <node>.vlan
        self.session.ask_save_on_reload = True
        self.psec_known, self.psec_errors = False, set()

    def ignore_failure(self, cmd):
        return "vlan_filtering" in cmd or cmd[:3] == ["bridge", "fdb", "del"]

    async def psec_sync(self):
        """Port security (con el lock tomado). -> mensajes de consola."""
        if not self.psec_known:
            rc, out, err = await self.docker(psec_lock.detect_argv())
            mode = self.session.psec_detect_apply(out) if rc == 0 else None
            if mode is None:
                return ""                               # contenedor apagado: se reintenta
            self.psec_known = True
            print(f"[{self.node}] port-security: backend {PSEC_NAMES[mode]}", flush=True)
        argv = self.session.psec_poll_argv()
        if argv is None:
            return ""
        rc, out, err = await self.docker(argv)
        if rc != 0:
            return self.psec_warn(f"no pude leer el estado: {err.strip()}")
        msg = self.session.psec_poll_apply(out)
        for cmd, why in await self.apply_commands():
            if not self.ignore_failure(cmd):
                warn = self.psec_warn(f"falló '{format_command(cmd)}': {why}")
                msg = "\n".join(m for m in (msg, warn) if m)
        return msg

    def psec_warn(self, text):
        """Cada error distinto se avisa una sola vez."""
        if text in self.psec_errors:
            return ""
        self.psec_errors.add(text)
        print(f"[{self.node}] port-security: {text}", flush=True)
        return f"% AVISO (REDES-VR): port-security: {text}"

    async def on_console_open(self):
        return await self.sync_links()

    async def before_command(self, line):
        return await console_glue.before_command(self, line)   # show: datos reales del switch

    async def after_command(self, console):
        return await console_glue.after_command(self, console)  # ping, traceroute, ntp

    async def prepare_vty(self):
        await self.sync_vty(force=True)


    async def sync_links(self):
        """Lee los puertos con cable (ethN en br0) y actualiza ios_sim.

        Presencia = la ethN esta en br0 (no LOWER_UP): un puerto en shutdown
        con cable sigue "presente" para poder aplicarle luego 'no shutdown'.
        Devuelve los mensajes %LINK de los puertos que cambiaron.
        """
        rc, out, err = await self.docker(self.session.backend.links_command())
        if rc != 0:
            return None                                   # contenedor apagado
        present = set(self.session.backend.parse_links(out))
        msgs = [self.session.set_link(p, p in present) for p in PORTS]
        # La config de un puerto recien conectado la aplica sw-vlan.sh desde
        # <node>.vlan (misma fuente); se descartan los comandos de set_link.
        self.session.drain_commands()
        if not self.ready:
            # Primera vez: reaplicar desde el archivo exportado por si estaba
            # desactualizado al conectar los cables (p. ej. servidor apagado).
            for p in present:
                await self.docker(["sh", "/sw-vlan.sh", "apply", port_to_dev(p), self.node])
            self.ready = True
            return ""                                     # sin mensajes al "encender"
        return "\n".join(m for m in msgs if m)

    async def link_event(self, dev, up):
        """Aviso de bridge_api.py: cable conectado/desconectado en ethN."""
        port = dev_to_port(dev)
        if port is None:
            return "ERR puerto fuera de Fa0/1-24, Gi0/1-2"
        async with self.lock:
            if self.dead:
                return "ERR apagado"
            msg = self.session.set_link(port, up)
            self.session.drain_commands()                 # lo aplica sw-vlan.sh
            more = await self.psec_sync()                 # bloquear cuanto antes
            if more:
                self.session._log(more)
                msg = "\n".join(m for m in (msg, more) if m)
            await self.flush_syslog()
        await self.notify_all(msg)
        return "ok"


# =========================================================================
#  Router emulado (hito 6.4): ios_router con puertos persistentes
# =========================================================================
NIC_RE = re.compile(r"^\d+:\s+nic(\d+)(?:@\S+)?:\s+<([^>]*)>(.*)$")


def router_mac(node, n):
    """MAC fija por puerto (02:00:01:hh:hh:NN): no cambia al reconectar el cable."""
    h = hashlib.md5(node.encode()).digest()
    return "02:00:01:%02x:%02x:%02x" % (h[0], h[1], n)


def is_show(line):
    t = line.lower().split()
    if t[:1] == ["do"]:
        t = t[1:]
    return bool(t) and len(t[0]) >= 2 and "show".startswith(t[0])


class RouterDevice(IOSDevice):
    """Router: cada GiX/Y es un bridge ethN persistente; el cable (nicN) se le agrega.

    Por que asi (patron de pc-mac.sh, 5.2) y no reaplicar en set_link: ethN y sus
    subinterfaces ethN.S existen siempre, asi IPs y dot1Q sobreviven a sacar y meter
    el cable sin que nadie reaplique nada, y no hay demonio dentro del contenedor
    (r1 es la imagen de FRR, cuyo cmd no se puede cambiar). La sesion usa
    link_aware=False (aplica siempre) y el estado del cable = existe nicN en ethN.
    """

    def __init__(self, node):
        # cable_prefix: 'shutdown' baja también nicN (el equipo de enfrente pierde el enlace)
        backend = LinuxRouterBackend(InterfaceMap(ports=ROUTER_PORTS, cable_prefix="nic"))
        super().__init__(node, IOSRouterSession(node, store=str(STATE_DIR), backend=backend,
                                                link_aware=False))
        self.ifmap = backend.ifmap

    def ignore_failure(self, cmd):
        # 'ip route del ...' / 'ip link del ...' de algo que ya no existe: normal.
        # 'nicN' sin cable tampoco existe: 'shutdown' se aplica al enchufarlo.
        return ("del" in cmd[:3] or cmd[:2] == ["sysctl", "-w"]
                or (cmd[:4] == ["ip", "link", "set", "dev"] and cmd[4].startswith("nic")))

    def port_commands(self):
        """Crea (si falta) el bridge ethN de cada puerto y le pone su MAC fija."""
        cmds = []
        for i, p in enumerate(self.session.ports, start=1):
            dev = self.ifmap.dev(p)
            cmds.append(["sh", "-c", f"[ -e /sys/class/net/{dev}/bridge ] || "
                                     f"{{ ip link del {dev} 2>/dev/null; ip link add {dev} type bridge; }}"])
            cmds.append(["ip", "link", "set", "dev", dev, "address", router_mac(self.node, i)])
        return cmds

    def power_on(self):
        """Contenedor nuevo = router recien encendido: running-config = startup-config."""
        s = self.session
        s.running = clone(s.startup) if s.startup else router_default_config(s.ports)
        s.mode, s.ctx_iface, s.ctx_pid, s.ctx_lines = "user", None, None, []
        s._save()

    async def ensure_booted(self):
        """Deja el contenedor igual que la running-config. False si esta apagado."""
        rc, _, _ = await self.docker(["true"])
        if rc != 0:
            return False
        rc, _, _ = await self.docker(["test", "-e", BOOT_MARK])
        fresh = rc != 0
        if fresh or not self.ready:
            if fresh:
                self.power_on()
                self.vty_sent = None
                print(f"[{self.node}] contenedor nuevo: arranca con la startup-config", flush=True)
            for cmd in self.port_commands():
                await self.docker(cmd)
            self.session.bootstrap()          # ip_forward + config de todos los puertos + rutas
            await self.apply_pending()
            await self.docker(["touch", BOOT_MARK])
            self.ready = True
            await self.sync_links(quiet=True)
        return True

    async def sync_links(self, quiet=False):
        """Cables presentes = nicN dentro del contenedor (se agregan a ethN si hace falta)."""
        rc, out, _ = await self.docker(["ip", "-o", "link", "show"])
        if rc != 0:
            return None
        present = set()
        for line in out.splitlines():
            m = NIC_RE.match(line)
            if not m:
                continue
            n = int(m.group(1))
            port = self.ifmap.port_of_dev(f"eth{n}")
            if port is None:
                continue
            present.add(port)
            shut = self.session.running["interfaces"][port]["shutdown"]
            if f"master eth{n}" not in m.group(3):         # cable sin agregar al bridge
                await self.docker(["ip", "link", "set", "dev", f"nic{n}", "master", f"eth{n}"])
                await self.docker(["ip", "link", "set", "dev", f"nic{n}", "down" if shut else "up"])
            elif shut and "UP" in m.group(2).split(","):    # alguien lo subió: sigue en shutdown
                await self.docker(["ip", "link", "set", "dev", f"nic{n}", "down"])
        msgs = [self.session.set_link(p, p in present) for p in self.session.ports]
        await self.apply_pending()
        return "" if quiet else "\n".join(m for m in msgs if m)

    async def on_console_open(self):
        async with self.lock:
            if not await self.ensure_booted():
                return None
            return await self.sync_links()

    async def prepare_vty(self):
        if await self.ensure_booted():
            await self.sync_vty(force=True)

    async def before_command(self, line):
        if is_show(line):
            return await self.sync_links() or ""   # 'show ip int brief' con el cable real
        return ""

    async def after_command(self, console):
        """ping / traceroute (hito 6.4): corre en el contenedor y vuelve con formato IOS."""
        job = console.s.take_job()
        if job is None:
            return ""
        await console.writer.drain()                # la cabecera ("Sending 5, ...") ya se ve
        rc, out, err = await self.docker(job["argv"], timeout=job["timeout"])
        return job["format"](out + "\n" + err)

    async def link_event(self, dev, up):
        """Aviso de bridge_api.py: cable conectado/desconectado en ethN (puerto GiX/Y)."""
        port = self.ifmap.port_of_dev(dev)
        if port is None:
            return f"ERR puerto fuera de Gi0/0-Gi0/{ROUTER_PORTS - 1}"
        async with self.lock:
            if not await self.ensure_booted():
                return "ERR router apagado"
            msg = await self.sync_links()
        await self.notify_all(msg)
        return "ok"


DEVICES = {}


def retire_device(node):
    """Apagado: la sesion en memoria se descarta (no vuelve a guardar la running-config)."""
    dev = DEVICES.pop(node, None)
    if dev:
        dev.dead = True
        dev.session.store = None
        dev.consoles.clear()


def get_device(node):
    if node in DEVICES and DEVICES[node].ciclo != energia.info(node)["ciclo"]:
        retire_device(node)
    if node not in DEVICES:
        DEVICES[node] = RouterDevice(node) if ROUTER_RE.fullmatch(node) else SwitchDevice(node)
    return DEVICES[node]


# =========================================================================
#  Consola IOS: eco y edicion de linea propios (como la linea con0 de un 2960)
# =========================================================================
class IOSConsole:
    def __init__(self, device, writer, rows=0):
        self.dev = device
        self.s = device.session
        self.writer = writer
        self.buf = ""
        self.history = []
        self.hist_pos = 0
        self.waiting_return = True        # "Press RETURN to get started!"
        self.esc = b""                    # secuencia ESC a medio llegar
        self.last_cr = False              # para tratar "\r\n" como un solo Enter
        self.rows = rows                  # filas del cliente (0 = no paginar)
        self.length = None                # 'terminal length' de sesiones sin ese atributo
        self.pager = None                 # salida pendiente tras " --More-- "
        self.pager_done = ""              # lo que se escribe al terminar de paginar
        self.eat = 0                      # resto de una secuencia ESC que corto el --More--
        self.top = True                   # False en una sesion vty (telnet/ssh entrante)
        self.remote = None                # VtyConsole abierta con telnet/ssh desde aqui
        self.suspended = None             # la misma, tras Ctrl+Shift+6 x
        self.esc6 = False
        self.abort = None                 # Event mientras corre ping/traceroute

    # --- paginacion (generica para cualquier sesion IOS) ---------------------------
    def page_length(self):
        value = getattr(self.s, "terminal_length", None)
        if value is None:
            value = self.length
        return self.rows if value is None else value

    def note_terminal_length(self, line, result):
        m = TERM_LENGTH_RE.match(line)
        if m and "%" not in result:
            self.length = None if m.group(1) else int(m.group(2))

    def show(self, text, done):
        """Escribe `text` por paginas; `done` va al final (prompt)."""
        pager = Pager(text, self.page_length())
        first, more = pager.first()
        if more:
            self.out(first.replace("\n", "\r\n") + "\r\n" + MORE)
            self.pager, self.pager_done = pager, done
        else:
            self.out(crlf(text) + "\r\n" + done)

    def pager_key(self, ch):
        if ch == "\x1b":
            self.eat = 2
        chunk, more = self.pager.key(ch)
        self.out(ERASE)
        if ch in " \r\n":
            self.out(chunk.replace("\n", "\r\n") + "\r\n")
        if more:
            self.out(MORE)
        else:
            self.pager = None
            self.out(self.pager_done)

    def out(self, text):
        self.writer.write(text.encode("utf-8", "replace"))

    def redraw(self):
        """Reescribe prompt + linea actual (tras un mensaje o el historial)."""
        self.out("\r\x1b[K" + self.s.prompt + ("" if self.s.hide_input else self.buf))

    async def notify(self, msg):
        """Mensaje asincrono (%LINK...), con la linea reimpresa debajo."""
        self.out("\r\x1b[K" + crlf(msg) + "\r\n")
        if self.remote:
            self.remote.redraw()
        elif self.pager:
            self.out(MORE)
        elif not self.waiting_return:
            self.redraw()
        await self.writer.drain()

    async def start(self):
        msg = await self.dev.on_console_open()
        if msg is None:
            self.out(f"\r\n% {self.dev.node} no responde (laboratorio apagado?)\r\n")
        elif msg:
            self.out(crlf(msg) + "\r\n")
        if hasattr(self.s, "terminal_length"):
            self.s.terminal_length = None          # cada sesion de consola empieza de cero
        # Nueva conexion de consola: empieza en modo usuario, como un switch real
        self.s.mode, self.s.closed, self.s._pending = "user", False, None
        self.out("\r\n" + self.s.hostname + " con0 is now available\r\n\r\n"
                 "Press RETURN to get started!\r\n")

    async def feed(self, data):
        for ch in data.decode("utf-8", "ignore"):
            await self.key(ch)
        await self.writer.drain()

    def interrupt(self):
        """Ctrl+Shift+6 (0x1E): aborta el ping/traceroute en curso. True si había uno."""
        if self.remote:
            return self.remote.interrupt()
        if self.abort is None or self.abort.is_set():
            return False
        self.abort.set()
        return True

    async def run_job(self):
        """after_command cancelable."""
        self.abort = asyncio.Event()
        job = asyncio.ensure_future(self.dev.after_command(self))
        stop = asyncio.ensure_future(self.abort.wait())
        try:
            await asyncio.wait({job, stop}, return_when=asyncio.FIRST_COMPLETED)
            if job.done():
                return job.result()
            self.out("\r\n")
            return ""
        finally:
            self.abort = None
            for task in (job, stop):
                if not task.done():
                    task.cancel()
                    try:
                        await task
                    except asyncio.CancelledError:
                        pass

    async def remote_key(self, ch):
        """Las teclas van a la sesion remota; Ctrl+Shift+6 x la suspende (solo en la consola)."""
        if self.top:
            if self.esc6:
                self.esc6 = False
                if ch in "xX":
                    self.suspended, self.remote = self.remote, None
                    self.out("\r\n" + self.s.prompt)
                    return
                await self.remote.key("\x1e")
            if ch == "\x1e":
                self.esc6 = True
                return
        self.last_cr = ch == "\r"
        await self.remote.key(ch)
        if self.remote and self.remote.ended:
            self.end_remote()

    def end_remote(self):
        con, self.remote = self.remote, None
        con.close()
        self.out("\r\n[Connection to %s closed by foreign host]\r\n%s" % (con.host, self.s.prompt))

    async def open_from_here(self, req):
        async def run(argv):
            rc, out, err = await self.dev.docker(argv, timeout=12)
            return rc, out + "\n" + err
        con = await open_remote(req, run, self.writer, self.rows, reachable=self.dev.has_ip())
        if con is None:
            self.out("\r\n" + self.s.prompt)
        elif con.ended:
            self.remote = con
            self.end_remote()
        else:
            self.remote = con

    def close_remotes(self):
        for con in (self.remote, self.suspended):
            if con:
                con.close()
        self.remote = self.suspended = None

    async def key(self, ch):
        if self.remote:
            await self.remote_key(ch)
            return
        if self.eat:
            self.eat -= 1
            return
        if self.pager:
            cr, self.last_cr = self.last_cr, ch == "\r"
            if not (ch == "\n" and cr):
                self.pager_key(ch)
            return
        # --- secuencias ESC (flechas): arriba/abajo = historial, resto se ignora
        if self.esc or ch == "\x1b":
            self.esc += ch.encode()
            if len(self.esc) >= 3 or (len(self.esc) == 2 and ch not in "[O"):
                seq, self.esc = self.esc, b""
                if seq in (b"\x1b[A", b"\x1bOA"):
                    self.history_move(-1)
                elif seq in (b"\x1b[B", b"\x1bOB"):
                    self.history_move(+1)
            return
        cr = self.last_cr
        self.last_cr = ch == "\r"
        if ch == "\n" and cr:
            return                                   # "\r\n" = un solo Enter
        if self.waiting_return:
            if ch in "\r\n":
                self.waiting_return = False
                async with self.dev.lock:
                    text = self.s.console_start()        # banner MOTD + login de 'line con 0' (6.3b)
                self.out("\r\n" + (crlf(text) + "\r\n" if text else "") + self.s.prompt)
            return

        if ch in "\r\n":
            await self.enter()
        elif ch in ("\x7f", "\b"):                   # Backspace
            if self.buf:
                self.buf = self.buf[:-1]
                if not self.s.hide_input:
                    self.out("\b \b")
        elif ch == "\x1a":                           # Ctrl+Z = end
            await self.control("^Z", end=True)
        elif ch == "\x03":                           # Ctrl+C = abortar (en config, como end)
            await self.control("^C", end=self.s.mode != "user" and self.s.mode != "priv")
        elif ch == "\x15":                           # Ctrl+U = borrar la linea
            self.buf = ""
            self.redraw()
        elif ch == "\x10":                           # Ctrl+P = anterior (historial)
            self.history_move(-1)
        elif ch == "\x0e":                           # Ctrl+N = siguiente
            self.history_move(+1)
        elif ch == "?" and self.s._pending is None:  # ayuda inmediata, sin Enter
            self.out("?\r\n")
            async with self.dev.lock:
                help_text = self.s.execute(self.buf + "?")
            self.buf = self.s.pending_input          # IOS reescribe lo tecleado
            if help_text.strip():
                self.show(help_text.rstrip("\n"), self.s.prompt + self.buf)
            else:
                self.out("\r\n" + self.s.prompt + self.buf)
        elif ch == "\t":
            self.out("\x07")                         # autocompletar: pendiente (bip)
        elif ch >= " " and ch != "\x7f":
            self.buf += ch
            if not self.s.hide_input:                # contraseñas: sin eco, como IOS
                self.out(ch)                         # eco

    def history_move(self, step):
        if not self.history or self.waiting_return:
            return
        self.hist_pos = max(0, min(len(self.history), self.hist_pos + step))
        self.buf = self.history[self.hist_pos] if self.hist_pos < len(self.history) else ""
        self.redraw()

    async def control(self, shown, end):
        self.out(shown + "\r\n")
        self.buf = ""
        result = ""
        if end and self.s._pending is None:
            async with self.dev.lock:
                result = self.s.execute("end")       # %SYS-5-CONFIG_I, como IOS
                await self.dev.apply_pending()
        self.s._pending = None
        if result:
            self.out(crlf(result) + "\r\n")
        self.out(self.s.prompt)

    async def enter(self):
        line, self.buf = self.buf, ""
        self.out("\r\n")
        if self.suspended and self.s._pending is None and self.s.mode in ("user", "priv"):
            word = line.strip().lower()
            if not word:                             # Enter vacio = volver a la sesion (IOS)
                self.remote, self.suspended = self.suspended, None
                self.out("[Resuming connection 1 to %s ... ]\r\n" % self.remote.host)
                self.remote.redraw()
                return
            if word.startswith("disc"):
                self.out("Closing connection to %s\r\n%s" % (self.suspended.host, self.s.prompt))
                self.suspended.close()
                self.suspended = None
                return
        if line.strip() and self.s._pending is None:   # (las respuestas a preguntas/claves no van al historial)
            if not self.history or self.history[-1] != line:
                self.history = (self.history + [line])[-HISTORY:]
            self.hist_pos = len(self.history)
        async with self.dev.lock:
            pre = await self.dev.before_command(line)   # switch: bridge fdb; router: cables
            if pre:
                self.out(crlf(pre) + "\r\n")
            result = self.s.execute(line)
            await self.dev.apply_pending()           # cambios -> bridge vlan / iproute2 en vivo
            self.note_terminal_length(line, result or "")
            job = getattr(self.s, "_job", None)
            remote = None
            if job and job.get("kind") == "remote":     # telnet / ssh: fuera del lock
                remote, self.s._job, job = job, None, None
            paged = bool(result) and not job
            if result and not paged:
                self.out(crlf(result) + "\r\n")
            post = await self.run_job()                  # ping / traceroute (abortable)
        warn = kernel_check.warnings_for(line, KERNEL_MISSING) if self.s.mode.startswith(("config", "dhcp")) else []
        if remote:
            await self.open_from_here(remote)
            return
        tail = "".join(w + "\r\n" for w in warn) + ((crlf(post) + "\r\n") if post else "")
        if not self.top and (self.s.closed or "Press RETURN to get started" in (result or "")):
            self.ended = True                        # exit / reload / claves malas: corta la vty
            if result and paged and "Press RETURN" not in result:
                self.out(crlf(result) + "\r\n")
            return
        if self.s.closed:                            # exit/logout en modo usuario
            self.s.closed = False
            self.waiting_return = True
            tail += "\r\n"
        else:
            tail += self.s.prompt
        if paged:
            self.show(result, tail)
        else:
            self.out(tail)


class VtyConsole(IOSConsole):
    """Sesion entrante por telnet/ssh: mismo equipo, modo y prompt propios."""

    def __init__(self, device, writer, rows, slot, host):
        super().__init__(device, writer, rows)
        self.s = SessionView(device.session, slot)
        self.slot, self.host = slot, host
        self.top, self.waiting_return, self.ended = False, False, False

    async def notify(self, msg):
        if self.s.monitor:                       # como IOS: solo con 'terminal monitor'
            await super().notify(msg)

    async def key(self, ch):
        if not energia.encendido(self.dev.node) or self.dev.dead:
            self.ended = True                    # el equipo remoto se quedo sin corriente
            return
        await super().key(ch)

    def close(self):
        self.close_remotes()
        self.dev.consoles.discard(self)
        self.dev.session.vty_table.pop(self.slot, None)


def ios_nodes():
    """Equipos con consola IOS conocidos (con sesion viva o config guardada)."""
    saved = {p.stem for p in Path(STATE_DIR).glob("*.json")}
    nodes = set(DEVICES) | {n for n in saved if SWITCH_RE.fullmatch(n) or ROUTER_RE.fullmatch(n)}
    return sorted(n for n in nodes if energia.encendido(n))


async def open_remote(req, run, writer, rows=0, reachable=True):
    """telnet/ssh. `run(argv)` ejecuta en el equipo de ORIGEN. -> VtyConsole o None."""
    def out(text):
        writer.write(text.encode("utf-8", "replace"))

    host, proto, port = req["host"], req["proto"], req["port"]
    if proto == "telnet":
        out("Trying %s ..." % host)
        await writer.drain()
    for node in ios_nodes():                     # cada equipo deja sus 22/23 segun su config
        dev = get_device(node)
        async with dev.lock:
            await dev.prepare_vty()
    if reachable:
        _, text = await run(netsvc.check_argv(host, port))
        res = netsvc.parse_check(text)
    else:
        res = {"node": None, "source": None, "error": "unreachable"}
    node = res["node"]
    error = res["error"]
    if node and (port != (22 if proto == "ssh" else 23) or not (
            SWITCH_RE.fullmatch(node) or ROUTER_RE.fullmatch(node))):
        node, error = None, "refused"
    if node:
        dev = get_device(node)
        slot = next((n for n in range(netsvc.VTY_SLOTS) if n not in dev.session.vty_table), None)
        if slot is None:
            node, error = None, "refused"
    if not node:
        out(("\r\n" if proto == "telnet" else "") + netsvc.ERRORS[error])
        return None
    con = VtyConsole(dev, writer, rows, slot, host)
    dev.consoles.add(con)
    dev.session.vty_table[slot] = (req["user"], res["source"])
    print(f"[vty] {proto} {res['source']} -> {node} ({host}) vty {slot}", flush=True)
    async with dev.lock:
        text = con.s.vty_start(proto, req["user"])
    out("Open\r\n" if proto == "telnet" else "")
    if text:
        out(text.replace("\n", "\r\n") + "\r\n")
    if con.s.closed:
        con.ended = True
    else:
        out(("\r\n" if not text else "") + con.s.prompt)
    return con


async def ios_console(node, reader, writer, rows=0):
    dev = get_device(node)
    con = IOSConsole(dev, writer, rows)
    reading = None
    dev.consoles.add(con)
    print(f"consola {node} (IOS)", flush=True)
    try:
        await con.start()
        await writer.drain()
        queue = asyncio.Queue()

        async def pump():              # se lee aunque haya un ping corriendo
            while True:
                try:
                    data = await reader.read(1024)
                except (ConnectionError, OSError):
                    data = b""
                if b"\x1e" in data and con.interrupt():
                    data = data.replace(b"\x1e", b"", 1) or None
                if data is not None:
                    await queue.put(data)
                if data == b"":
                    break
        reading = asyncio.ensure_future(pump())
        while True:
            data = await queue.get()
            if not data:
                break
            await con.feed(data)
    finally:
        if reading:
            reading.cancel()
        con.close_remotes()
        dev.consoles.discard(con)


# =========================================================================
#  Command Prompt de las laptops (hito 6.5): pc* -> pc_cmd.PCSession
#  El servidor hace el eco y la edicion de linea (como cmd.exe en Packet
#  Tracer). Cada comando corre en una TAREA APARTE (execute_async) para seguir
#  leyendo el teclado mientras dura: asi Ctrl+C corta "ping -t" y "tracert".
# =========================================================================
PC_RE = re.compile(r"pc[0-9]{1,2}")                  # laptops del aula: pc1..pc10
PC_SHELL = os.environ.get("CONSOLE_PC_SHELL") == "1"  # depurar: pc* -> sh como antes de 6.5
PC_BANNER = "REDES-VR PC Command Line 1.0"


def pc_executor(node):
    """Ejecutor de pc_cmd para el contenedor del nodo (las pruebas lo sustituyen)."""
    return PCDockerExec(container(node), docker=DOCKER)


def pc_out(text):
    """Salida de pc_cmd ('\\n') -> terminal ('\\r\\n'), sin recortar los saltos."""
    return text.replace("\r\n", "\n").replace("\n", "\r\n")


class PCConsole:
    def __init__(self, node, writer, session=None):
        self.node = node
        self.writer = writer
        self.s = session or PCSession(node, executor=pc_executor(node))
        self.buf = ""
        self.history = []
        self.hist_pos = 0
        self.esc = b""                    # secuencia ESC a medio llegar
        self.last_cr = False              # "\r\n" = un solo Enter
        self.task = None                  # comando en curso (None = esperando orden)
        self.closed = asyncio.Event()     # "exit" o desconexion
        self.remote = None                # sesion telnet/ssh abierta
        self.opening = False              # conectando: lo tecleado se guarda
        self.typed = ""

    # ------------------------------------------------------------ salida
    def out(self, text):
        if not self.writer.is_closing():
            self.writer.write(text.encode("utf-8", "replace"))

    async def drain(self):
        try:
            await self.writer.drain()
        except (ConnectionError, OSError):
            self.closed.set()

    def redraw(self):
        self.out("\r\x1b[K" + self.s.prompt + self.buf)

    async def start(self):
        rc, _ = await self.s.executor.run_async(["true"])
        if rc != 0:
            self.out(f"\r\n% {self.node} no responde (laboratorio apagado?)\r\n")
        self.out(f"\r\n{PC_BANNER} ({self.node.upper()})\r\n{self.s.prompt}")
        await self.drain()

    # ----------------------------------------------------------- entrada
    async def feed(self, data):
        for ch in data.decode("utf-8", "ignore"):
            if self.remote:
                await self.remote_key(ch)
            elif self.opening:
                self.typed += ch
            else:
                self.key(ch)
        await self.drain()

    async def remote_key(self, ch):
        self.last_cr = ch == "\r"
        await self.remote.key(ch)
        if self.remote.ended:
            self.end_remote()

    def end_remote(self):
        con, self.remote = self.remote, None
        con.close()
        self.out("\r\n[Connection to %s closed by foreign host]\r\n\r\n%s" % (con.host, self.s.prompt))

    def key(self, ch):
        # Ctrl+C: siempre se atiende, aunque haya un comando corriendo
        if ch == "\x1e" and not self.busy:
            return
        if ch in ("\x03", "\x1e"):          # Unity manda Ctrl+Shift+6 como 0x1E
            self.esc = b""
            if self.busy:
                self.s.interrupt()        # pc_cmd escribe "Control-C ^C" y termina
            else:
                self.buf = ""
                self.out("^C\r\n" + self.s.prompt)
            return
        if self.busy:                     # mientras corre un comando se ignora el teclado
            return
        if self.esc or ch == "\x1b":      # flechas: arriba/abajo = historial (doskey)
            self.esc += ch.encode()
            if len(self.esc) >= 3 or (len(self.esc) == 2 and ch not in "[O"):
                seq, self.esc = self.esc, b""
                if seq in (b"\x1b[A", b"\x1bOA"):
                    self.history_move(-1)
                elif seq in (b"\x1b[B", b"\x1bOB"):
                    self.history_move(+1)
            return
        cr = self.last_cr
        self.last_cr = ch == "\r"
        if ch == "\n" and cr:
            return
        if ch in "\r\n":
            self.enter()
        elif ch in ("\x7f", "\b"):        # Backspace
            if self.buf:
                self.buf = self.buf[:-1]
                self.out("\b \b")
        elif ch == "\x15":                # Ctrl+U = borrar la linea
            self.buf = ""
            self.redraw()
        elif ch == "\t":
            self.out("\x07")
        elif ch >= " ":
            if len(self.buf) < 255:       # linea maxima razonable
                self.buf += ch
                self.out(ch)              # eco

    @property
    def busy(self):
        return self.task is not None and not self.task.done()

    def history_move(self, step):
        if not self.history:
            return
        self.hist_pos = max(0, min(len(self.history), self.hist_pos + step))
        self.buf = self.history[self.hist_pos] if self.hist_pos < len(self.history) else ""
        self.redraw()

    def enter(self):
        line, self.buf = self.buf, ""
        self.out("\r\n")
        if line.strip():
            if not self.history or self.history[-1] != line:
                self.history = (self.history + [line])[-HISTORY:]
            self.hist_pos = len(self.history)
        self.opening = line.split()[:1] in (["telnet"], ["ssh"])
        self.task = asyncio.create_task(self.run(line))

    async def run(self, line):
        async def write(chunk):           # streaming: cada linea de ping sale al instante
            self.out(pc_out(chunk))
            await self.drain()
        try:
            await self.s.execute_async(line, write)
        except asyncio.CancelledError:
            raise
        except Exception as e:            # un fallo del contenedor no tumba la consola
            print(f"error pc_cmd {self.node}: {e!r}", flush=True)
            self.out("\r\n% Error interno del Command Prompt.\r\n\r\n")
        if self.s.closed:                 # "exit": como en PT, se cierra la ventana
            self.closed.set()
            return
        req = getattr(self.s, "take_remote", lambda: None)()
        if req:
            async def on_pc(argv):
                return await self.s.executor.run_async(argv)
            self.remote = await open_remote(req, on_pc, self.writer)
        self.opening, typed, self.typed = False, self.typed, ""
        if self.remote is None:
            self.out(("\r\n\r\n" if req else "") + self.s.prompt)
        elif self.remote.ended:
            self.end_remote()
        if typed:
            await self.feed(typed.encode())
        await self.drain()

    async def stop(self):
        if self.remote:
            self.remote.close()
            self.remote = None
        if self.busy:
            self.s.interrupt()
            self.task.cancel()
            try:
                await self.task
            except (asyncio.CancelledError, Exception):
                pass


async def pc_console(node, reader, writer):
    con = PCConsole(node, writer)
    print(f"consola {node} (Command Prompt)", flush=True)
    queue = asyncio.Queue()
    reading = None

    async def pump():    # se lee aunque haya un ping corriendo dentro de telnet/ssh
        while True:
            try:
                data = await reader.read(1024)
            except (ConnectionError, OSError):
                data = b""
            if b"\x1e" in data and con.remote and con.remote.interrupt():
                data = data.replace(b"\x1e", b"", 1) or None
            if data is not None:
                await queue.put(data)
            if data == b"":
                break
    try:
        await con.start()
        reading = asyncio.ensure_future(pump())
        while not con.closed.is_set():
            read = asyncio.ensure_future(queue.get())
            closed = asyncio.ensure_future(con.closed.wait())
            done, _ = await asyncio.wait({read, closed}, return_when=asyncio.FIRST_COMPLETED)
            if read not in done:
                read.cancel()
                break
            closed.cancel()
            data = read.result()
            if not data:
                break
            await con.feed(data)
        await con.drain()
    finally:
        if reading:
            reading.cancel()
        await con.stop()


# =========================================================================
#  Canal de avisos de cables (bridge_api.py -> console_server.py)
# =========================================================================
LINK_RE = re.compile(r"link ((?:sw|mls)[0-9]{1,2}|r[a-z]?[0-9]{1,2}) (eth[0-9]{1,2}) (up|down)")


POWER_CTRL_RE = re.compile(r"power ((?:sw|mls|srv)[0-9]{1,2}|r[a-z]?[0-9]{1,2}) (on|off)")


async def handle_ctrl(reader, writer):
    try:
        while True:
            raw = await asyncio.wait_for(reader.readline(), timeout=5)
            if not raw:
                break
            text = raw.decode("ascii", "ignore").strip()
            m = LINK_RE.fullmatch(text)
            p = POWER_CTRL_RE.fullmatch(text)
            if p:
                await power_changed(p.group(1), p.group(2) == "on")
                print(f"[aviso] {text} -> ok", flush=True)
                writer.write(b"ok\n")
            elif not m:
                writer.write(b"ERR uso: link swN|mlsN|rN|raN ethM up|down\n")
                await writer.drain()
                break                      # no era un aviso (p. ej. HTTP de un navegador): se corta
            else:
                node, dev, state = m.groups()
                if energia.encendido(node):
                    res = await get_device(node).link_event(dev, state == "up")
                else:
                    res = "ERR apagado"
                print(f"[aviso] {node}:{dev} {state} -> {res}", flush=True)
                writer.write((res + "\n").encode())
            await writer.drain()
    except (asyncio.TimeoutError, ConnectionError, OSError):
        pass
    finally:
        writer.close()


# =========================================================================
#  Consola PTY (sh): nodos sin emulador, o pc* con CONSOLE_PC_SHELL=1
# =========================================================================
async def pty_console(node, rows, cols, reader, writer):
    loop = asyncio.get_running_loop()
    master = None
    proc = None
    tasks = []
    try:
        cmd = NODE_CMD.get(node, ["sh"])
        master, slave = pty.openpty()
        set_winsize(master, rows, cols)
        print(f"consola {node} {cols}x{rows}", flush=True)
        proc = await asyncio.create_subprocess_exec(
            DOCKER, "exec", "-it",
            "-e", "TERM=xterm", "-e", "VTYSH_PAGER=cat",  # sin paginador en vtysh
            container(node), *cmd,
            stdin=slave, stdout=slave, stderr=slave, start_new_session=True,
        )
        os.close(slave)
        os.set_blocking(master, False)
        closed = asyncio.Event()

        def on_pty_readable():                # PTY -> cliente
            try:
                data = os.read(master, 4096)
            except BlockingIOError:
                return
            except OSError:
                data = b""
            if not data:
                loop.remove_reader(master)
                closed.set()
                return
            if CPR_QUERY in data:
                data = data.replace(CPR_QUERY, b"")
                os.write(master, CPR_REPLY)   # contesta el servidor, no el cliente
            if data:
                writer.write(data)

        loop.add_reader(master, on_pty_readable)

        async def client_to_pty():            # cliente -> PTY
            while True:
                data = await reader.read(4096)
                if not data:
                    break
                os.write(master, data)
            closed.set()

        tasks = [
            asyncio.create_task(client_to_pty()),
            asyncio.create_task(proc.wait()),
            asyncio.create_task(closed.wait()),
        ]
        await asyncio.wait(tasks, return_when=asyncio.FIRST_COMPLETED)
        await asyncio.sleep(0.1)              # deja drenar la ultima salida
        await writer.drain()
    finally:
        for t in tasks:
            t.cancel()
        if master is not None:
            loop.remove_reader(master)
            os.close(master)
        if proc is not None and proc.returncode is None:
            try:
                os.killpg(proc.pid, signal.SIGHUP)
            except ProcessLookupError:
                pass


# =========================================================================
#  Energia: consola muda si el equipo esta apagado; arranque al encenderlo
# =========================================================================
SESSIONS = {}                    # nodo -> {tareas de consola abiertas}
POWER_POLL = 0.2


async def discard_input(reader, seconds):
    """Lee y tira lo tecleado durante `seconds`. False si el cliente se fue."""
    loop = asyncio.get_running_loop()
    end = loop.time() + seconds
    while True:
        left = end - loop.time()
        if left <= 0:
            return True
        try:
            if not await asyncio.wait_for(reader.read(1024), left):
                return False
        except asyncio.TimeoutError:
            return True


async def wait_boot(node, reader, writer):
    """Muda mientras no hay corriente; luego el texto de arranque. False = cliente fuera."""
    while energia.estado(node) != "on":
        while energia.estado(node) == "off":
            if not await discard_input(reader, POWER_POLL):
                return False
        if energia.estado(node) != "booting":
            continue
        writer.write(("\r\n\r\nSystem Bootstrap (REDES-VR, emulado)\r\n"
                      "Comprobando memoria ... [OK]\r\nCargando imagen del sistema ").encode())
        while energia.estado(node) == "booting":
            writer.write(b"#")
            await writer.drain()
            if not await discard_input(reader, 0.4):
                return False
        if energia.estado(node) == "on":
            writer.write(b" [OK]\r\n")           # el "Press RETURN" lo pone la consola IOS
            if energia.NODO_RE.match(node) and node.startswith("srv"):
                writer.write(b"Press RETURN to get started\r\n")
            await writer.drain()
    return True


async def wait_cut(node, cycle):
    while energia.encendido(node) and energia.info(node)["ciclo"] == cycle:
        await asyncio.sleep(POWER_POLL)


async def powered(node, session, reader, writer):
    """Ejecuta la consola mientras haya corriente; si se corta, queda muda (no se cierra)."""
    while True:
        if energia.estado(node) != "on" and not await wait_boot(node, reader, writer):
            return
        cycle = energia.info(node)["ciclo"]
        task = asyncio.ensure_future(session())
        watch = asyncio.ensure_future(wait_cut(node, cycle))
        SESSIONS.setdefault(node, set()).add(task)
        try:
            await asyncio.wait({task, watch}, return_when=asyncio.FIRST_COMPLETED)
            cut = not energia.encendido(node) or energia.info(node)["ciclo"] != cycle
            if task.done() and not task.cancelled() and not cut:
                task.result()
                return                                   # 'exit' del sh o cliente fuera
        finally:
            SESSIONS[node].discard(task)
            for t in (task, watch):
                t.cancel()
            try:
                await asyncio.gather(task, watch, return_exceptions=True)
            except asyncio.CancelledError:
                pass
        if reader.at_eof():
            return


async def power_changed(node, on):
    """Aviso de bridge_api.py."""
    if not on:
        tasks = list(SESSIONS.get(node, ()))
        for t in tasks:
            t.cancel()
        if tasks:
            await asyncio.wait(tasks, timeout=1)
        retire_device(node)
        return
    if not (SWITCH_RE.fullmatch(node) or ROUTER_RE.fullmatch(node)):
        return

    async def boot():                                     # startup-config y telnet/ssh
        try:
            dev = get_device(node)
            async with dev.lock:
                await dev.prepare_vty()
                if isinstance(dev, SwitchDevice):
                    await dev.sync_links()
        except Exception as e:
            print(f"[{node}] al encender: {e!r}", flush=True)
    task = asyncio.ensure_future(boot())
    BOOTING.add(task)
    task.add_done_callback(BOOTING.discard)


BOOTING = set()


async def handle(reader, writer):
    try:
        # 1) Primera linea: "nodo [cols filas]"
        try:
            raw = await asyncio.wait_for(reader.readline(), timeout=5)
        except asyncio.TimeoutError:
            return
        parts = raw.decode("ascii", "ignore").split()
        node = parts[0] if parts else ""
        if not NODE_RE.fullmatch(node) or len(parts) not in (1, 3):
            writer.write(b"ERR nodo invalido\r\n")
            await writer.drain()
            return
        rows, cols = ROWS, COLS
        client_rows = 0                         # sin tamano: consola IOS sin paginar
        if len(parts) == 3:                     # "pc1 80 24": tamano pedido por el cliente
            try:
                cols = min(max(int(parts[1]), MIN_COLS), MAX_COLS)
                rows = min(max(int(parts[2]), MIN_ROWS), MAX_ROWS)
                client_rows = rows
            except ValueError:
                writer.write(b"ERR tamano invalido\r\n")
                await writer.drain()
                return
        # 2) Switch/router -> IOS emulado; resto -> PTY con docker exec
        if SWITCH_RE.fullmatch(node) or ROUTER_RE.fullmatch(node):
            await powered(node, lambda: ios_console(node, reader, writer, client_rows), reader, writer)
        elif energia.NODO_RE.match(node):                # servidores
            await powered(node, lambda: pty_console(node, rows, cols, reader, writer), reader, writer)
        elif PC_RE.fullmatch(node) and not PC_SHELL:
            await pc_console(node, reader, writer)       # hito 6.5: Command Prompt
        else:
            await pty_console(node, rows, cols, reader, writer)
    except (ConnectionError, OSError):
        pass
    except Exception as e:                      # no tumbar el servidor
        print(f"error en consola: {e!r}", flush=True)
    finally:
        writer.close()


# %OSPF-5-ADJCHG / %HSRP-5-STATECHANGE: consulta periódica a los equipos con consola o syslog
PROTO_POLL = float(os.environ.get("CONSOLE_PROTO_POLL", "2"))


async def poll_protocols(dev):
    if not dev.consoles and not dev.session.running.get("logging_hosts"):
        return
    async with dev.lock:
        argv = dev.session.proto_poll_argv()
        if argv is None:
            return
        rc, out, _ = await dev.docker(argv)
        if rc != 0:
            return
        msg = dev.session.proto_poll_apply(out)
        if not msg:
            return
        dev.session._log(msg)
        await dev.flush_syslog()
    await dev.notify_all(msg)


async def poll_psec(dev):
    async with dev.lock:
        msg = await dev.psec_sync()
        if not msg:
            return
        dev.session._log(msg)
        await dev.flush_syslog()
    await dev.notify_all(msg)


async def proto_monitor():
    while True:
        await asyncio.sleep(PROTO_POLL)
        for dev in list(DEVICES.values()):
            if dev.dead or not energia.encendido(dev.node):
                continue
            try:
                await poll_protocols(dev)
                if isinstance(dev, SwitchDevice):
                    await poll_psec(dev)
            except Exception as e:                  # el monitor no debe tirar el servidor
                print(f"[{dev.node}] monitor de protocolos: {e!r}", flush=True)


def refrescar_proto():
    """Un <switch>.proto guardado lleva el guion de la versión instalada antes: se regenera."""
    for path in STATE_DIR.glob("*.proto"):
        if not SWITCH_RE.fullmatch(path.stem):
            continue
        try:
            IOSSession(path.stem, store=str(STATE_DIR)).export()
        except Exception as e:  # un estado dañado no debe impedir el arranque
            print(f"[{path.stem}] no se pudo regenerar {path.name}: {e!r}", flush=True)


async def main():
    refrescar_proto()
    missing, checked = kernel_check.probe()
    if "nft_bridge" in missing and kernel_check.psec_backend() in ("lock", "lock-nomab"):
        missing.discard("nft_bridge")                   # hay port security por puerto bloqueado
    KERNEL_MISSING.update(missing)
    for name in sorted(missing):
        print(f"AVISO: el kernel no soporta {kernel_check.FEATURES[name][1]}", flush=True)
    server = await asyncio.start_server(handle, HOST, PORT)
    ctrl = await asyncio.start_server(handle_ctrl, "127.0.0.1", CTRL_PORT)
    print(f"REDES-VR consola en {HOST}:{PORT}, avisos en 127.0.0.1:{CTRL_PORT} "
          f"(lab '{LAB}', estado IOS en {STATE_DIR})", flush=True)
    async with server, ctrl:
        await asyncio.gather(server.serve_forever(), ctrl.serve_forever(), proto_monitor())


if __name__ == "__main__":
    if os.geteuid() != 0 and os.environ.get("CONSOLE_TEST") != "1":
        print("Ejecuta con sudo: sudo python3 ~/redes-vr/console_server.py")
        sys.exit(1)
    try:
        asyncio.run(main())
    except KeyboardInterrupt:
        pass
