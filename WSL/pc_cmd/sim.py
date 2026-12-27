"""SimulatedExecutor: una laptop Alpine "de mentira" que responde con el mismo
formato que BusyBox.  Sirve para la consola de demostracion sin Docker
(``python3 -m pc_cmd --node pc1``) y para pruebas de punta a punta.

Red simulada: un aula 192.168.10.0/24 con gateway .1, PCs .11..20 y un
servidor DNS/web 192.168.20.10 detras del router.  Todo configurable.
"""
import ipaddress


class SimulatedExecutor(object):
    def __init__(self, node_number=1, connected=True):
        n = int(node_number)
        self.mac = "02:00:00:00:10:%02x" % n
        self.connected = connected
        self.ipv4 = []                 # [(ip, prefix)]
        self.gateway = None
        self.files = {}
        self.neigh = {}                # ip -> mac
        # hosts vivos: ip -> (ttl, mac o None si esta fuera de la LAN)
        self.hosts = {"192.168.10.1": (255, "02:00:00:00:00:01")}
        for k in range(1, 11):
            if k != n:
                self.hosts["192.168.10.%d" % (10 + k)] = (
                    64, "02:00:00:00:10:%02x" % k)
        self.hosts["192.168.20.10"] = (63, None)
        self.paths = {"192.168.20.10": ["192.168.10.1", "192.168.20.10"]}
        self.dns = {"www.redes-vr.lab": "192.168.20.10",
                    "servidor.redes-vr.lab": "192.168.20.10"}
        self.dns_server = "192.168.20.10"
        self.dhcp_pool = None          # p. ej. ("192.168.10.100", 24, gw, dns)
        self.calls = []

    # ------------------------------------------------------------ helpers
    def _net(self):
        if not self.ipv4:
            return None
        ip, p = self.ipv4[0]
        return ipaddress.IPv4Network("%s/%d" % (ip, p), strict=False)

    def _reachable(self, target):
        if target.startswith("127.") or target in [a for a, _ in self.ipv4]:
            return 64
        if not self.connected or not self.ipv4:
            return None
        net = self._net()
        addr = ipaddress.IPv4Address(target)
        if addr in net:
            h = self.hosts.get(target)
            if h and h[1]:
                self.neigh[target] = h[1]
                return h[0]
            self.neigh.setdefault(target, None)
            return None
        if not self.gateway or self.gateway not in self.hosts:
            return None
        self.neigh[self.gateway] = self.hosts[self.gateway][1]
        h = self.hosts.get(target)
        return h[0] if h else None

    def _resolve(self, name):
        try:
            ipaddress.IPv4Address(name)
            return name
        except ValueError:
            pass
        ns = self._nameserver()
        if ns and self._reachable(ns):
            return self.dns.get(name.lower())
        return None

    def _nameserver(self):
        for line in self.files.get("/etc/resolv.conf", "").splitlines():
            tok = line.split()
            if len(tok) >= 2 and tok[0] == "nameserver":
                return tok[1]
        return None

    def _no_route(self, target):
        if target.startswith("127.") or not self.ipv4:
            return not target.startswith("127.")
        addr = ipaddress.IPv4Address(target)
        return addr not in self._net() and not self.gateway

    # ------------------------------------------------------------- salida
    def _addr_show(self):
        flags = ("BROADCAST,MULTICAST,UP,LOWER_UP" if self.connected
                 else "NO-CARRIER,BROADCAST,MULTICAST,UP")
        state = "UP" if self.connected else "DOWN"
        out = ("4: eth1: <%s> mtu 1500 qdisc noqueue state %s qlen 1000\n"
               "    link/ether %s brd ff:ff:ff:ff:ff:ff\n" % (flags, state,
                                                             self.mac))
        for ip, p in self.ipv4:
            out += ("    inet %s/%d scope global eth1\n"
                    "       valid_lft forever preferred_lft forever\n"
                    % (ip, p))
        out += ("    inet6 fe80::ff:fe00:10%02x/64 scope link\n"
                "       valid_lft forever preferred_lft forever\n"
                % int(self.mac[-2:], 16))
        return out

    def _route_show(self):
        out = ""
        if self.gateway:
            out += "default via %s dev eth1 %s\n" % (
                self.gateway, "" if self.connected else "linkdown")
        else:
            out += "default via 172.20.20.1 dev eth0\n"
        out += "172.20.20.0/24 dev eth0 scope link  src 172.20.20.5\n"
        for ip, p in self.ipv4:
            net = ipaddress.IPv4Network("%s/%d" % (ip, p), strict=False)
            out += "%s dev eth1 scope link  src %s%s\n" % (
                net, ip, "" if self.connected else " linkdown")
        return out

    # ------------------------------------------------------------ comandos
    async def run_async(self, argv, input=None):
        return self.run(argv, input)

    def run(self, argv, input=None):
        self.calls.append((list(argv), input))
        a = list(argv)
        if a[:3] == ["ip", "addr", "show"]:
            return 0, self._addr_show()
        if a[:3] == ["ip", "route", "show"]:
            return 0, self._route_show()
        if a[:4] == ["ip", "-4", "addr", "flush"]:
            self.ipv4 = []
            self.gateway = None
            return 0, ""
        if a[:3] == ["ip", "addr", "add"]:
            ip, _, p = a[3].partition("/")
            self.ipv4.append((ip, int(p)))
            return 0, ""
        if a[:4] == ["ip", "route", "replace", "default"]:
            self.gateway = a[5]
            return 0, ""
        if a[:4] == ["ip", "route", "del", "default"]:
            had = self.gateway is not None
            self.gateway = None
            return (0, "") if had else (2, "RTNETLINK answers: No such "
                                           "process\n")
        if a[:3] == ["ip", "neigh", "show"]:
            out = ""
            for ip, mac in self.neigh.items():
                if mac:
                    out += "%s dev eth1 lladdr %s REACHABLE\n" % (ip, mac)
                else:
                    out += "%s dev eth1  FAILED\n" % ip
            return 0, out
        if a[:3] == ["ip", "neigh", "flush"]:
            self.neigh = {}
            return 0, ""
        if a[0] == "cat":
            if a[1] in self.files:
                return 0, self.files[a[1]]
            return 1, "cat: can't open '%s': No such file or directory\n" \
                % a[1]
        if a[0] == "tee":
            self.files[a[1]] = input or ""
            return 0, input or ""
        if a[0] == "true":              # console_server comprueba que el contenedor vive
            return 0, ""
        if a[0] == "killall":
            return 1, ""
        if a[0] == "udhcpc":
            return self._udhcpc()
        if a[0] == "ping":
            return self._ping(a[-1])
        if a[0] == "traceroute":
            return self._traceroute(a[-1], int(a[a.index("-f") + 1]))
        if a[0] == "nslookup":
            return self._nslookup([x for x in a[1:] if not x.startswith("-")])
        if a[0] == "netstat":
            return 0, ("Active Internet connections (w/o servers)\n"
                       "Proto Recv-Q Send-Q Local Address           Foreign "
                       "Address         State       \n")
        return 127, "exec: \"%s\": executable file not found\n" % a[0]

    def _udhcpc(self):
        out = "udhcpc: started, v1.36.1\nudhcpc: broadcasting discover\n"
        if not self.connected or not self.dhcp_pool:
            return 1, out + ("udhcpc: broadcasting discover\n"
                             "udhcpc: broadcasting discover\n"
                             "udhcpc: no lease, failing\n")
        ip, p, gw, dns = self.dhcp_pool
        self.ipv4 = [(ip, p)]
        self.gateway = gw
        if dns:
            self.files["/etc/resolv.conf"] = "nameserver %s\n" % dns
        return 0, out + ("udhcpc: broadcasting select for %s, server %s\n"
                         "udhcpc: lease of %s obtained from %s, lease time "
                         "86400\n" % (ip, gw, ip, gw))

    def _ping(self, target):
        ip = self._resolve(target)
        if ip is None:
            return 1, "ping: bad address '%s'\n" % target
        if self._no_route(ip):
            return 1, ("PING %s (%s): 32 data bytes\n"
                       "ping: sendto: Network unreachable\n" % (target, ip))
        ttl = self._reachable(ip)
        out = "PING %s (%s): 32 data bytes\n" % (target, ip)
        if ttl:
            out += "40 bytes from %s: seq=0 ttl=%d time=0.412 ms\n" % (ip, ttl)
            return 0, out + ("\n--- %s ping statistics ---\n1 packets "
                             "transmitted, 1 packets received, 0%% packet "
                             "loss\nround-trip min/avg/max = 0.412/0.412/"
                             "0.412 ms\n" % target)
        return 1, out + ("\n--- %s ping statistics ---\n1 packets "
                         "transmitted, 0 packets received, 100%% packet "
                         "loss\n" % target)

    def _traceroute(self, target, hop):
        ip = self._resolve(target)
        if ip is None:
            return 1, "traceroute: bad address '%s'\n" % target
        out = "traceroute to %s (%s), %d hops max, 46 byte packets\n" % (
            target, ip, hop)
        if self._no_route(ip):
            return 1, out + "traceroute: sendto: Network unreachable\n"
        path = self.paths.get(ip, [ip])
        if hop <= len(path) and self._reachable(ip):
            out += "%2d  %s  0.512 ms  0.401 ms  0.388 ms\n" % (hop,
                                                            path[hop - 1])
        else:
            out += "%2d  *  *  *\n" % hop
        return 0, out

    def _nslookup(self, args):
        name = args[0]
        server = args[1] if len(args) > 1 else self._nameserver()
        if not server:
            return 1, (";; connection timed out; no servers could be "
                       "reached\n\n")
        head = "Server:\t\t%s\nAddress:\t%s:53\n\n" % (server, server)
        if server != self.dns_server or not self._reachable(server):
            return 1, ";; connection timed out; no servers could be reached\n"
        ip = self.dns.get(name.lower())
        if ip is None:
            return 1, head + "** server can't find %s: NXDOMAIN\n\n" % name
        return 0, head + ("Name:\t%s\nAddress: %s\n\n" % (name, ip))
