"""Sesión de consola IOS de un switch: modos, despacho de comandos y efectos.

Uso mínimo:
    s = IOSSession("sw2")                 # estado en memoria, backend simulado
    print(s.prompt, end=""); out = s.execute("enable")
    cmds = s.drain_commands()             # argv Linux pendientes (bridge/ip)

`execute()` devuelve el texto que mostraría el switch (sin el prompt). El prompt
siguiente está en `s.prompt` (si hay una pregunta pendiente, como en
`copy run start`, el prompt es la pregunta).
"""
import os

from .backend import LinuxBridgeBackend
from .commands import TREES_BY_MODEL, HELP_HEADERS
from .interfaces import PORTS, long_name
from .parser import parse, help_query, format_help, tokenize
from . import show as S
from .state import (Runtime, StateStore, default_config, default_vlan_name, clone,
                    PROTECTED_VLANS, normalize, write_export)
from . import vlanlist
from . import basic as B
from . import l3 as L3
from .session_l3 import L3Mixin, SWITCHPORT_HANDLERS, MSG_ENCAP_AUTO
from .session_ops import OpsMixin
from .session_ec import EtherChannelMixin, NOT_ON_PORTCHANNEL
from . import etherchannel as EC
from ios_common import cdp, l3proto, l3show
from ios_common.l3cmds import L3ProtoMixin
from . import stp as STP
from . import portsec as PS
from . import psec_lock
from .interfaces import port_to_dev
from ios_common import macaddr
from ios_common.store import atomic_write
from ios_common.pipes import split_pipe as _split_pipe, apply_pipe as _apply_pipe
from ios_common.session import BasicSessionMixin

SUBMODES = ("config-if", "config-if-range", "config-vlan", "config-line", "config-svi",
            "config-router")
CONFIG_MODES = ("config",) + SUBMODES
MSG_CONFIG_I = "%SYS-5-CONFIG_I: Configured from console by console"
INVALID = "% Invalid input detected at '^' marker."


