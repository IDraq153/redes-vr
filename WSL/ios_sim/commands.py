"""Árboles de comandos por modo. Cada hoja nombra un método `h_<nombre>` de IOSSession.

Hito 7a: spanning-tree (mode, vlan priority/root, portfast, bpduguard, show), port-security
y show interfaces switchport.
Para añadir un comando nuevo (Fase 7: channel-group, ...):
  1. add(<ARBOL>, [("palabra", "ayuda IOS"), Param...], "nombre")
  2. escribir IOSSession.h_nombre(self, args)
  3. si cambia el plano de datos, traducirlo en backend.py
"""
from .parser import (Node, add, IntParam, WordParam, LineParam, VlanListParam,
                     IfaceParam, RangeParam, SviParam)
from ios_common.parser import MacParam
from ios_common import l3cmds
from .commands_extra import (add_ops_show, add_ops_exec, add_ops_config, add_ops_if, add_l3_show,
                             add_l3_config, add_l3_if, add_helper, add_ec_show, add_ec_config,
                             add_ec_if)
from ios_common.commands import add_basic_show, add_basic_exec, add_basic_config, build_config_line

IFACE_PARAMS = [lambda: IfaceParam("port"), lambda: SviParam("svi")]
SHOW = ("show", "Show running system information")
EXIT_EXEC = ("exit", "Exit from the EXEC")
DO = ("do", "To run exec commands in config mode")
END = ("end", "Exit from configure mode")
NO = ("no", "Negate a command or set its defaults")


def _vid(text="VLAN ID of the VLAN"):
    return IntParam("vid", 1, 4094, text)


def _build_show(root, priv, model="2960"):
    vlan = ("vlan", "VTP VLAN status")
    add(root, [SHOW, vlan], "show_vlan_brief")
    add(root, [SHOW, vlan, ("brief", "VTP all VLAN status in brief")], "show_vlan_brief")
    intf = ("interfaces", "Interface status and configuration")
    add(root, [SHOW, intf, ("status", "Show interface line status")], "show_int_status")
    add(root, [SHOW, intf, ("trunk", "Show interface trunk information")], "show_int_trunk")
    add(root, [SHOW, ("ip", "IP information"), ("interface", "IP interface status and configuration"),
               ("brief", "Brief summary of IP status and configuration")], "show_ip_int_brief")
    for mac in ([("mac", "MAC configuration"), ("address-table", "MAC forwarding table")],
                [("mac-address-table", "MAC forwarding table")]):
        add(root, [SHOW] + mac, "show_mac")
        add(root, [SHOW] + mac + [("dynamic", "dynamic entry type")], "show_mac")
        add(root, [SHOW] + mac + [("vlan", "VLAN keyword"), _vid("Vlan number")], "show_mac")
        add(root, [SHOW] + mac + [("interface", "interface keyword"), IfaceParam("port")], "show_mac")
    # hito 6.3b: basicos
    add_basic_show(root)
    add(root, [SHOW, intf], "show_interfaces")
    add(root, [SHOW, intf, IfaceParam("port")], "show_interfaces")
    add(root, [SHOW, intf, SviParam("svi")], "show_interfaces")
    # hito 7a
    swp = ("switchport", "Show interface switchport information")
    add(root, [SHOW, intf, swp], "show_int_switchport")
    add(root, [SHOW, intf, IfaceParam("port"), swp], "show_int_switchport")
    st = ("spanning-tree", "Spanning tree topology")
    add(root, [SHOW, st], "show_stp")
    add(root, [SHOW, st, ("vlan", "VLAN Switch Spanning Trees"), _vid("vlan number")], "show_stp")
    ps = ("port-security", "Show secure port information")
    add(root, [SHOW, ps], "show_psec")
    add(root, [SHOW, ps, ("interface", "Show secure interface"), IfaceParam("port")], "show_psec_int")
    add(root, [SHOW, ps, ("address", "Show secure address")], "show_psec_addr")
    if priv:
        add(root, [SHOW, ("running-config", "Current operating configuration")], "show_run")
        add(root, [SHOW, ("startup-config", "Contents of startup-configuration")], "show_start")


