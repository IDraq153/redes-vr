"""Port security del 2960 (hito 7a, CCNA 2): reglas IOS, aprendizaje, violaciones y show.

El emulador es la fuente de verdad de las MAC seguras:
  - static : 'switchport port-security mac-address H.H.H'           (running-config)
  - sticky : aprendidas con 'mac-address sticky'                    (running-config)
  - dynamic: aprendidas sin sticky                                   (solo Runtime)
Las MAC llegan de la tabla MAC del bridge (update_mac_table) o del estado de nftables
(update_port_security, ver backend.parse_psec_status). En el laboratorio nftables es
quien DESCARTA las tramas; en modo simulado solo se cuentan las violaciones.
"""
from .interfaces import PORTS, long_name

MAX_LIMIT = 132                 # 2960 (LAN Base): <1-132>
SYSTEM_LIMIT = 1024
VIOLATIONS = ("protect", "restrict", "shutdown")


def rejected_dynamic(port):
    return "Command rejected: %s is a dynamic port." % long_name(port)


def secure_entries(ifc, ps_rt):
    """[(vlan, mac, tipo)] en el orden de IOS (configuradas, sticky, dinámicas)."""
    ps = ifc["port_security"]
    out = [(v, m, "SecureConfigured") for v, m in ps["static_macs"]]
    out += [(v, m, "SecureSticky") for v, m in ps["sticky_macs"]]
    out += [(v, m, "SecureDynamic") for v, m in (ps_rt or {}).get("learned", [])]
    return out


def known_macs(ifc, ps_rt=None):
    return {m for _, m, _ in secure_entries(ifc, ps_rt)}


def port_vlan(ifc):
    return ifc["access_vlan"] if ifc["mode"] != "trunk" else ifc["native_vlan"]


def violation_msgs(port, mac):
    short = port
    return ["%%PM-4-ERR_DISABLE: psecure-violation error detected on %s, putting %s in err-disable state"
            % (short, short),
            "%%PORT_SECURITY-2-PSECURE_VIOLATION: Security violation occurred, caused by MAC address %s "
            "on port %s." % (mac, long_name(port)),
            "%%LINEPROTO-5-UPDOWN: Line protocol on Interface %s, changed state to down" % long_name(port),
            "%%LINK-3-UPDOWN: Interface %s, changed state to down" % long_name(port)]


def learn(cfg, rt, port, vlan, mac):
    """Llega una trama con origen `mac` por `port`. Aplica la política de IOS.

    -> ("ok" | "learned" | "sticky" | "violation", mensajes). Modifica cfg (sticky) y rt.
    """
    ifc = cfg["interfaces"][port]
    ps = ifc["port_security"]
    if not ps["enabled"] or port in rt.err_disabled:
        return "ok", []
    st = rt.psec_of(port)
    if mac in known_macs(ifc, st):
        return "ok", []
    if len(secure_entries(ifc, st)) < ps["maximum"]:
        if ps["sticky"]:
            ps["sticky_macs"].append([vlan, mac])
            return "sticky", []
        st["learned"].append([vlan, mac])
        return "learned", []
    return violation(cfg, rt, port, vlan, mac, 1)


def violation(cfg, rt, port, vlan, mac, count):
    """`count` tramas de una MAC no permitida (de la tabla MAC o del contador de nftables)."""
    ifc = cfg["interfaces"][port]
    mode = ifc["port_security"]["violation"]
    st = rt.psec_of(port)
    if mode == "protect":
        return "violation", []                        # se descarta sin contar ni avisar
    st["violations"] += count
    if mac:
        st["last"] = [vlan, mac]
    if mode == "restrict":
        return "violation", []
    rt.err_disabled[port] = "psecure-violation"
    return "violation", violation_msgs(port, mac or "0000.0000.0000")


def clear_dynamic(rt, port):
    st = rt.psec_of(port)
    st["learned"] = []


# --- show ------------------------------------------------------------------------
def _action(ps):
    return ps["violation"].capitalize()


