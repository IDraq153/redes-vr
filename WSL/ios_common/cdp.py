"""CDP emulado, compartible entre switches y routers (solo biblioteca estándar).

No se envían tramas CDP reales. El vecino sale de dos datos reales:
  1. los CABLES (quién está conectado a qué): `links`, por defecto los de bridge_api
     (GET http://127.0.0.1:5000/links) o un archivo JSON para laboratorios sin bridge_api;
  2. el ANUNCIO de cada equipo: <state_dir>/<equipo>.cdp (JSON) que publica su sesión IOS.

API:
  publish(state_dir, node, info)     info = {"hostname", "platform", "capability": "S"|"R S"|"R",
                                     "ip", "version", "cdp_run", "disabled": [dev, ...]}
                                     ("disabled" = dispositivos Linux con shutdown / no cdp enable)
  neighbors(node, links, state_dir)  -> [{"node", "local_dev", "remote_dev", **info}]
  show_neighbors(entries) / show_neighbors_detail(entries)   -> texto IOS
  bridge_api_links(url) / file_links(path)                   -> [{"a": {...}, "b": {...}}]
Un extremo es {"node": "sw1", "iface": "eth1"} (se prefiere "port" si existe: routers).
Los PC y servidores no hablan CDP. Un switch/router sin anuncio publicado (nunca
encendido por consola) se muestra con los datos de fábrica.
"""
import json
import os
import re
import time
import urllib.request

from .commands import NO, SHOW
from .parser import add
from .store import atomic_write

_NODE = re.compile(r"^(sw|mls|r[a-z]?)[0-9]{1,2}$")
_ETH = re.compile(r"^(?:eth|nic)([0-9]{1,2})$")
HOLDTIME = 180


def publish(state_dir, node, info):
    os.makedirs(state_dir, exist_ok=True)
    path = os.path.join(state_dir, node + ".cdp")
    text = json.dumps(info, sort_keys=True)
    try:
        with open(path, encoding="utf-8") as fh:
            if fh.read() == text:
                return
    except OSError:
        pass
    atomic_write(path, text)


def _default_info(node):
    if node.startswith("mls"):
        return {"hostname": "Switch", "platform": "3560", "capability": "R S"}
    if node.startswith("sw"):
        return {"hostname": "Switch", "platform": "2960", "capability": "S"}
    return {"hostname": "Router", "platform": "C2900", "capability": "R"}


def _advert(state_dir, node):
    info = _default_info(node)
    if state_dir:
        try:
            with open(os.path.join(state_dir, node + ".cdp"), encoding="utf-8") as fh:
                info.update(json.load(fh))
        except (OSError, ValueError):
            pass
    return info


def _dev(end):
    name = str(end.get("port") or end.get("iface") or "")
    m = _ETH.match(name)
    return "eth%d" % int(m.group(1)) if m else name


def port_name(node, dev, short=False):
    """ethN de un nodo -> nombre IOS (routers: GigabitEthernet0/N-1)."""
    m = _ETH.match(dev)
    if not m:
        return dev
    n = int(m.group(1))
    if node.startswith("r"):
        return ("Gig 0/%d" if short else "GigabitEthernet0/%d") % (n - 1)
    if n <= 24:
        return ("Fas 0/%d" if short else "FastEthernet0/%d") % n
    return ("Gig 0/%d" if short else "GigabitEthernet0/%d") % (n - 24)


def neighbors(node, links, state_dir=None):
    me = _advert(state_dir, node)
    if not me.get("cdp_run", True):
        return []
    out = []
    for link in links or []:
        for mine, other in (("a", "b"), ("b", "a")):
            end, peer = link.get(mine) or {}, link.get(other) or {}
            if end.get("node") != node or not _NODE.match(str(peer.get("node", ""))):
                continue
            local, remote = _dev(end), _dev(peer)
            info = _advert(state_dir, peer["node"])
            if (local in me.get("disabled", ()) or remote in info.get("disabled", ())
                    or not info.get("cdp_run", True)):
                continue
            entry = dict(info)
            entry.update({"node": peer["node"], "local_dev": local, "remote_dev": remote, "me": node})
            out.append(entry)
    return sorted(out, key=lambda e: int(_ETH.match(e["local_dev"]).group(1)) if _ETH.match(e["local_dev"]) else 0)


def _holdtime(now=None):
    return HOLDTIME - int(time.time() if now is None else now) % 60


def show_neighbors(entries, now=None):
    out = ["Capability Codes: R - Router, T - Trans Bridge, B - Source Route Bridge",
           "                  S - Switch, H - Host, I - IGMP, r - Repeater, P - Phone",
           "Device ID    Local Intrfce   Holdtme    Capability   Platform    Port ID"]
    for e in entries:
        out.append("%-12s %-15s %-10d %-12s %-11s %s" % (
            e["hostname"][:12], port_name(e["me"], e["local_dev"], True), _holdtime(now),
            e["capability"], e["platform"], port_name(e["node"], e["remote_dev"], True)))
    return "\n".join(out)


