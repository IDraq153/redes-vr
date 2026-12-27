#!/usr/bin/env python3
"""
bridge_api.py - Servicio local REDES-VR (Hito 2.2; switches 6.3; routers 6.4; PCs 6.5)
Expone por HTTP el control del laboratorio Containerlab para el bridge de Unity.
Solo biblioteca estándar. Ejecutar con:  sudo python3 bridge_api.py

Hito 6.4 - routers (r1, ra1) emulados con ios_router: cada puerto GiX/Y es un
bridge persistente ethN dentro del contenedor. Unity sigue pidiendo "ethN"; aquí
se traduce a "nicN" (el cable) y se agrega a ethN, como las PCs (pc-mac.sh).
La IP que pida Unity para un router se ignora: ios_router es la única fuente.

Hito 6.5 - ventana "IP Configuration" de las laptops (pc_cmd):
  GET  /pcs/{n}/ipconfig   -> {"node","hostname","mode","ip","mask","prefix","gateway",
                               "dns","dnsServers","mac","connected","exists"}
  POST /pcs/{n}/ipconfig   {"mode":"static","ip","mask","gateway","dns"}  (gateway/dns opcionales)
                           {"mode":"dhcp"}
       -> 200 {"ok": true|false, "message": "...", "config": {...como GET...}}
       -> 400 {"error": "Invalid IP Address."}   (textos de validación de PT, de pc_cmd)
  Strings vacíos = sin valor. "ip"/"mask"/"gateway" = null si no hay.

Servicios S1 (DHCP + DNS + Web, 2026-11-29):
  srv* (srv1): el cable es nic1 y lo agrega srv-start.sh al bridge persistente eth1
               (como las PCs). Unity manda SRV1/P01 -> srv1:eth1 y aquí se traduce a nic1.
               La IP la fija srv-start.sh (192.168.30.10/24): cualquier IP pedida se ignora.
  POST /pcs/{n}/http  {"url": "http://web.lab/"}   (Web Browser de la laptop)
       -> 200 {"ok": true, "url", "body": "<html…>" (<= 64 KB), "truncated": bool}
       -> 200 {"ok": false, "url", "error": "Host Name Unresolved" | "Request Timeout" |
                "Connection refused" | "404 Not Found"…, "detail": "<stderr de wget>"}
       Se ejecuta DENTRO de la PC (docker exec pcN wget): usa su IP, su gateway y su DNS.

Monitoreo (sala NOC):
  GET /status            -> solo los nodos que NO son de reserva (pantalla de Unity: 17 filas)
  GET /status?todos=1    -> los 23
      {"ok", "boot", "time", "lab",
       "nodes": [{"node","running","uptime"(s),"cpu"(% de un nucleo),"mem"(bytes),
                  "ifaces": [{"iface","port","up","admin","operstate","stp",
                              "rxBytes","txBytes","rxPackets","txPackets",
                              "rxErrors","txErrors","rxBps","txBps"}]}],
       "links": [{"cableId","a","b","up","txBps"(a->b),"rxBps"(b->a)}],
       "events": [{"seq","time","node","iface","text"}]}
      -1 en uptime/cpu/mem = dato no disponible. Lectura directa de /proc/<pid> y sus
      sysfs (sin docker exec; si el host no lo permite, un exec por nodo). Muestra
      compartida con cache de 1 s; las tasas son entre dos muestras consecutivas.
      Los eventos %LINK los genera este servicio al ver cambios entre muestras.

Energía (almacén de equipos, ver energia.py):
  GET  /devices/{nodo}/power  -> {"node","on","power":"on"|"off"|"booting","reserva"}
  POST /devices/{nodo}/power  {"on": true|false} -> lo mismo + "changed" y "failedCables"
      ("failedCables" = cables que no se pudieron crear al encender; se reintentan solos)
  Un cable hacia un equipo apagado se registra igual ("up": false) y se crea al encender.

Reinicio de fábrica (reset_lab.py; SOLO desde 127.0.0.1):
  POST /reset  -> 202 estado   (409 si ya hay uno en marcha)
  GET  /reset  -> {"ok", "id", "estado": "inactivo"|"en_curso"|"listo"|"error", "paso",
                   "progreso" (0..100), "hecho": [...], "fallos": [...], "respaldo"}
  Mientras dura, las demás peticiones que cambian algo responden 409.

Persistencia: la lista de cables se guarda en bridge_links.json (o $BRIDGE_STATE) y al
arrancar se verifica contra los veth reales (pares ifindex/iflink); los veth entre nodos
que no esten en el archivo se adoptan.
"""
import asyncio
import collections
import json
import os
import re
import socket
import subprocess
import sys
import threading
import time
import urllib.parse
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))   # para importar pc_cmd/
import energia                                                  # noqa: E402
import reset_lab                                                # noqa: E402
from pc_cmd import DockerExecExecutor as PCDockerExec, PCSession   # noqa: E402

LAB_NAME = "redes-vr"
LAB_FILE = Path(__file__).resolve().parent / "redes-vr.clab.yml"
HOST, PORT = os.environ.get("BRIDGE_HOST", "127.0.0.1"), 5000   # solo este equipo (WSL reenvia a Windows)
CMD_TIMEOUT = 20          # segundos por comando
DEPLOY_TIMEOUT = 180      # deploy/destroy tardan más

CONSOLE_CTRL = ("127.0.0.1", 5002)   # avisos de cables a console_server.py (hito 6.3)
SWITCH_PORT_RE = re.compile(r"^(?:sw|mls)[0-9]{1,2}$"), re.compile(r"^eth[0-9]{1,2}$")
ROUTER_RE = re.compile(r"^r[a-z]?[0-9]{1,2}$")                 # r1, ra1 (hito 6.4)
ROUTER_IFACE_RE = re.compile(r"^(?:eth|nic)([1-4])$")          # Gi0/0..Gi0/3 = eth1..eth4
NAME_RE = re.compile(r"^[A-Za-z0-9_.-]{1,40}$")
IP_RE = re.compile(r"^\d{1,3}(\.\d{1,3}){3}/\d{1,2}$")
PC_N_RE = re.compile(r"^[0-9]{1,2}$")                          # /pcs/{n}: 1..99
PC_DHCP_TIMEOUT = 25      # udhcpc -t 8 -T 2 tarda hasta ~16 s (STP ~8 s); margen
SERVER_RE = re.compile(r"^srv[0-9]{1,2}$")                       # srv1 (servicios S1)
SERVER_IFACE_RE = re.compile(r"^(?:eth|nic)1$")                   # SRV1/P01 = nic1 -> eth1
URL_RE = re.compile(r"^http://[A-Za-z0-9]([A-Za-z0-9.-]{0,252})(:[0-9]{1,5})?(/[A-Za-z0-9._~/%?=&+-]*)?$")
HTTP_TIMEOUT = 5          # wget -T (s); el comando entero tiene CMD_TIMEOUT
HTTP_MAX = 64 * 1024

