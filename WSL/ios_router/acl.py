"""ACL de IOS (estándar y extendidas, numeradas y con nombre) -> nftables.

Modelo (cfg["acls"], lista en orden de creación; compatible con JSON antiguos):
  {"name": "10" | "WEB", "type": "standard" | "extended",
   "entries": [{"seq": 10, "action": "permit", "proto": "tcp", "src": [ip, wild],
                "sport": ["eq", 80], "dst": [ip, wild], "dport": [...], "icmp": "echo",
                "est": False, "log": None} | {"seq": 20, "action": "remark", "text": "..."}]}
Por interfaz: "acl_in" / "acl_out"; en line vty: "access_class" {"in": N, "out": N}.

Plano de datos (tabla `ip redesvr_acl`):
  entrada  -> hook prerouting prio -150 (antes del DNAT, como IOS); iifname
  salida   -> hook forward (solo tráfico reenviado: IOS no filtra el del propio router)
  deny     -> reject icmp admin-prohibited; deny implícito al final
  contador -> un 'counter' con nombre por entrada (sobrevive a los cambios de reglas)
"""
import hashlib
import re

from ios_common.commands import SHOW
from ios_common.parser import Param, LineParam, IntParam, WordParam, add, tokenize, format_help

from ios_common import l3proto
from .interfaces import long_name, sort_key
from .ipv4 import parse_ip, fmt_ip, mask_to_len
from .util import sh

TABLE = "redesvr_acl"
ANY = ["0.0.0.0", "255.255.255.255"]
PROTOS = (("ahp", "Authentication Header Protocol"), ("eigrp", "Cisco's EIGRP routing protocol"),
          ("esp", "Encapsulation Security Payload"), ("gre", "Cisco's GRE tunneling"),
          ("icmp", "Internet Control Message Protocol"), ("ip", "Any Internet Protocol"),
          ("ospf", "OSPF routing protocol"), ("tcp", "Transmission Control Protocol"),
          ("udp", "User Datagram Protocol"))
PROTO_NUM = {"ahp": 51, "eigrp": 88, "esp": 50, "gre": 47, "icmp": 1, "ospf": 89, "tcp": 6, "udp": 17}
TCP_PORTS = {"ftp-data": 20, "ftp": 21, "telnet": 23, "smtp": 25, "domain": 53, "www": 80, "pop3": 110,
             "bgp": 179, "echo": 7, "discard": 9, "daytime": 13, "chargen": 19, "gopher": 70,
             "finger": 79, "nntp": 119, "whois": 43, "irc": 194, "exec": 512, "login": 513,
             "cmd": 514, "lpd": 515}
UDP_PORTS = {"domain": 53, "bootps": 67, "bootpc": 68, "tftp": 69, "ntp": 123, "snmp": 161,
             "snmptrap": 162, "syslog": 514, "rip": 520, "echo": 7, "discard": 9, "time": 37,
             "netbios-ns": 137, "netbios-dgm": 138, "isakmp": 500, "who": 513}
# nombre IOS -> (tipo, código | None) de ICMP
ICMP_TYPES = {"echo": (8, None), "echo-reply": (0, None), "unreachable": (3, None),
              "host-unreachable": (3, 1), "net-unreachable": (3, 0), "port-unreachable": (3, 3),
              "administratively-prohibited": (3, 13), "ttl-exceeded": (11, 0),
              "time-exceeded": (11, None), "redirect": (5, None), "packet-too-big": (3, 4),
              "parameter-problem": (12, None), "source-quench": (4, None),
              "timestamp-request": (13, None), "timestamp-reply": (14, None)}
OPERATORS = (("eq", "Match only packets on a given port number"),
             ("gt", "Match only packets with a greater port number"),
             ("lt", "Match only packets with a lower port number"),
             ("neq", "Match only packets not on a given port number"),
             ("range", "Match only packets in the range of port numbers"))
NAME_RE = re.compile(r"^[A-Za-z0-9][A-Za-z0-9_.:-]{0,63}$")


def num_type(n):
    if 1 <= n <= 99 or 1300 <= n <= 1999:
        return "standard"
    if 100 <= n <= 199 or 2000 <= n <= 2699:
        return "extended"
    return None


