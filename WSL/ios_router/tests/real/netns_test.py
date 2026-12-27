#!/usr/bin/env python3
"""Prueba de ACL, NAT/PAT y DHCP del router con el kernel REAL (netns + veth + nftables).

    sudo python3 ios_router/tests/real/netns_test.py
Requiere: iproute2, nftables, dnsmasq, conntrack, ping (iputils) y udhcpc.
Solo crea netns con prefijo 'rt_' y los borra al terminar. No necesita Docker.

  pc1 (10.10/24) -- Gi0/0 [r1] Gi0/1 -- srv (200.1.1.2, sin ruta de vuelta: exige NAT)
  pc2 (20.10/24) -- Gi0/2 [r1] Gi0/3 -- [r2] Gi0/0   (r2: servidor DHCP remoto)
"""
import os
import shutil
import subprocess
import sys
import tempfile
import time

sys.path.insert(0, os.path.abspath(os.path.join(os.path.dirname(__file__), "..", "..", "..")))

from ios_router import IOSRouterSession, LinuxRouterBackend, InterfaceMap, dhcp   # noqa: E402

NS = ("rt_r1", "rt_r2", "rt_pc1", "rt_pc2", "rt_srv")
TMP = tempfile.mkdtemp(prefix="rt_netns_")
RESULTS = []
BG = []


def sh(cmd, ns=None, timeout=30):
    argv = (["ip", "netns", "exec", ns] if ns else []) + (cmd if isinstance(cmd, list) else ["sh", "-c", cmd])
    try:
        p = subprocess.run(argv, capture_output=True, text=True, timeout=timeout)
    except subprocess.TimeoutExpired:
        return 124, "timeout"
    return p.returncode, p.stdout + p.stderr


def check(name, ok, detail=""):
    RESULTS.append(ok)
    print("%s  %s" % ("PASS" if ok else "FAIL", name))
    if not ok and detail:
        print("      " + str(detail).replace("\n", "\n      "))


class NetnsExecutor:
    def __init__(self, ns):
        self.ns, self.errors = ns, []

    def run(self, cmds):
        out = []
        for c in cmds:
            # dnsmasq queda en segundo plano: sin tuberías que esperar
            p = subprocess.run(["ip", "netns", "exec", self.ns] + list(c), stdout=subprocess.DEVNULL,
                               stderr=subprocess.PIPE, text=True, timeout=20)
            if p.returncode and "del" not in c[:3]:
                self.errors.append((c, p.stderr))
            out.append((p.returncode, "", p.stderr))
        return out


def router(name, ns):
    be = LinuxRouterBackend(InterfaceMap(ports=4), drop_mgmt_default=False, kill_all=False)
    be.RELAY_PIDFILE = os.path.join(TMP, name + ".pid")
    be.RELAY_LOG = os.path.join(TMP, name + ".log")
    ex = NetnsExecutor(ns)
    s = IOSRouterSession(name, backend=be, executor=ex, link_aware=False)
    s.bootstrap()
    for p in s.ports:
        s.set_link(p, True)
    s.execute("enable")
    s.ns = ns
    return s


def cli(s, *lines):
    """Ejecuta líneas IOS; si queda un trabajo (show/ping), lo corre en el netns."""
    out = []
    for line in lines:
        out.append(s.execute(line))
        job = s.take_job()
        if job:
            _, text = sh(job["argv"], s.ns, timeout=job["timeout"])
            out.append(job["format"](text))
    return "\n".join(out)


def ping(ns, ip, count=2):
    rc, out = sh(["ping", "-n", "-c", str(count), "-i", "0.2", "-W", "1", ip], ns)
    return rc == 0, out


SERVER = """
import socket,threading,sys
def serve(port):
    s=socket.socket(); s.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1); s.bind(('0.0.0.0',port)); s.listen(20)
    while True:
        c,a=s.accept(); c.sendall(a[0].encode()); c.close()
for p in map(int, sys.argv[1:]): threading.Thread(target=serve,args=(p,)).start()
"""
CLIENT = """
import socket,sys
try:
    s=socket.create_connection((sys.argv[1],int(sys.argv[2])),2); print(s.recv(100).decode())
except Exception as e:
    print('ERR', type(e).__name__)
"""


