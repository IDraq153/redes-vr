#!/usr/bin/env python3
"""OSPF y HSRP con el kernel REAL: triángulo R1-RA1-R2 + LAN HSRP, sin Docker.

    sudo python3 ios_router/tests/real/ospf_hsrp_netns.py [--dejar]

Requiere frr, keepalived, iproute2, arping (iputils-arping o busybox) y unshare/nsenter.
Cada "contenedor" es un netns + espacios de montaje y PID propios; un `docker` falso hace
de `docker exec`. Se usa el código real: console_server.RouterDevice -> ios_router ->
FRR/keepalived. Solo toca netns con prefijo net2-.

   pc1 --+-- sw(bridge) --- R1 g0/2 ,  RA1 g0/2      (LAN HSRP 192.168.10.0/24, VIP .254)
   R1 g0/0 --- g0/0 RA1 g0/1 --- g0/1 R2 g0/0 --- g0/1 R1
   R2 g0/2 --- pc2 (192.168.30.0/24)
"""
import asyncio
import os
import signal
import stat
import subprocess
import sys
import tempfile
import time

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(os.path.dirname(os.path.dirname(HERE)))
sys.path.insert(0, ROOT)

NODES = ("r1", "ra1", "r2", "sw", "pc1", "pc2")
WORK = tempfile.mkdtemp(prefix="net2-real-")
HOLDERS = {}
OK = FAIL = 0


def sh(*argv, check=True):
    p = subprocess.run(argv, capture_output=True, text=True, timeout=60)
    if check and p.returncode:
        raise RuntimeError("%s: %s" % (" ".join(argv), p.stderr.strip()))
    return p.stdout


def x(node, *argv):
    """Ejecuta argv dentro del "contenedor" node."""
    return subprocess.run(["nsenter", "-t", str(HOLDERS[node]), "-m", "-n", "-p", "--"] + list(argv),
                          capture_output=True, text=True, timeout=40)


def ping(node, ip, count=2):
    return x(node, "ping", "-c", str(count), "-W", "1", ip).returncode == 0


def check(name, cond, detail=""):
    global OK, FAIL
    if cond:
        OK += 1
        print("OK    " + name)
    else:
        FAIL += 1
        print("FALLO " + name)
        for line in str(detail).splitlines()[-25:]:
            print("      | " + line)


def wait(fn, seconds=60):
    end = time.time() + seconds
    while time.time() < end:
        if fn():
            return True
        time.sleep(1)
    return False


def setup():
    teardown_ns()
    for n in NODES:
        ns = "net2-" + n
        sh("ip", "netns", "add", ns)
        p = subprocess.Popen(
            ["ip", "netns", "exec", ns, "unshare", "-m", "-p", "-f", "--mount-proc", "--propagation", "private",
             "sh", "-c", "mount -t tmpfs none /tmp; mount -t tmpfs none /run; mount -t tmpfs none /etc/frr; "
                         "mount -t tmpfs none /var/tmp; exec sleep 3600"],
            stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, start_new_session=True)
        HOLDERS[n] = None
        for _ in range(50):
            time.sleep(0.1)
            for pid in sh("ip", "netns", "pids", ns).split():
                try:
                    if open("/proc/%s/comm" % pid).read().strip() == "sleep":
                        HOLDERS[n] = int(pid)
                except OSError:
                    pass
            if HOLDERS[n]:
                break
        assert HOLDERS[n], "no arrancó " + n
        HOLDERS["_" + n] = p
        x(n, "ip", "link", "set", "lo", "up")

    def veth(a, ai, b, bi):
        sh("ip", "link", "add", ai, "netns", "net2-" + a, "type", "veth", "peer", "name", bi, "netns", "net2-" + b)
        x(a, "ip", "link", "set", ai, "up")
        x(b, "ip", "link", "set", bi, "up")

    veth("r1", "nic1", "ra1", "nic1")
    veth("ra1", "nic2", "r2", "nic2")
    veth("r2", "nic1", "r1", "nic2")
    x("sw", "ip", "link", "add", "br0", "type", "bridge")
    x("sw", "ip", "link", "set", "br0", "up")
    for i, (node, nic) in enumerate((("r1", "nic3"), ("ra1", "nic3"), ("pc1", "eth1")), 1):
        veth(node, nic, "sw", "p%d" % i)
        x("sw", "ip", "link", "set", "p%d" % i, "master", "br0")
    veth("r2", "nic3", "pc2", "eth1")
    for pc, ip, gw in (("pc1", "192.168.10.10/24", "192.168.10.254"), ("pc2", "192.168.30.10/24", "192.168.30.1")):
        x(pc, "ip", "addr", "add", ip, "dev", "eth1")
        x(pc, "ip", "route", "add", "default", "via", gw)

    fake = os.path.join(WORK, "docker")
    with open(fake, "w") as fh:
        fh.write("#!/bin/sh\n# docker exec clab-redes-vr-X argv...\nshift\nn=${1##*-}; shift\n"
                 "case $n in %s) ;; *) exit 1 ;; esac\neval p=\\$PID_$n\n"
                 "exec nsenter -t $p -m -n -p -- \"$@\"\n" % "|".join(NODES))
    os.chmod(fake, os.stat(fake).st_mode | stat.S_IEXEC)
    for n in NODES:
        os.environ["PID_" + n] = str(HOLDERS[n])
    os.environ.update(CONSOLE_DOCKER=fake, CONSOLE_TEST="1")