def _build_exec(priv, for_do=False, model="2960"):
    root = Node()
    _build_show(root, priv)
    add_ops_show(root, priv)
    add_ops_exec(root, priv)
    add_ec_show(root)
    if model == "3560":
        add_l3_show(root)
        l3cmds.register_exec(root, priv, IFACE_PARAMS)
    add_basic_exec(root, priv)
    if not for_do:
        add(root, [("enable", "Turn on privileged commands")], "enable")
        add(root, [EXIT_EXEC], "exit_exec")
        add(root, [("logout", "Exit from the EXEC")], "exit_exec")
    if priv:
        if not for_do:
            add(root, [("disable", "Turn off privileged commands")], "disable")
            add(root, [("configure", "Enter configuration mode"),
                       ("terminal", "Configure from the terminal")], "configure")
        add(root, [("copy", "Copy from one file to another"),
                   ("running-config", "Copy from current system configuration"),
                   ("startup-config", "Copy to startup configuration")], "copy_run_start")
        wr = ("write", "Write running configuration to memory, network, or terminal")
        add(root, [wr], "write_mem")
        add(root, [wr, ("memory", "Write to NV memory")], "write_mem")
        add(root, [("erase", "Erase a filesystem"),
                   ("startup-config", "Erase contents of configuration memory")], "erase_start")
        add(root, [("reload", "Halt and perform a cold restart")], "reload")
    return root


def _add_common_config(root, exit_help):
    add(root, [END], "end")
    add(root, [("exit", exit_help)], "exit_config")
    add(root, [DO, LineParam("line", "Exec Command")], "do")


def _build_config(model="2960"):
    root = Node()
    add_ops_config(root)
    add_ec_config(root)
    if model == "3560":
        add_l3_config(root)
        l3cmds.register_config(root)
    add(root, [("hostname", "Set system's network name"), WordParam("name", "This system's network name")],
        "hostname")
    add(root, [NO, ("hostname", "Set system's network name")], "no_hostname")
    vlan = ("vlan", "Vlan commands")
    add(root, [vlan, VlanListParam("vids", "ISL VLAN IDs 1-4094")], "vlan")
    add(root, [NO, vlan, VlanListParam("vids", "ISL VLAN IDs 1-4094")], "no_vlan")
    add_basic_config(root)              # hito 6.3b (ios_common)

    # hito 7a: spanning-tree global
    st = ("spanning-tree", "Spanning Tree Subsystem")
    mode = ("mode", "Spanning tree operating mode")
    add(root, [st, mode, ("pvst", "Per-Vlan spanning tree mode")], "stp_mode_pvst")
    add(root, [st, mode, ("rapid-pvst", "Per-Vlan rapid spanning tree mode")], "stp_mode_rapid")
    add(root, [NO, st, mode], "stp_mode_default")
    stv = [st, ("vlan", "VLAN Switch Spanning Tree"), VlanListParam("vids", "Spanning tree VLAN Id(s)")]
    prio = ("priority", "Set the bridge priority for the spanning tree")
    add(root, stv + [prio, IntParam("prio", 0, 61440, "bridge priority in increments of 4096")], "stp_priority")
    add(root, [NO] + stv + [prio], "no_stp_priority")
    add(root, stv, "stp_vlan_on")
    add(root, [NO] + stv, "stp_vlan_off")
    root_kw = ("root", "Configure switch as root")
    add(root, stv + [root_kw, ("primary", "Configure this switch as primary root for this spanning tree")],
        "stp_root_primary")
    add(root, stv + [root_kw, ("secondary", "Configure switch as secondary root")], "stp_root_secondary")
    add(root, [NO] + stv + [root_kw], "no_stp_priority")

    intf = ("interface", "Select an interface to configure")
    add(root, [intf, SviParam("svi")], "interface_vlan")
    add(root, [intf, IfaceParam("port")], "interface")
    add(root, [intf, ("range", "interface range command"), RangeParam("ports")], "interface_range")
    _add_common_config(root, "Exit from configure mode")
    return root