def find(cfg, name):
    return next((a for a in cfg.get("acls", []) if a["name"] == str(name)), None)


# --- parser de una entrada (ACE) ------------------------------------------------
class AceError(Exception):
    def __init__(self, column):
        super().__init__("invalid")
        self.column = column


class AceIncomplete(Exception):
    def __init__(self, options):
        super().__init__("incomplete")
        self.options = options


class _Cursor:
    def __init__(self, text):
        self.tokens = tokenize(text)
        self.i = 0

    @property
    def tok(self):
        return self.tokens[self.i] if self.i < len(self.tokens) else None

    def next(self, options):
        t = self.tok
        if t is None:
            raise AceIncomplete(options)
        self.i += 1
        return t

    def keyword(self, words):
        """La palabra de `words` que abrevia el token actual (y avanza); None si ninguna."""
        t = self.tok
        if t is None:
            return None
        low = t.text.lower()
        hit = [w for w in words if w == low] or [w for w in words if w.startswith(low)]
        if len(hit) != 1:
            return None
        self.i += 1
        return hit[0]


def _ip(cur, options):
    t = cur.next(options)
    n = parse_ip(t.text)
    if n is None:
        raise AceError(t.start)
    return n


ADDR_HELP = [("A.B.C.D", "Source address"), ("any", "Any source host"), ("host", "A single host address")]
DADDR_HELP = [("A.B.C.D", "Destination address"), ("any", "Any destination host"),
              ("host", "A single destination host")]


def _address(cur, standard, helps):
    if cur.keyword(("any",)):
        return list(ANY)
    if cur.keyword(("host",)):
        return [fmt_ip(_ip(cur, [("A.B.C.D", "Host address"), ])), "0.0.0.0"]
    addr = _ip(cur, helps)
    if cur.tok is not None and parse_ip(cur.tok.text) is not None:
        wild = parse_ip(cur.next([]).text)
    elif standard:
        wild = 0                                   # estándar: sin wildcard = host
    else:
        if cur.tok is not None:
            raise AceError(cur.tok.start)
        raise AceIncomplete([("A.B.C.D", "Wildcard bits")])
    addr &= ~wild & 0xFFFFFFFF
    return list(ANY) if wild == 0xFFFFFFFF else [fmt_ip(addr), fmt_ip(wild)]


def _port(cur, names):
    opts = [("<0-65535>", "Port number")] + [(n, "") for n in sorted(names)]
    t = cur.next(opts)
    low = t.text.lower()
    if low.isdigit() and int(low) <= 65535:
        return int(low)
    if low in names:
        return names[low]
    raise AceError(t.start)


def parse_ace(action, text, acl_type):
    """'tcp any host 10.0.0.5 eq 80' -> (entrada, opciones_que_podrían_seguir).

    Lanza AceError(columna) o AceIncomplete(opciones para '?').
    """
    if action == "remark":
        return {"action": "remark", "text": text[:100]}, []
    cur = _Cursor(text)
    standard = acl_type == "standard"
    e = {"action": action, "proto": "ip", "src": None, "sport": None, "dst": None, "dport": None,
         "icmp": None, "est": False, "log": None}
    if not standard:
        t = cur.next([(p, h) for p, h in PROTOS] + [("<0-255>", "An IP protocol number")])
        low = t.text.lower()
        if low.isdigit() and int(low) <= 255:
            e["proto"] = next((k for k, v in PROTO_NUM.items() if v == int(low)), low)
        else:
            cur.i -= 1
            e["proto"] = cur.keyword(tuple(p for p, _ in PROTOS))
            if e["proto"] is None:
                raise AceError(t.start)
    names = {"tcp": TCP_PORTS, "udp": UDP_PORTS}.get(e["proto"])
    e["src"] = _address(cur, standard, ADDR_HELP)
    optional = []
    if not standard:
        for side, helps in (("sport", DADDR_HELP), ("dport", None)):
            if names is not None:
                op = cur.keyword(tuple(o for o, _ in OPERATORS))
                if op:
                    spec = [op, _port(cur, names)]
                    if op == "range":
                        spec.append(_port(cur, names))
                    e[side] = spec
            if side == "sport":
                opts = DADDR_HELP + ([] if names is None or e["sport"] else list(OPERATORS))
                if cur.tok is None:
                    raise AceIncomplete(opts)
                e["dst"] = _address(cur, False, opts)
        if names is not None and not e["dport"]:
            optional += list(OPERATORS)
        if e["proto"] == "tcp":
            if cur.keyword(("established",)):
                e["est"] = True
            else:
                optional.append(("established", "Match established connections"))
        if e["proto"] == "icmp" and cur.tok is not None:
            low = cur.tok.text.lower()
            if low in ICMP_TYPES:
                e["icmp"] = low
                cur.i += 1
            elif low.isdigit() and int(low) <= 255:
                e["icmp"] = low
                cur.i += 1
        elif e["proto"] == "icmp":
            optional += [(k, "") for k in sorted(ICMP_TYPES)]
    kw = cur.keyword(("log", "log-input"))
    e["log"] = kw
    if not kw:
        optional.append(("log", "Log matches against this entry"))
    if cur.tok is not None:
        raise AceError(cur.tok.start)
    return e, optional