def serve(ns, *ports):
    BG.append(subprocess.Popen(["ip", "netns", "exec", ns, sys.executable, "-c", SERVER] + [str(p) for p in ports]))


def connect(ns, ip, port):
    return sh([sys.executable, "-c", CLIENT, ip, str(port)], ns)[1].strip()


def cleanup():
    for p in BG:
        p.kill()
    for f in os.listdir(TMP):
        if f.endswith(".pid"):
            sh("kill $(cat %s) 2>/dev/null; true" % os.path.join(TMP, f))
    for ns in NS:
        sh(["ip", "netns", "del", ns])
    shutil.rmtree(TMP, ignore_errors=True)


def build():
    for ns in NS:
        sh(["ip", "netns", "del", ns])
        rc, out = sh(["ip", "netns", "add", ns])
        assert rc == 0, out
        sh("ip link set lo up", ns)
    links = (("rt_r1", "eth1", "rt_pc1", "eth0"), ("rt_r1", "eth2", "rt_srv", "eth0"),
             ("rt_r1", "eth3", "rt_pc2", "eth0"), ("rt_r1", "eth4", "rt_r2", "eth1"))
    for a, da, b, db in links:
        rc, out = sh("ip link add rtA type veth peer name rtB && ip link set rtA netns %s && ip link set rtB netns %s"
                     % (a, b))
        assert rc == 0, out
        sh("ip link set rtA name %s; ip link set %s up" % (da, da), a)
        sh("ip link set rtB name %s; ip link set %s up" % (db, db), b)
    for n, ip, gw in (("rt_pc1", "192.168.10.10", "192.168.10.1"), ("rt_pc2", "192.168.20.10", "192.168.20.1")):
        sh("ip addr add %s/24 dev eth0; ip route add default via %s" % (ip, gw), n)
    sh("ip addr add 200.1.1.2/24 dev eth0; ip addr add 8.8.8.8/32 dev lo", "rt_srv")


