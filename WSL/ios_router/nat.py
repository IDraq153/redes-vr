"""NAT/PAT de IOS -> nftables (tabla `ip redesvr_nat`) y lectura de conntrack.

Modelo (cfg["nat"], opcional):
  {"pools":  {"P": {"start": ip, "end": ip, "mask": mask}},
   "static": [{"local": ip, "global": ip, "proto": None|"tcp"|"udp", "lport": n, "gport": n}],
   "rules":  [{"acl": "1", "pool": "P"|None, "iface": "Gi0/1"|None, "overload": bool}]}
Por interfaz: "nat": "inside" | "outside".

Diferencias con IOS (kernel Linux):
  * Un pool SIN overload no reserva una dirección por host: si se agota, Linux comparte
    direcciones (IOS descartaría el paquete).
  * Las direcciones globales/del pool que caen en la subred de una interfaz outside se
    añaden como /32 a esa interfaz para que respondan al ARP (IOS usa alias ARP).
"""
import re

from ios_common.commands import SHOW
from ios_common.parser import Param, IntParam, add

from ios_common import l3proto
from . import acl as A
from .interfaces import long_name, sort_key
from .ipv4 import parse_ip, fmt_ip, mask_to_len, len_to_mask, network
from .params import IPv4Param, RouterIfaceParam
from .util import sh

TABLE = "redesvr_nat"
MAX_ALIASES = 256


def default_nat():
    return {"pools": {}, "static": [], "rules": []}


def get(cfg):
    n = default_nat()
    n.update(cfg.get("nat") or {})
    return n


def _sides(cfg, devname):
    inside, outside = [], []
    for name in sorted(cfg["interfaces"], key=sort_key):
        side = cfg["interfaces"][name].get("nat")
        if side:
            (inside if side == "inside" else outside).append((name, devname(name)))
    return inside, outside


def _set(cfg, devs):
    names = []
    for n, d in devs:
        names += l3proto.in_devs(cfg["interfaces"][n], d)
    return "{ %s }" % ", ".join('"%s"' % x for x in names)


def script(cfg, devname):
    """Guion nft completo para el NAT, o None si no hay nada que traducir."""
    nat = get(cfg)
    inside, outside = _sides(cfg, devname)
    if not inside or not outside or not (nat["static"] or nat["rules"]):
        return None
    t = "ip " + TABLE
    L = ["add table %s" % t, "flush table %s" % t,
         "add counter %s nat_hits" % t, "add counter %s nat_miss" % t,
         "add chain %s pre { type nat hook prerouting priority -100; policy accept; }" % t,
         "add chain %s post { type nat hook postrouting priority 100; policy accept; }" % t,
         "add chain %s f_fwd { type filter hook forward priority 10; policy accept; }" % t,
         "add rule %s f_fwd ct status snat counter name nat_hits" % t,
         "add rule %s f_fwd ct status dnat counter name nat_hits" % t]
    ins, outs = _set(cfg, inside), _set(cfg, outside)
    for s in nat["static"]:
        dport = " %s dport %d" % (s["proto"], s["gport"]) if s.get("proto") else ""
        sport = " %s sport %d" % (s["proto"], s["lport"]) if s.get("proto") else ""
        match_l = "ip saddr %s%s" % (s["local"], sport)
        to_g = s["global"] + (":%d" % s["gport"] if s.get("proto") else "")
        to_l = s["local"] + (":%d" % s["lport"] if s.get("proto") else "")
        proto_g = "ip protocol %s " % s["proto"] if s.get("proto") else ""
        L.append("add rule %s pre iifname %s ip daddr %s %s%scounter name nat_miss dnat to %s"
                 % (t, outs, s["global"], proto_g, dport.strip() + " " if dport else "", to_l))
        L.append("add rule %s post iifname %s oifname %s %s counter name nat_miss snat to %s"
                 % (t, ins, outs, match_l, to_g))
    chain_n = 0
    for r in nat["rules"]:
        acl = A.find(cfg, r["acl"])
        if acl is None:
            continue
        if r.get("iface"):
            targets = [o for o in outside if o[0] == r["iface"]]
            action, oifs = "masquerade", _set(cfg, targets) if targets else None
        else:
            pool = nat["pools"].get(r.get("pool"))
            if pool is None:
                continue
            action = "snat to %s" % (pool["start"] if pool["start"] == pool["end"]
                                     else "%s-%s" % (pool["start"], pool["end"]))
            if not r.get("overload"):
                action += " persistent"
            oifs = outs
        if oifs is None:
            continue
        chain = "dyn%d" % chain_n
        chain_n += 1
        L.append("add chain %s %s" % (t, chain))
        for e in acl["entries"]:
            if e["action"] == "remark":
                continue
            verdict = "counter name nat_miss %s" % action if e["action"] == "permit" else "return"
            L.append("add rule %s %s %s" % (t, chain, " ".join(A.entry_match(e, acl["type"]) + [verdict])))
        L.append("add rule %s post iifname %s oifname %s jump %s" % (t, ins, oifs, chain))
    return "\n".join(L)


