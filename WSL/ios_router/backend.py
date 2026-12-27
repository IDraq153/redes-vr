"""Backend: traduce el estado IOS del router a comandos Linux (iproute2).

Como en ios_sim, el backend NO ejecuta nada: devuelve listas de argv (modo
simulado). `RecordingExecutor` / `DockerExecExecutor` vienen de
ios_common/executors.py (los mismos que usa ios_sim).

Traducción:
  interfaz física Gi0/N      -> ethN+1: ip link set up|down, ip addr replace/del
  subinterfaz Gi0/N.S dot1Q V-> ip link add link ethX name ethX.S type vlan id V
  encapsulation dot1Q V native -> la IP va directo en ethX (tramas sin etiqueta)
  ip route                   -> ip route replace|del (solo la mejor ruta instalable)
  arranque                   -> sysctl -w net.ipv4.ip_forward=1
                                (+ ip route del default dev eth0: aísla la gestión de Docker)
  router ospf                -> solo estado; con frr_ospf=True se traduce a vtysh (frr.py)
  (hito 7a)
  interface loopback N       -> ip link add name loN type dummy + up + ip addr (no depende de cables)
  shutdown en Gi0/N          -> con InterfaceMap(cable_prefix="nic"): también
                                ip link set dev nicN down (el veth del cable: el equipo de
                                enfrente pierde la portadora); no shutdown -> nicN up
  no ip routing / ip routing -> sysctl -w net.ipv4.ip_forward=0|1; sin rutas S; ruta por
                                defecto = 'ip default-gateway' (el router actúa como host)
  ip helper-address S        -> relay DHCP: dnsmasq --port=0 --dhcp-relay=<IP de la interfaz>,S
                                (servicios S1; imagen redes-vr/router:1 = switch:1 + dnsmasq)

Requiere iproute2 (`ip link add ... type vlan`): imagen redes-vr/switch:1
(alpine + iproute2) o la imagen de FRR (también Alpine con iproute2).
"""
import re
import shlex

from .interfaces import InterfaceMap, is_sub, is_loop, parent, sort_key, long_name
from .ipv4 import cidr, fmt_ip
from .routing import static_routes, host_default_route
from .state import subifs_of
from . import frr
from . import acl, nat, dhcp
from ios_common import l3proto


