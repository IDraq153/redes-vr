"""Hito 7a (CCNA 2) en el router: loopback, ip helper-address, show ip interface,
no ip routing, shutdown que baja el cable (nicN) y rutas por interfaz de salida.

Ejecutar desde la carpeta que contiene ios_router/:
    python3 -m unittest discover -s ios_router/tests -t .
"""
import os
import tempfile
import unittest

from ios_router import IOSRouterSession, LinuxRouterBackend, InterfaceMap


def run(session, lines):
    out = []
    for line in lines:
        out.append(session.prompt + line)
        text = session.execute(line)
        if text:
            out.append(text.rstrip("\n"))
    return "\n".join(out)


def cmds(session):
    return [" ".join(c) for c in session.drain_commands()]


class LoopbackTest(unittest.TestCase):
    def setUp(self):
        self.s = IOSRouterSession("r1")
        run(self.s, ["enable", "configure terminal"])
        self.s.drain_commands()

    def test_ccna_loopback_session(self):
        t = run(self.s, ["interface loopback 0", "ip address 1.1.1.1 255.255.255.255", "end"])
        self.assertEqual(t, "\n".join([
            "Router(config)#interface loopback 0",
            "%LINK-5-CHANGED: Interface Loopback0, changed state to up",
            "%LINEPROTO-5-UPDOWN: Line protocol on Interface Loopback0, changed state to up",
            "Router(config-if)#ip address 1.1.1.1 255.255.255.255",
            "Router(config-if)#end",
            "%SYS-5-CONFIG_I: Configured from console by console"]))
        self.assertEqual(cmds(self.s), ["ip link add name lo0 type dummy", "ip link set dev lo0 up",
                                        "ip addr replace 1.1.1.1/32 brd + dev lo0"])
        brief = self.s.execute("show ip interface brief")
        self.assertIn("Loopback0              1.1.1.1         YES manual up                    up", brief)
        self.assertTrue(brief.splitlines()[-2].startswith("Loopback0"))      # antes de Vlan1
        self.assertIn("     1.0.0.0/32 is subnetted, 1 subnets\nC       1.1.1.1 is directly connected, Loopback0",
                      self.s.execute("show ip route"))
        self.assertNotIn("L       1.1.1.1", self.s.execute("show ip route"))  # /32: sin ruta L

    def test_linux_commands_and_delete(self):
        run(self.s, ["int lo0", "ip address 10.255.0.1 255.255.255.0"])
        self.assertEqual(cmds(self.s), [
            "ip link add name lo0 type dummy",
            "ip link set dev lo0 up",
            "ip addr replace 10.255.0.1/24 brd + dev lo0"])
        self.assertIn("L       10.255.0.1/32 is directly connected, Loopback0", self.s.execute("do show ip route"))
        run(self.s, ["shutdown"])
        self.assertEqual(cmds(self.s), ["ip link set dev lo0 down"])
        out = run(self.s, ["exit", "no interface Loopback0"])
        self.assertEqual(cmds(self.s), ["ip link del dev lo0"])
        self.assertNotIn("Loopback0", self.s.execute("do show ip interface brief"))
        self.assertIn("Router(config)#no interface Loopback0", out)

    def test_syntax_variants_and_running_config(self):
        for form in ("interface Loopback1", "int lo 2", "interface loop3"):
            self.s.execute(form)
            self.assertEqual(self.s.prompt, "Router(config-if)#")
        self.s.execute("ip address 2.2.2.2 255.255.255.255")
        run(self.s, ["end"])
        run_cfg = self.s.execute("show running-config")
        self.assertLess(run_cfg.index("interface Loopback1"), run_cfg.index("interface GigabitEthernet0/0"))
        self.assertIn("interface Loopback3\n ip address 2.2.2.2 255.255.255.255\n!", run_cfg)
        self.assertNotIn("interface Loopback1\n no ip address\n duplex", run_cfg)   # sin duplex/speed
        self.assertIn("Loopback3 is up, line protocol is up \n  Hardware is Loopback\n"
                      "  Internet address is 2.2.2.2/32", self.s.execute("show interfaces lo3"))

    def test_help_unchanged_and_persistence(self):
        self.assertEqual(self.s.execute("interface ?"), "  GigabitEthernet  GigabitEthernet IEEE 802.3z")
        with tempfile.TemporaryDirectory() as d:
            s = IOSRouterSession("r9", store=d)
            run(s, ["en", "conf t", "int lo0", "ip add 9.9.9.9 255.255.255.255", "end"])
            s2 = IOSRouterSession("r9", store=d)
            self.assertEqual(s2.running["interfaces"]["Lo0"]["ip"], ["9.9.9.9", "255.255.255.255"])
            boot = [" ".join(c) for c in s2.bootstrap()]
            self.assertIn("ip link del dev lo0", boot)                 # limpia restos
            self.assertIn("ip link add name lo0 type dummy", boot)
            self.assertIn("ip addr replace 9.9.9.9/32 brd + dev lo0", boot)

    def test_static_route_to_loopback_follows_state(self):
        run(self.s, ["int lo0", "ip add 1.1.1.1 255.255.255.255", "exit",
                     "ip route 3.3.3.0 255.255.255.0 Loopback0"])
        self.assertEqual(cmds(self.s)[-1], "ip route replace 3.3.3.0/24 dev lo0")
        run(self.s, ["int lo0", "shutdown"])
        self.assertEqual(cmds(self.s), ["ip link set dev lo0 down", "ip route del 3.3.3.0/24"])


