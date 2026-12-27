"""Servicios de red REALES entre contenedores: vty (telnet/ssh), syslog y NTP.

Todo son argv para `docker exec` (solo BusyBox y, si existe, socat) y funciones puras
que interpretan su salida. Los datos variables van como parámetros posicionales de sh,
nunca dentro del guion (sin inyección).

vty: el equipo destino deja un escucha TCP mínimo en 22/23 que solo responde con su
nombre de nodo; el origen conecta desde SU contenedor. Si conecta, la red (rutas, VLAN,
ACL, access-class) lo permite de verdad y console_server abre la sesión IOS de ese nodo.
El transporte NO es telnet/SSH real: no hay cifrado ni protocolo sobre esa conexión.
"""
import re

BANNER = "REDESVR-VTY"
VTY_SLOTS = 16
_NC = 'NC="busybox nc"; command -v busybox >/dev/null 2>&1 || NC=nc; '

# $1 = nodo, resto = puertos que deben escuchar (idempotente)
LISTENER_SCRIPT = (
    _NC + 'n=$1; shift; for p in 22 23; do f=/tmp/vty-$n-$p.pid; pid=$(cat "$f" 2>/dev/null); '
    'case " $* " in *" $p "*) if [ -z "$pid" ] || ! kill -0 "$pid" 2>/dev/null; then '
    'setsid sh -c "while :; do $NC -l -p $p -e echo ' + BANNER + ' $n || sleep 1; done" '
    '</dev/null >/dev/null 2>&1 & echo $! >"$f"; fi ;; '
    '*) if [ -n "$pid" ]; then kill -- -"$pid" 2>/dev/null; kill "$pid" 2>/dev/null; fi; rm -f "$f" ;; '
    'esac; done; true')

# $1 = destino, $2 = puerto
CHECK_SCRIPT = (
    _NC + 'ip -4 route get "$1" 2>/dev/null | head -n 1; '
    'o=$(timeout 7 $NC -w 4 "$1" "$2" </dev/null 2>&1); r=$?; echo "$o"; echo "rc=$r"')


def listener_argv(node, ports):
    return ["sh", "-c", LISTENER_SCRIPT, "vty", node] + [str(p) for p in ports]


def check_argv(host, port):
    return ["sh", "-c", CHECK_SCRIPT, "vty", host, str(int(port))]


def vty_ports(running, rsa_bits):
    """Puertos TCP que la running-config deja abiertos (line vty 0 4)."""
    line = running["lines"]["vty0_4"]
    transport = line.get("transport") or "all"
    ports = []
    if transport in ("all", "ssh") and rsa_bits and running.get("domain_name") and running.get("users"):
        ports.append(22)
    if transport in ("all", "telnet"):
        ports.append(23)
    return ports


def _nc_message(text):
    """Líneas que no son ni la de 'ip route get' ni 'rc=N': lo que haya escrito nc."""
    return [l for l in text.splitlines()
            if l.strip() and not re.match(r"rc=\d+$", l.strip()) and not re.search(r"\bdev \S+|\bsrc \d", l)]


def parse_check(text):
    """-> {"node": str|None, "source": str|None, "error": None|"refused"|"unreachable"|"timeout"}."""
    text = text or ""
    node = re.search(BANNER + r" ([a-z0-9_-]+)", text)
    src = re.search(r"\bsrc (\d+\.\d+\.\d+\.\d+)", text)
    res = {"node": node.group(1) if node else None, "source": src.group(1) if src else None,
           "error": None}
    if res["node"] is None:
        low = text.lower()
        if "refused" in low:
            res["error"] = "refused"
        elif "unreachable" in low or "no route" in low or "bad address" in low:
            res["error"] = "unreachable"
        elif re.search(r"rc=0\b", low):
            res["error"] = "refused"          # otro servicio, no es un equipo IOS
        elif re.search(r"rc=1\b", low) and not _nc_message(low):
            res["error"] = "refused"          # BusyBox nc calla ante ECONNREFUSED
        else:
            res["error"] = "timeout"
    return res


ERRORS = {"refused": "% Connection refused by remote host",
          "unreachable": "% Destination unreachable; gateway or host down",
          "timeout": "% Connection timed out; remote host not responding"}


