"""Formato de los show del router (estilo ISR 1941/2911 de Packet Tracer, IOS 15.1)."""
import hashlib

from ios_common import basic as B
from . import acl, nat, dhcp, extras, hooks
from .interfaces import is_sub, is_loop, parent, long_name, sort_key
from .ipv4 import parse_ip, fmt_ip, mask_to_len, classful_len, network
from .routing import (ADMIN_DOWN, iface_state, sorted_ifaces, connected_routes, static_routes,
                      host_default_route)

# Packet Tracer usa 22 columnas para "Interface"; el IOS 15 real usa 26.
BRIEF_IFACE_WIDTH = 22
SHOW_VLAN1 = True          # el 1941/2911 de PT lista también Vlan1 (sin configurar)

from ios_common import l3proto, l3show
ROUTE_CODES = """Codes: L - local, C - connected, S - static, R - RIP, M - mobile, B - BGP
       D - EIGRP, EX - EIGRP external, O - OSPF, IA - OSPF inter area
       N1 - OSPF NSSA external type 1, N2 - OSPF NSSA external type 2
       E1 - OSPF external type 1, E2 - OSPF external type 2, E - EGP
       i - IS-IS, L1 - IS-IS level-1, L2 - IS-IS level-2, ia - IS-IS inter area
       * - candidate default, U - per-user static route, o - ODR
       P - periodic downloaded static route"""


# --- show ip interface brief ---------------------------------------------------
def show_ip_interface_brief(cfg, rt):
    fmt = "%-" + str(BRIEF_IFACE_WIDTH) + "s %-15s %-3s %-6s %-21s %s"
    out = [fmt % ("Interface", "IP-Address", "OK?", "Method", "Status", "Protocol")]
    for name in sorted_ifaces(cfg):
        ifc = cfg["interfaces"][name]
        status, proto = iface_state(cfg, rt, name)
        ip = ifc["ip"][0] if ifc["ip"] else "unassigned"
        method = "manual" if ifc["ip"] else "unset"
        out.append((fmt % (long_name(name), ip, "YES", method, status, "up" if proto else "down")).rstrip())
    if SHOW_VLAN1:
        out.append(fmt % ("Vlan1", "unassigned", "YES", "unset", ADMIN_DOWN, "down"))
    return "\n".join(out)


# --- show ip route -------------------------------------------------------------
def _route_entries(cfg, rt, which):
    entries = []
    if which in (None, "connected"):
        for r in connected_routes(cfg, rt):
            entries.append({"code": r["code"], "net": r["net"], "len": r["len"],
                            "paths": [{"text": "is directly connected, %s" % long_name(r["iface"])}]})
    if which in (None, "static"):
        for r in static_routes(cfg, rt):
            code = "S*" if r["len"] == 0 else "S"
            paths = []
            for p in r["paths"]:
                if p["nh"] is None:
                    paths.append({"text": "is directly connected, %s" % long_name(p["iface"])})
                else:
                    t = "[%d/0] via %s" % (r["distance"], p["nh"])
                    if p["iface"]:
                        t += ", %s" % long_name(p["iface"])
                    paths.append({"text": t})
            entries.append({"code": code, "net": r["net"], "len": r["len"], "paths": paths})
    return entries


def _entry_lines(e, code_width, with_len):
    prefix = fmt_ip(e["net"]) + ("/%d" % e["len"] if with_len else "")
    head = "%-*s%s " % (code_width, e["code"], prefix)
    lines = [head + e["paths"][0]["text"]]
    # rutas de igual costo: IOS alinea los siguientes '[d/m] via ...' bajo el primero
    lines += [" " * len(head) + p["text"] for p in e["paths"][1:]]
    return lines