class HelperAddressTest(unittest.TestCase):
    def setUp(self):
        self.s = IOSRouterSession("r1")
        self.s.set_link("Gi0/0", True)
        run(self.s, ["en", "conf t", "int g0/0", "no shut", "int g0/0.10"])
        self.s.drain_commands()

    def test_requires_encapsulation_on_subif(self):
        self.assertIn("IEEE 802.1Q", self.s.execute("ip helper-address 10.0.0.5"))

    def test_running_config_show_and_relay_plan(self):
        run(self.s, ["encapsulation dot1Q 10", "ip address 192.168.10.1 255.255.255.0",
                     "ip helper-address 10.0.0.5", "ip helper-address 10.0.0.6", "ip helper-address 10.0.0.5"])
        self.assertIn("--dhcp-relay=192.168.10.1,10.0.0.5", " ".join(cmds(self.s)))  # relay real (S1)
        self.assertIn(" ip address 192.168.10.1 255.255.255.0\n ip helper-address 10.0.0.5\n"
                      " ip helper-address 10.0.0.6\n!", self.s.execute("do show run"))
        out = self.s.execute("do show ip interface g0/0.10")
        self.assertIn("  Helper addresses are 10.0.0.5\n                       10.0.0.6", out)
        self.assertEqual(self.s.relay_plan(), [("192.168.10.1", "10.0.0.5"), ("192.168.10.1", "10.0.0.6")])
        self.s.execute("no ip helper-address 10.0.0.6")
        self.assertIn("  Helper address is 10.0.0.5\n", self.s.execute("do show ip interface g0/0.10"))
        self.s.execute("no ip helper-address")
        self.assertIn("  Helper address is not set", self.s.execute("do show ip interface g0/0.10"))
        self.assertEqual(self.s.relay_plan(), [])


class ShowIpInterfaceTest(unittest.TestCase):
    def test_formats(self):
        s = IOSRouterSession("r1")
        s.set_link("Gi0/0", True)
        run(s, ["en", "conf t", "int g0/0", "no shut", "ip add 10.0.0.1 255.255.255.0", "end"])
        out = s.execute("show ip interface g0/0")
        self.assertEqual(out.splitlines()[:6], [
            "GigabitEthernet0/0 is up, line protocol is up (connected)",
            "  Internet address is 10.0.0.1/24",
            "  Broadcast address is 255.255.255.255",
            "  Address determined by setup command",
            "  MTU is 1500 bytes",
            "  Helper address is not set"])
        self.assertIn("GigabitEthernet0/1 is administratively down, line protocol is down (disabled)\n"
                      "  Internet protocol processing disabled", s.execute("show ip interface"))
        self.assertIn("Vlan1 is administratively down", s.execute("sh ip int"))
        self.assertIn("% Invalid input", s.execute("show ip interface g0/1.99"))
        self.assertIn("brief", s.execute("show ip interface ?"))
        help_ip = s.execute("show ip ?")      # la lista crece con ACL/NAT/DHCP (como en IOS)
        self.assertRegex(help_ip, r"  interface +IP interface status and configuration\n")
        self.assertRegex(help_ip, r"  route +IP routing table\n")


class IpRoutingTest(unittest.TestCase):
    def test_no_ip_routing(self):
        s = IOSRouterSession("r1")
        s.set_link("Gi0/0", True)
        run(s, ["en", "conf t", "int g0/0", "no shut", "ip add 10.0.0.1 255.255.255.0", "exit",
                "ip route 0.0.0.0 0.0.0.0 10.0.0.254", "router ospf 1", "network 10.0.0.0 0.0.0.255 area 0", "exit"])
        s.drain_commands()
        self.assertEqual(run(s, ["no ip routing"]), "Router(config)#no ip routing")
        # la primera orden apaga FRR (había "router ospf 1")
        self.assertEqual([c for c in cmds(s) if not c.startswith("sh -c ")],
                         ["sysctl -w net.ipv4.ip_forward=0", "ip route del default"])
        self.assertEqual(s.running["ospf"], {})                         # IOS borra los procesos
        self.assertEqual(s.execute("router ospf 1"), "% IP routing not enabled")
        s.execute("ip default-gateway 10.0.0.254")
        self.assertEqual(cmds(s), ["ip route replace default via 10.0.0.254 dev eth1"])
        self.assertEqual(s.execute("do show ip route"), "\n".join([
            "Default gateway is 10.0.0.254", "",
            "Host               Gateway           Last Use    Total Uses  Interface",
            "ICMP redirect cache is empty"]))
        self.assertIn("no ip routing\nip cef", s.execute("do show run"))
        s.execute("ip routing")
        self.assertEqual(cmds(s), ["sysctl -w net.ipv4.ip_forward=1"])    # misma ruta en el kernel
        self.assertIn("S*   0.0.0.0/0 [1/0] via 10.0.0.254", s.execute("do show ip route"))
        self.assertNotIn("no ip routing", s.execute("do show run"))


