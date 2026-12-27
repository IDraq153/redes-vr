"""Servidor DHCP de IOS (ip dhcp pool / excluded-address) con dnsmasq.

Modelo (cfg["dhcp"], opcional):
  {"service": True, "excluded": [[desde, hasta]],
   "pools": [{"name", "network": ip|None, "mask", "routers": [], "dns": [], "domain": None,
              "lease": None (1 día) | [días, horas, minutos] | "infinite"}]}
Servidor y relay (ip helper-address) comparten UN solo dnsmasq (ver backend.relay_commands).
"""
import calendar
import datetime
import re

from ios_common.commands import SHOW
from ios_common.parser import Param, IntParam, add

from .ipv4 import parse_ip, fmt_ip, mask_to_len, len_to_mask, network, classful_len
from .params import IPv4Param
from .util import sh

LEASE_FILE = "/tmp/redesvr-dhcp.leases"
DOMAIN_RE = re.compile(r"^[A-Za-z0-9_.-]{1,253}$")
POOL_RE = re.compile(r"^[A-Za-z0-9_.:-]{1,64}$")


def get(cfg):
    d = {"service": True, "excluded": [], "pools": []}
    d.update(cfg.get("dhcp") or {})
    return d


def find(cfg, name):
    return next((p for p in get(cfg)["pools"] if p["name"] == name), None)


def _excluded(cfg):
    return [(parse_ip(a), parse_ip(b)) for a, b in get(cfg)["excluded"]]


def ranges(cfg, pool):
    """Rangos asignables [(desde, hasta)]: la red menos excluidas e IPs del propio router."""
    if not pool.get("network"):
        return []
    length = mask_to_len(parse_ip(pool["mask"]))
    lo = parse_ip(pool["network"]) + 1
    hi = (parse_ip(pool["network"]) | (~len_to_mask(length) & 0xFFFFFFFF)) - 1
    holes = _excluded(cfg)
    holes += [(parse_ip(i["ip"][0]),) * 2 for i in cfg["interfaces"].values() if i.get("ip")]
    out, cur = [], lo
    for a, b in sorted(holes):
        if b < cur or a > hi:
            continue
        if a > cur:
            out.append((cur, a - 1))
        cur = max(cur, b + 1)
    if cur <= hi:
        out.append((cur, hi))
    return out


def lease_text(pool):
    lease = pool.get("lease")
    if lease == "infinite":
        return "infinite"
    d, h, m = lease or (1, 0, 0)
    return str(max(120, d * 86400 + h * 3600 + m * 60))


def dnsmasq_args(cfg):
    """Opciones de dnsmasq del servidor DHCP; [] si no hay pools utilizables."""
    d = get(cfg)
    if not d["service"]:
        return []
    args = []
    for n, pool in enumerate(d["pools"]):
        rs = ranges(cfg, pool)
        if not rs:
            continue
        tag = "p%d" % n
        for a, b in rs:
            args.append("--dhcp-range=set:%s,%s,%s,%s,%s" % (tag, fmt_ip(a), fmt_ip(b), pool["mask"],
                                                              lease_text(pool)))
        # opción 3 (router) y 6 (DNS): vacías si no se configuran (IOS no las envía)
        for code, values in ((3, pool.get("routers")), (6, pool.get("dns"))):
            args.append("--dhcp-option=tag:%s,%d%s" % (tag, code, "".join("," + v for v in values or [])))
        if pool.get("domain"):
            args.append("--dhcp-option=tag:%s,15,%s" % (tag, pool["domain"]))
    if args:
        args = ["--dhcp-leasefile=" + LEASE_FILE, "--dhcp-authoritative", "--dhcp-sequential-ip"] + args
    return args


# --- show ------------------------------------------------------------------------------
def parse_leases(text):
    out = []
    for line in (text or "").splitlines():
        f = line.split()
        if len(f) >= 5 and f[0].isdigit() and parse_ip(f[2]) is not None:
            out.append({"expiry": int(f[0]), "mac": f[1], "ip": f[2], "host": f[3], "cid": f[4]})
    return sorted(out, key=lambda x: parse_ip(x["ip"]))


