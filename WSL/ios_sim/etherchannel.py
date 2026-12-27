"""EtherChannel L2: configuración, estado de los miembros y formato IOS.

Linux: modo on = bond balance-xor (estático); active/passive = bond 802.3ad (LACP, passive
con lacp_active off). PAgP no existe en Linux: desirable/auto se emulan con LACP
active/passive (mezclar PAgP con LACP en los dos extremos NO se detecta).
El guion sw-vlan.sh crea los bonds poN a partir de las líneas 'bond' del archivo .l3.
"""
from .interfaces import PORTS, long_name, port_to_dev

PROTOCOL = {"on": None, "active": "LACP", "passive": "LACP", "desirable": "PAgP", "auto": "PAgP"}
# claves L2 que el Port-channel propaga y que un miembro debe compartir
L2_KEYS = ("mode", "access_vlan", "trunk_allowed", "native_vlan", "encap")
PROPAGATED = L2_KEYS + ("shutdown",)


def channels(cfg):
    """['Po1', 'Po2'] ordenados."""
    return sorted((n for n in cfg["interfaces"] if n.startswith("Po")), key=lambda n: int(n[2:]))


def names(cfg):
    """Puertos físicos + Port-channel, en el orden de los show."""
    return list(PORTS) + channels(cfg)


def members(cfg, group):
    return [p for p in PORTS if cfg["interfaces"][p].get("channel_group") == group]


def compatible(cfg, port):
    ifc = cfg["interfaces"][port]
    po = cfg["interfaces"].get("Po%d" % ifc["channel_group"])
    if po is None:
        return False
    keys = ["mode", "encap"] + (["trunk_allowed", "native_vlan"] if po["mode"] == "trunk" else ["access_vlan"])
    return all(ifc[k] == po[k] for k in keys)


def protocol(cfg, group):
    modes = [cfg["interfaces"][p]["channel_mode"] for p in members(cfg, group)]
    return PROTOCOL[modes[0]] if modes else None


def bond_lines(cfg):
    """['bond 1 802.3ad 1 eth23 eth24'] (solo miembros compatibles y sin shutdown)."""
    out = []
    for name in channels(cfg):
        n = int(name[2:])
        devs, mode = [], None
        for p in members(cfg, n):
            ifc = cfg["interfaces"][p]
            if compatible(cfg, p) and not ifc["shutdown"]:
                devs.append(port_to_dev(p))
                mode = mode or ifc["channel_mode"]
        if devs:
            kind = "balance-xor" if mode == "on" else "802.3ad"
            out.append("bond %d %s %d %s" % (n, kind, 0 if mode in ("passive", "auto") else 1, " ".join(devs)))
    return out


STATUS_SCRIPT = (
    'for d in /sys/class/net/eth[1-9]*; do [ -d "$d/bonding_slave" ] || continue; n=${d##*/}; '
    'echo "$n master $(basename "$(readlink -f "$d/master")")"; '
    'for f in mii_status ad_aggregator_id ad_actor_oper_port_state ad_partner_oper_port_state; do '
    '[ -r "$d/bonding_slave/$f" ] && echo "$n $f $(cat "$d/bonding_slave/$f")"; done; done; '
    'for d in /sys/class/net/po[0-9]*; do [ -d "$d/bonding" ] || continue; n=${d##*/}; echo "$n bond 1"; '
    'for f in ad_aggregator ad_partner_mac; do '
    '[ -r "$d/bonding/$f" ] && echo "$n $f $(cat "$d/bonding/$f")"; done; done; true')


def parse_status(text):
    out = {}
    for line in (text or "").splitlines():
        p = line.split()
        if len(p) >= 3:
            out.setdefault(p[0], {})[p[1]] = p[2]
    return out


