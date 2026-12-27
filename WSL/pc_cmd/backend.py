"""Traduccion a comandos BusyBox (argv, sin shell) y ejecutores.

Un comando es ``Command(argv, input)``; ``input`` (str o None) se manda por
stdin (lo usa ``tee`` para escribir archivos sin shell).
"""
import asyncio
import collections
import ipaddress
import re
import subprocess

Command = collections.namedtuple("Command", "argv input")
Command.__new__.__defaults__ = (None,)

MODE_FILE = "/etc/pc-cmd.mode"      # "static" | "dhcp"
RESOLV_FILE = "/etc/resolv.conf"

_NAME_RE = re.compile(r"^[A-Za-z0-9][A-Za-z0-9_.-]{0,62}$")
_HOST_RE = re.compile(r"^[A-Za-z0-9]([A-Za-z0-9.-]{0,252})$")


def validate_name(name, what="nombre"):
    if not isinstance(name, str) or not _NAME_RE.match(name):
        raise ValueError("%s no valido: %r" % (what, name))
    return name


def validate_target(target):
    """Destino de ping/tracert/nslookup: IPv4 o nombre DNS (nunca opciones)."""
    if not isinstance(target, str) or not _HOST_RE.match(target):
        return False
    return True


# --------------------------------------------------------------------------
# Validacion de IP Configuration (lo que escribe el alumno en la UI)
# --------------------------------------------------------------------------
def _ipv4(text):
    try:
        ip = ipaddress.IPv4Address(text.strip())
    except (ipaddress.AddressValueError, AttributeError, ValueError):
        return None
    return ip


def mask_to_prefix(mask):
    """'255.255.255.0' | '/24' | '24' -> 24.  ValueError si no es contigua."""
    m = str(mask).strip()
    if m.startswith("/"):
        m = m[1:]
    if m.isdigit():
        p = int(m)
        if 0 < p <= 32:
            return p
        raise ValueError("Invalid Subnet Mask.")
    ip = _ipv4(m)
    if ip is None:
        raise ValueError("Invalid Subnet Mask.")
    bits = int(ip)
    inv = (~bits) & 0xFFFFFFFF
    if bits == 0 or (inv & (inv + 1)) != 0:
        raise ValueError("Invalid Subnet Mask.")
    return bin(bits).count("1")


def prefix_to_mask(prefix):
    return str(ipaddress.IPv4Network("0.0.0.0/%d" % prefix).netmask)


def validate_static(ip, mask, gateway="", dns=""):
    """Devuelve (ip, prefix, gateway|None, dns|None) o ValueError (texto PT)."""
    addr = _ipv4(ip or "")
    if addr is None or addr.is_unspecified or addr.is_multicast \
            or addr.is_loopback or str(addr) == "255.255.255.255":
        raise ValueError("Invalid IP Address.")
    prefix = mask_to_prefix(mask)
    net = ipaddress.IPv4Network("%s/%d" % (addr, prefix), strict=False)
    if prefix < 31 and addr in (net.network_address, net.broadcast_address):
        raise ValueError("The combination of IP address and subnet mask "
                         "is invalid.")
    gw = None
    if gateway and str(gateway).strip():
        g = _ipv4(gateway)
        if g is None or g.is_unspecified or g.is_multicast:
            raise ValueError("Invalid Default Gateway.")
        if g not in net:          # hito 6.5: como la ventana IP Configuration
            raise ValueError("Default Gateway is not in the same network.")
        gw = str(g)
    dn = None
    if dns and str(dns).strip():
        d = _ipv4(dns)
        if d is None or d.is_unspecified or d.is_multicast:
            raise ValueError("Invalid DNS Server.")
        dn = str(d)
    return str(addr), prefix, gw, dn