def _build_config_if(model="2960"):
    root = Node()
    add_ops_if(root)
    add_ec_if(root)
    if model == "3560":
        add_l3_if(root)
        l3cmds.register_iface(root, IFACE_PARAMS)
    desc = ("description", "Interface specific description")
    add(root, [desc, LineParam("text", "Up to 240 characters describing this interface")], "description")
    add(root, [NO, desc], "no_description")
    shut = ("shutdown", "Shutdown the selected interface")
    add(root, [shut], "shutdown")
    add(root, [NO, shut], "no_shutdown")

    sw = ("switchport", "Set switching mode characteristics")
    mode = ("mode", "Set trunking mode of the interface")
    add(root, [sw, mode, ("access", "Set trunking mode to ACCESS unconditionally")], "mode_access")
    add(root, [sw, mode, ("trunk", "Set trunking mode to TRUNK unconditionally")], "mode_trunk")
    add(root, [NO, sw, mode], "no_mode")

    acc = ("access", "Set access mode characteristics of the interface")
    accv = ("vlan", "Set VLAN when interface is in access mode")
    add(root, [sw, acc, accv, _vid("VLAN ID of the VLAN when this port is in access mode")], "access_vlan")
    add(root, [NO, sw, acc, accv], "no_access_vlan")

    tr = ("trunk", "Set trunking characteristics of the interface")
    allowed = ("allowed", "Set allowed VLAN characteristics when interface is in trunking mode")
    allv = ("vlan", "Set allowed VLANs when interface is in trunking mode")
    base = [sw, tr, allowed, allv]
    lst = lambda: VlanListParam("vids", "VLAN IDs of the allowed VLANs when this port is in trunking mode")
    add(root, base + [lst()], "allowed_set")
    add(root, base + [("add", "add VLANs to the current list"), lst()], "allowed_add")
    add(root, base + [("remove", "remove VLANs from the current list"), lst()], "allowed_remove")
    add(root, base + [("except", "all VLANs except the following"), lst()], "allowed_except")
    add(root, base + [("all", "all VLANs")], "allowed_all")
    add(root, base + [("none", "no VLANs")], "allowed_none")
    add(root, [NO] + base, "allowed_all")
    nat = ("native", "Set trunking native characteristics when interface is in trunking mode")
    natv = ("vlan", "Set native VLAN when interface is in trunking mode")
    add(root, [sw, tr, nat, natv, _vid("VLAN ID of the native VLAN when this port is in trunking mode")],
        "native_vlan")
    add(root, [NO, sw, tr, nat, natv], "no_native_vlan")

    # hito 7a: port security
    ps = ("port-security", "Security related command")
    add(root, [sw, ps], "psec")
    add(root, [NO, sw, ps], "no_psec")
    mx = ("maximum", "Max secure addresses")
    add(root, [sw, ps, mx, IntParam("max", 1, 132, "Maximum addresses")], "psec_max")
    add(root, [NO, sw, ps, mx], "no_psec_max")
    vio = ("violation", "Security violation mode")
    for kw, txt in (("protect", "Security violation protect mode"),
                    ("restrict", "Security violation restrict mode"),
                    ("shutdown", "Security violation shutdown mode")):
        add(root, [sw, ps, vio, (kw, txt)], "psec_violation_" + kw)
    add(root, [NO, sw, ps, vio], "no_psec_violation")
    ma = ("mac-address", "Secure mac address")
    sticky = ("sticky", "Configure dynamic secure addresses as sticky")
    add(root, [sw, ps, ma, MacParam("mac", "48 bit mac address")], "psec_mac")
    add(root, [NO, sw, ps, ma, MacParam("mac", "48 bit mac address")], "no_psec_mac")
    add(root, [sw, ps, ma, sticky], "psec_sticky")
    add(root, [sw, ps, ma, sticky, MacParam("mac", "48 bit mac address")], "psec_sticky_mac")
    add(root, [NO, sw, ps, ma, sticky], "no_psec_sticky")
    add(root, [NO, sw, ps, ma, sticky, MacParam("mac", "48 bit mac address")], "no_psec_mac")

    # hito 7a: spanning-tree de interfaz
    st = ("spanning-tree", "Spanning Tree Subsystem")
    pf = ("portfast", "Enable an interface to move directly to forwarding on link up")
    add(root, [st, pf], "portfast")
    add(root, [NO, st, pf], "no_portfast")
    bg = ("bpduguard", "Don't accept BPDUs on this interface")
    add(root, [st, bg, ("enable", "Enable BPDU guard for this interface")], "bpduguard")
    add(root, [st, bg, ("disable", "Disable BPDU guard for this interface")], "no_bpduguard")
    add(root, [NO, st, bg], "no_bpduguard")
    _add_common_config(root, "Exit from interface configuration mode")
    return root


