"""Pruebas unitarias: IPv4, nombres de interfaz, mapeo Linux, backend, FRR y docker exec."""
import unittest
from types import SimpleNamespace

from ios_router import IOSRouterSession, InterfaceMap, LinuxRouterBackend, DockerExecExecutor
from ios_router.interfaces import parse_iface_word, long_name
from ios_router.ipv4 import parse_ip, mask_to_len, fmt_ip
from ios_router import frr


class Ipv4Test(unittest.TestCase):
    def test_parse_and_masks(self):
        self.assertEqual(fmt_ip(parse_ip("192.168.10.1")), "192.168.10.1")
        self.assertIsNone(parse_ip("192.168.10.256"))
        self.assertIsNone(parse_ip("1.2.3"))
        self.assertEqual(mask_to_len(parse_ip("255.255.255.0")), 24)
        self.assertEqual(mask_to_len(parse_ip("0.0.0.0")), 0)
        self.assertIsNone(mask_to_len(parse_ip("255.0.255.0")))


class InterfaceNamesTest(unittest.TestCase):
    def test_names(self):
        self.assertEqual(parse_iface_word("g0/0"), "Gi0/0")
        self.assertEqual(parse_iface_word("Gig0/1"), "Gi0/1")
        self.assertEqual(parse_iface_word("GigabitEthernet0/0.10"), "Gi0/0.10")
        self.assertIsNone(parse_iface_word("fa0/0"))
        self.assertIsNone(parse_iface_word("g1/0"))
        self.assertIsNone(parse_iface_word("g0/0.0"))
        self.assertEqual(long_name("Gi0/0.20"), "GigabitEthernet0/0.20")

    def test_default_and_custom_mapping(self):
        m = InterfaceMap()
        self.assertEqual(m.physical, ("Gi0/0", "Gi0/1", "Gi0/2"))       # 2911
        self.assertEqual(m.dev("Gi0/0"), "eth1")
        self.assertEqual(m.dev("Gi0/2"), "eth3")
        self.assertEqual(m.dev("Gi0/0.10"), "eth1.10")
        self.assertEqual(m.port_of_dev("eth2"), "Gi0/1")
        self.assertEqual(InterfaceMap(model="1941").physical, ("Gi0/0", "Gi0/1"))
        c = InterfaceMap(ports=4, offset=0, overrides={"Gi0/3": "eth9"})
        self.assertEqual((c.dev("Gi0/0"), c.dev("Gi0/3.5")), ("eth0", "eth9.5"))
        self.assertTrue(m.valid("Gi0/0.4094"))
        self.assertFalse(m.valid("Gi0/3"))
        self.assertTrue(m.valid("Gi0/0.4294967295"))    # 'eth1.4294967295' = 15 caracteres: cabe...
        # ...pero con offset 10 el nombre pasa de 15 caracteres
        self.assertFalse(InterfaceMap(offset=10).valid("Gi0/0.4294967295"))

    def test_session_with_1941(self):
        s = IOSRouterSession("r2", backend=LinuxRouterBackend(InterfaceMap(model="1941")))
        s.execute("en")
        self.assertNotIn("GigabitEthernet0/2", s.execute("sh ip int br"))


