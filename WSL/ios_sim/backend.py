"""Backend: traduce el estado IOS a comandos Linux (bridge con vlan_filtering).

El backend NO ejecuta nada: devuelve listas de argv (modo simulado). Quien lo use
decide cómo ejecutarlas: `RecordingExecutor` (pruebas) o `DockerExecExecutor`
(`docker exec <contenedor> ...`, sin shell).

Supuesto de base (igual que hoy en sw2 con sw-bridge.sh): cada ethN que aparece
se agrega a br0 con la pertenencia por defecto de Linux = VLAN 1 PVID untagged.

Hito 7a (CCNA 2):
  STP   stp="auto" (defecto): el STP del kernel se activa solo si la running-config tiene
        'spanning-tree mode rapid-pvst', 'spanning-tree vlan N priority P' o bpduguard
        (un 2960 nuevo deja br0 como hasta 6.4). stp="on"|"off" lo fuerza.
        stp_impl="kernel": ip link set dev br0 type bridge stp_state 1 priority P
                           forward_delay F max_age M; bridge link set dev ethN cost C guard on|off
        stp_impl="mstpd" : RSTP real con mstpd (mstpctl ...); requiere mstpd en la imagen.
  Port security (psec=True): tabla nftables 'bridge redesvr_ps' con un set por puerto
        (size = maximum, aprende con 'add @set'); si el set está lleno la trama se descarta
        y cuenta (contador que lee update_port_security). err-disable = ip link set down.
        psec_mode="lock" (kernel sin nftables bridge): ver psec_lock.py; aquí no se emite nada.
"""
import re

from ios_common import macaddr, sysfs
from .interfaces import PORTS, port_to_dev, dev_to_port
from .state import port_membership
from . import stp as STP
from . import l3 as L3
from . import etherchannel as EC
from .portsec import known_macs

LINUX_DEFAULT_MEMBERSHIP = {1: "untagged"}
PSEC_TABLE = "redesvr_ps"