def _dotted(text):
    h = re.sub(r"[^0-9a-fA-F]", "", text).upper()
    return ".".join(h[i:i + 4] for i in range(0, len(h), 4))


def show_binding(cfg, text, offset=0.0):
    L = ["Bindings from all pools not associated with VRF:",
         "IP address      Client-ID/              Lease expiration        Type",
         "                Hardware address/",
         "                User name"]
    for x in parse_leases(text):
        client = _dotted(x["cid"] if x["cid"] != "*" else x["mac"])
        when = "Infinite" if not x["expiry"] else \
            datetime.datetime.utcfromtimestamp(x["expiry"] + offset).strftime("%b %d %Y %I:%M %p")
        L.append("%-15s %-23s %-23s Automatic" % (x["ip"], client, when))
    return "\n".join(L)


def show_pool(cfg, text, name=None):
    leases = parse_leases(text)
    L = []
    for pool in get(cfg)["pools"]:
        if name and pool["name"] != name:
            continue
        leased, total, excl, first, last, length = [], 0, 0, 0, 0, None
        if pool.get("network"):
            length = mask_to_len(parse_ip(pool["mask"]))
            net = parse_ip(pool["network"])
            first, last = net + 1, (net | (~len_to_mask(length) & 0xFFFFFFFF)) - 1
            total = max(0, last - first + 1)
            leased = [x for x in leases if first <= parse_ip(x["ip"]) <= last]
            excl = sum(max(0, min(b, last) - max(a, first) + 1) for a, b in _excluded(cfg))
        index = max([parse_ip(x["ip"]) + 1 for x in leased] or [first])
        L += ["", "Pool %s :" % pool["name"],
              " Utilization mark (high/low)    : 100 / 0",
              " Subnet size (first/next)       : 0 / 0 ",
              " Total addresses                : %d" % total,
              " Leased addresses               : %d" % len(leased),
              " Excluded addresses             : %d" % excl,
              " Pending event                  : none",
              " %d subnet is currently in the pool :" % (1 if pool.get("network") else 0)]
        if pool.get("network"):
            L += [" Current index        IP address range                    Leased/Excluded/Total",
                  " %-20s %-16s - %-16s %-5d / %-5d / %-5d"
                  % (fmt_ip(index), fmt_ip(first), fmt_ip(last), len(leased), excl, total)]
    return "\n".join(L)


# --- árbol de comandos --------------------------------------------------------------------
NO = ("no", "Negate a command or set its defaults")
IP = ("ip", "Global IP configuration subcommands")
DHCP = ("dhcp", "Configure DHCP server and relay parameters")


class PoolName(Param):
    def match(self, tokens, i, line):
        t = tokens[i].text
        return (t, 1) if POOL_RE.match(t) else None

    def help_lines(self):
        return [("WORD", "Pool name")]


class PrefixParam(Param):
    """'/24' como máscara de 'network A /24'."""

    def match(self, tokens, i, line):
        t = tokens[i].text
        if t[:1] == "/" and t[1:].isdigit() and 1 <= int(t[1:]) <= 30:
            return int(t[1:]), 1
        return None

    def help_lines(self):
        return [("/nn or A.B.C.D", "Network mask or prefix length")]


def register_config(root):
    ex = [IP, DHCP, ("excluded-address", "Prevent DHCP from assigning certain addresses")]
    lo, hi = IPv4Param("low", "Low IP address"), IPv4Param("high", "High IP address")
    for prefix, h in (([], "dhcp_excluded"), ([NO], "no_dhcp_excluded")):
        add(root, prefix + ex + [lo], h)
        add(root, prefix + ex + [lo, hi], h)
        add(root, prefix + [IP, DHCP, ("pool", "Configure DHCP address pools"), PoolName("name")],
            "no_dhcp_pool" if prefix else "dhcp_pool")
    add(root, [("service", "Modify use of network based services"), ("dhcp", "Enable DHCP server and relay")],
        "service_dhcp")
    add(root, [NO, ("service", "Modify use of network based services"), ("dhcp", "Enable DHCP server and relay")],
        "no_service_dhcp")


