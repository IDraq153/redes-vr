"""Fidelidad del día a día en un 2911: contadores reales, ARP, syslog, SSH, ping extendido...

Con efecto real: show interfaces (contadores/MAC del kernel), show arp, clear arp-cache,
ping (tamaño, origen, timeout), ip host (resuelve en ping/traceroute).
Solo configuración/salida (sin demonio detrás): logging host, ntp server, crypto key,
ip ssh version, show users.
"""
import re

from ios_common import basic as CB
from ios_common import netsvc
from ios_common.commands import SHOW
from ios_common.parser import Param, IntParam, LineParam, add
from ios_common.sysfs import dump_argv, parse_dump, to_int

from . import probe
from .interfaces import is_loop, is_sub, parent, long_name, sort_key
from .ipv4 import parse_ip, fmt_ip, mask_to_len, len_to_mask, network
from .params import IPv4Param, RouterIfaceParam
from .routing import iface_state, sorted_ifaces, connected_routes, static_routes
from .util import sh

HOST_RE = re.compile(r"^[A-Za-z][A-Za-z0-9_.-]{0,62}$")
LOG_SIZE = 200
SYSLOG_RE = re.compile(r"^%[A-Z0-9_]+-\d-[A-Z0-9_]+:")
STATS = ("rx_packets", "rx_bytes", "tx_packets", "tx_bytes", "rx_errors", "rx_dropped",
         "tx_errors", "tx_dropped", "collisions", "multicast", "rx_crc_errors")


def _ios_mac(text):
    h = text.replace(":", "").lower()
    return "%s.%s.%s" % (h[0:4], h[4:8], h[8:12])


# --- contadores de interfaz ---------------------------------------------------------
def counters_argv(devs):
    globs = []
    for d in devs:
        globs += ["/sys/class/net/%s/address" % d] + ["/sys/class/net/%s/statistics/%s" % (d, s) for s in STATS]
    return dump_argv(globs)


def apply_counters(rt, devmap, text):
    """devmap {puerto: dev}; vuelca MAC y contadores reales en el Runtime."""
    values = parse_dump(text)
    for port, dev in devmap.items():
        base = "/sys/class/net/%s/" % dev
        if base + "address" in values:
            rt.macs[port] = _ios_mac(values[base + "address"])
        got = {s: to_int(values[base + "statistics/" + s], 0) for s in STATS
               if base + "statistics/" + s in values}
        if got:
            rt.counters[port] = got


# --- ARP -------------------------------------------------------------------------------
def show_arp(cfg, rt, ifmap, text):
    neigh, _, links = (text or "").partition("##links")
    by_dev = {ifmap.dev(n): n for n in cfg["interfaces"]}
    macs = {}
    for m in re.finditer(r"^\d+:\s+([^:@\s]+)(?:@\S+)?:.*?link/ether ([0-9a-f:]{17})", links, re.M):
        macs[m.group(1)] = m.group(2)
    rows = []
    for name in sorted_ifaces(cfg):
        ifc = cfg["interfaces"][name]
        if ifc.get("ip") and not is_loop(name) and iface_state(cfg, rt, name)[1] and ifmap.dev(name) in macs:
            rows.append((ifc["ip"][0], "-", _ios_mac(macs[ifmap.dev(name)]), long_name(name)))
    for line in neigh.splitlines():
        f = line.split()
        if len(f) < 4 or f[1] != "dev" or f[2] not in by_dev or parse_ip(f[0]) is None:
            continue
        if "lladdr" in f:
            rows.append((f[0], "0", _ios_mac(f[f.index("lladdr") + 1]), long_name(by_dev[f[2]])))
        elif f[-1] in ("INCOMPLETE", "FAILED"):
            rows.append((f[0], "0", "Incomplete", ""))
    fmt = "%-9s %-16s %9s   %-15s %-6s %s"
    L = [fmt % ("Protocol", "Address", "Age (min)", "Hardware Addr", "Type", "Interface")]
    for ip, age, mac, iface in sorted(rows, key=lambda r: parse_ip(r[0])):
        L.append((fmt % ("Internet", ip, age, mac, "ARPA", iface)).rstrip())
    return "\n".join(L)


