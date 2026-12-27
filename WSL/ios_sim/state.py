"""Estado del switch: running-config / startup-config en JSON (uno por switch).

La configuración es un dict simple y serializable:
{
  "hostname": "Switch",
  "vlans": {"1": {"name": "default"}, "10": {"name": "VENTAS"}, ...},
  "interfaces": {"Fa0/1": {"description": "", "shutdown": false, "mode": null,
                            "access_vlan": 1, "trunk_allowed": "1-4094",
                            "native_vlan": 1}, ...}
}
El estado de tiempo de ejecución (enlaces arriba/abajo, tabla MAC) va aparte en
`Runtime` y no se guarda en disco: lo aporta el backend (cables reales).

Hito 7a (CCNA 2): "stp": {"mode": "pvst"|"rapid-pvst", "priority": {"10": 4096}} y por
interfaz "portfast", "bpduguard" y "port_security" (ver default_port_security).
"""
import os
import re

from .interfaces import PORTS
from .basic import default_basic
from . import vlanlist
from ios_common.basic import normalize_basic
from ios_common.store import JsonStore, atomic_write as _atomic_write, clone  # noqa: F401

DEFAULT_VLANS = {
    1: "default",
    1002: "fddi-default",
    1003: "token-ring-default",
    1004: "fddinet-default",
    1005: "trnet-default",
}
UNSUPPORTED_VLANS = (1002, 1003, 1004, 1005)   # act/unsup, no pasan tráfico
PROTECTED_VLANS = tuple(DEFAULT_VLANS)          # no se pueden borrar ni renombrar


STP_DEFAULT_PRIORITY = 32768


def default_port_security():
    """switchport port-security (hito 7a). Valores por defecto de un 2960."""
    return {
        "enabled": False,
        "maximum": 1,
        "violation": "shutdown",     # shutdown | restrict | protect
        "sticky": False,             # mac-address sticky
        "sticky_macs": [],           # [[vlan, "hhhh.hhhh.hhhh"]] aprendidas (van a la running-config)
        "static_macs": [],           # [[vlan, "hhhh.hhhh.hhhh"]] mac-address H.H.H
    }


def default_stp():
    # explicit: 'spanning-tree mode pvst' tecleado; disabled: VLAN con 'no spanning-tree vlan'
    return {"mode": "pvst", "priority": {}, "explicit": False, "disabled": []}


def default_interface():
    return {
        "description": "",
        "shutdown": False,
        "mode": None,            # None = dynamic auto (actúa como acceso)
        "access_vlan": 1,
        "trunk_allowed": vlanlist.ALL,
        "native_vlan": 1,
        "portfast": False,       # hito 7a: spanning-tree portfast
        "bpduguard": False,      # hito 7a: spanning-tree bpduguard enable
        "port_security": default_port_security(),
        "routed": False,         # no switchport (3560)
        "ip": None,
        "mask": None,
        "helpers": [],
        "encap": None,           # switchport trunk encapsulation dot1q (3560)
        "speed": "auto",
        "duplex": "auto",
        "cdp": True,
        "channel_group": None,
        "channel_mode": None,
    }


L3_DEFAULTS = {"logging_hosts": [], "ntp_servers": [], "ip_routing": False, "routes": [], "cdp_run": True, "ssh_bits": 0, "ssh_version": None, "ospf": {}}


def default_config(hostname="Switch"):
    cfg = {
        "hostname": hostname,
        "vlans": {str(v): {"name": n} for v, n in DEFAULT_VLANS.items()},
        "interfaces": {p: default_interface() for p in PORTS},
        "stp": default_stp(),
    }
    cfg.update(clone(L3_DEFAULTS))
    cfg.update(default_basic())          # hito 6.3b: enable, lineas, banner, SVI...
    return cfg


def default_vlan_name(vid):
    return "VLAN%04d" % vid


def vlan_ids(cfg):
    return sorted(int(v) for v in cfg["vlans"])


def active_vlans(cfg):
    """VLANs que existen y pasan tráfico (sin 1002-1005)."""
    return set(vlan_ids(cfg)) - set(UNSUPPORTED_VLANS)


