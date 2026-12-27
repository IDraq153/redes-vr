"""sw-vlan.sh capa 3.

1) Con 'ip/bridge/sysctl' simulados y un /sys falso: SVI (crear, up/down según puertos).
2) Con el kernel real en network namespaces (root): puertos enrutados, rutas, gateway y
   ping entre subredes usando el .l3 que genera ios_sim.
"""
import os
import shutil
import subprocess
import tempfile
import unittest

from ios_sim import IOSSession

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
SCRIPT = os.path.join(ROOT, "sw-vlan.sh")

MOCK = """#!/bin/sh
echo "$(basename $0) $*" >> "$MOCK_LOG"
case "$(basename $0) $*" in
  "ip link add link br0 name "*) mkdir -p "$SYS/$6" ;;
  "ip link del dev vlan"*) rm -rf "$SYS/$4" ;;
esac
exit 0
"""


def write(path, text):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w") as fh:
        fh.write(text)


@unittest.skipUnless(shutil.which("sh"), "sin sh")
class SviScriptTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        t = self.tmp.name
        self.sys, self.state, self.run_dir, self.log = (os.path.join(t, n) for n in ("sys", "state", "run", "log"))
        for d in (self.sys, self.state, self.run_dir, os.path.join(t, "bin")):
            os.makedirs(d, exist_ok=True)
        for tool in ("ip", "bridge", "sysctl"):
            write(os.path.join(t, "bin", tool), MOCK)
            os.chmod(os.path.join(t, "bin", tool), 0o755)
        self.env = dict(os.environ, PATH=os.path.join(t, "bin") + ":" + os.environ["PATH"], SYS=self.sys,
                        IOS_STATE=self.state, RUN_DIR=self.run_dir, MOCK_LOG=self.log)
        self.s = IOSSession("mls1", store=self.state)
        for line in ("en", "conf t", "ip routing", "vlan 10", "int vlan 10", "ip address 192.168.10.1 255.255.255.0",
                     "ip helper-address 192.168.30.10", "int fa0/1", "switchport access vlan 10", "end"):
            self.s.execute(line)

    def tearDown(self):
        self.tmp.cleanup()

    def cable(self, dev, carrier):
        write(os.path.join(self.sys, dev, "carrier"), "%d\n" % carrier)
        os.makedirs(os.path.join(self.sys, dev, "master"), exist_ok=True)

    def sync(self):
        open(self.log, "w").close()
        subprocess.run(["sh", SCRIPT, "l3", "mls1"], env=self.env, check=True, timeout=30)
        with open(self.log) as fh:
            return fh.read().splitlines()

    def test_svi_down_without_active_port_then_up(self):
        calls = self.sync()
        self.assertIn("bridge vlan add dev br0 vid 10 self", calls)
        self.assertIn("ip link add link br0 name vlan10 type vlan id 10", calls)
        self.assertIn("ip addr add 192.168.10.1/24 brd + dev vlan10", calls)
        self.assertIn("sysctl -q -w net.ipv4.ip_forward=1", calls)
        self.assertNotIn("ip link set dev vlan10 up", calls)        # sin puertos en la VLAN
        self.cable("eth1", 1)
        self.assertIn("ip link set dev vlan10 up", self.sync())
        self.cable("eth1", 0)                                       # cable caído
        self.assertNotIn("ip link set dev vlan10 up", self.sync())

    def test_svi_removed(self):
        self.sync()
        for line in ("conf t", "int vlan 10", "no ip address", "end"):
            self.s.execute(line)
        calls = self.sync()
        self.assertIn("ip link del dev vlan10", calls)
        self.assertIn("bridge vlan del dev br0 vid 10 self", calls)


    def test_etherchannel_bond(self):
        for line in ("conf t", "int range fa0/23 - 24", "channel-group 1 mode active", "end"):
            self.s.execute(line)
        self.cable("eth23", 1)
        self.cable("eth24", 1)
        calls = self.sync()
        self.assertIn("ip link add name po1 type bond mode 802.3ad miimon 100", calls)
        for dev in ("eth23", "eth24"):
            self.assertIn("ip link set dev %s master po1" % dev, calls)
        self.assertIn("ip link set dev po1 master br0", calls)
        os.makedirs(os.path.join(self.sys, "po1"))                   # el simulador no lo crea
        for line in ("conf t", "no interface port-channel 1", "end"):
            self.s.execute(line)
        self.assertIn("ip link del dev po1", self.sync())


