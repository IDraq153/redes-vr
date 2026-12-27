"""Switch capa 3 (3560), SVI de gestión del 2960 y comandos de operación diaria."""
import asyncio
import json
import os
import tempfile
import unittest

from ios_common import cdp, pager, probe
from ios_sim import IOSSession, console_glue

ENC_ERR = ('Command rejected: An interface whose trunk encapsulation is "Auto" can not be configured '
           'to "trunk" mode.')


def run(s, *lines):
    out = ""
    for line in lines:
        out = s.execute(line)
    return out


def table(out):
    """'show ip route' sin la leyenda de códigos."""
    return out[out.index("Gateway of last resort"):]


def mls(**kw):
    s = IOSSession("mls1", **kw)
    for p in ("Fa0/1", "Fa0/5", "Fa0/24"):
        s.set_link(p, True)
    run(s, "en", "conf t")
    return s


def svi_setup(s):
    run(s, "hostname MLS1", "ip routing", "vlan 10", "name VENTAS", "int vlan 10",
        "ip address 192.168.10.1 255.255.255.0", "int fa0/1", "switchport mode access",
        "switchport access vlan 10", "exit")


class L3Test(unittest.TestCase):
    def test_model_by_name_and_2960_rejects_l3(self):
        self.assertEqual(IOSSession("mls1").model, "3560")
        s = IOSSession("sw2")
        self.assertEqual(s.model, "2960")
        run(s, "en", "conf t")
        for line in ("ip routing", "ip route 0.0.0.0 0.0.0.0 10.0.0.1"):
            self.assertIn("% Invalid input detected", s.execute(line))
        run(s, "int fa0/1")
        self.assertEqual(s.execute("no switchport"), "% Incomplete command.\n")
        self.assertIn("% Invalid input detected", s.execute("switchport trunk encapsulation dot1q"))
        self.assertEqual(run(s, "switchport mode trunk"), "")

    def test_trunk_needs_encapsulation(self):
        s = mls()
        self.assertEqual(run(s, "int fa0/24", "switchport mode trunk"), ENC_ERR)
        self.assertIsNone(s.running["interfaces"]["Fa0/24"]["mode"])
        self.assertEqual(run(s, "switchport trunk encapsulation dot1q", "switchport mode trunk"), "")
        self.assertIn("interface FastEthernet0/24\n switchport trunk encapsulation dot1q\n"
                      " switchport mode trunk\n!", run(s, "do show run"))

    def test_show_ip_route(self):
        s = mls()
        self.assertEqual(run(s, "do show ip route"), "\n".join([
            "Default gateway is not set", "",
            "Host               Gateway           Last Use    Total Uses  Interface",
            "ICMP redirect cache is empty"]))
        svi_setup(s)
        run(s, "int fa0/5", "no switchport", "ip address 10.0.0.1 255.255.255.252", "exit",
            "ip route 0.0.0.0 0.0.0.0 10.0.0.2", "ip route 172.16.0.0 255.255.0.0 10.0.0.2")
        self.assertEqual(table(run(s, "do show ip route")), "\n".join([
            "Gateway of last resort is 10.0.0.2 to network 0.0.0.0", "",
            "S*    0.0.0.0/0 [1/0] via 10.0.0.2",
            "      10.0.0.0/8 is variably subnetted, 2 subnets, 2 masks",
            "C        10.0.0.0/30 is directly connected, FastEthernet0/5",
            "L        10.0.0.1/32 is directly connected, FastEthernet0/5",
            "S     172.16.0.0/16 [1/0] via 10.0.0.2",
            "      192.168.10.0/24 is variably subnetted, 2 subnets, 2 masks",
            "C        192.168.10.0/24 is directly connected, Vlan10",
            "L        192.168.10.1/32 is directly connected, Vlan10"]))
        s.set_link("Fa0/5", False)                       # sin cable desaparecen C/L/S
        out = run(s, "do show ip route")
        self.assertNotIn("10.0.0.", out)
        self.assertIn("C        192.168.10.0/24", out)

    def test_svi_follows_ports(self):
        s = mls()
        svi_setup(s)
        self.assertEqual(s.set_link("Fa0/1", False).split("\n")[-1],
                         "%LINEPROTO-5-UPDOWN: Line protocol on Interface Vlan10, changed state to down")
        self.assertIn("Vlan10                 192.168.10.1    YES manual up                    down",
                      run(s, "do show ip int brief"))

    def test_routed_port_and_errors(self):
        s = mls()
        svi_setup(s)
        self.assertIn("% Invalid input detected", run(s, "int fa0/5", "ip address 10.0.0.1 255.255.255.0"))
        run(s, "no switchport")
        self.assertEqual(run(s, "switchport access vlan 10"),
                         "Command rejected: FastEthernet0/5 is not a switching port.")
        self.assertEqual(run(s, "ip address 192.168.10.9 255.255.255.0"), "% 192.168.10.0 overlaps with Vlan10")
        self.assertEqual(run(s, "ip address 10.0.0.0 255.255.255.0"), "Bad mask /24 for address 10.0.0.0")
        run(s, "ip address 10.0.0.1 255.255.255.0")
        self.assertIn("interface FastEthernet0/5\n no switchport\n ip address 10.0.0.1 255.255.255.0\n!",
                      run(s, "do show run"))
        self.assertNotIn("Fa0/5,", run(s, "do show vlan brief"))
        self.assertIn("routed", [l for l in run(s, "do show int status").split("\n")
                                 if l.startswith("Fa0/5 ")][0])
        self.assertEqual(run(s, "do show int fa0/5 switchport"), "Name: Fa0/5\nSwitchport: Disabled")
        run(s, "switchport")
        self.assertIsNone(s.running["interfaces"]["Fa0/5"]["ip"])

    def test_show_ip_interface(self):
        s = mls()
        svi_setup(s)
        run(s, "int vlan 10", "ip helper-address 192.168.30.10")
        out = run(s, "do show ip interface vlan 10").split("\n")
        self.assertEqual(out[:6], ["Vlan10 is up, line protocol is up",
                                   "  Internet address is 192.168.10.1/24",
                                   "  Broadcast address is 255.255.255.255",
                                   "  Address determined by setup command",
                                   "  MTU is 1500 bytes",
                                   "  Helper address is 192.168.30.10"])

    def test_l3_file_and_commands(self):
        with tempfile.TemporaryDirectory() as d:
            s = mls(store=d)
            svi_setup(s)
            run(s, "int vlan 10", "ip helper-address 192.168.30.10", "int fa0/5", "no switchport",
                "ip address 10.0.0.1 255.255.255.252", "exit", "ip route 0.0.0.0 0.0.0.0 10.0.0.2")
            with open(os.path.join(d, "mls1.l3")) as fh:
                lines = fh.read().split("\n")[1:-1]
            self.assertTrue(lines[0].startswith("mac 02:00:02:"))
            self.assertEqual(lines[1:], ["routing 1", "svi 10 up 192.168.10.1/24", "port eth5 up 10.0.0.1/30",
                                         "route 0.0.0.0/0 via 10.0.0.2", "relay 192.168.10.1 192.168.30.10",
                                         "stp 32768 400 600"])
            self.assertIn(["sh", "/sw-vlan.sh", "l3", "mls1"], s.drain_commands())
            again = IOSSession("mls1", store=d)          # sobrevive al reinicio del servidor
            self.assertEqual(again.running["interfaces"]["Fa0/5"]["ip"], "10.0.0.1")

    def test_2960_management_svi(self):
        with tempfile.TemporaryDirectory() as d:
            s = IOSSession("sw2", store=d)
            with open(os.path.join(d, "sw2.l3")) as fh:                     # de fábrica: solo STP
                self.assertEqual(fh.read().split("\n")[1:-1], ["stp 32768 400 600"])
            run(s, "en", "conf t", "int vlan 1", "ip address 192.168.1.2 255.255.255.0", "no shut", "exit",
                "ip default-gateway 192.168.1.1")
            with open(os.path.join(d, "sw2.l3")) as fh:
                lines = fh.read().split("\n")[1:-1]
            self.assertEqual(lines[1:], ["routing 0", "svi 1 up 192.168.1.2/24", "gateway 192.168.1.1",
                                         "stp 32768 400 600"])

    def test_old_json_without_l3_fields(self):
        with tempfile.TemporaryDirectory() as d:
            with open(os.path.join(d, "sw1.json"), "w") as fh:
                json.dump({"running": {"hostname": "Viejo", "interfaces": {"Fa0/1": {"mode": "trunk"}}},
                           "startup": None}, fh)
            s = IOSSession("sw1", store=d)
            self.assertFalse(s.running["interfaces"]["Fa0/1"]["routed"])
            self.assertEqual(s.model, "2960")

    def test_version_3560(self):
        self.assertIn("WS-C3560-24TS", run(IOSSession("mls1"), "show version"))