def aliases(cfg, devname):
    """{(dev, ip)} que el router debe responder por ARP en sus interfaces outside."""
    if script(cfg, devname) is None:
        return set()
    nat = get(cfg)
    _, outside = _sides(cfg, devname)
    globals_ = [parse_ip(s["global"]) for s in nat["static"]]
    for r in nat["rules"]:
        pool = nat["pools"].get(r.get("pool"))
        if pool:
            a, b = parse_ip(pool["start"]), parse_ip(pool["end"])
            globals_ += list(range(a, min(b, a + MAX_ALIASES - 1) + 1))
    own = {parse_ip(i["ip"][0]) for i in cfg["interfaces"].values() if i.get("ip")}
    out = set()
    for name, dev in outside:
        ifc = cfg["interfaces"][name]
        if not ifc.get("ip"):
            continue
        ip, length = parse_ip(ifc["ip"][0]), mask_to_len(parse_ip(ifc["ip"][1]))
        for g in globals_:
            if g not in own and network(g, length) == network(ip, length):
                out.add((dev, fmt_ip(g)))
    return out


def alias_commands(old, new):
    cmds = [["ip", "addr", "del", ip + "/32", "dev", dev] for dev, ip in sorted(old - new)]
    cmds += [["ip", "addr", "replace", ip + "/32", "dev", dev] for dev, ip in sorted(new - old)]
    return cmds


def commands(old_cfg, new_cfg, devname):
    old = script(old_cfg, devname) if old_cfg is not None else None
    new = script(new_cfg, devname)
    cmds = alias_commands(aliases(old_cfg, devname) if old_cfg is not None else set(),
                          aliases(new_cfg, devname))
    if old != new:
        cmds.append(["nft", new if new is not None
                     else "add table ip %s; delete table ip %s" % (TABLE, TABLE)])
    return cmds


# --- conntrack -> show ip nat translations --------------------------------------------
READ_CMD = ("conntrack -L -f ipv4 2>/dev/null || cat /proc/net/nf_conntrack 2>/dev/null; "
            "echo '##counters'; nft list counters table ip %s 2>/dev/null; true" % TABLE)


def parse_conntrack(text):
    """Entradas traducidas de `conntrack -L` o /proc/net/nf_conntrack."""
    out = []
    for line in (text or "").splitlines():
        m = re.search(r"\b(tcp|udp|icmp)\s+\d+\s", line)
        if not m:
            continue
        pairs = re.findall(r"\b(src|dst|sport|dport|id)=(\S+)", line)
        half = next((i for i, (k, _) in enumerate(pairs) if k == "src" and i > 0), None)
        if half is None:
            continue
        o, r = dict(pairs[:half]), dict(pairs[half:])
        proto = m.group(1)
        if proto == "icmp":
            o["sport"] = o["dport"] = o.get("id", "0")
            r["sport"] = r["dport"] = r.get("id", "0")
        if r.get("dst") != o.get("src") or r.get("dport") != o.get("sport") and proto != "icmp":
            kind = "snat"
        elif r.get("src") != o.get("dst") or r.get("sport") != o.get("dport") and proto != "icmp":
            kind = "dnat"
        else:
            continue
        out.append({"proto": proto, "kind": kind, "orig": o, "reply": r})
    return out