def ace_help(action, text, acl_type):
    """Ayuda '?' dentro de una entrada. text = lo tecleado tras permit/deny."""
    partial = ""
    if text and not text[-1].isspace():
        head, _, partial = text.rpartition(" ")
        text = head
    try:
        _, options = parse_ace(action, text, acl_type)
        options = list(options) + [("<cr>", "")]
    except AceIncomplete as inc:
        options = inc.options
    except AceError as err:
        return " " * err.column + "^"
    if partial:
        words = sorted(w for w, _ in options if w.startswith(partial.lower()))
        return "  ".join(words) if words else "% Unrecognized command"
    return format_help(options)


# --- formato ----------------------------------------------------------------------
def _port_text(spec, proto):
    names = {v: k for k, v in (TCP_PORTS if proto == "tcp" else UDP_PORTS).items()}
    return " ".join([spec[0]] + [names.get(p, str(p)) for p in spec[1:]])


def _addr_text(a):
    if a == ANY:
        return "any"
    if a[1] == "0.0.0.0":
        return "host " + a[0]
    return "%s %s" % tuple(a)


def entry_text(e, acl_type, show=False):
    """La entrada como la escribe IOS (show=True: formato de 'show access-lists')."""
    if e["action"] == "remark":
        return "remark " + e["text"]
    if acl_type == "standard":
        a = e["src"]
        if a == ANY:
            src = "any"
        elif a[1] == "0.0.0.0":
            src = a[0]
        else:
            src = ("%s, wildcard bits %s" if show else "%s %s") % tuple(a)
        parts = ["%-6s" % e["action"], src]
    else:
        parts = [e["action"], e["proto"], _addr_text(e["src"])]
        if e["sport"]:
            parts.append(_port_text(e["sport"], e["proto"]))
        parts.append(_addr_text(e["dst"]))
        if e["dport"]:
            parts.append(_port_text(e["dport"], e["proto"]))
        if e["icmp"]:
            parts.append(e["icmp"])
        if e["est"]:
            parts.append("established")
    if e["log"]:
        parts.append(e["log"])
    return " ".join(parts)


def config_lines(cfg):
    """Bloques de la running-config: primero las de nombre, luego las numeradas."""
    named, numbered = [], []
    for acl in cfg.get("acls", []):
        if acl["name"].isdigit():
            numbered.append(acl)
        else:
            named.append(acl)
    L = []
    for acl in named:
        L.append("ip access-list %s %s" % (acl["type"], acl["name"]))
        L += [" " + entry_text(e, acl["type"]) for e in acl["entries"]]
    for acl in sorted(numbered, key=lambda a: int(a["name"])):
        L += ["access-list %s %s" % (acl["name"], entry_text(e, acl["type"])) for e in acl["entries"]]
    return L


def counter_name(acl, e):
    key = "%s|%d|%s" % (acl["name"], e["seq"], entry_text(e, acl["type"]))
    return "c_" + hashlib.sha1(key.encode()).hexdigest()[:12]


def parse_counters(text):
    """Salida de `nft list counters table ip X` -> {nombre: paquetes}."""
    return {m.group(1): int(m.group(2))
            for m in re.finditer(r"counter (\S+) \{\s*packets (\d+) bytes \d+", text or "")}


