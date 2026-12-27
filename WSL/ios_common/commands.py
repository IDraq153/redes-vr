"""Comandos básicos de IOS comunes a switch y router (hito 6.3b, extraídos en 6.4).

Cada equipo construye sus árboles y llama a estas funciones para añadir lo común.
Las hojas nombran manejadores `h_<nombre>` de ios_common.session.BasicSessionMixin.
"""
from .parser import Node, add, IntParam, WordParam, LineParam

SHOW = ("show", "Show running system information")
NO = ("no", "Negate a command or set its defaults")


def add_basic_show(root):
    add(root, [SHOW, ("version", "System hardware and software status")], "show_version")
    add(root, [SHOW, ("clock", "Display the system clock")], "show_clock")
    add(root, [SHOW, ("history", "Display the session command history")], "show_history")
    add(root, [SHOW, ("flash:", "display information about flash: file system")], "show_flash")


def add_basic_exec(root, priv):
    add(root, [("telnet", "Open a telnet connection"),
               WordParam("host", "IP address or hostname of a remote system")], "telnet")
    add(root, [("telnet", "Open a telnet connection"),
               WordParam("host", "IP address or hostname of a remote system"),
               IntParam("port", 1, 65535, "Port number")], "telnet")
    add(root, [("ssh", "Open a secure shell client connection"), ("-l", "Log in using this user name"),
               WordParam("user", "Login name"),
               WordParam("host", "IP address or hostname of a remote system")], "ssh")
    term = ("terminal", "Set terminal line parameters")
    add(root, [term, ("length", "Set number of lines on a screen"),
               IntParam("n", 0, 512, "Number of lines on screen (0 for no pausing)")], "terminal_length")
    add(root, [term, ("no", "Negate a command or set its defaults"),
               ("length", "Set number of lines on a screen")], "terminal_length")
    if priv:
        add(root, [("clock", "Manage the system clock"), ("set", "Set the time and date"),
                   LineParam("when", "hh:mm:ss  Current Time + day month year")], "clock_set")


def add_basic_config(root):
    en = ("enable", "Modify enable password parameters")
    add(root, [en, ("secret", "Assign the privileged level secret"),
               WordParam("pw", "The UNENCRYPTED (cleartext) 'enable' secret")], "enable_secret")
    add(root, [en, ("password", "Assign the privileged level password"),
               WordParam("pw", "The UNENCRYPTED (cleartext) 'enable' password")], "enable_password")
    add(root, [NO, en, ("secret", "Assign the privileged level secret")], "no_enable_secret")
    add(root, [NO, en, ("password", "Assign the privileged level password")], "no_enable_password")
    spe = [("service", "Modify use of network based services"),
           ("password-encryption", "Encrypt system passwords")]
    add(root, spe, "service_pe")
    add(root, [NO] + spe, "no_service_pe")
    motd = [("banner", "Define a login banner"), ("motd", "Set Message of the Day banner")]
    add(root, motd + [LineParam("text", "c banner-text c, where 'c' is a delimiting character")], "banner_motd")
    add(root, [NO] + motd, "no_banner_motd")
    ip = ("ip", "Global IP configuration subcommands")
    lk = ("domain-lookup", "Enable IP Domain Name System hostname translation")
    add(root, [ip, lk], "domain_lookup")
    add(root, [NO, ip, lk], "no_domain_lookup")
    dn = ("domain-name", "Define the default domain name")
    add(root, [ip, dn, WordParam("name", "Default domain name")], "domain_name")
    add(root, [NO, ip, dn], "no_domain_name")
    gw = ("default-gateway", "Specify default gateway (if not routing IP)")
    add(root, [ip, gw, WordParam("ip", "IP address of default gateway")], "default_gateway")
    add(root, [NO, ip, gw], "no_default_gateway")
    un = ("username", "Establish User Name Authentication")
    user = WordParam("user", "User name")
    for pre in ([], [("privilege", "Set user privilege level"), IntParam("priv", 0, 15, "User privilege level")]):
        add(root, [un, user] + pre + [("secret", "Specify the secret for the user"),
                                      WordParam("pw", "The UNENCRYPTED (cleartext) user secret")], "username_secret")
        add(root, [un, user] + pre + [("password", "Specify the password for the user"),
                                      WordParam("pw", "The UNENCRYPTED (cleartext) user password")], "username_password")
    add(root, [NO, un, WordParam("user", "User name")], "no_username")
    ln = ("line", "Configure a terminal line")
    add(root, [ln, ("console", "Primary terminal line"), IntParam("first", 0, 0, "First Line number")], "line_con")
    vty = ("vty", "Virtual terminal")
    add(root, [ln, vty, IntParam("first", 0, 15, "First Line number")], "line_vty")
    add(root, [ln, vty, IntParam("first", 0, 15, "First Line number"),
               IntParam("last", 1, 15, "Last Line number")], "line_vty")


def build_config_line(add_common_config):
    """Árbol de config-line (line con 0 / line vty). `add_common_config(root, ayuda_exit)`
    lo aporta cada equipo (end, exit, do)."""
    root = Node()
    pw = ("password", "Set a password")
    add(root, [pw, LineParam("pw", "The UNENCRYPTED (cleartext) line password")], "line_password")
    add(root, [NO, pw], "no_line_password")
    lg = ("login", "Enable password checking")
    add(root, [lg], "login")
    add(root, [lg, ("local", "Local password checking")], "login_local")
    add(root, [NO, lg], "no_login")
    ls = [("logging", "Modify message logging facilities"),
          ("synchronous", "Synchronized message output")]
    add(root, ls, "logging_sync")
    add(root, [NO] + ls, "no_logging_sync")
    et = ("exec-timeout", "Set the EXEC timeout")
    add(root, [et, IntParam("m", 0, 35791, "Timeout in minutes")], "exec_timeout")
    add(root, [et, IntParam("m", 0, 35791, "Timeout in minutes"),
               IntParam("s", 0, 2147483, "Timeout in seconds")], "exec_timeout")
    add(root, [NO, et], "no_exec_timeout")
    ti = [("transport", "Define transport protocols for line"),
          ("input", "Define which protocols to use when connecting to the terminal server")]
    for kw, txt in (("all", "All protocols"), ("none", "No protocols"),
                    ("ssh", "TCP/IP SSH protocol"), ("telnet", "TCP/IP Telnet protocol")):
        add(root, ti + [(kw, txt)], "transport_" + kw)
    # "transport input ssh telnet" (en cualquier orden): los dos protocolos = all
    add(root, ti + [("ssh", "TCP/IP SSH protocol"), ("telnet", "TCP/IP Telnet protocol")], "transport_all")
    add(root, ti + [("telnet", "TCP/IP Telnet protocol"), ("ssh", "TCP/IP SSH protocol")], "transport_all")
    add_common_config(root, "Exit from line configuration mode")
    return root