lock = threading.Lock()   # serializa las operaciones que modifican el laboratorio
links = {}                # cableId -> {"a": {...}, "b": {...}, "createdAt": ts}
pc_locks = {}             # pcN -> Lock (IP Configuration de una PC, de a una petición)
power_locks = {}          # nodo -> Lock (encendido/apagado, de a una petición por nodo)
FRR_WAIT = float(os.environ.get("REDESVR_FRR_WAIT", "20"))    # tope esperando a FRR al encender
STRAY_AFTER = float(os.environ.get("REDESVR_VIGILA", "60"))  # s en marcha "apagado" antes de pararlo
RETRY_DELAYS = (1, 2, 5, 10, 20)                              # reintentos de cables (finitos)
stray_lock = threading.Lock()


class ApiError(Exception):
    def __init__(self, status, message):
        super().__init__(message)
        self.status = status
        self.message = message


# ---------- utilidades de sistema ----------
def run(cmd, timeout=CMD_TIMEOUT):
    """Ejecuta un comando SIN shell (evita inyección). Devuelve (rc, stdout, stderr)."""
    p = subprocess.run(cmd, capture_output=True, text=True, timeout=timeout)
    return p.returncode, p.stdout.strip(), p.stderr.strip()


def container(node):
    return f"clab-{LAB_NAME}-{node}"


def iface_state(node, iface):
    """operstate de la interfaz ('up', 'down', 'lowerlayerdown'...) o None si no existe."""
    rc, out, _ = run(["docker", "exec", container(node),
                      "cat", f"/sys/class/net/{iface}/operstate"])
    return out if rc == 0 else None


def parse_endpoint(d, label):
    if not isinstance(d, dict):
        raise ApiError(400, f"'{label}' debe ser un objeto con node e iface")
    node, iface, ip = d.get("node"), d.get("iface"), d.get("ip")
    if not isinstance(node, str) or not NAME_RE.match(node):
        raise ApiError(400, f"{label}.node inválido")
    if not isinstance(iface, str) or not NAME_RE.match(iface):
        raise ApiError(400, f"{label}.iface inválido")
    if ip is not None and (not isinstance(ip, str) or not IP_RE.match(ip)):
        raise ApiError(400, f"{label}.ip inválida (formato 10.0.0.1/24)")
    if ip and SWITCH_PORT_RE[0].match(node):
        # Hito 6.3: los switches son L2 puros (ios_sim); una IP en un puerto de
        # br0 no sirve. Se ignora (LabBridge aún envía 10.0.0.1 para SW1/P01).
        print(f"[6.3] IP {ip} ignorada en {node}:{iface} (switch L2)", flush=True)
        ip = None
    if ROUTER_RE.match(node):
        # Hito 6.4: el cable del router es nicN y se agrega al bridge persistente ethN.
        m = ROUTER_IFACE_RE.match(iface)
        if not m:
            raise ApiError(400, f"{label}.iface inválido para un router (eth1..eth4)")
        if ip:
            print(f"[6.4] IP {ip} ignorada en {node}:{iface} (la pone ios_router)", flush=True)
            ip = None
        return {"node": node, "iface": "nic" + m.group(1), "port": "eth" + m.group(1), "ip": None}
    if SERVER_RE.match(node):
        # Servicios S1: srv1 tiene una sola tarjeta (eth1 persistente, cable nic1).
        if not SERVER_IFACE_RE.match(iface):
            raise ApiError(400, f"{label}.iface inválido para un servidor (eth1)")
        if ip:
            print(f"[svc] IP {ip} ignorada en {node}:{iface} (la fija srv-start.sh)", flush=True)
        return {"node": node, "iface": "nic1", "ip": None}
    return {"node": node, "iface": iface, "ip": ip}


def attach_router_port(ep):
    """Agrega el cable nicN al bridge ethN del router (lo crea si el contenedor es nuevo)."""
    c, nic, port = container(ep["node"]), ep["iface"], ep["port"]
    run(["docker", "exec", c, "sh", "-c",
         f"[ -e /sys/class/net/{port}/bridge ] || "
         f"{{ ip link del {port} 2>/dev/null; ip link add {port} type bridge; }}"])
    rc, out, err = run(["docker", "exec", c, "ip", "link", "set", "dev", nic, "master", port])
    if rc != 0:
        raise ApiError(500, f"no se pudo agregar {ep['node']}:{nic} a {port}: {err or out}")


def notify_switches(link, up):
    """Hito 6.3: avisa a ios_sim (console_server.py:5002) del cable en swN:ethM.
    Hito 6.4: también a ios_router (rN/raN): "link ra1 eth1 up" (ethN = puerto lógico);
    console_server además deja el router igual que su config si el contenedor es nuevo.

    console_server actualiza el estado del puerto y muestra %LINK-3-UPDOWN /
    %LINEPROTO-5-UPDOWN en la consola abierta del switch. La config VLAN del
    puerto la aplica el propio switch (sw-vlan.sh) desde ios_state/<sw>.vlan.
    Si console_server no corre, solo se registra: el cable funciona igual.
    """
    for ep in (link["a"], link["b"]):
        node, iface = ep["node"], ep.get("port", ep["iface"])
        if not ((SWITCH_PORT_RE[0].match(node) or ROUTER_RE.match(node))
                and SWITCH_PORT_RE[1].match(iface)):
            continue
        if not energia.encendido(node):
            continue
        msg = f"link {node} {iface} {'up' if up else 'down'}\n"
        try:
            with socket.create_connection(CONSOLE_CTRL, timeout=1) as s:
                s.sendall(msg.encode("ascii"))
                s.settimeout(2)
                reply = s.recv(100).decode("ascii", "ignore").strip()
        except OSError as e:
            reply = f"sin console_server ({e.__class__.__name__})"
        print(f"[6.3] aviso {msg.strip()} -> {reply}", flush=True)


# ---------- monitoreo (/status) ----------
STATE_FILE = Path(os.environ.get("BRIDGE_STATE")
                  or Path(__file__).resolve().parent / "bridge_links.json")
PROC = "/proc"
CGROUP = "/sys/fs/cgroup"
SAMPLE_TTL = 1.0          # s: varias peticiones comparten la misma muestra
PIDS_TTL = 5.0            # s: cada cuanto se repregunta a Docker por los PID
PERSISTENT_RE = re.compile(r"^(?:r[a-z]?|srv|pc)[0-9]{1,2}$")   # cable = nicN
PC_RE = re.compile(r"^pc[0-9]{1,2}$")
CABLE_NIC_RE = re.compile(r"^nic([0-9]{1,2})$")
CABLE_ETH_RE = re.compile(r"^eth([1-9][0-9]?)$")                # eth0 = gestion
STP_NAMES = ("disabled", "listening", "learning", "forwarding", "blocking")
IFF_UP = 0x1

# Plan B (un solo exec por nodo) si el host no puede leer /proc/<pid>/root/sys
EXEC_SCRIPT = ('cat /proc/net/dev; for d in /sys/class/net/*; do n=${d##*/}; '
               'm=$(readlink "$d/master" 2>/dev/null); '
               'echo "@$n|$(cat $d/operstate 2>/dev/null)|$(cat $d/flags 2>/dev/null)'
               '|$(cat $d/ifindex 2>/dev/null)|$(cat $d/iflink 2>/dev/null)'
               '|$(cat $d/brport/state 2>/dev/null)|${m##*/}"; done')


