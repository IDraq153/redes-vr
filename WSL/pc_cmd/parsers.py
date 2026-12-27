"""Parsers de la salida NORMAL de las herramientas BusyBox de Alpine.

El ``ip`` de BusyBox no admite ``-br`` ni ``-d``: aqui se parsea su salida
clasica.  Todas las funciones son puras (texto -> dict/list) para poder
probarlas con fixtures.
"""
import re

IPV4_RE = re.compile(r"^(?:\d{1,3}\.){3}\d{1,3}$")

_IF_HEADER = re.compile(r"^\d+:\s+([^:@\s]+)(?:@\S+)?:\s+<([^>]*)>(.*)$")


def is_ipv4(text):
    if not IPV4_RE.match(text or ""):
        return False
    return all(0 <= int(p) <= 255 for p in text.split("."))


# --------------------------------------------------------------------------
# ip addr show dev eth1
# --------------------------------------------------------------------------
def parse_ip_addr(text, dev="eth1"):
    """Devuelve dict de la interfaz ``dev`` o ``None`` si no existe.

    Claves: name, flags, admin_up, carrier, state, mac, ipv4 [(ip, prefix)],
    ipv6_link_local [str], ipv6 [str].
    """
    info = None
    for raw in (text or "").splitlines():
        line = raw.rstrip()
        m = _IF_HEADER.match(line)
        if m:
            if info is not None:  # ya terminamos el bloque pedido
                break
            if m.group(1) != dev:
                continue
            flags = [f for f in m.group(2).split(",") if f]
            rest = m.group(3)
            sm = re.search(r"\bstate\s+(\S+)", rest)
            info = {
                "name": dev,
                "flags": flags,
                "admin_up": "UP" in flags,
                "carrier": ("UP" in flags and "LOWER_UP" in flags
                            and "NO-CARRIER" not in flags),
                "state": sm.group(1) if sm else "UNKNOWN",
                "mac": None,
                "ipv4": [],
                "ipv6_link_local": [],
                "ipv6": [],
            }
            continue
        if info is None:
            continue
        s = line.strip()
        if s.startswith("link/ether "):
            info["mac"] = s.split()[1].lower()
        elif s.startswith("inet "):
            cidr = s.split()[1]
            ip, _, pfx = cidr.partition("/")
            info["ipv4"].append((ip, int(pfx) if pfx else 32))
        elif s.startswith("inet6 "):
            addr = s.split()[1].split("/")[0]
            if "scope link" in s or addr.lower().startswith("fe80"):
                info["ipv6_link_local"].append(addr)
            elif "scope host" not in s:
                info["ipv6"].append(addr)
    return info


# --------------------------------------------------------------------------
# ip route show
# --------------------------------------------------------------------------
def parse_routes(text):
    routes = []
    for raw in (text or "").splitlines():
        tok = raw.split()
        if not tok:
            continue
        r = {"dst": tok[0], "via": None, "dev": None, "src": None,
             "linkdown": "linkdown" in tok}
        for key in ("via", "dev", "src"):
            if key in tok:
                i = tok.index(key)
                if i + 1 < len(tok):
                    r[key] = tok[i + 1]
        routes.append(r)
    return routes


def default_gateway(routes, dev="eth1"):
    for r in routes:
        if r["dst"] in ("default", "0.0.0.0/0") and r["dev"] == dev and r["via"]:
            return r["via"]
    return None


# --------------------------------------------------------------------------
# /etc/resolv.conf
# --------------------------------------------------------------------------
def parse_resolv(text):
    servers, search = [], []
    for raw in (text or "").splitlines():
        tok = raw.split("#", 1)[0].split()
        if len(tok) >= 2 and tok[0] == "nameserver":
            servers.append(tok[1])
        elif len(tok) >= 2 and tok[0] in ("search", "domain"):
            search.extend(tok[1:])
    return {"nameservers": servers, "search": search}


# --------------------------------------------------------------------------
# ping -c 1 -W N -s S destino
# --------------------------------------------------------------------------
_PING_HDR = re.compile(r"^PING\s+(\S+)\s+\(([\d.]+)\)")
_PING_REPLY = re.compile(
    r"bytes from ([\d.]+):\s+seq=\d+\s+ttl=(\d+)\s+time=([\d.]+)\s*ms")


def parse_ping(text):
    """Una ejecucion de ``ping -c 1``: resolucion, respuesta o error."""
    res = {"target": None, "resolved": None, "bad_address": False,
           "unreachable": False, "replies": []}
    for raw in (text or "").splitlines():
        line = raw.strip()
        m = _PING_HDR.match(line)
        if m:
            res["target"], res["resolved"] = m.group(1), m.group(2)
            continue
        m = _PING_REPLY.search(line)
        if m:
            res["replies"].append({"from": m.group(1), "ttl": int(m.group(2)),
                                   "time": float(m.group(3))})
            continue
        low = line.lower()
        if "bad address" in low or "unknown host" in low:
            res["bad_address"] = True
        elif ("network unreachable" in low or "network is unreachable" in low
              or "no route to host" in low):
            res["unreachable"] = True
    return res


