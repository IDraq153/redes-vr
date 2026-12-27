"""Spanning Tree del switch (hito 7a, CCNA 2) sobre el bridge Linux br0.

Limitación principal (documentada en el informe 7a): Linux tiene UNA sola instancia de
STP por bridge (802.1D en el kernel, o RSTP con mstpd). IOS PVST+/Rapid-PVST+ tiene una
instancia por VLAN. Aquí:
  - la config se guarda por VLAN como en IOS (`spanning-tree vlan 10 priority 4096`);
  - al kernel va UNA prioridad: la menor de las VLAN existentes (si el alumno quiere que
    este switch sea raíz de alguna VLAN, lo es de todas);
  - `show spanning-tree` repite el estado de la única instancia en cada VLAN que tenga
    puertos activos, con el Bridge ID propio de esa VLAN (prioridad + sys-id-ext).
Sin volcado de sysfs (modo simulado) el switch se muestra como raíz y todo en FWD.
"""
from ios_common import macaddr, sysfs
from .interfaces import PORTS, long_name, port_to_dev, dev_to_port
from .state import STP_DEFAULT_PRIORITY, active_vlans, port_membership
from . import vlanlist
from . import etherchannel as EC

PRIORITY_STEP = 4096
PRIORITY_VALUES = tuple(range(0, 61441, PRIORITY_STEP))
ROOT_PRIMARY, ROOT_SECONDARY = 24576, 28672
DEFAULT_BRIDGE_MAC = "0001.4209.6b00"        # el de 'show version'
MSG_PRIORITY = ("% Bridge Priority must be in increments of 4096.\n"
                "% Allowed values are:\n"
                "  0     4096  8192  12288 16384 20480 24576 28672\n"
                "  32768 36864 40960 45056 49152 53248 57344 61440")
MSG_PORTFAST = ("%%Warning: portfast should only be enabled on ports connected to a single\n"
                " host. Connecting hubs, concentrators, switches, bridges, etc... to this\n"
                " interface  when portfast is enabled, can cause temporary bridging loops.\n"
                " Use with CAUTION\n\n"
                "%%Portfast has been configured on %s but will only\n"
                " have effect when the interface is in a non-trunking mode.")
STATES = {0: "DIS", 1: "LIS", 2: "LRN", 3: "FWD", 4: "BLK"}


# --- configuración ------------------------------------------------------------
def vlan_priority(cfg, vid):
    return int(cfg["stp"]["priority"].get(str(vid), STP_DEFAULT_PRIORITY))


def linux_priority(cfg):
    """Prioridad de la única instancia Linux: la menor de las VLAN existentes."""
    prios = [vlan_priority(cfg, v) for v in active_vlans(cfg)]
    return min(prios) if prios else STP_DEFAULT_PRIORITY


def enabled(cfg):
    """STP encendido de fábrica; se apaga solo si todas las VLAN tienen 'no spanning-tree vlan'."""
    off = set(cfg["stp"].get("disabled", []))
    return any(v not in off for v in active_vlans(cfg))


def customized(cfg):
    """True si el alumno tocó STP. De fábrica los comandos los pone sw-vlan.sh, no ios_sim."""
    st = cfg["stp"]
    if st["mode"] != "pvst" or st.get("explicit") or st["priority"] or st.get("disabled"):
        return True
    return any(cfg["interfaces"][p]["bpduguard"] for p in PORTS)


def port_cost(port):
    """Costo corto de IOS: 19 = 100 Mb/s (Fa), 4 = 1 Gb/s (Gi), 12 = Port-channel."""
    if port.startswith("Po"):
        return 12
    return 4 if port.startswith("Gi") else 19


def port_number(port):
    if port.startswith("Po"):
        return 64 + int(port[2:])
    return PORTS.index(port) + 1          # Fa0/1 = 1 ... Gi0/1 = 25 (Prio.Nbr 128.N)


def is_edge(cfg, port):
    ifc = cfg["interfaces"][port]
    return ifc["portfast"] and ifc["mode"] != "trunk"


# --- volcado de sysfs ------------------------------------------------------------
def dump_globs(bridge):
    return ["/sys/class/net/%s/bridge/*" % bridge, "/sys/class/net/%s/brif/*/*" % bridge]


def parse_snapshot(text, bridge="br0"):
    """Salida de sysfs.dump_argv (o de `grep -r . /sys/class/net/br0/{bridge,brif}`) ->
    {"bridge": {...}, "ports": {"eth1": {...}}}; None si no hay datos del bridge."""
    values = sysfs.parse_dump(text)
    br = sysfs.subtree(values, "/sys/class/net/%s/bridge" % bridge)
    if not br:
        return None
    ports = {}
    for path, v in sysfs.subtree(values, "/sys/class/net/%s/brif" % bridge).items():
        dev, _, key = path.partition("/")
        if key and "/" not in key:
            ports.setdefault(dev, {})[key] = v
    toint = sysfs.to_int
    snap = {"bridge": {
        "stp_state": toint(br.get("stp_state"), 0),
        "bridge_id": macaddr.from_bridge_id(br.get("bridge_id")),
        "root_id": macaddr.from_bridge_id(br.get("root_id")),
        "root_port": toint(br.get("root_port"), 0),
        "root_path_cost": toint(br.get("root_path_cost"), 0),
        "raw_bridge_id": br.get("bridge_id", ""),
    }, "ports": {}}
    for dev, p in ports.items():
        snap["ports"][dev] = {
            "state": toint(p.get("state"), 3),
            "port_no": toint(p.get("port_no"), 0),
            "priority": toint(p.get("priority"), 32),
            "path_cost": toint(p.get("path_cost"), None),
            "designated_bridge": p.get("designated_bridge", ""),
            "bpdu_guard": toint(p.get("bpdu_guard"), 0),
        }
    return snap