def read_text(path):
    try:
        with open(path) as f:
            return f.read().strip()
    except (OSError, ValueError):
        return None


def to_int(text, default=None):
    try:
        return int(str(text).strip(), 0)
    except ValueError:
        return default


def parse_net_dev(text):
    """/proc/net/dev -> {iface: contadores}."""
    out = {}
    for line in (text or "").splitlines():
        name, sep, rest = line.partition(":")
        f = rest.split()
        if not sep or len(f) < 16 or not f[0].isdigit():
            continue
        out[name.strip()] = {"rxBytes": int(f[0]), "rxPackets": int(f[1]), "rxErrors": int(f[2]),
                             "txBytes": int(f[8]), "txPackets": int(f[9]), "txErrors": int(f[10])}
    return out


def read_ifaces_proc(pid):
    """Contadores y estado de TODAS las interfaces del netns de `pid`, leidos desde el host.
    None si no se puede (el proceso murio o no hay permiso)."""
    stats = parse_net_dev(read_text(f"{PROC}/{pid}/net/dev"))
    if not stats:
        return None
    sysfs = f"{PROC}/{pid}/root/sys/class/net"
    for name, d in stats.items():
        base = f"{sysfs}/{name}"
        d["operstate"] = read_text(base + "/operstate")
        if d["operstate"] is None:
            return None
        d["flags"] = to_int(read_text(base + "/flags"), 0)
        d["ifindex"] = to_int(read_text(base + "/ifindex"))
        d["iflink"] = to_int(read_text(base + "/iflink"))
        d["brstate"] = to_int(read_text(base + "/brport/state"))
        try:
            d["master"] = os.path.basename(os.readlink(base + "/master"))
        except OSError:
            d["master"] = None
    return stats


def read_ifaces_exec(node):
    try:
        rc, out, _ = run(["docker", "exec", container(node), "sh", "-c", EXEC_SCRIPT])
    except (OSError, subprocess.TimeoutExpired):
        return None
    if rc != 0:
        return None
    stats = parse_net_dev(out)
    for line in out.splitlines():
        if not line.startswith("@"):
            continue
        f = line[1:].split("|")
        if len(f) == 7 and f[0] in stats:
            stats[f[0]].update(operstate=f[1], flags=to_int(f[2], 0), ifindex=to_int(f[3]),
                               iflink=to_int(f[4]), brstate=to_int(f[5]), master=f[6] or None)
    return {n: d for n, d in stats.items() if "operstate" in d} or None


def docker_pids():
    """{nodo: pid (0 = parado)} con dos llamadas a Docker para TODO el laboratorio."""
    rc, out, err = run(["docker", "ps", "-a", "--filter", f"label=containerlab={LAB_NAME}",
                        "--format", "{{.Names}}"])
    if rc != 0:
        raise ApiError(500, f"docker ps fallo: {err}")
    names = out.split()
    if not names:
        return {}
    rc, out, err = run(["docker", "inspect", "--format",
                        "{{.Name}} {{.State.Running}} {{.State.Pid}}", *names])
    if rc != 0:
        raise ApiError(500, f"docker inspect fallo: {err}")
    prefix, pids = f"clab-{LAB_NAME}-", {}
    for line in out.splitlines():
        f = line.split()
        if len(f) == 3:
            node = f[0].lstrip("/")
            node = node[len(prefix):] if node.startswith(prefix) else node
            pids[node] = to_int(f[2], 0) if f[1] == "true" else 0
    return pids


def proc_uptime(pid):
    try:
        with open(f"{PROC}/{pid}/stat") as f:
            start = int(f.read().rsplit(")", 1)[1].split()[19])
        with open(f"{PROC}/uptime") as f:
            up = float(f.read().split()[0])
        return max(0, int(up - start / os.sysconf("SC_CLK_TCK")))
    except (OSError, ValueError, IndexError):
        return -1


def cgroup_usage(pid):
    """(cpu_usec_acumulados | None, memoria_bytes | None) del cgroup del contenedor (v1 o v2)."""
    paths = {}
    for line in (read_text(f"{PROC}/{pid}/cgroup") or "").splitlines():
        parts = line.split(":", 2)
        if len(parts) == 3:
            for ctl in parts[1].split(","):
                paths[ctl] = parts[2]
    cpu = mem = None
    if paths.get("cpuacct", "/") != "/":
        v = to_int(read_text(f"{CGROUP}/cpuacct{paths['cpuacct']}/cpuacct.usage"))
        cpu = None if v is None else v // 1000
    if paths.get("memory", "/") != "/":
        mem = to_int(read_text(f"{CGROUP}/memory{paths['memory']}/memory.usage_in_bytes"))
    if paths.get("", "/") != "/":
        base = CGROUP + paths[""]
        if cpu is None:
            for line in (read_text(base + "/cpu.stat") or "").splitlines():
                if line.startswith("usage_usec "):
                    cpu = to_int(line.split()[1])
        if mem is None:
            mem = to_int(read_text(base + "/memory.current"))
    return cpu, mem


def cable_port(node, iface):
    """Nombre logico (el que usa Unity) de una interfaz de cable, o None si no lo es."""
    if PERSISTENT_RE.match(node):
        m = CABLE_NIC_RE.match(iface)
        if not m:
            return None
        return iface if PC_RE.match(node) else "eth" + m.group(1)
    return iface if CABLE_ETH_RE.match(iface) else None


def ios_name(node, port):
    n = to_int(port[3:]) if port.startswith("eth") else None
    if n is None:
        return port
    if ROUTER_RE.match(node):
        return f"GigabitEthernet0/{n - 1}"
    if SWITCH_PORT_RE[0].match(node):
        return f"FastEthernet0/{n}" if n <= 24 else f"GigabitEthernet0/{n - 24}"
    return port


