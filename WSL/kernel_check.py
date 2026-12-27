#!/usr/bin/env python3
"""¿Qué funciones de red soporta este kernel (WSL2)? Prueba real en un netns temporal.

    sudo python3 kernel_check.py        imprime OK / FALTA por función

console_server.py lo usa para avisar en la CLI cuando un comando queda guardado pero
el kernel no puede aplicarlo.
"""
import os
import re
import subprocess
import sys

# función: (comandos a probar, explicación, comandos IOS afectados)
FEATURES = {
    "bridge_vlan": ([["ip", "link", "add", "br9", "type", "bridge", "vlan_filtering", "1"]],
                    "VLAN en switches (bridge con vlan_filtering)",
                    r"^\s*(sw\S*\s+(mo|acc|tr)|vlan\s+\d)"),
    "vlan": ([["ip", "link", "add", "v9a", "type", "veth", "peer", "name", "v9b"],
              ["ip", "link", "add", "link", "v9a", "name", "v9a.10", "type", "vlan", "id", "10"]],
             "subinterfaces dot1Q y SVI (8021q)", r"^\s*(encap\S*\s+dot|int\S*\s+vlan)"),
    "bonding": ([["ip", "link", "add", "bo9", "type", "bond", "mode", "802.3ad"]],
                "EtherChannel (bonding)", r"^\s*channel-g"),
    "dummy": ([["ip", "link", "add", "du9", "type", "dummy"]],
              "interfaces Loopback (dummy)", r"^\s*int\S*\s+lo"),
    "macvlan": ([["ip", "link", "add", "m9a", "type", "veth", "peer", "name", "m9b"],
                 ["ip", "link", "add", "link", "m9a", "name", "m9c", "type", "macvlan", "mode", "bridge"]],
                "HSRP: MAC virtual (macvlan)", r"^\s*standby\s"),
    "nft_bridge": ([["nft", "add", "table", "bridge", "t9"]],
                   "port-security (nftables bridge)", r"^\s*sw\S*\s+port-s"),
    "nft_nat": ([["nft", "add", "table", "ip", "t9"],
                 ["nft", "add chain ip t9 c { type nat hook postrouting priority 100; }"]],
                "NAT/PAT (nftables nat)", r"^\s*ip\s+nat\s"),
    "conntrack": ([["nft", "add", "table", "ip", "t8"],
                   ["nft", "add chain ip t8 c { type filter hook input priority 0; }"],
                   ["nft", "add", "rule", "ip", "t8", "c", "ct", "state", "established", "accept"]],
                  "ACL 'established' y NAT (nf_conntrack)", r"established|^\s*ip\s+nat\s+in\S*\s+so"),
    "nft_filter": ([["nft", "add", "table", "ip", "t7"],
                    ["nft", "add chain ip t7 c { type filter hook prerouting priority -150; }"],
                    ["nft", "add", "rule", "ip", "t7", "c", "reject"]],
                   "ACL (nftables reject en prerouting)", r"^\s*(ip\s+)?access-(list|group|class)"),
}


def _run(argv):
    try:
        return subprocess.run(argv, capture_output=True, timeout=10).returncode == 0
    except (OSError, subprocess.TimeoutExpired):
        return False


def probe(run=_run):
    """-> (faltan, comprobado). Sin permisos para crear netns: (set(), False)."""
    ns = "rvr-kcheck-%d" % os.getpid()
    if not run(["ip", "netns", "add", ns]):
        return set(), False
    have_nft = run(["nft", "--version"])
    missing = set()
    try:
        for name, (cmds, _, _) in FEATURES.items():
            if cmds[0][0] == "nft" and not have_nft:
                continue                  # sin nft en el host no se puede saber
            if not all(run(["ip", "netns", "exec", ns] + c) for c in cmds):
                missing.add(name)
    finally:
        run(["ip", "netns", "del", ns])
    return missing, True


LOCK_TEST = (
    "if nft add table bridge t9 2>/dev/null; then nft delete table bridge t9; echo nft; exit; fi; "
    "ip link add br9 type bridge && ip link add p9a type veth peer name p9b && ip link set p9a master br9 "
    "|| { echo unknown; exit; }; "
    "bridge link set dev p9a learning on locked on mab on 2>/dev/null && { echo lock; exit; }; "
    "bridge link set dev p9a learning off locked on 2>/dev/null && { echo lock-nomab; exit; }; "
    "bridge link help 2>&1 | grep -q locked && echo none || echo unknown")
PSEC_TEXT = {"nft": "nftables bridge", "lock": "puerto bloqueado + MAB (bridge link locked/mab)",
             "lock-nomab": "puerto bloqueado SIN MAB: descarta, pero no cuenta violaciones ni apaga",
             "none": "ninguno: la configuración se guarda pero no se aplica",
             "unknown": "no se pudo comprobar aquí; console_server lo decide dentro de cada switch"}


def psec_backend(output=None):
    """-> "nft" | "lock" | "lock-nomab" | "none" | "unknown". Prueba con las herramientas de la
    imagen del switch (el iproute2 del host puede ser antiguo) y, si no, en un netns."""
    def out(argv):
        try:
            p = subprocess.run(argv, capture_output=True, text=True, timeout=30)
            return p.stdout.strip().split()[-1] if p.returncode == 0 and p.stdout.strip() else "unknown"
        except (OSError, subprocess.TimeoutExpired):
            return "unknown"
    out = output or out
    res = out(["docker", "run", "--rm", "--network", "none", "--cap-add", "NET_ADMIN", "--pull", "never",
               "redes-vr/switch:1", "sh", "-c", LOCK_TEST])
    if res not in ("unknown", "none"):
        return res
    ns = "rvr-psec-%d" % os.getpid()
    if _run(["ip", "netns", "add", ns]):
        try:
            host = out(["ip", "netns", "exec", ns, "sh", "-c", LOCK_TEST])
        finally:
            _run(["ip", "netns", "del", ns])
        if host != "unknown":
            return host
    return res


def warnings_for(line, missing):
    return ["%% AVISO (REDES-VR): el kernel no soporta %s. El comando se guarda pero NO se aplica."
            % FEATURES[n][1] for n in sorted(missing)
            if not line.lstrip().lower().startswith(("no ", "sh", "do ")) and
            re.search(FEATURES[n][2], line, re.I)]


if __name__ == "__main__":
    missing, checked = probe()
    if not checked:
        sys.exit("No se pudo comprobar (ejecuta con sudo).")
    backend = psec_backend()
    for name, (_, text, _) in FEATURES.items():
        if name == "nft_bridge":
            if backend in ("lock", "lock-nomab"):
                missing.discard(name)
            print("%-6s port-security, backend: %s" % ("FALTA" if name in missing else "OK", PSEC_TEXT[backend]))
            continue
        print("%-6s %s" % ("FALTA" if name in missing else "OK", text))
    sys.exit(1 if missing else 0)