# --- varios show --------------------------------------------------------------------
def show_protocols(cfg, rt):
    L = ["Global values:", "  Internet Protocol routing is %s"
         % ("enabled" if cfg.get("ip_routing", True) else "disabled")]
    for name in sorted_ifaces(cfg):
        status, proto = iface_state(cfg, rt, name)
        L.append("%s is %s, line protocol is %s" % (long_name(name), status, "up" if proto else "down"))
        ip = cfg["interfaces"][name].get("ip")
        if ip:
            L.append("  Internet address is %s/%d" % (ip[0], mask_to_len(parse_ip(ip[1]))))
    return "\n".join(L)


def show_logging(cfg, log):
    hosts = cfg.get("logging_hosts") or []
    L = ["Syslog logging: enabled (0 messages dropped, 0 messages rate-limited, 0 flushes, "
         "0 overruns, xml disabled, filtering disabled)", "",
         "    Console logging: level debugging, %d messages logged, xml disabled," % len(log),
         "                     filtering disabled",
         "    Monitor logging: level debugging, 0 messages logged, xml disabled,",
         "                     filtering disabled",
         "    Buffer logging:  level debugging, %d messages logged, xml disabled," % len(log),
         "                     filtering disabled",
         "    Trap logging: level informational, %d message lines logged" % len(log)]
    L += ["        Logging to %s  (udp port 514, audit disabled, link up)" % h for h in hosts]
    L += ["", "Log Buffer (8192 bytes):"] + log
    return "\n".join(L)


def show_route_to(cfg, rt, addr):
    ip = parse_ip(addr)
    found = []
    for r in connected_routes(cfg, rt):
        if network(ip, r["len"]) == r["net"]:
            found.append((r["len"], "connected", 0, ["  * directly connected, via %s" % long_name(r["iface"])], r["net"]))
    for r in static_routes(cfg, rt):
        if network(ip, r["len"]) == r["net"]:
            p = r["paths"][0]
            via = "  * %s" % p["nh"] if p["nh"] else "  * directly connected, via %s" % long_name(p["iface"])
            found.append((r["len"], "static", r["distance"], [via], r["net"]))
    if not found:
        return "% Network not in table"
    length, kind, dist, paths, net = max(found, key=lambda f: (f[0], -f[2]))
    L = ["Routing entry for %s/%d" % (fmt_ip(net), length),
         '  Known via "%s", distance %d, metric 0%s' % (kind, dist, " (connected)" if kind == "connected" else ""),
         "  Routing Descriptor Blocks:"]
    return "\n".join(L + paths + ["      Route metric is 0, traffic share count is 1"])


def config_lines_global(cfg):
    L = ["ip host %s %s" % (n, ip) for n, ip in sorted((cfg.get("hosts") or {}).items())]
    if cfg.get("ssh_version"):
        L.append("ip ssh version %d" % cfg["ssh_version"])
    return L


def config_lines_tail(cfg):
    return ["logging host %s" % h for h in cfg.get("logging_hosts") or []]


def config_lines_end(cfg):
    return ["ntp server %s" % h for h in cfg.get("ntp_servers") or []]


# --- árbol de comandos ----------------------------------------------------------------
class HostParam(Param):
    """Destino de ping/traceroute: A.B.C.D o nombre ('ip host')."""

    def match(self, tokens, i, line):
        t = tokens[i].text
        n = parse_ip(t)
        if n is not None:
            return fmt_ip(n), 1
        return (t, 1) if HOST_RE.match(t) else None

    def help_lines(self):
        return [("A.B.C.D", "Target IP address"), ("WORD", self.text)]


class SourceParam(Param):
    def match(self, tokens, i, line):
        r = RouterIfaceParam("src").match(tokens, i, line)
        if r:
            return r
        n = parse_ip(tokens[i].text)
        return (fmt_ip(n), 1) if n is not None else None

    def help_lines(self):
        return [("A.B.C.D", "Source address"), ("GigabitEthernet", "GigabitEthernet IEEE 802.3z")]


NO = ("no", "Negate a command or set its defaults")