def flag(cfg, rt, port):
    """P agrupado, I independiente (sin negociación), s suspendido (config distinta), D caído."""
    ifc = cfg["interfaces"][port]
    if ifc["shutdown"] or not rt.links.get(port) or port in rt.err_disabled:
        return "D"
    if not compatible(cfg, port):
        return "s"
    if rt.ec is None:                                  # simulado: sin datos del contenedor
        return "P"
    dev, group = port_to_dev(port), ifc["channel_group"]
    slave = rt.ec.get(dev, {})
    if slave.get("master") != "po%d" % group:
        return "I"
    if ifc["channel_mode"] == "on":
        return "P" if slave.get("mii_status") == "up" else "D"
    bond = rt.ec.get("po%d" % group, {})
    try:
        actor = int(slave.get("ad_actor_oper_port_state", 0))
        partner = int(slave.get("ad_partner_oper_port_state", 0))
    except ValueError:
        return "I"
    ok = (bond.get("ad_partner_mac", "00:00:00:00:00:00") != "00:00:00:00:00:00"
          and slave.get("ad_aggregator_id") == bond.get("ad_aggregator")
          and actor & 48 == 48 and partner & 8)          # collecting+distributing, socio en sync
    return "P" if ok else "I"


def bundled(cfg, rt, name):
    return [p for p in members(cfg, int(name[2:])) if flag(cfg, rt, p) == "P"]


def show_summary(cfg, rt):
    pos = [n for n in channels(cfg) if members(cfg, int(n[2:]))]
    out = ["Flags:  D - down        P - bundled in port-channel",
           "        I - stand-alone s - suspended",
           "        H - Hot-standby (LACP only)",
           "        R - Layer3      S - Layer2",
           "        U - in use      f - failed to allocate aggregator", "",
           "        M - not in use, minimum links not met",
           "        u - unsuitable for bundling",
           "        w - waiting to be aggregated",
           "        d - default port", "", "",
           "Number of channel-groups in use: %d" % len(pos),
           "Number of aggregators:           %d" % len(pos), "",
           "Group  Port-channel  Protocol    Ports",
           "------+-------------+-----------+-----------------------------------------------"]
    for name in pos:
        n = int(name[2:])
        state = "SD" if cfg["interfaces"][name]["shutdown"] or not bundled(cfg, rt, name) else "SU"
        ports = " ".join("%s(%s)" % (p, flag(cfg, rt, p)) for p in members(cfg, n))
        out.append("%-7d%-14s%8s    %s" % (n, "%s(%s)" % (name, state), protocol(cfg, n) or "-", ports))
    return "\n".join(out)


def show_interface(cfg, rt, name, live):
    n = int(name[2:])
    ifc = cfg["interfaces"][name]
    up = bundled(cfg, rt, name)
    if ifc["shutdown"]:
        head = "is administratively down, line protocol is down (disabled)"
    elif up:
        head = "is up, line protocol is up (connected)"
    else:
        head = "is down, line protocol is down (notconnect)"
    gi = any(p.startswith("Gi") for p in members(cfg, n))
    speed = (1000000 if gi else 100000)
    st = (live or {}).get("po%d" % n, {})
    mac = st.get("address") or "0001.4209.6b%02x" % (64 + n)
    out = ["%s %s" % (long_name(name), head),
           "  Hardware is EtherChannel, address is %s (bia %s)" % (mac, mac)]
    if ifc["description"]:
        out.append("  Description: %s" % ifc["description"])
    out += ["  MTU 1500 bytes, BW %d Kbit, DLY %d usec," % (speed * max(len(up), 1), 10 if gi else 100),
            "     reliability 255/255, txload 1/255, rxload 1/255",
            "  Encapsulation ARPA, loopback not set",
            "  Full-duplex, %s" % ("1000Mb/s" if gi else "100Mb/s") if up else "  Auto-duplex, Auto-speed",
            "  Members in this channel: %s" % " ".join(members(cfg, n)),
            "     %d packets input, %d bytes, 0 no buffer" % (st.get("rx_packets", 0), st.get("rx_bytes", 0)),
            "     %d packets output, %d bytes, 0 underruns" % (st.get("tx_packets", 0), st.get("tx_bytes", 0))]
    return "\n".join(out)