class BackendTest(unittest.TestCase):
    def test_native_vlan_goes_on_parent(self):
        s = IOSRouterSession("r1")
        s.set_link("Gi0/0", True)
        for line in ("en", "conf t", "int g0/0", "no sh", "int g0/0.1", "encapsulation dot1Q 1 native",
                     "ip address 192.168.1.1 255.255.255.0", "int g0/0.10", "enc dot1q 10",
                     "ip add 192.168.10.1 255.255.255.0", "enc dot1q 11"):
            s.execute(line)
        cmds = [" ".join(c) for c in s.drain_commands()]
        self.assertIn("ip addr replace 192.168.1.1/24 brd + dev eth1", cmds)   # nativa = sin etiqueta
        self.assertFalse(any("eth1.1 " in c for c in cmds))
        # cambiar el VID recrea el dispositivo VLAN y su IP
        self.assertEqual(cmds[-4:], ["ip link del dev eth1.10",
                                     "ip link add link eth1 name eth1.10 type vlan id 11",
                                     "ip link set dev eth1.10 up",
                                     "ip addr replace 192.168.10.1/24 brd + dev eth1.10"])
        self.assertIn(" encapsulation dot1Q 1 native\n", s.execute("do sh run"))

    def test_change_ip_deletes_old(self):
        s = IOSRouterSession("r1")
        s.set_link("Gi0/1", True)
        for line in ("en", "conf t", "int g0/1", "ip add 10.0.0.2 255.255.255.0"):
            s.execute(line)
        s.drain_commands()
        s.execute("ip address 10.0.0.3 255.255.255.0")
        self.assertEqual([" ".join(c) for c in s.drain_commands()],
                         ["ip addr del 10.0.0.2/24 dev eth2", "ip addr replace 10.0.0.3/24 brd + dev eth2"])
        s.execute("no ip address")
        self.assertEqual(s.drain_commands(), [["ip", "addr", "del", "10.0.0.3/24", "dev", "eth2"]])

    def test_parse_links(self):
        b = LinuxRouterBackend()
        text = ("1: lo: <LOOPBACK,UP,LOWER_UP> mtu 65536 qdisc noqueue state UNKNOWN\n"
                "3: eth0@if4: <BROADCAST,MULTICAST,UP,LOWER_UP> mtu 1500 qdisc noqueue state UP\n"
                "7: eth1@if8: <BROADCAST,MULTICAST,UP,LOWER_UP> mtu 9500 qdisc noqueue state UP\n"
                "9: eth1.10@eth1: <BROADCAST,MULTICAST,UP,LOWER_UP> mtu 9500 qdisc noqueue state UP\n"
                "11: eth3@if12: <BROADCAST,MULTICAST> mtu 9500 qdisc noop state DOWN\n")
        self.assertEqual(b.parse_links(text), {"Gi0/0": True, "Gi0/2": False})
        s = IOSRouterSession("r1")
        s.sync_links(text)
        self.assertEqual(s.runtime.links, {"Gi0/0": True, "Gi0/1": False, "Gi0/2": False})

    def test_docker_executor_argv(self):
        calls = []

        def fake_run(argv, **kw):
            calls.append(argv)
            return SimpleNamespace(returncode=0, stdout="", stderr="")

        ex = DockerExecExecutor("clab-redes-vr-r1", runner=fake_run)
        ex.run([["ip", "link", "add", "link", "eth1", "name", "eth1.10", "type", "vlan", "id", "10"]])
        self.assertEqual(calls[0][:5], ["docker", "exec", "clab-redes-vr-r1", "ip", "link"])
        with self.assertRaises(ValueError):
            DockerExecExecutor("r1; reboot")


class FrrTranslationTest(unittest.TestCase):
    def test_wildcard_to_prefix(self):
        self.assertEqual(frr.wildcard_to_prefix("192.168.10.0", "0.0.0.255"), "192.168.10.0/24")
        self.assertEqual(frr.wildcard_to_prefix("10.0.0.0", "0.0.0.3"), "10.0.0.0/30")
        self.assertIsNone(frr.wildcard_to_prefix("10.0.0.0", "0.255.0.255"))

    def test_ospf_to_vtysh(self):
        b = LinuxRouterBackend(frr_ospf=True)
        s = IOSRouterSession("r1", backend=b)
        for line in ("en", "conf t", "int g0/0.10", "enc dot1q 10", "router ospf 10",
                     "network 192.168.10.0 0.0.0.255 area 0", "passive-interface g0/0.10"):
            s.execute(line)
        cmds = s.drain_commands()
        self.assertEqual(cmds[-1], ["vtysh", "-c", "configure terminal", "-c", "router ospf",
                                    "-c", "passive-interface eth1.10"])
        self.assertIn(["vtysh", "-c", "configure terminal", "-c", "router ospf",
                       "-c", "network 192.168.10.0/24 area 0"], cmds)
        s.execute("exit")
        s.execute("no router ospf 10")
        self.assertEqual(s.drain_commands(), [["vtysh", "-c", "configure terminal", "-c", "no router ospf"]])


if __name__ == "__main__":
    unittest.main()
