"""Árboles de comandos del router por modo. Cada hoja nombra un método `h_<nombre>`
de IOSRouterSession (mismo esquema que ios_sim/commands.py).

Hito 7a: interface loopback N, ip helper-address, show ip interface [IF], no ip routing.
Para añadir un comando (Fase 7: access-list, ip nat, ...):
  1. add(<ARBOL>, [("palabra", "ayuda IOS"), Param...], "nombre")
  2. escribir IOSRouterSession.h_nombre(self, args)
  3. si cambia el plano de datos, traducirlo en backend.py (o frr.py)
"""
from .parser import Node, add, IntParam, WordParam, LineParam
from ios_common import l3cmds
from ios_common.commands import add_basic_show, add_basic_exec, add_basic_config, build_config_line
from .params import IPv4Param, RouterIfaceParam
from . import acl, nat, dhcp, extras

SHOW = ("show", "Show running system information")
EXIT_EXEC = ("exit", "Exit from the EXEC")
IFACE_PARAMS = [lambda: RouterIfaceParam("port")]
DO = ("do", "To run exec commands in config mode")
END = ("end", "Exit from configure mode")
NO = ("no", "Negate a command or set its defaults")
INTF = ("interface", "Select an interface to configure")


def _build_show(root, priv):
    ip = ("ip", "IP information")
    ipint = ("interface", "IP interface status and configuration")
    add(root, [SHOW, ip, ipint, ("brief", "Brief summary of IP status and configuration")], "show_ip_int_brief")
    add(root, [SHOW, ip, ipint], "show_ip_int")                       # hito 7a
    add(root, [SHOW, ip, ipint, RouterIfaceParam("port")], "show_ip_int")
    route = ("route", "IP routing table")
    add(root, [SHOW, ip, route], "show_ip_route")
    add(root, [SHOW, ip, route, ("connected", "Connected networks")], "show_ip_route_connected")
    add(root, [SHOW, ip, route, ("static", "Static routes")], "show_ip_route_static")
    intf = ("interfaces", "Interface status and configuration")
    add(root, [SHOW, intf], "show_interfaces")
    add(root, [SHOW, intf, RouterIfaceParam("port")], "show_interfaces")
    add_basic_show(root)                 # version, clock, history, flash: (ios_common)
    if priv:
        add(root, [SHOW, ("running-config", "Current operating configuration")], "show_run")
        add(root, [SHOW, ("startup-config", "Contents of startup-configuration")], "show_start")


def _build_exec(priv, for_do=False):
    root = Node()
    _build_show(root, priv)
    add_basic_exec(root, priv)           # terminal length, clock set (ios_common)
    # ping / traceroute (los ejecuta console_server en el contenedor) y día a día
    extras.register_exec(root, priv)
    l3cmds.register_exec(root, priv, IFACE_PARAMS)
    acl.register_exec(root, priv)
    nat.register_exec(root, priv)
    dhcp.register_exec(root, priv)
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


def _build_config():
    root = Node()
    add(root, [("hostname", "Set system's network name"), WordParam("name", "This system's network name")],
        "hostname")
    add(root, [NO, ("hostname", "Set system's network name")], "no_hostname")
    add(root, [INTF, RouterIfaceParam("port")], "interface")
    add(root, [NO, INTF, RouterIfaceParam("port")], "no_interface")

    ip = ("ip", "Global IP configuration subcommands")
    add(root, [ip, ("routing", "Enable IP routing")], "ip_routing")
    add(root, [NO, ip, ("routing", "Enable IP routing")], "no_ip_routing")       # hito 7a
    route = ("route", "Establish static routes")
    base = [ip, route, IPv4Param("net", "Destination prefix"), IPv4Param("mask", "Destination prefix mask")]
    nh = lambda: IPv4Param("nh", "Forwarding router's address")
    ex = lambda: RouterIfaceParam("exit")
    dist = lambda: IntParam("dist", 1, 255, "Distance metric for this route")
    for tail in ([nh()], [nh(), dist()], [ex()], [ex(), dist()], [ex(), nh()], [ex(), nh(), dist()]):
        add(root, base + tail, "ip_route")
    for tail in ([], [nh()], [ex()], [ex(), nh()], [nh(), dist()], [ex(), dist()], [ex(), nh(), dist()]):
        add(root, [NO] + base + tail, "no_ip_route")

    l3cmds.register_config(root)
    acl.register_config(root)
    nat.register_config(root)
    dhcp.register_config(root)
    extras.register_config(root)
    add_basic_config(root)               # enable secret, banner, line, username... (ios_common)
    _add_common_config(root, "Exit from configure mode")
    return root