def show_lists(cfg, counters, name=None):
    acls = cfg.get("acls", [])
    if name is not None:
        acls = [a for a in acls if a["name"] == name]
    order = sorted(acls, key=lambda a: (a["type"] != "standard", not a["name"].isdigit(),
                                        int(a["name"]) if a["name"].isdigit() else 0, a["name"]))
    L = []
    for acl in order:
        L.append("%s IP access list %s" % (acl["type"].capitalize(), acl["name"]))
        for e in acl["entries"]:
            if e["action"] == "remark":
                continue
            n = counters.get(counter_name(acl, e), 0)
            tail = " (%d %s)" % (n, "match" if n == 1 else "matches") if n else ""
            L.append("    %d %s%s" % (e["seq"], entry_text(e, acl["type"], show=True), tail))
    return "\n".join(L)


# --- nftables ----------------------------------------------------------------------
def addr_match(field, a):
    if a == ANY:
        return []
    addr, wild = parse_ip(a[0]), parse_ip(a[1])
    mask = ~wild & 0xFFFFFFFF
    length = mask_to_len(mask)
    if length is None:                                    # wildcard no contigua
        return ["ip %s & %s == %s" % (field, fmt_ip(mask), fmt_ip(addr))]
    return ["ip %s %s%s" % (field, a[0], "" if length == 32 else "/%d" % length)]


def _port_match(proto, field, spec):
    op = spec[0]
    value = {"eq": "%d", "gt": "> %d", "lt": "< %d", "neq": "!= %d"}.get(op)
    if op == "range":
        return "%s %s %d-%d" % (proto, field, min(spec[1:]), max(spec[1:]))
    return "%s %s %s" % (proto, field, value % spec[1])


def entry_match(e, acl_type):
    """Condiciones nft de una entrada (lista vacía = todo el tráfico IP)."""
    m = addr_match("saddr", e["src"])
    if acl_type == "standard":
        return m
    proto = e["proto"]
    m += addr_match("daddr", e["dst"])
    if proto != "ip":
        m.append("ip protocol %s" % PROTO_NUM.get(proto, proto))
    for key, field in (("sport", "sport"), ("dport", "dport")):
        if e[key]:
            m.append(_port_match(proto, field, e[key]))
    if e["est"]:
        m.append("tcp flags & (ack | rst) != 0")
    if e["icmp"] is not None:
        kind, code = ICMP_TYPES.get(e["icmp"], (None, None))
        if kind is None:
            kind = int(e["icmp"])
        m.append("icmp type %d" % kind)
        if code is not None:
            m.append("icmp code %d" % code)
    return m


def _rules(acl):
    return [e for e in acl["entries"] if e["action"] != "remark"]


def applied(cfg, devname):
    """[(sentido, dispositivo, acl)] de las ACL aplicadas que existen y tienen reglas."""
    out = []
    for name in sorted(cfg["interfaces"], key=sort_key):
        ifc = cfg["interfaces"][name]
        for way in ("in", "out"):
            acl = find(cfg, ifc.get("acl_" + way))
            if ifc.get("acl_" + way) is not None and acl is not None and _rules(acl):
                out.append((way, devname(name), acl))
    return out


def vty_acl(cfg):
    for key in ("vty0_4", "vty5_15"):
        name = (cfg["lines"][key].get("access_class") or {}).get("in")
        acl = find(cfg, name) if name else None
        if acl is not None and _rules(acl):
            return acl
    return None


