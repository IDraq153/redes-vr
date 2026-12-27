"""Formato de salida de los comandos show (estilo Catalyst 2960 / Packet Tracer)."""
import ipaddress

from ios_common import l3proto
from .interfaces import PORTS, long_name, media_type, port_to_dev
from .state import UNSUPPORTED_VLANS, active_vlans, vlan_ids
from . import vlanlist
from . import basic as B
from . import stp as STP
from . import portsec as PS
from . import etherchannel as EC


def mask_len(mask):
    return ipaddress.IPv4Network("0.0.0.0/" + mask).prefixlen


def _rows_of_ports(ports, per_line=4):
    return [", ".join(ports[i:i + per_line]) for i in range(0, len(ports), per_line)] or [""]


def show_vlan_brief(cfg):
    out = ["", "%-4s %-32s %-9s %s" % ("VLAN", "Name", "Status", "Ports"),
           "%s %s %s %s" % ("-" * 4, "-" * 32, "-" * 9, "-" * 31)]
    for vid in vlan_ids(cfg):
        name = cfg["vlans"][str(vid)]["name"][:32]
        status = "act/unsup" if vid in UNSUPPORTED_VLANS else "active"
        ports = [p for p in EC.names(cfg)
                 if cfg["interfaces"][p]["mode"] != "trunk" and not cfg["interfaces"][p].get("routed")
                 and not cfg["interfaces"][p].get("channel_group")
                 and cfg["interfaces"][p]["access_vlan"] == vid]
        rows = _rows_of_ports(ports)
        out.append(("%-4d %-32s %-9s %s" % (vid, name, status, rows[0])).rstrip())
        out += [" " * 48 + r for r in rows[1:]]
    return "\n".join(out)


def port_status(cfg, rt, port):
    ifc = cfg["interfaces"][port]
    if ifc["shutdown"]:
        return "disabled"
    if port in getattr(rt, "err_disabled", {}):                     # hito 7a
        return "err-disabled"
    if not ifc.get("routed") and ifc["mode"] != "trunk" and ifc["access_vlan"] not in active_vlans(cfg):
        return "inactive"
    return "connected" if rt.links.get(port) else "notconnect"


def is_trunking(cfg, rt, port):
    ifc = cfg["interfaces"][port]
    return (ifc["mode"] == "trunk" and not ifc.get("routed") and not ifc.get("channel_group")
            and rt.port_up(cfg, port))


def show_interfaces_status(cfg, rt):
    fmt = "%-9s %-18s %-12s %-10s %6s %6s %s"
    out = ["", fmt % ("Port", "Name", "Status", "Vlan", "Duplex", "Speed", "Type")]
    for p in EC.names(cfg):
        ifc = cfg["interfaces"][p]
        status = port_status(cfg, rt, p)
        vlan = ("routed" if ifc.get("routed") else
                "trunk" if ifc["mode"] == "trunk" else str(ifc["access_vlan"]))
        if status == "connected":
            duplex, speed = "a-full", ("a-100" if p.startswith("Fa") else "a-1000")
        else:
            duplex, speed = "auto", "auto"
        media = "" if p.startswith("Po") else media_type(p)
        out.append((fmt % (p, ifc["description"][:18], status, vlan, duplex, speed, media)).rstrip())
    return "\n".join(out)


def show_ip_interface_brief(cfg, rt):
    """'show ip interface brief' de un 2960 (PT): puertos sin IP + Vlan1 (sin SVI aun: Fase 7)."""
    fmt = "%-22s %-15s %-3s %-6s %-21s %s"
    out = [fmt % ("Interface", "IP-Address", "OK?", "Method", "Status", "Protocol")]
    for p in EC.names(cfg):
        if cfg["interfaces"][p]["shutdown"]:
            st, proto = "administratively down", "down"
        elif rt.port_up(cfg, p):
            st = proto = "up"
        else:
            st = proto = "down"
        ifc = cfg["interfaces"][p]
        ip = ifc.get("ip") if ifc.get("routed") else None
        out.append((fmt % (long_name(p), ip or "unassigned", "YES", "manual" if ip else "unset",
                           st, proto)).rstrip())
    for vid in sorted(int(v) for v in cfg["svis"]):
        svi = cfg["svis"][str(vid)]
        st, proto = svi_state(cfg, rt, vid)
        ip, method = (svi["ip"], "manual") if svi["ip"] else ("unassigned", "unset")
        out.append((fmt % ("Vlan%d" % vid, ip, "YES", method, st, proto)).rstrip())
    return "\n".join(out)


