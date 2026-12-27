"""ping y traceroute desde el router con salida IOS (hito 6.4).

La sesión solo PREPARA el trabajo (IOSRouterSession.take_job()); quien integra
(console_server.py) ejecuta el argv en el contenedor de forma asíncrona y pasa la
salida a format_ping / format_traceroute. Comandos de BusyBox (alpine) o iputils.
"""
import re

PING_COUNT = 5
PING_SIZE = 100           # bytes del datagrama IP
PING_TIMEOUT = 2          # "timeout is 2 seconds", como IOS
TRACE_MAX_HOPS = 10       # IOS usa 30; en el laboratorio sobran 10 (y no bloquea minutos)
TRACE_PROBES = 3
TRACE_WAIT = 1


def ping_header(ip, count=PING_COUNT, size=PING_SIZE, timeout=PING_TIMEOUT, source=None):
    head = ("Type escape sequence to abort.\n"
            "Sending %d, %d-byte ICMP Echos to %s, timeout is %d seconds:" % (count, size, ip, timeout))
    return head + ("\nPacket sent with a source address of %s" % source if source else "")


def ping_argv(ip, count=PING_COUNT, size=PING_SIZE, timeout=PING_TIMEOUT, source=None):
    # 'size' es el datagrama IP: datos + 8 ICMP + 20 IP; -w = plazo total
    wait = max(1, timeout)
    argv = ["ping", "-n", "-c", str(count), "-s", str(size - 28), "-W", str(wait),
            "-w", str(count * wait + 1)]
    return argv + (["-I", source] if source else []) + [ip]


def ping_timeout(count=PING_COUNT, timeout=PING_TIMEOUT):
    return count * max(1, timeout) + 5


_REPLY = re.compile(r"(?:seq|icmp_seq)=(\d+).*?time[=<]([\d.]+)\s*ms")

_UNREACH = re.compile(r"icmp_seq=(\d+) (?:Packet filtered|Destination \S+(?: \S+)? (?:Unreachable|Prohibited))")


def format_ping(output, count=PING_COUNT):
    """Salida de ping de Linux -> '!!!!!' + 'Success rate is ...' de IOS."""
    got = {}
    for m in _REPLY.finditer(output):
        got.setdefault(int(m.group(1)), float(m.group(2)))
    base = 1 if "icmp_seq=" in output else 0                # iputils numera desde 1, BusyBox desde 0
    bad = {int(m.group(1)) for m in _UNREACH.finditer(output)}   # 'U' como IOS (ACL, sin ruta)
    marks = "".join("!" if base + i in got else "U" if base + i in bad else "." for i in range(count))
    sent = re.search(r"(\d+) packets transmitted", output)
    if bad and not got and sent and int(sent.group(1)) < count:     # iputils corta al primer error
        marks = "U" * count
    ok = marks.count("!")
    line = "Success rate is %d percent (%d/%d)" % (ok * 100 // count, ok, count)
    if ok:
        t = [got[base + i] for i in range(count) if base + i in got]
        line += ", round-trip min/avg/max = %d/%d/%d ms" % tuple(max(1, round(v)) for v in (min(t), sum(t) / len(t), max(t)))   # IOS: mínimo 1 ms
    return marks + "\n" + line


def trace_header(ip):
    return "Type escape sequence to abort.\nTracing the route to %s" % ip


def trace_argv(ip):
    return ["traceroute", "-n", "-q", str(TRACE_PROBES), "-w", str(TRACE_WAIT),
            "-m", str(TRACE_MAX_HOPS), ip]


def trace_timeout():
    return TRACE_MAX_HOPS * TRACE_PROBES * TRACE_WAIT + 10


_HOP = re.compile(r"^\s*(\d+)\s+(.*)$")
_IP = re.compile(r"^\d{1,3}(?:\.\d{1,3}){3}$")


def format_traceroute(output, dest):
    """Salida de traceroute de Linux -> saltos con el formato de IOS ('  1 10.0.0.1 0 msec ...')."""
    lines = []
    for raw in output.splitlines():
        m = _HOP.match(raw)
        if not m or raw.lstrip().startswith("traceroute"):
            continue
        hop, rest = int(m.group(1)), m.group(2).split()
        ip, probes, i = None, [], 0
        while i < len(rest):
            tok = rest[i]
            if tok == "*":
                probes.append("*")
            elif _IP.match(tok):
                ip = ip or tok
            elif i + 1 < len(rest) and rest[i + 1] == "ms":
                try:
                    probes.append("%d msec" % round(float(tok)))
                except ValueError:
                    pass
                i += 1
            i += 1
        cells = "".join("%-9s " % p if p != "*" else "  *       " for p in probes).rstrip()
        lines.append("  %-3d %-15s %s" % (hop, ip or "", cells) if ip else "  %-3d %s" % (hop, cells.strip()))
        if ip == dest:
            break
    return "\n" + "\n".join(lines)            # IOS deja una línea en blanco tras la cabecera