def show_neighbors_detail(entries, now=None):
    caps = {"R": "Router", "S": "Switch"}
    out = []
    for e in entries:
        out += ["-------------------------", "Device ID: %s" % e["hostname"], "Entry address(es): "]
        if e.get("ip"):
            out.append("  IP address: %s" % e["ip"])
        out += ["Platform: cisco %s, Capabilities: %s"
                % (e["platform"], " ".join(caps.get(c, c) for c in e["capability"].split())),
                "Interface: %s, Port ID (outgoing port): %s"
                % (port_name(e["me"], e["local_dev"]), port_name(e["node"], e["remote_dev"])),
                "Holdtime: %d sec" % _holdtime(now), "",
                "Version :", e.get("version") or "Cisco IOS Software (REDES-VR: emulado)", "",
                "advertisement version: 2", "Duplex: full", ""]
    return "\n".join(out)


def bridge_api_links(url="http://127.0.0.1:5000/cables", timeout=1.0):
    """Enlaces vivos según bridge_api.py; [] si no responde.

    /cables es la lista sin consultar Docker (/links tarda con muchos cables).
    """
    try:
        with urllib.request.urlopen(url, timeout=timeout) as resp:
            data = json.load(resp)
    except (OSError, ValueError):
        return []
    if isinstance(data, dict):
        data = data.get("links", [])
    return [l for l in data if isinstance(l, dict)]


def file_links(path):
    """[{"a": {"node","iface"}, "b": {...}}] desde un JSON (laboratorios sin bridge_api)."""
    try:
        with open(path, encoding="utf-8") as fh:
            return json.load(fh)
    except (OSError, ValueError):
        return []


# ======================================================================
# Router (ios_router/hooks.py): comandos, running-config y anuncio
# ======================================================================
ROUTER_VERSION = "Cisco IOS Software, C2900 Software, Version 15.1(4)M4 (REDES-VR: emulado)"
link_provider = bridge_api_links          # las pruebas lo sustituyen


def _enabled(cfg):
    return cfg.get("ext", {}).get("cdp", {}).get("run", True)


def router_info(session):
    from ios_router.interfaces import is_loop, is_sub, sort_key
    cfg, ifmap = session.running, session.backend.ifmap
    ips, disabled = [], []
    for name in sorted(cfg["interfaces"], key=sort_key):
        ifc = cfg["interfaces"][name]
        if ifc.get("ip") and not ifc["shutdown"]:
            ips.append(ifc["ip"][0])
        if not is_sub(name) and not is_loop(name) and (ifc["shutdown"] or ifc.get("cdp") is False):
            disabled.append(ifmap.dev(name))
    return {"hostname": cfg["hostname"], "platform": "C2900", "capability": "R",
            "ip": ips[0] if ips else None, "cdp_run": _enabled(cfg), "disabled": disabled,
            "version": ROUTER_VERSION}


def router_publish(session):
    if session.store is not None:
        publish(session.store.directory, session.router_id, router_info(session))


def router_neighbors(session):
    state_dir = session.store.directory if session.store is not None else None
    return neighbors(session.router_id, link_provider(), state_dir)


def _h_show_cdp(self, a):
    if not _enabled(self.running):
        return "% CDP is not enabled"
    return ("Global CDP information:\n\tSending CDP packets every 60 seconds\n"
            "\tSending a holdtime value of 180 seconds\n\tSending CDPv2 advertisements is  enabled")


def _h_neighbors(self, a):
    if not _enabled(self.running):
        return "% CDP is not enabled"
    return show_neighbors(router_neighbors(self))


def _h_detail(self, a):
    if not _enabled(self.running):
        return "% CDP is not enabled"
    return show_neighbors_detail(router_neighbors(self))


def _h_run(self, a):
    self.running.get("ext", {}).pop("cdp", None)


def _h_no_run(self, a):
    self.running.setdefault("ext", {})["cdp"] = {"run": False}


def _h_enable(self, a):
    self._ifc().pop("cdp", None)


def _h_no_enable(self, a):
    self._ifc()["cdp"] = False


def register_router(trees, session_cls):
    cdp = ("cdp", "CDP information")
    nb = ("neighbors", "CDP neighbor entries")
    for mode in ("user", "priv", "do"):
        add(trees[mode], [SHOW, cdp], "show_cdp")
        add(trees[mode], [SHOW, cdp, nb], "show_cdp_neighbors")
        add(trees[mode], [SHOW, cdp, nb, ("detail", "Show detailed information")], "show_cdp_detail")
    run = [("cdp", "Global CDP configuration subcommands"), ("run", "Enable CDP")]
    add(trees["config"], run, "cdp_run")
    add(trees["config"], [NO] + run, "no_cdp_run")
    en = [("cdp", "CDP interface subcommands"), ("enable", "Enable CDP on interface")]
    add(trees["config-if"], en, "cdp_enable")
    add(trees["config-if"], [NO] + en, "no_cdp_enable")
    for name, fn in (("show_cdp", _h_show_cdp), ("show_cdp_neighbors", _h_neighbors),
                     ("show_cdp_detail", _h_detail), ("cdp_run", _h_run), ("no_cdp_run", _h_no_run),
                     ("cdp_enable", _h_enable), ("no_cdp_enable", _h_no_enable)):
        setattr(session_cls, "h_" + name, fn)
    save = session_cls._save

    def _save(self):
        save(self)
        router_publish(self)
    session_cls._save = _save


def router_global_lines(cfg):
    return [] if _enabled(cfg) else ["no cdp run"]


def router_iface_lines(cfg, name):
    return [" no cdp enable"] if cfg["interfaces"][name].get("cdp") is False else []


def router_bootstrap(session):
    router_publish(session)
    return []
