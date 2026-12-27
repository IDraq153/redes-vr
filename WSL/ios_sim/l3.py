"""Capa 3 del switch: tabla de rutas, shows 'ip ...' y archivo <switch>.l3.

El archivo .l3 es declarativo y lo aplica UN SOLO sitio, sw-vlan.sh dentro del
contenedor (al arrancar, cada segundo y con `sh /sw-vlan.sh l3 <switch>`):
  mac 02:00:02:xx:yy:01          MAC fija de br0 (SVI)
  routing 0|1                    ip_forward
  stp PRIO FORWARD_DELAY MAX_AGE (centésimas) STP del kernel, también tras redesplegar
  svi VID up|down A.B.C.D/N|-    'up' = sin shutdown y la VLAN existe; el guion además
                                 exige un puerto con portadora en esa VLAN (como IOS)
  port ethN up|down A.B.C.D/N|-  puerto enrutado (fuera de br0)
  route PREFIJO via NH | route PREFIJO dev DEV
  gateway A.B.C.D                'ip default-gateway' (solo sin ip routing)
  relay IP_LOCAL SERVIDOR        ip helper-address (dnsmasq --dhcp-relay)
"""
import hashlib
import ipaddress

from .interfaces import PORTS, long_name, port_to_dev
from .state import active_vlans
from .show import svi_state, mask_len
from . import etherchannel as EC


def net_of(ip, mask):
    return ipaddress.IPv4Network("%s/%s" % (ip, mask), strict=False)


def l3_interfaces(cfg):
    """[(nombre_interno, dev_linux, ip, mask, helpers, admin_up)] con IP o sin ella."""
    out = []
    for vid in sorted(int(v) for v in cfg["svis"]):
        s = cfg["svis"][str(vid)]
        out.append(("Vlan%d" % vid, "vlan%d" % vid, s["ip"], s["mask"], s.get("helpers", []),
                    not s["shutdown"] and vid in active_vlans(cfg)))
    for p in PORTS:
        i = cfg["interfaces"][p]
        if i["routed"]:
            out.append((p, port_to_dev(p), i["ip"], i["mask"], i["helpers"], not i["shutdown"]))
    return out


def ios_name(name):
    return long_name(name) if name in PORTS else name


def connected(cfg, rt):
    """[(red, ip, nombre)] de las interfaces L3 con IP en up/up."""
    out = []
    for name, _, ip, mask, _, _ in l3_interfaces(cfg):
        if not ip:
            continue
        if name in PORTS:
            up = rt.port_up(cfg, name)
        else:
            up = svi_state(cfg, rt, int(name[4:])) == ("up", "up")
        if up:
            out.append((net_of(ip, mask), ip, name))
    return out


def _resolve(cfg, conn, route, depth=0):
    """(interfaz_salida, next_hop_directo | None) o None si la ruta no es instalable."""
    if route["iface"]:
        up = [n for _, _, n in conn if n == route["iface"]]
        return (up[0], route["nh"]) if up else None
    nh = ipaddress.IPv4Address(route["nh"])
    for net, _, name in conn:
        if nh in net:
            return name, route["nh"]
    if depth < 4:                                       # next hop recursivo
        inner = [r for r in cfg["routes"] if r is not route and r["mask"] != "0.0.0.0"
                 and nh in net_of(r["net"], r["mask"])]
        inner.sort(key=lambda r: -mask_len(r["mask"]))
        for r in inner:
            res = _resolve(cfg, conn, r, depth + 1)
            if res:
                return res
    return None


def static_routes(cfg, rt):
    """Rutas S instaladas: menor distancia por prefijo; sin 'ip routing' no hay."""
    if not cfg["ip_routing"]:
        return []
    conn, best = connected(cfg, rt), {}
    for r in cfg["routes"]:
        res = _resolve(cfg, conn, r)
        if res is None:
            continue
        net = net_of(r["net"], r["mask"])
        cur = best.get(net)
        if cur is None or r["ad"] < cur[0]["ad"]:
            best[net] = (r, res)
    return [(net, r, res) for net, (r, res) in best.items() if net not in [c[0] for c in conn]]