def port_membership(cfg, port):
    """Pertenencia deseada del puerto en el bridge Linux.

    Devuelve {vid: 'untagged' | 'tagged'}; 'untagged' implica PVID.
    """
    ifc = cfg["interfaces"][port]
    if ifc.get("routed") or ifc.get("channel_group"):
        return {}                                   # enrutado o miembro de un bond: fuera de br0
    existing = active_vlans(cfg)
    if ifc["mode"] == "trunk":
        allowed = set(vlanlist.expand(ifc["trunk_allowed"])) & existing
        member = {v: "tagged" for v in allowed}
        if ifc["native_vlan"] in allowed:
            member[ifc["native_vlan"]] = "untagged"
        return member
    vid = ifc["access_vlan"]
    return {vid: "untagged"} if vid in existing else {}


def normalize(cfg):
    """Completa campos que falten (archivos viejos o editados a mano)."""
    base = default_config(cfg.get("hostname", "Switch"))
    base["vlans"].update(cfg.get("vlans", {}))
    for p, ifc in cfg.get("interfaces", {}).items():
        if re.fullmatch(r"Po[0-9]{1,2}", p):
            base["interfaces"][p] = default_interface()
        if p in base["interfaces"]:
            ps = base["interfaces"][p]["port_security"]
            ps.update(ifc.get("port_security") or {})
            base["interfaces"][p].update({k: v for k, v in ifc.items() if k != "port_security"})
            base["interfaces"][p]["port_security"] = ps
    for k in L3_DEFAULTS:
        if k in cfg:
            base[k] = clone(cfg[k])
    if "model" in cfg:
        base["model"] = cfg["model"]
    stp = cfg.get("stp") or {}
    base["stp"]["mode"] = stp.get("mode", "pvst")
    base["stp"]["priority"].update(stp.get("priority") or {})
    base["stp"]["explicit"] = bool(stp.get("explicit"))
    base["stp"]["disabled"] = list(stp.get("disabled") or [])
    normalize_basic(base, cfg)                      # hito 6.3b (ios_common)
    for vid, svi in cfg.get("svis", {}).items():
        base["svis"].setdefault(vid, {"ip": None, "mask": None, "shutdown": True, "description": ""}).update(svi)
    return base


class Runtime:
    """Estado vivo (no persistente): enlace físico por puerto y tabla MAC."""

    def __init__(self):
        self.links = {p: False for p in PORTS}
        self.macs = []          # [{"vlan": 10, "mac": "0200.0000.1001", "port": "Fa0/1"}]
        # hito 7a
        self.err_disabled = {}  # {"Fa0/1": "psecure-violation" | "bpduguard"}
        self.psec = {}          # {"Fa0/1": {"learned": [[vlan, mac]], "violations": 0,
                                #            "last": [vlan, mac] | None, "counter": 0}}
        self.ec = None          # estado de los bonds (etherchannel.parse_status; None = simulado)
        self.stp = None         # volcado de /sys/class/net/br0/{bridge,brif} (o None = simulado)

    def psec_of(self, port):
        return self.psec.setdefault(port, {"learned": [], "violations": 0, "last": None, "counter": 0})

    def port_up(self, cfg, port):
        """Puerto con cable, sin shutdown y sin err-disable."""
        return (self.links.get(port, False) and not cfg["interfaces"][port]["shutdown"]
                and port not in self.err_disabled)


class StateStore(JsonStore):
    """Guarda <dir>/<switch_id>.json con {"running": ..., "startup": ...} (ios_common.store)."""

    def load(self, switch_id):
        data = self.read(switch_id)
        if data is None:
            return {"running": default_config(), "startup": None}
        running = normalize(data.get("running") or default_config())
        startup = data.get("startup")
        return {"running": running, "startup": normalize(startup) if startup else None}


def export_path(store, switch_id):
    store.path(switch_id)                      # valida el nombre del switch
    return os.path.join(store.directory, switch_id + ".vlan")


def write_export(store, switch_id, text):
    """Guarda <dir>/<switch>.vlan (lo monta el switch en /ios_state, solo lectura)."""
    os.makedirs(store.directory, exist_ok=True)
    path = export_path(store, switch_id)
    try:
        with open(path, encoding="utf-8") as fh:
            if fh.read() == text:
                return path          # sin cambios: no reescribir
    except FileNotFoundError:
        pass
    _atomic_write(path, text)
    return path