def _port_view(cfg, snap, port, rapid):
    """(rol, estado, costo, prio_nbr) de un puerto activo."""
    cost, prio = port_cost(port), 128
    if snap is None or snap["bridge"]["stp_state"] == 0:
        return "Desg", "FWD", cost, "%d.%d" % (prio, port_number(port))
    p = snap["ports"].get(port_to_dev(port))
    if p is None:
        return "Desg", "FWD", cost, "%d.%d" % (prio, port_number(port))
    if p["path_cost"] is not None:
        cost = p["path_cost"]
    prio = p["priority"] * 4                   # Linux 0-63 (32) <-> IOS 0-240 (128)
    state = STATES.get(p["state"], "FWD")
    if p["port_no"] and p["port_no"] == snap["bridge"]["root_port"]:
        role = "Root"
    elif p["designated_bridge"] == snap["bridge"]["raw_bridge_id"] and state != "BLK":
        role = "Desg"
    else:
        role = "Altn"
    if rapid and state in ("LIS", "BLK"):
        state = "BLK"                          # RSTP: discarding
    return role, state, cost, "%d.%d" % (prio, port_number(port))


def _port_of_number(snap, number):
    for dev, p in snap["ports"].items():
        if p["port_no"] == number:
            return dev_to_port(dev)
    return None


def vlan_ports(cfg, rt, vid):
    return [p for p in EC.names(cfg) if rt.port_up(cfg, p) and vid in port_membership(cfg, p)]


def instance_vlans(cfg, rt):
    off = set(cfg["stp"].get("disabled", []))
    return [v for v in sorted(active_vlans(cfg)) if v not in off and vlan_ports(cfg, rt, v)]


def show_vlan_instance(cfg, rt, vid, bridge_mac=DEFAULT_BRIDGE_MAC):
    snap = rt.stp
    rapid = cfg["stp"]["mode"] == "rapid-pvst"
    timers = "Hello Time  2 sec  Max Age 20 sec  Forward Delay 15 sec"
    prio = vlan_priority(cfg, vid)
    own_mac = bridge_mac
    if snap and snap["bridge"]["bridge_id"]:
        own_mac = snap["bridge"]["bridge_id"][1]
    L = ["VLAN%04d" % vid,
         "  Spanning tree enabled protocol %s" % ("rstp" if rapid else "ieee")]
    is_root = True
    if snap and snap["bridge"]["stp_state"] and snap["bridge"]["root_id"]:
        is_root = snap["bridge"]["root_id"] == snap["bridge"]["bridge_id"]
    if is_root:
        L += ["  Root ID    Priority    %d" % (prio + vid),
              "             Address     %s" % own_mac,
              "             This bridge is the root"]
    else:
        rprio, rmac = snap["bridge"]["root_id"]
        rport = _port_of_number(snap, snap["bridge"]["root_port"])
        L += ["  Root ID    Priority    %d" % (rprio + vid),
              "             Address     %s" % rmac,
              "             Cost        %d" % snap["bridge"]["root_path_cost"]]
        if rport:
            L.append("             Port        %d(%s)" % (port_number(rport), long_name(rport)))
    L += ["             " + timers, "",
          "  Bridge ID  Priority    %d  (priority %d sys-id-ext %d)" % (prio + vid, prio, vid),
          "             Address     %s" % own_mac,
          "             " + timers,
          "             Aging Time  20", "",
          "Interface        Role Sts Cost      Prio.Nbr Type",
          "---------------- ---- --- --------- -------- --------------------------------"]
    for p in vlan_ports(cfg, rt, vid):
        role, st, cost, pn = _port_view(cfg, snap, p, rapid)
        typ = "P2p Edge" if is_edge(cfg, p) else "P2p"
        L.append(("%-16s %-4s %-3s %-9d %-8s %s" % (p, role, st, cost, pn, typ)).rstrip())
    return "\n".join(L)


def show_spanning_tree(cfg, rt, vid=None, bridge_mac=DEFAULT_BRIDGE_MAC):
    if vid is not None:
        if vid not in instance_vlans(cfg, rt):
            return "Spanning tree instance(s) for vlan %d does not exist." % vid
        return show_vlan_instance(cfg, rt, vid, bridge_mac)
    vids = instance_vlans(cfg, rt)
    if not vids:
        return "No spanning tree instance exists."
    return "\n\n".join(show_vlan_instance(cfg, rt, v, bridge_mac) for v in vids)


def config_lines(cfg):
    """Líneas globales de la running-config (orden de un 2960)."""
    L = ["spanning-tree mode %s" % cfg["stp"]["mode"], "spanning-tree extend system-id"]
    by_prio = {}
    for vid, prio in cfg["stp"]["priority"].items():          # IOS agrupa: vlan 1,10 priority 4096
        by_prio.setdefault(int(prio), []).append(int(vid))
    for prio, vids in sorted(by_prio.items(), key=lambda kv: min(kv[1])):
        L.append("spanning-tree vlan %s priority %d" % (vlanlist.compress(vids), prio))
    if cfg["stp"].get("disabled"):
        L.append("no spanning-tree vlan %s" % vlanlist.compress(cfg["stp"]["disabled"]))
    return L
