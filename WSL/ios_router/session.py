"""Sesión de consola IOS de un router (ISR 1941/2911): modos, despacho y efectos.

Mismo contrato que ios_sim.IOSSession:
    s = IOSRouterSession("r1")              # memoria, backend simulado
    out = s.execute("enable"); s.prompt     # texto de salida y prompt siguiente
    s.drain_commands()                      # argv Linux pendientes (ip/sysctl)
    s.set_link("Gi0/0", True)               # cable conectado (lo avisa bridge_api.py)
    s.bootstrap()                           # dejar el contenedor igual que la running-config
"""
from .backend import LinuxRouterBackend
from .commands import TREES, HELP_HEADERS, CONFIG_TREE, DO_TREE
from .interfaces import is_sub, is_loop, parent, long_name, sort_key
from .ipv4 import parse_ip, fmt_ip, mask_to_len, network, len_to_mask, overlaps
from .parser import parse, help_query, format_help, tokenize
from .routing import iface_state, iface_net, ADMIN_DOWN
from . import show as S
from . import version as V
from . import hooks
from .acl import AclMixin, ace_help, num_type
from .dhcp import DhcpMixin
from .extras import ExtrasMixin
from .nat import NatMixin
from .util import LiveMixin
from ios_common.pipes import filtered
from ios_common.l3cmds import L3ProtoMixin
from ios_common import l3proto, l3show
from ios_common.session import BasicSessionMixin
from .state import (Runtime, StateStore, default_config, default_subif, default_loopback, default_ospf,
                    normalize, clone, subifs_of, DEFAULT_HOSTNAME)

SUBMODES = ("config-if", "config-subif", "config-router", "config-line", "config-std-nacl",
            "config-ext-nacl", "dhcp-config")
MSG_CONFIG_I = "%SYS-5-CONFIG_I: Configured from console by console"
INVALID = "% Invalid input detected at '^' marker."
MSG_SUBIF_NO_ENCAP = ("% Configuring IP routing on a LAN subinterface is only allowed if that "
                      "subinterface is already configured as part of an IEEE 802.10, IEEE 802.1Q, "
                      "or ISL vLAN.")


