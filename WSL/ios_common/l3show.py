"""Formato IOS de OSPF (JSON de vtysh) y HSRP (volcado de keepalived). Ver l3proto.py."""
import json
import re

from . import l3proto as P

VTY = {"general": "show ip ospf json", "interface": "show ip ospf interface json",
       "neighbor": "show ip ospf neighbor json", "router": "show ip ospf database router json",
       "network": "show ip ospf database network json", "summary": "show ip ospf database summary json",
       "asbr": "show ip ospf database asbr-summary json", "external": "show ip ospf database external json",
       "route": "show ip route ospf json", "rtype": "show ip ospf route json"}


def ospf_argv(keys):
    return ["sh", "-c", "; ".join("echo '##%s'; vtysh -c '%s' 2>/dev/null" % (k, VTY[k]) for k in keys) + "; true"]


def poll_argv():
    return ["sh", "-c", "echo '##neighbor'; vtysh -c 'show ip ospf neighbor json' 2>/dev/null; "
            "for f in /tmp/rvr/*.state; do [ -f \"$f\" ] && { echo \"##hs $f\"; cat \"$f\"; }; done; true"]


def hsrp_argv():
    return ["sh", "-c", "[ -s /var/run/keepalived.pid ] && kill -USR1 \"$(cat /var/run/keepalived.pid)\" && sleep 0.5; "
            "cat /tmp/keepalived.data 2>/dev/null; echo \"##now $(date +%s)\"; "
            "for f in /tmp/rvr/*.state; do [ -f \"$f\" ] && { echo \"##hs $f\"; cat \"$f\"; }; done; true"]


def sections(text):
    out = {}
    for block in re.split(r"(?m)^##", text or "")[1:]:
        head, _, body = block.partition("\n")
        try:
            data = json.loads(body)
        except ValueError:
            data = {}
        out[head.split()[0] if head else ""] = data if isinstance(data, dict) else {}
    return out


