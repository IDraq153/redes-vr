"""Comandos IOS de OSPF y HSRP para routers y 3560 (árbol + manejadores).

La sesión que use L3ProtoMixin debe dar:
  p_ifaces()     -> [{name, long, short, dev, ip, mask, shut, up, bw, cfg, loop}]
  p_targets()    -> [dict de la interfaz en configuración]
  p_name(args)   -> nombre interno de la interfaz escrita en el comando, o None si no existe
  p_long(nombre) -> nombre IOS largo
  p_live(argv, formato) -> texto ('' si queda un trabajo en take_job())
y los atributos running, ctx_pid, mode, _ask, _marker_at.
"""
from . import l3proto as P
from . import l3show as V
from .commands import NO, SHOW
from .parser import add, Param, IntParam, WordParam, LineParam


class Ip4Param(Param):
    def match(self, tokens, i, line):
        parts = tokens[i].text.split(".")
        if len(parts) == 4 and all(p.isdigit() and int(p) < 256 for p in parts):
            return ".".join(str(int(p)) for p in parts), 1
        return None

    def help_lines(self):
        return [("A.B.C.D", self.text)]


class OspfAreaParam(Param):
    def match(self, tokens, i, line):
        t = tokens[i].text
        if t.isdigit() and int(t) <= 4294967295:
            return str(int(t)), 1
        return Ip4Param.match(self, tokens, i, line)

    def help_lines(self):
        return [("<0-4294967295>", "OSPF area ID as a decimal value"),
                ("A.B.C.D", "OSPF area ID in IP address format")]


def _ip(name, text):
    return Ip4Param(name, text)


OSPF = ("ospf", "OSPF information")
PID = lambda: IntParam("pid", 1, 65535, "Process ID")


def register_exec(root, priv, ifaces):
    """ifaces: fábricas de parámetros de interfaz del equipo."""
    ip = ("ip", "IP information")
    add(root, [SHOW, ip, OSPF], "show_ospf")
    nb = ("neighbor", "Neighbor list")
    add(root, [SHOW, ip, OSPF, nb], "show_ospf_neighbor")
    itf = ("interface", "Interface information")
    add(root, [SHOW, ip, OSPF, itf], "show_ospf_interface")
    add(root, [SHOW, ip, OSPF, itf, ("brief", "Summary of interface information")], "show_ospf_int_brief")
    for p in ifaces:
        add(root, [SHOW, ip, OSPF, itf, p()], "show_ospf_interface")
    add(root, [SHOW, ip, OSPF, ("database", "Database summary")], "show_ospf_database")
    add(root, [SHOW, ip, ("protocols", "IP routing protocol process parameters and statistics")],
        "show_ip_protocols")
    add(root, [SHOW, ip, ("route", "IP routing table"), ("ospf", "Open Shortest Path First (OSPF)")],
        "show_ip_route_ospf")
    sb = ("standby", "HSRP information")
    add(root, [SHOW, sb], "show_standby")
    add(root, [SHOW, sb, ("brief", "Brief output")], "show_standby_brief")
    if priv:
        add(root, [("clear", "Reset functions"), ("ip", "IP"), ("ospf", "OSPF"),
                   ("process", "Reset OSPF process")], "clear_ospf")


def register_config(root):
    rtr = [("router", "Enable a routing process"), ("ospf", "Open Shortest Path First (OSPF)")]
    add(root, rtr + [PID()], "router_ospf")
    add(root, [NO] + rtr + [PID()], "no_router_ospf")