def _classful(net):
    first = net.network_address.packed[0]
    length = 8 if first < 128 else 16 if first < 192 else 24
    return net if net.prefixlen < length else net.supernet(new_prefix=length), length


CODES = """Codes: L - local, C - connected, S - static, R - RIP, M - mobile, B - BGP
       D - EIGRP, EX - EIGRP external, O - OSPF, IA - OSPF inter area
       N1 - OSPF NSSA external type 1, N2 - OSPF NSSA external type 2
       E1 - OSPF external type 1, E2 - OSPF external type 2
       i - IS-IS, su - IS-IS summary, L1 - IS-IS level-1, L2 - IS-IS level-2
       ia - IS-IS inter area, * - candidate default, U - per-user static route
       o - ODR, P - periodic downloaded static route, H - NHRP, l - LISP
       a - application route
       + - replicated route, % - next hop override
"""


def show_ip_route(cfg, rt, ospf=(), which=None):
    if not cfg["ip_routing"]:
        gw = cfg["default_gateway"]
        return "\n".join([("Default gateway is %s" % gw) if gw else "Default gateway is not set", "",
                          "Host               Gateway           Last Use    Total Uses  Interface",
                          "ICMP redirect cache is empty"])
    entries = []                                   # (red, código, texto)
    for net, ip, name in connected(cfg, rt):
        entries.append((net, "C", "is directly connected, %s" % ios_name(name)))
        if net.prefixlen < 32:
            entries.append((ipaddress.IPv4Network(ip + "/32"), "L", "is directly connected, %s" % ios_name(name)))
    for net, r, _ in static_routes(cfg, rt):
        text = "[%d/0] via %s" % (r["ad"], r["nh"]) if r["nh"] else "is directly connected, %s" % ios_name(r["iface"])
        entries.append((net, "S*" if net.prefixlen == 0 else "S", text))
    taken = set()
    for o in ospf:
        net = ipaddress.IPv4Network((o["net"], o["len"]))
        taken.add(net)
        entries.append((net, o["code"], o["paths"][0]["text"]))
    # una S flotante desplazada por OSPF no se muestra
    entries = [e for e in entries if not (e[1].startswith("S") and e[0] in taken)]
    if which == "ospf":
        entries = [e for e in entries if e[1].startswith("O")]
    default = next((r for n, r, _ in static_routes(cfg, rt) if n.prefixlen == 0 and n not in taken), None)
    if default is None:
        gwline = "Gateway of last resort is not set"
    else:
        gwline = "Gateway of last resort is %s to network 0.0.0.0" % (default["nh"] or "0.0.0.0")
    via = [o["via"] for o in ospf if o["len"] == 0]
    if via:
        gwline = "Gateway of last resort is %s to network 0.0.0.0" % via[0]
    out = [] if which else [CODES, gwline, ""]
    groups = {}
    for e in sorted(entries, key=lambda e: (int(e[0].network_address), e[0].prefixlen)):
        key = e[0] if e[0].prefixlen == 0 else _classful(e[0])[0]
        groups.setdefault(key, []).append(e)
    for major, items in groups.items():
        length = 0 if major.prefixlen == 0 else _classful(items[0][0])[1]
        masks = {i[0].prefixlen for i in items}
        header = not (major.prefixlen == 0 or (len(items) == 1 and masks == {length}))
        if header:
            if len(masks) > 1:
                out.append("      %s/%d is variably subnetted, %d subnets, %d masks"
                           % (major.network_address, length, len(items), len(masks)))
            else:
                out.append("      %s/%d is subnetted, %d subnets"
                           % (major.network_address, min(masks), len(items)))
        for net, code, text in items:
            out.append("%-*s%s %s" % (9 if header else 6, code, net, text))
    return "\n".join(out)


