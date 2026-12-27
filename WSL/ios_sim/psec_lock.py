"""Port security sin nftables bridge: puerto de bridge 'locked' + MAB + FDB estática.

Para kernels (WSL2) sin la familia bridge de nftables. Por cada puerto con port-security:
  - MAC segura (static/sticky/dynamic) -> 'bridge fdb replace M dev ethN master static vlan V'
  - 'bridge link set dev ethN learning on locked on mab on': el kernel DESCARTA las tramas
    cuya MAC origen no tenga entrada en ese puerto y, con MAB (kernel >= 6.2), deja una
    entrada 'locked' con esa MAC. Cada entrada 'locked' es lo que se aprende (si queda
    sitio) o una violación (si no). Se borra tras tratarla, así reaparece si sigue enviando.
  - Sin MAB (kernel 5.18-6.1): el puerto se bloquea solo cuando está lleno; descarta, pero
    no se puede saber qué MAC llegó, así que no cuenta violaciones ni hace shutdown.
Límites frente a IOS: se sondea cada ~2 s (la primera MAC tarda eso en pasar) y el contador
de violaciones sube una vez por sondeo y MAC, no una vez por trama.

Funciones puras: la sesión pide state_argv(), y con su salida calcula eventos y comandos.
"""
import re

from ios_common import macaddr
from .interfaces import PORTS, port_to_dev
from . import portsec as PS

# nft si de verdad se puede crear una tabla bridge dentro del switch; si no, puerto bloqueado
DETECT_SCRIPT = (
    'if command -v nft >/dev/null 2>&1 && nft add table bridge rvr_probe 2>/dev/null; then '
    'nft delete table bridge rvr_probe; echo nft; '
    'elif bridge link help 2>&1 | grep -q locked; then echo lock; else echo none; fi')
STATE_SCRIPT = "echo '##link'; bridge -d link show || exit 1; echo '##fdb'; bridge fdb show br \"$0\""


# MAC que Containerlab asigna al propio cable (veth): no es de ningún equipo del alumno.
CABLE_OUI = "aa:c1:ab:"


def detect_argv():
    return ["sh", "-c", DETECT_SCRIPT]


def parse_detect(text):
    word = (text or "").strip().split()
    return word[-1] if word and word[-1] in ("nft", "lock", "none") else None


def state_argv(bridge="br0"):
    return ["sh", "-c", STATE_SCRIPT, bridge]


def parse_state(text, bridge="br0"):
    """-> (puertos {dev: {"up","locked","mab","learning"}}, fdb [(mac_linux, dev, vlan, flags)])."""
    ports, fdb, section, cur = {}, [], None, None
    for line in (text or "").splitlines():
        if line.startswith("##"):
            section, cur = line[2:].strip(), None
        elif section == "link":
            m = re.match(r"^\d+:\s+([^\s:@]+)(?:@\S+)?:\s+<([^>]*)>(.*)$", line)
            if m:
                cur = None
                if re.search(r"\bmaster %s\b" % re.escape(bridge), m.group(3)):
                    cur = ports.setdefault(m.group(1), {"up": "UP" in m.group(2).split(","),
                                                        "locked": None, "mab": None, "learning": None})
            if cur is not None:
                for key in ("locked", "mab", "learning"):
                    v = re.search(r"\b%s (on|off)\b" % key, line)
                    if v:
                        cur[key] = v.group(1) == "on"
        elif section == "fdb":
            p = line.split()
            if len(p) < 3 or p[1] != "dev" or not re.fullmatch(r"(?:[0-9a-fA-F]{2}:){5}[0-9a-fA-F]{2}", p[0]):
                continue
            if "permanent" in p or "self" in p:
                continue
            vlan = int(p[p.index("vlan") + 1]) if "vlan" in p else None
            fdb.append((p[0].lower(), p[2], vlan, set(p[3:])))
    return ports, fdb


def active(cfg, port):
    ifc = cfg["interfaces"][port]
    return bool(ifc["port_security"]["enabled"] and not ifc.get("routed") and not ifc.get("channel_group"))


def events(cfg, rt, ports, fdb):
    """[(puerto, vlan, mac_ios, 1)] de las MAC que se han visto y aún no son seguras."""
    out = []
    for port in PORTS:
        dev = port_to_dev(port)
        info = ports.get(dev)
        if (info is None or not active(cfg, port) or port in rt.err_disabled
                or cfg["interfaces"][port]["shutdown"]):
            continue
        if info["mab"] is not None and not info["locked"]:
            continue           # aún sin bloquear: lo que haya en la FDB es anterior; se vacía
        ifc = cfg["interfaces"][port]
        known, seen = PS.known_macs(ifc, rt.psec.get(port)), set()
        for mac, d, vlan, flags in fdb:
            if mac.startswith(CABLE_OUI):
                continue       # se descarta igual (puerto bloqueado), pero no cuenta ni se aprende
            ios = macaddr.to_ios(mac)
            if d == dev and "static" not in flags and ios not in known and ios not in seen:
                seen.add(ios)
                out.append((port, vlan or PS.port_vlan(ifc), ios, 1))
    return out


def commands(cfg, rt, ports, fdb):
    """Comandos para dejar bloqueos y FDB como dice la configuración (idempotente)."""
    cmds = []
    for port in PORTS:
        dev = port_to_dev(port)
        info = ports.get(dev)
        if info is None:
            continue                                      # sin cable
        ifc = cfg["interfaces"][port]
        mine = [(m, v, f) for m, d, v, f in fdb if d == dev]
        has_mab = info["mab"] is not None

        def delete(mac, vlan):
            return ["bridge", "fdb", "del", mac, "dev", dev, "master"] + (["vlan", str(vlan)] if vlan else [])

        def flags(locked):
            c = ["bridge", "link", "set", "dev", dev, "learning", "on" if (has_mab or not locked) else "off",
                 "locked", "on" if locked else "off"]
            return c + (["mab", "on" if locked else "off"] if has_mab else [])

        if not active(cfg, port):
            if info["locked"]:                            # se quitó port-security
                cmds.append(flags(False))
                cmds += [delete(m, v) for m, v, f in mine if "static" in f]
            continue
        err = port in rt.err_disabled
        if err and info["up"]:
            cmds.append(["ip", "link", "set", "dev", dev, "down"])   # p. ej. cable recién repuesto
        entries = PS.secure_entries(ifc, rt.psec.get(port))
        wanted = []
        for vlan, mac, _ in entries:
            key = (macaddr.to_linux(mac).lower(), PS.port_vlan(ifc) if ifc["mode"] != "trunk" else vlan)
            if key not in wanted:
                wanted.append(key)
        ok = set()
        for mac, vlan, f in mine:
            if (mac, vlan) in wanted:
                if "static" in f and "locked" not in f:
                    ok.add((mac, vlan))
            else:
                cmds.append(delete(mac, vlan))
        cmds += [["bridge", "fdb", "replace", m, "dev", dev, "master", "static", "vlan", str(v)]
                 for m, v in wanted if (m, v) not in ok]
        lock = has_mab or len(entries) >= ifc["port_security"]["maximum"]
        if (bool(info["locked"]) != lock or (has_mab and bool(info["mab"]) != lock)):
            cmds.append(flags(lock))
    return cmds