class Sampler:
    """Muestra unica compartida de todo el laboratorio, con tasas y eventos %LINK."""

    def __init__(self):
        self.lock = threading.Lock()
        self.reset()

    def reset(self):
        self.pids, self.pids_at = {}, None
        self.prev = {}                 # (nodo, iface) -> (t, ifindex, rx, tx)
        self.prev_cpu = {}             # nodo -> (t, pid, usec)
        self.state = {}                # (nodo, iface) -> (up, admin, port)
        self.baseline = False
        self.cache, self.cache_at = None, None
        self.events = collections.deque(maxlen=40)
        self.stray = set()             # apagados que Docker ha vuelto a arrancar
        self.seq = 0
        self.boot = "%x" % int(time.time() * 1000)

    def invalidate(self):
        self.cache_at = None

    def get_pids(self, now, force=False):
        if force or self.pids_at is None or now - self.pids_at >= PIDS_TTL:
            self.pids = docker_pids()
            self.pids_at = now
        return self.pids

    def read_all(self, now):
        """{nodo: (pid, ifaces | None)}. Si un PID dejo de valer, repregunta a Docker una vez."""
        def one(node, pid):
            if not pid:
                return pid, None
            data = read_ifaces_proc(pid)
            if data is None and os.path.isdir(f"{PROC}/{pid}"):
                data = read_ifaces_exec(node)
            return pid, data
        fresh = self.pids_at is None or now - self.pids_at >= PIDS_TTL
        res = {n: one(n, p) for n, p in self.get_pids(now).items()}
        if not fresh and any(p and d is None for p, d in res.values()):
            res = {n: one(n, p) for n, p in self.get_pids(now, force=True).items()}
        return res

    def event(self, node, iface, text):
        self.seq += 1
        self.events.append({"seq": self.seq, "time": time.strftime("%H:%M:%S"),
                            "node": node, "iface": iface, "text": text})

    def track(self, current):
        """current: {(nodo, iface): (up, admin, port)}. Emite eventos por los cambios."""
        if self.baseline:
            for key in sorted(set(self.state) | set(current)):
                old = self.state.get(key, (False, True, None))
                new = current.get(key, (False, True, None))
                node, iface = key
                port = new[2] or old[2]
                name = ios_name(node, port)
                ios = SWITCH_PORT_RE[0].match(node) or ROUTER_RE.match(node)
                if old[1] and not new[1]:
                    self.event(node, iface, f"%LINK-5-CHANGED: Interface {name}, changed state "
                               "to administratively down" if ios else f"{name} deshabilitada")
                if old[0] != new[0]:
                    st = "up" if new[0] else "down"
                    if ios:
                        if new[1]:
                            self.event(node, iface, f"%LINK-3-UPDOWN: Interface {name}, "
                                       f"changed state to {st}")
                        self.event(node, iface, "%LINEPROTO-5-UPDOWN: Line protocol on Interface "
                                   f"{name}, changed state to {st}")
                    else:
                        self.event(node, iface, f"{name}: link {st}")
        self.state, self.baseline = current, True

    def sample(self):
        with self.lock:
            now = time.monotonic()
            if self.cache is None or self.cache_at is None or now - self.cache_at >= SAMPLE_TTL:
                self.cache = self._sample(now)
                self.cache_at = now
            return self.cache

    def _sample(self, now):
        base = {"ok": True, "boot": self.boot, "time": int(time.time()), "lab": LAB_NAME}
        try:
            data = self.read_all(now)
        except (ApiError, OSError, subprocess.TimeoutExpired) as e:
            self.pids_at = None
            return {**base, "ok": False, "error": str(e), "nodes": [], "links": [],
                    "events": list(self.events)}
        nodes, current, index, prev = [], {}, {}, {}
        self.stray = set()
        # los de reserva SIEMPRE después (la pantalla de Unity muestra las primeras filas)
        for node in sorted(data, key=lambda n: (n in energia.RESERVA,
                                                [int(x) if x.isdigit() else x
                                                 for x in re.split(r"(\d+)", n)])):
            pid, ifs = data[node]
            power = energia.estado(node) if energia.NODO_RE.match(node) else ("on" if pid else "off")
            if power == "on" and not pid:
                power = "off"             # parado sin haberlo pedido: decir la verdad
            if energia.NODO_RE.match(node) and not energia.encendido(node):
                if pid and proc_uptime(pid) >= STRAY_AFTER:
                    self.stray.add(node)
                # sin corriente no registra eventos propios
                self.state = {k: v for k, v in self.state.items() if k[0] != node}
                pid = 0
            item = {"node": node, "running": bool(pid), "uptime": -1, "cpu": -1, "mem": -1,
                    "ifaces": [], "power": power, "reserva": node in energia.RESERVA}
            nodes.append(item)
            if not pid:
                continue
            item["uptime"] = proc_uptime(pid)
            usec, mem = cgroup_usage(pid)
            if mem is not None:
                item["mem"] = mem
            if usec is not None:
                old = self.prev_cpu.get(node)
                if old and old[1] == pid and now > old[0]:
                    item["cpu"] = round(max(0, usec - old[2]) / ((now - old[0]) * 1e4), 1)
                self.prev_cpu[node] = (now, pid, usec)
            if ifs is None:               # lectura fallida: conservar el estado, sin eventos
                current.update({k: v for k, v in self.state.items() if k[0] == node})
                continue
            for name in sorted(ifs, key=lambda n: (len(n), n)):
                port = cable_port(node, name)
                if port is None:
                    continue
                d = ifs[name]
                master = ifs.get(d.get("master"))
                admin = bool(d["flags"] & IFF_UP) and (master is None or bool(master["flags"] & IFF_UP))
                up = admin and d["operstate"] == "up"
                br = d.get("brstate")
                stp = STP_NAMES[br] if br is not None and 0 <= br < len(STP_NAMES) else ""
                rx_bps = tx_bps = 0
                old = self.prev.get((node, name))
                if old and old[1] == d.get("ifindex") and now > old[0]:
                    rx_bps = int(max(0, d["rxBytes"] - old[2]) * 8 / (now - old[0]))
                    tx_bps = int(max(0, d["txBytes"] - old[3]) * 8 / (now - old[0]))
                prev[(node, name)] = (now, d.get("ifindex"), d["rxBytes"], d["txBytes"])
                entry = {"iface": name, "port": port, "up": up, "admin": admin,
                         "operstate": d["operstate"], "stp": stp, "rxBps": rx_bps, "txBps": tx_bps}
                for k in ("rxBytes", "txBytes", "rxPackets", "txPackets", "rxErrors", "txErrors"):
                    entry[k] = d[k]
                item["ifaces"].append(entry)
                current[(node, name)] = (up, admin, port)
                index[(node, name)] = entry
        self.prev = prev
        self.track(current)
        live = []
        for cid, link in sorted(dict(links).items()):
            ends = [index.get((link[s]["node"], link[s]["iface"])) for s in ("a", "b")]
            a, b = ({"node": link[s]["node"], "iface": link[s]["iface"],
                     "port": link[s].get("port", cable_port(link[s]["node"], link[s]["iface"])
                                         or link[s]["iface"]),
                     "up": bool(e and e["up"]), "stp": e["stp"] if e else ""}
                    for s, e in zip(("a", "b"), ends))
            live.append({"cableId": cid, "a": a, "b": b, "up": a["up"] and b["up"],
                         "txBps": ends[0]["txBps"] if ends[0] else 0,
                         "rxBps": ends[0]["rxBps"] if ends[0] else 0})
        return {**base, "nodes": nodes, "links": live, "events": list(self.events)}


sampler = Sampler()


# ---------- persistencia de la lista de cables ----------
verify_pending = False


def save_links():
    """Escritura atomica. Un fallo de disco no debe tumbar la operacion de red."""
    try:
        tmp = STATE_FILE.with_name(STATE_FILE.name + ".tmp")
        tmp.write_text(json.dumps({"lab": LAB_NAME, "links": links}, indent=1), encoding="utf-8")
        os.replace(str(tmp), str(STATE_FILE))
    except OSError as e:
        print(f"[estado] no se pudo guardar {STATE_FILE}: {e}", flush=True)


def load_links():
    try:
        data = json.loads(STATE_FILE.read_text(encoding="utf-8"))
        return {cid: l for cid, l in data["links"].items()
                if data.get("lab") == LAB_NAME
                and all(isinstance(l[s]["node"], str) and isinstance(l[s]["iface"], str)
                        for s in ("a", "b"))}
    except FileNotFoundError:
        return {}
    except (OSError, ValueError, KeyError, TypeError, AttributeError) as e:
        print(f"[estado] {STATE_FILE} ilegible, se ignora: {e}", flush=True)
        return {}