# --------------------------------------------------------------------------
# Backend: arma los argv de BusyBox
# --------------------------------------------------------------------------
class BusyBoxBackend(object):
    def __init__(self, interface="eth1", hostname=None):
        self.dev = validate_name(interface, "interfaz")
        # servicios S1: el nombre se manda en el DHCP (opcion 12) y dnsmasq lo
        # registra en la zona lab (nslookup pc1.lab)
        self.hostname = validate_name(hostname, "hostname") if hostname else None

    # --- lecturas ---------------------------------------------------------
    def addr_show(self):
        return Command(["ip", "addr", "show", "dev", self.dev])

    def route_show(self):
        return Command(["ip", "route", "show"])

    def read_file(self, path):
        return Command(["cat", path])

    def neigh_show(self):
        return Command(["ip", "neigh", "show", "dev", self.dev])

    def neigh_flush(self):
        return Command(["ip", "neigh", "flush", "dev", self.dev])

    def ping(self, target, timeout_s=1, size=32):
        return Command(["ping", "-c", "1", "-W", str(int(timeout_s)),
                        "-s", str(int(size)), target])

    def traceroute_hop(self, target, hop, timeout_s=1):
        return Command(["traceroute", "-n", "-f", str(hop), "-m", str(hop),
                        "-q", "3", "-w", str(int(timeout_s)), target])

    def nslookup(self, name, server=None, extended=True):
        argv = ["nslookup"]
        if extended:
            argv += ["-timeout=2", "-retry=1"]
        argv.append(name)
        if server:
            argv.append(server)
        return Command(argv)

    def netstat(self, all_=False):
        return Command(["netstat", "-tan" if all_ else "-tn"])

    # --- escrituras (IP Configuration) ------------------------------------
    def write_file(self, path, content):
        return Command(["tee", path], content)

    def stop_dhcp(self):
        return Command(["killall", "-q", "udhcpc"])

    def flush_ipv4(self):
        return Command(["ip", "-4", "addr", "flush", "dev", self.dev])

    def static_commands(self, ip, prefix, gateway=None, dns=None):
        cmds = [self.stop_dhcp(), self.flush_ipv4(),
                Command(["ip", "addr", "add", "%s/%d" % (ip, prefix),
                         "dev", self.dev])]
        if gateway:
            # "replace" tambien reemplaza la ruta por defecto de gestion (eth0)
            cmds.append(Command(["ip", "route", "replace", "default", "via",
                                 gateway, "dev", self.dev]))
        else:
            cmds.append(Command(["ip", "route", "del", "default"]))
        cmds.append(self.write_file(RESOLV_FILE,
                                    "nameserver %s\n" % dns if dns else ""))
        cmds.append(self.write_file(MODE_FILE, "static\n"))
        return cmds

    def udhcpc(self):
        # -n: salir si no hay lease, -q: salir al obtenerlo, -f: primer plano
        # -t 8 -T 2 (~16 s): tras enchufar el cable el puerto tarda ~8 s en reenviar
        # (STP) y por el relay la oferta añade 2-4 s. Unity espera 20 s (LabBridge 25 s).
        argv = ["udhcpc", "-i", self.dev, "-f", "-n", "-q", "-t", "8", "-T", "2"]
        if self.hostname:
            argv += ["-x", "hostname:" + self.hostname]
        return Command(argv)

    def dhcp_commands(self, request=True):
        cmds = [self.stop_dhcp(), self.flush_ipv4(),
                Command(["ip", "route", "del", "default"]),
                self.write_file(RESOLV_FILE, ""),
                self.write_file(MODE_FILE, "dhcp\n")]
        if request:
            cmds.append(self.udhcpc())
        return cmds

    def release_commands(self):
        return [self.stop_dhcp(), self.flush_ipv4(),
                Command(["ip", "route", "del", "default", "dev", self.dev]),
                self.write_file(RESOLV_FILE, "")]


# --------------------------------------------------------------------------
# Ejecutores
# --------------------------------------------------------------------------
class DockerExecExecutor(object):
    """``docker exec [-i] <contenedor> argv...`` sin shell en el host.

    ``run``/``run_async`` devuelven ``(rc, salida)`` con stderr mezclado.
    """

    def __init__(self, container, docker="docker", timeout=60):
        self.container = validate_name(container, "contenedor")
        self.docker = docker
        self.timeout = timeout

    def _argv(self, argv, has_input):
        if not argv or not all(isinstance(a, str) for a in argv):
            raise ValueError("argv invalido: %r" % (argv,))
        base = [self.docker, "exec"]
        if has_input:
            base.append("-i")
        return base + [self.container] + list(argv)

    def run(self, argv, input=None):
        full = self._argv(argv, input is not None)
        try:
            p = subprocess.run(full, input=input, stdout=subprocess.PIPE,
                               stderr=subprocess.STDOUT,
                               universal_newlines=True, timeout=self.timeout)
        except subprocess.TimeoutExpired:
            return 124, ""
        except OSError as exc:
            return 127, str(exc)
        return p.returncode, p.stdout or ""

    async def run_async(self, argv, input=None):
        full = self._argv(argv, input is not None)
        try:
            proc = await asyncio.create_subprocess_exec(
                *full,
                stdin=asyncio.subprocess.PIPE if input is not None else None,
                stdout=asyncio.subprocess.PIPE,
                stderr=asyncio.subprocess.STDOUT)
        except OSError as exc:
            return 127, str(exc)
        data = input.encode() if input is not None else None
        try:
            out, _ = await asyncio.wait_for(proc.communicate(data),
                                            self.timeout)
        except asyncio.TimeoutError:
            proc.kill()
            await proc.wait()
            return 124, ""
        return proc.returncode, out.decode(errors="replace")


class RecordingExecutor(object):
    """Para pruebas: guarda los comandos y responde con ``responder``.

    ``responder(argv, input) -> (rc, salida)``; por defecto (0, "").
    """

    def __init__(self, responder=None):
        self.calls = []
        self.responder = responder

    def run(self, argv, input=None):
        self.calls.append(Command(list(argv), input))
        if self.responder:
            return self.responder(list(argv), input)
        return 0, ""

    async def run_async(self, argv, input=None):
        return self.run(argv, input)