def script(cfg, devname):
    """Guion nft completo y atómico para las ACL aplicadas, o None si no hay ninguna."""
    uses = applied(cfg, devname)
    vty = vty_acl(cfg)
    if not uses and vty is None:
        return None
    t = "ip " + TABLE
    L = ["add table %s" % t, "flush table %s" % t,
         "add chain %s pre { type filter hook prerouting priority -150; policy accept; }" % t,
         "add chain %s f_fwd { type filter hook forward priority 0; policy accept; }" % t,
         "add chain %s inp { type filter hook input priority 0; policy accept; }" % t]
    chains = {}
    declared = set()

    def build(chain, acl, deny):
        L.append("add chain %s %s" % (t, chain))
        for e in _rules(acl):
            c = counter_name(acl, e)
            if c not in declared:
                declared.add(c)
                L.append("add counter %s %s" % (t, c))
            verdict = "accept" if e["action"] == "permit" else deny
            L.append("add rule %s %s %s" % (t, chain, " ".join(
                entry_match(e, acl["type"]) + ['counter name "%s"' % c, verdict])))
        L.append("add rule %s %s %s" % (t, chain, deny))

    for _, _, acl in uses:
        if acl["name"] not in chains:
            chain = chains[acl["name"]] = "acl%d" % len(chains)
            build(chain, acl, "reject with icmp type admin-prohibited")
    if vty:       # access-class: IOS responde "connection refused" (TCP RST)
        build("vty", vty, "meta l4proto tcp reject with tcp reset")
    for way, dev, acl in uses:
        hook, match = ("pre", "iifname") if way == "in" else ("f_fwd", "oifname")
        names = [dev]
        if way == "in":
            for n, ifc in cfg["interfaces"].items():
                if ifc.get("standby") and devname(n) == dev:
                    names = l3proto.in_devs(ifc, dev)
        quoted = ", ".join('"%s"' % x for x in names)
        L.append("add rule %s %s %s %s jump %s" % (t, hook, match, "{ %s }" % quoted if len(names) > 1
                                                   else quoted, chains[acl["name"]]))
    if vty:
        L.append("add rule %s inp tcp dport { 22, 23 } jump vty" % t)
    return "\n".join(L)


def _counter_names(cfg):
    return {counter_name(a, e) for a in (cfg or {}).get("acls", []) for e in _rules(a)}


def commands(old_cfg, new_cfg, devname):
    """argv para pasar a la config nueva (el llamante solo llama si el guion o las ACL cambiaron).

    Los contadores de entradas borradas se eliminan (si la ACL se vuelve a crear empieza en 0).
    """
    new = script(new_cfg, devname)
    t = "ip " + TABLE
    if new is None:                     # nada aplicado: fuera la tabla (y sus contadores)
        return [] if old_cfg is None else [["nft", "add table %s; delete table %s" % (t, t)]]
    stale = sorted(_counter_names(old_cfg) - _counter_names(new_cfg))
    # 'add' antes de 'delete': no falla aunque el objeto no exista
    drop = ["add counter %s %s\ndelete counter %s %s" % (t, c, t, c) for c in stale]
    if drop:
        head = "flush table %s\n" % t
        new = new.replace(head, head + "\n".join(drop) + "\n", 1)
    return [["sysctl", "-w", "net.ipv4.icmp_errors_use_inbound_ifaddr=1"], ["nft", new]]


# --- árbol de comandos ---------------------------------------------------------------
class AclNumParam(Param):
    def match(self, tokens, i, line):
        t = tokens[i].text
        return (int(t), 1) if t.isdigit() and num_type(int(t)) else None

    def help_lines(self):
        return [("<1-99>", "IP standard access list"), ("<100-199>", "IP extended access list"),
                ("<1300-1999>", "IP standard access list (expanded range)"),
                ("<2000-2699>", "IP extended access list (expanded range)")]


class AclNameParam(Param):
    def match(self, tokens, i, line):
        t = tokens[i].text
        return (t, 1) if NAME_RE.match(t) else None

    def help_lines(self):
        return [("<1-199>", "Access list number"), ("WORD", "Access list name")]


NO = ("no", "Negate a command or set its defaults")
ACTIONS = (("permit", "Specify packets to forward"), ("deny", "Specify packets to reject"))
REMARK = ("remark", "Access list entry comment")
IP = ("ip", "Global IP configuration subcommands")
ACL_LIST = ("access-list", "Named access-list")


def _rule():
    return LineParam("rule", "Access list entry")


def register_config(root):
    al = ("access-list", "Add an access list entry")
    for kw in ACTIONS + (REMARK,):
        add(root, [al, AclNumParam("num"), kw, _rule()], "acl_num_" + kw[0])
        add(root, [NO, al, AclNumParam("num"), kw, _rule()], "no_acl_num")
    add(root, [NO, al, AclNumParam("num")], "no_acl_num")
    for kind, text in (("standard", "Standard Access List"), ("extended", "Extended Access List")):
        add(root, [IP, ACL_LIST, (kind, text), AclNameParam("name")], "ip_acl_" + kind)
        add(root, [NO, IP, ACL_LIST, (kind, text), AclNameParam("name")], "no_ip_acl_" + kind)
    add(root, [IP, ACL_LIST, ("resequence", "Resequence Access List"), AclNameParam("name"),
               IntParam("start", 1, 2147483647, "Starting Sequence Number"),
               IntParam("step", 1, 2147483647, "Step to increment the sequence number")], "acl_resequence")


