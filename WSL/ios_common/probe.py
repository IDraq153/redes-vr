"""ping / traceroute con salida IOS desde un equipo emulado.

La sesión solo PREPARA el trabajo {"argv", "timeout", "format"}; quien integra ejecuta
el argv en el contenedor y pasa la salida a job["format"]. (Misma idea que
ios_router/probe.py; copia aquí para que ios_sim no dependa del paquete del router.)
"""
import re

COUNT, WAIT, HOPS, PROBES = 5, 2, 10, 3
_REPLY = re.compile(r"(?:icmp_seq|seq)=(\d+).*?time[=<]([\d.]+)\s*ms")
_IP = re.compile(r"^\d{1,3}(?:\.\d{1,3}){3}$")


def ping_header(ip):
    return ("Type escape sequence to abort.\n"
            "Sending %d, 100-byte ICMP Echos to %s, timeout is %d seconds:" % (COUNT, ip, WAIT))


def format_ping(output):
    got = {}
    for m in _REPLY.finditer(output):
        got.setdefault(int(m.group(1)), float(m.group(2)))
    base = 1 if "icmp_seq=" in output else 0          # iputils desde 1, BusyBox desde 0
    marks = "".join("!" if base + i in got else "." for i in range(COUNT))
    ok = marks.count("!")
    line = "Success rate is %d percent (%d/%d)" % (ok * 100 // COUNT, ok, COUNT)
    if ok:
        t = [got[base + i] for i in range(COUNT) if base + i in got]
        line += ", round-trip min/avg/max = %d/%d/%d ms" % tuple(max(1, round(v)) for v in (min(t), sum(t) / len(t), max(t)))   # IOS: mínimo 1 ms
    return marks + "\n" + line


def ping_job(ip):
    return {"argv": ["ping", "-n", "-c", str(COUNT), "-s", "72", "-W", str(WAIT),
                     "-w", str(COUNT * WAIT + 1), ip],
            "timeout": COUNT * WAIT + 5, "format": format_ping}


def format_traceroute(output, dest):
    lines = []
    for raw in output.splitlines():
        parts = raw.split()
        if not parts or not parts[0].isdigit():
            continue
        hop, ip, cells = int(parts[0]), None, []
        for i, tok in enumerate(parts[1:], 1):
            if tok == "*":
                cells.append("*")
            elif _IP.match(tok):
                ip = ip or tok
            elif tok == "ms":
                try:
                    cells.append("%d msec" % round(float(parts[i - 1])))
                except ValueError:
                    pass
        text = "    ".join(cells)
        lines.append("  %-3d %-15s %s" % (hop, ip, text) if ip else "  %-3d %s" % (hop, text))
        if ip == dest:
            break
    return "\n".join(lines)


def trace_job(ip):
    return {"argv": ["traceroute", "-n", "-q", str(PROBES), "-w", "1", "-m", str(HOPS), ip],
            "timeout": HOPS * PROBES + 10, "format": lambda out: format_traceroute(out, ip)}