def netns_ok():
    if not hasattr(os, "geteuid") or os.geteuid() != 0 or not shutil.which("ip"):
        return False
    ok = subprocess.run(["ip", "netns", "add", "swt-probe"], capture_output=True).returncode == 0
    subprocess.run(["ip", "netns", "del", "swt-probe"], capture_output=True)
    return ok


@unittest.skipUnless(netns_ok(), "requiere root y network namespaces")
class RoutedPortNetnsTest(unittest.TestCase):
    NS = ("swt-sw", "swt-h1", "swt-h2")

    def sh(self, *args, check=True):
        return subprocess.run(list(args), capture_output=True, text=True, check=check, timeout=60)

    def ns(self, name, *args, **kw):
        return self.sh("ip", "netns", "exec", name, *args, **kw)

    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.state = self.tmp.name
        for n in self.NS:
            self.sh("ip", "netns", "del", n, check=False)
            self.sh("ip", "netns", "add", n)
            self.ns(n, "ip", "link", "set", "lo", "up")

    def tearDown(self):
        for n in self.NS:
            self.sh("ip", "netns", "del", n, check=False)
        self.tmp.cleanup()

    def plug(self, port_dev, host, ip, gw):
        self.sh("ip", "link", "add", port_dev, "netns", "swt-sw", "type", "veth", "peer", "name", "eth1",
                "netns", host)
        self.ns("swt-sw", "ip", "link", "set", port_dev, "up")
        self.ns(host, "ip", "link", "set", "eth1", "up")
        self.ns(host, "ip", "addr", "add", ip, "dev", "eth1")
        self.ns(host, "ip", "route", "replace", "default", "via", gw)

    def sync(self):
        self.ns("swt-sw", "env", "IOS_STATE=" + self.state, "RUN_DIR=" + self.state, "sh", SCRIPT, "l3", "mls1")

    def ping(self, host, ip):
        return self.ns(host, "ping", "-c", "1", "-W", "1", ip, check=False).returncode == 0

    def test_inter_subnet_and_cable_unplug_keeps_config(self):
        s = IOSSession("mls1", store=self.state)
        for line in ("en", "conf t", "ip routing", "int fa0/1", "no switchport",
                     "ip address 10.0.1.1 255.255.255.0", "int fa0/5", "no switchport",
                     "ip address 10.0.2.1 255.255.255.0", "exit",
                     "ip route 172.16.0.0 255.255.0.0 10.0.2.2", "end"):
            s.execute(line)
        self.plug("eth1", "swt-h1", "10.0.1.10/24", "10.0.1.1")
        self.plug("eth5", "swt-h2", "10.0.2.2/24", "10.0.2.1")
        self.ns("swt-h2", "ip", "addr", "add", "172.16.0.9/32", "dev", "lo")
        self.sync()
        self.assertTrue(self.ping("swt-h1", "10.0.2.2"))
        self.assertTrue(self.ping("swt-h1", "172.16.0.9"))          # ruta estática
        self.sh("ip", "netns", "exec", "swt-sw", "ip", "link", "del", "eth5")   # sacar el cable
        self.sync()
        self.assertFalse(self.ping("swt-h1", "10.0.2.2"))
        self.plug("eth5", "swt-h2", "10.0.2.2/24", "10.0.2.1")      # volver a conectar
        self.sync()
        self.assertTrue(self.ping("swt-h1", "10.0.2.2"))
        self.assertTrue(self.ping("swt-h1", "172.16.0.9"))
        for line in ("conf t", "no ip routing", "end"):
            s.execute(line)
        self.sync()
        self.assertFalse(self.ping("swt-h1", "10.0.2.2"))


if __name__ == "__main__":
    unittest.main()
