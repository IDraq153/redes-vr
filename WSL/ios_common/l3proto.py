"""OSPFv2 (FRR) y HSRP (keepalived/VRRP) comunes a routers (ios_router) y 3560 (ios_sim).

Modelo en la config:
  cfg["ospf"][pid]     router_id, networks, passive, passive_default, no_passive,
                       default_originate (None | {"always": bool}), ref_bw, redistribute []
  interfaz["ospf"]     area, pid, cost, priority, hello, dead, network
  interfaz["standby"]  {"version": 1|2, "groups": {"N": {ip, priority, preempt, hello, hold,
                       track {IF: decremento}, auth}}}

`script(cfg, ifaces)` devuelve un guion sh IDEMPOTENTE con el estado deseado: arranca FRR o
keepalived solo cuando hacen falta y aplica por diferencias (no corta adyacencias).
`ifaces` (los da cada equipo): [{name, long, short, dev, ip, mask, shut, bw (kbit), cfg, loop}].

Lo que NO es HSRP de verdad: por debajo es VRRPv2 (keepalived). La MAC virtual sí tiene el
formato HSRP (0000.0c07.acXX / 0000.0c9f.fXXX) porque la pone un macvlan propio.
"""
import hashlib


def _ip(text):
    a, b, c, d = (int(x) for x in text.split("."))
    return (a << 24) | (b << 16) | (c << 8) | d


def process(cfg):
    """(pid, proceso) activo: FRR tiene un solo ospfd; se usa el PID menor."""
    procs = cfg.get("ospf") or {}
    if not procs or not cfg.get("ip_routing", True):
        return None, None
    pid = min(procs, key=int)
    return pid, procs[pid]


def area_of(proc, itf):
    """Área OSPF de la interfaz (ip ospf N area manda; si no, el 'network' más específico)."""
    if not itf["ip"]:
        return None
    own = itf["cfg"].get("ospf") or {}
    if own.get("area") is not None:
        return own["area"]
    ip, best = _ip(itf["ip"]), None
    for n in proc.get("networks", []):
        wild = _ip(n["wild"])
        keep = ~wild & 0xFFFFFFFF
        if ip & keep == _ip(n["net"]) & keep:
            bits = bin(wild).count("1")
            if best is None or bits < best[0]:
                best = (bits, n["area"])
    return best[1] if best else None


def is_passive(proc, name):
    if proc.get("passive_default"):
        return name not in proc.get("no_passive", [])
    return name in proc.get("passive", [])


def router_id(proc, ifaces):
    if proc.get("router_id"):
        return proc["router_id"]
    for group in ([i for i in ifaces if i["loop"]], ifaces):
        ips = [i["ip"] for i in group if i["ip"] and not i["shut"]]
        if ips:
            return max(ips, key=_ip)
    return None


