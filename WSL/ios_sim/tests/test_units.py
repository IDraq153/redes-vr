"""Pruebas unitarias: mapeo de puertos, listas de VLAN, backend Linux y docker exec."""
import unittest
from types import SimpleNamespace

from ios_sim.backend import LinuxBridgeBackend, DockerExecExecutor
from ios_sim.interfaces import (PORTS, port_to_dev, dev_to_port, parse_iface_word,
                                parse_range, long_name, normalize_port)
from ios_sim.state import default_config, port_membership
from ios_sim import vlanlist


class PortMappingTest(unittest.TestCase):
    def test_mapping_roundtrip(self):
        self.assertEqual(len(PORTS), 26)
        self.assertEqual(port_to_dev("Fa0/1"), "eth1")
        self.assertEqual(port_to_dev("Fa0/24"), "eth24")
        self.assertEqual(port_to_dev("Gi0/1"), "eth25")
        self.assertEqual(port_to_dev("Gi0/2"), "eth26")
        for p in PORTS:
            self.assertEqual(dev_to_port(port_to_dev(p)), p)
        self.assertIsNone(dev_to_port("eth0"))
        self.assertIsNone(dev_to_port("eth27"))

    def test_names(self):
        self.assertEqual(parse_iface_word("fa0/1"), "Fa0/1")
        self.assertEqual(parse_iface_word("FastEthernet0/12"), "Fa0/12")
        self.assertEqual(parse_iface_word("gi0/2"), "Gi0/2")
        self.assertIsNone(parse_iface_word("gi0/3"))
        self.assertIsNone(parse_iface_word("fa1/1"))
        self.assertEqual(long_name("Gi0/1"), "GigabitEthernet0/1")
        self.assertEqual(normalize_port("eth25"), "Gi0/1")

    def test_ranges(self):
        self.assertEqual(parse_range("fa0/1 - 3"), ["Fa0/1", "Fa0/2", "Fa0/3"])
        self.assertEqual(parse_range("fa0/1-2,gi0/1"), ["Fa0/1", "Fa0/2", "Gi0/1"])
        self.assertIsNone(parse_range("fa0/3 - 1"))
        self.assertIsNone(parse_range("fa0/1 - 30"))


class VlanListTest(unittest.TestCase):
    def test_parse_and_compress(self):
        self.assertEqual(vlanlist.parse_vlan_list("10,20,30-32"), [10, 20, 30, 31, 32])
        self.assertIsNone(vlanlist.parse_vlan_list("0"))
        self.assertIsNone(vlanlist.parse_vlan_list("10,,20"))
        self.assertIsNone(vlanlist.parse_vlan_list("abc"))
        self.assertEqual(vlanlist.compress([1, 10, 11, 12, 20, 21]), "1,10-12,20,21")
        self.assertEqual(vlanlist.compress(range(1, 4095)), "1-4094")
        self.assertEqual(vlanlist.compress([]), "none")


class BackendTest(unittest.TestCase):
    def setUp(self):
        self.b = LinuxBridgeBackend()
        self.cfg = default_config()

    def test_membership(self):
        self.assertEqual(port_membership(self.cfg, "Fa0/1"), {1: "untagged"})
        self.cfg["interfaces"]["Fa0/1"]["access_vlan"] = 99          # no existe -> inactivo
        self.assertEqual(port_membership(self.cfg, "Fa0/1"), {})
        self.cfg["interfaces"]["Gi0/1"]["mode"] = "trunk"
        self.assertEqual(port_membership(self.cfg, "Gi0/1"), {1: "untagged"})  # 1002-1005 no cuentan

    def test_attach_with_shutdown(self):
        self.cfg["vlans"]["10"] = {"name": "V"}
        ifc = self.cfg["interfaces"]["Fa0/3"]
        ifc.update(access_vlan=10, shutdown=True)
        self.assertEqual([" ".join(c) for c in self.b.attach_port(self.cfg, "Fa0/3")],
                         ["bridge vlan del dev eth3 vid 1",
                          "bridge vlan add dev eth3 vid 10 pvid untagged",
                          "ip link set dev eth3 down"])

    def test_parse_links(self):
        text = ("5: eth1@if6: <BROADCAST,MULTICAST,UP,LOWER_UP> mtu 9500 qdisc noqueue master br0 state UP\n"
                "9: eth25@if10: <BROADCAST,MULTICAST> mtu 9500 qdisc noop master br0 state DOWN\n")
        self.assertEqual(self.b.parse_links(text), {"Fa0/1": True, "Gi0/1": False})

    def test_docker_executor_argv(self):
        calls = []

        def fake_run(argv, **kw):
            calls.append(argv)
            return SimpleNamespace(returncode=0, stdout="", stderr="")

        ex = DockerExecExecutor("clab-redes-vr-sw2", runner=fake_run)
        ex.run([["bridge", "vlan", "add", "dev", "eth1", "vid", "10", "pvid", "untagged"]])
        self.assertEqual(calls[0][:4], ["docker", "exec", "clab-redes-vr-sw2", "bridge"])
        with self.assertRaises(ValueError):
            DockerExecExecutor("x; rm -rf /")


if __name__ == "__main__":
    unittest.main()


class ExportTest(unittest.TestCase):
    """Hito 6.3: archivo <switch>.vlan que lee sw-vlan.sh."""

    def test_export_text_and_file(self):
        import tempfile, os
        from ios_sim.session import IOSSession
        with tempfile.TemporaryDirectory() as d:
            s = IOSSession("sw2", store=d)
            path = os.path.join(d, "sw2.vlan")
            self.assertTrue(os.path.exists(path))            # se crea al iniciar
            for line in ("enable", "conf t", "int fa0/1", "switchport mode access",
                         "switchport access vlan 10", "int fa0/3", "shutdown",
                         "int gi0/1", "switchport mode trunk",
                         "switchport trunk allowed vlan 1,10", "end"):
                s.execute(line)
            text = open(path).read()
            self.assertIn("eth1 10:u\n", text)
            self.assertIn("eth2 1:u\n", text)
            self.assertIn("eth3 1:u down\n", text)
            self.assertIn("eth25 1:u 10:t\n", text)
            s.execute("conf t"); s.execute("no vlan 10"); s.execute("end")
            self.assertIn("eth1 -\n", open(path).read())     # VLAN borrada = inactive


class ShowIpIntBriefTest(unittest.TestCase):
    def test_show_ip_int_brief(self):
        from ios_sim.session import IOSSession
        s = IOSSession("sw2")
        s.set_link("Fa0/1", True)
        out = s.execute("sh ip int br")                      # abreviado, modo usuario
        lines = out.splitlines()
        self.assertTrue(lines[0].startswith("Interface"))
        self.assertIn("FastEthernet0/1        unassigned      YES unset  up                    up", out)
        self.assertIn("FastEthernet0/2        unassigned      YES unset  down                  down", out)
        self.assertTrue(lines[-1].startswith("Vlan1"))
        for l in ("en", "conf t", "int fa0/3", "shutdown", "end"):
            s.execute(l)
        self.assertIn("FastEthernet0/3        unassigned      YES unset  administratively down down",
                      s.execute("show ip interface brief"))
        self.assertIn("brief", s.execute("show ip interface ?"))
