"""Estado del router: running-config / startup-config en JSON (uno por router).

{
  "hostname": "Router",
  "interfaces": {
    "Gi0/0":    {"description": "", "shutdown": true, "ip": null},
    "Gi0/0.10": {"description": "", "shutdown": false, "ip": ["192.168.10.1", "255.255.255.0"],
                 "encap": 10, "native": false, "helpers": ["10.0.0.5"]},
    "Lo0":      {"description": "", "shutdown": false, "ip": ["1.1.1.1", "255.255.255.255"]}
  },
  "ip_routing": true,
  "routes": [{"net": "0.0.0.0", "mask": "0.0.0.0", "nh": "10.0.0.1", "iface": null, "distance": 1}],
  "ospf": {"1": {"router_id": null, "networks": [{"net": "192.168.10.0", "wild": "0.0.0.255", "area": "0"}],
                 "passive": ["Gi0/1"], "passive_default": false}}
}
Igual que en ios_sim: lo vivo (cable, MAC, contadores) va en `Runtime` y no se guarda.
StateStore hereda de ios_common.store.JsonStore (igual que ios_sim), con `normalize` propio.
Hito 6.4: la config incluye los campos básicos de ios_common.basic (enable secret, line...).
"""
from ios_common.basic import default_basic, normalize_basic
from ios_common.store import JsonStore, clone  # noqa: F401
from .interfaces import is_sub, is_loop, parent

DEFAULT_HOSTNAME = "Router"
# claves opcionales (ACL, NAT, DHCP, extras): solo existen si se configuran, así los
# ios_state/*.json anteriores siguen valiendo tal cual
OPTIONAL_KEYS = ("acls", "nat", "dhcp", "hosts", "logging_hosts", "ntp_servers", "rsa_bits",
                 "ssh_version", "ext")


def default_physical():
    return {"description": "", "shutdown": True, "ip": None,     # los routers arrancan en shutdown
            "helpers": []}                                    # servicios: ip helper-address


def default_subif():
    return {"description": "", "shutdown": False, "ip": None, "encap": None, "native": False,
            "helpers": []}


def default_loopback():
    """interface loopback N (hito 7a): nace up/up, como en IOS."""
    return {"description": "", "shutdown": False, "ip": None, "helpers": []}


def default_ospf():
    return {"router_id": None, "networks": [], "passive": [], "passive_default": False}


def default_config(ports, hostname=DEFAULT_HOSTNAME):
    cfg = {"hostname": hostname,
           "interfaces": {p: default_physical() for p in ports},
           "routes": [],
           "ospf": {},
           "ip_routing": True}            # hito 7a: 'no ip routing'

    cfg.update(default_basic())          # hito 6.4: enable, líneas, banner, usuarios...
    return cfg


def normalize(cfg, ports):
    """Completa campos que falten y descarta interfaces que el modelo no tiene."""
    base = default_config(ports, cfg.get("hostname", DEFAULT_HOSTNAME))
    if "ip_routing" in cfg:
        base["ip_routing"] = bool(cfg["ip_routing"])
    for name, ifc in cfg.get("interfaces", {}).items():
        if is_loop(name):
            d = default_loopback()
            d.update(ifc)
            base["interfaces"][name] = d
            continue
        if parent(name) not in ports:
            continue
        d = default_subif() if is_sub(name) else default_physical()
        d.update(ifc)
        base["interfaces"][name] = d
    for r in cfg.get("routes", []):
        e = {"net": None, "mask": None, "nh": None, "iface": None, "distance": 1}
        e.update(r)
        base["routes"].append(e)
    for pid, proc in cfg.get("ospf", {}).items():
        d = default_ospf()
        d.update(proc)
        base["ospf"][str(pid)] = d
    for key in OPTIONAL_KEYS:
        if key in cfg:
            base[key] = clone(cfg[key])
    return normalize_basic(base, cfg)


def subifs_of(cfg, port):
    return sorted((n for n in cfg["interfaces"] if is_sub(n) and parent(n) == port),
                  key=lambda n: int(n.split(".")[1]))


class Runtime:
    """Estado vivo (no persistente): cable por puerto físico, MAC y contadores."""

    def __init__(self, ports):
        self.links = {p: False for p in ports}
        self.macs = {}          # {'Gi0/0': '0201.0a00.0001'} (si se lee del contenedor)
        self.counters = {}      # {'Gi0/0': {'rx_packets': 0, 'rx_bytes': 0, ...}}


class StateStore(JsonStore):
    """<dir>/<router_id>.json con {"running": ..., "startup": ...} (ios_common.store).

    Switches y routers comparten la carpeta (~/redes-vr/ios_state): los ids difieren.
    """

    def load(self, node_id, ports):
        data = self.read(node_id)
        if data is None:
            return {"running": default_config(ports), "startup": None}
        running = normalize(data.get("running") or {}, ports)
        startup = data.get("startup")
        return {"running": running, "startup": normalize(startup, ports) if startup else None}