def lab_ifaces():
    """{nodo: ifaces | None (no se pudo leer)} de los nodos en marcha. Lanza si Docker falla."""
    out = {}
    for node, pid in docker_pids().items():
        if pid:
            out[node] = read_ifaces_proc(pid) or read_ifaces_exec(node)
    return out


def is_veth_pair(x, y):
    return (x.get("iflink") is not None and x.get("iflink") == y.get("ifindex")
            and y.get("iflink") == x.get("ifindex"))


def node_off(node):
    return bool(energia.NODO_RE.match(node)) and not energia.encendido(node)


def pending_link(link):
    """Cable registrado sin veth: equipo apagado, o falló al crearlo al encender."""
    return link.get("unplugged", False) or any(node_off(link[s]["node"]) for s in ("a", "b"))


def verify_link(link, lab):
    """True = el veth existe y une esos dos puertos; False = no; None = no se pudo comprobar."""
    if pending_link(link):
        return True
    ends = []
    for s in ("a", "b"):
        node, iface = link[s]["node"], link[s]["iface"]
        if node not in lab:
            return False
        if lab[node] is None:
            return None
        if iface not in lab[node]:
            return False
        ends.append(lab[node][iface])
    return is_veth_pair(*ends)


def make_link_id(a, b):
    """Mismo id que LabBridge.MakeId (C#): a, b = (nodo, puerto) ya ordenados."""
    text = f"L_{a[0]}-{a[1]}_{b[0]}-{b[1]}"
    if len(text) <= 40:
        return text
    h = 2166136261
    for ch in text:
        h = ((h ^ ord(ch)) * 16777619) & 0xFFFFFFFF
    return f"L_{h:08x}"


def adopt_links(lab):
    """Recupera veth entre nodos que no estan en la lista (archivo perdido)."""
    used = {(l[s]["node"], l[s]["iface"]) for l in links.values() for s in ("a", "b")}
    free = [(node, iface, d) for node, ifs in sorted(lab.items()) if ifs
            for iface, d in sorted(ifs.items())
            if cable_port(node, iface) and (node, iface) not in used]
    done = set()
    for node, iface, d in free:
        if (node, iface) in done:
            continue
        peers = [(n, i) for n, i, e in free if (n, i) != (node, iface) and is_veth_pair(d, e)]
        if len(peers) != 1:
            continue
        ends = sorted([(node, iface), peers[0]], key=lambda e: f"{e[0]}:{cable_port(*e)}")
        rec = []
        for n, i in ends:
            ep = {"node": n, "iface": i, "ip": None}
            if ROUTER_RE.match(n):
                ep["port"] = cable_port(n, i)
            rec.append(ep)
        cid = make_link_id(*[(n, cable_port(n, i)) for n, i in ends])
        links[cid] = {"a": rec[0], "b": rec[1], "createdAt": time.time()}
        done.update(ends)
        print(f"[estado] veth recuperado: {cid}", flush=True)


def reconcile():
    """Contrasta la lista con las interfaces reales. Si Docker no responde, se reintenta luego."""
    global verify_pending
    with lock:
        try:
            lab = lab_ifaces()
        except (ApiError, OSError, subprocess.TimeoutExpired) as e:
            verify_pending = True
            print(f"[estado] no se pudo verificar todavia: {e}", flush=True)
            return
        for cid, link in list(links.items()):
            if verify_link(link, lab) is False:
                del links[cid]
                print(f"[estado] {cid} ya no existe, se olvida", flush=True)
        adopt_links(lab)
        verify_pending = any(v is None for v in lab.values())
        save_links()


def restore_links():
    links.clear()
    links.update(load_links())
    reconcile()


def forget_if_stale(cable_id):
    """Antes del 409: si el cable guardado ya no existe (redeploy), se olvida."""
    try:
        stale = verify_link(links[cable_id], lab_ifaces()) is False
    except (ApiError, OSError, subprocess.TimeoutExpired):
        stale = False
    if stale:
        del links[cable_id]
        save_links()
    return stale


# ---------- operaciones ----------
def link_status(cable_id):
    link = links.get(cable_id)
    if not link:
        raise ApiError(404, f"cable '{cable_id}' no existe")
    sa, sb = (None if node_off(e["node"]) else iface_state(e["node"], e["iface"])
              for e in (link["a"], link["b"]))
    return {
        "cableId": cable_id,
        "a": {**link["a"], "state": sa},
        "b": {**link["b"], "state": sb},
        "up": sa == "up" and sb == "up",   # el LED se enciende solo si ambos extremos suben
    }


def plug(a, b):
    """Crea el veth entre dos equipos encendidos y deja cada extremo listo."""
    rc, out, err = run(["containerlab", "tools", "veth", "create",
                        "-a", f"{container(a['node'])}:{a['iface']}",
                        "-b", f"{container(b['node'])}:{b['iface']}"])
    if rc != 0:
        raise ApiError(500, f"veth create falló: {err or out}")

    # Estado de arranque de cada extremo: IP opcional + interfaz arriba
    for ep in (a, b):
        c = container(ep["node"])
        if ep.get("ip"):
            run(["docker", "exec", c, "ip", "addr", "add", ep["ip"], "dev", ep["iface"]])
        rc, out, err = run(["docker", "exec", c, "ip", "link", "set", ep["iface"], "up"])
        if rc != 0:
            run(["docker", "exec", container(a["node"]), "ip", "link", "del", a["iface"]])
            raise ApiError(500, f"no se pudo subir {ep['node']}:{ep['iface']}: {err or out}")
    for ep in (a, b):
        if "port" in ep:                       # router: nicN -> bridge ethN (hito 6.4)
            try:
                attach_router_port(ep)
            except ApiError:
                run(["docker", "exec", container(a["node"]), "ip", "link", "del", a["iface"]])
                raise


def create_link(body):
    cable_id = body.get("cableId")
    if not isinstance(cable_id, str) or not NAME_RE.match(cable_id):
        raise ApiError(400, "cableId inválido")
    a = parse_endpoint(body.get("a"), "a")
    b = parse_endpoint(body.get("b"), "b")
    if (a["node"], a["iface"]) == (b["node"], b["iface"]):
        raise ApiError(400, "los dos extremos no pueden ser el mismo puerto")

    with lock:
        if reinicio.active:
            raise ApiError(409, "reiniciando el laboratorio")
        if cable_id in links and not forget_if_stale(cable_id):
            raise ApiError(409, f"cable '{cable_id}' ya está conectado")
        # puertos con un cable que espera a que se encienda un equipo (no hay veth que mirar)
        waiting = {(l[s]["node"], l[s]["iface"]) for l in links.values() if pending_link(l)
                   for s in ("a", "b")}
        off = False
        for ep in (a, b):
            if node_off(ep["node"]):
                off = True
                if ep["node"] not in energia.nodos_topologia(LAB_FILE):
                    raise ApiError(500, f"veth create falló: {ep['node']} no existe")
            busy = (ep["node"], ep["iface"]) in waiting
            if busy or (not node_off(ep["node"]) and iface_state(ep["node"], ep["iface"]) is not None):
                raise ApiError(409, f"{ep['node']}:{ep['iface']} ya existe (puerto ocupado)")
        if not off:
            plug(a, b)
        links[cable_id] = {"a": a, "b": b, "createdAt": time.time()}
        save_links()
        sampler.invalidate()
    notify_switches(links.get(cable_id, {"a": a, "b": b}), True)   # fuera del lock
    return link_status(cable_id)     # tras el aviso: un puerto en shutdown ya figura caído