def cost_of(proc, itf):
    own = (itf["cfg"].get("ospf") or {}).get("cost")
    if own:
        return own
    return max(1, min(65535, (proc.get("ref_bw") or 100) * 1000 // itf["bw"]))


def frr_lines(cfg, ifaces):
    """['contexto|línea', ...] que debe tener FRR."""
    _, proc = process(cfg)
    if proc is None:
        return []
    R = "router ospf"
    out = [R + "|log-adjacency-changes"]
    rid = router_id(proc, ifaces)
    if rid:
        out.append("%s|ospf router-id %s" % (R, rid))
    filt = False
    for kind in proc.get("redistribute", []):
        src = "kernel" if kind == "static" else "connected"      # las S las pone iproute2
        out.append("%s|redistribute %s route-map RVR-REDIST" % (R, src))
        filt = True
    if proc.get("default_originate") is not None:
        out.append("%s|default-information originate%s"
                   % (R, " always" if proc["default_originate"].get("always") else ""))
    if filt:                                                     # nunca la gestión ni el default
        out += ["route-map RVR-REDIST deny 5|match interface eth0",
                "route-map RVR-REDIST deny 7|match ip address prefix-list RVR-DEF",
                "route-map RVR-REDIST permit 10|",
                "|ip prefix-list RVR-DEF seq 5 permit 0.0.0.0/0"]
    for itf in ifaces:
        area = area_of(proc, itf)
        if area is None:
            continue
        ctx = "interface %s" % itf["dev"]
        own = itf["cfg"].get("ospf") or {}
        out += ["%s|ip ospf area %s" % (ctx, area), "%s|ip ospf cost %d" % (ctx, cost_of(proc, itf))]
        if own.get("priority") is not None:
            out.append("%s|ip ospf priority %d" % (ctx, own["priority"]))
        hello, dead = own.get("hello"), own.get("dead")
        if hello:
            out.append("%s|ip ospf hello-interval %d" % (ctx, hello))
        if hello or dead:
            out.append("%s|ip ospf dead-interval %d" % (ctx, dead or 4 * hello))
        if own.get("network"):
            out.append("%s|ip ospf network %s" % (ctx, own["network"]))
        if is_passive(proc, itf["name"]) or itf["loop"]:
            out.append("%s|ip ospf passive" % ctx)
    return out


# --- HSRP ---------------------------------------------------------------------
def vmac(group, version):
    if version == 2:
        return "00:00:0c:9f:f%x:%02x" % (group >> 8, group & 255)
    return "00:00:0c:07:ac:%02x" % group


def instance(group, dev):
    return "h%d-%s" % (group, dev)


def in_devs(ifc, dev):
    """Dispositivos por los que ENTRA tráfico de la interfaz: el propio y sus macvlan HSRP
    (lo dirigido a la MAC virtual llega por ellos; lo usan ACL y NAT)."""
    groups = (ifc.get("standby") or {}).get("groups", {})
    return [dev] + [instance(int(k), dev) for k in sorted(groups, key=int) if groups[k].get("ip")]


def hsrp_groups(ifaces):
    """[(itf, grupo, dict_grupo, versión)] con IP virtual e interfaz con IP real."""
    out = []
    for itf in ifaces:
        sb = itf["cfg"].get("standby") or {}
        for key in sorted(sb.get("groups", {}), key=int):
            g = sb["groups"][key]
            if g.get("ip") and itf["ip"] and not itf["loop"]:
                out.append((itf, int(key), g, sb.get("version", 1)))
    return out


def keepalived_conf(ifaces):
    groups = hsrp_groups(ifaces)
    if not groups:
        return "", []
    devs = {i["name"]: i["dev"] for i in ifaces}
    L = ["global_defs {", " script_user root", " vrrp_version 2", "}"]
    wanted = []
    for itf, num, g, ver in groups:
        name, dev = instance(num, itf["dev"]), itf["dev"]
        mac = vmac(num, ver)
        prio = max(1, min(254, g.get("priority", 100)))
        hook = "/tmp/rvr/hs.sh %s %s %s %s" % (name, dev, mac, g["ip"])
        L += ["vrrp_instance %s {" % name, " state BACKUP", " interface %s" % dev,
              " virtual_router_id %d" % (num % 255 + 1), " priority %d" % prio,
              " advert_int %d" % min(255, g.get("hello", 3))]
        if not g.get("preempt"):
            L.append(" nopreempt")
        if g.get("auth"):
            secret = g["auth"].split()[-1]
            if g["auth"].startswith("md5"):
                secret = hashlib.md5(secret.encode()).hexdigest()
            L += [" authentication {", "  auth_type PASS",
                  "  auth_pass %s" % "".join(c for c in secret if c.isalnum())[:8], " }"]
        L += [" virtual_ipaddress {", "  %s/32 dev lo" % g["ip"], " }"]
        tracked = [(devs[t], d) for t, d in sorted(g.get("track", {}).items()) if t in devs]
        if tracked:
            L += [" track_interface {"] + ["  %s weight -%d" % (d, min(253, n)) for d, n in tracked] + [" }"]
        for state in ("master", "backup", "fault", "stop"):
            L.append(' notify_%s "%s %s"' % (state, hook, state.upper()))
        L.append("}")
        wanted.append((name, dev, mac, g["ip"]))
    return "\n".join(L) + "\n", wanted


HOOK = r'''#!/bin/sh
# uso: hs.sh NOMBRE DEV MAC VIP ESTADO
case "$5" in
  MASTER) ip link del "$1" 2>/dev/null
          ip link add link "$2" name "$1" address "$3" type macvlan mode bridge
          sysctl -q -w "net.ipv4.conf.$(echo "$1" | tr . /).rp_filter=0" 2>/dev/null
          ip addr add "$4/32" dev "$1"; ip link set "$1" up
          (for i in 1 2 3; do arping -U -c 1 -I "$1" "$4"; sleep 1; done) >/dev/null 2>&1 & ;;
  *) ip link del "$1" 2>/dev/null ;;
esac
echo "$5 $(date +%s)" >> /tmp/rvr/"$1".state
'''

_START = r'''mkdir -p /tmp/rvr /var/run/frr /etc/frr
D=/tmp/rvr
up() { pidof "$1" >/dev/null 2>&1; }
daemon() { up "$1" && return 0; [ -x /usr/lib/frr/"$1" ] || return 1
  chown frr:frr /var/run/frr /etc/frr 2>/dev/null; touch /etc/frr/vtysh.conf
  : > /tmp/rvr/frr.have; /usr/lib/frr/"$1" -d </dev/null >>$D/frr.log 2>&1; }
'''

_FRR = r'''if [ -s $D/frr.want ]; then
  command -v vtysh >/dev/null || { echo "sin FRR en la imagen" >&2; exit 1; }
  [ -x /usr/lib/frr/mgmtd ] && daemon mgmtd
  daemon zebra; daemon ospfd || exit 1; sleep 0.5
  for f in /proc/sys/net/ipv4/conf/*/rp_filter; do echo 0 > "$f" 2>/dev/null; done   # rutas asimétricas
fi
if up ospfd; then
  touch $D/frr.have
  # el grep de BusyBox (imagen de FRR) no devuelve NADA si el archivo de patrones está vacío
  menos() { if [ -s "$1" ]; then grep -Fvxf "$1" "$2"; else cat "$2"; fi; }
  # si FRR no tiene 'router ospf' aunque se dio por aplicado, se manda todo otra vez
  ya=$D/frr.have
  if grep -q '^router ospf|' $D/frr.want && ! vtysh -c 'show running-config' 2>/dev/null | grep -q '^router ospf'
  then ya=/dev/null; fi
  { menos $D/frr.want $D/frr.have | grep -v '^route-map\|^|' | while IFS='|' read -r c l; do
      if [ "$c" = "router ospf" ] && ! grep -q '^router ospf|' $D/frr.want; then echo "no router ospf"
      else printf '%s\n %s\nexit\n' "$c" "no $l"; fi
    done | awk '$0!="no router ospf" || !n++'
    menos $ya $D/frr.want | while IFS='|' read -r c l; do
      if [ -z "$c" ]; then echo "$l"; else printf '%s\n %s\nexit\n' "$c" "$l"; fi
    done
  } > $D/frr.cmd
  if [ -s $D/frr.cmd ]; then vtysh -f $D/frr.cmd >>$D/frr.log 2>&1; fi
  cp $D/frr.want $D/frr.have
fi
'''

_KA = r'''KP=/var/run/keepalived.pid
alive() { [ -s $KP ] && kill -0 "$(cat $KP)" 2>/dev/null; }
for d in $(ip -o link show type macvlan 2>/dev/null | awk -F': ' '{print $2}' | cut -d@ -f1); do
  case "$d" in h[0-9]*-*) case " $WANT " in *" $d "*) ;; *) ip link del "$d" ;; esac ;; esac
done
if [ -s $D/ka.want ]; then
  command -v keepalived >/dev/null || { echo "sin keepalived en la imagen" >&2; exit 1; }
  sysctl -q -w net.ipv4.conf.all.arp_ignore=1 net.ipv4.conf.all.arp_announce=2 2>/dev/null
  for f in /proc/sys/net/ipv4/conf/*/rp_filter; do echo 0 > "$f" 2>/dev/null; done
  if ! alive || ! cmp -s $D/ka.want $D/ka.conf; then
    cp $D/ka.want $D/ka.conf; chmod 644 $D/ka.conf
    if alive; then kill -HUP "$(cat $KP)"; else
      rm -f /tmp/rvr/*.state /var/run/keepalived.pid /var/run/vrrp.pid
      keepalived -f $D/ka.conf -p $KP -r /var/run/vrrp.pid </dev/null >>$D/ka.log 2>&1
    fi
  fi
elif alive; then
  kill "$(cat $KP)"; sleep 0.5; rm -f /tmp/rvr/ka.conf /tmp/rvr/*.state
fi
'''


def script(cfg, ifaces):
    """Guion sh con el estado deseado de FRR y keepalived; '' si no hay OSPF ni HSRP."""
    frr = frr_lines(cfg, ifaces)
    conf, wanted = keepalived_conf(ifaces)
    if not frr and not conf:
        return ""
    return _build(frr, conf, wanted)


def stop_script():
    """Apaga lo que hubiera (se quitó el último 'router ospf' / 'standby')."""
    return _build([], "", [])


def _build(frr, conf, wanted):
    parts = [_START,
             "cat > $D/frr.want <<'RVR_EOF'\n%sRVR_EOF\n" % "".join(x + "\n" for x in frr), _FRR,
             "cat > $D/hs.sh <<'RVR_EOF'\n%sRVR_EOF\nchmod 755 $D/hs.sh\n" % HOOK,
             "cat > $D/ka.want <<'RVR_EOF'\n%sRVR_EOF\n" % conf,
             "WANT='%s'\n" % " ".join(w[0] for w in wanted), _KA]
    for name, _dev, mac, vip in wanted:          # reload: el maestro actualiza MAC/VIP
        parts.append("if [ -e /sys/class/net/{n} ]; then ip link set {n} address {m}; "
                     "ip -4 addr flush dev {n}; ip addr add {v}/32 dev {n}; fi\n".format(n=name, m=mac, v=vip))
    return "".join(parts)


def commands(old, new):
    """argv para pasar del guion `old` al `new` ('' = nada configurado)."""
    if old == new:
        return []
    return [["sh", "-c", new or stop_script()]]


# --- running-config -------------------------------------------------------------
def iface_lines(ifc, long_name):
    L = []
    sb = ifc.get("standby") or {}
    if sb.get("version") == 2:
        L.append(" standby version 2")
    for key in sorted(sb.get("groups", {}), key=int):
        g, p = sb["groups"][key], " standby %s" % key
        if "ip" in g:
            L.append("%s ip %s" % (p, g["ip"] or ""))
        if "priority" in g:
            L.append("%s priority %d" % (p, g["priority"]))
        if g.get("preempt"):
            L.append(p + " preempt")
        if "hello" in g:
            L.append("%s timers %d %d" % (p, g["hello"], g["hold"]))
        if g.get("auth"):
            a = g["auth"]
            L.append("%s authentication %s" % (p, "md5 key-string " + a[4:] if a.startswith("md5 ") else a))
        L += ["%s track %s%s" % (p, long_name(t), "" if d == 10 else " %d" % d)
              for t, d in sorted(g.get("track", {}).items())]
    o = ifc.get("ospf") or {}
    for key, text in (("network", "network"), ("hello", "hello-interval"), ("dead", "dead-interval"),
                      ("cost", "cost"), ("priority", "priority")):
        if o.get(key) is not None:
            L.append(" ip ospf %s %s" % (text, o[key]))
    if o.get("area") is not None:
        L.append(" ip ospf %s area %s" % (o.get("pid", 1), o["area"]))
    return L


def router_lines(cfg, long_name, sort_key):
    L = []
    for pid in sorted(cfg.get("ospf") or {}, key=int):
        p = cfg["ospf"][pid]
        L.append("router ospf %s" % pid)
        if p.get("router_id"):
            L.append(" router-id %s" % p["router_id"])
        L.append(" log-adjacency-changes")
        if p.get("ref_bw"):
            L.append(" auto-cost reference-bandwidth %d" % p["ref_bw"])
        L += [" redistribute %s subnets" % k for k in p.get("redistribute", [])]
        if p.get("passive_default"):
            L.append(" passive-interface default")
            L += [" no passive-interface %s" % long_name(n) for n in sorted(p.get("no_passive", []), key=sort_key)]
        else:
            L += [" passive-interface %s" % long_name(n) for n in sorted(p.get("passive", []), key=sort_key)]
        L += [" network %s %s area %s" % (n["net"], n["wild"], n["area"]) for n in p.get("networks", [])]
        if p.get("default_originate") is not None:
            L.append(" default-information originate%s"
                     % (" always" if p["default_originate"].get("always") else ""))
        L.append("!")
    return L