def register_exec(root, priv, user_like=True):
    ping = ("ping", "Send echo messages")
    dest = lambda: HostParam("ip", "Ping destination address or hostname")
    opts = [("repeat", "specify repeat count", IntParam("count", 1, 100, "Repeat count")),
            ("size", "specify datagram size", IntParam("size", 36, 18024, "Datagram size")),
            ("timeout", "specify timeout interval", IntParam("timeout", 0, 3600, "Timeout in seconds")),
            ("source", "specify source address or name", SourceParam("source"))]

    def grow(prefix, start):
        add(root, prefix, "ping")
        for i in range(start, len(opts)):
            kw, text, param = opts[i]
            grow(prefix + [(kw, text), param], i + 1)
    grow([ping, dest()], 0)
    add(root, [("traceroute", "Trace route to destination"),
               HostParam("ip", "Trace route to destination address or hostname")], "traceroute")
    if priv:
        add(root, [ping], "ping_extended")
    ip = ("ip", "IP information")
    arp = ("arp", "ARP table")
    add(root, [SHOW, arp], "show_arp")
    add(root, [SHOW, ip, arp], "show_arp")
    add(root, [SHOW, ("users", "Display information about terminal lines")], "show_users")
    add(root, [SHOW, ("protocols", "Active network routing protocols")], "show_protocols")
    add(root, [SHOW, ("hosts", "IP domain-name, lookup style, nameservers, and host table")], "show_hosts")
    add(root, [SHOW, ip, ("route", "IP routing table"), IPv4Param("addr", "Network to display information about")],
        "show_ip_route_to")
    if not priv:
        return
    add(root, [SHOW, ("logging", "Show the contents of logging buffers")], "show_logging")
    add(root, [SHOW, ip, ("ssh", "Information on SSH")], "show_ip_ssh")
    ntp = ("ntp", "Network time protocol")
    add(root, [SHOW, ntp, ("status", "NTP status")], "show_ntp_status")
    add(root, [SHOW, ntp, ("associations", "NTP associations")], "show_ntp_associations")
    run = ("running-config", "Current operating configuration")
    add(root, [SHOW, run, ("interface", "Show interface configuration"), RouterIfaceParam("port")],
        "show_run_interface")
    add(root, [("dir", "List files on a filesystem")], "show_flash")
    add(root, [("dir", "List files on a filesystem"), ("flash:", "Directory or file name")], "show_flash")
    add(root, [("clear", "Reset functions"), ("arp-cache", "Clear the entire ARP cache")], "clear_arp")
    add(root, [("clear", "Reset functions"), ("logging", "Clear logging buffer")], "clear_logging")
    add(root, [("write", "Write running configuration to memory, network, or terminal"),
               ("erase", "Erase NV memory")], "erase_start")


def register_config(root):
    ip = ("ip", "Global IP configuration subcommands")
    host = ("host", "Add an entry to the ip hostname table")
    name = HostParam("name", "Name of host")
    add(root, [ip, host, name, IPv4Param("addr", "Host IP address")], "ip_host")
    add(root, [NO, ip, host, name], "no_ip_host")
    add(root, [NO, ip, host, name, IPv4Param("addr", "Host IP address")], "no_ip_host")
    log = ("logging", "Modify message logging facilities")
    add(root, [log, ("host", "Set syslog server IP address and parameters"), IPv4Param("addr", "IP address")],
        "logging_host")
    add(root, [log, IPv4Param("addr", "IP address of the logging host")], "logging_host")
    add(root, [NO, log, ("host", "Set syslog server IP address and parameters"), IPv4Param("addr", "IP address")],
        "no_logging_host")
    add(root, [NO, log, IPv4Param("addr", "IP address of the logging host")], "no_logging_host")
    ntp = [("ntp", "Configure NTP"), ("server", "Configure NTP server")]
    add(root, ntp + [IPv4Param("addr", "IP address of peer")], "ntp_server")
    add(root, [NO] + ntp + [IPv4Param("addr", "IP address of peer")], "no_ntp_server")
    ck = [("crypto", "Encryption module"), ("key", "Long term key operations")]
    gen = ck + [("generate", "Generate new keys"), ("rsa", "Generate RSA keys")]
    mod = [("modulus", "Provide number of modulus bits on the command line"),
           IntParam("bits", 360, 4096, "size of the key modulus")]
    for spec in (gen, gen + mod, gen + [("general-keys", "Generate a general purpose RSA key pair")],
                 gen + [("general-keys", "Generate a general purpose RSA key pair")] + mod):
        add(root, spec, "crypto_generate")
    add(root, ck + [("zeroize", "Remove keys"), ("rsa", "Remove RSA keys")], "crypto_zeroize")
    ssh = [ip, ("ssh", "Configure ssh options")]
    add(root, ssh + [("version", "Specify protocol version to be supported"),
                     IntParam("v", 1, 2, "Protocol version")], "ssh_version")
    add(root, [NO] + ssh + [("version", "Specify protocol version to be supported")], "no_ssh_version")