def register_router_mode(root, ifaces):
    spec = [("network", "Enable routing on an IP network"), _ip("net", "Network number"),
            _ip("wild", "OSPF wild card bits"), ("area", "Set the OSPF area ID"), OspfAreaParam("area")]
    add(root, spec, "network")
    add(root, [NO] + spec, "no_network")
    pas = ("passive-interface", "Suppress routing updates on an interface")
    dflt = ("default", "Suppress routing updates on all interfaces")
    for p in ifaces:
        add(root, [pas, p()], "passive")
        add(root, [NO, pas, p()], "no_passive")
    add(root, [pas, dflt], "passive_default")
    add(root, [NO, pas, dflt], "no_passive_default")
    rid = ("router-id", "router-id for this OSPF process")
    add(root, [rid, _ip("rid", "OSPF router-id in IP address format")], "router_id")
    add(root, [NO, rid], "no_router_id")
    di = [("default-information", "Control distribution of default information"),
          ("originate", "Distribute a default route")]
    add(root, di, "default_originate")
    add(root, di + [("always", "Always advertise default route")], "default_originate_always")
    add(root, [NO] + di, "no_default_originate")
    add(root, [NO] + di + [("always", "Always advertise default route")], "no_default_originate")
    bw = [("auto-cost", "Calculate OSPF interface cost according to bandwidth"),
          ("reference-bandwidth", "Use reference bandwidth method to assign OSPF cost")]
    add(root, bw + [IntParam("bw", 1, 4294967, "The reference bandwidth in terms of Mbits per second")], "ref_bw")
    add(root, [NO] + bw, "no_ref_bw")
    red = ("redistribute", "Redistribute information from another routing protocol")
    for kind, text in (("static", "Static routes"), ("connected", "Connected")):
        add(root, [red, (kind, text)], "redist_" + kind)
        add(root, [red, (kind, text), ("subnets", "Consider subnets for redistribution into OSPF")],
            "redist_" + kind)
        add(root, [NO, red, (kind, text)], "no_redist_" + kind)
        add(root, [NO, red, (kind, text), ("subnets", "Subnets")], "no_redist_" + kind)
    add(root, [("log-adjacency-changes", "Log changes in adjacency state")], "log_adj")


def register_iface(root, ifaces):
    ip = ("ip", "Interface Internet Protocol config commands")
    o = ("ospf", "OSPF interface commands")
    add(root, [ip, o, PID(), ("area", "Set the OSPF area ID"), OspfAreaParam("area")], "if_ospf_area")
    add(root, [NO, ip, o, PID(), ("area", "Set the OSPF area ID")], "no_if_ospf_area")
    add(root, [NO, ip, o, PID(), ("area", "Set the OSPF area ID"), OspfAreaParam("area")], "no_if_ospf_area")
    for key, kw, text, lo, hi in (("cost", "cost", "Interface cost", 1, 65535),
                                  ("priority", "priority", "Router priority", 0, 255),
                                  ("hello", "hello-interval", "Time between HELLO packets", 1, 65535),
                                  ("dead", "dead-interval", "Interval after which a neighbor is declared dead",
                                   1, 65535)):
        add(root, [ip, o, (kw, text), IntParam("val", lo, hi, text)], "if_ospf_" + key)
        add(root, [NO, ip, o, (kw, text)], "no_if_ospf_" + key)
    net = ("network", "Network type")
    for kind, text in (("point-to-point", "Specify OSPF point-to-point network"),
                       ("broadcast", "Specify OSPF broadcast multi-access network")):
        add(root, [ip, o, net, (kind, text)], "if_ospf_net_" + kind.replace("-", "_"))
    add(root, [NO, ip, o, net], "no_if_ospf_network")

    sb = ("standby", "HSRP interface configuration commands")
    ver = ("version", "HSRP version")
    add(root, [sb, ver, IntParam("ver", 1, 2, "Version number")], "hsrp_version")
    add(root, [NO, sb, ver], "no_hsrp_version")
    md5 = ("md5", "Use MD5 authentication")
    add(root, [NO, sb, IntParam("grp", 0, 4095, "group number")], "no_hsrp_group")
    for grp in ([], [IntParam("grp", 0, 4095, "group number")]):
        head = [sb] + grp
        ipk = ("ip", "Enable HSRP IPv4 and set the virtual IP address")
        add(root, head + [ipk], "hsrp_ip")
        add(root, head + [ipk, _ip("vip", "Virtual IP address")], "hsrp_ip")
        add(root, [NO] + head + [ipk], "no_hsrp_ip")
        add(root, [NO] + head + [ipk, _ip("vip", "Virtual IP address")], "no_hsrp_ip")
        prio = ("priority", "Priority level")
        add(root, head + [prio, IntParam("prio", 0, 255, "Priority value")], "hsrp_priority")
        add(root, [NO] + head + [prio], "no_hsrp_priority")
        add(root, [NO] + head + [prio, IntParam("prio", 0, 255, "Priority value")], "no_hsrp_priority")
        pre = ("preempt", "Overthrow lower priority Active routers")
        add(root, head + [pre], "hsrp_preempt")
        add(root, [NO] + head + [pre], "no_hsrp_preempt")
        tm = ("timers", "Hello and hold timers")
        add(root, head + [tm, IntParam("hello", 1, 254, "Hello interval in seconds"),
                          IntParam("hold", 2, 255, "Hold time in seconds")], "hsrp_timers")
        add(root, [NO] + head + [tm], "no_hsrp_timers")
        tr = ("track", "Priority tracking")
        dec = lambda: IntParam("dec", 1, 255, "Decrement value")
        for p in ifaces:
            add(root, head + [tr, p()], "hsrp_track")
            add(root, head + [tr, p(), dec()], "hsrp_track")
            add(root, head + [tr, p(), ("decrement", "Priority decrement"), dec()], "hsrp_track")
            add(root, [NO] + head + [tr, p()], "no_hsrp_track")
        au = ("authentication", "Authentication")
        add(root, head + [au, md5, ("key-string", "Set key string"), WordParam("key", "Key")], "hsrp_auth_md5")
        add(root, head + [au, ("text", "Plain text authentication"), WordParam("key", "Key")], "hsrp_auth")
        add(root, head + [au, WordParam("key", "Plain text authentication string")], "hsrp_auth")
        add(root, [NO] + head + [au], "no_hsrp_auth")