def delete_link(cable_id):
    with lock:
        link = links.get(cable_id)
        if not link:
            raise ApiError(404, f"cable '{cable_id}' no existe")
        # Borrar un extremo del veth elimina también el otro
        for ep in (link["a"], link["b"]):
            if not node_off(ep["node"]) and iface_state(ep["node"], ep["iface"]) is not None:
                run(["docker", "exec", container(ep["node"]), "ip", "link", "del", ep["iface"]])
                break
        del links[cable_id]
        save_links()
        sampler.invalidate()
    notify_switches(link, False)
    return {"cableId": cable_id, "deleted": True}


def list_nodes():
    rc, out, err = run(["docker", "ps", "-a",
                        "--filter", f"label=containerlab={LAB_NAME}",
                        "--format", "{{.Names}}\t{{.State}}"])
    if rc != 0:
        raise ApiError(500, f"docker ps falló: {err}")
    prefix = f"clab-{LAB_NAME}-"
    nodes = []
    for line in out.splitlines():
        name, _, state = line.partition("\t")
        node = name[len(prefix):] if name.startswith(prefix) else name
        nodes.append({"node": node, "container": name, "state": state,
                      "power": energia.estado(node) if energia.NODO_RE.match(node) else "on",
                      "reserva": node in energia.RESERVA})
    return sorted(nodes, key=lambda n: n["reserva"])


def lab_cmd(action):
    with lock:
        if action == "deploy":
            cmd = ["containerlab", "deploy", "-t", str(LAB_FILE)]
        else:
            cmd = ["containerlab", "destroy", "-t", str(LAB_FILE), "--cleanup"]
            links.clear()
            save_links()
        rc, out, err = run(cmd, timeout=DEPLOY_TIMEOUT)
        if rc == 0 and action == "deploy":        # tras el deploy arrancan todos: apagar los que toca
            energia.aplicar(energia.nodos_topologia(LAB_FILE), LAB_FILE.parent / "ios_state",
                            run=energia_run)
        sampler.pids_at = None
        sampler.invalidate()
        if rc != 0:
            raise ApiError(500, f"containerlab {action} falló: {err or out}")
        return {"lab": LAB_NAME, "action": action, "ok": True}


# ---------- encendido y apagado de equipos ----------
CONSOLE_STATE = LAB_FILE.parent / "ios_state"


def energia_run(args, timeout=CMD_TIMEOUT):
    return run(["docker", *args], timeout=timeout)


def notify_console(msg):
    """Aviso a console_server (si no corre, el estado igual está en power_state.json).
    True = contestó; None = no está en marcha; False = está pero no contestó."""
    try:
        with socket.create_connection(CONSOLE_CTRL, timeout=1) as s:
            s.sendall((msg + "\n").encode("ascii"))
            s.settimeout(2)
            return True if s.recv(100) else False
    except OSError as e:
        print(f"[energía] aviso '{msg}' sin console_server ({e.__class__.__name__})", flush=True)
        return None if isinstance(e, ConnectionRefusedError) else False


def power_node(node):
    if PC_RE.match(node):
        raise ApiError(400, "las PCs no se apagan desde aquí (solo switches, routers y servidores)")
    if not energia.NODO_RE.match(node) or node not in energia.nodos_topologia(LAB_FILE):
        raise ApiError(404, f"equipo desconocido: '{node[:40]}'")
    return node


def node_lock_of(node):
    with lock:
        return power_locks.setdefault(node, threading.Lock())


def power_json(node, running=None):
    """running = situación real del contenedor; sin una operación en curso, manda la verdad."""
    power = energia.estado(node)
    if running is not None and not node_lock_of(node).locked() and running != (power != "off"):
        power = "on" if running else "off"
    return {"node": node, "on": power != "off", "power": power, "reserva": node in energia.RESERVA}


def node_links(node):
    return [l for l in list(links.values()) if node in (l["a"]["node"], l["b"]["node"])]


def power_off(node, running):
    with lock:                       # espera a un POST /links en curso; después ya lo ve apagado
        energia.guardar(node, False)
        sampler.invalidate()
    notify_console(f"power {node} off")           # las consolas quedan mudas ANTES de parar
    if running:
        rc, out, err = energia_run(["stop", "-t", "0", container(node)])
        if rc != 0:
            energia.guardar(node, True)
            notify_console(f"power {node} on")
            raise ApiError(500, f"no se pudo apagar {node}: {err or out}")
    energia.restablecer_config(node, CONSOLE_STATE)          # lo no guardado se pierde
    for link in node_links(node):
        notify_switches(link, False)              # %LINK abajo en los vecinos encendidos


def wait_frr(node):
    """Espera (con tope) a que zebra y ospfd respondan; solo bloquea a quien enciende este nodo."""
    end = time.monotonic() + FRR_WAIT
    while True:
        try:
            rc, out, _ = energia_run(["exec", container(node), "vtysh", "-c", "show daemons"], timeout=5)
        except subprocess.TimeoutExpired:
            rc, out = 1, ""
        if rc == 0 and {"zebra", "ospfd"} <= set(out.split()):
            return True
        if time.monotonic() >= end:
            print(f"[energía] {node}: FRR no respondió en {FRR_WAIT:.0f} s", flush=True)
            return False
        time.sleep(0.5)


def try_plug(cable_id, link):
    """Crea el veth de un cable registrado (con `lock` tomado). False si falla."""
    a, b = link["a"], link["b"]
    try:
        if iface_state(a["node"], a["iface"]) is None:
            plug(a, b)
    except (ApiError, subprocess.TimeoutExpired) as e:
        print(f"[energía] cable {cable_id} no restaurado: {e}", flush=True)
        link["unplugged"] = True
        return False
    link.pop("unplugged", None)
    return True


def retry_cables(cable_ids):
    """En segundo plano, con un número fijo de intentos."""
    waiting = list(cable_ids)
    for delay in RETRY_DELAYS:
        time.sleep(delay)
        done = []
        with lock:
            for cid in list(waiting):
                link = links.get(cid)
                if not link or not link.get("unplugged") or any(
                        node_off(link[s]["node"]) for s in ("a", "b")):
                    waiting.remove(cid)          # borrado, ya creado o equipo apagado otra vez
                elif try_plug(cid, link):
                    waiting.remove(cid)
                    done.append(link)
            if done:
                save_links()
                sampler.invalidate()
        for link in done:
            notify_switches(link, True)
        if not waiting:
            return
    print(f"[energía] sin más reintentos para: {', '.join(waiting)}", flush=True)