def svi_state(cfg, rt, vid):
    """(Status, Protocol) de interface vlan N: up si algun puerto con cable lleva esa VLAN."""
    if cfg["svis"][str(vid)]["shutdown"]:
        return "administratively down", "down"
    if vid not in active_vlans(cfg):
        return "up", "down"
    for p in EC.names(cfg):
        ifc = cfg["interfaces"][p]
        if not rt.port_up(cfg, p) or ifc.get("routed") or ifc.get("channel_group"):
            continue
        if ifc["mode"] == "trunk":
            if vid in vlanlist.expand(ifc["trunk_allowed"]):
                return "up", "up"
        elif ifc["access_vlan"] == vid:
            return "up", "up"
    return "up", "down"


def _mac(n):
    return "0001.4209.6b%02x" % n


def _packet_lines(st):
    g = lambda k: st.get(k, 0)
    return ["     %d packets input, %d bytes, 0 no buffer" % (g("rx_packets"), g("rx_bytes")),
            "     Received %d broadcasts (%d multicasts)" % (g("multicast"), g("multicast")),
            "     0 runts, 0 giants, 0 throttles",
            "     %d input errors, %d CRC, %d frame, %d overrun, 0 ignored"
            % (g("rx_errors"), g("rx_crc_errors"), g("rx_frame_errors"), g("rx_over_errors")),
            "     %d packets output, %d bytes, 0 underruns" % (g("tx_packets"), g("tx_bytes")),
            "     %d output errors, %d collisions, %d interface resets"
            % (g("tx_errors"), g("collisions"), g("carrier_changes")),
            "     %d output buffer failures, 0 output buffers swapped out" % g("tx_dropped")]


def show_interfaces(cfg, rt, port=None, svi=None, live=None):
    """'show interfaces [Fa0/N | vlan N]' (resumen estilo 2960 / Packet Tracer)."""
    blocks = []
    ports = [port] if port else ([] if svi else list(PORTS))
    for p in ports:
        ifc = cfg["interfaces"][p]
        st = port_status(cfg, rt, p)
        if ifc["shutdown"]:
            head = "%s is administratively down, line protocol is down (disabled)" % long_name(p)
        elif st == "err-disabled":
            head = "%s is down, line protocol is down (err-disabled)" % long_name(p)
        elif st == "connected":
            head = "%s is up, line protocol is up (connected)" % long_name(p)
        else:
            head = "%s is down, line protocol is down (%s)" % (long_name(p), st)
        gi = p.startswith("Gi")
        n = PORTS.index(p) + 1
        st_live = (live or {}).get(port_to_dev(p), {})
        mac = st_live.get("address") or _mac(n)
        L = [head, "  Hardware is Lance, address is %s (bia %s)" % (mac, mac)]
        if ifc["description"]:
            L.append("  Description: %s" % ifc["description"])
        L += [" BW %d Kbit, DLY %d usec," % ((1000000, 10) if gi else (100000, 100)),
              "     reliability 255/255, txload 1/255, rxload 1/255",
              "  Encapsulation ARPA, loopback not set",
              "  Keepalive set (10 sec)",
              ("  Full-duplex, %s" % ("1000Mb/s" if gi else "100Mb/s")) if st == "connected" else "  Auto-duplex, Auto-speed",
              "  input flow-control is off, output flow-control is off",
              "  ARP type: ARPA, ARP Timeout 04:00:00",
              "  Last input never, output never, output hang never",
              '  Last clearing of "show interface" counters never',
              "  Input queue: 0/75/0/0 (size/max/drops/flushes); Total output drops: 0",
              "  Queueing strategy: fifo",
              "  Output queue :0/40 (size/max)",
              "  5 minute input rate 0 bits/sec, 0 packets/sec",
              "  5 minute output rate 0 bits/sec, 0 packets/sec"]
        if ifc.get("routed") and ifc.get("ip"):
            L.insert(2, "  Internet address is %s/%d" % (ifc["ip"], mask_len(ifc["mask"])))
        L += _packet_lines(st_live)
        blocks.append("\n".join(L))
    vids = [svi] if svi else ([] if port else sorted(int(v) for v in cfg["svis"]))
    for vid in vids:
        if str(vid) not in cfg["svis"]:
            return "                         ^\n% Invalid input detected at '^' marker."
        sv = cfg["svis"][str(vid)]
        st, proto = svi_state(cfg, rt, vid)
        st_live = (live or {}).get("vlan%d" % vid, {})
        mac = st_live.get("address") or "0001.4209.6b00"
        L = ["Vlan%d is %s, line protocol is %s" % (vid, st, proto),
             "  Hardware is CPU Interface, address is %s (bia %s)" % (mac, mac)]
        if sv["description"]:
            L.append("  Description: %s" % sv["description"])
        if sv["ip"]:
            L.append("  Internet address is %s/%d" % (sv["ip"], mask_len(sv["mask"])))
        L += ["  MTU 1500 bytes, BW 100000 Kbit, DLY 1000000 usec,",
              "     reliability 255/255, txload 1/255, rxload 1/255",
              "  Encapsulation ARPA, loopback not set",
              "  ARP type: ARPA, ARP Timeout 04:00:00",
              "  Last input 21:40:21, output never, output hang never",
              "  5 minute input rate 0 bits/sec, 0 packets/sec",
              "  5 minute output rate 0 bits/sec, 0 packets/sec"]
        L += _packet_lines(st_live)
        blocks.append("\n".join(L))
    return "\n".join(blocks)