# --- sesión ---------------------------------------------------------------------------------
class ExtrasMixin:
    def _log(self, text):
        """Guarda en el buffer de 'show logging' las líneas %... que salgan por consola."""
        lines = [l for l in (text or "").split("\n") if SYSLOG_RE.match(l)]
        self.syslog = (self.syslog + lines)[-LOG_SIZE:]
        if lines and self.running.get("logging_hosts"):
            stamp = CB.show_clock(self.clock_offset).split(" UTC ")[0]
            self.outbox += [netsvc.syslog_message(self.hostname, stamp, l) for l in lines]

    # --- show con datos del equipo ---
    def _interfaces_show(self, names, render):
        devmap = {p: self.backend.ifmap.dev(p) for p in {parent(n) for n in names if not is_loop(n)}}
        if not devmap:
            return render()

        def fmt(out):
            apply_counters(self.runtime, devmap, out)
            return render()
        return self._live_show(counters_argv([devmap[p] for p in sorted(devmap)]), fmt)

    def h_show_arp(self, a):
        cfg, rt, ifmap = self.running, self.runtime, self.backend.ifmap
        return self._live_show(sh("ip -4 neigh show; echo '##links'; ip -o link show"),
                               lambda out: show_arp(cfg, rt, ifmap, out))

    def h_clear_arp(self, a):
        self._emit([["ip", "neigh", "flush", "dev", self.backend.ifmap.dev(p)]
                    for p in self.ports if self.runtime.links[p] or not self.link_aware])
        return ""

    def h_show_users(self, a):
        return netsvc.mark_users("    Line       User       Host(s)              Idle       Location\n"
                "*  0 con 0                idle                 00:00:00   \n\n"
                "  Interface    User               Mode         Idle     Peer Address", self)

    def h_show_protocols(self, a):
        return show_protocols(self.running, self.runtime)

    def h_show_hosts(self, a):
        d = self.running
        L = ["Default Domain is %s" % (d["domain_name"] or "not set"),
             "Name/address lookup uses domain service" if d["domain_lookup"]
             else "Name/address lookup uses static mappings",
             "", "Codes: UN - unknown, EX - expired, OK - OK, ?? - revalidate",
             "       temp - temporary, perm - permanent", "       NA - Not Applicable None - Not defined", "",
             "Host                      Port  Flags      Age Type   Address(es)"]
        L += ["%-25s None  (perm, OK)  0  IP     %s" % (n, ip)
              for n, ip in sorted((d.get("hosts") or {}).items())]
        return "\n".join(L)

    def h_show_logging(self, a):
        return show_logging(self.running, self.syslog)

    def h_clear_logging(self, a):
        def done(answer):
            if answer.lower() in ("", "y", "yes"):
                self.syslog = []
            return ""
        return self._ask("Clear logging buffer [confirm]", done)

    def h_show_ip_route_to(self, a):
        return show_route_to(self.running, self.runtime, a["addr"])

    def h_show_run_interface(self, a):
        from .show import _iface_block
        name = a["port"]
        if not self._iface_exists(name):
            return self._marker(a["_pos"]["port"])
        body = "\n".join(_iface_block(self.running, name)[:-1] + ["end"])
        return "Building configuration...\n\nCurrent configuration : %d bytes\n!\n%s\n" % (len(body) + 1, body)

    # --- nombres, syslog, NTP ---
    def h_ip_host(self, a):
        if not HOST_RE.match(a["name"]):
            return self._marker_at(a["_pos"]["name"])
        self.running.setdefault("hosts", {})[a["name"]] = a["addr"]

    def h_no_ip_host(self, a):
        self.running.get("hosts", {}).pop(a["name"], None)

    def _list_add(self, key, value):
        if value not in self.running.setdefault(key, []):
            self.running[key].append(value)

    def _list_del(self, key, value):
        if value in self.running.get(key, []):
            self.running[key].remove(value)

    def h_logging_host(self, a):
        self._list_add("logging_hosts", a["addr"])
        return "%%SYS-6-LOGGINGHOST_STARTSTOP: Logging to host %s port 514 started - CLI initiated" % a["addr"]

    def h_no_logging_host(self, a):
        self._list_del("logging_hosts", a["addr"])

    def h_ntp_server(self, a):
        self._list_add("ntp_servers", a["addr"])

    def h_no_ntp_server(self, a):
        self._list_del("ntp_servers", a["addr"])

    def _ntp_show(self, render):
        servers = list(self.running.get("ntp_servers") or [])

        def fmt(out):
            found = netsvc.parse_ntp(out)
            best = next((found[h] for h in servers if h in found), None)
            if best:
                self.clock_offset = best[0]        # sincronizado: se anula 'clock set'
            return render(servers, found)
        return self._live_show(netsvc.ntp_argv(servers), fmt, timeout=7 * len(servers) + 3)

    def h_show_ntp_status(self, a):
        if not self.running.get("ntp_servers"):
            return "%NTP is not enabled."
        return self._ntp_show(netsvc.ntp_status)

    def h_show_ntp_associations(self, a):
        return self._ntp_show(netsvc.ntp_associations)

    # --- SSH (claves y versión: configuración; no hay servidor SSH en el contenedor) ---
    def h_crypto_generate(self, a):
        if self.hostname == "Router":
            return "% Please define a hostname other than Router."
        domain = self.running["domain_name"]
        if not domain:
            return "% Please define a domain-name first."

        def generate(bits):
            self.running["rsa_bits"] = bits
            self._log("%SSH-5-ENABLED: SSH 1.99 has been enabled")
            return "%% Generating %d bit RSA keys, keys will be non-exportable...[OK]" % bits

        head = "The name for the keys will be: %s.%s" % (self.hostname, domain)
        if "bits" in a:
            return head + "\n" + generate(a["bits"])

        def done(answer):
            answer = answer or "512"
            if not (answer.isdigit() and 360 <= int(answer) <= 4096):
                return "% A decimal number between 360 and 4096."
            return generate(int(answer))
        self._ask("How many bits in the modulus [512]: ", done)
        return (head + "\nChoose the size of the key modulus in the range of 360 to 4096 for your\n"
                "  General Purpose Keys. Choosing a key modulus greater than 512 may take\n  a few minutes.\n")

    def h_crypto_zeroize(self, a):
        def done(answer):
            if answer.lower() in ("y", "yes"):
                self.running.pop("rsa_bits", None)
            return ""
        self._ask("Do you really want to remove these keys? [yes/no]: ", done)
        return "% All RSA keys will be removed."

    def h_ssh_version(self, a):
        if a["v"] == 2 and self.running.get("rsa_bits", 0) < 768:
            return "Please create RSA keys (of atleast 768 bits size) to enable SSH v2."
        self.running["ssh_version"] = a["v"]

    def h_no_ssh_version(self, a):
        self.running.pop("ssh_version", None)

    def h_show_ip_ssh(self, a):
        v = "2.0" if self.running.get("ssh_version") == 2 else "1.99"
        state = "Enabled" if self.running.get("rsa_bits") else "Disabled"
        L = ["SSH %s - version %s" % (state, v)]
        if not self.running.get("rsa_bits"):
            L.append("%Please create RSA keys to enable SSH (and of atleast 768 bits size to enable SSH v2).")
        return "\n".join(L + ["Authentication timeout: 120 secs; Authentication retries: 3"])

    # --- ping ---
    def _resolve_host(self, text):
        if parse_ip(text) is not None:
            return text
        return (self.running.get("hosts") or {}).get(text)

    def _unresolved(self, text):
        head = 'Translating "%s"' % text
        if self.running["domain_lookup"]:
            head += "...domain server (255.255.255.255)"
        return head + "\n% Unrecognized host or address, or protocol not running."

    def _source_ip(self, src):
        """-> (ip, None) o (None, error)."""
        if src is None:
            return None, None
        up = {i["ip"][0]: n for n, i in self.running["interfaces"].items()
              if i.get("ip") and iface_state(self.running, self.runtime, n)[1]}
        if parse_ip(src) is None:
            ip = self.running["interfaces"].get(src, {}).get("ip")
            src = ip[0] if ip else None
        if src not in up:
            return None, "% Invalid source address- IP address not on any of our up interfaces"
        return src, None

    def _start_ping(self, dest, count=probe.PING_COUNT, size=probe.PING_SIZE,
                    timeout=probe.PING_TIMEOUT, source=None):
        ip = self._resolve_host(dest)
        if ip is None:
            return self._unresolved(dest)
        src, err = self._source_ip(source)
        if err:
            return err
        self._job = {"kind": "ping", "argv": probe.ping_argv(ip, count, size, timeout, src),
                     "timeout": probe.ping_timeout(count, timeout),
                     "format": lambda out: probe.format_ping(out, count)}
        return probe.ping_header(ip, count, size, timeout, src)

    def h_ping(self, a):
        return self._start_ping(a["ip"], a.get("count", probe.PING_COUNT), a.get("size", probe.PING_SIZE),
                                a.get("timeout", probe.PING_TIMEOUT), a.get("source"))

    def h_ping_extended(self, a):
        v = {}
        steps = [("proto", "Protocol [ip]: "), ("target", "Target IP address: "),
                 ("count", "Repeat count [5]: "), ("size", "Datagram size [100]: "),
                 ("timeout", "Timeout in seconds [2]: "), ("ext", "Extended commands [n]: "),
                 ("source", "Source address or interface: "), ("tos", "Type of service [0]: "),
                 ("df", "Set DF bit in IP header? [no]: "), ("validate", "Validate reply data? [no]: "),
                 ("pattern", "Data pattern [0xABCD]: "),
                 ("opts", "Loose, Strict, Record, Timestamp, Verbose[none]: "),
                 ("sweep", "Sweep range of sizes [n]: ")]

        def number(key, default, lo, hi):
            t = v.get(key) or str(default)
            return int(t) if t.isdigit() and lo <= int(t) <= hi else None

        def finish():
            count = number("count", 5, 1, 2147483647)
            size = number("size", 100, 36, 18024)
            timeout = number("timeout", 2, 0, 3600)
            if count is None or size is None or timeout is None:
                return "% Bad value"
            src = v.get("source") or None
            if src:
                m = SourceParam("s").match(_tokens(src), 0, src)
                if not m:
                    return "% Invalid source address"
                src = m[0]
            return self._start_ping(v["target"], min(count, 100), size, timeout, src)

        def ask(i):
            key, question = steps[i]

            def done(answer):
                v[key] = answer
                if key == "proto" and answer not in ("", "ip"):
                    return "% Unknown protocol - \"" + answer + "\", type \"ping ?\" for help"
                if key == "target" and not answer:
                    return "% Bad IP address"
                nxt = i + 1
                if key == "ext" and not answer.lower().startswith("y"):
                    nxt = len(steps) - 1                       # salta a 'Sweep range'
                if nxt < len(steps):
                    ask(nxt)
                    return ""
                return finish()
            self._ask(question, done)
        ask(0)
        return ""

    def h_traceroute(self, a):
        ip = self._resolve_host(a["ip"])
        if ip is None:
            return self._unresolved(a["ip"])
        self._job = {"kind": "traceroute", "argv": probe.trace_argv(ip), "timeout": probe.trace_timeout(),
                     "format": lambda out: probe.format_traceroute(out, ip)}
        return probe.trace_header(ip)


def _tokens(text):
    from ios_common.parser import tokenize
    return tokenize(text)