def power_on(node, running):
    """Enciende y devuelve los cableId que no se pudieron crear."""
    if not running:
        if energia.encendido(node):               # se paró sin pedirlo (reinicio de Docker)
            energia.guardar(node, False)
            notify_console(f"power {node} off")
        # un apagado interrumpido pudo no llegar a descartar lo no guardado
        energia.restablecer_config(node, CONSOLE_STATE)
        rc, out, err = energia_run(["start", container(node)])
        if rc != 0:
            raise ApiError(500, f"no se pudo encender {node}: {err or out}")
    if energia.ROUTER_RE.match(node):
        energia_run(["exec", container(node), "sh", "-c", energia.LIMPIEZA_ROUTER])
    if energia.es_frr(LAB_FILE, node):
        wait_frr(node)                            # antes de que nadie aplique la startup-config
    plugged, failed = [], []
    with lock:
        for cid, link in list(links.items()):     # cables que siguen enchufados
            ends = (link["a"]["node"], link["b"]["node"])
            if node not in ends or any(n != node and node_off(n) for n in ends):
                continue
            if try_plug(cid, link):
                plugged.append(link)
            else:
                failed.append(cid)
        energia.guardar(node, True, energia.ARRANQUE)
        save_links()
        sampler.pids_at = None
        sampler.invalidate()
    notify_console(f"power {node} on")            # consolas: arranque y startup-config
    for link in plugged:
        notify_switches(link, True)
    if failed:
        threading.Thread(target=retry_cables, args=(failed,), daemon=True).start()
    return failed


def get_power(node):
    node = power_node(node)
    return power_json(node, energia.situacion(node, run=energia_run))


def set_power(node, body):
    node = power_node(node)
    on = body.get("on") if isinstance(body, dict) else None
    if not isinstance(on, bool):
        raise ApiError(400, "'on' debe ser true o false")
    with node_lock_of(node):
        running = energia.situacion(node, run=energia_run)
        if running is None:
            raise ApiError(409, f"{node} no existe en Docker (¿laboratorio sin desplegar?)")
        changed = not (energia.encendido(node) == on and running == on)
        failed = []
        if changed:
            if on:
                failed = power_on(node, running)
            else:
                power_off(node, running)
            print(f"[energía] {node} -> {'on' if on else 'off'}", flush=True)
        elif on:
            failed = [c for c, l in list(links.items())
                      if l.get("unplugged") and node in (l["a"]["node"], l["b"]["node"])]
        return {**power_json(node), "changed": changed, "failedCables": failed}


def reconcile_node(node, only_off=False):
    """Deja el contenedor como dice power_state.json (p. ej. tras reiniciarse Docker)."""
    with node_lock_of(node):
        running = energia.situacion(node, run=energia_run)
        want = energia.encendido(node)
        if running is None or running == want or (only_off and want):
            return
        print(f"[energía] {node}: estaba {'en marcha' if running else 'parado'}, "
              f"se {'enciende' if want else 'apaga'}", flush=True)
        if want:
            power_on(node, running)
        else:
            power_off(node, running)


def reconcile_power(nodes=None, only_off=False):
    try:
        for node in nodes if nodes is not None else energia.nodos_topologia(LAB_FILE):
            if energia.NODO_RE.match(node):
                try:
                    reconcile_node(node, only_off)
                except (ApiError, OSError, subprocess.TimeoutExpired) as e:
                    print(f"[energía] {node}: no se pudo reconciliar: {e}", flush=True)
    except OSError as e:
        print(f"[energía] no se pudo reconciliar: {e}", flush=True)


def stop_strays(nodes):
    """Vigilancia desde /status: Docker arrancó solo algo que está apagado."""
    if not stray_lock.acquire(blocking=False):
        return
    try:
        reconcile_power(nodes, only_off=True)
    finally:
        stray_lock.release()


# ---------- IP Configuration de las PCs (hito 6.5) ----------
def pc_executor(node):
    """Ejecutor de pc_cmd para el contenedor (las pruebas lo sustituyen)."""
    return PCDockerExec(container(node), timeout=PC_DHCP_TIMEOUT)


def pc_node(n):
    if not PC_N_RE.match(n) or not 1 <= int(n) <= 99:
        raise ApiError(400, "número de PC inválido")
    return f"pc{int(n)}"


def pc_lock(node):
    with lock:
        return pc_locks.setdefault(node, threading.Lock())


def pc_config_json(node, cfg):
    if not cfg["exists"]:
        raise ApiError(404, f"{node}: no responde o no tiene eth1 (¿laboratorio apagado?)")
    return {
        "node": node,
        "hostname": node.upper(),
        "mode": "dhcp" if cfg["dhcp"] else "static",
        "ip": cfg["ip"],
        "mask": cfg["mask"],
        "prefix": cfg["prefix"],
        "gateway": cfg["gateway"],
        "dns": cfg["dns"][0] if cfg["dns"] else None,
        "dnsServers": cfg["dns"],
        "mac": cfg["mac"],
        "connected": cfg["connected"],     # carrier de eth1 = hay camino de cable
        "exists": True,
    }


def pc_get_ipconfig(n):
    node = pc_node(n)
    s = PCSession(node, executor=pc_executor(node))
    with pc_lock(node):
        cfg = asyncio.run(s.get_config_async())
    return pc_config_json(node, cfg)


def _text(body, key):
    v = body.get(key)
    if v is None:
        return ""
    if not isinstance(v, str) or len(v) > 40:
        raise ApiError(400, f"'{key}' debe ser texto")
    return v.strip()


def pc_set_ipconfig(n, body):
    node = pc_node(n)
    if not isinstance(body, dict):
        raise ApiError(400, "se esperaba un objeto JSON")
    mode = body.get("mode")
    if mode not in ("static", "dhcp"):
        raise ApiError(400, "mode debe ser 'static' o 'dhcp'")
    s = PCSession(node, executor=pc_executor(node))
    with pc_lock(node):
        if mode == "static":
            try:
                s.set_static(_text(body, "ip"), _text(body, "mask"),
                             _text(body, "gateway"), _text(body, "dns"))
            except ValueError as e:                   # texto de PT: "Invalid IP Address."
                raise ApiError(400, str(e))
        else:
            s.set_dhcp(request=True)

        async def apply_and_read():
            results = await s.apply_pending_async()
            return results, await s.get_config_async()
        results, cfg = asyncio.run(apply_and_read())
    config = pc_config_json(node, cfg)
    if mode == "static":
        ok, msg = True, "Configuration applied."
    else:
        rc, out = results[-1][1], results[-1][2]       # el último es udhcpc
        ok = rc == 0 and "obtained" in out
        if ok:
            msg = "DHCP request successful."
        elif not cfg["connected"]:
            msg = "DHCP failed. Media disconnected."
        else:
            msg = "DHCP failed. No DHCP server responded."
    print(f"[6.5] {node} ipconfig {mode} -> {msg} ip={config['ip']}", flush=True)
    return {"ok": ok, "message": msg, "config": config}