def register_pool(root):
    net = ("network", "Network number and mask")
    num = IPv4Param("net", "Network number in dotted-decimal notation")
    add(root, [net, num], "pool_network")
    add(root, [net, num, IPv4Param("mask", "Network mask or prefix length")], "pool_network")
    add(root, [net, num, PrefixParam("plen")], "pool_network")
    add(root, [NO, net], "no_pool_network")
    for word, text, key in (("default-router", "Default routers", "routers"),
                            ("dns-server", "DNS servers", "dns")):
        spec = [(word, text)]
        for i in range(1, 5):
            spec.append(IPv4Param("a%d" % i, "Server's IP address"))
            add(root, list(spec), "pool_" + key)
        add(root, [NO, (word, text)], "no_pool_" + key)
    dn = ("domain-name", "Domain name")
    add(root, [dn, PoolName("name")], "pool_domain")
    add(root, [NO, dn], "no_pool_domain")
    le = ("lease", "Address lease time")
    days = IntParam("d", 0, 365, "Days")
    hours, mins = IntParam("h", 0, 23, "Hours"), IntParam("m", 0, 59, "Minutes")
    add(root, [le, days], "pool_lease")
    add(root, [le, days, hours], "pool_lease")
    add(root, [le, days, hours, mins], "pool_lease")
    add(root, [le, ("infinite", "Infinite lease")], "pool_lease_infinite")
    add(root, [NO, le], "no_pool_lease")


def register_exec(root, priv):
    if not priv:
        return
    base = [SHOW, ("ip", "IP information"), ("dhcp", "Show items in the DHCP database")]
    add(root, base + [("binding", "DHCP address bindings")], "show_dhcp_binding")
    pool = ("pool", "DHCP pools information")
    add(root, base + [pool], "show_dhcp_pool")
    add(root, base + [pool, PoolName("name")], "show_dhcp_pool")
    add(root, base + [("conflict", "DHCP address conflicts")], "show_dhcp_conflict")
    cl = [("clear", "Reset functions"), ("ip", "IP"), ("dhcp", "Delete items from the DHCP database"),
          ("binding", "DHCP address bindings")]
    add(root, cl + [("*", "Clear all automatic bindings")], "clear_dhcp_binding")
    add(root, cl + [IPv4Param("addr", "DHCP client IP address")], "clear_dhcp_binding")