def register_nacl(root):
    seq = lambda: IntParam("seq", 1, 2147483647, "Sequence Number")
    for kw in ACTIONS + (REMARK,):
        add(root, [kw, _rule()], "ace_" + kw[0])
        add(root, [NO, kw, _rule()], "no_ace_" + kw[0])
        if kw != REMARK:
            add(root, [seq(), kw, _rule()], "ace_" + kw[0])
    add(root, [NO, seq()], "no_ace_seq")


def register_iface(root):
    ip = ("ip", "Interface Internet Protocol config commands")
    ag = ("access-group", "Specify access control for packets")
    for way, text in (("in", "inbound packets"), ("out", "outbound packets")):
        add(root, [ip, ag, AclNameParam("name"), (way, text)], "access_group_" + way)
        add(root, [NO, ip, ag, AclNameParam("name"), (way, text)], "no_access_group_" + way)


def register_line(root):
    ac = ("access-class", "Filter connections based on an IP access list")
    for way, text in (("in", "Filter incoming connections"), ("out", "Filter outgoing connections")):
        add(root, [ac, AclNameParam("name"), (way, text)], "access_class_" + way)
        add(root, [NO, ac, AclNameParam("name"), (way, text)], "no_access_class_" + way)


def register_exec(root, priv):
    names = ("access-lists", "List access lists")
    for prefix in ([SHOW], [SHOW, ("ip", "IP information")]):
        add(root, prefix + [names], "show_access_lists")
        add(root, prefix + [names, AclNameParam("name")], "show_access_lists")
    if priv:
        cl = [("clear", "Reset functions"), ("access-list", "Clear access list statistical information"),
              ("counters", "Clear access list counters")]
        add(root, cl, "clear_acl_counters")
        add(root, cl + [AclNameParam("name")], "clear_acl_counters")