class L3ProtoMixin:
    # --- global / router ospf ---------------------------------------------------
    def h_router_ospf(self, a):
        if not self.running.get("ip_routing", True):
            return "% IP routing not enabled"
        pid = str(a["pid"])
        self.running.setdefault("ospf", {}).setdefault(
            pid, {"router_id": None, "networks": [], "passive": [], "passive_default": False})
        self.ctx_pid = pid
        self.mode = "config-router"

    def h_no_router_ospf(self, a):
        self.running.get("ospf", {}).pop(str(a["pid"]), None)

    def _ospf(self):
        return self.running["ospf"][self.ctx_pid]

    def h_network(self, a):
        entry = {"net": a["net"], "wild": a["wild"], "area": a["area"]}
        nets = self._ospf()["networks"]
        for n in nets:
            if n["net"] == entry["net"] and n["wild"] == entry["wild"]:
                n["area"] = entry["area"]
                return
        nets.append(entry)

    def h_no_network(self, a):
        p = self._ospf()
        p["networks"] = [n for n in p["networks"] if not (n["net"] == a["net"] and n["wild"] == a["wild"])]

    def _passive(self, a, on):
        name = self.p_name(a)
        if name is None:
            return self._marker_at(0)
        p = self._ospf()
        key = "no_passive" if p.get("passive_default") else "passive"
        items = p.setdefault(key, [])
        want = on != (key == "no_passive")
        if want and name not in items:
            items.append(name)
        elif not want and name in items:
            items.remove(name)

    def h_passive(self, a):
        return self._passive(a, True)

    def h_no_passive(self, a):
        return self._passive(a, False)

    def h_passive_default(self, a):
        p = self._ospf()
        p["passive_default"], p["passive"] = True, []
        p.pop("no_passive", None)

    def h_no_passive_default(self, a):
        p = self._ospf()
        p["passive_default"] = False
        p.pop("no_passive", None)

    def h_router_id(self, a):
        p = self._ospf()
        changed = p.get("router_id") != a["rid"] and p.get("networks")
        p["router_id"] = a["rid"]
        if changed:
            return '% OSPF: Reload or use "clear ip ospf process" command, for this to take effect'

    def h_no_router_id(self, a):
        self._ospf()["router_id"] = None

    def h_default_originate(self, a):
        self._ospf()["default_originate"] = {"always": False}

    def h_default_originate_always(self, a):
        self._ospf()["default_originate"] = {"always": True}

    def h_no_default_originate(self, a):
        self._ospf().pop("default_originate", None)

    def h_ref_bw(self, a):
        self._ospf()["ref_bw"] = a["bw"]
        return ("% OSPF: Reference bandwidth is changed. \n"
                "        Please ensure reference bandwidth is consistent across all routers.")

    def h_no_ref_bw(self, a):
        self._ospf().pop("ref_bw", None)

    def _redist(self, kind, on):
        items = self._ospf().setdefault("redistribute", [])
        if on and kind not in items:
            items.append(kind)
        elif not on and kind in items:
            items.remove(kind)

    def h_redist_static(self, a):
        self._redist("static", True)

    def h_redist_connected(self, a):
        self._redist("connected", True)

    def h_no_redist_static(self, a):
        self._redist("static", False)

    def h_no_redist_connected(self, a):
        self._redist("connected", False)

    def h_log_adj(self, a):
        return ""

    # --- interfaz: ip ospf --------------------------------------------------------
    def _if_ospf(self, key, value):
        for ifc in self.p_targets():
            o = ifc.setdefault("ospf", {})
            if value is None:
                o.pop(key, None)
            else:
                o[key] = value
            if not o:
                ifc.pop("ospf")

    def h_if_ospf_area(self, a):
        for ifc in self.p_targets():
            ifc.setdefault("ospf", {}).update(area=a["area"], pid=a["pid"])
        self.running.setdefault("ospf", {}).setdefault(
            str(a["pid"]), {"router_id": None, "networks": [], "passive": [], "passive_default": False})

    def h_no_if_ospf_area(self, a):
        self._if_ospf("area", None)
        self._if_ospf("pid", None)

    def h_if_ospf_cost(self, a):
        self._if_ospf("cost", a["val"])

    def h_no_if_ospf_cost(self, a):
        self._if_ospf("cost", None)

    def h_if_ospf_priority(self, a):
        self._if_ospf("priority", a["val"])

    def h_no_if_ospf_priority(self, a):
        self._if_ospf("priority", None)

    def h_if_ospf_hello(self, a):
        self._if_ospf("hello", a["val"])

    def h_no_if_ospf_hello(self, a):
        self._if_ospf("hello", None)

    def h_if_ospf_dead(self, a):
        self._if_ospf("dead", a["val"])

    def h_no_if_ospf_dead(self, a):
        self._if_ospf("dead", None)

    def h_if_ospf_net_point_to_point(self, a):
        self._if_ospf("network", "point-to-point")

    def h_if_ospf_net_broadcast(self, a):
        self._if_ospf("network", "broadcast")

    def h_no_if_ospf_network(self, a):
        self._if_ospf("network", None)

    # --- interfaz: standby ----------------------------------------------------------
    def h_hsrp_version(self, a):
        for ifc in self.p_targets():
            ifc.setdefault("standby", {"groups": {}})["version"] = a["ver"]

    def h_no_hsrp_version(self, a):
        for ifc in self.p_targets():
            ifc.get("standby", {}).pop("version", None)

    def _groups(self, a):
        num = a.get("grp", 0)
        out = []
        for ifc in self.p_targets():
            sb = ifc.setdefault("standby", {"groups": {}})
            out.append(sb.setdefault("groups", {}).setdefault(str(num), {}))
        return out

    def _bad_group(self, a):
        num = a.get("grp", 0)
        if num > 255 and any(i.get("standby", {}).get("version") != 2 for i in self.p_targets()):
            return "% Group number out of range for HSRP version 1"
        return None

    def _set_group(self, a, **values):
        err = self._bad_group(a)
        if err:
            return err
        for g in self._groups(a):
            g.update(values)

    def _drop(self, a, *keys):
        for ifc in self.p_targets():
            sb = ifc.get("standby", {})
            g = sb.get("groups", {}).get(str(a.get("grp", 0)))
            if g is None:
                continue
            for k in keys:
                g.pop(k, None)
            if not g:
                sb["groups"].pop(str(a.get("grp", 0)))
            if not sb.get("groups") and not sb.get("version"):
                ifc.pop("standby", None)

    def h_no_hsrp_group(self, a):
        for ifc in self.p_targets():
            sb = ifc.get("standby", {})
            sb.get("groups", {}).pop(str(a["grp"]), None)
            if not sb.get("groups") and not sb.get("version"):
                ifc.pop("standby", None)

    def h_hsrp_ip(self, a):
        vip = a.get("vip")
        if vip:
            itfs = self.p_ifaces()
            if vip in [i["ip"] for i in itfs]:
                return "%% Address %s in use by another interface or is this interface address" % vip
            targets = [id(t) for t in self.p_targets()]
            for i in itfs:
                if id(i["cfg"]) in targets and i["ip"]:
                    mask = P._ip(i["mask"])
                    if P._ip(vip) & mask != P._ip(i["ip"]) & mask:
                        return "%% Warning: address is not within a subnet on this interface"
        return self._set_group(a, ip=vip)

    def h_no_hsrp_ip(self, a):
        self._drop(a, "ip")

    def h_hsrp_priority(self, a):
        return self._set_group(a, priority=a["prio"])

    def h_no_hsrp_priority(self, a):
        self._drop(a, "priority")

    def h_hsrp_preempt(self, a):
        return self._set_group(a, preempt=True)

    def h_no_hsrp_preempt(self, a):
        self._drop(a, "preempt")

    def h_hsrp_timers(self, a):
        if a["hold"] <= a["hello"]:
            return "% Hold time must be greater than hello time"
        return self._set_group(a, hello=a["hello"], hold=a["hold"])

    def h_no_hsrp_timers(self, a):
        self._drop(a, "hello", "hold")

    def h_hsrp_track(self, a):
        name = self.p_name(a)
        if name is None:
            return self._marker_at(0)
        for g in self._groups(a):
            g.setdefault("track", {})[name] = a.get("dec", 10)

    def h_no_hsrp_track(self, a):
        name = self.p_name(a)
        for ifc in self.p_targets():
            g = ifc.get("standby", {}).get("groups", {}).get(str(a.get("grp", 0)), {})
            g.get("track", {}).pop(name, None)

    def h_hsrp_auth(self, a):
        return self._set_group(a, auth=a["key"])

    def h_hsrp_auth_md5(self, a):
        return self._set_group(a, auth="md5 " + a["key"])

    def h_no_hsrp_auth(self, a):
        self._drop(a, "auth")

    # --- show / clear ------------------------------------------------------------
    def _ospf_show(self, keys, render):
        pid, proc = P.process(self.running)
        if proc is None:
            return ""
        return self.p_live(V.ospf_argv(keys), lambda out: render(pid, proc, self.p_ifaces(), V.sections(out)))

    def h_show_ospf(self, a):
        return self._ospf_show(("general", "interface"), V.show_ospf)

    def h_show_ospf_neighbor(self, a):
        return self._ospf_show(("neighbor",), V.show_neighbor)

    def h_show_ospf_interface(self, a):
        only = None
        if "port" in a or "svi" in a:
            only = self.p_name(a)
            if only is None:
                return self._marker_at(0)
        return self._ospf_show(("general", "interface", "neighbor"),
                               lambda *x: V.show_interface(*x, only=only))

    def h_show_ospf_int_brief(self, a):
        return self._ospf_show(("interface", "neighbor"), V.show_int_brief)

    def h_show_ospf_database(self, a):
        return self._ospf_show(("general", "router", "network", "summary", "asbr", "external"),
                               V.show_database)

    def h_show_ip_protocols(self, a):
        pid, proc = P.process(self.running)
        if proc is None:
            return ""
        return self._ospf_show(("general", "neighbor"), V.show_protocols)

    def h_show_standby(self, a):
        return self._standby(V.show_standby)

    def h_show_standby_brief(self, a):
        return self._standby(V.show_standby_brief)

    def _standby(self, render):
        if not P.hsrp_groups(self.p_ifaces()):
            return ""
        return self.p_live(V.hsrp_argv(), lambda out: render(self.p_ifaces(), out, self.p_long))

    def h_clear_ospf(self, a):
        def done(answer):
            if answer.strip().lower() not in ("y", "yes"):
                return ""
            return self.p_live(["sh", "-c", "vtysh -c 'clear ip ospf process' 2>/dev/null; true"],
                               lambda out: "")
        return self._ask("Reset ALL OSPF processes? [no]: ", done)

    # --- mensajes asíncronos (console_server consulta cada 2 s) ------------------------
    def proto_poll_argv(self):
        itfs = self.p_ifaces()
        ospf = P.process(self.running)[1] is not None
        if not ospf and not P.hsrp_groups(itfs) and not getattr(self, "_nbrs", None):
            return None
        return V.poll_argv()

    def proto_poll_apply(self, text):
        """Devuelve los %OSPF-5-ADJCHG / %HSRP-5-STATECHANGE nuevos."""
        itfs = self.p_ifaces()
        pid = P.process(self.running)[0] or "1"
        if not hasattr(self, "_nbrs"):
            self._nbrs, self._hsrp_seen = {}, {}
        msgs, self._nbrs = V.adjacency_messages(pid, self._nbrs, itfs, V.sections(text))
        more, self._hsrp_seen = V.hsrp_messages(self._hsrp_seen, itfs, text, self.p_long)
        return "\n".join(msgs + more)