# ---------- Web Browser de las laptops (servicios S1) ----------
def wget_error(err):
    e = err.lower()
    if "bad address" in e:
        return "Host Name Unresolved"
    m = re.search(r"server returned error: http/1\.[01] (\d{3}[^\r\n]*)", e)
    if m:
        return m.group(1).strip().title().replace("Http", "HTTP")
    if "connection refused" in e:
        return "Connection refused"
    return "Request Timeout"          # timed out, no route to host, network unreachable...


def pc_http(n, body):
    node = pc_node(n)
    url = body.get("url") if isinstance(body, dict) else None
    if not isinstance(url, str):
        raise ApiError(400, "'url' requerido")
    url = url.strip()
    if "://" not in url:
        url = "http://" + url                  # como un navegador: "web.lab" -> http://web.lab
    if not URL_RE.match(url):
        raise ApiError(400, "URL no válida (solo http://nombre[:puerto]/ruta)")
    try:
        rc, out, err = run(["docker", "exec", container(node), "wget", "-qO-",
                            "-T", str(HTTP_TIMEOUT), url], timeout=CMD_TIMEOUT)
    except subprocess.TimeoutExpired:
        rc, out, err = 1, "", "timed out"
    if rc == 0:
        res = {"ok": True, "url": url, "body": out[:HTTP_MAX], "truncated": len(out) > HTTP_MAX}
    else:
        res = {"ok": False, "url": url, "error": wget_error(err), "detail": err[-300:]}
    print(f"[svc] {node} GET {url} -> {'OK' if rc == 0 else res['error']}", flush=True)
    return res


# ---------- rutas ----------
def status(query):
    sample = sampler.sample()
    if sampler.stray and not reinicio.active:
        nodes, sampler.stray = sorted(sampler.stray), set()
        threading.Thread(target=stop_strays, args=(nodes,), daemon=True).start()
    if "1" in urllib.parse.parse_qs(query).get("todos", []):
        return sample
    # copia filtrada: la caché del Sampler queda entera
    return {**sample, "nodes": [n for n in sample["nodes"] if not n.get("reserva")]}


reinicio = reset_lab.Reinicio(sys.modules[__name__])


def route(method, parts, body, query=""):
    if parts == ["reset"]:
        if method == "GET":
            return 200, reinicio.status()
        if method == "POST":
            if not reinicio.start():
                raise ApiError(409, reinicio.motivo)
            return 202, reinicio.status()
    if reinicio.active and (method != "GET" or parts[:1] == ["pcs"]):
        raise ApiError(409, "reiniciando el laboratorio")
    if method == "GET" and parts == ["health"]:
        return 200, {"ok": True, "lab": LAB_NAME, "links": len(links)}
    if (verify_pending and parts[:1] in (["links"], ["status"]) and not lock.locked()
            and not reinicio.active):
        reconcile()
    if method == "GET" and parts == ["cables"]:          # lista sin Docker (CDP)
        return 200, {"links": [{"cableId": c, "a": l["a"], "b": l["b"]}
                              for c, l in list(links.items()) if not pending_link(l)]}
    if parts[:1] == ["devices"] and len(parts) == 3 and parts[2] == "power":
        if method == "GET":
            return 200, get_power(parts[1])
        if method == "POST":
            return 200, set_power(parts[1], body)
    if method == "GET" and parts == ["status"]:
        return 200, status(query)
    if method == "GET" and parts == ["nodes"]:
        return 200, {"nodes": list_nodes()}
    if parts[:1] == ["links"]:
        if method == "GET" and len(parts) == 1:
            return 200, {"links": [link_status(c) for c in list(links)]}
        if method == "GET" and len(parts) == 2:
            return 200, link_status(parts[1])
        if method == "POST" and len(parts) == 1:
            return 201, create_link(body)
        if method == "DELETE" and len(parts) == 2:
            return 200, delete_link(parts[1])
    if parts[:1] == ["pcs"] and len(parts) == 3 and parts[2] == "ipconfig":
        if method == "GET":
            return 200, pc_get_ipconfig(parts[1])
        if method == "POST":
            return 200, pc_set_ipconfig(parts[1], body)
    if parts[:1] == ["pcs"] and len(parts) == 3 and parts[2] == "http" and method == "POST":
        return 200, pc_http(parts[1], body)
    if method == "POST" and parts in (["lab", "deploy"], ["lab", "destroy"]):
        return 200, lab_cmd(parts[1])
    raise ApiError(404, f"ruta no encontrada: {method} /{'/'.join(parts)}")


LOOPBACK = ("127.0.0.1", "::1", "::ffff:127.0.0.1")


class Handler(BaseHTTPRequestHandler):
    def log_message(self, fmt, *args):
        if self.path.split("?")[0] == "/status" and len(args) > 1 and str(args[1]) == "200":
            return                                   # se consulta cada 2 s: no llenar la consola
        print(f"[{time.strftime('%H:%M:%S')}] {self.address_string()} {fmt % args}", flush=True)

    def _reply(self, status, obj):
        data = json.dumps(obj, ensure_ascii=False).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def _read_json(self):
        n = int(self.headers.get("Content-Length") or 0)
        if n == 0:
            return {}
        try:
            return json.loads(self.rfile.read(n).decode("utf-8"))
        except ValueError:
            raise ApiError(400, "JSON inválido")

    def _solo_local(self):
        """/reset: desde este equipo, con la cabecera propia y nunca desde una página web."""
        ip = self.client_address[0]
        if ip not in LOOPBACK and ip != self.connection.getsockname()[0]:
            raise ApiError(403, "/reset solo se admite desde este equipo (127.0.0.1)")
        if self.headers.get("Origin") is not None:
            raise ApiError(403, "/reset no se admite desde un navegador")
        if not self.headers.get("X-RedesVR-Reset"):
            raise ApiError(403, "falta la cabecera X-RedesVR-Reset")

    def _handle(self, method):
        try:
            path, _, query = self.path.partition("?")
            parts = [p for p in path.split("/") if p]
            if method != "GET" and self.headers.get("Origin") is not None:
                raise ApiError(403, "no se admiten cambios desde una página web")
            if parts[:1] == ["reset"]:
                self._solo_local()
            body = self._read_json() if method == "POST" else {}
            status, obj = route(method, parts, body, query)
        except ApiError as e:
            status, obj = e.status, {"error": e.message}
        except subprocess.TimeoutExpired:
            status, obj = 504, {"error": "un comando excedió el tiempo límite"}
        except Exception as e:  # no tumbar el servicio por un error inesperado
            status, obj = 500, {"error": f"error interno: {e}"}
        self._reply(status, obj)

    def do_GET(self):
        self._handle("GET")

    def do_POST(self):
        self._handle("POST")

    def do_DELETE(self):
        self._handle("DELETE")


if __name__ == "__main__":
    if os.geteuid() != 0:
        sys.exit("Ejecuta con sudo:  sudo python3 bridge_api.py")
    print(f"REDES-VR bridge API en http://{HOST}:{PORT}  (lab '{LAB_NAME}')", flush=True)
    server = ThreadingHTTPServer((HOST, PORT), Handler)   # primero el puerto: un solo bridge
    links.update(load_links())     # reconcile_power necesita saber qué cables había
    reinicio.al_arrancar()         # repite un reinicio cortado o repone energía y cables
    server.serve_forever()