def route_table_lines(entries):
    """Agrupa por red con clase como IOS ('is subnetted' / 'is variably subnetted')."""
    groups, top = {}, []
    for e in entries:
        cl = classful_len(e["net"])
        if e["len"] < cl:
            top.append((e["net"], 0, e))              # superred o ruta por defecto
        else:
            groups.setdefault(network(e["net"], cl), []).append(e)
    items = list(top)
    for major, es in groups.items():
        items.append((major, 1, es))
    lines = []
    for key, kind, obj in sorted(items, key=lambda t: (t[0], t[1])):
        if kind == 0:
            lines += _entry_lines(obj, 5, True)
            continue
        es = sorted(obj, key=lambda e: (e["net"], e["len"]))
        cl = classful_len(key)
        masks = sorted({e["len"] for e in es})
        if len(es) == 1 and es[0]["len"] == cl:
            lines += _entry_lines(es[0], 5, True)
        elif len(masks) == 1:
            lines.append("     %s/%d is subnetted, %d subnets" % (fmt_ip(key), masks[0], len(es)))
            for e in es:
                lines += _entry_lines(e, 8, False)
        else:
            lines.append("     %s/%d is variably subnetted, %d subnets, %d masks"
                         % (fmt_ip(key), cl, len(es), len(masks)))
            for e in es:
                lines += _entry_lines(e, 8, True)
    return lines


def gateway_of_last_resort(cfg, rt):
    for r in static_routes(cfg, rt):
        if r["len"] == 0:
            p = r["paths"][0]
            return "Gateway of last resort is %s to network 0.0.0.0" % (p["nh"] or "0.0.0.0")
    return "Gateway of last resort is not set"


def show_ip_route_host(cfg, rt):
    """'show ip route' con 'no ip routing' (hito 7a): IOS muestra la vista de host."""
    gw = cfg.get("default_gateway")
    head = "Default gateway is %s" % gw if gw else "Default gateway is not set"
    return "\n".join([head, "", "Host               Gateway           Last Use    Total Uses  Interface",
                      "ICMP redirect cache is empty"])


def show_ip_route(cfg, rt, which=None, ospf=()):
    """which: None (todo) | 'connected' | 'static' (sin cabecera de códigos, como IOS)."""
    if not cfg.get("ip_routing", True):
        return show_ip_route_host(cfg, rt)
    entries = l3show.merge_routes(_route_entries(cfg, rt, None if which == "ospf" else which), ospf)
    if which == "ospf":
        entries = [e for e in entries if e["code"].startswith("O")]
    body = route_table_lines(entries)
    if which is not None:
        return "\n".join(body)
    last = gateway_of_last_resort(cfg, rt)
    via = [e for e in entries if e["code"].startswith("O") and e["len"] == 0]
    if via:
        last = "Gateway of last resort is %s to network 0.0.0.0" % via[0]["via"]
    return "\n".join([ROUTE_CODES, "", last, ""] + body)


# --- show interfaces -------------------------------------------------------------
def mac_of(router_id, rt, port):
    """MAC del puerto: la real si se leyó del contenedor; si no, una fija por router/puerto."""
    if port in rt.macs:
        return rt.macs[port]
    h = hashlib.md5(("%s/%s" % (router_id, port)).encode()).hexdigest()
    return "00%s.%s.%s" % (h[0:2], h[2:6], h[6:10])


def _status_line(cfg, rt, name):
    status, proto = iface_state(cfg, rt, name)
    suffix = "(connected)" if proto else "(disabled)"
    return "%s is %s, line protocol is %s %s" % (long_name(name), status, "up" if proto else "down", suffix)


def _addr_line(ifc):
    if not ifc["ip"]:
        return []
    return ["  Internet address is %s/%d" % (ifc["ip"][0], mask_to_len(parse_ip(ifc["ip"][1])))]