class IOSRouterSession(L3ProtoMixin, AclMixin, NatMixin, DhcpMixin, ExtrasMixin, LiveMixin, BasicSessionMixin):
    def __init__(self, router_id="r1", store=None, backend=None, executor=None,
                 running=None, startup=None, link_aware=True, live=None):
        self.router_id = router_id
        self.backend = backend or LinuxRouterBackend()
        self.ports = self.backend.ifmap.physical
        self.store = StateStore(store) if isinstance(store, str) else store
        if running is None and self.store is not None:
            data = self.store.load(router_id, self.ports)
            running, startup = data["running"], data["startup"]
        self.running = normalize(running, self.ports) if running else default_config(self.ports)
        self.startup = startup
        self.runtime = Runtime(self.ports)
        self.executor = executor
        # link_aware: en el laboratorio ethX existe solo mientras hay cable (veth);
        # sin cable no se generan comandos y al conectar se reaplica todo el puerto.
        self.link_aware = link_aware
        # live: hay un equipo real detrás (laboratorio = puertos persistentes, link_aware=False):
        # los show que necesitan datos dejan un trabajo en take_job().
        self.live = (not link_aware) if live is None else live
        self.ctx_acl = None
        self.ctx_pool = None
        self.syslog = []
        self.outbox = []              # mensajes pendientes para 'logging host'
        self.vty_table = {}           # {vty: (usuario, origen)} (lo llena console_server)
        self._line = ""
        self.mode = "user"
        self.ctx_iface = None
        self.ctx_pid = None
        self.closed = False
        self.pending_input = ""
        self._pending = None
        self._commands = []
        self._kroutes = {}            # rutas estáticas que este emulador instaló en el kernel
        self._do_offset = 0
        # hito 6.4: comandos básicos comunes (ios_common.session.BasicSessionMixin)
        self.history = []             # 'show history'
        self.ctx_lines = []           # line con 0 / line vty
        self.clock_offset = 0.0       # 'clock set'
        self._hidden = False          # la pregunta pendiente es una contraseña (sin eco)
        self._job = None              # ping/traceroute pendiente (lo ejecuta quien integra)

    # --- propiedades ----------------------------------------------------------
    @property
    def hostname(self):
        return self.running["hostname"]

    @property
    def prompt(self):
        if self._pending:
            return self._pending[0]
        h = self.hostname
        return {
            "user": h + ">",
            "priv": h + "#",
            "config": h + "(config)#",
            "config-if": h + "(config-if)#",
            "config-subif": h + "(config-subif)#",
            "config-router": h + "(config-router)#",
            "config-line": h + "(config-line)#",
            "config-std-nacl": h + "(config-std-nacl)#",
            "config-ext-nacl": h + "(config-ext-nacl)#",
            "dhcp-config": h + "(dhcp-config)#",
        }[self.mode]

    # --- comandos del backend ----------------------------------------------------
    def _emit(self, cmds):
        if not cmds:
            return
        self._commands.extend(cmds)
        if self.executor is not None:
            self.executor.run(cmds)

    def drain_commands(self):
        cmds, self._commands = self._commands, []
        return cmds

    def _present_ports(self):
        if not self.link_aware:
            return None
        return [p for p in self.ports if self.runtime.links[p]]

    def _sync_routes(self):
        new = self.backend.kernel_routes(self.running, self.runtime)
        self._emit(self.backend.routes_diff(self._kroutes, new, self._present_ports()))
        self._kroutes = new

    def bootstrap(self):
        """ip_forward + toda la config en los puertos presentes + rutas (al arrancar)."""
        start = len(self._commands)
        self._emit(self.backend.bootstrap(self.running, self._present_ports()))
        self._emit(self.backend.relay_commands(self.running, force=True))   # relay + servidor DHCP
        self._emit(self.backend.filter_commands(None, self.running))         # ACL y NAT
        self._emit(hooks.bootstrap_commands(self))
        self._kroutes = {}
        self._sync_routes()
        return self._commands[start:]

    def _save(self):
        if self.store is not None:
            self.store.save(self.router_id, self.running, self.startup)

    # --- eventos físicos ---------------------------------------------------------------
    def _states(self):
        return {n: iface_state(self.running, self.runtime, n)[0] for n in self.running["interfaces"]}

    def set_link(self, port, up):
        """Cable conectado/desconectado en el puerto físico. Devuelve los mensajes %LINK."""
        was = self.runtime.links[port]
        if was == bool(up):
            return ""
        before = self._states()
        self.runtime.links[port] = bool(up)
        if up and self.link_aware:
            self._emit(self.backend.attach_port(self.running, port))
            self._emit(self.backend.nat_alias_commands(self.running, port))
        elif up and self.running["interfaces"][port]["shutdown"]:
            # hito 7a: puerto persistente en shutdown: el cable nuevo (nicN) llega
            # arriba desde bridge_api; se baja para que el otro extremo no vea enlace.
            self._emit(self.backend.cable_link(port, False))
        self._sync_routes()
        msgs = "\n".join(self._transition_msgs(before, self._states(), "link"))
        self._log(msgs)
        return msgs

    def sync_links(self, ip_link_text):
        """Aplica la salida de `ip -o link show` del contenedor (al abrir la consola)."""
        found = self.backend.parse_links(ip_link_text)
        msgs = [self.set_link(p, found.get(p, False)) for p in self.ports]
        return "\n".join(m for m in msgs if m)

    def set_mac(self, port, mac):
        self.runtime.macs[port] = mac

    def update_counters(self, port, counters):
        self.runtime.counters[port] = dict(counters)

    def _transition_msgs(self, before, after, cause):
        msgs = []
        for name in sorted(after, key=sort_key):
            b, a = before.get(name), after[name]
            if a == b:
                continue
            ln = long_name(name)
            proto_down = "%%LINEPROTO-5-UPDOWN: Line protocol on Interface %s, changed state to down" % ln
            proto_up = "%%LINEPROTO-5-UPDOWN: Line protocol on Interface %s, changed state to up" % ln
            if not is_sub(name):
                if a == ADMIN_DOWN:
                    msgs.append("%%LINK-5-CHANGED: Interface %s, changed state to administratively down" % ln)
                    if b == "up":
                        msgs.append(proto_down)
                elif a == "up":
                    tag = "%LINK-5-CHANGED" if cause == "config" else "%LINK-3-UPDOWN"
                    msgs += ["%s: Interface %s, changed state to up" % (tag, ln), proto_up]
                else:
                    msgs.append("%%LINK-3-UPDOWN: Interface %s, changed state to down" % ln)
                    if b == "up":
                        msgs.append(proto_down)
            else:
                if a == "up":
                    msgs += ["%%LINK-5-CHANGED: Interface %s, changed state to up" % ln, proto_up]
                elif a == ADMIN_DOWN and b is not None and self.running["interfaces"][name]["shutdown"]:
                    msgs.append("%%LINK-5-CHANGED: Interface %s, changed state to administratively down" % ln)
                    if b == "up":
                        msgs.append(proto_down)
        return msgs

    # --- entrada principal -----------------------------------------------------------
    def execute(self, line):
        self.pending_input = ""
        if self.closed:
            return ""
        line = line.rstrip("\r\n")
        self._line = line
        before_cfg, before_st = clone(self.running), self._states()
        if self._pending:
            out = self._take_pending(line)
        elif line.rstrip().endswith("?"):
            self._remember(line)
            text = line.rstrip()[:-1]
            self.pending_input = text
            return self._help(text)
        else:
            self._remember(line)
            out = filtered(self._dispatch, line)        # 'show run | include ...'

        msgs = self._transition_msgs(before_st, self._states(), "config")
        if self.running != before_cfg:
            self._emit(self.backend.reconcile(before_cfg, self.running, self._present_ports()))
            if self.backend.service_key(before_cfg) != self.backend.service_key(self.running):
                self._emit(self.backend.relay_commands(self.running))     # relay + servidor DHCP
            self._emit(self.backend.filter_commands(before_cfg, self.running))
            self._save()
        self._sync_routes()
        text = "\n".join(t for t in [out or ""] + msgs if t)
        self._log(text)
        return text

    def _dispatch(self, line):
        res = parse(TREES[self.mode], line)
        if res.status == "empty":
            return ""
        if res.status != "ok" and self.mode in SUBMODES:
            g = parse(CONFIG_TREE, line)      # IOS acepta comandos globales en submodos
            if g.status == "ok":
                self.mode = "config"
                self.ctx_iface = self.ctx_pid = self.ctx_acl = self.ctx_pool = None
                self.ctx_lines = []
                return self._run(g)
        if res.status == "ok":
            return self._run(res)
        return self._error(res, line)

    def _run(self, res):
        out = getattr(self, "h_" + res.handler)(res.args)
        return out or ""

    def _marker(self, pos):
        return " " * (len(self.prompt) + self._do_offset + pos) + "^\n" + INVALID + "\n"

    def _error(self, res, line, offset=0):
        if res.status == "ambiguous":
            return '%% Ambiguous command:  "%s"\n' % line.strip()
        if res.status == "incomplete":
            return "% Incomplete command.\n"
        tokens = tokenize(line)
        if self.mode in ("user", "priv") and offset == 0 and res.index == 0 and len(tokens) == 1:
            unknown = "% Unknown command or computer name, or unable to find computer address\n"
            if not self.running.get("domain_lookup", True):          # 'no ip domain-lookup'
                return 'Translating "%s"\n%s' % (tokens[0].text, unknown)
            return 'Translating "%s"...domain server (255.255.255.255)\n%s' % (tokens[0].text, unknown)
        return " " * (len(self.prompt) + offset + res.pos) + "^\n" + INVALID + "\n"

    def _ace_help(self, text):
        """'?' dentro de una entrada de ACL (el árbol solo ve LINE). None si no aplica."""
        words = text.split()
        if text and not text[-1].isspace():
            words = words[:-1]
        low = [w.lower() for w in words]
        kind = None
        if self.mode == "config" and len(low) >= 3 and len(low[0]) >= 3 and "access-list".startswith(low[0]) \
                and low[1].isdigit():
            kind, at = num_type(int(low[1])), 2
        elif self.mode in ("config-std-nacl", "config-ext-nacl") and low:
            kind, at = self._nacl_kind(), 1 if low[0].isdigit() else 0
        if kind is None or len(low) <= at:
            return None
        action = next((a for a in ("permit", "deny") if a.startswith(low[at])), None)
        if action is None:
            return None
        start = tokenize(text)[at].start + len(words[at])
        rest = text[start:].lstrip()
        out = ace_help(action, rest, kind)
        if out.endswith("^") and not out.strip(" ^"):
            column = len(self.prompt) + len(text) - len(rest) + len(out) - 1
            return " " * column + "^\n" + INVALID + "\n"
        return out

    def _help(self, text):
        ace = self._ace_help(text)
        if ace is not None:
            return ace
        status, payload = help_query(TREES[self.mode], text)
        if status in ("invalid", "unrecognized") and self.mode in SUBMODES and text.strip():
            g = help_query(CONFIG_TREE, text)          # '?' de un comando global en un submodo
            if g[0] in ("list", "partial"):
                status, payload = g
        if status == "list":
            body = format_help(payload)
            return (HELP_HEADERS[self.mode] + "\n" + body) if not text.strip() else body
        if status == "partial":
            return "  ".join(payload)
        if status == "invalid":
            return " " * (len(self.prompt) + payload) + "^\n" + INVALID + "\n"
        if status == "ambiguous":
            return '%% Ambiguous command:  "%s"\n' % text.strip()
        return "% Unrecognized command"

    def _iface_exists(self, name):
        return name in self.running["interfaces"]

    # ======================================================================
    # EXEC
    # ======================================================================
    # enable, disable, exit, configure, write, copy run start, erase: ios_common.session

    # --- ping / traceroute (hito 6.4) --------------------------------------------------
    def take_job(self):
        """Trabajo pendiente tras execute(): {"kind", "argv", "timeout", "format"} o None.

        `format(salida_del_comando)` devuelve el texto IOS. La sesión no ejecuta nada:
        console_server.py corre `argv` en el contenedor sin bloquear el event loop.
        """
        job, self._job = self._job, None
        return job

    def version_text(self):
        return V.show_version(self.hostname, len(self.ports))

    def flash_text(self):
        return V.show_flash()

    def h_reload(self, a):
        def done(answer):
            if answer.lower() not in ("", "y", "yes"):
                return ""
            self.running = normalize(clone(self.startup), self.ports) if self.startup \
                else default_config(self.ports)
            self.mode = "user"
            self.ctx_iface = self.ctx_pid = self.ctx_acl = self.ctx_pool = None
            self.ctx_lines = []
            self.syslog = []
            return "\nPress RETURN to get started!"

        def confirm():
            return self._ask("Proceed with reload? [confirm]", done)

        def save(answer):
            low = answer.lower()
            if low and "yes".startswith(low):
                out = self._write()
                confirm()
                return out
            if low and "no".startswith(low):
                return confirm()
            self._ask("System configuration has been modified. Save? [yes/no]: ", save)
            return "% Please answer 'yes' or 'no'."
        # solo con equipo real detrás (la consola simulada conserva el 'reload' de 6.4)
        saved = self.startup if self.startup else default_config(self.ports)
        if self.live and self.running != saved:
            return self._ask("System configuration has been modified. Save? [yes/no]: ", save)
        return confirm()

    # --- show -------------------------------------------------------------------
    def h_show_ip_int_brief(self, a):
        return S.show_ip_interface_brief(self.running, self.runtime)

    def h_show_ip_int(self, a):
        """show ip interface [IF] (hito 7a, formato IOS resumido)."""
        name = a.get("port")
        if name is not None and not self._iface_exists(name):
            return self._marker(a["_pos"]["port"])
        return S.show_ip_interface(self.running, self.runtime, name)

    def relay_plan(self):
        """hito 7a: relay DHCP de 'ip helper-address' (pendiente, ver backend.relay_plan)."""
        return self.backend.relay_plan(self.running)

    def h_show_ip_route(self, a):
        return self._route_show(None)

    def h_show_ip_route_ospf(self, a):
        return self._route_show("ospf")

    def _route_show(self, which):
        cfg, rt = self.running, self.runtime
        if l3proto.process(cfg)[1] is None:
            return "" if which == "ospf" else S.show_ip_route(cfg, rt)
        names = {i["dev"]: i["long"] for i in self.p_ifaces()}
        return self.p_live(l3show.ospf_argv(("route", "rtype")),
                           lambda out: S.show_ip_route(cfg, rt, which, l3show.ospf_routes(l3show.sections(out), names)))

    def h_show_ip_route_connected(self, a):
        return S.show_ip_route(self.running, self.runtime, "connected")

    def h_show_ip_route_static(self, a):
        return S.show_ip_route(self.running, self.runtime, "static")

    def h_show_interfaces(self, a):
        name = a.get("port")
        cfg, rt, rid = self.running, self.runtime, self.router_id
        if name is None:
            return self._interfaces_show(list(cfg["interfaces"]), lambda: S.show_interfaces(cfg, rt, rid))
        if not self._iface_exists(name):
            return self._marker(a["_pos"]["port"])
        return self._interfaces_show([name], lambda: S.show_interface(cfg, rt, rid, name))

    def h_show_run(self, a):
        return S.show_running_config(self.running)

    def h_show_start(self, a):
        return S.show_startup_config(self.startup)

    # ======================================================================
    # Configuración global
    # ======================================================================
    def h_end(self, a):
        self.mode = "priv"
        self.ctx_iface = self.ctx_pid = self.ctx_acl = self.ctx_pool = None
        self.ctx_lines = []
        return MSG_CONFIG_I

    def h_exit_config(self, a):
        if self.mode == "config":
            return self.h_end(a)
        self.mode = "config"
        self.ctx_iface = self.ctx_pid = self.ctx_acl = self.ctx_pool = None
        self.ctx_lines = []

    def h_do(self, a):
        text = a["line"]
        res = parse(DO_TREE, text)
        if res.status != "ok":
            return self._error(res, text, offset=a["_pos"]["line"])
        self._do_offset = a["_pos"]["line"]
        try:
            return self._run(res)
        finally:
            self._do_offset = 0
        # hito 6.4: comandos básicos comunes (ios_common.session.BasicSessionMixin)
        self.history = []             # 'show history'
        self.ctx_lines = []           # line con 0 / line vty
        self.clock_offset = 0.0       # 'clock set'
        self._hidden = False          # la pregunta pendiente es una contraseña (sin eco)

    def h_hostname(self, a):
        name = a["name"]
        if not (name[0].isalpha() and all(c.isalnum() or c == "-" for c in name)) or len(name) > 63:
            return "% Hostname contains one or more illegal characters."
        self.running["hostname"] = name

    def h_no_hostname(self, a):
        self.running["hostname"] = DEFAULT_HOSTNAME

    def h_interface(self, a):
        name = a["port"]
        if not self.backend.ifmap.valid(name):
            return self._marker(a["_pos"]["port"])
        if is_sub(name) and name not in self.running["interfaces"]:
            self.running["interfaces"][name] = default_subif()
        if is_loop(name) and name not in self.running["interfaces"]:
            self.running["interfaces"][name] = default_loopback()     # hito 7a
        self.ctx_iface = name
        self.mode = "config-subif" if is_sub(name) else "config-if"

    def h_no_interface(self, a):
        name = a["port"]
        if not (is_sub(name) or is_loop(name)) or not self.backend.ifmap.valid(name):
            return self._marker(a["_pos"]["port"])
        self.running["interfaces"].pop(name, None)
        for proc in self.running["ospf"].values():
            if name in proc["passive"]:
                proc["passive"].remove(name)

    def h_ip_routing(self, a):
        self.running["ip_routing"] = True             # backend: sysctl ip_forward=1

    def h_no_ip_routing(self, a):
        """hito 7a: el router pasa a ser un host (como IOS: se borran los 'router ospf')."""
        self.running["ip_routing"] = False            # backend: sysctl ip_forward=0
        self.running["ospf"] = {}

    def _route_iface(self, a):
        name = a.get("exit")
        if name is not None and not self._iface_exists(name):
            return None, self._marker(a["_pos"]["exit"])
        return name, None

    def h_ip_route(self, a):
        net, mask = parse_ip(a["net"]), parse_ip(a["mask"])
        length = mask_to_len(mask)
        if length is None or network(net, length) != net:
            return "%Inconsistent address and mask"
        iface, err = self._route_iface(a)
        if err:
            return err
        nh = a.get("nh")
        if nh is not None and parse_ip(nh) in {parse_ip(i["ip"][0])
                                               for i in self.running["interfaces"].values() if i["ip"]}:
            return "%Invalid next hop address (it's this router)"
        entry = {"net": a["net"], "mask": a["mask"], "nh": nh, "iface": iface, "distance": a.get("dist", 1)}
        for r in self.running["routes"]:
            if (r["net"], r["mask"], r["nh"], r["iface"]) == (entry["net"], entry["mask"], nh, iface):
                r["distance"] = entry["distance"]
                return
        self.running["routes"].append(entry)

    def h_no_ip_route(self, a):
        iface, err = self._route_iface(a)
        if err:
            return err
        nh = a.get("nh")
        keep, removed = [], 0
        for r in self.running["routes"]:
            match = r["net"] == a["net"] and r["mask"] == a["mask"]
            if match and nh is not None and r["nh"] != nh:
                match = False
            if match and iface is not None and r["iface"] != iface:
                match = False
            if match:
                removed += 1
            else:
                keep.append(r)
        if not removed:
            return "%No matching route to delete"
        self.running["routes"] = keep

    # ======================================================================
    # config-if / config-subif
    # ======================================================================
    def _ifc(self):
        return self.running["interfaces"][self.ctx_iface]

    def h_description(self, a):
        self._ifc()["description"] = a["text"][:240]

    def h_no_description(self, a):
        self._ifc()["description"] = ""

    def h_shutdown(self, a):
        self._ifc()["shutdown"] = True

    def h_no_shutdown(self, a):
        self._ifc()["shutdown"] = False

    def h_ip_address(self, a):
        ifc, name = self._ifc(), self.ctx_iface
        if is_sub(name) and ifc["encap"] is None:
            return MSG_SUBIF_NO_ENCAP
        ip, mask = parse_ip(a["ip"]), parse_ip(a["mask"])
        length = mask_to_len(mask)
        if length is None:
            return "Bad mask 0x%X for address %s" % (mask, a["ip"])
        host = ip & ~len_to_mask(length) & 0xFFFFFFFF
        if length == 0 or (length <= 30 and host in (0, (~len_to_mask(length)) & 0xFFFFFFFF)):
            return "Bad mask /%d for address %s" % (length, a["ip"])
        for other in sorted(self.running["interfaces"], key=sort_key):
            if other == name:
                continue
            n = iface_net(self.running["interfaces"][other])
            if n and overlaps(network(ip, length), length, network(n[0], n[1]), n[1]):
                return "%% %s overlaps with %s" % (fmt_ip(network(ip, length)), long_name(other))
        ifc["ip"] = [a["ip"], a["mask"]]

    def h_no_ip_address(self, a):
        self._ifc()["ip"] = None

    # --- ip helper-address (servicios S1: relay DHCP) ---------------------------------
    def h_ip_helper(self, a):
        ifc, name = self._ifc(), self.ctx_iface
        if is_sub(name) and ifc["encap"] is None:
            return MSG_SUBIF_NO_ENCAP
        ifc.setdefault("helpers", [])
        if a["addr"] not in ifc["helpers"]:
            ifc["helpers"].append(a["addr"])

    def h_no_ip_helper(self, a):
        ifc = self._ifc()
        if "addr" in a:
            if a["addr"] in ifc.get("helpers", []):
                ifc["helpers"].remove(a["addr"])
        else:
            ifc["helpers"] = []

    def _set_encap(self, vid, native):
        name = self.ctx_iface
        for other in subifs_of(self.running, parent(name)):
            o = self.running["interfaces"][other]
            if other != name and o["encap"] == vid:
                return ("Configuration of multiple subinterfaces of the same main interface with the same "
                        "VID (%d) is not permitted.\nThis VID is already configured on %s."
                        % (vid, long_name(other)))
            if other != name and native and o["native"]:
                return "%% Native VLAN already configured on %s" % long_name(other)
        ifc = self._ifc()
        ifc["encap"], ifc["native"] = vid, native

    def h_encapsulation(self, a):
        return self._set_encap(a["vid"], False)

    def h_encapsulation_native(self, a):
        return self._set_encap(a["vid"], True)

    def h_no_encapsulation(self, a):
        ifc = self._ifc()
        ifc["encap"], ifc["native"], ifc["ip"] = None, False, None   # IOS quita también la IP

    # ======================================================================
    # OSPF / HSRP: comandos en ios_common.l3cmds; aquí lo propio del router
    # ======================================================================
    def p_ifaces(self):
        out = self.backend.proto_ifaces(self.running)
        for i in out:
            i["up"] = iface_state(self.running, self.runtime, i["name"])[1]
        return out

    def p_targets(self):
        return [self._ifc()]

    def p_name(self, a):
        name = a.get("port")
        return name if name is not None and self._iface_exists(name) else None

    def p_long(self, name):
        return long_name(name)

    def p_live(self, argv, fmt):
        return self._live_show(argv, fmt)

    def proto_script(self):
        return self.backend.proto_script(self.running)


hooks.register(dict(TREES, do=DO_TREE), IOSRouterSession)