def _totals(cfg, rt):
    total = 0
    for p in PORTS:
        ifc = cfg["interfaces"][p]
        if ifc["port_security"]["enabled"]:
            total += max(0, len(secure_entries(ifc, rt.psec.get(p))) - 1)
    return ["Total Addresses in System (excluding one mac per port)     : %d" % total,
            "Max Addresses limit in System (excluding one mac per port) : %d" % SYSTEM_LIMIT]


def show_port_security(cfg, rt):
    out = ["Secure Port MaxSecureAddr CurrentAddr SecurityViolation Security Action",
           "               (Count)       (Count)        (Count)",
           "--------------------------------------------------------------------"]
    for p in PORTS:
        ifc = cfg["interfaces"][p]
        ps = ifc["port_security"]
        if not ps["enabled"]:
            continue
        st = rt.psec.get(p) or {}
        out.append("%13s%9d%11d%18d%17s" % (p, ps["maximum"], len(secure_entries(ifc, st)),
                                         st.get("violations", 0), _action(ps)))
    out.append("----------------------------------------------------------------------")
    return "\n".join(out + _totals(cfg, rt))


def port_status(cfg, rt, port):
    ps = cfg["interfaces"][port]["port_security"]
    if not ps["enabled"]:
        return "Secure-down"
    if port in rt.err_disabled:
        return "Secure-shutdown"
    return "Secure-up" if rt.port_up(cfg, port) else "Secure-down"


def show_port_security_interface(cfg, rt, port):
    ifc = cfg["interfaces"][port]
    ps = ifc["port_security"]
    st = rt.psec.get(port) or {}
    last = st.get("last")
    last_txt = "%s:%d" % (last[1], last[0]) if last else "0000.0000.0000:0"
    return "\n".join([
        "Port Security              : %s" % ("Enabled" if ps["enabled"] else "Disabled"),
        "Port Status                : %s" % port_status(cfg, rt, port),
        "Violation Mode             : %s" % _action(ps),
        "Aging Time                 : 0 mins",
        "Aging Type                 : Absolute",
        "SecureStatic Address Aging : Disabled",
        "Maximum MAC Addresses      : %d" % ps["maximum"],
        "Total MAC Addresses        : %d" % (len(secure_entries(ifc, st)) if ps["enabled"] else 0),
        "Configured MAC Addresses   : %d" % len(ps["static_macs"]),
        "Sticky MAC Addresses       : %d" % len(ps["sticky_macs"]),
        "Last Source Address:Vlan   : %s" % last_txt,
        "Security Violation Count   : %d" % st.get("violations", 0),
    ])


def show_port_security_address(cfg, rt):
    out = ["               Secure Mac Address Table",
           "-----------------------------------------------------------------------------",
           "Vlan    Mac Address       Type                          Ports   Remaining Age",
           "                                                                   (mins)",
           "----    -----------       ----                          -----   -------------"]
    for p in PORTS:
        ifc = cfg["interfaces"][p]
        if not ifc["port_security"]["enabled"]:
            continue
        for vlan, mac, typ in secure_entries(ifc, rt.psec.get(p)):
            out.append("%4d    %-14s    %-30s%-8s%9s" % (vlan, mac, typ, p, "-"))
    out.append("-----------------------------------------------------------------------------")
    return "\n".join(out + _totals(cfg, rt))


def config_lines(ifc):
    """Líneas de port-security dentro de 'interface FaX' (orden de IOS)."""
    ps = ifc["port_security"]
    L = []
    if ps["enabled"]:
        L.append(" switchport port-security")
    if ps["maximum"] != 1:
        L.append(" switchport port-security maximum %d" % ps["maximum"])
    for _, mac in ps["static_macs"]:
        L.append(" switchport port-security mac-address %s" % mac)
    if ps["sticky"]:
        L.append(" switchport port-security mac-address sticky")
    for _, mac in ps["sticky_macs"]:
        L.append(" switchport port-security mac-address sticky %s" % mac)
    if ps["violation"] != "shutdown":
        L.append(" switchport port-security violation %s" % ps["violation"])
    return L