def show_interfaces_trunk(cfg, rt):
    trunks = [p for p in EC.names(cfg) if is_trunking(cfg, rt, p)]
    if not trunks:
        return ""
    active = active_vlans(cfg)
    out = ["", "%-11s %-16s %-14s %-13s %s" % ("Port", "Mode", "Encapsulation", "Status", "Native vlan")]
    for p in trunks:
        out.append("%-11s %-16s %-14s %-13s %d" % (p, "on", "802.1q", "trunking",
                                                   cfg["interfaces"][p]["native_vlan"]))
    sections = (
        ("Vlans allowed on trunk", lambda p: cfg["interfaces"][p]["trunk_allowed"]),
        ("Vlans allowed and active in management domain",
         lambda p: vlanlist.compress(set(vlanlist.expand(cfg["interfaces"][p]["trunk_allowed"])) & active)),
        ("Vlans in spanning tree forwarding state and not pruned",
         lambda p: vlanlist.compress(set(vlanlist.expand(cfg["interfaces"][p]["trunk_allowed"])) & active)),
    )
    for title, fn in sections:
        out += ["", "%-11s %s" % ("Port", title)]
        out += ["%-11s %s" % (p, fn(p)) for p in trunks]
    return "\n".join(out)


def show_mac_address_table(rt, vlan=None, port=None):
    """Formato de Packet Tracer (sin las entradas STATIC de la CPU del IOS real)."""
    out = ["          Mac Address Table", "-" * 43, "",
           "Vlan    Mac Address       Type        Ports",
           "----    -----------       --------    -----", ""]
    order = lambda n: len(PORTS) + int(n[2:]) if n.startswith("Po") else PORTS.index(n)
    entries = sorted(rt.macs, key=lambda e: (e["vlan"], order(e["port"]), e["mac"]))
    for e in entries:
        if vlan is not None and e["vlan"] != vlan:
            continue
        if port is not None and e["port"] != port:
            continue
        out.append("%4d    %-14s    %-8s    %s" % (e["vlan"], e["mac"], "DYNAMIC", e["port"]))
    return "\n".join(out)


_line_block = B.line_block            # ios_common.basic (hito 6.4)