def test_acl(r1):
    check("sin ACL ni NAT no se crean tablas", "redesvr" not in sh("nft list tables", "rt_r1")[1])
    cli(r1, "conf t", "ip route 8.8.8.8 255.255.255.255 200.1.1.2", "end")
    check("base: pc1 -> pc2 enruta", ping("rt_pc1", "192.168.20.10")[0])
    cli(r1, "conf t", "access-list 10 deny host 192.168.10.10", "access-list 10 permit any",
        "int g0/0", "ip access-group 10 in", "end")
    ok, out = ping("rt_pc1", "192.168.20.10")
    check("ACL estándar in: pc1 bloqueado", not ok, out)
    check("ICMP admin prohibited desde la IP de entrada", "From 192.168.10.1" in out and "filtered" in out.lower(), out)
    check("pc2 sigue llegando a su gateway", ping("rt_pc2", "192.168.20.1")[0])
    show = cli(r1, "show access-lists")
    check("show access-lists con contador real", "10 deny   192.168.10.10 (2 matches)" in show, show)
    cli(r1, "clear access-list counters")
    show = cli(r1, "show access-lists")
    check("clear access-list counters", "matches" not in show, show)
    cli(r1, "conf t", "no access-list 10", "end")
    cli(r1, "conf t", "access-list 10 deny host 192.168.10.10", "access-list 10 permit any", "end")
    ping("rt_pc1", "192.168.10.1", 1)
    cli(r1, "conf t", "access-list 11 permit any", "end")        # otro cambio no borra contadores
    cli(r1, "conf t", "access-list 10 permit 1.2.3.4", "end")
    check("contadores sobreviven a cambios de ACL", "(1 match)" in cli(r1, "show access-lists"),
          cli(r1, "show access-lists"))

    cli(r1, "conf t", "no access-list 10", "int g0/0", "no ip access-group 10 in", "exit",
        "ip access-list extended WEB", "deny tcp 192.168.10.0 0.0.0.255 host 192.168.20.10 eq 80",
        "permit tcp any any range 8000 8001 log", "permit icmp any any echo", "exit",
        "int g0/0", "ip access-group WEB in", "end")
    check("extendida: tcp/80 denegado", connect("rt_pc1", "192.168.20.10", 80).startswith("ERR"))
    check("extendida: tcp/8000 permitido", connect("rt_pc1", "192.168.20.10", 8000) == "192.168.10.10")
    check("extendida: ping echo permitido", ping("rt_pc1", "192.168.20.10")[0])
    check("extendida: deny implícito (udp/tcp 81)", connect("rt_pc1", "192.168.20.10", 9000).startswith("ERR"))
    cli(r1, "conf t", "int g0/0", "no ip access-group WEB in", "exit", "ip access-list extended EST",
        "permit tcp any any established", "exit", "int g0/2", "ip access-group EST in", "end")
    check("established: la vuelta pasa", connect("rt_pc1", "192.168.20.10", 80) == "192.168.10.10")
    serve("rt_pc1", 81)
    time.sleep(0.5)
    check("established: no se puede iniciar desde pc2", connect("rt_pc2", "192.168.10.10", 81).startswith("ERR"))
    cli(r1, "conf t", "int g0/2", "no ip access-group EST in", "exit",
        "access-list 101 deny ip 192.168.10.0 0.0.1.255 any", "access-list 101 permit ip any any",
        "int g0/2", "ip access-group 101 out", "end")
    check("ACL out: tráfico reenviado bloqueado", not ping("rt_pc1", "192.168.20.10")[0])
    out = cli(r1, "ping 192.168.20.10")
    check("ACL out no filtra el ping del propio router", "!!!!!" in out, out)
    cli(r1, "conf t", "int g0/2", "no ip access-group 101 out", "exit",
        "access-list 102 deny ip 192.168.10.0 0.0.254.255 any", "access-list 102 permit ip any any",
        "int g0/0", "ip access-group 102 in", "end")
    check("wildcard no contigua aplicada en nft", not ping("rt_pc1", "192.168.10.1")[0])
    cli(r1, "conf t", "int g0/0", "no ip access-group 102 in", "end")
    check("quitar el access-group restaura", ping("rt_pc1", "192.168.20.10")[0])

    serve("rt_r1", 22)
    time.sleep(0.5)
    cli(r1, "conf t", "access-list 20 permit 192.168.20.10", "line vty 0 4", "access-class 20 in", "end")
    check("access-class: pc2 entra por tcp/22", connect("rt_pc2", "192.168.20.1", 22) == "192.168.20.10")
    check("access-class: pc1 rechazado", connect("rt_pc1", "192.168.10.1", 22).startswith("ERR"))
    cli(r1, "conf t", "line vty 0 4", "no access-class 20 in", "end")