def _build_config_vlan():
    root = Node()
    add(root, [("name", "Ascii name of the VLAN"), WordParam("name", "The ascii name for the VLAN")], "vlan_name")
    add(root, [NO, ("name", "Ascii name of the VLAN")], "no_vlan_name")
    _add_common_config(root, "Apply changes, bump revision number, and exit mode")
    return root


def _build_config_line():
    """config-line (line con 0 / line vty 0 15), hito 6.3b (ios_common)."""
    return build_config_line(_add_common_config)


def _build_config_svi(model="2960"):
    """config-if de una SVI (interface vlan N), hito 6.3b. Prompt (config-if)#."""
    root = Node()
    ipa = [("ip", "Interface Internet Protocol config commands"), ("address", "Set the IP address of an interface")]
    add(root, ipa + [WordParam("ip", "IP address"), WordParam("mask", "IP subnet mask")], "svi_ip")
    add(root, [NO] + ipa, "svi_no_ip")
    shut = ("shutdown", "Shutdown the selected interface")
    add(root, [shut], "svi_shutdown")
    add(root, [NO, shut], "svi_no_shutdown")
    desc = ("description", "Interface specific description")
    add(root, [desc, LineParam("text", "Up to 240 characters describing this interface")], "svi_description")
    add(root, [NO, desc], "svi_no_description")
    if model == "3560":
        add_helper(root, "svi_helper", "svi_no_helper")
        l3cmds.register_iface(root, IFACE_PARAMS)
    _add_common_config(root, "Exit from interface configuration mode")
    return root


def _build_config_router():
    root = Node()
    l3cmds.register_router_mode(root, IFACE_PARAMS)
    _add_common_config(root, "Exit from routing protocol configuration mode")
    return root


def build_trees(model):
    """Árboles por modo del modelo "2960" o "3560"."""
    cfg_if = _build_config_if(model)
    return {
        "user": _build_exec(False, model=model),
        "priv": _build_exec(True, model=model),
        "do": _build_exec(True, for_do=True, model=model),
        "config": _build_config(model),
        "config-if": cfg_if,
        "config-if-range": cfg_if,
        "config-vlan": _build_config_vlan(),
        "config-line": _build_config_line(),
        "config-svi": _build_config_svi(model),
        "config-router": _build_config_router(),
    }


TREES_BY_MODEL = {m: build_trees(m) for m in ("2960", "3560")}
TREES = TREES_BY_MODEL["2960"]
CONFIG_TREE = TREES["config"]
DO_TREE = TREES["do"]

HELP_HEADERS = {
    "user": "Exec commands:",
    "priv": "Exec commands:",
    "config": "Configure commands:",
    "config-if": "Interface configuration commands:",
    "config-if-range": "Interface configuration commands:",
    "config-vlan": "VLAN configuration commands:",
    "config-line": "Line configuration commands:",
    "config-svi": "Interface configuration commands:",
    "config-router": "Router configuration commands:",
}