class OpsTest(unittest.TestCase):
    def test_ping(self):
        s = mls()
        self.assertEqual(run(s, "do ping 10.0.0.2").split("\n")[-1], "Success rate is 0 percent (0/5)")
        self.assertIsNone(s.take_job())                  # sin IP propia no se ejecuta nada
        svi_setup(s)
        run(s, "end")
        self.assertEqual(s.execute("ping 192.168.10.10"),
                         "Type escape sequence to abort.\n"
                         "Sending 5, 100-byte ICMP Echos to 192.168.10.10, timeout is 2 seconds:")
        job = s.take_job()
        self.assertEqual(job["argv"][-1], "192.168.10.10")
        linux = "\n".join("80 bytes from 192.168.10.10: seq=%d ttl=64 time=0.5 ms" % i for i in range(1, 5))
        self.assertEqual(job["format"](linux),
                         ".!!!!\nSuccess rate is 80 percent (4/5), round-trip min/avg/max = 1/1/1 ms")
        self.assertEqual(probe.format_traceroute(" 1  10.0.0.2  0.1 ms  0.2 ms  1.4 ms\n", "10.0.0.2"),
                         "  1   10.0.0.2        0 msec    0 msec    1 msec")

    def test_interfaces_counters_and_arp_from_container(self):
        s = mls()
        svi_setup(s)
        run(s, "end")
        self.assertEqual([k for k, _ in s.refresh_plan("sh int fa0/1")], ["links", "stats"])
        self.assertEqual([k for k, _ in s.refresh_plan("show ip arp")], ["links", "stats", "neigh"])
        self.assertEqual(s.refresh_plan("conf t"), [])
        s.apply_refresh("stats", "eth1 address 02:00:00:00:00:01\neth1 rx_packets 10\neth1 rx_bytes 900\n"
                                 "eth1 multicast 2\nvlan10 address 02:00:02:00:00:01\n")
        out = s.execute("show interfaces fa0/1")
        self.assertIn("address is 0200.0000.0001", out)
        self.assertIn("     10 packets input, 900 bytes, 0 no buffer", out)
        self.assertIn("Fa0/1                  900              8              2              0",
                      s.execute("show interfaces counters"))
        s.execute("clear counters")
        s.execute("")
        self.assertIn("     0 packets input, 0 bytes", s.execute("show interfaces fa0/1"))
        s.apply_refresh("neigh", "192.168.10.10 dev vlan10 lladdr 02:00:00:00:10:01 REACHABLE\n"
                                 "172.20.20.1 dev eth0 lladdr 02:42:00:00:00:01 REACHABLE\n")
        self.assertEqual(s.execute("show arp"), "\n".join([
            "Protocol  Address          Age (min)   Hardware Addr   Type   Interface",
            "Internet  192.168.10.1             -   0200.0200.0001  ARPA   Vlan10",
            "Internet  192.168.10.10            0   0200.0000.1001  ARPA   Vlan10"]))

    def test_cdp(self):
        links = [{"a": {"node": "sw1", "iface": "eth24"}, "b": {"node": "ra1", "iface": "nic1", "port": "eth1"}},
                 {"a": {"node": "pc1", "iface": "nic1"}, "b": {"node": "sw1", "iface": "eth1"}}]
        with tempfile.TemporaryDirectory() as d:
            cdp.publish(d, "ra1", {"hostname": "RA1", "platform": "C2900", "capability": "R", "ip": "10.0.0.1"})
            found = cdp.neighbors("sw1", links, d)
            self.assertEqual(cdp.show_neighbors(found, now=0), "\n".join([
                "Capability Codes: R - Router, T - Trans Bridge, B - Source Route Bridge",
                "                  S - Switch, H - Host, I - IGMP, r - Repeater, P - Phone",
                "Device ID    Local Intrfce   Holdtme    Capability   Platform    Port ID",
                "RA1          Fas 0/24        180        R            C2900       Gig 0/0"]))
            detail = cdp.show_neighbors_detail(found, now=0)
            self.assertIn("  IP address: 10.0.0.1\nPlatform: cisco C2900, Capabilities: Router\n"
                          "Interface: FastEthernet0/24, Port ID (outgoing port): GigabitEthernet0/0", detail)
            s = IOSSession("sw1", store=d)
            s.link_provider = lambda: links
            run(s, "en")
            self.assertIn("RA1          Fas 0/24", s.execute("show cdp neighbors"))
            run(s, "conf t", "int fa0/24", "no cdp enable", "end")
            self.assertNotIn("RA1", s.execute("show cdp neighbors"))
            run(s, "conf t", "no cdp run", "end")
            self.assertEqual(s.execute("show cdp neighbors"), "% CDP is not enabled")

    def test_reload_asks_to_save_when_enabled(self):
        s = IOSSession("sw1")
        s.ask_save_on_reload = True
        run(s, "en", "conf t", "hostname A", "end", "reload")
        self.assertEqual(s.prompt, "System configuration has been modified. Save? [yes/no]: ")
        s.execute("yes")
        self.assertEqual(s.prompt, "Proceed with reload? [confirm]")
        s.execute("")
        self.assertEqual(s.prompt, "A>")

    def test_ssh_and_misc(self):
        s = IOSSession("sw1")
        run(s, "en", "conf t")
        self.assertEqual(s.execute("crypto key generate rsa"), "% Please define a domain-name first.")
        run(s, "ip domain-name lab.local")
        self.assertEqual(s.execute("crypto key generate rsa"),
                         "% Please define a hostname other than Switch.")
        run(s, "hostname S1", "crypto key generate rsa")
        self.assertEqual(s.prompt, "How many bits in the modulus [512]: ")
        self.assertIn("[OK]", s.execute("1024"))
        run(s, "ip ssh version 2", "int fa0/1", "speed 100", "duplex full", "end")
        self.assertEqual(s.execute("show ip ssh").split("\n")[0], "SSH Enabled - version 2.0")
        self.assertIn(" speed 100\n duplex full\n", s.execute("show run int fa0/1"))
        s.execute("terminal length 0")
        self.assertEqual(s.terminal_length, 0)
        self.assertEqual(s.execute("dir"), s.execute("show flash:"))
        self.assertIn("%SSH-5-ENABLED", s.execute("show logging"))

    def test_pager(self):
        p = pager.Pager("\n".join(str(i) for i in range(10)), 4)
        self.assertEqual(p.first(), ("0\n1\n2", True))
        self.assertEqual(p.key("\r"), ("3", True))
        self.assertEqual(p.key(" "), ("4\n5\n6", True))
        self.assertEqual(p.key("q"), ("", False))
        self.assertEqual(pager.Pager("a\nb", 0).first(), ("a\nb", False))

    def test_console_glue(self):
        class Dev:
            def __init__(self):
                self.session = IOSSession("sw1")
                self.ran = []

            async def docker(self, argv, timeout=None):
                self.ran.append(argv)
                return 0, "1: eth1@if2: <UP,LOWER_UP> mtu 1500\n" if argv[-1] == "show" else "", ""

            async def apply_pending(self):
                self.session.drain_commands()

        dev = Dev()
        run(dev.session, "en")
        asyncio.run(console_glue.before_command(dev, "show ip int brief"))
        self.assertTrue(dev.session.runtime.links["Fa0/1"])


if __name__ == "__main__":
    unittest.main()