# --- sesión -----------------------------------------------------------------------------
class AclMixin:
    def _acl(self, name, kind, create=True):
        """-> (acl, error)."""
        acl = find(self.running, name)
        if acl is None:
            if not create:
                return None, ""
            acl = {"name": str(name), "type": kind, "entries": []}
            self.running.setdefault("acls", []).append(acl)
        elif acl["type"] != kind:
            return None, "%% A named IP %s ACL with this name already exists" % acl["type"]
        return acl, None

    def _parse_entry(self, action, a, kind):
        """-> (entrada, error con el '^' en su sitio)."""
        try:
            return parse_ace(action, a["rule"], kind)[0], None
        except AceError as err:
            return None, self._marker_at(a["_pos"]["rule"] + err.column)
        except AceIncomplete:
            return None, "% Incomplete command.\n"

    def _add_entry(self, name, kind, action, a):
        entry, err = self._parse_entry(action, a, kind)
        if err:
            return err
        acl, err = self._acl(name, kind)
        if err:
            return err
        body = {k: v for k, v in entry.items()}
        if any({k: v for k, v in e.items() if k != "seq"} == body for e in acl["entries"]):
            return ""                                       # IOS ignora la entrada repetida
        seq = a.get("seq")
        if seq is None:
            seq = max([e["seq"] for e in acl["entries"]] or [0]) + 10
        elif any(e["seq"] == seq for e in acl["entries"]):
            return "% Duplicate sequence number"
        entry["seq"] = seq
        acl["entries"].append(entry)
        acl["entries"].sort(key=lambda e: e["seq"])

    def _numbered(self, action, a):
        return self._add_entry(a["num"], num_type(a["num"]), action, a)

    def h_acl_num_permit(self, a):
        return self._numbered("permit", a)

    def h_acl_num_deny(self, a):
        return self._numbered("deny", a)

    def h_acl_num_remark(self, a):
        return self._numbered("remark", a)

    def h_no_acl_num(self, a):
        # como IOS: 'no access-list 10 permit ...' borra la lista numerada ENTERA
        self.running["acls"] = [x for x in self.running.get("acls", []) if x["name"] != str(a["num"])]

    def _enter_acl(self, a, kind):
        name = a["name"]
        if name.isdigit() and num_type(int(name)) != kind:
            return self._marker_at(a["_pos"]["name"])
        _, err = self._acl(name, kind)
        if err:
            return err
        self.ctx_acl = name
        self.mode = "config-std-nacl" if kind == "standard" else "config-ext-nacl"

    def h_ip_acl_standard(self, a):
        return self._enter_acl(a, "standard")

    def h_ip_acl_extended(self, a):
        return self._enter_acl(a, "extended")

    def _drop_acl(self, a, kind):
        self.running["acls"] = [x for x in self.running.get("acls", [])
                                if not (x["name"] == a["name"] and x["type"] == kind)]

    def h_no_ip_acl_standard(self, a):
        self._drop_acl(a, "standard")

    def h_no_ip_acl_extended(self, a):
        self._drop_acl(a, "extended")

    def h_acl_resequence(self, a):
        acl = find(self.running, a["name"])
        if acl:
            for i, e in enumerate(acl["entries"]):
                e["seq"] = a["start"] + i * a["step"]

    def _nacl_kind(self):
        return "standard" if self.mode == "config-std-nacl" else "extended"

    def _ace(self, action, a):
        return self._add_entry(self.ctx_acl, self._nacl_kind(), action, a)

    def h_ace_permit(self, a):
        return self._ace("permit", a)

    def h_ace_deny(self, a):
        return self._ace("deny", a)

    def h_ace_remark(self, a):
        return self._ace("remark", a)

    def _no_ace(self, action, a):
        entry, err = self._parse_entry(action, a, self._nacl_kind())
        if err:
            return err
        acl = find(self.running, self.ctx_acl)
        if acl:
            acl["entries"] = [e for e in acl["entries"]
                              if {k: v for k, v in e.items() if k != "seq"} != entry]

    def h_no_ace_permit(self, a):
        return self._no_ace("permit", a)

    def h_no_ace_deny(self, a):
        return self._no_ace("deny", a)

    def h_no_ace_remark(self, a):
        return self._no_ace("remark", a)

    def h_no_ace_seq(self, a):
        acl = find(self.running, self.ctx_acl)
        if acl:
            acl["entries"] = [e for e in acl["entries"] if e["seq"] != a["seq"]]

    def h_access_group_in(self, a):
        self._ifc()["acl_in"] = a["name"]

    def h_access_group_out(self, a):
        self._ifc()["acl_out"] = a["name"]

    def h_no_access_group_in(self, a):
        self._ifc().pop("acl_in", None)

    def h_no_access_group_out(self, a):
        self._ifc().pop("acl_out", None)

    def _access_class(self, way, name):
        if "con" in self.ctx_lines:
            return "% Invalid input detected at '^' marker."
        for line in self._lines():
            cur = dict(line.get("access_class") or {})
            cur.pop(way, None)
            if name is not None:
                cur[way] = name
            line["access_class"] = cur

    def h_access_class_in(self, a):
        return self._access_class("in", a["name"])

    def h_access_class_out(self, a):
        return self._access_class("out", a["name"])

    def h_no_access_class_in(self, a):
        return self._access_class("in", None)

    def h_no_access_class_out(self, a):
        return self._access_class("out", None)

    def h_show_access_lists(self, a):
        cfg, name = self.running, a.get("name")
        return self._live_show(
            sh("nft list counters table ip %s 2>/dev/null; true" % TABLE),
            lambda out: show_lists(cfg, parse_counters(out), name))

    def h_clear_acl_counters(self, a):
        name = a.get("name")
        if name is None:
            self._emit([sh("nft reset counters table ip %s >/dev/null 2>&1; true" % TABLE)])
            return ""
        acl = find(self.running, name)
        if acl:
            names = [counter_name(acl, e) for e in _rules(acl)]
            self._emit([sh("; ".join("nft reset counter ip %s %s >/dev/null 2>&1" % (TABLE, c)
                                     for c in names) + "; true")])
        return ""
