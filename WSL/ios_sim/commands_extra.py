"""Comandos añadidos con el switch capa 3: operación diaria (ambos modelos) y L3 (3560)."""
import re

from ios_common.parser import MacParam, Param
from .parser import add, IntParam, WordParam, IfaceParam, SviParam

SHOW = ("show", "Show running system information")
NO = ("no", "Negate a command or set its defaults")
IP = ("ip", "IP information")
IPC = ("ip", "Global IP configuration subcommands")
IPI = ("ip", "Interface Internet Protocol config commands")
INTF = ("interfaces", "Interface status and configuration")


class VlanIdParam(Param):
    """'id N' como un solo parámetro, sin línea de ayuda (no altera 'show vlan ?')."""

    def match(self, tokens, i, line):
        if (i + 1 < len(tokens) and "id".startswith(tokens[i].text.lower()) and tokens[i + 1].text.isdigit()
                and 1 <= int(tokens[i + 1].text) <= 4094):
            return int(tokens[i + 1].text), 2
        return None


class PoParam(Param):
    """'po1', 'port-channel1' o 'port-channel 1'."""

    def match(self, tokens, i, line):
        m = re.match(r"(?i)^(po(?:rt-channel|rt-channe|rt-chann|rt-chan|rt-cha|rt-ch|rt-c|rt-|rt|r)?)([0-9]*)$",
                     tokens[i].text)
        if not m:
            return None
        if m.group(2):
            n, used = int(m.group(2)), 1
        elif i + 1 < len(tokens) and tokens[i + 1].text.isdigit():
            n, used = int(tokens[i + 1].text), 2
        else:
            return None
        return (n, used) if 1 <= n <= 48 else None

    def help_lines(self):
        return [("Port-channel", "Ethernet Channel of interfaces")]


def add_ec_show(root):
    ec = ("etherchannel", "EtherChannel information")
    add(root, [SHOW, ec], "show_etherchannel")
    add(root, [SHOW, ec, ("summary", "One-line summary per channel-group")], "show_etherchannel")
    add(root, [SHOW, INTF, PoParam("po")], "show_int_po")
    add(root, [SHOW, INTF, PoParam("po"), ("switchport", "Show interface switchport information")],
        "show_int_po_switchport")


def add_ec_config(root):
    intf = ("interface", "Select an interface to configure")
    add(root, [intf, PoParam("po")], "interface_po")
    add(root, [NO, intf, PoParam("po")], "no_interface_po")


def add_ec_if(root):
    cg = ("channel-group", "Etherchannel/port bundling configuration")
    base = [cg, IntParam("group", 1, 48, "Channel group number"), ("mode", "Etherchannel Mode of the interface")]
    for kw, text in (("active", "Enable LACP unconditionally"), ("auto", "Enable PAgP only if a PAgP device is detected"),
                     ("desirable", "Enable PAgP unconditionally"), ("on", "Enable Etherchannel only"),
                     ("passive", "Enable LACP only if a LACP device is detected")):
        add(root, base + [(kw, text)], "channel_group_" + kw)
    add(root, [NO, cg], "no_channel_group")