def test_nat(r1):
    check("sin NAT el servidor no sabe volver", not ping("rt_pc1", "200.1.1.2")[0])
    cli(r1, "conf t", "access-list 1 permit 192.168.10.0 0.0.0.255", "int g0/0", "ip nat inside",
        "int g0/1", "ip nat outside", "exit", "ip nat inside source list 1 interface g0/1 overload", "end")
    check("PAT por interfaz: ping", ping("rt_pc1", "200.1.1.2")[0], r1.executor.errors)
    check("PAT: el servidor ve 200.1.1.1", connect("rt_pc1", "200.1.1.2", 80) == "200.1.1.1")
    check("fuera de la ACL no se traduce", not ping("rt_pc2", "200.1.1.2")[0])
    tr = cli(r1, "show ip nat translations")
    check("show ip nat translations (conntrack real)",
          "200.1.1.1:" in tr and "192.168.10.10:" in tr and "tcp " in tr and "icmp" in tr, tr)
    print(tr)
    st = cli(r1, "show ip nat statistics")
    check("show ip nat statistics con hits", "Misses: 0" not in st and "Hits: 0 " not in st, st)
    cli(r1, "clear ip nat translation *")
    tr = cli(r1, "show ip nat translations")
    check("clear ip nat translation *", "192.168.10.10" not in tr, tr)

    cli(r1, "conf t", "no ip nat inside source list 1 interface g0/1 overload",
        "ip nat pool P 200.1.1.20 200.1.1.22 netmask 255.255.255.0",
        "ip nat inside source list 1 pool P overload", "end")
    got = connect("rt_pc1", "200.1.1.2", 80)
    check("PAT con pool (ARP de las direcciones del pool)", got in ("200.1.1.20", "200.1.1.21", "200.1.1.22"), got)

    cli(r1, "conf t", "ip nat inside source static 192.168.10.10 200.1.1.5", "end")
    check("NAT estático: desde dentro sale como 200.1.1.5", connect("rt_pc1", "200.1.1.2", 80) == "200.1.1.5")
    check("NAT estático: desde fuera se llega al host", connect("rt_srv", "200.1.1.5", 8000) == "200.1.1.2",
          sh("ip neigh", "rt_srv")[1])
    check("NAT estático: ping desde fuera", ping("rt_srv", "200.1.1.5")[0])
    tr = cli(r1, "show ip nat translations")
    check("estática listada con ---", any(l.startswith("--- 200.1.1.5 ") for l in tr.splitlines()), tr)

    cli(r1, "conf t", "no ip nat inside source static 192.168.10.10 200.1.1.5",
        "ip nat inside source static tcp 192.168.10.10 80 200.1.1.1 8080", "end")
    # pc1 tiene un servidor en 81; levantar otro en 80 para el port-forward
    serve("rt_pc1", 80)
    time.sleep(0.5)
    check("port forwarding estático 8080 -> pc1:80", connect("rt_srv", "200.1.1.1", 8080) == "200.1.1.2")
    cli(r1, "conf t", "no ip nat inside source static tcp 192.168.10.10 80 200.1.1.1 8080",
        "no ip nat inside source list 1 pool P overload", "end")
    check("al quitar las reglas deja de traducir", not ping("rt_pc1", "200.1.1.2")[0])
    check("alias /32 retirados", "200.1.1.20" not in sh("ip addr show eth2", "rt_r1")[1])


def udhcpc(ns):
    script = os.path.join(TMP, "udhcpc.sh")
    with open(script, "w") as fh:
        fh.write('#!/bin/sh\n[ "$1" = bound ] || exit 0\necho "IP=$ip MASK=$subnet GW=$router DNS=$dns '
                 'DOM=$domain LEASE=$lease"\nip addr flush dev $interface\n'
                 'ip addr add $ip/$mask dev $interface\nip route replace default via $router\n')
    os.chmod(script, 0o755)
    sh("ip addr flush dev eth0", ns)
    return sh(["udhcpc", "-i", "eth0", "-f", "-q", "-n", "-t", "5", "-T", "2", "-s", script], ns)[1]