def show_loopback(cfg, rt, name):
    """'show interfaces Loopback0' (hito 7a, como un ISR de PT)."""
    ifc = cfg["interfaces"][name]
    status, proto = iface_state(cfg, rt, name)
    out = ["%s is %s, line protocol is %s " % (long_name(name), status, "up" if proto else "down"),
           "  Hardware is Loopback"]
    if ifc["description"]:
        out.append("  Description: %s" % ifc["description"])
    out += _addr_line(ifc)
    out += ["  MTU 1514 bytes, BW 8000000 Kbit, DLY 5000 usec,",
            "     reliability 255/255, txload 1/255, rxload 1/255",
            "  Encapsulation LOOPBACK, loopback not set",
            "  Keepalive set (10 sec)",
            "  Last input never, output never, output hang never",
            "  Last clearing of \"show interface\" counters never",
            "  Input queue: 0/75/0 (size/max/drops); Total output drops: 0",
            "  Queueing strategy: fifo",
            "  Output queue :0/0 (size/max)",
            "  5 minute input rate 0 bits/sec, 0 packets/sec",
            "  5 minute output rate 0 bits/sec, 0 packets/sec",
            "     0 packets input, 0 bytes, 0 no buffer",
            "     0 packets output, 0 bytes, 0 underruns"]
    return "\n".join(out)


def show_interface(cfg, rt, router_id, name):
    if is_loop(name):
        return show_loopback(cfg, rt, name)
    ifc = cfg["interfaces"][name]
    mac = mac_of(router_id, rt, parent(name))
    out = [_status_line(cfg, rt, name),
           "  Hardware is CN Gigabit Ethernet, address is %s (bia %s)" % (mac, mac)]
    if ifc["description"]:
        out.append("  Description: %s" % ifc["description"])
    out += _addr_line(ifc)
    out += ["  MTU 1500 bytes, BW 1000000 Kbit, DLY 10 usec,",
            "     reliability 255/255, txload 1/255, rxload 1/255"]
    if is_sub(name):
        if ifc["encap"] is None:
            out.append("  Encapsulation ARPA, loopback not set")
        else:
            out.append("  Encapsulation 802.1Q Virtual LAN, Vlan ID %d%s"
                       % (ifc["encap"], " (native)" if ifc["native"] else ""))
        out += ["  ARP type: ARPA, ARP Timeout 04:00:00,",
                "  Last clearing of \"show interface\" counters never"]
        return "\n".join(out)
    up = iface_state(cfg, rt, name)[1]
    c = dict(rx_packets=0, rx_bytes=0, tx_packets=0, tx_bytes=0)
    c.update(rt.counters.get(name, {}))
    out += ["  Encapsulation ARPA, loopback not set",
            "  Keepalive set (10 sec)",
            "  Full-duplex, 1000Mb/s, media type is RJ45" if up else "  Auto Duplex, Auto Speed, media type is RJ45",
            "  output flow-control is unsupported, input flow-control is unsupported",
            "  ARP type: ARPA, ARP Timeout 04:00:00,",
            "  Last input never, output never, output hang never",
            "  Last clearing of \"show interface\" counters never",
            "  Input queue: 0/75/0 (size/max/drops); Total output drops: 0",
            "  Queueing strategy: fifo",
            "  Output queue :0/40 (size/max)",
            "  5 minute input rate 0 bits/sec, 0 packets/sec",
            "  5 minute output rate 0 bits/sec, 0 packets/sec",
            "     %d packets input, %d bytes, 0 no buffer" % (c["rx_packets"], c["rx_bytes"]),
            "     Received 0 broadcasts, 0 runts, 0 giants, 0 throttles",
            "     %d input errors, %d CRC, 0 frame, 0 overrun, %d ignored, 0 abort"
            % (c.get("rx_errors", 0), c.get("rx_crc_errors", 0), c.get("rx_dropped", 0)),
            "     0 watchdog, %d multicast, 0 pause input" % c.get("multicast", 0),
            "     0 input packets with dribble condition detected",
            "     %d packets output, %d bytes, 0 underruns" % (c["tx_packets"], c["tx_bytes"]),
            "     %d output errors, %d collisions, 1 interface resets"
            % (c.get("tx_errors", 0), c.get("collisions", 0)),
            "     0 unknown protocol drops",
            "     0 babbles, 0 late collision, 0 deferred",
            "     0 lost carrier, 0 no carrier",
            "     0 output buffer failures, 0 output buffers swapped out"]
    return "\n".join(out)