def _hms(seconds):
    s = max(0, int(seconds))
    return "%02d:%02d:%02d" % (s // 3600, s % 3600 // 60, s % 60)


def _area(text):
    """'0.0.0.1' -> '1'."""
    parts = str(text).split()[0].split(".")
    if len(parts) != 4:
        return parts[0]
    return str(P._ip(".".join(parts)))


def _ifaces_json(sec):
    j = sec.get("interface", {})
    return j.get("interfaces", j)


def _neighbors(sec, ifaces):
    by_dev = {i["dev"]: i for i in ifaces}
    out = []
    for rid, items in sorted(sec.get("neighbor", {}).get("neighbors", {}).items()):
        for n in items:
            dev = str(n.get("ifaceName", "")).split(":")[0]
            state = n.get("state") or n.get("nbrState") or "Down"
            st, _, role = state.partition("/")
            st = {"2-Way": "2WAY"}.get(st, st.upper())
            role = {"DR": "DR", "Backup": "BDR", "DROther": "DROTHER"}.get(role, "  -")
            out.append({"rid": rid, "dev": dev, "itf": by_dev.get(dev), "state": st, "role": role,
                        "pri": n.get("priority", n.get("nbrPriority", 1)),
                        "dead": (n.get("deadTimeMsecs") or n.get("routerDeadIntervalTimerDueMsec") or 0) / 1000.0,
                        "addr": n.get("address") or n.get("ifaceAddress") or ""})
    return out


def _long(n):
    return n["itf"]["long"] if n["itf"] else n["dev"]


def show_neighbor(pid, proc, ifaces, sec):
    nbrs = _neighbors(sec, ifaces)
    if not nbrs:
        return ""
    L = ["", "", "Neighbor ID     Pri   State           Dead Time   Address         Interface"]
    for n in nbrs:
        L.append("%-15s %3s   %-15s %-11s %-15s %s" % (n["rid"], n["pri"], "%s/%s" % (n["state"], n["role"]),
                                                       _hms(n["dead"]), n["addr"], _long(n)))
    return "\n".join(L)


_STATE = {"Backup": "BDR", "DROther": "DROTH", "Point-To-Point": "P2P", "Waiting": "WAIT", "Down": "DOWN",
          "Loopback": "LOOP"}


def _ospf_ifaces(proc, ifaces, sec):
    """[(itf, json)] de las interfaces con OSPF."""
    j = _ifaces_json(sec)
    return [(i, j.get(i["dev"], {})) for i in ifaces if P.area_of(proc, i) is not None]


def _full(sec, ifaces, dev):
    mine = [n for n in _neighbors(sec, ifaces) if n["dev"] == dev]
    return sum(n["state"] == "FULL" for n in mine), len(mine)


def show_int_brief(pid, proc, ifaces, sec):
    L = ["Interface    PID   Area            IP Address/Mask    Cost  State Nbrs F/C"]
    for itf, j in _ospf_ifaces(proc, ifaces, sec):
        state = _STATE.get(j.get("state", "Down"), j.get("state", "DOWN")) if itf["up"] else "DOWN"
        short = itf["short"].replace("Vlan", "Vl")
        full, count = _full(sec, ifaces, itf["dev"])
        L.append("%-12s %-5s %-15s %-18s %-5d %-5s %d/%d" % (
            short, pid, _area(P.area_of(proc, itf)), "%s/%d" % (itf["ip"], _len(itf["mask"])),
            P.cost_of(proc, itf), state, full, count))
    return "\n".join(L)


def _len(mask):
    return bin(P._ip(mask)).count("1")


def show_interface(pid, proc, ifaces, sec, only=None):
    L = []
    nbrs = _neighbors(sec, ifaces)
    for itf, j in _ospf_ifaces(proc, ifaces, sec):
        if only and itf["name"] != only:
            continue
        line = "administratively down" if itf["shut"] else ("up" if itf["up"] else "down")
        L += ["%s is %s, line protocol is %s" % (itf["long"], line, "up" if itf["up"] else "down"),
              "  Internet address is %s/%d, Area %s" % (itf["ip"], _len(itf["mask"]), _area(P.area_of(proc, itf)))]
        state = {"Backup": "BDR", "DROther": "DROTHER", "Point-To-Point": "POINT-TO-POINT",
                 "Waiting": "WAITING", "Down": "DOWN"}.get(j.get("state", "Down"), j.get("state", "DOWN"))
        L.append("  Process ID %s, Router ID %s, Network Type %s, Cost: %d" % (
            pid, j.get("routerId") or P.router_id(proc, ifaces), j.get("networkType", "BROADCAST").replace(
                "POINTOPOINT", "POINT-TO-POINT"), P.cost_of(proc, itf)))
        L.append("  Transmit Delay is %s sec, State %s, Priority %s" % (
            j.get("transmitDelaySecs", 1), state, j.get("priority", 1)))
        if j.get("drId"):
            L.append("  Designated Router (ID) %s, Interface address %s" % (j["drId"], j.get("drAddress", "")))
        if j.get("bdrId"):
            L.append("  Backup Designated router (ID) %s, Interface address %s" % (j["bdrId"], j.get("bdrAddress", "")))
        hello = j.get("timerMsecs", 10000) // 1000
        dead = j.get("timerDeadSecs", 40)
        L.append("  Timer intervals configured, Hello %d, Dead %d, Wait %d, Retransmit %d" % (
            hello, dead, j.get("timerWaitSecs", dead), j.get("timerRetransmitSecs", 5)))
        if P.is_passive(proc, itf["name"]) or itf["loop"]:
            L.append("    No Hellos (Passive interface)")
        else:
            L.append("    Hello due in %s" % _hms(j.get("timerHelloInMsecs", 0) / 1000.0))
        mine = [n for n in nbrs if n["dev"] == itf["dev"]]
        full = [n for n in mine if n["state"] == "FULL"]
        L.append("  Neighbor Count is %d, Adjacent neighbor count is %d" % (len(mine), len(full)))
        for n in full:
            extra = {"DR": "  (Designated Router)", "BDR": "  (Backup Designated Router)"}.get(n["role"], "")
            L.append("    Adjacent with neighbor %s%s" % (n["rid"], extra))
        L.append("  Suppress hello for 0 neighbor(s)")
    return "\n".join(L)


def show_ospf(pid, proc, ifaces, sec):
    g = sec.get("general", {})
    if not g:
        return ""
    areas = g.get("areas", {})
    L = [' Routing Process "ospf %s" with ID %s' % (pid, g.get("routerId", "")),
         " Supports only single TOS(TOS0) routes", " Supports opaque LSA"]
    if len(areas) > 1:
        L.append(" It is an area border router")
    if proc.get("redistribute") or proc.get("default_originate") is not None:
        L.append(" It is an autonomous system boundary router")
    L += [" SPF schedule delay 5 secs, Hold time between two SPFs 10 secs",
          " Minimum LSA interval 5 secs. Minimum LSA arrival 1 secs",
          " Number of external LSA %d. Checksum Sum 0x%06x" % (g.get("lsaExternalCounter", 0),
                                                              g.get("lsaExternalChecksum", 0)),
          " Number of areas in this router is %d. %d normal 0 stub 0 nssa" % (len(areas), len(areas)),
          " Reference bandwidth unit is %d mbps" % (proc.get("ref_bw") or 100)]
    for key in sorted(areas, key=lambda k: int(_area(k))):
        a = areas[key]
        num = _area(key)
        total = sum(a.get(k, 0) for k in ("lsaRouterNumber", "lsaNetworkNumber", "lsaSummaryNumber",
                                          "lsaAsbrNumber", "lsaNssaNumber"))
        L += ["    Area %s" % ("BACKBONE(0)" if num == "0" else num),
              "        Number of interfaces in this area is %d" % a.get("areaIfTotalCounter", 0),
              "        Area has no authentication",
              "        SPF algorithm executed %d times" % a.get("spfExecutedCounter", 0),
              "        Number of LSA %d. Checksum Sum 0x%06x" % (
                  total, sum(a.get(k, 0) for k in ("lsaRouterChecksum", "lsaNetworkChecksum",
                                                   "lsaSummaryChecksum", "lsaAsbrChecksum")) & 0xFFFFFF)]
    return "\n".join(L)


def _lsa(e, tail=""):
    return ("%-15s %-15s %-11s 0x%-8s 0x%s %s" % (
        e.get("linkStateId", ""), e.get("advertisingRouter", ""), e.get("lsaAge", 0),
        e.get("lsaSeqNumber", ""), str(e.get("checksum", "")).rjust(6, "0"), tail)).rstrip()


def show_database(pid, proc, ifaces, sec):
    rid = sec.get("general", {}).get("routerId", "")
    L = ["            OSPF Router with ID (%s) (Process ID %s)" % (rid, pid)]
    head = "Link ID         ADV Router      Age         Seq#       Checksum"
    for key, field, title in (("router", "routerLinkStates", "Router Link States"),
                              ("network", "networkLinkStates", "Net Link States"),
                              ("summary", "summaryLinkStates", "Summary Net Link States"),
                              ("asbr", "asbrSummaryLinkStates", "Summary ASB Link States")):
        areas = (sec.get(key, {}).get(field) or {})
        areas = areas.get("areas", {}) if isinstance(areas, dict) else {}
        for area in sorted(areas, key=lambda k: int(_area(k))):
            if not areas[area]:
                continue
            L += ["", "                %s (Area %s)" % (title, _area(area)), "",
                  head + (" Link count" if key == "router" else "")]
            L += [_lsa(e, str(e.get("numOfLinks", "")) if key == "router" else "") for e in areas[area]]
    ext = sec.get("external", {}).get("asExternalLinkStates") or []
    if ext:
        L += ["", "                Type-5 AS External Link States", "", head + " Tag"]
        L += [_lsa(e, str(e.get("externalRouteTag", 0))) for e in ext]
    return "\n".join(L)


def show_protocols(pid, proc, ifaces, sec):
    g = sec.get("general", {})
    n = max(1, len(g.get("areas", {})))
    L = ['Routing Protocol is "ospf %s"' % pid,
         "  Outgoing update filter list for all interfaces is not set ",
         "  Incoming update filter list for all interfaces is not set ",
         "  Router ID %s" % (g.get("routerId") or P.router_id(proc, ifaces))]
    if proc.get("redistribute"):
        L.append("  Redistributing External Routes from, %s" % ", ".join(proc["redistribute"]))
    L += ["  Number of areas in this router is %d. %d normal 0 stub 0 nssa" % (n, n), "  Maximum path: 4",
          "  Routing for Networks:"]
    L += ["    %s %s area %s" % (x["net"], x["wild"], x["area"]) for x in proc.get("networks", [])]
    own = [i for i in ifaces if (i["cfg"].get("ospf") or {}).get("area") is not None]
    if own:
        L.append("  Routing on Interfaces Configured Explicitly:")
        L += ["    %s area %s" % (i["long"], i["cfg"]["ospf"]["area"]) for i in own]
    passive = [i["long"] for i in ifaces if P.is_passive(proc, i["name"]) and P.area_of(proc, i) is not None]
    if passive:
        L.append("  Passive Interface(s): ")
        L += ["    %s" % p for p in passive]
    L += ["  Routing Information Sources:  ", "    Gateway         Distance      Last Update "]
    L += ["    %-15s      110      00:00:00" % rid
          for rid in sorted({x["rid"] for x in _neighbors(sec, ifaces)})]
    L.append("  Distance: (default is 110)")
    return "\n".join(L)


# --- rutas -----------------------------------------------------------------------
def ospf_routes(sec, names):
    """Entradas para show ip route a partir de zebra (seleccionadas) y el tipo de ospfd."""
    types = sec.get("rtype", {})
    out = []
    for prefix, items in sorted(sec.get("route", {}).items()):
        for r in items:
            if r.get("protocol") != "ospf" or not r.get("selected"):
                continue
            net, length = prefix.split("/")
            kind = str(types.get(prefix, {}).get("routeType", "N")).strip()
            code = {"N": "O", "N IA": "O IA", "N E1": "O E1", "N E2": "O E2"}.get(kind, "O")
            if int(length) == 0:
                code = code.replace("O ", "O*") if " " in code else "O*IA"
            paths, via = [], None
            for h in r.get("nexthops", []):
                if not h.get("active") or not h.get("ip"):
                    continue
                via = via or h["ip"]
                dev = h.get("interfaceName", "")
                paths.append({"text": "[%d/%d] via %s, %s, %s" % (
                    r.get("distance", 110), r.get("metric", 0), h["ip"], r.get("uptime", "00:00:00"),
                    names.get(dev, dev))})
            if paths:
                out.append({"code": code, "net": P._ip(net), "len": int(length), "paths": paths, "via": via})
    return out


def merge_routes(entries, ospf):
    """Quita las S flotantes que OSPF desplazó y añade las O."""
    taken = {(e["net"], e["len"]) for e in ospf}
    keep = [e for e in entries if not (e["code"].startswith("S") and (e["net"], e["len"]) in taken)]
    return keep + list(ospf)


# --- HSRP ------------------------------------------------------------------------
def _parse_hsrp(text):
    inst, now, hist, cur, name = {}, 0, {}, None, None
    for line in (text or "").splitlines():
        s = line.strip()
        if line.startswith("##now"):
            now, cur, name = int(s.split()[1]), None, None
        elif line.startswith("##hs"):
            name = s.split("/")[-1].replace(".state", "")
            hist[name], cur = [], None
        elif name is not None:
            f = s.split()
            if len(f) == 2 and f[1].isdigit():
                hist[name].append((f[0], int(f[1])))
        elif s.startswith("VRRP Instance = "):
            cur = inst.setdefault(s.split("= ", 1)[1], {})
        elif cur is not None and " = " in s:
            key, value = s.split(" = ", 1)
            cur.setdefault(key.strip(), value.strip())
    return inst, hist, now


_HS = {"MASTER": "Active", "BACKUP": "Standby", "FAULT": "Init", "STOP": "Init"}


def _hsrp_rows(ifaces, text):
    inst, hist, now = _parse_hsrp(text)
    for itf, num, g, ver in P.hsrp_groups(ifaces):
        name = P.instance(num, itf["dev"])
        d, h = inst.get(name, {}), hist.get(name, [])
        state = _HS.get(d.get("State", h[-1][0] if h else "STOP"), "Init")
        if not itf["up"]:
            state = "Init"
        yield itf, num, g, ver, d, h, now, state


def show_standby(ifaces, text, long_name):
    up = {i["name"]: i["up"] for i in ifaces}
    L = []
    for itf, num, g, ver, d, hist, now, state in _hsrp_rows(ifaces, text):
        mac = P.vmac(num, ver).replace(":", "")
        mac = "%s.%s.%s" % (mac[:4], mac[4:8], mac[8:])
        conf = g.get("priority", 100)
        eff = d.get("Effective priority", conf)
        L.append("%s - Group %d%s" % (itf["long"], num, " (version 2)" if ver == 2 else ""))
        L.append("  State is %s" % state)
        L.append("    %d state changes, last state change %s" % (
            len(hist), _hms(now - hist[-1][1]) if hist else "never"))
        L += ["  Virtual IP address is %s" % g["ip"],
              "  Active virtual MAC address is %s" % (mac if state != "Init" else "unknown"),
              "    Local virtual MAC address is %s (v%d default)" % (mac, ver),
              "  Hello time %d sec, hold time %d sec" % (g.get("hello", 3), g.get("hold", 10)),
              "  Preemption %s" % ("enabled" if g.get("preempt") else "disabled")]
        if state == "Active":
            L += ["  Active router is local", "  Standby router is unknown"]
        elif state == "Standby":
            L += ["  Active router is %s, priority %s" % (d.get("Master router", "unknown"),
                                                          d.get("Master priority", "unknown")),
                  "  Standby router is local"]
        else:
            L += ["  Active router is unknown", "  Standby router is unknown"]
        L.append("  Priority %s (%s)" % (eff, "configured %d" % conf if "priority" in g else "default 100"))
        L += ["    Track interface %s state %s decrement %d" % (long_name(t), "Up" if up.get(t) else "Down", n)
              for t, n in sorted(g.get("track", {}).items())]
        L.append('  Group name is "hsrp-%s-%d" (default)' % (itf["short"], num))
    return "\n".join(L)


def show_standby_brief(ifaces, text, long_name):
    L = ["                     P indicates configured to preempt.", "                     |",
         "Interface   Grp  Pri P State    Active          Standby         Virtual IP"]
    for itf, num, g, ver, d, hist, now, state in _hsrp_rows(ifaces, text):
        active = {"Active": "local", "Standby": d.get("Master router", "unknown")}.get(state, "unknown")
        standby = "local" if state == "Standby" else "unknown"
        L.append("%-11s %-4d %-3s %s %-8s %-15s %-15s %s" % (
            itf["short"].replace("Vlan", "Vl"), num, d.get("Effective priority", g.get("priority", 100)),
            "P" if g.get("preempt") else " ", state, active, standby, g["ip"]))
    return "\n".join(L)


# --- mensajes asíncronos -----------------------------------------------------------
def adjacency_messages(pid, previous, ifaces, sec):
    now = {(n["rid"], n["dev"]): n for n in _neighbors(sec, ifaces) if n["state"] == "FULL"}
    msgs = []
    by_dev = {i["dev"]: i for i in ifaces}
    for key in sorted(set(previous) | set(now)):
        rid, dev = key
        itf = by_dev.get(dev)
        name = itf["long"] if itf else dev
        head = "%%OSPF-5-ADJCHG: Process %s, Nbr %s on %s from " % (pid, rid, name)
        if key not in previous:
            msgs.append(head + "LOADING to FULL, Loading Done")
        elif key not in now:
            why = "Dead timer expired" if itf and itf["up"] else "Interface down or detached"
            msgs.append(head + "FULL to DOWN, Neighbor Down: " + why)
    return msgs, {k: True for k in now}


def hsrp_messages(seen, ifaces, text, long_name):
    _, hist, _ = _parse_hsrp(text)
    msgs, out = [], {}
    for itf, num, g, ver in P.hsrp_groups(ifaces):
        name = P.instance(num, itf["dev"])
        lines = hist.get(name, [])
        start = seen.get(name, 0)
        if start > len(lines):
            start = 0
        last = _HS.get(lines[start - 1][0], "Init") if start else "Listen"
        for state, _ts in lines[start:]:
            new = _HS.get(state, "Init")
            if new != last:
                msgs.append("%%HSRP-5-STATECHANGE: %s Grp %d state %s -> %s" % (itf["long"], num, last, new))
                last = new
        out[name] = len(lines)
    return msgs, out