def test_dhcp(r1):
    dhcp.LEASE_FILE = os.path.join(TMP, "r1.leases")
    cli(r1, "conf t", "ip dhcp excluded-address 192.168.10.1 192.168.10.20", "ip dhcp pool LAN10",
        "network 192.168.10.0 255.255.255.0", "default-router 192.168.10.1", "dns-server 8.8.8.8",
        "domain-name lab.local", "lease 2", "end")
    time.sleep(1)
    out = udhcpc("rt_pc1")
    check("DHCP: primera libre tras excluded + opciones",
          "IP=192.168.10.21 " in out and "GW=192.168.10.1" in out and "DNS=8.8.8.8" in out
          and "DOM=lab.local" in out and "LEASE=172800" in out, out + str(r1.executor.errors))
    b = cli(r1, "show ip dhcp binding")
    check("show ip dhcp binding", "192.168.10.21" in b and "Automatic" in b, b)
    print(b)
    p = cli(r1, "show ip dhcp pool")
    check("show ip dhcp pool cuenta la concesión", " Leased addresses               : 1" in p, p)
    cli(r1, "clear ip dhcp binding *")
    time.sleep(1)
    check("clear ip dhcp binding", "192.168.10.21" not in cli(r1, "show ip dhcp binding"))
    check("el servidor sigue tras el clear", "IP=192.168.10.21" in udhcpc("rt_pc1"))

    # relay: r2 es el servidor DHCP de la LAN de pc2
    r2 = router("r2", "rt_r2")
    cli(r2, "conf t", "int g0/0", "ip address 10.0.0.2 255.255.255.252", "no shutdown", "exit",
        "ip route 192.168.20.0 255.255.255.0 10.0.0.1", "ip dhcp excluded-address 192.168.20.1 192.168.20.50",
        "ip dhcp pool LAN20", "network 192.168.20.0 /24", "default-router 192.168.20.1", "end")
    cli(r1, "conf t", "int g0/3", "ip address 10.0.0.1 255.255.255.252", "no shutdown",
        "int g0/2", "ip helper-address 10.0.0.2", "end")
    time.sleep(1)
    out = udhcpc("rt_pc2")
    log = open(r1.backend.RELAY_LOG).read()[-800:] if os.path.exists(r1.backend.RELAY_LOG) else ""
    check("relay (ip helper-address) + servidor remoto, junto al pool local",
          "IP=192.168.20.51 " in out and "GW=192.168.20.1" in out, out + log + str(r2.executor.errors))
    check("el pool local sigue sirviendo con relay activo", "IP=192.168.10.21" in udhcpc("rt_pc1"))


def test_day_to_day(r1):
    out = cli(r1, "show interfaces g0/0")
    mac = sh("cat /sys/class/net/eth1/address", "rt_r1")[1].strip().replace(":", "")
    check("show interfaces: MAC real", "%s.%s.%s" % (mac[:4], mac[4:8], mac[8:]) in out, out)
    check("show interfaces: contadores reales", "     0 packets input" not in out, out)
    ping("rt_pc1", "192.168.10.1", 1)
    arp = cli(r1, "show arp")
    check("show arp (vecinos reales)", "192.168.10.21" in arp or "192.168.10.10" in arp, arp)
    print(arp)
    out = cli(r1, "ping", "", "192.168.20.51", "3", "", "", "y", "g0/0", "", "", "", "", "", "")
    check("ping extendido con origen", "Success rate is 100 percent (3/3)" in out, out)
    cli(r1, "conf t", "ip host PC2 192.168.20.51", "end")
    out = cli(r1, "ping PC2")
    check("ip host resuelve en ping", "!!!!!" in out, out)
    cli(r1, "conf t", "no ip host PC2", "end")


def test_ping_u(r1):
    """Ping del router a través de r2 con ACL: IOS muestra UUUUU."""
    r2 = IOSRouterSession("r2x")          # solo para construir la ACL con la CLI
    for line in ("enable", "conf t", "access-list 1 deny any", "int g0/0", "ip access-group 1 in", "end"):
        r2.execute(line)
    sh(r2.backend.filter_commands(None, r2.running)[-1], "rt_r2")
    out = cli(r1, "ping 10.0.0.2")
    check("ping bloqueado por ACL -> UUUUU", "UUUUU" in out, out)


def main():
    if os.geteuid() != 0:
        sys.exit("ejecutar como root")
    try:
        build()
        r1 = router("r1", "rt_r1")
        cli(r1, "conf t", "int g0/0", "ip add 192.168.10.1 255.255.255.0", "no shut",
            "int g0/1", "ip add 200.1.1.1 255.255.255.0", "no shut",
            "int g0/2", "ip add 192.168.20.1 255.255.255.0", "no shut", "end")
        serve("rt_pc2", 80, 8000, 9000 + 1)
        serve("rt_pc1", 8000)
        serve("rt_srv", 80)
        time.sleep(0.8)
        test_acl(r1)
        test_nat(r1)
        test_dhcp(r1)
        test_day_to_day(r1)
        test_ping_u(r1)
        check("ningún comando del backend falló", not r1.executor.errors, r1.executor.errors)
    finally:
        cleanup()
    print("\n%d/%d pruebas reales OK" % (sum(RESULTS), len(RESULTS)))
    sys.exit(0 if all(RESULTS) else 1)


if __name__ == "__main__":
    main()