def add_ops_show(root, priv):
    cnt = ("counters", "Show interface counters")
    add(root, [SHOW, INTF, cnt], "show_counters")
    add(root, [SHOW, INTF, ("description", "Show interface description")], "show_int_description")
    add(root, [SHOW, ("vlan", "VTP VLAN status"), VlanIdParam("vid")], "show_vlan_id")
    for mac in ([("mac", "MAC configuration"), ("address-table", "MAC forwarding table")],
                [("mac-address-table", "MAC forwarding table")]):
        add(root, [SHOW] + mac + [("address", "address keyword"), MacParam("mac", "48 bit mac address")],
            "show_mac_addr")
        add(root, [SHOW] + mac + [("count", "count keyword")], "show_mac_count")
        add(root, [SHOW] + mac + [("aging-time", "aging-time keyword")], "show_mac_aging")
    add(root, [SHOW, ("arp", "ARP table")], "show_arp")
    add(root, [SHOW, IP, ("arp", "IP ARP table")], "show_arp")
    add(root, [SHOW, IP, ("ssh", "Information on SSH")], "show_ip_ssh")
    ipi = [SHOW, IP, ("interface", "IP interface status and configuration")]
    add(root, ipi, "show_ip_int")
    add(root, ipi + [IfaceParam("port")], "show_ip_int")
    add(root, ipi + [SviParam("svi")], "show_ip_int")
    add(root, [SHOW, ("logging", "Show the contents of logging buffers")], "show_logging")
    add(root, [SHOW, ("users", "Display information about terminal lines")], "show_users")
    if priv:
        ntp = ("ntp", "Network time protocol")
        add(root, [SHOW, ntp, ("status", "NTP status")], "show_ntp_status")
        add(root, [SHOW, ntp, ("associations", "NTP associations")], "show_ntp_associations")
    cdp = ("cdp", "CDP information")
    nb = ("neighbors", "CDP neighbor entries")
    add(root, [SHOW, cdp], "show_cdp")
    add(root, [SHOW, cdp, nb], "show_cdp_neighbors")
    add(root, [SHOW, cdp, nb, ("detail", "Show detailed information")], "show_cdp_detail")
    if priv:
        rc = [SHOW, ("running-config", "Current operating configuration"),
              ("interface", "Show interface configuration")]
        add(root, rc + [IfaceParam("port")], "show_run_int")
        add(root, rc + [SviParam("svi")], "show_run_int")


def add_ops_exec(root, priv):
    add(root, [("ping", "Send echo messages"), WordParam("host", "Ping destination address")], "ping")
    add(root, [("traceroute", "Trace route to destination"), WordParam("host", "Trace route to destination")],
        "traceroute")
    term = ("terminal", "Set terminal line parameters")
    add(root, [term, ("monitor", "Copy debug output to the current terminal line")], "term_monitor")
    add(root, [term, ("no", "Negate a command or set its defaults"),
               ("monitor", "Copy debug output to the current terminal line")], "term_no_monitor")
    add(root, [("dir", "List files on a filesystem")], "dir")
    add(root, [("dir", "List files on a filesystem"), ("flash:", "Directory or file name")], "dir")
    if priv:
        clear = ("clear", "Reset functions")
        add(root, [clear, ("counters", "Clear counters on one or all interfaces")], "clear_counters")
        add(root, [clear, ("arp-cache", "Clear the entire ARP cache")], "clear_arp")
        add(root, [clear, ("mac", "MAC forwarding table"), ("address-table", "MAC forwarding table"),
                   ("dynamic", "dynamic entry type")], "clear_mac")
        add(root, [("write", "Write running configuration to memory, network, or terminal"),
                   ("erase", "Erase NV memory")], "erase_start")
        add(root, [("erase", "Erase a filesystem"), ("nvram:", "Filesystem to be erased")], "erase_start")