def _add_iface_common(root):
    desc = ("description", "Interface specific description")
    add(root, [desc, LineParam("text", "Up to 240 characters describing this interface")], "description")
    add(root, [NO, desc], "no_description")
    shut = ("shutdown", "Shutdown the selected interface")
    add(root, [shut], "shutdown")
    add(root, [NO, shut], "no_shutdown")
    ip = ("ip", "Interface Internet Protocol config commands")
    addr = ("address", "Set the IP address of an interface")
    add(root, [ip, addr, IPv4Param("ip", "IP address"), IPv4Param("mask", "IP subnet mask")], "ip_address")
    add(root, [NO, ip, addr], "no_ip_address")
    add(root, [NO, ip, addr, IPv4Param("ip", "IP address"), IPv4Param("mask", "IP subnet mask")],
        "no_ip_address")
    # Servicios S1: relay DHCP (dnsmasq --dhcp-relay en el contenedor, ver backend.relay_commands)
    hlp = ("helper-address", "Specify a destination address for UDP broadcasts")
    add(root, [ip, hlp, IPv4Param("addr", "IP destination address")], "ip_helper")
    add(root, [NO, ip, hlp], "no_ip_helper")
    add(root, [NO, ip, hlp, IPv4Param("addr", "IP destination address")], "no_ip_helper")


def _build_config_if():
    root = Node()
    _add_iface_common(root)
    acl.register_iface(root)
    nat.register_iface(root)
    l3cmds.register_iface(root, IFACE_PARAMS)
    _add_common_config(root, "Exit from interface configuration mode")
    return root


def _build_config_subif():
    root = Node()
    _add_iface_common(root)
    acl.register_iface(root)
    nat.register_iface(root)
    l3cmds.register_iface(root, IFACE_PARAMS)
    enc = ("encapsulation", "Set encapsulation type for an interface")
    dq = ("dot1Q", "IEEE 802.1Q Virtual LAN")
    vid = lambda: IntParam("vid", 1, 4094, "IEEE 802.1Q VLAN ID")
    add(root, [enc, dq, vid()], "encapsulation")
    add(root, [enc, dq, vid(), ("native", "Make this as native vlan")], "encapsulation_native")
    add(root, [NO, enc, dq], "no_encapsulation")
    add(root, [NO, enc, dq, vid()], "no_encapsulation")
    _add_common_config(root, "Exit from interface configuration mode")
    return root


def _build_config_router():
    """router ospf N (ios_common.l3cmds; FRR en el contenedor)."""
    root = Node()
    l3cmds.register_router_mode(root, IFACE_PARAMS)
    _add_common_config(root, "Exit from routing protocol configuration mode")
    return root


def _build_nacl():
    root = Node()
    acl.register_nacl(root)
    _add_common_config(root, "Exit from access-list configuration mode")
    return root


def _build_dhcp_config():
    root = Node()
    dhcp.register_pool(root)
    _add_common_config(root, "Exit from DHCP pool configuration mode")
    return root


USER_TREE = _build_exec(priv=False)
PRIV_TREE = _build_exec(priv=True)
DO_TREE = _build_exec(priv=True, for_do=True)
CONFIG_TREE = _build_config()
CONFIG_IF_TREE = _build_config_if()
CONFIG_SUBIF_TREE = _build_config_subif()
CONFIG_ROUTER_TREE = _build_config_router()
CONFIG_LINE_TREE = build_config_line(_add_common_config)
acl.register_line(CONFIG_LINE_TREE)
NACL_TREE = _build_nacl()
DHCP_TREE = _build_dhcp_config()

TREES = {
    "user": USER_TREE,
    "priv": PRIV_TREE,
    "config": CONFIG_TREE,
    "config-if": CONFIG_IF_TREE,
    "config-subif": CONFIG_SUBIF_TREE,
    "config-router": CONFIG_ROUTER_TREE,
    "config-line": CONFIG_LINE_TREE,
    "config-std-nacl": NACL_TREE,
    "config-ext-nacl": NACL_TREE,
    "dhcp-config": DHCP_TREE,
}

HELP_HEADERS = {
    "user": "Exec commands:",
    "priv": "Exec commands:",
    "config": "Configure commands:",
    "config-if": "Interface configuration commands:",
    "config-subif": "Interface configuration commands:",
    "config-router": "Router configuration commands:",
    "config-line": "Line configuration commands:",
    "config-std-nacl": "Standard Access List configuration commands:",
    "config-ext-nacl": "Extended Access List configuration commands:",
    "dhcp-config": "DHCP pool configuration commands:",
}