def show_interfaces(cfg, rt, router_id):
    return "\n".join(show_interface(cfg, rt, router_id, n) for n in sorted_ifaces(cfg))


# --- show ip interface (hito 7a, resumido) ------------------------------------------
def _helper_lines(ifc):
    h = ifc.get("helpers") or []
    if not h:
        return ["  Helper address is not set"]
    if len(h) == 1:
        return ["  Helper address is %s" % h[0]]
    return ["  Helper addresses are %s" % h[0]] + ["                       %s" % x for x in h[1:]]


def ip_interface_block(cfg, rt, name):
    ifc = cfg["interfaces"][name]
    status, proto = iface_state(cfg, rt, name)
    suffix = "" if is_loop(name) else (" (connected)" if proto else " (disabled)")
    L = ["%s is %s, line protocol is %s%s" % (long_name(name), status, "up" if proto else "down", suffix)]
    if not ifc["ip"]:
        L.append("  Internet protocol processing disabled")
        return L
    L += ["  Internet address is %s/%d" % (ifc["ip"][0], mask_to_len(parse_ip(ifc["ip"][1]))),
          "  Broadcast address is 255.255.255.255",
          "  Address determined by setup command",
          "  MTU is %d bytes" % (1514 if is_loop(name) else 1500)]
    L += _helper_lines(ifc)
    listed = lambda key: "is %s" % ifc[key] if ifc.get(key) else "is not set"
    natted = ("enabled, interface in domain %s" % ifc["nat"]) if ifc.get("nat") else "disabled"
    L += ["  Directed broadcast forwarding is disabled",
          "  Outgoing access list " + listed("acl_out"),
          "  Inbound  access list " + listed("acl_in"),
          "  Proxy ARP is enabled",
          "  Local Proxy ARP is disabled",
          "  Security level is default",
          "  Split horizon is enabled",
          "  ICMP redirects are always sent",
          "  ICMP unreachables are always sent",
          "  ICMP mask replies are never sent",
          "  IP fast switching is disabled",
          "  IP fast switching on the same interface is disabled",
          "  IP Flow switching is disabled",
          "  IP Fast switching turbo vector",
          "  IP multicast fast switching is disabled",
          "  IP multicast distributed fast switching is disabled",
          "  Router Discovery is disabled",
          "  IP output packet accounting is disabled",
          "  IP access violation accounting is disabled",
          "  TCP/IP header compression is disabled",
          "  RTP/IP header compression is disabled",
          "  Probe proxy name replies are disabled",
          "  Policy routing is disabled",
          "  Network address translation is " + natted,
          "  BGP Policy Mapping is disabled",
          "  Input features: MCI Check",
          "  WCCP Redirect outbound is disabled",
          "  WCCP Redirect inbound is disabled",
          "  WCCP Redirect exclude is disabled"]
    return L


def show_ip_interface(cfg, rt, name=None):
    names = [name] if name else sorted_ifaces(cfg)
    out = []
    for n in names:
        out += ip_interface_block(cfg, rt, n)
    if name is None and SHOW_VLAN1:
        out += ["Vlan1 is administratively down, line protocol is down", "  Internet protocol processing disabled"]
    return "\n".join(out)


