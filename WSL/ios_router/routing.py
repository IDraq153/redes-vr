"""Estado de las interfaces y tabla de rutas calculada (lo usan show.py y backend.py).

Una sola lógica para lo que se MUESTRA (`show ip route`) y lo que se INSTALA en el
kernel (`ip route replace`), para que nunca difieran.
"""
from .interfaces import is_sub, is_loop, parent, sort_key
from .ipv4 import parse_ip, mask_to_len, network, contains

ADMIN_DOWN = "administratively down"


def iface_state(cfg, rt, name):
    """-> (estado de línea, protocolo arriba). Estado: 'up' | 'down' | 'administratively down'.

    Subinterfaz: administratively down si ella o su física están en shutdown
    (como IOS); si no, sigue al cable de la física.
    """
    ifc = cfg["interfaces"][name]
    if is_loop(name):                                  # hito 7a: sin cable, siempre up/up
        return (ADMIN_DOWN, False) if ifc["shutdown"] else ("up", True)
    if is_sub(name):
        if ifc["shutdown"] or cfg["interfaces"][parent(name)]["shutdown"]:
            return ADMIN_DOWN, False
        up = rt.links.get(parent(name), False)
    else:
        if ifc["shutdown"]:
            return ADMIN_DOWN, False
        up = rt.links.get(name, False)
    return ("up", True) if up else ("down", False)


def is_up(cfg, rt, name):
    return iface_state(cfg, rt, name)[1]


def sorted_ifaces(cfg):
    return sorted(cfg["interfaces"], key=sort_key)


def iface_net(ifc):
    """-> (ip_int, len) o None."""
    if not ifc.get("ip"):
        return None
    return parse_ip(ifc["ip"][0]), mask_to_len(parse_ip(ifc["ip"][1]))


def connected_routes(cfg, rt):
    """Rutas C (red) y L (/32 local) de las interfaces up/up con IP."""
    out = []
    for name in sorted_ifaces(cfg):
        n = iface_net(cfg["interfaces"][name])
        if n is None or not is_up(cfg, rt, name):
            continue
        ip, length = n
        out.append({"code": "C", "net": network(ip, length), "len": length, "iface": name})
        if length < 32:
            out.append({"code": "L", "net": ip, "len": 32, "iface": name})
    return out


def _connected_lookup(cfg, rt, ip):
    """Interfaz conectada (prefijo más largo) que contiene ip, o None."""
    best = None
    for r in connected_routes(cfg, rt):
        if r["code"] == "C" and contains(r["net"], r["len"], ip):
            if best is None or r["len"] > best["len"]:
                best = r
    return best["iface"] if best else None


def own_addresses(cfg):
    return {parse_ip(i["ip"][0]) for i in cfg["interfaces"].values() if i.get("ip")}


def _resolve(cfg, rt, route, depth, chain):
    """Resuelve una ruta estática -> (interfaz de salida, siguiente salto directo) o None.

    - con interfaz de salida: válida si esa interfaz está up/up.
    - con siguiente salto: conectado, o recursivo a través de otra estática (máx. 4 niveles).
    """
    if route["iface"]:
        if route["iface"] not in cfg["interfaces"] or not is_up(cfg, rt, route["iface"]):
            return None
        return route["iface"], route["nh"]
    nh = parse_ip(route["nh"])
    if nh in own_addresses(cfg):
        return None
    iface = _connected_lookup(cfg, rt, nh)
    if iface:
        return iface, route["nh"]
    if depth >= 4:
        return None
    best = None
    for other in cfg["routes"]:
        key = (other["net"], other["mask"], other["nh"], other["iface"])
        if key in chain:
            continue
        onet, olen = parse_ip(other["net"]), mask_to_len(parse_ip(other["mask"]))
        if contains(onet, olen, nh) and (best is None or olen > best[0]):
            res = _resolve(cfg, rt, other, depth + 1, chain | {key})
            if res:
                best = (olen, res)
    return best[1] if best else None


def static_routes(cfg, rt):
    """Rutas S instaladas: por prefijo, las de menor distancia administrativa que resuelven.

    -> [{"net", "len", "distance", "paths": [{"nh", "iface", "out", "direct_nh"}]}]
    Con 'no ip routing' (hito 7a) no hay rutas estáticas activas.
    """
    if not cfg.get("ip_routing", True):
        return []
    groups = {}
    for r in cfg["routes"]:
        net, length = parse_ip(r["net"]), mask_to_len(parse_ip(r["mask"]))
        groups.setdefault((net, length), []).append(r)
    out = []
    for (net, length), routes in sorted(groups.items()):
        ok = []
        for r in routes:
            key = (r["net"], r["mask"], r["nh"], r["iface"])
            res = _resolve(cfg, rt, r, 0, {key})
            if res:
                ok.append((r, res))
        if not ok:
            continue
        best = min(r["distance"] for r, _ in ok)
        paths = [{"nh": r["nh"], "iface": r["iface"], "out": res[0], "direct_nh": res[1]}
                 for r, res in ok if r["distance"] == best]
        out.append({"net": net, "len": length, "distance": best, "paths": paths})
    return out


def host_default_route(cfg, rt):
    """'no ip routing' (hito 7a): el router actúa como host y usa 'ip default-gateway'.

    -> {"nh", "out"} si el gateway está en una red conectada up/up; si no, None.
    """
    gw = cfg.get("default_gateway")
    if cfg.get("ip_routing", True) or not gw:
        return None
    out = _connected_lookup(cfg, rt, parse_ip(gw))
    return {"nh": gw, "out": out} if out else None