def config_body(cfg):
    """Texto de la running-config (sin la cabecera 'Building configuration')."""
    l3 = cfg.get("model") == "3560"
    L = ["!", "version 15.0", "no service timestamps log datetime msec",
         "no service timestamps debug datetime msec",
         ("service password-encryption" if cfg["service_pe"] else "no service password-encryption"), "!",
         "hostname %s" % cfg["hostname"], "!"]
    if cfg["enable_secret"]:
        L.append("enable secret 5 %s" % cfg["enable_secret"])
    if cfg["enable_password"]:
        L.append("enable password %s" % B.pw_text(cfg, cfg["enable_password"]))
    L += ["!", "!", "!"]
    if not cfg["domain_lookup"]:
        L.append("no ip domain-lookup")
    if cfg["domain_name"]:
        L.append("ip domain-name %s" % cfg["domain_name"])
    if cfg["ip_routing"]:
        L.append("ip routing")
    if not cfg["cdp_run"]:
        L.append("no cdp run")
    L.append("!")
    for name in sorted(cfg["users"]):
        u = cfg["users"][name]
        pr = " privilege %d" % u["privilege"] if u.get("privilege", 1) != 1 else ""
        if u.get("secret"):
            L.append("username %s%s secret 5 %s" % (name, pr, u["secret"]))
        else:
            L.append("username %s%s password %s" % (name, pr, B.pw_text(cfg, u.get("password") or "")))
    L += ["!", "!", "!"] + STP.config_lines(cfg) + ["!"]            # hito 7a
    for p in EC.channels(cfg) + list(PORTS):
        ifc = cfg["interfaces"][p]
        L.append("interface %s" % long_name(p))
        if ifc["description"]:
            L.append(" description %s" % ifc["description"])
        if ifc["routed"]:
            L.append(" no switchport")
            L.append(" ip address %s %s" % (ifc["ip"], ifc["mask"]) if ifc["ip"] else " no ip address")
            L += [" ip helper-address %s" % h for h in ifc["helpers"]]
            L += l3proto.iface_lines(ifc, lambda n: long_name(n) if n in PORTS else n)
        if ifc["encap"]:
            L.append(" switchport trunk encapsulation %s" % ifc["encap"])
        if ifc["access_vlan"] != 1:
            L.append(" switchport access vlan %d" % ifc["access_vlan"])
        if ifc["native_vlan"] != 1:
            L.append(" switchport trunk native vlan %d" % ifc["native_vlan"])
        if ifc["trunk_allowed"] != vlanlist.ALL:
            L.append(" switchport trunk allowed vlan %s" % ifc["trunk_allowed"])
        if ifc["mode"]:
            L.append(" switchport mode %s" % ifc["mode"])
        L += PS.config_lines(ifc)                                      # hito 7a
        if ifc["speed"] != "auto":
            L.append(" speed %s" % ifc["speed"])
        if ifc["duplex"] != "auto":
            L.append(" duplex %s" % ifc["duplex"])
        if not ifc["cdp"]:
            L.append(" no cdp enable")
        if ifc["portfast"]:
            L.append(" spanning-tree portfast")
        if ifc["bpduguard"]:
            L.append(" spanning-tree bpduguard enable")
        if ifc["channel_group"]:
            L.append(" channel-group %d mode %s" % (ifc["channel_group"], ifc["channel_mode"]))
        if ifc["shutdown"]:
            L.append(" shutdown")
        L.append("!")
    for vid in sorted(int(v) for v in cfg["svis"]):
        sv = cfg["svis"][str(vid)]
        L.append("interface Vlan%d" % vid)
        if sv["description"]:
            L.append(" description %s" % sv["description"])
        L.append(" ip address %s %s" % (sv["ip"], sv["mask"]) if sv["ip"] else " no ip address")
        L += [" ip helper-address %s" % h for h in sv.get("helpers", [])]
        L += l3proto.iface_lines(sv, lambda n: long_name(n) if n in PORTS else n)
        if sv["shutdown"]:
            L.append(" shutdown")
        L.append("!")
    L += l3proto.router_lines(cfg, lambda n: long_name(n) if n in PORTS else n, str)
    if cfg["default_gateway"]:
        L.append("ip default-gateway %s" % cfg["default_gateway"])
    if l3:
        L.append("ip classless")
    L += ["logging host %s" % h for h in cfg.get("logging_hosts") or []]
    for r in cfg["routes"]:
        L.append("ip route %s %s %s%s" % (r["net"], r["mask"],
                 " ".join(x for x in (long_name(r["iface"]) if r["iface"] in PORTS else r["iface"], r["nh"]) if x),
                 "" if r["ad"] == 1 else " %d" % r["ad"]))
    if cfg["ssh_version"]:
        L.append("ip ssh version %s" % cfg["ssh_version"])
    L += ["!", "!", "!"]
    if cfg["banner_motd"] is not None:
        L += ["banner motd ^C%s^C" % cfg["banner_motd"], "!"]
    L.append("!")
    ln = cfg["lines"]
    L += _line_block(cfg, "line con 0", ln["con"], False) + ["!"]
    L += _line_block(cfg, "line vty 0 4", ln["vty0_4"], True)
    L += _line_block(cfg, "line vty 5 15", ln["vty5_15"], True)
    L += ["!"] + ["ntp server %s" % h for h in cfg.get("ntp_servers") or []] + ["!", "!", "end"]
    return "\n".join(L)