class IOSSession(L3ProtoMixin, EtherChannelMixin, L3Mixin, OpsMixin, BasicSessionMixin):
    def __init__(self, switch_id="sw1", store=None, backend=None, executor=None,
                 running=None, startup=None, link_aware=True, model=None):
        self.switch_id = switch_id
        self.store = StateStore(store) if isinstance(store, str) else store
        if running is None and self.store is not None:
            data = self.store.load(switch_id)
            running, startup = data["running"], data["startup"]
        self.running = normalize(running) if running else default_config()
        self.startup = startup
        # modelo: parámetro > guardado > nombre (mls* = 3560, el resto 2960)
        self.model = model or self.running.get("model") or ("3560" if switch_id.startswith("mls") else "2960")
        if self.model not in TREES_BY_MODEL:
            raise ValueError("modelo desconocido: %r" % self.model)
        self.running["model"] = self.model
        self.trees = TREES_BY_MODEL[self.model]
        self._init_ops()
        self.runtime = Runtime()
        self._psec_dirty = True          # primer sondeo: quitar bloqueos que sobren
        self._ec_sync()
        self.backend = backend or LinuxBridgeBackend()
        self.executor = executor
        # link_aware: solo se tocan las ethN con cable (en el laboratorio la ethN
        # existe solo mientras hay cable; al aparecer se aplica con set_link()).
        self.link_aware = link_aware
        self.mode = "user"
        self.ctx_ports = []
        self.ctx_vlans = []
        self.closed = False
        self.pending_input = ""       # texto a reescribir tras '?' (como IOS)
        self._pending = None          # (pregunta, callback) para [confirm]
        self._commands = []
        # hito 6.3b
        self.history = []             # 'show history' (esta sesion de consola)
        self.ctx_lines = []           # line con 0 / line vty: claves de cfg["lines"]
        self.ctx_svi = None           # interface vlan N
        self.clock_offset = 0.0       # 'clock set' (no se guarda, como un switch sin NTP)
        self._hidden = False          # la pregunta pendiente es una contraseña (sin eco)
        self.export()                 # 6.3: el switch real lee este archivo

    # --- propiedades ------------------------------------------------------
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
            "config-if-range": h + "(config-if-range)#",
            "config-vlan": h + "(config-vlan)#",
            "config-line": h + "(config-line)#",
            "config-svi": h + "(config-if)#",
            "config-router": h + "(config-router)#",
        }[self.mode]

    # --- comandos del backend -------------------------------------------
    def _emit(self, cmds):
        if not cmds:
            return
        self._commands.extend(cmds)
        if self.executor is not None:
            self.executor.run(cmds)

    def drain_commands(self):
        cmds, self._commands = self._commands, []
        return cmds

    def bootstrap(self):
        """Comandos para dejar el bridge igual que la running-config (al arrancar)."""
        cmds = self.backend.bootstrap(self.running, self._present_ports())
        if self._l3_key(self.running):
            cmds = cmds + [self.backend.l3_command(self.switch_id)]
        self._emit(cmds)
        return cmds

    def _present_ports(self):
        if not self.link_aware:
            return None
        return [p for p in PORTS if self.runtime.links[p]]

    def _save(self):
        if self.store is not None:
            self.store.save(self.switch_id, self.running, self.startup)
            self.export()

    def export(self):
        """Escribe <switch>.vlan (hito 6.3), <switch>.l3 (capa 3) y el anuncio CDP."""
        if self.store is None:
            return None
        text = self.backend.l3_text(self.running, self.switch_id)
        path = os.path.join(self.store.directory, self.switch_id + ".l3")
        if text or os.path.exists(path):
            os.makedirs(self.store.directory, exist_ok=True)
            atomic_write(path, text)
        script = self.proto_script()                 # OSPF/HSRP: lo ejecuta sw-vlan.sh
        proto = os.path.join(self.store.directory, self.switch_id + ".proto")
        if script or os.path.exists(proto):
            os.makedirs(self.store.directory, exist_ok=True)
            atomic_write(proto, script or l3proto.stop_script())
        cdp.publish(self.store.directory, self.switch_id, self.cdp_info())
        return write_export(self.store, self.switch_id, self.backend.export_text(self.running))

    def _factory(self):
        cfg = default_config()
        cfg["model"] = self.model
        return cfg

    def _l3_key(self, cfg):
        script = l3proto.script(cfg, self.p_ifaces(cfg)) if self.model == "3560" else ""
        return L3.export_core(cfg, self.switch_id) + ([script] if script else [])

    def _apply(self, before):
        """Cambió la running-config: exporta, guarda y emite los comandos Linux."""
        if self.running == before:
            return
        cmds = self.backend.reconcile(before, self.running, self._present_ports()) if "interfaces" in before else []
        old, new = self._l3_key(before), self._l3_key(self.running)
        self._save()                                  # los archivos antes de 'sw-vlan.sh l3'
        if old != new:
            cmds = cmds + [self.backend.l3_command(self.switch_id)]
        self._emit(cmds)

    def _proto_states(self):
        """{interfaz: protocolo} de SVI sin shutdown y puertos enrutados (para %LINEPROTO)."""
        out = {}
        for vid, sv in self.running["svis"].items():
            if not sv["shutdown"]:
                out["Vlan%s" % vid] = S.svi_state(self.running, self.runtime, int(vid))[1]
        return out

    def _proto_msgs(self, before):
        after = self._proto_states()
        return "\n".join("%%LINEPROTO-5-UPDOWN: Line protocol on Interface %s, changed state to %s"
                         % (n, after[n]) for n in sorted(after, key=lambda x: int(x[4:]))
                         if n in before and before[n] != after[n])

    # --- eventos físicos (los llama quien integre con el bridge) ----------
    def set_link(self, port, up):
        """Cable conectado/desconectado en `port`. Devuelve los mensajes %LINK."""
        was = self.runtime.links[port]
        if was == bool(up):
            return ""
        before = self._proto_states()
        msg = self._set_link(port, up)
        self._ec_sync()
        msg = "\n".join(m for m in (msg, self._proto_msgs(before)) if m)
        self._log(msg)
        return msg

    def _set_link(self, port, up):
        self.runtime.links[port] = bool(up)
        errdis = port in self.runtime.err_disabled
        if up and self.link_aware:
            self._emit(self.backend.attach_port(self.running, port, err_disabled=errdis))
        elif up and errdis:
            self._emit(self.backend.err_disable(port))            # sigue en err-disable (7a)
        if not up:
            PS.clear_dynamic(self.runtime, port)                  # IOS borra las dinámicas al caer
        if self.running["interfaces"][port]["shutdown"] or errdis:
            return ""
        state = "up" if up else "down"
        return ("%%LINK-3-UPDOWN: Interface %s, changed state to %s\n"
                "%%LINEPROTO-5-UPDOWN: Line protocol on Interface %s, changed state to %s"
                % (long_name(port), state, long_name(port), state))

    def sync_links(self, ip_link_text):
        """Aplica la salida de `ip -o link show master br0` (p. ej. al conectar la consola)."""
        found = self.backend.parse_links(ip_link_text)
        msgs = [self.set_link(p, found.get(p, False)) for p in PORTS]
        return "\n".join(m for m in msgs if m)

    def update_mac_table(self, fdb_text):
        """Tabla MAC del bridge (`bridge fdb show br br0`). Hito 7a: también alimenta el
        port security (aprende, sticky, violaciones). Devuelve los mensajes de consola."""
        self.runtime.macs = self.backend.parse_fdb(fdb_text)
        if self.backend.psec_mode != "nft":
            return ""                       # las violaciones las detecta psec_poll_apply
        return self._psec_events([(e["port"], e["vlan"], e["mac"], 1) for e in self.runtime.macs])

    def update_port_security(self, nft_text):
        """Estado de nftables (`backend.psec_status_command()`): MAC de cada set y tramas
        descartadas. Devuelve los mensajes de consola (violaciones)."""
        status = self.backend.parse_psec_status(nft_text)
        events = []
        for port, st in sorted(status.items()):
            ifc = self.running["interfaces"][port]
            if not ifc["port_security"]["enabled"]:
                continue
            vlan = PS.port_vlan(ifc)
            events += [(port, vlan, mac, 1) for mac in st["macs"]]
            rt = self.runtime.psec_of(port)
            delta = st["drops"] - rt["counter"]
            rt["counter"] = st["drops"]
            if delta > 0:
                events.append((port, vlan, None, delta))      # violación (MAC desconocida)
        return self._psec_events(events)

    # --- port security en vivo (sondeo periódico y antes de 'show port-security') -------
    def psec_detect_apply(self, text):
        """Salida de psec_lock.detect_argv(). -> "nft" | "lock" | "none" | None (no se pudo)."""
        mode = psec_lock.parse_detect(text)
        if mode:
            self.backend.psec_mode = mode
            self._psec_dirty = True
        return mode

    def psec_poll_argv(self):
        """argv que hay que leer del switch, o None si no hay nada que vigilar."""
        wanted = any(psec_lock.active(self.running, p) for p in PORTS)
        if not self.backend.psec or self.backend.psec_mode == "none" or not (wanted or self._psec_dirty):
            return None
        if self.backend.psec_mode == "lock":
            return psec_lock.state_argv(self.backend.bridge)
        return self.backend.psec_status_command() if wanted else None

    def psec_poll_apply(self, text):
        """Aplica la salida de psec_poll_argv(); emite comandos y devuelve los mensajes."""
        if self.backend.psec_mode != "lock":
            return self.update_port_security(text)
        if "##fdb" not in (text or ""):
            return ""
        ports, fdb = psec_lock.parse_state(text, self.backend.bridge)
        msg = self._psec_events(psec_lock.events(self.running, self.runtime, ports, fdb))
        self._emit(psec_lock.commands(self.running, self.runtime, ports, fdb))
        self._psec_dirty = any(psec_lock.active(self.running, p) for p in PORTS)
        return msg

    def _psec_events(self, events):
        before, msgs = clone(self.running), []
        for port, vlan, mac, count in events:
            if port in self.runtime.err_disabled:
                continue
            if mac is None:
                _, m = PS.violation(self.running, self.runtime, port, vlan, None, count)
            else:
                _, m = PS.learn(self.running, self.runtime, port, vlan, mac)
            if m:
                self._emit(self.backend.err_disable(port))
            msgs += m
        if self.running != before:                       # sticky -> running-config
            self._emit(self.backend.reconcile(before, self.running, self._present_ports()))
            self._save()
        return "\n".join(msgs)

    def update_stp(self, dump_text):
        """Volcado de sysfs (`backend.stp_read_command()`) para show spanning-tree.
        BPDU guard: un puerto con guard que el kernel deshabilitó pasa a err-disable."""
        self.runtime.stp = self.backend.parse_stp(dump_text)
        msgs = []
        if not self.runtime.stp:
            return ""
        for port in PORTS:
            p = self.runtime.stp["ports"].get(port_to_dev(port))
            ifc = self.running["interfaces"][port]
            if (p and ifc["bpduguard"] and p["state"] == 0 and self.runtime.port_up(self.running, port)):
                self.runtime.err_disabled[port] = "bpduguard"
                self._emit(self.backend.err_disable(port))
                msgs += ["%%SPANTREE-2-BLOCK_BPDUGUARD: Received BPDU on port %s with BPDU Guard enabled. "
                         "Disabling port." % long_name(port),
                         "%%PM-4-ERR_DISABLE: bpduguard error detected on %s, putting %s in err-disable state"
                         % (port, port)]
        return "\n".join(msgs)

    # --- entrada principal ------------------------------------------------
    def execute(self, line):
        self.pending_input = ""
        if self.closed:
            return ""
        line = line.rstrip("\r\n")
        if self._pending:
            _, callback = self._pending
            self._pending = None
            self._hidden = False
            return callback(line.strip())
        if line.strip():
            self.history = (self.history + [line.strip()])[-20:]
        if line.rstrip().endswith("?"):
            text = line.rstrip()[:-1]
            self.pending_input = text
            return self._help(text)
        self._line = line
        before, protos = clone(self.running), self._proto_states()
        line, pipe = _split_pipe(line)                 # 'show run | include ...' (6.3b)
        out = self._dispatch(line)
        if pipe is not None:
            out = _apply_pipe(out, *pipe) if isinstance(pipe, tuple) else pipe
        self._apply(before)
        self._ec_sync()
        changed = self._proto_msgs(protos)
        if changed:
            out = "\n".join(m for m in (out, changed) if m)
        if line.split()[:1] and not line.lstrip().lower().startswith(("sh", "do")):
            self._log(out)
        return out

    def _dispatch(self, line):
        res = parse(self.trees[self.mode], line)
        if res.status == "empty":
            return ""
        if res.status != "ok" and self.mode in SUBMODES:
            g = parse(self.trees["config"], line)      # IOS acepta comandos globales en submodos
            if g.status == "ok":
                self.mode = "config"
                return self._run(g)
        if res.status == "ok":
            return self._run(res)
        return self._error(res, line)

    def _run(self, res):
        name = res.handler
        if self.mode in ("config-if", "config-if-range") and name in SWITCHPORT_HANDLERS:
            routed = [p for p in self.ctx_ports if self.running["interfaces"][p]["routed"]]
            if routed:
                return "Command rejected: %s is not a switching port." % long_name(routed[0])
        po = None
        if self.mode in ("config-if", "config-if-range") and self.ctx_ports[:1] and \
                self.ctx_ports[0].startswith("Po"):
            if name in NOT_ON_PORTCHANNEL:
                return " " * len(self.prompt) + "^\n" + INVALID
            po = self.ctx_ports[0]
            before = clone(self.running["interfaces"][po])
        if self.mode in ("config-if", "config-if-range") and name.startswith(
                ("if_ospf", "no_if_ospf", "hsrp", "no_hsrp")):
            err = self._routed_only()
            if err:
                return err
        out = getattr(self, "h_" + name)(res.args)
        if po is not None:
            self._propagate(po, before)
        return out or ""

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

    def _help(self, text):
        status, payload = help_query(self.trees[self.mode], text)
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

    # ======================================================================
    # OSPF / HSRP (3560): comandos en ios_common.l3cmds
    # ======================================================================
    def p_ifaces(self, cfg=None):
        cfg = self.running if cfg is None else cfg
        out = []

        def add(name, dev, short, ifc, shut, up, bw):
            out.append({"name": name, "long": L3.ios_name(name), "short": short, "dev": dev, "cfg": ifc,
                        "ip": ifc.get("ip"), "mask": ifc.get("mask"), "shut": shut, "up": up,
                        "bw": bw, "loop": False})
        for vid in sorted(int(v) for v in cfg["svis"]):
            sv = cfg["svis"][str(vid)]
            add("Vlan%d" % vid, "vlan%d" % vid, "Vlan%d" % vid, sv, sv["shutdown"],
                S.svi_state(cfg, self.runtime, vid) == ("up", "up"), 1000000)
        for p in PORTS:
            ifc = cfg["interfaces"][p]
            if ifc["routed"]:
                add(p, port_to_dev(p), p, ifc, ifc["shutdown"], self.runtime.port_up(cfg, p),
                    1000000 if p.startswith("Gi") else 100000)
        return out

    def p_targets(self):
        if self.mode == "config-svi":
            return [self._svi()]
        return [ifc for _, ifc in self._ifcs()]

    def p_name(self, a):
        if "svi" in a:
            name = "Vlan%d" % a["svi"]
            return name if str(a["svi"]) in self.running["svis"] else None
        return a.get("port")

    def p_long(self, name):
        return L3.ios_name(name)

    def p_live(self, argv, fmt):
        pipe = _split_pipe(self._line)[1]
        render = (lambda out: _apply_pipe(fmt(out), *pipe)) if isinstance(pipe, tuple) else fmt
        self._job = {"kind": "show", "argv": argv, "timeout": 8, "format": render}
        return ""

    def _marker_at(self, column):
        return " " * (len(self.prompt) + column) + "^\n" + INVALID + "\n"

    def proto_script(self):
        return l3proto.script(self.running, self.p_ifaces()) if self.model == "3560" else ""

    def h_show_ip_route(self, a):
        return self._route_show(None)

    def h_show_ip_route_ospf(self, a):
        return self._route_show("ospf")

    def _route_show(self, which):
        cfg, rt = self.running, self.runtime
        if l3proto.process(cfg)[1] is None:
            return "" if which == "ospf" else L3.show_ip_route(cfg, rt)
        names = {i["dev"]: i["long"] for i in self.p_ifaces()}
        return self.p_live(l3show.ospf_argv(("route", "rtype")), lambda out: L3.show_ip_route(
            cfg, rt, l3show.ospf_routes(l3show.sections(out), names), which))

    # ======================================================================
    # Manejadores EXEC
    # ======================================================================
    def h_reload(self, a):
        def save(answer):
            low = answer.lower()
            if low in ("y", "yes"):
                self.startup = clone(self.running)
                self._save()
                text = "Building configuration...\n[OK]"
            elif low in ("n", "no"):
                text = ""
            else:
                self._ask("System configuration has been modified. Save? [yes/no]: ", save)
                return "% Please answer 'yes' or 'no'."
            self._ask("Proceed with reload? [confirm]", done)
            return text

        def done(answer):
            if answer.lower() not in ("", "y", "yes"):
                return ""
            before = self.running
            self.running = clone(self.startup) if self.startup else self._factory()
            self.running["model"] = self.model
            self._apply(before)
            self.log, self.stats_base = [], {}
            self.mode = "user"
            self.ctx_ports, self.ctx_vlans = [], []
            self.runtime.err_disabled.clear()            # hito 7a: el reinicio limpia err-disable
            self.runtime.psec.clear()
            return "\nPress RETURN to get started!"
        if self.ask_save_on_reload and self.running != (self.startup or self._factory()):
            return self._ask("System configuration has been modified. Save? [yes/no]: ", save)
        return self._ask("Proceed with reload? [confirm]", done)

    # --- show -----------------------------------------------------------
    def h_show_vlan_brief(self, a):
        return S.show_vlan_brief(self.running)

    def h_show_int_status(self, a):
        return S.show_interfaces_status(self.running, self.runtime)

    def h_show_ip_int_brief(self, a):
        return S.show_ip_interface_brief(self.running, self.runtime)

    def h_show_int_trunk(self, a):
        return S.show_interfaces_trunk(self.running, self.runtime)

    def h_show_mac(self, a):
        return S.show_mac_address_table(self.runtime, vlan=a.get("vid"), port=a.get("port"))

    def h_show_run(self, a):
        return S.show_running_config(self.running)

    def h_show_start(self, a):
        return S.show_startup_config(self.startup)

    # --- hito 7a: show ----------------------------------------------------------
    def h_show_stp(self, a):
        return STP.show_spanning_tree(self.running, self.runtime, a.get("vid"))

    def h_show_psec(self, a):
        return PS.show_port_security(self.running, self.runtime)

    def h_show_psec_int(self, a):
        return PS.show_port_security_interface(self.running, self.runtime, a["port"])

    def h_show_psec_addr(self, a):
        return PS.show_port_security_address(self.running, self.runtime)

    def h_show_int_switchport(self, a):
        return S.show_interfaces_switchport(self.running, self.runtime, a.get("port"))

    # --- hito 7a: spanning-tree global -------------------------------------------
    def h_stp_mode_pvst(self, a):
        self.running["stp"].update(mode="pvst", explicit=True)

    def h_stp_mode_default(self, a):
        self.running["stp"].update(mode="pvst", explicit=False)

    def h_stp_vlan_on(self, a):
        self.running["stp"]["disabled"] = sorted(set(self.running["stp"]["disabled"]) - set(a["vids"]))

    def h_stp_vlan_off(self, a):
        self.running["stp"]["disabled"] = sorted(set(self.running["stp"]["disabled"]) | set(a["vids"]))

    def h_stp_mode_rapid(self, a):
        self.running["stp"]["mode"] = "rapid-pvst"

    def _set_stp_priority(self, vids, prio):
        for vid in vids:
            if prio == STP.STP_DEFAULT_PRIORITY:
                self.running["stp"]["priority"].pop(str(vid), None)
            else:
                self.running["stp"]["priority"][str(vid)] = prio

    def h_stp_priority(self, a):
        if a["prio"] % STP.PRIORITY_STEP:
            return STP.MSG_PRIORITY
        self._set_stp_priority(a["vids"], a["prio"])

    def h_no_stp_priority(self, a):
        self._set_stp_priority(a["vids"], STP.STP_DEFAULT_PRIORITY)

    def h_stp_root_primary(self, a):
        """IOS lo convierte en 'priority 24576' (o 4096 menos que la raíz actual)."""
        self._set_stp_priority(a["vids"], self._root_priority(STP.ROOT_PRIMARY, a["vids"]))

    def h_stp_root_secondary(self, a):
        self._set_stp_priority(a["vids"], STP.ROOT_SECONDARY)

    def _root_priority(self, wanted, vids):
        snap = self.runtime.stp
        if snap and snap["bridge"]["root_id"] and snap["bridge"]["root_id"] != snap["bridge"]["bridge_id"]:
            root_prio = snap["bridge"]["root_id"][0]
            if root_prio <= wanted:
                return max(0, root_prio - STP.PRIORITY_STEP)
        return wanted

    # --- hito 7a: spanning-tree de interfaz ----------------------------------------
    def h_portfast(self, a):
        msgs = []
        for p, ifc in self._ifcs():
            ifc["portfast"] = True
            msgs.append(STP.MSG_PORTFAST % long_name(p))
        return "\n".join(msgs)

    def h_no_portfast(self, a):
        for _, ifc in self._ifcs():
            ifc["portfast"] = False

    def h_bpduguard(self, a):
        for _, ifc in self._ifcs():
            ifc["bpduguard"] = True

    def h_no_bpduguard(self, a):
        for _, ifc in self._ifcs():
            ifc["bpduguard"] = False

    # --- hito 7a: port security ------------------------------------------------------
    def _psec_ports(self):
        """[(puerto, ifc, ps)] de los puertos que aceptan port-security + mensajes de rechazo."""
        ok, msgs = [], []
        for p, ifc in self._ifcs():
            if ifc["mode"] is None:
                msgs.append(PS.rejected_dynamic(p))
            else:
                ok.append((p, ifc, ifc["port_security"]))
        return ok, msgs

    def h_psec(self, a):
        ok, msgs = self._psec_ports()
        for _, _, ps in ok:
            ps["enabled"] = True
        return "\n".join(msgs)

    def h_no_psec(self, a):
        for p, ifc in self._ifcs():
            ifc["port_security"]["enabled"] = False
            PS.clear_dynamic(self.runtime, p)

    def h_psec_max(self, a):
        ok, msgs = self._psec_ports()
        for p, ifc, ps in ok:
            configured = len(ps["static_macs"]) + len(ps["sticky_macs"])
            if a["max"] < configured:
                msgs.append("Maximum is less than number of currently secured mac-addresses.")
                continue
            ps["maximum"] = a["max"]
        return "\n".join(msgs)

    def h_no_psec_max(self, a):
        for _, ifc in self._ifcs():
            ifc["port_security"]["maximum"] = 1

    def _violation(self, mode):
        ok, msgs = self._psec_ports()
        for _, _, ps in ok:
            ps["violation"] = mode
        return "\n".join(msgs)

    def h_psec_violation_protect(self, a):
        return self._violation("protect")

    def h_psec_violation_restrict(self, a):
        return self._violation("restrict")

    def h_psec_violation_shutdown(self, a):
        return self._violation("shutdown")

    def h_no_psec_violation(self, a):
        for _, ifc in self._ifcs():
            ifc["port_security"]["violation"] = "shutdown"

    def _add_secure_mac(self, mac, key):
        ok, msgs = self._psec_ports()
        if not macaddr.is_unicast(mac):
            return "Invalid MAC address: multicast/broadcast address not allowed."
        for p, ifc, ps in ok:
            entries = PS.secure_entries(ifc, self.runtime.psec.get(p))
            configured = [e for e in entries if e[2] != "SecureDynamic"]
            if any(e[1] == mac for e in configured):
                continue
            if len(configured) >= ps["maximum"]:
                msgs.append("Total secure mac-addresses on interface %s has reached maximum limit."
                            % long_name(p))
                continue
            ps[key].append([PS.port_vlan(ifc), mac])
        return "\n".join(msgs)

    def h_psec_mac(self, a):
        return self._add_secure_mac(a["mac"], "static_macs")

    def h_psec_sticky_mac(self, a):
        for _, _, ps in self._psec_ports()[0]:
            ps["sticky"] = True
        return self._add_secure_mac(a["mac"], "sticky_macs")

    def h_no_psec_mac(self, a):
        for _, ifc in self._ifcs():
            ps = ifc["port_security"]
            for key in ("static_macs", "sticky_macs"):
                ps[key] = [e for e in ps[key] if e[1] != a["mac"]]

    def h_psec_sticky(self, a):
        """Las dinámicas ya aprendidas pasan a sticky (como IOS)."""
        ok, msgs = self._psec_ports()
        for p, _, ps in ok:
            ps["sticky"] = True
            st = self.runtime.psec_of(p)
            ps["sticky_macs"] += st["learned"]
            st["learned"] = []
        return "\n".join(msgs)

    def h_no_psec_sticky(self, a):
        """Las sticky pasan a dinámicas (salen de la running-config)."""
        for p, ifc in self._ifcs():
            ps = ifc["port_security"]
            st = self.runtime.psec_of(p)
            st["learned"] += ps["sticky_macs"]
            ps["sticky"], ps["sticky_macs"] = False, []

    # ======================================================================
    # Configuración global
    # ======================================================================
    def h_end(self, a):
        self.mode = "priv"
        self.ctx_ports, self.ctx_vlans, self.ctx_lines, self.ctx_svi = [], [], [], None
        return MSG_CONFIG_I

    def h_exit_config(self, a):
        if self.mode == "config":
            return self.h_end(a)
        self.mode = "config"
        self.ctx_ports, self.ctx_vlans, self.ctx_lines, self.ctx_svi = [], [], [], None

    def h_do(self, a):
        text = a["line"]
        res = parse(self.trees["do"], text)
        if res.status == "ok":
            return self._run(res)
        return self._error(res, text, offset=a["_pos"]["line"])

    def h_hostname(self, a):
        name = a["name"]
        if not (name[0].isalpha() and all(c.isalnum() or c == "-" for c in name)) or len(name) > 63:
            return "% Hostname contains one or more illegal characters."
        self.running["hostname"] = name

    def h_no_hostname(self, a):
        self.running["hostname"] = "Switch"

    def _ensure_vlan(self, vid):
        if str(vid) not in self.running["vlans"]:
            self.running["vlans"][str(vid)] = {"name": default_vlan_name(vid)}

    def h_vlan(self, a):
        for vid in a["vids"]:
            self._ensure_vlan(vid)
        self.ctx_vlans = list(a["vids"])
        self.mode = "config-vlan"

    def h_no_vlan(self, a):
        msgs = []
        for vid in a["vids"]:
            if vid in PROTECTED_VLANS:
                msgs.append("%% Default VLAN %d may not be deleted." % vid)
            else:
                self.running["vlans"].pop(str(vid), None)
        return "\n".join(msgs)

    def h_interface(self, a):
        self.ctx_ports = [a["port"]]
        self.mode = "config-if"

    def h_interface_range(self, a):
        self.ctx_ports = list(a["ports"])
        self.mode = "config-if-range"

    # ======================================================================
    # config-vlan
    # ======================================================================
    def h_vlan_name(self, a):
        msgs = []
        for vid in self.ctx_vlans:
            if vid in PROTECTED_VLANS:
                msgs.append("Default VLAN %d may not have its name changed." % vid)
            else:
                self.running["vlans"][str(vid)]["name"] = a["name"][:32]
        return "\n".join(msgs)

    def h_no_vlan_name(self, a):
        for vid in self.ctx_vlans:
            if vid not in PROTECTED_VLANS:
                self.running["vlans"][str(vid)]["name"] = default_vlan_name(vid)

    # ======================================================================
    # config-if / config-if-range
    # ======================================================================
    def _ifcs(self):
        return [(p, self.running["interfaces"][p]) for p in self.ctx_ports]

    def h_description(self, a):
        for _, ifc in self._ifcs():
            ifc["description"] = a["text"][:240]

    def h_no_description(self, a):
        for _, ifc in self._ifcs():
            ifc["description"] = ""

    def h_shutdown(self, a):
        msgs = []
        for p, ifc in self._ifcs():
            if ifc["shutdown"]:
                continue
            ifc["shutdown"] = True
            msgs.append("%%LINK-5-CHANGED: Interface %s, changed state to administratively down" % long_name(p))
            errdis = self.runtime.err_disabled.pop(p, None)      # hito 7a: shut/no shut recupera
            PS.clear_dynamic(self.runtime, p)
            if self.runtime.links.get(p) and not errdis:
                msgs.append("%%LINEPROTO-5-UPDOWN: Line protocol on Interface %s, changed state to down"
                            % long_name(p))
        return "\n".join(msgs)

    def h_no_shutdown(self, a):
        msgs = []
        for p, ifc in self._ifcs():
            if not ifc["shutdown"]:
                continue
            ifc["shutdown"] = False
            if self.backend.psec and ifc["port_security"]["enabled"]:
                # hito 7a: vacía las MAC dinámicas que aprendió nftables
                self._emit(self.backend.psec_port(port_to_dev(p), self.backend.psec_model(self.running, p)))
            if self.runtime.links.get(p):
                msgs.append("%%LINK-3-UPDOWN: Interface %s, changed state to up" % long_name(p))
                msgs.append("%%LINEPROTO-5-UPDOWN: Line protocol on Interface %s, changed state to up"
                            % long_name(p))
            else:
                msgs.append("%%LINK-3-UPDOWN: Interface %s, changed state to down" % long_name(p))
        return "\n".join(msgs)

    def h_mode_access(self, a):
        for _, ifc in self._ifcs():
            ifc["mode"] = "access"

    def h_mode_trunk(self, a):
        msgs = []
        for _, ifc in self._ifcs():
            if self.model == "3560" and ifc["encap"] is None:
                msgs.append(MSG_ENCAP_AUTO)
                continue
            ifc["mode"] = "trunk"
        return "\n".join(msgs)

    def h_no_mode(self, a):
        for _, ifc in self._ifcs():
            ifc["mode"] = None

    def h_access_vlan(self, a):
        vid = a["vid"]
        out = ""
        if str(vid) not in self.running["vlans"]:
            out = "%% Access VLAN does not exist. Creating vlan %d" % vid
            self._ensure_vlan(vid)
        for _, ifc in self._ifcs():
            ifc["access_vlan"] = vid
        return out

    def h_no_access_vlan(self, a):
        for _, ifc in self._ifcs():
            ifc["access_vlan"] = 1

    def _set_allowed(self, fn):
        for _, ifc in self._ifcs():
            current = set(vlanlist.expand(ifc["trunk_allowed"]))
            ifc["trunk_allowed"] = vlanlist.compress(fn(current))

    def h_allowed_set(self, a):
        self._set_allowed(lambda cur: set(a["vids"]))

    def h_allowed_add(self, a):
        self._set_allowed(lambda cur: cur | set(a["vids"]))

    def h_allowed_remove(self, a):
        self._set_allowed(lambda cur: cur - set(a["vids"]))

    def h_allowed_except(self, a):
        self._set_allowed(lambda cur: set(range(1, 4095)) - set(a["vids"]))

    def h_allowed_all(self, a):
        self._set_allowed(lambda cur: set(range(1, 4095)))

    def h_allowed_none(self, a):
        self._set_allowed(lambda cur: set())

    def h_native_vlan(self, a):
        for _, ifc in self._ifcs():
            ifc["native_vlan"] = a["vid"]

    def h_no_native_vlan(self, a):
        for _, ifc in self._ifcs():
            ifc["native_vlan"] = 1

    # ======================================================================
    # Hito 6.3b: show / exec básicos (manejadores comunes en ios_common.session)
    # ======================================================================
    def version_text(self):
        if self.model == "3560":
            return B.show_version_3560(self.hostname)
        return B.show_version(self.hostname, self.startup is not None)

    def flash_text(self):
        if self.model == "3560":
            return B.show_flash().replace("c2960-lanbasek9", "c3560-ipservicesk9")
        return B.show_flash()

    def h_show_interfaces(self, a):
        return S.show_interfaces(self.running, self.runtime, port=a.get("port"), svi=a.get("svi"),
                                 live=self.live_stats())

    # ======================================================================
    # Hito 6.3b: configuración global básica y config-line -> ios_common.session
    # ======================================================================
    def h_interface_vlan(self, a):
        vid = a["svi"]
        new = str(vid) not in self.running["svis"]
        self.running["svis"].setdefault(str(vid), {"ip": None, "mask": None, "shutdown": False, "description": ""})
        self.ctx_svi = str(vid)
        self.mode = "config-svi"
        if new:
            msg = "%%LINK-5-CHANGED: Interface Vlan%d, changed state to up" % vid
            if S.svi_state(self.running, self.runtime, vid)[1] == "up":
                msg += "\n%%LINEPROTO-5-UPDOWN: Line protocol on Interface Vlan%d, changed state to up" % vid
            return msg

    # ======================================================================
    # Hito 6.3b: interface vlan N (SVI). Se guarda la IP; aplicarla en el bridge = Fase 7.
    # ======================================================================
    def _svi(self):
        return self.running["svis"][self.ctx_svi]

    def h_svi_ip(self, a):
        err = self._check_address(a["ip"], a["mask"], "Vlan%s" % self.ctx_svi)
        if err:
            return err
        sv = self._svi()
        sv["ip"], sv["mask"] = a["ip"], a["mask"]

    def h_svi_no_ip(self, a):
        sv = self._svi()
        sv["ip"] = sv["mask"] = None

    def h_svi_shutdown(self, a):
        sv = self._svi()
        if sv["shutdown"]:
            return ""
        sv["shutdown"] = True
        n = self.ctx_svi
        return ("%%LINK-5-CHANGED: Interface Vlan%s, changed state to administratively down\n"
                "%%LINEPROTO-5-UPDOWN: Line protocol on Interface Vlan%s, changed state to down" % (n, n))

    def h_svi_no_shutdown(self, a):
        sv = self._svi()
        if not sv["shutdown"]:
            return ""
        sv["shutdown"] = False
        n = self.ctx_svi
        msg = "%%LINK-5-CHANGED: Interface Vlan%s, changed state to up" % n
        if S.svi_state(self.running, self.runtime, int(n))[1] == "up":
            msg += "\n%%LINEPROTO-5-UPDOWN: Line protocol on Interface Vlan%s, changed state to up" % n
        return msg

    def h_svi_description(self, a):
        self._svi()["description"] = a["text"][:240]

    def h_svi_no_description(self, a):
        self._svi()["description"] = ""