# --------------------------------------------------------------------------
# traceroute -n -f H -m H -q 3 -w W destino   (un salto por ejecucion)
# --------------------------------------------------------------------------
_TR_HDR = re.compile(r"^traceroute to\s+(\S+)\s+\(([\d.]+)\)")
_TR_HOP = re.compile(r"^\s*(\d+)\s+(.*)$")


def parse_traceroute(text):
    """Devuelve {'resolved', 'bad_address', 'unreachable', 'hops': {n: {...}}}.

    Cada salto: {'ip': str|None, 'times': [float|None]*} (None = ``*``).
    """
    res = {"resolved": None, "bad_address": False, "unreachable": False,
           "hops": {}}
    for raw in (text or "").splitlines():
        line = raw.rstrip()
        m = _TR_HDR.match(line.strip())
        if m:
            res["resolved"] = m.group(2)
            continue
        low = line.lower()
        if "bad address" in low or "unknown host" in low:
            res["bad_address"] = True
            continue
        if "unreachable" in low and "traceroute:" in low:
            res["unreachable"] = True
            continue
        m = _TR_HOP.match(line)
        if not m:
            continue
        tokens = m.group(2).split()
        hop = {"ip": None, "times": []}
        i = 0
        while i < len(tokens):
            t = tokens[i]
            if t == "*":
                hop["times"].append(None)
            elif t.startswith("!"):
                # !H !N !X ...: el equipo que responde dice "inalcanzable"
                # (BusyBox lo marca asi; sin cable responde la propia PC)
                hop["unreach"] = True
            elif is_ipv4(t):
                if hop["ip"] is None:
                    hop["ip"] = t
            elif re.match(r"^\d+(\.\d+)?$", t) and i + 1 < len(tokens) \
                    and tokens[i + 1] == "ms":
                hop["times"].append(float(t))
                i += 1
            i += 1
        res["hops"][int(m.group(1))] = hop
    return res


# --------------------------------------------------------------------------
# nslookup nombre [servidor]   (formato BusyBox 1.36 y el antiguo)
# --------------------------------------------------------------------------
def _strip_port(addr):
    addr = addr.strip()
    m = re.match(r"^\[(.+)\]:\d+$", addr)
    if m:
        return m.group(1)
    m = re.match(r"^([\d.]+)(?::\d+|#\d+)$", addr)
    if m:
        return m.group(1)
    return addr


def parse_nslookup(text):
    res = {"server": None, "server_address": None, "answers": [],
           "error": None}
    lines = (text or "").splitlines()
    # bloque del servidor = hasta la primera linea en blanco
    i = 0
    while i < len(lines) and lines[i].strip():
        s = lines[i].strip()
        m = re.match(r"^Server:\s*(\S+)", s)
        if m:
            res["server"] = m.group(1)
        m = re.match(r"^Address(?:\s+\d+)?:\s*(\S+)", s)
        if m and res["server_address"] is None:
            res["server_address"] = _strip_port(m.group(1))
        i += 1
    name = None
    errors = []
    for raw in lines[i:]:
        s = raw.strip()
        if not s or s.lower().startswith("non-authoritative"):
            continue
        m = re.match(r"^Name:\s*(\S+)", s)
        if m:
            name = m.group(1)
            continue
        m = re.match(r"^Address(?:\s+\d+)?:\s*(\S+)", s)
        if m and name:
            addr = _strip_port(m.group(1))
            if (name, addr) not in res["answers"]:
                res["answers"].append((name, addr))
            continue
        errors.append(s.lower())
    # tambien puede venir el error en el bloque del servidor (sin servidor)
    errors.extend(l.strip().lower() for l in lines[:i]
                  if not l.strip().startswith(("Server", "Address")))
    if not res["answers"]:
        joined = " ".join(errors)
        if "nxdomain" in joined or "can't find" in joined:
            res["error"] = "nxdomain"
        elif ("timed out" in joined or "no servers" in joined
              or "connection refused" in joined):
            res["error"] = "timeout"
        elif joined:
            res["error"] = "other"
    return res


# --------------------------------------------------------------------------
# ip neigh show dev eth1
# --------------------------------------------------------------------------
def parse_neigh(text):
    out = []
    for raw in (text or "").splitlines():
        tok = raw.split()
        if not tok or not is_ipv4(tok[0]):
            continue
        e = {"ip": tok[0], "dev": None, "mac": None, "state": tok[-1]}
        if "dev" in tok:
            e["dev"] = tok[tok.index("dev") + 1]
        if "lladdr" in tok:
            e["mac"] = tok[tok.index("lladdr") + 1].lower()
        out.append(e)
    return out


# --------------------------------------------------------------------------
# netstat -tn
# --------------------------------------------------------------------------
def parse_netstat(text):
    out = []
    for raw in (text or "").splitlines():
        tok = raw.split()
        if len(tok) >= 5 and tok[0] in ("tcp", "udp", "tcp6", "udp6"):
            state = tok[5] if len(tok) > 5 else ""
            out.append({"proto": tok[0].rstrip("6").upper(), "local": tok[3],
                        "foreign": tok[4], "state": state})
    return out