def show_running_config(cfg):
    body = config_body(cfg)
    return "Building configuration...\n\nCurrent configuration : %d bytes\n%s\n" % (len(body) + 1, body)


def show_startup_config(cfg):
    if cfg is None:
        return "startup-config is not present"
    body = config_body(cfg)
    return "Using %d bytes\n%s\n" % (len(body) + 1, body)


# --- show interfaces switchport (hito 7a) ------------------------------------------
def _vlan_label(cfg, vid):
    v = cfg["vlans"].get(str(vid))
    if v is None or vid not in active_vlans(cfg):
        return "%d (Inactive)" % vid
    return "%d (%s)" % (vid, v["name"])


def switchport_block(cfg, rt, port):
    ifc = cfg["interfaces"][port]
    if ifc.get("routed"):
        return ["Name: %s" % port, "Switchport: Disabled"]
    mode = ifc["mode"]
    up = rt.port_up(cfg, port)
    admin = {"access": "static access", "trunk": "trunk", None: "dynamic auto"}[mode]
    if not up:
        oper = "down"
    else:
        oper = "trunk" if mode == "trunk" else "static access"
    allowed = ifc["trunk_allowed"]
    return [
        "Name: %s" % port,
        "Switchport: Enabled",
        "Administrative Mode: %s" % admin,
        "Operational Mode: %s" % oper,
        "Administrative Trunking Encapsulation: dot1q",
        "Operational Trunking Encapsulation: %s" % ("dot1q" if oper == "trunk" else "native"),
        "Negotiation of Trunking: %s" % ("Off" if mode == "access" else "On"),
        "Access Mode VLAN: %s" % _vlan_label(cfg, ifc["access_vlan"]),
        "Trunking Native Mode VLAN: %s" % _vlan_label(cfg, ifc["native_vlan"]),
        "Voice VLAN: none",
        "Administrative private-vlan host-association: none",
        "Administrative private-vlan mapping: none",
        "Administrative private-vlan trunk native VLAN: none",
        "Administrative private-vlan trunk encapsulation: dot1q",
        "Administrative private-vlan trunk normal VLANs: none",
        "Administrative private-vlan trunk private VLANs: none",
        "Operational private-vlan: none",
        "Trunking VLANs Enabled: %s" % ("ALL" if allowed == vlanlist.ALL else allowed.upper()),
        "Pruning VLANs Enabled: 2-1001",
        "Capture Mode Disabled",
        "Capture VLANs Allowed: ALL",
        "Protected: false",
        "Unknown unicast blocked: disabled",
        "Unknown multicast blocked: disabled",
        "Appliance trust: none",
    ]


def show_interfaces_switchport(cfg, rt, port=None):
    ports = [port] if port else EC.names(cfg)
    return "\n\n".join("\n".join(switchport_block(cfg, rt, p)) for p in ports)
