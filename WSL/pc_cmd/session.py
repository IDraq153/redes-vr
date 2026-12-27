"""PCSession: Command Prompt de una laptop de Packet Tracer (estilo Windows).

La logica de cada comando es un *generador* que produce:

* ``str``       -> texto de salida (se transmite al instante: ping -t, tracert)
* ``Command``   -> se ejecuta en el contenedor; se le devuelve ``(rc, salida)``
* ``_Sleep(s)`` -> espera interrumpible; se le devuelve True si hubo Ctrl+C

Dos "motores" corren ese generador: ``execute`` (sincrono, ``executor.run``)
y ``execute_async`` (asyncio, ``executor.run_async``) para ``console_server.py``.
Asi no hay logica duplicada.
"""
import collections
import threading
import time

from . import parsers as P
from . import windows as W
from .backend import (BusyBoxBackend, Command, MODE_FILE, RESOLV_FILE,
                      prefix_to_mask, validate_name, validate_static,
                      validate_target)

_Sleep = collections.namedtuple("_Sleep", "seconds")

CLEAR_SCREEN = "\x1b[2J\x1b[H"
HIDDEN_IFACES = ("nic1", "eth0")  # nunca deben aparecer en una salida


class PCSession(object):
    PROMPT = "C:\\>"

    def __init__(self, node, backend=None, executor=None, interface="eth1",
                 adapter_name="Ethernet", ping_timeout=1, ping_interval=1.0,
                 max_hops=30, sleep=None):
        self.node = validate_name(node, "nodo")
        self.backend = backend or BusyBoxBackend(interface, hostname=self.node)
        self.executor = executor
        self.dev = self.backend.dev
        self.adapter = adapter_name
        self.ping_timeout = ping_timeout
        self.ping_interval = ping_interval
        self.max_hops = max_hops
        self._sleep_fn = sleep  # para pruebas (p. ej. lambda s: None)
        self._pending = []
        self._stop = threading.Event()
        self.closed = False
        self._nslookup_ext = True  # -timeout/-retry (se desactiva si falla)

    # ------------------------------------------------------------------ API
    @property
    def prompt(self):
        return self.PROMPT

    def drain_commands(self):
        """Comandos pendientes de IP Configuration (lista de ``Command``)."""
        cmds, self._pending = self._pending, []
        return cmds

    def interrupt(self):
        """Ctrl+C: corta ``ping -t``/``tracert`` en curso."""
        self._stop.set()

    def set_static(self, ip, mask, gateway="", dns=""):
        """IP Configuration > Static.  ValueError con el texto de PT."""
        ip, prefix, gw, dn = validate_static(ip, mask, gateway, dns)
        self._pending.extend(self.backend.static_commands(ip, prefix, gw, dn))
        return {"ip": ip, "mask": prefix_to_mask(prefix), "prefix": prefix,
                "gateway": gw, "dns": dn}

    def set_dhcp(self, request=True):
        """IP Configuration > DHCP (pide lease con udhcpc si ``request``)."""
        self._pending.extend(self.backend.dhcp_commands(request))

    def execute(self, line, write=None):
        """Ejecuta una linea; devuelve todo el texto (y lo pasa a ``write``)."""
        return self._drive_sync(self._main(line), write)

    async def execute_async(self, line, write=None):
        return await self._drive_async(self._main(line), write)

    def get_config(self):
        """Estado para la UI de Unity (dict)."""
        return self._drive_sync(self._pending_then_config(), None, value=True)

    async def get_config_async(self):
        return await self._drive_async(self._pending_then_config(), None,
                                       value=True)

    def apply_pending(self):
        return self._drive_sync(self._apply_gen(), None, value=True)

    async def apply_pending_async(self):
        return await self._drive_async(self._apply_gen(), None, value=True)

    # ------------------------------------------------------------- motores
    def _sleep_sync(self, seconds):
        if self._sleep_fn is not None:
            self._sleep_fn(seconds)
            return self._stop.is_set()
        return self._stop.wait(max(0.0, seconds))

    def _drive_sync(self, gen, write, value=False):
        if self.executor is None:
            raise RuntimeError("PCSession sin executor")
        out = []
        send = None
        while True:
            try:
                item = gen.send(send)
            except StopIteration as stop:
                return stop.value if value else "".join(out)
            send = None
            if isinstance(item, str):
                out.append(item)
                if write:
                    write(item)
            elif isinstance(item, Command):
                send = self.executor.run(item.argv, item.input)
            elif isinstance(item, _Sleep):
                send = self._sleep_sync(item.seconds)

    async def _drive_async(self, gen, write, value=False):
        import asyncio
        if self.executor is None:
            raise RuntimeError("PCSession sin executor")
        out = []
        send = None
        while True:
            try:
                item = gen.send(send)
            except StopIteration as stop:
                return stop.value if value else "".join(out)
            send = None
            if isinstance(item, str):
                out.append(item)
                if write:
                    r = write(item)
                    if asyncio.iscoroutine(r):
                        await r
            elif isinstance(item, Command):
                send = await self.executor.run_async(item.argv, item.input)
            elif isinstance(item, _Sleep):
                if self._sleep_fn is not None:
                    self._sleep_fn(item.seconds)
                else:
                    end = time.monotonic() + item.seconds
                    while not self._stop.is_set() and time.monotonic() < end:
                        await asyncio.sleep(min(0.05, end - time.monotonic()))
                send = self._stop.is_set()

    # ------------------------------------------------------------ comunes
    def _apply_gen(self):
        results = []
        for cmd in self.drain_commands():
            rc, out = yield cmd
            results.append((cmd, rc, out))
        return results

    def _pending_then_config(self):
        if self._pending:
            yield from self._apply_gen()
        cfg = yield from self._config_gen()
        return cfg

    def _read_iface(self):
        rc, out = yield self.backend.addr_show()
        return P.parse_ip_addr(out, self.dev)

    def _config_gen(self):
        info = yield from self._read_iface()
        rc, rt = yield self.backend.route_show()
        rc, rv = yield self.backend.read_file(RESOLV_FILE)
        resolv = P.parse_resolv(rv if rc == 0 else "")
        rc, md = yield self.backend.read_file(MODE_FILE)
        dhcp = rc == 0 and md.strip() == "dhcp"
        ip, prefix = (info["ipv4"][0] if info and info["ipv4"] else (None, None))
        return {
            "exists": info is not None,
            "connected": bool(info and info["carrier"]),
            "dhcp": dhcp,
            "mac": info["mac"] if info else None,
            "ip": ip,
            "prefix": prefix,
            "mask": prefix_to_mask(prefix) if prefix is not None else None,
            "gateway": P.default_gateway(P.parse_routes(rt), self.dev),
            # 127.0.0.11 = DNS interno de Docker: no es config del alumno
            "dns": [d for d in resolv["nameservers"]
                    if not d.startswith("127.")],
            "dns_suffix": resolv["search"][0] if resolv["search"] else "",
            "ipv6_link_local": info["ipv6_link_local"] if info else [],
            "ipv6": info["ipv6"] if info else [],
        }

    @staticmethod
    def _sanitize(text):
        for name in HIDDEN_IFACES:
            text = text.replace(name, "")
        return text

    # ------------------------------------------------------------ despacho
    def _main(self, line):
        self._stop.clear()
        if self._pending:
            yield from self._apply_gen()
        line = (line or "").strip()
        if not line:
            return
        parts = line.split()
        cmd, args = parts[0].lower(), parts[1:]
        if cmd.endswith(".exe"):
            cmd = cmd[:-4]
        handler = {
            "?": self._help, "help": self._help, "cls": self._cls,
            "ipconfig": self._ipconfig, "ping": self._ping,
            "tracert": self._tracert, "nslookup": self._nslookup,
            "arp": self._arp, "netstat": self._netstat,
            "hostname": self._hostname, "exit": self._exit,
            "telnet": self._telnet, "ssh": self._ssh,
        }.get(cmd)
        if handler is None:
            yield "Invalid Command.\n\n"
            return
        yield from handler(args)

    # -------------------------------------------------------------- simples
    def _help(self, args):
        yield W.HELP + "\n"

    def _cls(self, args):
        yield CLEAR_SCREEN

    def _hostname(self, args):
        yield self.node.upper() + "\n\n"

    def _exit(self, args):
        self.closed = True
        if False:
            yield ""

    # --------------------------------------------------------- telnet / ssh
    # La conexión la hace quien integra (console_server) leyendo take_remote().
    remote = None

    def take_remote(self):
        remote, self.remote = self.remote, None
        return remote

    def _telnet(self, args):
        port = args[1] if len(args) == 2 else "23"
        if len(args) not in (1, 2) or not validate_target(args[0]) or not (
                port.isdigit() and 0 < int(port) < 65536):
            yield "Command Line:\ntelnet target [port]\n\n"
            return
        self.remote = {"proto": "telnet", "host": args[0], "user": None, "port": int(port)}

    def _ssh(self, args):
        if len(args) != 3 or args[0] != "-l" or not validate_target(args[2]):
            yield "Command Line:\nssh -l username target\n\n"
            return
        self.remote = {"proto": "ssh", "host": args[2], "user": args[1], "port": 22}

    # ------------------------------------------------------------- ipconfig
    def _adapter_block(self, cfg, full):
        out = "\nEthernet adapter %s:\n\n" % self.adapter
        if not cfg["connected"]:
            out += W.kv("Media State", "Media disconnected")
            out += W.kv("Connection-specific DNS Suffix ", cfg["dns_suffix"])
            if full:
                out += W.kv("Description",
                            "Intel(R) PRO/1000 MT Network Connection")
                out += W.kv("Physical Address", W.mac_windows(cfg["mac"]))
                out += W.kv("DHCP Enabled", "Yes" if cfg["dhcp"] else "No")
                out += W.kv("Autoconfiguration Enabled", "Yes")
            return out
        out += W.kv("Connection-specific DNS Suffix ", cfg["dns_suffix"])
        if full:
            out += W.kv("Description",
                        "Intel(R) PRO/1000 MT Network Connection")
            out += W.kv("Physical Address", W.mac_windows(cfg["mac"]))
            out += W.kv("DHCP Enabled", "Yes" if cfg["dhcp"] else "No")
            out += W.kv("Autoconfiguration Enabled", "Yes")
        suf = "(Preferred) " if full else ""
        for a in cfg["ipv6"]:
            out += W.kv("IPv6 Address", a + suf)
        for a in cfg["ipv6_link_local"]:
            out += W.kv("Link-local IPv6 Address", a + "%11" + suf)
        if cfg["ip"]:
            out += W.kv("IPv4 Address", cfg["ip"] + suf.rstrip())
            out += W.kv("Subnet Mask", cfg["mask"])
        out += W.kv("Default Gateway", cfg["gateway"] or "")
        if full:
            out += W.kv_multi("DNS Servers", cfg["dns"])
            out += W.kv("NetBIOS over Tcpip", "Enabled")
        return out

    def _ipconfig(self, args):
        opt = args[0].lower() if args else ""
        if len(args) > 1 or opt not in ("", "/all", "/release", "/renew",
                                        "/flushdns", "/?"):
            yield "Error: unrecognized or incomplete command line.\n"
            yield W.IPCONFIG_USAGE + "\n"
            return
        if opt == "/?":
            yield W.IPCONFIG_USAGE + "\n"
            return
        if opt == "/flushdns":
            yield ("\nWindows IP Configuration\n\n"
                   "Successfully flushed the DNS Resolver Cache.\n\n")
            return
        cfg = yield from self._config_gen()
        if not cfg["exists"]:
            yield "\nWindows IP Configuration\n\n"
            return
        if opt in ("/release", "/renew"):
            head = "\nWindows IP Configuration\n\n"
            if not cfg["dhcp"]:
                yield (head + "The operation failed as no adapter is in the "
                       "state permissible for\nthis operation.\n\n")
                return
            if not cfg["connected"]:
                yield (head + "No operation can be performed on %s while it "
                       "has its media\ndisconnected.\n\n" % self.adapter)
                return
            if opt == "/release":
                for c in self.backend.release_commands():
                    yield c
            else:
                rc, out = yield self.backend.udhcpc()
                if rc != 0 or "obtained" not in out:
                    yield (head + "An error occurred while renewing "
                           "interface %s : unable to\ncontact your DHCP "
                           "server. Request has timed out.\n\n" % self.adapter)
                    return
            cfg = yield from self._config_gen()
            yield head + self._adapter_block(cfg, False) + "\n"
            return
        full = opt == "/all"
        out = "\nWindows IP Configuration\n\n"
        if full:
            out += W.kv("Host Name", self.node.upper())
            out += W.kv("Primary Dns Suffix ", "")
            out += W.kv("Node Type", "Hybrid")
            out += W.kv("IP Routing Enabled", "No")
            out += W.kv("WINS Proxy Enabled", "No")
        yield out + self._adapter_block(cfg, full) + "\n"

    # ----------------------------------------------------------------- ping
    def _ping(self, args):
        count, forever, size, timeout_s, target = 4, False, 32, \
            self.ping_timeout, None
        i = 0
        while i < len(args):
            a = args[i].lower()
            if a in ("-t", "/t"):
                forever = True
            elif a in ("-4", "/4"):
                pass
            elif a in ("-n", "/n", "-l", "/l", "-w", "/w"):
                if i + 1 >= len(args):
                    yield "Value must be supplied for option %s.\n" % args[i]
                    yield W.PING_USAGE + "\n"
                    return
                try:
                    v = int(args[i + 1])
                except ValueError:
                    v = -1
                if a[1] == "n":
                    if not 1 <= v <= 4294967295:
                        yield ("Bad value for option -n, valid range is from "
                               "1 to 4294967295.\n\n")
                        return
                    count = v
                elif a[1] == "l":
                    if not 0 <= v <= 65500:
                        yield ("Bad value for option -l, valid range is from "
                               "0 to 65500.\n\n")
                        return
                    size = v
                else:
                    if v < 1:
                        yield "Bad parameter %s.\n\n" % args[i + 1]
                        return
                    timeout_s = max(1, -(-v // 1000))  # ms -> s (techo)
                i += 1
            elif a.startswith(("-", "/")):
                yield "Bad option %s.\n" % args[i]
                yield W.PING_USAGE + "\n"
                return
            elif target is None:
                target = args[i]
            else:
                yield "Bad parameter %s.\n\n" % args[i]
                return
            i += 1
        if target is None:
            yield W.PING_USAGE + "\n"
            return
        if not validate_target(target):
            yield ("Ping request could not find host %s. Please check the "
                   "name and try again.\n\n" % target)
            return

        info = yield from self._read_iface()
        own = [ip for ip, _ in (info["ipv4"] if info else [])]
        local = target.startswith("127.") or target in own
        disconnected = not (info and info["carrier"]) and not local

        sent = received = 0
        times = []
        shown = target
        resolved = target if P.is_ipv4(target) else None
        n = 0
        while forever or n < count:
            if n > 0:
                if self._stop.is_set():
                    break
            if disconnected and resolved:
                if n == 0:
                    yield "\nPinging %s with %d bytes of data:\n" % (shown,
                                                                     size)
                yield "PING: transmit failed. General failure. \n"
                sent += 1
                n += 1
                if (forever or n < count) and (yield _Sleep(
                        self.ping_interval)):
                    break
                continue
            rc, out = yield self.backend.ping(target, timeout_s, size)
            r = P.parse_ping(out)
            if n == 0:
                if r["bad_address"] or (not r["resolved"] and not resolved):
                    yield ("Ping request could not find host %s. Please "
                           "check the name and try again.\n\n" % target)
                    return
                resolved = r["resolved"] or resolved
                shown = (target if P.is_ipv4(target)
                         else "%s [%s]" % (target, resolved))
                yield "\nPinging %s with %d bytes of data:\n" % (shown, size)
            sent += 1
            n += 1
            if r["replies"]:
                rep = r["replies"][0]
                received += 1
                times.append(rep["time"])
                yield "Reply from %s: bytes=%d time%s TTL=%d\n" % (
                    rep["from"], size, W.ms(rep["time"]), rep["ttl"])
                if (forever or n < count) and (yield _Sleep(
                        self.ping_interval)):
                    break
            elif r["unreachable"] or disconnected:
                yield "PING: transmit failed. General failure. \n"
                if (forever or n < count) and (yield _Sleep(
                        self.ping_interval)):
                    break
            else:
                yield "Request timed out.\n"
            if self._stop.is_set():
                break
        if sent:
            yield W.ping_stats(resolved or target, sent, received, times)
        if self._stop.is_set():
            yield "Control-C\n^C\n"
        else:
            yield "\n"

    # -------------------------------------------------------------- tracert
    def _tracert(self, args):
        max_hops, timeout_s, target = self.max_hops, 1, None
        i = 0
        while i < len(args):
            a = args[i].lower()
            if a in ("-d", "/d", "-4", "/4"):
                pass
            elif a in ("-h", "/h", "-w", "/w"):
                try:
                    v = int(args[i + 1])
                except (IndexError, ValueError):
                    v = -1
                if v < 1 or (a[1] == "h" and v > 255):
                    yield "Bad value for option %s.\n" % args[i]
                    yield W.TRACERT_USAGE + "\n"
                    return
                if a[1] == "h":
                    max_hops = v
                else:
                    timeout_s = max(1, -(-v // 1000))
                i += 1
            elif a.startswith(("-", "/")) or target is not None:
                yield W.TRACERT_USAGE + "\n"
                return
            else:
                target = args[i]
            i += 1
        if target is None:
            yield W.TRACERT_USAGE + "\n"
            return
        if not validate_target(target):
            yield "Unable to resolve target system name %s.\n\n" % target
            return
        info = yield from self._read_iface()
        own = [ip for ip, _ in (info["ipv4"] if info else [])]
        if not (info and info["carrier"]) and not (
                target.startswith("127.") or target in own):
            # sin cable: no se gasta ningun traceroute (como ping)
            yield "Unable to contact IP driver. General failure.\n\n"
            return
        resolved = target if P.is_ipv4(target) else None
        for hop in range(1, max_hops + 1):
            if hop > 1 and self._stop.is_set():
                yield "^C\n"
                return
            rc, out = yield self.backend.traceroute_hop(target, hop,
                                                        timeout_s)
            r = P.parse_traceroute(out)
            if hop == 1:
                if r["bad_address"] or (not resolved and not r["resolved"]):
                    yield ("Unable to resolve target system name %s.\n\n"
                           % target)
                    return
                if r["unreachable"]:
                    yield "Unable to contact IP driver. General failure.\n\n"
                    return
                resolved = r["resolved"] or resolved
                if P.is_ipv4(target):
                    yield ("\nTracing route to %s over a maximum of %d hops"
                           "\n\n" % (target, max_hops))
                else:
                    yield ("\nTracing route to %s [%s]\nover a maximum of %d "
                           "hops:\n\n" % (target, resolved, max_hops))
            h = r["hops"].get(hop, {"ip": None, "times": [None] * 3})
            if h.get("unreach") and h["ip"]:
                yield ("%3d  %s  reports: Destination host unreachable.\n"
                       % (hop, h["ip"]))
                break
            yield W.tracert_line(hop, h["times"], h["ip"])
            if h["ip"] == resolved:
                break
            if self._stop.is_set():
                yield "^C\n"
                return
        yield "\nTrace complete.\n\n"

    # ------------------------------------------------------------- nslookup
    def _nslookup(self, args):
        if not args or len(args) > 2 or args[0].startswith(("-", "/")):
            yield "Usage: nslookup <name> [server]\n\n"
            return
        name = args[0]
        server = args[1] if len(args) > 1 else None
        if not validate_target(name) or (server and not P.is_ipv4(server)):
            yield "*** Invalid argument\n\n"
            return
        rc, out = yield self.backend.nslookup(name, server,
                                              self._nslookup_ext)
        low = out.lower()
        if self._nslookup_ext and ("unrecognized option" in low
                                   or "invalid option" in low
                                   or "usage:" in low):
            self._nslookup_ext = False
            rc, out = yield self.backend.nslookup(name, server, False)
        r = P.parse_nslookup(out)
        srv = r["server_address"] or server
        if not srv:
            cfg = yield from self._config_gen()
            srv = cfg["dns"][0] if cfg["dns"] else "127.0.0.1"
        head = "Server:  UnKnown\nAddress:  %s\n\n" % srv
        if r["answers"]:
            res = head + "Non-authoritative answer:\n"
            first = r["answers"][0][0]
            addrs = [a for n_, a in r["answers"]]
            # IPv4 primero, como Windows
            addrs.sort(key=lambda a: 0 if P.is_ipv4(a) else 1)
            res += "Name:    %s\n" % first
            if len(addrs) == 1:
                res += "Address:  %s\n" % addrs[0]
            else:
                res += "Addresses:  %s\n" % addrs[0]
                for a in addrs[1:]:
                    res += "          %s\n" % a
            yield res + "\n"
        elif r["error"] == "nxdomain":
            yield head + "*** UnKnown can't find %s: Non-existent domain\n\n" \
                % name
        else:
            yield ("DNS request timed out.\n    timeout was 2 seconds.\n"
                   + head + "*** Request to UnKnown timed-out\n\n")

    # ------------------------------------------------------------------ arp
    def _arp(self, args):
        opt = args[0].lower() if args else ""
        if opt in ("-d", "/d"):
            yield self.backend.neigh_flush()
            yield "\n"
            return
        if opt not in ("-a", "/a", "-g", "/g"):
            yield W.ARP_USAGE + "\n"
            return
        info = yield from self._read_iface()
        rc, out = yield self.backend.neigh_show()
        entries = [e for e in P.parse_neigh(out)
                   if e["mac"] and e["state"] not in ("FAILED", "INCOMPLETE")
                   and (e["dev"] in (None, self.dev))]
        if not entries:
            yield "No ARP Entries Found.\n\n"
            return
        my_ip = info["ipv4"][0][0] if info and info["ipv4"] else "0.0.0.0"
        res = ("\nInterface: %s --- 0xb\n"
               "  Internet Address      Physical Address      Type\n" % my_ip)
        for e in entries:
            typ = "static" if e["state"] == "PERMANENT" else "dynamic"
            res += "  %-22s%-22s%s\n" % (e["ip"], W.mac_windows(e["mac"]),
                                         typ)
        yield res + "\n"

    # -------------------------------------------------------------- netstat
    def _netstat(self, args):
        all_ = any(a.lower() in ("-a", "/a", "-an", "-na") for a in args)
        info = yield from self._read_iface()
        mine = {ip for ip, _ in (info["ipv4"] if info else [])}
        rc, out = yield self.backend.netstat(all_)
        res = ("\nActive Connections\n\n"
               "  Proto  Local Address          Foreign Address        "
               "State\n")
        for c in P.parse_netstat(out):
            host = c["local"].rsplit(":", 1)[0]
            if host not in mine and not host.startswith("127.") \
                    and not (all_ and host in ("0.0.0.0", "::", ":::")):
                continue
            state = {"LISTEN": "LISTENING", "TIME_WAIT": "TIME_WAIT"}.get(
                c["state"], c["state"])
            res += "  %-7s%-23s%-23s%s\n" % (c["proto"], c["local"],
                                              c["foreign"], state)
        yield self._sanitize(res) + "\n"