def translations(cfg, entries):
    """Filas (pro, inside global, inside local, outside local, outside global)."""
    nat = get(cfg)
    inside_locals = {s["local"] for s in nat["static"]}
    inside_globals = {s["global"] for s in nat["static"]}
    rows = []
    for e in entries:
        o, r, p = e["orig"], e["reply"], e["proto"]
        if e["kind"] == "snat":            # iniciado desde dentro
            local, lport = o["src"], o["sport"]
            glob, gport = r["dst"], r["dport"]
            ol, og, oport = o["dst"], r["src"], o["dport"]
        else:                              # iniciado desde fuera hacia una global
            local, lport = r["src"], r["sport"]
            glob, gport = o["dst"], o["dport"]
            ol, og, oport = o["src"], o["src"], o["sport"]
            if glob not in inside_globals and local not in inside_locals:
                continue
        if p == "icmp":
            oport = gport
        rows.append((p, "%s:%s" % (glob, gport), "%s:%s" % (local, lport),
                     "%s:%s" % (ol, oport), "%s:%s" % (og, oport)))
    for s in nat["static"]:
        if s.get("proto"):
            rows.append((s["proto"], "%s:%d" % (s["global"], s["gport"]),
                         "%s:%d" % (s["local"], s["lport"]), "---", "---"))
        else:
            rows.append(("---", s["global"], s["local"], "---", "---"))

    def key(row):
        ip = parse_ip(row[1].split(":")[0]) or 0
        return (row[0] != "---", ip, row)
    return sorted(set(rows), key=key)


def show_translations(cfg, text):
    rows = translations(cfg, parse_conntrack(text.split("##counters")[0]))
    if not rows:
        return ""
    fmt = "%-3s %-18s %-18s %-18s %s"
    L = [fmt % ("Pro", "Inside global", "Inside local", "Outside local", "Outside global")]
    return "\n".join(L + [(fmt % r).rstrip() for r in rows])


