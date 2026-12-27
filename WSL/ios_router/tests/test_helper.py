"""Servicios S1: ip helper-address -> relay DHCP con dnsmasq en el contenedor."""
import unittest

from ios_router import IOSRouterSession, RecordingExecutor

SCRIPT = [
    "enable", "configure terminal",
    "interface g0/0", "no shutdown",
    "interface g0/0.10", "encapsulation dot1Q 10", "ip address 192.168.10.1 255.255.255.0",
    "ip helper-address 192.168.30.10",
    "interface g0/0.20", "encapsulation dot1Q 20", "ip address 192.168.20.1 255.255.255.0",
    "ip helper-address 192.168.30.10",
    "interface g0/1", "ip address 192.168.30.1 255.255.255.0", "no shutdown",
    "end",
]


def relay_cmds(cmds):
    return [c for c in cmds if c[:2] == ["sh", "-c"] and "relay.pid" in c[2]]


class HelperTest(unittest.TestCase):
    def setUp(self):
        self.ex = RecordingExecutor()
        self.s = IOSRouterSession("ra1", executor=self.ex)
        for line in SCRIPT:
            self.s.execute(line)

    def test_running_config(self):
        run = self.s.execute("show running-config")
        self.assertIn("interface GigabitEthernet0/0.10\n encapsulation dot1Q 10\n"
                      " ip address 192.168.10.1 255.255.255.0\n ip helper-address 192.168.30.10", run)
        self.assertEqual(run.count("ip helper-address 192.168.30.10"), 2)

    def test_relay_launched(self):
        r = relay_cmds(self.ex.history)
        self.assertEqual(len(r), 2)                       # una por cada helper añadido
        last = r[-1][2]
        self.assertIn("--dhcp-relay=192.168.10.1,192.168.30.10", last)
        self.assertIn("--dhcp-relay=192.168.20.1,192.168.30.10", last)
        self.assertIn("--port=0", last)
        self.assertIn("--except-interface=eth0", last)

    def test_no_change_no_relaunch(self):
        n = len(relay_cmds(self.ex.history))
        self.s.execute("configure terminal")
        self.s.execute("interface g0/1")
        self.s.execute("description servidores")
        self.assertEqual(len(relay_cmds(self.ex.history)), n)

    def test_no_helper_kills(self):
        for line in ["configure terminal", "interface g0/0.10", "no ip helper-address",
                     "interface g0/0.20", "no ip helper-address 192.168.30.10", "end"]:
            self.s.execute(line)
        last = relay_cmds(self.ex.history)[-1][2]
        self.assertNotIn("dnsmasq -k", last)
        self.assertNotIn("ip helper-address", self.s.execute("show running-config"))

    def test_shutdown_drops_pair(self):
        self.s.execute("configure terminal")
        self.s.execute("interface g0/0.20")
        self.s.execute("shutdown")
        last = relay_cmds(self.ex.history)[-1][2]
        self.assertIn("192.168.10.1,192.168.30.10", last)
        self.assertNotIn("192.168.20.1,", last)

    def test_subif_without_encap(self):
        self.s.execute("configure terminal")
        self.s.execute("interface g0/0.30")
        out = self.s.execute("ip helper-address 192.168.30.10")
        self.assertIn("only allowed if", out)

    def test_bootstrap_relaunches(self):
        cmds = self.s.bootstrap()
        r = relay_cmds(cmds)
        self.assertEqual(len(r), 1)
        self.assertIn("--dhcp-relay=192.168.10.1,192.168.30.10", r[0][2])

    def test_help(self):
        self.s.execute("configure terminal")
        self.s.execute("interface g0/0.10")
        self.assertIn("helper-address", self.s.execute("ip ?"))


if __name__ == "__main__":
    unittest.main()
