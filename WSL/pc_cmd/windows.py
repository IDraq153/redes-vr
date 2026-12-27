"""Formato de salida estilo Windows / Packet Tracer (texto puro, ``\\n``)."""


def label(name):
    """'IPv4 Address' -> '   IPv4 Address. . . . . . . . . . . : ' (Windows)."""
    s = name
    while len(s) < 33:
        s += "." if len(s) % 2 == 0 else " "
    return "   " + s + " : "


CONT = " " * len(label("X"))  # sangria de valores extra (DNS, gateway)


def kv(name, value=""):
    return label(name) + value + "\n"


def kv_multi(name, values):
    if not values:
        return kv(name, "")
    out = kv(name, values[0])
    for v in values[1:]:
        out += CONT + v + "\n"
    return out


def mac_windows(mac):
    return (mac or "00:00:00:00:00:00").upper().replace(":", "-")


def ms(value):
    """Tiempo de ping: 'time<1ms' / 'time=3ms'."""
    if value is None:
        return None
    if value < 1:
        return "<1ms"
    return "=%dms" % int(round(value))


def ms_value(value):
    return 0 if value < 1 else int(round(value))


def ping_stats(target_ip, sent, received, times):
    lost = sent - received
    pct = int(lost * 100 / sent) if sent else 0
    out = ("\nPing statistics for %s:\n"
           "    Packets: Sent = %d, Received = %d, Lost = %d (%d%% loss),\n"
           % (target_ip, sent, received, lost, pct))
    if times:
        vals = [ms_value(t) for t in times]
        out += ("Approximate round trip times in milli-seconds:\n"
                "    Minimum = %dms, Maximum = %dms, Average = %dms\n"
                % (min(vals), max(vals), int(round(sum(vals) / len(vals)))))
    return out


def tracert_cell(t):
    if t is None:
        return "     *   "
    if t < 1:
        return "    <1 ms"
    return "%6d ms" % int(round(t))


def tracert_line(hop, times, ip):
    times = (list(times) + [None, None, None])[:3]
    cells = "".join(tracert_cell(t) for t in times)
    if ip is None or all(t is None for t in times):
        return "%3d%s  Request timed out.\n" % (hop, cells)
    return "%3d%s  %s\n" % (hop, cells, ip)


HELP = (
    "Available Commands\n"
    "?           Display the list of available commands\n"
    "arp         Display the arp table\n"
    "cls         Clear screen\n"
    "exit        Quit the command prompt\n"
    "help        Display the list of available commands\n"
    "hostname    Display the host name\n"
    "ipconfig    Display network configuration and parameters\n"
    "netstat     Displays protocol statistics and current TCP/IP network "
    "connections\n"
    "nslookup    DNS Lookup\n"
    "ping        Send echo messages\n"
    "ssh         Open a secure shell session (ssh -l user target)\n"
    "telnet      Telnet client\n"
    "tracert     Trace route to remote host\n"
)

IPCONFIG_USAGE = (
    "\nUSAGE:\n"
    "    ipconfig [/? | /all | /renew | /release | /flushdns]\n"
    "\nwhere\n"
    "    /?           Display this help message\n"
    "    /all         Display full configuration information.\n"
    "    /release     Release the IPv4 address for the specified adapter.\n"
    "    /renew       Renew the IPv4 address for the specified adapter.\n"
    "    /flushdns    Purges the DNS Resolver cache.\n"
)

PING_USAGE = (
    "\nUsage: ping [-t] [-n count] [-l size] [-w timeout] target_name\n"
    "\nOptions:\n"
    "    -t             Ping the specified host until stopped.\n"
    "                   To stop - type Control-C.\n"
    "    -n count       Number of echo requests to send.\n"
    "    -l size        Send buffer size.\n"
    "    -w timeout     Timeout in milliseconds to wait for each reply.\n"
)

TRACERT_USAGE = (
    "\nUsage: tracert [-d] [-h maximum_hops] [-w timeout] target_name\n"
    "\nOptions:\n"
    "    -d                 Do not resolve addresses to hostnames.\n"
    "    -h maximum_hops    Maximum number of hops to search for target.\n"
    "    -w timeout         Wait timeout milliseconds for each reply.\n"
)

ARP_USAGE = (
    "\nDisplays and modifies the IP-to-Physical address translation tables "
    "used by\naddress resolution protocol (ARP).\n"
    "\nARP -a\nARP -d\n"
    "\n  -a            Displays current ARP entries.\n"
    "  -d            Deletes all the ARP entries.\n"
)