def users_row(current, number, user, location):
    return "%s%4d vty %-6d %-10s %-20s %-10s %s" % ("*" if current else " ", number + 2, number,
                                                    user or "", "idle", "00:00:00", location or "")


def users_rows(session):
    """Filas 'vty' de show users; la '*' marca la sesión desde la que se pregunta."""
    mine = getattr(session, "vty_line", None)
    table = getattr(session, "vty_table", None) or {}
    return [users_row(n == mine, n, table[n][0], table[n][1]) for n in sorted(table)]


def mark_users(text, session):
    """Añade las filas vty a la salida de 'show users' (tras la fila de la consola)."""
    rows = users_rows(session)
    if not rows:
        return text
    if getattr(session, "vty_line", None) is not None:
        text = text.replace("*  0 con 0", "   0 con 0")
    lines = text.split("\n")
    at = next((i for i, l in enumerate(lines) if " con 0" in l), len(lines) - 1) + 1
    return "\n".join(lines[:at] + rows + lines[at:])


# --- syslog --------------------------------------------------------------------------
_SEND = (_NC + 'h=$1; shift; for m in "$@"; do if command -v socat >/dev/null 2>&1; then '
         'printf "%s" "$m" | socat -u - "UDP4-SENDTO:$h:514"; else '
         'printf "%s" "$m" | $NC -u -w 1 "$h" 514; fi; done')


def syslog_argv(host, messages):
    """En segundo plano dentro del equipo: docker exec vuelve enseguida."""
    return ["sh", "-c", 'setsid sh -c "$0" sl "$@" </dev/null >/dev/null 2>&1 &', _SEND, host] + list(messages)


def syslog_message(hostname, stamp, line):
    # facility local7, severidad la del propio mensaje %FAC-N-...
    m = re.match(r"%[A-Z0-9_]+-(\d)-", line)
    return "<%d>%s: *%s: %s" % (184 + (int(m.group(1)) if m else 6), hostname, stamp.lstrip("*"), line)


# --- NTP (solo consulta: busybox ntpd -w no toca el reloj del sistema) ----------------
_NTP = ('n="busybox ntpd"; command -v busybox >/dev/null 2>&1 || n=ntpd; '
        'for h in "$@"; do echo "##$h"; timeout 6 $n -dnwq -p "$h" 2>&1; done; true')
_REPLY = re.compile(r"offset:\s*([+-]?[\d.]+)\s+delay:\s*([\d.]+).*?strat:\s*(\d+)")


def ntp_argv(servers):
    return ["sh", "-c", _NTP, "ntp"] + list(servers)


def parse_ntp(text):
    """-> {servidor: (offset_s, delay_s, stratum)} solo de los que respondieron de verdad."""
    out, host = {}, None
    for line in (text or "").splitlines():
        if line.startswith("##"):
            host = line[2:].strip()
            continue
        m = _REPLY.search(line)
        if m and host and 0 < int(m.group(3)) < 16:
            out[host] = (float(m.group(1)), float(m.group(2)), int(m.group(3)))
    return out


def ntp_status(servers, found):
    for h in servers:
        if h in found:
            off, delay, st = found[h]
            return ("Clock is synchronized, stratum %d, reference is %s\n"
                    "clock offset is %.4f msec, root delay is %.2f msec" % (st + 1, h, off * 1000, delay * 1000))
    return "Clock is unsynchronized, stratum 16, no reference clock"


def ntp_associations(servers, found):
    L = ["address         ref clock       st   when   poll reach  delay  offset    disp"]
    chosen = next((h for h in servers if h in found), None)
    for h in servers:
        if h in found:
            off, delay, st = found[h]
            L.append("%s~%-14s %-15s %-4d %-6s %-4d %-6s %-6.2f %-9.2f %s" % (
                "*" if h == chosen else "+", h, ".LOCL.", st, "-", 64, "377", delay * 1000, off * 1000, "0.00"))
        else:
            L.append(" ~%-14s %-15s %-4d %-6s %-4d %-6s %-6.2f %-9.2f %s" % (
                h, ".INIT.", 16, "-", 64, "0", 0, 0, "16000."))
    return "\n".join(L + [" * sys.peer, # selected, + candidate, - outlyer, x falseticker, ~ configured"])