# --- running-config ----------------------------------------------------------------
def _iface_block(cfg, name):
    ifc = cfg["interfaces"][name]
    L = ["interface %s" % long_name(name)]
    if ifc["description"]:
        L.append(" description %s" % ifc["description"])
    if is_sub(name) and ifc["encap"] is not None:
        L.append(" encapsulation dot1Q %d%s" % (ifc["encap"], " native" if ifc["native"] else ""))
    L.append(" ip address %s %s" % tuple(ifc["ip"]) if ifc["ip"] else " no ip address")
    L += [" ip helper-address %s" % h for h in ifc.get("helpers") or []]      # servicios S1
    L += [" ip access-group %s %s" % (ifc["acl_" + w], w) for w in ("in", "out") if ifc.get("acl_" + w)]
    if ifc.get("nat"):
        L.append(" ip nat %s" % ifc["nat"])
    L += l3proto.iface_lines(ifc, long_name)
    L += hooks.iface_lines(cfg, name)
    if not is_sub(name) and not is_loop(name):
        L += [" duplex auto", " speed auto"]
    if ifc["shutdown"]:
        L.append(" shutdown")
    L.append("!")
    return L


def _route_line(r):
    parts = ["ip route", r["net"], r["mask"]]
    if r["iface"]:
        parts.append(long_name(r["iface"]))
    if r["nh"]:
        parts.append(r["nh"])
    if r["distance"] != 1:
        parts.append(str(r["distance"]))
    return " ".join(parts)


def config_body(cfg):
    """Running-config de un ISR 2911 de PT (hito 6.4: con la config básica de ios_common)."""
    L = ["!", "version 15.1", "no service timestamps log datetime msec",
         "no service timestamps debug datetime msec", B.service_pe_line(cfg), "!",
         "hostname %s" % cfg["hostname"], "!"]
    L += B.enable_lines(cfg)
    L += ["!", "!", "!", "!", "!"]
    if not cfg.get("ip_routing", True):
        L.append("no ip routing")                                    # hito 7a
    L += dhcp.config_lines(cfg)
    L += ["ip cef", "no ipv6 cef", "!"]
    L += B.user_lines(cfg)
    L += ["!", "!", "!", "!"]
    L += B.domain_lines(cfg)
    L += extras.config_lines_global(cfg)
    L += hooks.global_lines(cfg)
    L += ["spanning-tree mode pvst", "!", "!", "!", "!"]
    names = sorted_ifaces(cfg)                          # IOS lista primero las Loopback
    for name in [n for n in names if is_loop(n)] + [n for n in names if not is_loop(n)]:
        L += _iface_block(cfg, name)
    if SHOW_VLAN1:
        L += ["interface Vlan1", " no ip address", " shutdown", "!"]
    L += l3proto.router_lines(cfg, long_name, sort_key)
    if cfg["default_gateway"]:
        L.append("ip default-gateway %s" % cfg["default_gateway"])
    L += nat.config_lines(cfg)
    L.append("ip classless")
    L += [_route_line(r) for r in cfg["routes"]]
    L += ["!", "ip flow-export version 9", "!", "!"]
    L += acl.config_lines(cfg)
    L += extras.config_lines_tail(cfg)
    L.append("!")
    L += B.banner_lines(cfg)
    L.append("!")
    ln = cfg["lines"]

    def vty_block(title, line):
        block = B.line_block(cfg, title, line, True)
        classes = line.get("access_class") or {}
        return block[:1] + [" access-class %s %s" % (classes[w], w) for w in ("in", "out") if w in classes] + block[1:]
    L += B.line_block(cfg, "line con 0", ln["con"], False) + ["!", "line aux 0", "!"]
    L += vty_block("line vty 0 4", ln["vty0_4"])
    if ln["vty5_15"] != ln["vty0_4"]:
        L += vty_block("line vty 5 15", ln["vty5_15"])
    L += ["!"] + extras.config_lines_end(cfg) + ["!", "!", "end"]
    return "\n".join(L)


def show_running_config(cfg):
    body = config_body(cfg)
    return "Building configuration...\n\nCurrent configuration : %d bytes\n%s\n" % (len(body) + 1, body)


def show_startup_config(cfg):
    if cfg is None:
        return "startup-config is not present"
    body = config_body(cfg)
    return "Using %d bytes\n%s\n" % (len(body) + 1, body)