class LinuxRouterBackend:
    def __init__(self, ifmap=None, mgmt_dev="eth0", drop_mgmt_default=True, frr_ospf=False,
                 kill_all=True):
        self.kill_all = kill_all        # False: varios routers en el mismo espacio de procesos
        self.ifmap = ifmap or InterfaceMap()
        self.mgmt_dev = mgmt_dev
        self.drop_mgmt_default = drop_mgmt_default
        self.frr_ospf = frr_ospf

    # --- nombres Linux -------------------------------------------------------
    def linux_dev(self, cfg, name):
        """Dispositivo Linux que lleva el tráfico de la interfaz IOS."""
        if is_sub(name) and cfg["interfaces"].get(name, {}).get("native"):
            return self.ifmap.dev(parent(name))
        return self.ifmap.dev(name)

    # --- modelo deseado por puerto físico ---------------------------------------
    def port_model(self, cfg, port):
        ifc = cfg["interfaces"][port]
        addrs = [cidr(*ifc["ip"])] if ifc["ip"] else []
        vlans = {}
        for name in subifs_of(cfg, port):
            s = cfg["interfaces"][name]
            if s["encap"] is None:
                continue                      # sin encapsulation no hay dispositivo VLAN
            if s["native"]:
                if s["ip"] and not s["shutdown"]:
                    addrs.append(cidr(*s["ip"]))
                continue
            vlans[self.ifmap.dev(name)] = {"vid": s["encap"], "up": not s["shutdown"],
                                           "addrs": [cidr(*s["ip"])] if s["ip"] else []}
        return {"dev": self.ifmap.dev(port), "up": not ifc["shutdown"], "addrs": addrs, "vlans": vlans}

    # --- OSPF (FRR) y HSRP (keepalived): ios_common.l3proto ----------------------------
    def proto_ifaces(self, cfg):
        """Interfaces con vista neutra para ios_common.l3proto."""
        out = []
        for name in sorted(cfg["interfaces"], key=sort_key):
            ifc = cfg["interfaces"][name]
            if is_sub(name) and ifc.get("encap") is None:
                continue
            ip = ifc.get("ip") or [None, None]
            shut = ifc["shutdown"] or (is_sub(name) and cfg["interfaces"][parent(name)]["shutdown"])
            out.append({"name": name, "long": long_name(name), "short": name, "cfg": ifc,
                        "dev": self.linux_dev(cfg, name), "ip": ip[0], "mask": ip[1], "shut": shut,
                        "loop": is_loop(name), "bw": 8000000 if is_loop(name) else 1000000})
        return out

    def proto_script(self, cfg):
        return l3proto.script(cfg, self.proto_ifaces(cfg))

    # --- comandos elementales ------------------------------------------------------
    @staticmethod
    def _link(dev, up):
        return ["ip", "link", "set", "dev", dev, "up" if up else "down"]

    def cable_link(self, port, up):
        """hito 7a: sube/baja el veth del cable (nicN) del puerto persistente; [] si no aplica."""
        dev = self.ifmap.cable_dev(port)
        return [self._link(dev, up)] if dev else []

    @staticmethod
    def forwarding(on):
        return ["sysctl", "-w", "net.ipv4.ip_forward=%d" % (1 if on else 0)]

    @staticmethod
    def _addr_diff(dev, old, new):
        cmds = [["ip", "addr", "del", a, "dev", dev] for a in old if a not in new]
        cmds += [["ip", "addr", "replace", a, "brd", "+", "dev", dev] for a in new if a not in old]
        return cmds

    def _diff_port(self, old, new, clean=False):
        """old=None: el ethX acaba de aparecer (cable nuevo) o se arranca (clean=True)."""
        dev, cmds = new["dev"], []
        ov = old["vlans"] if old else {}
        for d in sorted(ov):
            if d not in new["vlans"] or new["vlans"][d]["vid"] != ov[d]["vid"]:
                cmds.append(["ip", "link", "del", "dev", d])
        if old is None:
            cmds.append(["ip", "-4", "addr", "flush", "dev", dev])   # una sola fuente de verdad
        if old is None or old["up"] != new["up"]:
            cmds.append(self._link(dev, new["up"]))
            port = self.ifmap.port_of_dev(dev)
            # hito 7a: el cable sigue a 'shutdown'. Al arrancar/conectar solo hace falta si
            # está en shutdown (bridge_api/console_server ya suben nicN).
            if port and (old is not None or not new["up"]):
                cmds += self.cable_link(port, new["up"])
        cmds += self._addr_diff(dev, old["addrs"] if old else [], new["addrs"])
        for d in sorted(new["vlans"]):
            nv, o = new["vlans"][d], ov.get(d)
            if o is not None and o["vid"] != nv["vid"]:
                o = None
            if o is None:
                if clean:
                    cmds.append(["ip", "link", "del", "dev", d])     # restos de otra sesión
                cmds.append(["ip", "link", "add", "link", dev, "name", d, "type", "vlan", "id", str(nv["vid"])])
            if o is None or o["up"] != nv["up"]:
                cmds.append(self._link(d, nv["up"]))
            cmds += self._addr_diff(d, o["addrs"] if o else [], nv["addrs"])
        return cmds

    # --- API (mismo espíritu que LinuxBridgeBackend de ios_sim) ---------------------
    # --- loopbacks (hito 7a): interfaces dummy, existen siempre ---------------------
    @staticmethod
    def loop_model(cfg, ifmap):
        out = {}
        for name in sorted((n for n in cfg["interfaces"] if is_loop(n)), key=sort_key):
            ifc = cfg["interfaces"][name]
            out[ifmap.dev(name)] = {"up": not ifc["shutdown"], "addrs": [cidr(*ifc["ip"])] if ifc["ip"] else []}
        return out

    def _diff_loops(self, old, new, clean=False):
        cmds = []
        for d in sorted(old):
            if d not in new:
                cmds.append(["ip", "link", "del", "dev", d])
        for d in sorted(new):
            n, o = new[d], old.get(d)
            if o is None:
                if clean:
                    cmds.append(["ip", "link", "del", "dev", d])         # restos de otra sesión
                cmds.append(["ip", "link", "add", "name", d, "type", "dummy"])
            if o is None or o["up"] != n["up"]:
                cmds.append(self._link(d, n["up"]))
            cmds += self._addr_diff(d, o["addrs"] if o else [], n["addrs"])
        return cmds

    def bootstrap(self, cfg, ports=None):
        cmds = [self.forwarding(cfg.get("ip_routing", True))]
        if self.drop_mgmt_default and self.mgmt_dev:
            cmds.append(["ip", "route", "del", "default", "dev", self.mgmt_dev])
        for port in (self.ifmap.physical if ports is None else ports):
            cmds += self._diff_port(None, self.port_model(cfg, port), clean=True)
        cmds += self._diff_loops({}, self.loop_model(cfg, self.ifmap), clean=True)
        if self.frr_ospf:
            cmds += frr.ospf_commands({"ospf": {}}, cfg, lambda n: self.linux_dev(cfg, n))
        elif self.proto_script(cfg):
            cmds += l3proto.commands("", self.proto_script(cfg))
        return cmds

    def attach_port(self, cfg, port):
        """Apareció ethX (cable conectado): aplica toda la config de ese puerto."""
        return self._diff_port(None, self.port_model(cfg, port))

    def reconcile(self, old_cfg, new_cfg, ports=None):
        cmds = []
        for port in (self.ifmap.physical if ports is None else ports):
            old, new = self.port_model(old_cfg, port), self.port_model(new_cfg, port)
            if old != new:
                cmds += self._diff_port(old, new)
        old_l, new_l = self.loop_model(old_cfg, self.ifmap), self.loop_model(new_cfg, self.ifmap)
        if old_l != new_l:
            cmds += self._diff_loops(old_l, new_l)
        if old_cfg.get("ip_routing", True) != new_cfg.get("ip_routing", True):
            cmds.append(self.forwarding(new_cfg.get("ip_routing", True)))
        if self.frr_ospf and old_cfg["ospf"] != new_cfg["ospf"]:
            cmds += frr.ospf_commands(old_cfg, new_cfg, lambda n: self.linux_dev(new_cfg, n))
        if not self.frr_ospf:
            cmds += l3proto.commands(self.proto_script(old_cfg), self.proto_script(new_cfg))
        return cmds

    # --- rutas estáticas ------------------------------------------------------------
    def kernel_routes(self, cfg, rt):
        """{prefijo: (argv_destino, puerto_físico | None)} de las rutas S instaladas (1 camino).

        Puerto None = la salida es una loopback (dummy, siempre existe). Con 'no ip routing'
        solo queda la ruta por defecto de 'ip default-gateway' (hito 7a).
        """
        out = {}
        host = host_default_route(cfg, rt)
        if host:
            out["default"] = (("via", host["nh"], "dev", self.linux_dev(cfg, host["out"])),
                              None if is_loop(host["out"]) else parent(host["out"]))
        for r in static_routes(cfg, rt):
            p = r["paths"][0]
            prefix = "default" if r["len"] == 0 else "%s/%d" % (fmt_ip(r["net"]), r["len"])
            spec = []
            if p["direct_nh"]:
                spec += ["via", p["direct_nh"]]
            spec += ["dev", self.linux_dev(cfg, p["out"])]
            if cfg.get("ospf") and r["distance"] >= 110:      # flotante: OSPF debe ganarle
                spec += ["metric", str(r["distance"] << 24)]
            out[prefix] = (tuple(spec), None if is_loop(p["out"]) else parent(p["out"]))
        return out

    @staticmethod
    def _metric(route):
        spec = list(route[0])
        return spec[spec.index("metric"):][:2] if "metric" in spec else []

    @staticmethod
    def routes_diff(old, new, present=None):
        """`present`: puertos con cable (None = todos). Sin cable, el kernel ya borró la ruta."""
        cmds = []
        for k in sorted(old):
            if k not in new and (present is None or old[k][1] is None or old[k][1] in present):
                cmds.append(["ip", "route", "del", k] + LinuxRouterBackend._metric(old[k]))
        for k in sorted(new):
            if old.get(k) != new[k]:
                if k in old and LinuxRouterBackend._metric(old[k]) != LinuxRouterBackend._metric(new[k]):
                    cmds.append(["ip", "route", "del", k] + LinuxRouterBackend._metric(old[k]))
                cmds.append(["ip", "route", "replace", k] + list(new[k][0]))
        return cmds

    # --- ip helper-address (servicios S1): relay DHCP con dnsmasq ------------------------
    RELAY_PIDFILE = "/tmp/relay.pid"
    RELAY_LOG = "/tmp/relay.log"

    def relay_plan(self, cfg):
        """[(ip_local, servidor)] de las interfaces con IP, encendidas y con helper."""
        pairs = []
        for name in sorted(cfg["interfaces"], key=sort_key):
            ifc = cfg["interfaces"][name]
            if not ifc.get("helpers") or not ifc.get("ip") or ifc.get("shutdown"):
                continue
            if is_sub(name) and ifc.get("encap") is None:
                continue
            for h in ifc["helpers"]:
                pairs.append((ifc["ip"][0], h))
        return pairs

    # --- dnsmasq: relay (ip helper-address) y servidor (ip dhcp pool) en un solo proceso ----
    def service_key(self, cfg):
        """Cambia cuando hay que relanzar dnsmasq."""
        server = dhcp.dnsmasq_args(cfg)
        relay = self.relay_plan(cfg) if dhcp.get(cfg)["service"] else []
        return (relay, server)

    def relay_commands(self, cfg, force=False, between=None):
        """Mata el dnsmasq anterior (por PID) y lanza uno nuevo si hay helpers o pools.

        --port=0 (sin DNS), --except-interface=<gestión>; las respuestas del servidor
        remoto llegan unicast a la IP local (giaddr) y dnsmasq las entrega al cliente.
        `between`: guion a ejecutar con dnsmasq parado (clear ip dhcp binding).
        Va en segundo plano (setsid ... &) para que `docker exec` vuelva enseguida.
        """
        pairs, server = self.service_key(cfg)     # force: lo usa bootstrap (siempre emite)
        kill = ("[ -s {p} ] && kill $(cat {p}) 2>/dev/null; rm -f {p}; "
                "{ka}sleep 0.3; ").format(p=self.RELAY_PIDFILE,
                                         ka="killall -q dnsmasq 2>/dev/null; " if self.kill_all else "")
        if between:
            kill += between + " 2>/dev/null; "
        if not pairs and not server:
            return [["sh", "-c", kill + "true"]]
        args = ["dnsmasq", "-k", "--user=root", "--port=0",
                "--except-interface=%s" % (self.mgmt_dev or "eth0"),
                "--log-dhcp", "--log-facility=%s" % self.RELAY_LOG]
        args += ["--dhcp-relay=%s,%s" % p for p in pairs]
        args += server
        start = ("command -v dnsmasq >/dev/null || {{ echo 'sin dnsmasq: usar redes-vr/router:1' >&2; exit 1; }}; "
                 "setsid {a} </dev/null >>{log} 2>&1 & echo $! > {p}").format(
                     a=" ".join(shlex.quote(x) for x in args), log=self.RELAY_LOG, p=self.RELAY_PIDFILE)
        return [["sh", "-c", kill + start]]

    # --- ACL y NAT (nftables) -----------------------------------------------------------
    def filter_commands(self, old_cfg, new_cfg):
        """old_cfg=None: arranque (se aplica todo lo que haya)."""
        old_dev = (lambda n: self.linux_dev(old_cfg, n)) if old_cfg is not None else None
        new_dev = lambda n: self.linux_dev(new_cfg, n)
        old = acl.script(old_cfg, old_dev) if old_cfg is not None else None
        new = acl.script(new_cfg, new_dev)
        changed = old != new or (old is not None and old_cfg.get("acls") != new_cfg.get("acls"))
        filters = acl.commands(old_cfg, new_cfg, new_dev) if changed else []
        return filters + nat.commands(old_cfg, new_cfg, new_dev)

    def nat_alias_commands(self, cfg, port):
        """Cable nuevo: el flush del puerto borró los /32 de NAT; se vuelven a poner."""
        dev = self.ifmap.dev(port)
        mine = {(d, ip) for d, ip in nat.aliases(cfg, lambda n: self.linux_dev(cfg, n))
                if d.split(".")[0] == dev}
        return nat.alias_commands(set(), mine)

    # --- lectura del contenedor ---------------------------------------------------------
    @staticmethod
    def links_command():
        return ["ip", "-o", "link", "show"]

    def parse_links(self, text):
        """Salida de `ip -o link show` -> {puerto: enlace_arriba} (ignora ethX.S y eth0)."""
        links = {}
        for line in text.splitlines():
            m = re.match(r"^\d+:\s+([^:@\s]+)(?:@\S+)?:\s+<([^>]*)>", line)
            if not m:
                continue
            port = self.ifmap.port_of_dev(m.group(1))
            if port:
                links[port] = "LOWER_UP" in m.group(2).split(",")
        return links


from ios_common.executors import format_command, RecordingExecutor, DockerExecExecutor  # noqa: E402,F401