class LinuxBridgeBackend:
    # STP 802.1D del kernel. (forward_delay, max_age) en centésimas de segundo (iproute2):
    # cortos de fábrica y en rapid-pvst (~8 s por puerto); 'spanning-tree mode pvst' tecleado = 15 s.
    TIMERS = {"fast": (400, 600), "classic": (1500, 2000)}

    def __init__(self, bridge="br0", stp="auto", stp_impl="kernel", psec=True):
        if stp not in ("auto", "on", "off") or stp_impl not in ("kernel", "mstpd"):
            raise ValueError("stp debe ser auto|on|off y stp_impl kernel|mstpd")
        self.bridge = bridge
        self.stp = stp
        self.stp_impl = stp_impl
        self.psec = psec
        self.psec_mode = "nft"      # "lock"/"none" tras psec_lock.detect (lo pone la sesión)

    # --- comandos elementales -------------------------------------------
    def _vlan_add(self, dev, vid, kind):
        cmd = ["bridge", "vlan", "add", "dev", dev, "vid", str(vid)]
        if kind == "untagged":
            cmd += ["pvid", "untagged"]
        return cmd

    def _vlan_del(self, dev, vid):
        return ["bridge", "vlan", "del", "dev", dev, "vid", str(vid)]

    def _link(self, dev, up):
        return ["ip", "link", "set", "dev", dev, "up" if up else "down"]

    def _diff(self, dev, old, new):
        cmds = [self._vlan_del(dev, v) for v in sorted(old) if v not in new]
        cmds += [self._vlan_add(dev, v, new[v]) for v in sorted(new) if old.get(v) != new[v]]
        return cmds

    # --- API --------------------------------------------------------------
    def bootstrap(self, cfg, ports=None):
        """Al arrancar: activa vlan_filtering y aplica la config a los puertos presentes."""
        cmds = [["ip", "link", "set", "dev", self.bridge, "type", "bridge", "vlan_filtering", "1"]]
        cmds += self.stp_global_diff(cfg if not self._stp_touched(cfg) else None, cfg,
                                     force=self.stp_active(cfg) and self._stp_touched(cfg))
        for port in (PORTS if ports is None else ports):
            cmds += self.attach_port(cfg, port)
        if self.psec and self.psec_mode == "nft" and any(self.psec_model(cfg, p) for p in PORTS):
            cmds.append(self._nft("delete", "table", "bridge", PSEC_TABLE))   # restos de otra sesión
            cmds += self.psec_base()
            for p in PORTS:
                cmds += self.psec_port(port_to_dev(p), self.psec_model(cfg, p))
        return cmds

    def attach_port(self, cfg, port, err_disabled=False):
        """Cuando aparece ethN (cable conectado): pasa de la VLAN 1 por defecto a la config."""
        dev = port_to_dev(port)
        cmds = self._diff(dev, LINUX_DEFAULT_MEMBERSHIP, port_membership(cfg, port))
        if cfg["interfaces"][port].get("routed"):
            cmds = []                               # lo configura sw-vlan.sh (archivo .l3)
        if cfg["interfaces"][port]["shutdown"] or err_disabled:
            cmds.append(self._link(dev, False))
        cmds += self.stp_port_diff(None, cfg, port)                  # hito 7a
        return cmds

    def reconcile(self, old_cfg, new_cfg, ports=None):
        """Comandos mínimos para pasar de old_cfg a new_cfg.

        `ports`: puertos cuyo ethN existe (con cable). None = todos.
        """
        cmds = []
        for port in (PORTS if ports is None else ports):
            dev = port_to_dev(port)
            cmds += self._diff(dev, port_membership(old_cfg, port), port_membership(new_cfg, port))
            was = old_cfg["interfaces"][port]["shutdown"]
            now = new_cfg["interfaces"][port]["shutdown"]
            if was != now:
                cmds.append(self._link(dev, not now))
        # hito 7a: STP (global + puertos con cable) y port security (todos: nftables
        # filtra por nombre de interfaz, no necesita que la ethN exista)
        cmds += self.stp_global_diff(old_cfg, new_cfg)
        stp_changed = self.stp_active(old_cfg) != self.stp_active(new_cfg)
        for port in (PORTS if ports is None else ports):
            cmds += self.stp_port_diff(None if stp_changed else old_cfg, new_cfg, port)
        cmds += self.psec_diff(old_cfg, new_cfg)
        for po in EC.channels(new_cfg):              # los bonds nuevos los monta sw-vlan.sh
            if po not in old_cfg["interfaces"]:
                continue
            dev = port_to_dev(po)
            cmds += self._diff(dev, port_membership(old_cfg, po), port_membership(new_cfg, po))
            now = new_cfg["interfaces"][po]["shutdown"]
            if old_cfg["interfaces"][po]["shutdown"] != now:
                cmds.append(self._link(dev, not now))
        return cmds

    # ======================================================================
    # Hito 7a: STP sobre el bridge Linux
    # ======================================================================
    def stp_active(self, cfg):
        if self.stp == "auto":
            if self.stp_impl == "mstpd" and not STP.customized(cfg):
                return False                        # mstpd no lo arranca el guion: al configurar
            return STP.enabled(cfg)
        return self.stp == "on"

    def _stp_touched(self, cfg):
        """False = STP de fábrica en modo auto: ya lo deja puesto sw-vlan.sh."""
        return self.stp != "auto" or STP.customized(cfg)

    def stp_global_model(self, cfg):
        if not self.stp_active(cfg):
            return None
        classic = cfg["stp"]["mode"] == "pvst" and cfg["stp"].get("explicit")
        return {"mode": cfg["stp"]["mode"], "priority": STP.linux_priority(cfg),
                "timers": self.TIMERS["classic" if classic else "fast"]}

    def stp_global_diff(self, old_cfg, new_cfg, force=False):
        """old_cfg=None: arranque. Sin STP activo en ninguno de los dos: []."""
        old = self.stp_global_model(old_cfg) if old_cfg is not None else None
        new = self.stp_global_model(new_cfg)
        if old == new and not (force and new):
            return []
        br = self.bridge
        if new is None:
            if old is None:
                return []
            cmds = [["mstpctl", "delbridge", br]] if self.stp_impl == "mstpd" else []
            return cmds + [["ip", "link", "set", "dev", br, "type", "bridge", "stp_state", "0"]]
        if self.stp_impl == "mstpd":
            cmds = []
            if old is None:
                cmds += [["ip", "link", "set", "dev", br, "type", "bridge", "stp_state", "1"],
                         ["mstpctl", "addbridge", br]]
            cmds += [["mstpctl", "setforcevers", br, "rstp" if new["mode"] == "rapid-pvst" else "stp"],
                     ["mstpctl", "settreeprio", br, "0", str(new["priority"] // STP.PRIORITY_STEP)]]
            return cmds
        fd, max_age = new["timers"]
        return [["ip", "link", "set", "dev", br, "type", "bridge", "stp_state", "1",
                 "priority", str(new["priority"]), "forward_delay", str(fd), "max_age", str(max_age)]]

    def stp_port_model(self, cfg, port):
        ifc = cfg["interfaces"][port]
        if not self.stp_active(cfg) or ifc.get("routed") or ifc.get("channel_group"):
            return None
        return {"cost": STP.port_cost(port), "edge": STP.is_edge(cfg, port),
                "guard": cfg["interfaces"][port]["bpduguard"]}

    def stp_port_diff(self, old_cfg, new_cfg, port):
        """old_cfg=None: el puerto acaba de aparecer (o cambió la activación del STP)."""
        new = self.stp_port_model(new_cfg, port)
        old = self.stp_port_model(old_cfg, port) if old_cfg is not None else None
        if new is None or old == new or (old is None and not self._stp_touched(new_cfg)):
            return []
        dev, br = port_to_dev(port), self.bridge
        if self.stp_impl == "kernel" and old is not None and (old["cost"], old["guard"]) == (new["cost"], new["guard"]):
            return []                               # el kernel no tiene puertos 'edge' (portfast)
        if self.stp_impl == "mstpd":
            yn = lambda b: "yes" if b else "no"
            return [["mstpctl", "setportpathcost", br, dev, str(new["cost"])],
                    ["mstpctl", "setportadminedge", br, dev, yn(new["edge"])],
                    ["mstpctl", "setportautoedge", br, dev, "no"],
                    ["mstpctl", "setbpduguard", br, dev, yn(new["guard"])]]
        # kernel 802.1D: sin puertos "edge" (portfast solo se muestra); BPDU guard sí
        cmd = ["bridge", "link", "set", "dev", dev, "cost", str(new["cost"])]
        if old is not None or new["guard"]:
            cmd += ["guard", "on" if new["guard"] else "off"]
        return [cmd]

    def stp_read_command(self):
        """Volcado de /sys/class/net/br0/{bridge,brif/*} en una llamada (show spanning-tree)."""
        return sysfs.dump_argv(STP.dump_globs(self.bridge))

    def parse_stp(self, text):
        return STP.parse_snapshot(text, self.bridge)

    # ======================================================================
    # Hito 7a: port security con nftables (familia bridge)
    # ======================================================================
    @staticmethod
    def _nft(*args):
        return ["nft"] + list(args)

    @staticmethod
    def psec_model(cfg, port):
        """None (sin port-security) o (maximum, violation, MACs conocidas de la config)."""
        ifc = cfg["interfaces"][port]
        ps = ifc["port_security"]
        if not ps["enabled"] or ifc.get("routed") or ifc.get("channel_group"):
            return None
        return (ps["maximum"], ps["violation"], tuple(sorted(known_macs(ifc))))

    def psec_base(self):
        """Tabla, mapa interfaz -> cadena y la cadena base en prerouting (idempotente)."""
        t = PSEC_TABLE
        return [self._nft("add", "table", "bridge", t),
                self._nft("add", "map", "bridge", t, "ports", "{", "type", "ifname", ":", "verdict", ";", "}"),
                self._nft("add", "chain", "bridge", t, "pre", "{", "type", "filter", "hook", "prerouting",
                          "priority", "-200", ";", "policy", "accept", ";", "}"),
                self._nft("flush", "chain", "bridge", t, "pre"),
                self._nft("add", "rule", "bridge", t, "pre", "iifname", "vmap", "@ports")]

    def psec_port(self, dev, model):
        """Reconstruye el set y la cadena ps_<dev> (vacía el aprendizaje dinámico)."""
        if self.psec_mode != "nft":
            return []
        t, name = PSEC_TABLE, "ps_" + dev
        elem = ["{", '"%s"' % dev, ":", "jump", name, "}"]
        if model is None:
            return [self._nft("delete", "element", "bridge", t, "ports", *elem),
                    self._nft("flush", "chain", "bridge", t, name),
                    self._nft("delete", "chain", "bridge", t, name),
                    self._nft("delete", "set", "bridge", t, name)]
        maximum, violation, macs = model
        cmds = [self._nft("add", "chain", "bridge", t, name),
                self._nft("flush", "chain", "bridge", t, name),
                self._nft("delete", "set", "bridge", t, name),
                self._nft("add", "set", "bridge", t, name, "{", "type", "ether_addr", ";",
                          "size", str(maximum), ";", "flags", "dynamic", ";", "}")]
        if macs:
            lin = [macaddr.to_linux(m) for m in macs]
            cmds.append(self._nft("add", "element", "bridge", t, name, "{", ", ".join(lin), "}"))
        cmds += [self._nft("add", "rule", "bridge", t, name, "ether", "saddr", "@" + name, "return"),
                 self._nft("add", "rule", "bridge", t, name, "add", "@" + name, "{", "ether", "saddr", "}",
                           "return"),
                 self._nft("add", "rule", "bridge", t, name, "counter", "drop"),     # violación
                 self._nft("add", "element", "bridge", t, "ports", *elem)]
        return cmds

    def psec_diff(self, old_cfg, new_cfg):
        if not self.psec or self.psec_mode != "nft":
            return []
        cmds = []
        had = any(self.psec_model(old_cfg, p) for p in PORTS)
        for p in PORTS:
            o, n = self.psec_model(old_cfg, p), self.psec_model(new_cfg, p)
            if o != n:
                if not had and not cmds:
                    cmds += self.psec_base()
                cmds += self.psec_port(port_to_dev(p), n)
        return cmds

    def psec_status_command(self):
        return self._nft("list", "table", "bridge", PSEC_TABLE)

    @staticmethod
    def parse_psec_status(text):
        """`nft list table bridge redesvr_ps` -> {"Fa0/1": {"macs": [...], "drops": N}}."""
        out, cur, kind = {}, None, None
        for raw in (text or "").splitlines():
            line = raw.strip()
            m = re.match(r"^(set|chain) ps_(eth\d+) \{", line)
            if m:
                kind, cur = m.group(1), dev_to_port(m.group(2))
                if cur:
                    out.setdefault(cur, {"macs": [], "drops": 0})
                continue
            if cur is None:
                continue
            if line == "}":
                cur = None
                continue
            if kind == "set" and line.startswith("elements"):
                for mac in re.findall(r"[0-9a-fA-F]{2}(?::[0-9a-fA-F]{2}){5}", line):
                    out[cur]["macs"].append(macaddr.to_ios(mac))
            elif kind == "set" and out[cur]["macs"] and re.match(r"^[0-9a-fA-F:, ]+\}?$", line):
                for mac in re.findall(r"[0-9a-fA-F]{2}(?::[0-9a-fA-F]{2}){5}", line):
                    out[cur]["macs"].append(macaddr.to_ios(mac))      # elementos en varias líneas
            elif kind == "chain":
                m = re.search(r"counter packets (\d+) bytes \d+ drop", line)
                if m:
                    out[cur]["drops"] = int(m.group(1))
        return out

    def err_disable(self, port):
        return [self._link(port_to_dev(port), False)]

    def export_text(self, cfg):
        """Archivo que lee sw-vlan.sh dentro del switch (hito 6.3).

        Una linea por puerto:  ethN VID:u|VID:t ... [down]   ('-' = sin VLAN).
        Lo genera SOLO ios_sim (unica fuente de verdad); el switch lo aplica
        cuando aparece la ethN (cable conectado), incluso tras redesplegar.
        """
        lines = ["# REDES-VR: generado por ios_sim, NO editar a mano.",
                 "# ethN VID:u (sin etiqueta = PVID) | VID:t (etiquetada) | down"]
        for port in EC.names(cfg):
            member = port_membership(cfg, port)
            toks = ["%d:%s" % (v, "u" if member[v] == "untagged" else "t")
                    for v in sorted(member)] or ["-"]
            ifc = cfg["interfaces"][port]
            if ifc["shutdown"] or (ifc["channel_group"] and not EC.compatible(cfg, port)):
                toks.append("down")
            lines.append("%s %s" % (port_to_dev(port), " ".join(toks)))
        return "\n".join(lines) + "\n"

    def links_command(self):
        """Lista las interfaces del contenedor: ethN (N>=1) presente = puerto con cable
        (incluye los enrutados, que no están en br0)."""
        return ["ip", "-o", "link", "show"]

    @staticmethod
    def parse_links(text):
        """Salida de `ip -o link show master br0` -> {puerto: enlace_arriba}."""
        links = {}
        for line in text.splitlines():
            m = re.match(r"^\d+:\s+(eth\d+)(?:@\S+)?:\s+<([^>]*)>", line)
            if not m:
                continue
            port = dev_to_port(m.group(1))
            if port:
                links[port] = "LOWER_UP" in m.group(2).split(",")
        return links

    # --- capa 3 y datos en vivo ---------------------------------------------------------
    def l3_text(self, cfg, switch_id):
        """Contenido de <switch>.l3 ('' = nada que aplicar)."""
        lines = L3.export_core(cfg, switch_id)
        model = self.stp_global_model(cfg)
        lines.append(("stp %d %d %d" % ((model["priority"],) + model["timers"])) if model else "stp off")
        return "\n".join(["# REDES-VR: generado por ios_sim, NO editar a mano."] + lines) + "\n"

    @staticmethod
    def l3_command(switch_id):
        return ["sh", "/sw-vlan.sh", "l3", switch_id]

    _STATS = ('for d in /sys/class/net/eth[1-9]* /sys/class/net/vlan*; do [ -d "$d" ] || continue; n=${d##*/}; '
              'echo "$n address $(cat $d/address)"; echo "$n carrier_changes $(cat $d/carrier_changes)"; '
              'for f in $d/statistics/*; do echo "$n ${f##*/} $(cat $f)"; done; done')

    def stats_command(self):
        return ["sh", "-c", self._STATS]

    @staticmethod
    def parse_stats(text):
        """'eth1 rx_packets 5' -> {"eth1": {"rx_packets": 5, "address": "0200.0000.0001"}}."""
        out = {}
        for line in (text or "").splitlines():
            p = line.split()
            if len(p) != 3:
                continue
            if p[1] == "address":
                out.setdefault(p[0], {})["address"] = macaddr.to_ios(p[2])
            elif p[2].isdigit():
                out.setdefault(p[0], {})[p[1]] = int(p[2])
        return out

    @staticmethod
    def neigh_command():
        return ["ip", "-4", "neigh", "show"]

    @staticmethod
    def parse_neigh(text):
        """'10.0.0.2 dev vlan10 lladdr aa:.. REACHABLE' -> [(ip, dev, mac_ios)]."""
        out = []
        for line in (text or "").splitlines():
            p = line.split()
            if "lladdr" in p and "dev" in p and p[-1] not in ("FAILED", "INCOMPLETE"):
                out.append((p[0], p[p.index("dev") + 1], macaddr.to_ios(p[p.index("lladdr") + 1])))
        return out

    @staticmethod
    def ec_status_command():
        return ["sh", "-c", EC.STATUS_SCRIPT]

    def fdb_command(self):
        return ["bridge", "fdb", "show", "br", self.bridge]

    @staticmethod
    def parse_fdb(text):
        """Salida de `bridge fdb show` -> entradas dinámicas de la tabla MAC."""
        entries = []
        for line in text.splitlines():
            parts = line.split()
            if len(parts) < 3 or parts[1] != "dev" or {"permanent", "self", "locked"} & set(parts):
                continue
            if not re.fullmatch(r"[0-9a-fA-F]{2}(:[0-9a-fA-F]{2}){5}", parts[0]):
                continue
            port = dev_to_port(parts[2])
            if port is None:
                continue
            vlan = 1
            if "vlan" in parts:
                vlan = int(parts[parts.index("vlan") + 1])
            hexmac = parts[0].replace(":", "").lower()
            mac = "%s.%s.%s" % (hexmac[0:4], hexmac[4:8], hexmac[8:12])
            entries.append({"vlan": vlan, "mac": mac, "port": port})
        return entries


from ios_common.executors import format_command, RecordingExecutor, DockerExecExecutor  # noqa: E402,F401