class CableShutdownTest(unittest.TestCase):
    """Pendiente de 6.4: 'shutdown' baja también nicN (el veth del cable)."""

    def setUp(self):
        self.be = LinuxRouterBackend(InterfaceMap(ports=4, cable_prefix="nic"))
        self.s = IOSRouterSession("ra1", backend=self.be, link_aware=False)

    def test_bootstrap_downs_cable_of_shutdown_ports(self):
        boot = [" ".join(c) for c in self.s.bootstrap()]
        for n in range(1, 5):
            self.assertIn("ip link set dev nic%d down" % n, boot)

    def test_shutdown_and_no_shutdown(self):
        self.s.set_link("Gi0/0", True)
        self.assertEqual(cmds(self.s), ["ip link set dev nic1 down"])    # cable nuevo en puerto apagado
        run(self.s, ["en", "conf t", "int g0/0", "no shutdown"])
        self.assertEqual(cmds(self.s), ["ip link set dev eth1 up", "ip link set dev nic1 up"])
        self.s.set_link("Gi0/0", False)
        self.s.set_link("Gi0/0", True)
        self.assertEqual(cmds(self.s), [])                               # con no shutdown no se toca
        t = run(self.s, ["shutdown"])
        self.assertIn("changed state to administratively down", t)
        self.assertEqual(cmds(self.s), ["ip link set dev eth1 down", "ip link set dev nic1 down"])

    def test_without_cable_prefix_nothing_changes(self):
        s = IOSRouterSession("r1")
        s.set_link("Gi0/0", True)
        run(s, ["en", "conf t", "int g0/0", "no shutdown"])
        s.drain_commands()
        s.execute("shutdown")
        self.assertEqual(cmds(s), ["ip link set dev eth1 down"])


class ExitInterfaceRoutesTest(unittest.TestCase):
    def test_routes_by_exit_interface(self):
        s = IOSRouterSession("r1")
        for p in ("Gi0/0", "Gi0/1"):
            s.set_link(p, True)
        run(s, ["en", "conf t", "int g0/0", "no shut", "ip add 10.0.0.1 255.255.255.252",
                "int g0/1", "no shut", "ip add 192.168.1.1 255.255.255.0", "exit"])
        s.drain_commands()
        run(s, ["ip route 0.0.0.0 0.0.0.0 GigabitEthernet0/0",
                "ip route 172.16.0.0 255.255.0.0 g0/0 10.0.0.2 5"])
        self.assertEqual(cmds(s), ["ip route replace default dev eth1",
                                   "ip route replace 172.16.0.0/16 via 10.0.0.2 dev eth1"])
        self.assertEqual(s.execute("do show ip route static"), "\n".join([
            "S*   0.0.0.0/0 is directly connected, GigabitEthernet0/0",
            "S    172.16.0.0/16 [5/0] via 10.0.0.2, GigabitEthernet0/0"]))
        self.assertEqual(s.execute("do show ip route connected"), "\n".join([
            "     10.0.0.0/8 is variably subnetted, 2 subnets, 2 masks",
            "C       10.0.0.0/30 is directly connected, GigabitEthernet0/0",
            "L       10.0.0.1/32 is directly connected, GigabitEthernet0/0",
            "     192.168.1.0/24 is variably subnetted, 2 subnets, 2 masks",
            "C       192.168.1.0/24 is directly connected, GigabitEthernet0/1",
            "L       192.168.1.1/32 is directly connected, GigabitEthernet0/1"]))
        self.assertIn("Gateway of last resort is 0.0.0.0 to network 0.0.0.0", s.execute("do show ip route"))
        self.assertIn("ip route 0.0.0.0 0.0.0.0 GigabitEthernet0/0\n"
                      "ip route 172.16.0.0 255.255.0.0 GigabitEthernet0/0 10.0.0.2 5", s.execute("do show run"))
        s.set_link("Gi0/0", False)                                      # sin cable la ruta cae
        self.assertNotIn("0.0.0.0/0", s.execute("do show ip route static"))


if __name__ == "__main__":
    unittest.main()