def add_ops_config(root):
    log = ("logging", "Modify message logging facilities")
    lh = ("host", "Set syslog server IP address and parameters")
    for pre, name in (([], "logging_host"), ([NO], "no_logging_host")):
        add(root, pre + [log, lh, WordParam("ip", "IP address of the syslog server")], name)
        add(root, pre + [log, WordParam("ip", "IP address of the logging host")], name)
    ntp = [("ntp", "Configure NTP"), ("server", "Configure NTP server")]
    add(root, ntp + [WordParam("ip", "IP address of peer")], "ntp_server")
    add(root, [NO] + ntp + [WordParam("ip", "IP address of peer")], "no_ntp_server")
    crypto = ("crypto", "Encryption module")
    key = ("key", "Long term key operations")
    rsa = ("rsa", "Generate RSA keys")
    gen = [crypto, key, ("generate", "Generate new keys"), rsa]
    mod = [("modulus", "Provide number of modulus bits on the command line"),
           IntParam("bits", 360, 4096, "size of the key modulus")]
    gk = [("general-keys", "Generate a general purpose RSA key pair")]
    for spec in (gen, gen + mod, gen + gk, gen + gk + mod):
        add(root, spec, "rsa_generate")
    add(root, [crypto, key, ("zeroize", "Remove keys"), rsa], "rsa_zeroize")
    ssh = ("ssh", "Configure ssh options")
    ver = ("version", "Specify protocol version to be supported")
    add(root, [IPC, ssh, ver, IntParam("v", 1, 2, "Protocol version")], "ssh_version")
    add(root, [NO, IPC, ssh, ver], "no_ssh_version")
    cdp = ("cdp", "Global CDP configuration subcommands")
    run = ("run", "Enable CDP")
    add(root, [cdp, run], "cdp_run")
    add(root, [NO, cdp, run], "no_cdp_run")


def add_ops_if(root):
    cdp = ("cdp", "CDP interface subcommands")
    en = ("enable", "Enable CDP on interface")
    add(root, [cdp, en], "cdp_enable")
    add(root, [NO, cdp, en], "no_cdp_enable")
    speed = ("speed", "Configure speed operation.")
    for kw in ("10", "100", "1000", "auto"):
        add(root, [speed, (kw, "Force %s operation" % kw)], "speed_" + kw)
    add(root, [NO, speed], "speed_auto")
    duplex = ("duplex", "Configure duplex operation.")
    for kw in ("auto", "full", "half"):
        add(root, [duplex, (kw, "%s duplex operation" % kw.capitalize())], "duplex_" + kw)
    add(root, [NO, duplex], "duplex_auto")


def add_l3_show(root):
    r = [SHOW, IP, ("route", "IP routing table")]
    add(root, r, "show_ip_route")


def add_l3_config(root):
    rt = ("routing", "Enable IP routing")
    add(root, [IPC, rt], "ip_routing")
    add(root, [NO, IPC, rt], "no_ip_routing")
    route = ("route", "Establish static routes")
    base = [IPC, route, WordParam("net", "Destination prefix"), WordParam("mask", "Destination prefix mask")]
    ad = lambda: IntParam("ad", 1, 255, "Distance metric for this route")
    out = lambda: IfaceParam("out")
    nh = lambda: WordParam("nh", "Forwarding router's address")
    for tail in ([out()], [out(), ad()], [out(), nh()], [out(), nh(), ad()], [nh()], [nh(), ad()]):
        add(root, base + tail, "ip_route")
        add(root, [NO] + base + tail, "no_ip_route")
    add(root, [NO] + base, "no_ip_route")


def add_helper(root, on, off):
    h = ("helper-address", "Specify a destination address for UDP broadcasts")
    add(root, [IPI, h, WordParam("ip", "IP destination address")], on)
    add(root, [NO, IPI, h], off)
    add(root, [NO, IPI, h, WordParam("ip", "IP destination address")], off)


def add_l3_if(root):
    sw = ("switchport", "Set switching mode characteristics")
    add(root, [sw], "switchport")
    add(root, [NO, sw], "no_switchport")
    enc = [sw, ("trunk", "Set trunking characteristics of the interface"),
           ("encapsulation", "Set trunking encapsulation when interface is in trunking mode")]
    add(root, enc + [("dot1q", "Interface uses only 802.1q trunking encapsulation when trunking")], "encap_dot1q")
    add(root, [NO] + enc, "no_encap")
    addr = ("address", "Set the IP address of an interface")
    add(root, [IPI, addr, WordParam("ip", "IP address"), WordParam("mask", "IP subnet mask")], "if_ip")
    add(root, [NO, IPI, addr], "if_no_ip")
    add_helper(root, "if_helper", "if_no_helper")