def teardown_ns():
    for n in NODES:
        holder = HOLDERS.pop("_" + n, None)
        if holder is not None:
            try:
                os.killpg(holder.pid, signal.SIGKILL)
            except OSError:
                pass
            holder.wait()
        HOLDERS.pop(n, None)
        subprocess.run(["ip", "netns", "del", "net2-" + n], capture_output=True)


async def ios(dev, *lines):
    """Teclea en la consola real del router (sin TCP): devuelve toda la salida."""
    out = []
    for line in lines:
        async with dev.lock:
            res = dev.session.execute(line)
            await dev.apply_pending()
            job = dev.session.take_job()
            if job is not None:
                rc, o, e = await dev.docker(job["argv"], timeout=job["timeout"])
                res = (res + "\n" if res else "") + job["format"](o + "\n" + e)
        out.append(res or "")
    return "\n".join(out)


async def scenario(cs):
    d = {n: cs.get_device(n) for n in ("r1", "ra1", "r2")}
    for n, dev in d.items():
        check("arranca " + n, await dev.ensure_booted())
    addrs = {"r1": ("10.0.12.1 255.255.255.252", "10.0.13.1 255.255.255.252", "192.168.10.2 255.255.255.0"),
             "ra1": ("10.0.12.2 255.255.255.252", "10.0.23.1 255.255.255.252", "192.168.10.3 255.255.255.0"),
             "r2": ("10.0.13.2 255.255.255.252", "10.0.23.2 255.255.255.252", "192.168.30.1 255.255.255.0")}
    rid = {"r1": "1.1.1.1", "ra1": "2.2.2.2", "r2": "3.3.3.3"}
    for n, dev in d.items():
        L = ["enable", "conf t", "hostname " + n.upper()]
        for i, a in enumerate(addrs[n]):
            L += ["interface g0/%d" % i, "ip address " + a, "no shutdown"]
        if n == "r1":
            L += ["interface g0/2", "standby 1 ip 192.168.10.254", "standby 1 priority 110",
                  "standby 1 preempt", "standby 1 track g0/0 20"]
        if n == "ra1":
            L += ["interface g0/2", "standby 1 ip 192.168.10.254", "standby 1 preempt"]
        L += ["router ospf 1", "router-id " + rid[n], "network 10.0.0.0 0.255.255.255 area 0",
              "network 192.168.10.0 0.0.0.255 area 0", "network 192.168.30.0 0.0.0.255 area 1",
              "passive-interface g0/2"]
        if n == "r2":
            L += ["default-information originate always"]
        await ios(dev, *(L + ["end"]))
    r1, ra1, r2 = d["r1"], d["ra1"], d["r2"]

    async def poll(dev):
        rc, out, _ = await dev.docker(dev.session.proto_poll_argv())
        return dev.session.proto_poll_apply(out)

    def full(node, count):
        return x(node, "vtysh", "-c", "show ip ospf neighbor").stdout.count("Full/") == count

    check("OSPF: adyacencias FULL", wait(lambda: full("r1", 2) and full("ra1", 2) and full("r2", 2), 70))
    msg = await poll(r1)
    check("%OSPF-5-ADJCHG a FULL", "Nbr 3.3.3.3 on GigabitEthernet0/1 from LOADING to FULL" in msg, msg)
    check("%HSRP-5-STATECHANGE a Active", "Grp 1 state Standby -> Active" in msg, msg)
    check("OSPF: pc1 -> pc2 por el gateway virtual", wait(lambda: ping("pc1", "192.168.30.10"), 30))
    out = await ios(r1, "show ip ospf neighbor")
    check("show ip ospf neighbor", "3.3.3.3" in out and "FULL/" in out and "GigabitEthernet0/0" in out, out)
    out = await ios(r1, "show ip route")
    check("show ip route: O IA", "O IA" in out and "192.168.30.0/24 [110/2] via 10.0.13.2" in out, out)
    check("show ip route: O*E2 por default-information", "O*E2 0.0.0.0/0 [110/1] via 10.0.13.2" in out
          and "Gateway of last resort is 10.0.13.2" in out, out)
    check("show ip route: ECMP", "10.0.23.0/30 [110/2] via 10.0.1" in out, out)
    print(out)
    for cmd, want in (("show ip ospf", 'Routing Process "ospf 1" with ID 1.1.1.1'),
                      ("show ip ospf interface brief", "Gi0/0"),
                      ("show ip ospf interface g0/0", "Network Type BROADCAST, Cost: 1"),
                      ("show ip ospf database", "Type-5 AS External"),
                      ("show ip protocols", 'Routing Protocol is "ospf 1"'),
                      ("show ip route ospf", "O IA"),
                      ("show standby", "State is Active"),
                      ("show standby brief", "Active   local"),
                      ("show run", "standby 1 track GigabitEthernet0/0 20")):
        out = await ios(r1, cmd)
        check(cmd, want in out, out)
        print(out)
    out = await ios(ra1, "show standby brief")
    check("RA1 en Standby", "Standby" in out and "192.168.10.2" in out, out)
    mac = lambda: x("pc1", "ip", "neigh", "show", "192.168.10.254").stdout
    ping("pc1", "192.168.10.254")
    check("MAC virtual HSRP 0000.0c07.ac01", "00:00:0c:07:ac:01" in mac(), mac())

    # coste: encarecer el enlace directo R1-R2
    await ios(r1, "conf t", "interface g0/1", "ip ospf cost 50", "end")
    route = lambda: x("r1", "ip", "route", "show", "192.168.30.0/24").stdout
    check("ip ospf cost cambia el camino (por RA1)", wait(lambda: "via 10.0.12.2" in route(), 30), route())
    await ios(r1, "conf t", "interface g0/1", "no ip ospf cost", "end")
    check("no ip ospf cost vuelve al directo", wait(lambda: "via 10.0.13.2" in route(), 30), route())

    # corte de enlace: R2 apaga su lado hacia R1
    await ios(r2, "conf t", "interface g0/0", "shutdown", "end")
    check("corte R1-R2: reconverge por RA1", wait(lambda: "via 10.0.12.2" in route(), 60), route())
    check("corte R1-R2: pc1 -> pc2 sigue", wait(lambda: ping("pc1", "192.168.30.10"), 20))
    msg = await poll(r1)
    check("%OSPF-5-ADJCHG a DOWN", "from FULL to DOWN" in msg, msg)
    await ios(r2, "conf t", "interface g0/0", "no shutdown", "end")
    check("enlace recuperado", wait(lambda: full("r1", 2) and "via 10.0.13.2" in route(), 70), route())

    # estática flotante frente a OSPF
    await ios(r1, "conf t", "ip route 192.168.30.0 255.255.255.0 10.0.12.2 200", "end")
    table = lambda: x("r1", "ip", "route", "show", "192.168.30.0/24").stdout
    check("flotante: manda OSPF", "proto ospf metric 20" in table().split("\n")[0], table())
    out = await ios(r1, "show ip route")
    check("flotante: show ip route muestra O, no S", "[110/2] via 10.0.13.2" in out and "[200/0]" not in out, out)
    await ios(r2, "conf t", "router ospf 1", "no network 192.168.30.0 0.0.0.255 area 1", "end")
    check("flotante: entra al perder la ruta OSPF",
          wait(lambda: "proto ospf" not in table() and "via 10.0.12.2" in table(), 30), table())
    out = await ios(r1, "show ip route")
    check("flotante: show ip route muestra S [200/0]", "[200/0] via 10.0.12.2" in out, out)
    await ios(r2, "conf t", "router ospf 1", "network 192.168.30.0 0.0.0.255 area 1", "end")
    await ios(r1, "conf t", "no ip route 192.168.30.0 255.255.255.0 10.0.12.2 200", "end")
    check("vuelve O", wait(lambda: "proto ospf" in table() and "metric %d" % (200 << 24) not in table(), 30), table())

    # HSRP: track, caída y preempt
    async def active(dev):
        return "State is Active" in await ios(dev, "show standby")

    async def until(dev, seconds=30):
        end = time.time() + seconds
        while time.time() < end:
            if await active(dev):
                return True
            await asyncio.sleep(1)
        return False

    await ios(r1, "conf t", "interface g0/0", "shutdown", "end")
    check("HSRP track: RA1 pasa a Active", await until(ra1))
    check("track: pc1 -> pc2 sigue", wait(lambda: ping("pc1", "192.168.30.10"), 30))
    out = await ios(r1, "show standby")
    check("show standby: prioridad 90 y track Down", "Priority 90" in out and "state Down decrement 20" in out, out)
    await ios(r1, "conf t", "interface g0/0", "no shutdown", "end")
    check("HSRP preempt: R1 recupera Active", await until(r1))
    started = time.time()
    await ios(r1, "conf t", "interface g0/2", "shutdown", "end")
    check("HSRP failover: cae la LAN de R1 y RA1 es Active", await until(ra1))
    check("failover: pc1 -> VIP", wait(lambda: ping("pc1", "192.168.10.254"), 20))
    print("      failover en %.0f s" % (time.time() - started))
    check("failover: pc1 -> pc2", wait(lambda: ping("pc1", "192.168.30.10"), 30))
    await ios(r1, "conf t", "interface g0/2", "no shutdown", "end")
    check("HSRP: R1 vuelve (preempt)", await until(r1))
    check("tras volver: pc1 -> pc2", wait(lambda: ping("pc1", "192.168.30.10"), 30))
    msg = await poll(ra1)
    check("%HSRP-5-STATECHANGE en RA1", "Active -> Standby" in msg, msg)

    # el monitor de console_server entrega el mensaje a la consola abierta
    got = []

    class Consola:
        async def notify(self, msg):
            got.append(msg)

    r2.consoles.add(Consola())
    await cs.poll_protocols(r2)
    check("console_server: poll_protocols notifica a la consola", "%OSPF-5-ADJCHG" in "".join(got), got)
    r2.consoles.clear()

    # quitar todo
    await ios(r1, "conf t", "interface g0/2", "no standby 1", "exit", "no router ospf 1", "end")
    check("no standby / no router ospf limpian", wait(
        lambda: "proto ospf" not in x("r1", "ip", "route").stdout and
        "h1-eth3" not in x("r1", "ip", "link").stdout and
        x("r1", "pidof", "keepalived").returncode != 0, 20))
    check("RA1 queda Active", await until(ra1), await ios(ra1, "show standby"))
    check("pc1 -> pc2 solo con RA1", wait(lambda: ping("pc1", "192.168.30.10"), 60),
          x("pc1", "ip", "neigh").stdout + x("r2", "ip", "route").stdout + x("r1", "ip", "route").stdout
          + x("ra1", "ip", "-br", "addr").stdout)


def main():
    setup()
    try:
        import console_server as cs
        from pathlib import Path
        cs.STATE_DIR = Path(WORK) / "state"
        asyncio.run(scenario(cs))
    finally:
        if "--dejar" not in sys.argv:
            teardown_ns()
    print("== %d OK, %d FALLO" % (OK, FAIL))
    return 1 if FAIL else 0


if __name__ == "__main__":
    sys.exit(main())