def show_statistics(cfg, text):
    nat = get(cfg)
    ct, _, cnt = text.partition("##counters")
    counters = A.parse_counters(cnt)
    static = len(nat["static"])
    dyn = [e for e in parse_conntrack(ct) if e["kind"] == "snat"
           and e["orig"]["src"] not in {s["local"] for s in nat["static"]}]
    ports = sum(1 for e in dyn if any(r.get("overload") for r in nat["rules"]))
    inside, outside = _sides(cfg, lambda n: n)
    L = ["Total translations: %d (%d static, %d dynamic, %d extended)"
         % (static + len(dyn), static, len(dyn), ports),
         "Outside Interfaces: %s" % " , ".join(long_name(n) for n, _ in outside),
         "Inside Interfaces: %s" % " , ".join(long_name(n) for n, _ in inside),
         "Hits: %d  Misses: %d" % (counters.get("nat_hits", 0), counters.get("nat_miss", 0)),
         "Expired translations: 0",
         "Dynamic mappings:"]
    if nat["rules"]:
        L.append("-- Inside Source")
    for i, r in enumerate(nat["rules"], start=1):
        if r.get("iface"):
            L.append("[Id: %d] access-list %s interface %s refcount %d"
                     % (i, r["acl"], long_name(r["iface"]), len(dyn)))
            continue
        L.append("[Id: %d] access-list %s pool %s refcount %d" % (i, r["acl"], r["pool"], len(dyn)))
        pool = nat["pools"].get(r["pool"])
        if pool:
            a, b = parse_ip(pool["start"]), parse_ip(pool["end"])
            total = b - a + 1
            used = len({e["reply"]["dst"] for e in dyn if a <= (parse_ip(e["reply"]["dst"]) or 0) <= b})
            L += [" pool %s: netmask %s" % (r["pool"], pool["mask"]),
                  "\tstart %s end %s" % (pool["start"], pool["end"]),
                  "\ttype generic, total addresses %d, allocated %d (%d%%), misses 0"
                  % (total, used, used * 100 // total)]
    return "\n".join(L)


# --- árbol de comandos -----------------------------------------------------------------
NO = ("no", "Negate a command or set its defaults")
IP = ("ip", "Global IP configuration subcommands")
NAT = ("nat", "NAT configuration commands")


class NameWord(Param):
    def match(self, tokens, i, line):
        t = tokens[i].text
        return (t, 1) if A.NAME_RE.match(t) else None

    def help_lines(self):
        return [("WORD", self.text)]


def register_config(root):
    pool = [IP, NAT, ("pool", "Define pool of addresses")]
    spec = pool + [NameWord("name", "Pool name"), IPv4Param("start", "Start IP address"),
                   IPv4Param("end", "End IP address")]
    add(root, spec + [("netmask", "Specify the network mask"), IPv4Param("mask", "Network mask")], "nat_pool")
    add(root, spec + [("prefix-length", "Specify the prefix length"),
                      IntParam("plen", 1, 32, "Prefix length")], "nat_pool")
    add(root, [NO] + pool + [NameWord("name", "Pool name")], "no_nat_pool")
    add(root, [NO] + spec + [("netmask", "Specify the network mask"), IPv4Param("mask", "Network mask")],
        "no_nat_pool")
    src = [IP, NAT, ("inside", "Inside address translation"), ("source", "Source address translation")]
    over = ("overload", "Overload an address translation")
    for prefix, h in (([], "nat_source"), ([NO], "no_nat_source")):
        static = prefix + src + [("static", "Specify static local->global mapping")]
        ips = [IPv4Param("local", "Inside local IP address"), IPv4Param("glob", "Inside global IP address")]
        add(root, static + ips, h + "_static")
        for p in ("tcp", "udp"):
            add(root, static + [(p, "Transmission Control Protocol" if p == "tcp" else "User Datagram Protocol"),
                                IPv4Param("local", "Inside local IP address"),
                                IntParam("lport", 1, 65535, "Local UDP/TCP port"),
                                IPv4Param("glob", "Inside global IP address"),
                                IntParam("gport", 1, 65535, "Global UDP/TCP port")], h + "_static_" + p)
        lst = prefix + src + [("list", "Specify access list describing local addresses"),
                              NameWord("acl", "Access list number or name for local addresses")]
        by_pool = lst + [("pool", "Name pool of global addresses"), NameWord("pool", "Pool name")]
        by_if = lst + [("interface", "Specify interface for global address"), RouterIfaceParam("port")]
        for spec_ in (by_pool, by_pool + [over], by_if, by_if + [over]):
            add(root, spec_, h + "_list")


def register_iface(root):
    ip = ("ip", "Interface Internet Protocol config commands")
    nat = ("nat", "NAT interface commands")
    for side in ("inside", "outside"):
        spec = [ip, nat, (side, "%s interface for address translation" % side.capitalize())]
        add(root, spec, "ip_nat_" + side)
        add(root, [NO] + spec, "no_ip_nat")


def register_exec(root, priv):
    if not priv:
        return
    base = [SHOW, ("ip", "IP information"), ("nat", "IP NAT information")]
    add(root, base + [("translations", "Translation entries")], "show_nat_translations")
    add(root, base + [("statistics", "Translation statistics")], "show_nat_statistics")
    add(root, [("clear", "Reset functions"), ("ip", "IP"), ("nat", "Clear NAT"),
               ("translation", "Clear dynamic translation"), ("*", "Delete all dynamic translations")],
        "clear_nat")


# --- sesión --------------------------------------------------------------------------------
class NatMixin:
    def _nat(self):
        nat = self.running.get("nat")
        if nat is None:
            nat = self.running["nat"] = default_nat()
        return nat

    def h_nat_pool(self, a):
        start, end = parse_ip(a["start"]), parse_ip(a["end"])
        mask = a.get("mask") or fmt_ip(len_to_mask(a["plen"]))
        length = mask_to_len(parse_ip(mask))
        if end < start:
            return "%End address less than start address"
        if length is None or network(start, length) != network(end, length):
            return "%Pool start and end addresses on different subnets"
        self._nat()["pools"][a["name"]] = {"start": a["start"], "end": a["end"], "mask": mask}

    def h_no_nat_pool(self, a):
        nat = self._nat()
        if any(r.get("pool") == a["name"] for r in nat["rules"]):
            return "%%Pool %s in use, cannot remove" % a["name"]
        if nat["pools"].pop(a["name"], None) is None:
            return "%%Pool %s not found" % a["name"]

    def _static(self, a, proto=None):
        return {"local": a["local"], "global": a["glob"], "proto": proto,
                "lport": a.get("lport"), "gport": a.get("gport")}

    def _add_static(self, a, proto=None):
        entry, nat = self._static(a, proto), self._nat()
        for s in nat["static"]:
            if s == entry:
                return
            same_port = s.get("proto") == proto and s.get("gport") == entry["gport"]
            if s["global"] == entry["global"] and (same_port or not proto or not s.get("proto")):
                return "%% %s already mapped (%s -> %s)" % (entry["global"], s["local"], s["global"])
            if not proto and not s.get("proto") and s["local"] == entry["local"]:
                return "%% %s already mapped (%s -> %s)" % (entry["local"], s["local"], s["global"])
        nat["static"].append(entry)

    def _del_static(self, a, proto=None):
        entry, nat = self._static(a, proto), self._nat()
        if entry not in nat["static"]:
            return "%Translation not found"
        nat["static"].remove(entry)

    def h_nat_source_static(self, a):
        return self._add_static(a)

    def h_nat_source_static_tcp(self, a):
        return self._add_static(a, "tcp")

    def h_nat_source_static_udp(self, a):
        return self._add_static(a, "udp")

    def h_no_nat_source_static(self, a):
        return self._del_static(a)

    def h_no_nat_source_static_tcp(self, a):
        return self._del_static(a, "tcp")

    def h_no_nat_source_static_udp(self, a):
        return self._del_static(a, "udp")

    def _rule_from(self, a):
        line = self._line.split()
        return {"acl": a["acl"], "pool": a.get("pool"), "iface": a.get("port"),
                "overload": bool(line) and "overload".startswith(line[-1].lower())
                            and line[-1].lower().startswith("o")}

    def h_nat_source_list(self, a):
        rule, nat = self._rule_from(a), self._nat()
        if rule["iface"] is not None:
            if rule["iface"] not in self.running["interfaces"]:
                return self._marker_at(a["_pos"]["port"])
        elif rule["pool"] not in nat["pools"]:
            return "%%Pool %s not found" % rule["pool"]
        # como IOS: una lista de acceso solo puede tener una regla dinámica
        nat["rules"] = [r for r in nat["rules"] if r["acl"] != rule["acl"]] + [rule]

    def h_no_nat_source_list(self, a):
        rule, nat = self._rule_from(a), self._nat()
        keep = [r for r in nat["rules"]
                if (r["acl"], r.get("pool"), r.get("iface")) != (rule["acl"], rule["pool"], rule["iface"])]
        if len(keep) == len(nat["rules"]):
            return "%Dynamic mapping not found"
        nat["rules"] = keep

    def h_ip_nat_inside(self, a):
        self._ifc()["nat"] = "inside"

    def h_ip_nat_outside(self, a):
        self._ifc()["nat"] = "outside"

    def h_no_ip_nat(self, a):
        self._ifc().pop("nat", None)

    def _nat_read(self, fmt):
        return self._live_show(sh(READ_CMD), fmt)

    def h_show_nat_translations(self, a):
        cfg = self.running
        return self._nat_read(lambda out: show_translations(cfg, out))

    def h_show_nat_statistics(self, a):
        cfg = self.running
        return self._nat_read(lambda out: show_statistics(cfg, out))

    def h_clear_nat(self, a):
        self._emit([sh("conntrack -D -f ipv4 --src-nat >/dev/null 2>&1; "
                       "conntrack -D -f ipv4 --dst-nat >/dev/null 2>&1; true")])
        return ""


def config_lines(cfg):
    nat = get(cfg)
    L = []
    for name in sorted(nat["pools"]):
        p = nat["pools"][name]
        L.append("ip nat pool %s %s %s netmask %s" % (name, p["start"], p["end"], p["mask"]))
    for r in nat["rules"]:
        tail = "pool %s" % r["pool"] if r.get("pool") else "interface %s" % long_name(r["iface"])
        L.append("ip nat inside source list %s %s%s" % (r["acl"], tail, " overload" if r["overload"] else ""))
    for s in nat["static"]:
        if s.get("proto"):
            L.append("ip nat inside source static %s %s %d %s %d"
                     % (s["proto"], s["local"], s["lport"], s["global"], s["gport"]))
        else:
            L.append("ip nat inside source static %s %s" % (s["local"], s["global"]))
    return L