# --- sesión -----------------------------------------------------------------------------------
class DhcpMixin:
    def _dhcp(self):
        d = self.running.get("dhcp")
        if d is None:
            d = self.running["dhcp"] = {"service": True, "excluded": [], "pools": []}
        return d

    def h_dhcp_excluded(self, a):
        lo, hi = a["low"], a.get("high", a["low"])
        if parse_ip(hi) < parse_ip(lo):
            return "%% Bad IP address range: %s %s" % (lo, hi)
        if [lo, hi] not in self._dhcp()["excluded"]:
            self._dhcp()["excluded"].append([lo, hi])

    def h_no_dhcp_excluded(self, a):
        entry = [a["low"], a.get("high", a["low"])]
        if entry in self._dhcp()["excluded"]:
            self._dhcp()["excluded"].remove(entry)

    def h_dhcp_pool(self, a):
        if find(self.running, a["name"]) is None:
            self._dhcp()["pools"].append({"name": a["name"], "network": None, "mask": None, "routers": [],
                                          "dns": [], "domain": None, "lease": None})
        self.ctx_pool = a["name"]
        self.mode = "dhcp-config"

    def h_no_dhcp_pool(self, a):
        d = self._dhcp()
        d["pools"] = [p for p in d["pools"] if p["name"] != a["name"]]

    def h_service_dhcp(self, a):
        self._dhcp()["service"] = True

    def h_no_service_dhcp(self, a):
        self._dhcp()["service"] = False

    def _pool(self):
        return next(p for p in self._dhcp()["pools"] if p["name"] == self.ctx_pool)

    def h_pool_network(self, a):
        ip = parse_ip(a["net"])
        if "plen" in a:
            length = a["plen"]
        elif "mask" in a:
            length = mask_to_len(parse_ip(a["mask"]))
        else:
            length = classful_len(ip)
        if length is None or not 1 <= length <= 30:
            return "%Invalid mask"
        net = network(ip, length)
        for p in self._dhcp()["pools"]:
            if p["name"] != self.ctx_pool and p["network"] == fmt_ip(net) \
                    and p["mask"] == fmt_ip(len_to_mask(length)):
                return "%% Network %s is already used by pool %s" % (fmt_ip(net), p["name"])
        self._pool().update(network=fmt_ip(net), mask=fmt_ip(len_to_mask(length)))

    def h_no_pool_network(self, a):
        self._pool().update(network=None, mask=None)

    def _servers(self, key, a):
        self._pool()[key] = [a["a%d" % i] for i in range(1, 5) if "a%d" % i in a]

    def h_pool_routers(self, a):
        self._servers("routers", a)

    def h_pool_dns(self, a):
        self._servers("dns", a)

    def h_no_pool_routers(self, a):
        self._pool()["routers"] = []

    def h_no_pool_dns(self, a):
        self._pool()["dns"] = []

    def h_pool_domain(self, a):
        if not DOMAIN_RE.match(a["name"]):
            return self._marker_at(a["_pos"]["name"])
        self._pool()["domain"] = a["name"]

    def h_no_pool_domain(self, a):
        self._pool()["domain"] = None

    def h_pool_lease(self, a):
        self._pool()["lease"] = [a["d"], a.get("h", 0), a.get("m", 0)]

    def h_pool_lease_infinite(self, a):
        self._pool()["lease"] = "infinite"

    def h_no_pool_lease(self, a):
        self._pool()["lease"] = None

    def _leases(self, fmt):
        return self._live_show(sh("cat %s 2>/dev/null; true" % LEASE_FILE), fmt)

    def h_show_dhcp_binding(self, a):
        cfg, off = self.running, self.clock_offset
        return self._leases(lambda out: show_binding(cfg, out, off))

    def h_show_dhcp_pool(self, a):
        cfg, name = self.running, a.get("name")
        return self._leases(lambda out: show_pool(cfg, out, name))

    def h_show_dhcp_conflict(self, a):
        return "IP address        Detection method   Detection time          VRF"

    def h_clear_dhcp_binding(self, a):
        addr = a.get("addr")
        if addr:                                    # addr ya validada como IPv4
            edit = "sed -i '/ %s /d' %s" % (addr.replace(".", r"\."), LEASE_FILE)
        else:
            edit = "rm -f " + LEASE_FILE
        self._emit(self.backend.relay_commands(self.running, force=True, between=edit))
        return ""


def config_lines(cfg):
    d = get(cfg)
    L = []
    if not d["service"]:
        L.append("no service dhcp")
    for lo, hi in d["excluded"]:
        L.append("ip dhcp excluded-address %s%s" % (lo, "" if lo == hi else " " + hi))
    if L:
        L.append("!")
    for p in d["pools"]:
        L.append("ip dhcp pool %s" % p["name"])
        if p["network"]:
            L.append(" network %s %s" % (p["network"], p["mask"]))
        if p["routers"]:
            L.append(" default-router %s" % " ".join(p["routers"]))
        if p["dns"]:
            L.append(" dns-server %s" % " ".join(p["dns"]))
        if p["domain"]:
            L.append(" domain-name %s" % p["domain"])
        if p["lease"] == "infinite":
            L.append(" lease infinite")
        elif p["lease"]:
            L.append(" lease %d %d %d" % tuple(p["lease"]))
        L.append("!")
    return L
