"""Traducción de `router ospf` (sintaxis IOS) a vtysh de FRR — BORRADOR para Fase 7.

No se usa por defecto (LinuxRouterBackend(frr_ospf=False)). Diferencias que resuelve:
  - FRR tiene UN proceso OSPF por ospfd: el PID de IOS se ignora (se usa el menor).
  - `network A W area N`: ospfd de FRR solo acepta `network A.B.C.D/M area N`;
    la wildcard se convierte a prefijo (si no es contigua, esa línea se omite).
  - `passive-interface` usa el nombre Linux (eth1.10), no Gi0/0.10.
  - El área se pasa tal cual (decimal o A.B.C.D, FRR acepta ambas).
Cada cambio produce UN argv:  vtysh -c 'configure terminal' -c 'router ospf' -c ...
"""
from .ipv4 import parse_ip, mask_to_len


def wildcard_to_prefix(net, wild):
    w = parse_ip(wild)
    length = mask_to_len((~w) & 0xFFFFFFFF) if w is not None else None
    return None if length is None else "%s/%d" % (net, length)


def _first(cfg):
    pids = sorted(cfg["ospf"], key=int)
    return cfg["ospf"][pids[0]] if pids else None


def ospf_commands(old_cfg, new_cfg, devname):
    """devname(nombre IOS) -> nombre Linux. Devuelve [] o [argv de vtysh]."""
    old, new = _first(old_cfg), _first(new_cfg)
    if old == new:
        return []
    lines = []
    if new is None:
        lines = ["no router ospf"]
    else:
        lines.append("router ospf")
        o = old or {"router_id": None, "networks": [], "passive": [], "passive_default": False}
        if o["router_id"] != new["router_id"]:
            lines.append("ospf router-id %s" % new["router_id"] if new["router_id"] else "no ospf router-id")
        if o["passive_default"] != new["passive_default"]:
            lines.append(("" if new["passive_default"] else "no ") + "passive-interface default")
        for n in o["passive"]:
            if n not in new["passive"]:
                lines.append("no passive-interface %s" % devname(n))
        for n in new["passive"]:
            if n not in o["passive"]:
                lines.append("passive-interface %s" % devname(n))
        for n in o["networks"]:
            pfx = wildcard_to_prefix(n["net"], n["wild"])
            if n not in new["networks"] and pfx:
                lines.append("no network %s area %s" % (pfx, n["area"]))
        for n in new["networks"]:
            pfx = wildcard_to_prefix(n["net"], n["wild"])
            if n not in o["networks"] and pfx:
                lines.append("network %s area %s" % (pfx, n["area"]))
    argv = ["vtysh", "-c", "configure terminal"]
    for line in lines:
        argv += ["-c", line]
    return [argv]