def show_ip_interface(cfg, rt, name=None):
    """'show ip interface [IF]'. `name`: puerto 'Fa0/1' o 'VlanN'."""
    info = {n: (ip, mask, helpers) for n, _, ip, mask, helpers, _ in l3_interfaces(cfg)}
    names = [name] if name else list(PORTS) + [n for n in info if n not in PORTS]
    blocks = []
    for n in names:
        if n in PORTS:
            st = ("administratively down" if cfg["interfaces"][n]["shutdown"]
                  else "up" if rt.port_up(cfg, n) else "down")
            proto = "up" if st == "up" else "down"
        elif n[4:] in cfg["svis"]:
            st, proto = svi_state(cfg, rt, int(n[4:]))
        else:
            return "% Invalid input detected at '^' marker."
        L = ["%s is %s, line protocol is %s" % (ios_name(n), st, proto)]
        ip, mask, helpers = info.get(n, (None, None, []))
        if not ip:
            L.append("  Internet protocol processing disabled")
        else:
            L += ["  Internet address is %s/%d" % (ip, mask_len(mask)),
                  "  Broadcast address is 255.255.255.255",
                  "  Address determined by setup command",
                  "  MTU is 1500 bytes"]
            L += ["  Helper address is %s" % h for h in helpers] or ["  Helper address is not set"]
            L += ["  Directed broadcast forwarding is disabled",
                  "  Outgoing access list is not set",
                  "  Inbound  access list is not set",
                  "  Proxy ARP is enabled",
                  "  Security level is default",
                  "  Split horizon is enabled",
                  "  ICMP redirects are always sent",
                  "  ICMP unreachables are always sent",
                  "  IP fast switching is enabled",
                  "  IP CEF switching is enabled"]
        blocks.append("\n".join(L))
    return "\n".join(blocks)


def bridge_mac(switch_id):
    h = hashlib.md5(switch_id.encode()).digest()
    return "02:00:02:%02x:%02x:01" % (h[0], h[1])


def _cidr(ip, mask):
    return "%s/%d" % (ip, mask_len(mask)) if ip else "-"


def export_core(cfg, switch_id):
    """Líneas L3 del archivo .l3 ([] = este switch no usa capa 3)."""
    ifs = l3_interfaces(cfg)
    used = (cfg.get("model") == "3560" or cfg["default_gateway"]
            or any(ip for _, _, ip, _, _, _ in ifs))
    bonds = EC.bond_lines(cfg)
    if not used:
        return bonds
    routing = bool(cfg["ip_routing"])
    L = ["routing %d" % routing]
    if any(ip and n not in PORTS for n, _, ip, _, _, _ in ifs):
        L.insert(0, "mac %s" % bridge_mac(switch_id))
    for name, dev, ip, mask, _, up in ifs:
        state = "up" if up else "down"
        if name in PORTS:
            L.append("port %s %s %s" % (dev, state, _cidr(ip, mask)))
        elif ip:
            L.append("svi %s %s %s" % (name[4:], state, _cidr(ip, mask)))
    if routing:
        # el kernel decide con la portadora; aquí van todas las candidatas (menor AD)
        best = {}
        for r in cfg["routes"]:
            net = net_of(r["net"], r["mask"])
            if net not in best or r["ad"] < best[net]["ad"]:
                best[net] = r
        fake = [(net_of(ip, mask), ip, name) for name, _, ip, mask, _, up in ifs if ip and up]
        for net, r in sorted(best.items(), key=lambda kv: (int(kv[0].network_address), kv[0].prefixlen)):
            res = _resolve(cfg, fake, r)
            if res is None:
                continue
            out, nh = res
            dev = next(d for n, d, _, _, _, _ in ifs if n == out)
            L.append("route %s via %s" % (net, nh) if nh else "route %s dev %s" % (net, dev))
        for name, _, ip, _, helpers, up in ifs:
            if ip and up:
                L += ["relay %s %s" % (ip, h) for h in helpers]
    elif cfg["default_gateway"]:
        L.append("gateway %s" % cfg["default_gateway"])
    return bonds + L
