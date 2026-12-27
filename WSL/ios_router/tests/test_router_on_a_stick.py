"""Sesión típica de CCNA: router-on-a-stick (VLAN 10 y 20 en g0/0.10 / g0/0.20).

Ejecutar desde la carpeta que contiene ios_router/:
    python3 -m unittest discover -s ios_router/tests -t .
Las salidas esperadas siguen el formato de un ISR 2911 de Packet Tracer (IOS 15.1).
"""
import json
import os
import tempfile
import unittest

from ios_router import IOSRouterSession, RecordingExecutor


def run(session, lines):
    """Transcripción 'prompt+comando\\nsalida' como en la consola."""
    out = []
    for line in lines:
        out.append(session.prompt + line)
        text = session.execute(line)
        if text:
            out.append(text.rstrip("\n"))
    return "\n".join(out)


ROAS_SCRIPT = [
    "enable",
    "configure terminal",
    "hostname R1",
    "interface g0/0",
    "no shutdown",
    "interface g0/0.10",
    "encapsulation dot1Q 10",
    "ip address 192.168.10.1 255.255.255.0",
    "interface g0/0.20",
    "encapsulation dot1Q 20",
    "ip address 192.168.20.1 255.255.255.0",
    "end",
]

EXPECTED_TRANSCRIPT = "\n".join([
    "Router>enable",
    "Router#configure terminal",
    "Enter configuration commands, one per line.  End with CNTL/Z.",
    "Router(config)#hostname R1",
    "R1(config)#interface g0/0",
    "R1(config-if)#no shutdown",
    "%LINK-5-CHANGED: Interface GigabitEthernet0/0, changed state to up",
    "%LINEPROTO-5-UPDOWN: Line protocol on Interface GigabitEthernet0/0, changed state to up",
    "R1(config-if)#interface g0/0.10",
    "%LINK-5-CHANGED: Interface GigabitEthernet0/0.10, changed state to up",
    "%LINEPROTO-5-UPDOWN: Line protocol on Interface GigabitEthernet0/0.10, changed state to up",
    "R1(config-subif)#encapsulation dot1Q 10",
    "R1(config-subif)#ip address 192.168.10.1 255.255.255.0",
    "R1(config-subif)#interface g0/0.20",
    "%LINK-5-CHANGED: Interface GigabitEthernet0/0.20, changed state to up",
    "%LINEPROTO-5-UPDOWN: Line protocol on Interface GigabitEthernet0/0.20, changed state to up",
    "R1(config-subif)#encapsulation dot1Q 20",
    "R1(config-subif)#ip address 192.168.20.1 255.255.255.0",
    "R1(config-subif)#end",
    "%SYS-5-CONFIG_I: Configured from console by console",
])

EXPECTED_BRIEF = """\
Interface              IP-Address      OK? Method Status                Protocol
GigabitEthernet0/0     unassigned      YES unset  up                    up
GigabitEthernet0/0.10  192.168.10.1    YES manual up                    up
GigabitEthernet0/0.20  192.168.20.1    YES manual up                    up
GigabitEthernet0/1     unassigned      YES unset  administratively down down
GigabitEthernet0/2     unassigned      YES unset  administratively down down
Vlan1                  unassigned      YES unset  administratively down down"""

CODES = """\
Codes: L - local, C - connected, S - static, R - RIP, M - mobile, B - BGP
       D - EIGRP, EX - EIGRP external, O - OSPF, IA - OSPF inter area
       N1 - OSPF NSSA external type 1, N2 - OSPF NSSA external type 2
       E1 - OSPF external type 1, E2 - OSPF external type 2, E - EGP
       i - IS-IS, L1 - IS-IS level-1, L2 - IS-IS level-2, ia - IS-IS inter area
       * - candidate default, U - per-user static route, o - ODR
       P - periodic downloaded static route
"""

EXPECTED_ROUTE = CODES + """
Gateway of last resort is not set

     192.168.10.0/24 is variably subnetted, 2 subnets, 2 masks
C       192.168.10.0/24 is directly connected, GigabitEthernet0/0.10
L       192.168.10.1/32 is directly connected, GigabitEthernet0/0.10
     192.168.20.0/24 is variably subnetted, 2 subnets, 2 masks
C       192.168.20.0/24 is directly connected, GigabitEthernet0/0.20
L       192.168.20.1/32 is directly connected, GigabitEthernet0/0.20"""


class RouterOnAStickTest(unittest.TestCase):
    def setUp(self):
        self.ex = RecordingExecutor()
        self.s = IOSRouterSession("r1", executor=self.ex)
        self.assertEqual(self.s.set_link("Gi0/0", True), "")    # cable a SW2 (g0/0 aún en shutdown)
        self.attach = [" ".join(c) for c in self.s.drain_commands()]
        self.transcript = run(self.s, ROAS_SCRIPT)

    def test_transcript_prompts_and_messages(self):
        self.assertEqual(self.transcript, EXPECTED_TRANSCRIPT)
        self.assertEqual(self.s.prompt, "R1#")

    def test_show_ip_interface_brief(self):
        self.assertEqual(self.s.execute("show ip interface brief"), EXPECTED_BRIEF)
        self.assertEqual(self.s.execute("sh ip int br"), EXPECTED_BRIEF)

    def test_show_ip_route(self):
        self.assertEqual(self.s.execute("show ip route"), EXPECTED_ROUTE)
        self.assertEqual(self.s.execute("sh ip ro"), EXPECTED_ROUTE)

    def test_linux_commands(self):
        # al conectar el cable con la config por defecto: puerto limpio y abajo (shutdown)
        self.assertEqual(self.attach, ["ip -4 addr flush dev eth1", "ip link set dev eth1 down"])
        self.assertEqual([" ".join(c) for c in self.s.drain_commands()], [
            "ip link set dev eth1 up",
            "ip link add link eth1 name eth1.10 type vlan id 10",
            "ip link set dev eth1.10 up",
            "ip addr replace 192.168.10.1/24 brd + dev eth1.10",
            "ip link add link eth1 name eth1.20 type vlan id 20",
            "ip link set dev eth1.20 up",
            "ip addr replace 192.168.20.1/24 brd + dev eth1.20",
        ])
        self.assertEqual(self.ex.history[-1], ["ip", "addr", "replace", "192.168.20.1/24", "brd", "+",
                                               "dev", "eth1.20"])

    def test_bootstrap_enables_forwarding(self):
        cmds = [" ".join(c) for c in self.s.bootstrap()]
        self.assertEqual(cmds[:2], ["sysctl -w net.ipv4.ip_forward=1", "ip route del default dev eth0"])
        self.assertIn("ip link del dev eth1.10", cmds)                 # limpia restos y recrea
        self.assertIn("ip link add link eth1 name eth1.10 type vlan id 10", cmds)
        self.assertIn("ip addr replace 192.168.20.1/24 brd + dev eth1.20", cmds)
        self.assertFalse(any(" eth2" in c for c in cmds))              # g0/1 sin cable: no se toca

    def test_running_config(self):
        run_cfg = self.s.execute("show running-config")
        self.assertTrue(run_cfg.startswith("Building configuration...\n\nCurrent configuration : "))
        self.assertIn("\nversion 15.1\n", run_cfg)
        self.assertIn("\nhostname R1\n", run_cfg)
        self.assertIn("\ninterface GigabitEthernet0/0\n no ip address\n duplex auto\n speed auto\n!\n"
                      "interface GigabitEthernet0/0.10\n encapsulation dot1Q 10\n"
                      " ip address 192.168.10.1 255.255.255.0\n!\n"
                      "interface GigabitEthernet0/0.20\n encapsulation dot1Q 20\n"
                      " ip address 192.168.20.1 255.255.255.0\n!\n"
                      "interface GigabitEthernet0/1\n no ip address\n duplex auto\n speed auto\n shutdown\n!\n",
                      run_cfg)
        self.assertIn("\ninterface Vlan1\n no ip address\n shutdown\n!\n", run_cfg)
        self.assertTrue(run_cfg.rstrip().endswith("\nend"))
        size = int(run_cfg.split("Current configuration : ")[1].split(" bytes")[0])
        self.assertEqual(size, len(run_cfg.split(" bytes\n", 1)[1]))

    def test_show_interfaces_subif(self):
        out = self.s.execute("show interfaces g0/0.10").split("\n")
        self.assertEqual(out[0], "GigabitEthernet0/0.10 is up, line protocol is up (connected)")
        self.assertEqual(out[2], "  Internet address is 192.168.10.1/24")
        self.assertIn("  Encapsulation 802.1Q Virtual LAN, Vlan ID 10", out)
        phys = self.s.execute("show interfaces GigabitEthernet 0/0").split("\n")
        self.assertEqual(phys[0], "GigabitEthernet0/0 is up, line protocol is up (connected)")
        self.assertIn("  Full-duplex, 1000Mb/s, media type is RJ45", phys)
        self.assertEqual(self.s.execute("show interfaces g0/1").split("\n")[0],
                         "GigabitEthernet0/1 is administratively down, line protocol is down (disabled)")
        # una subinterfaz que no existe -> '^' bajo el nombre ('R1#' + 'show interfaces ')
        self.assertEqual(self.s.execute("show interfaces g0/0.99"),
                         " " * 19 + "^\n% Invalid input detected at '^' marker.\n")

    def test_cable_unplug_and_replug(self):
        msg = self.s.set_link("Gi0/0", False)
        self.assertEqual(msg, "%LINK-3-UPDOWN: Interface GigabitEthernet0/0, changed state to down\n"
                              "%LINEPROTO-5-UPDOWN: Line protocol on Interface GigabitEthernet0/0, "
                              "changed state to down")
        self.assertIn("GigabitEthernet0/0.10  192.168.10.1    YES manual down                  down",
                      self.s.execute("sh ip int br"))
        self.assertTrue(self.s.execute("show ip route").endswith("Gateway of last resort is not set\n"))
        self.s.drain_commands()
        # el veth se recrea al reconectar: se reaplica TODO el puerto (subinterfaces incluidas)
        msg = self.s.set_link("Gi0/0", True)
        self.assertTrue(msg.startswith("%LINK-3-UPDOWN: Interface GigabitEthernet0/0, changed state to up\n"))
        self.assertIn("%LINK-5-CHANGED: Interface GigabitEthernet0/0.20, changed state to up", msg)
        self.assertEqual([" ".join(c) for c in self.s.drain_commands()], [
            "ip -4 addr flush dev eth1",
            "ip link set dev eth1 up",
            "ip link add link eth1 name eth1.10 type vlan id 10",
            "ip link set dev eth1.10 up",
            "ip addr replace 192.168.10.1/24 brd + dev eth1.10",
            "ip link add link eth1 name eth1.20 type vlan id 20",
            "ip link set dev eth1.20 up",
            "ip addr replace 192.168.20.1/24 brd + dev eth1.20",
        ])

    def test_shutdown_parent_takes_subifs_down(self):
        out = run(self.s, ["conf t", "int g0/0", "shutdown"])
        self.assertTrue(out.endswith(
            "%LINK-5-CHANGED: Interface GigabitEthernet0/0, changed state to administratively down\n"
            "%LINEPROTO-5-UPDOWN: Line protocol on Interface GigabitEthernet0/0, changed state to down"))
        self.assertIn("GigabitEthernet0/0.20  192.168.20.1    YES manual administratively down down",
                      self.s.execute("do sh ip int br"))
        self.assertEqual(self.s.drain_commands()[-1], ["ip", "link", "set", "dev", "eth1", "down"])

    def test_copy_run_start_and_persistence(self):
        with tempfile.TemporaryDirectory() as d:
            s = IOSRouterSession("r1", store=d)
            s.set_link("Gi0/0", True)
            run(s, ROAS_SCRIPT)
            self.assertEqual(s.execute("copy run start"), "")
            self.assertEqual(s.prompt, "Destination filename [startup-config]? ")
            self.assertEqual(s.execute(""), "Building configuration...\n[OK]")
            with open(os.path.join(d, "r1.json"), encoding="utf-8") as fh:
                data = json.load(fh)
            self.assertEqual(data["startup"]["interfaces"]["Gi0/0.10"]["encap"], 10)
            self.assertEqual(data["running"]["interfaces"]["Gi0/0"]["shutdown"], False)
            s2 = IOSRouterSession("r1", store=d)       # otra conexión de consola
            self.assertEqual(s2.prompt, "R1>")
            s2.set_link("Gi0/0", True)
            self.assertEqual(s2.execute("sh ip int br"), EXPECTED_BRIEF)
            s2.execute("en")
            self.assertIn("hostname R1", s2.execute("show startup-config"))
            self.assertEqual(s2.execute("write"), "Building configuration...\n[OK]")


class StaticRoutesTest(unittest.TestCase):
    def setUp(self):
        self.s = IOSRouterSession("r1")
        for p in ("Gi0/0", "Gi0/1"):
            self.s.set_link(p, True)
        run(self.s, ["en", "conf t",
                     "int g0/0", "no sh", "ip address 192.168.1.1 255.255.255.0",
                     "int g0/1", "no sh", "ip address 10.0.0.2 255.255.255.0",
                     "exit"])
        self.s.drain_commands()

    def test_static_and_default_route(self):
        run(self.s, ["ip route 0.0.0.0 0.0.0.0 10.0.0.1",
                     "ip route 172.16.0.0 255.255.0.0 192.168.1.254",
                     "ip route 172.17.5.0 255.255.255.0 g0/1",
                     "ip route 192.168.50.0 255.255.255.0 192.168.1.254 200",   # flotante
                     "ip route 192.168.50.0 255.255.255.0 10.0.0.1"])
        self.assertEqual(self.s.execute("do show ip route"), CODES + """
Gateway of last resort is 10.0.0.1 to network 0.0.0.0

S*   0.0.0.0/0 [1/0] via 10.0.0.1
     10.0.0.0/8 is variably subnetted, 2 subnets, 2 masks
C       10.0.0.0/24 is directly connected, GigabitEthernet0/1
L       10.0.0.2/32 is directly connected, GigabitEthernet0/1
S    172.16.0.0/16 [1/0] via 192.168.1.254
     172.17.0.0/24 is subnetted, 1 subnets
S       172.17.5.0 is directly connected, GigabitEthernet0/1
     192.168.1.0/24 is variably subnetted, 2 subnets, 2 masks
C       192.168.1.0/24 is directly connected, GigabitEthernet0/0
L       192.168.1.1/32 is directly connected, GigabitEthernet0/0
S    192.168.50.0/24 [1/0] via 10.0.0.1""")
        self.assertEqual([" ".join(c) for c in self.s.drain_commands()], [
            "ip route replace default via 10.0.0.1 dev eth2",
            "ip route replace 172.16.0.0/16 via 192.168.1.254 dev eth1",
            "ip route replace 172.17.5.0/24 dev eth2",
            "ip route replace 192.168.50.0/24 via 192.168.1.254 dev eth1",   # sola, antes de la de AD 1
            "ip route replace 192.168.50.0/24 via 10.0.0.1 dev eth2",
        ])
        self.assertIn("\nip classless\nip route 0.0.0.0 0.0.0.0 10.0.0.1\n"
                      "ip route 172.16.0.0 255.255.0.0 192.168.1.254\n"
                      "ip route 172.17.5.0 255.255.255.0 GigabitEthernet0/1\n"
                      "ip route 192.168.50.0 255.255.255.0 192.168.1.254 200\n",
                      self.s.execute("do sh run"))
        # sin la de AD 1, la flotante pasa a la tabla
        self.s.execute("no ip route 192.168.50.0 255.255.255.0 10.0.0.1")
        self.assertIn("S    192.168.50.0/24 [200/0] via 192.168.1.254", self.s.execute("do sh ip route static"))
        self.assertEqual([" ".join(c) for c in self.s.drain_commands()],
                         ["ip route replace 192.168.50.0/24 via 192.168.1.254 dev eth1"])

    def test_route_removed_when_interface_down(self):
        self.s.execute("ip route 0.0.0.0 0.0.0.0 10.0.0.1")
        self.s.drain_commands()
        self.s.set_link("Gi0/1", False)
        self.assertNotIn("S*", self.s.execute("do sh ip route"))
        self.assertEqual(self.s.drain_commands(), [])   # sin cable el kernel ya la borró
        self.s.set_link("Gi0/1", True)
        self.assertEqual(self.s.drain_commands()[-1],
                         ["ip", "route", "replace", "default", "via", "10.0.0.1", "dev", "eth2"])

    def test_route_errors(self):
        self.assertEqual(self.s.execute("ip route 10.1.1.1 255.255.255.0 10.0.0.1"),
                         "%Inconsistent address and mask")
        self.assertEqual(self.s.execute("ip route 10.1.1.0 255.255.255.0 10.0.0.2"),
                         "%Invalid next hop address (it's this router)")
        self.assertEqual(self.s.execute("no ip route 10.9.9.0 255.255.255.0"), "%No matching route to delete")
        # siguiente salto sin ruta: se guarda pero no se instala (como IOS)
        self.s.execute("ip route 10.9.9.0 255.255.255.0 8.8.8.8")
        self.assertNotIn("10.9.9.0", self.s.execute("do sh ip route"))
        self.assertIn("ip route 10.9.9.0 255.255.255.0 8.8.8.8", self.s.execute("do sh run"))


class ErrorsAndHelpTest(unittest.TestCase):
    def setUp(self):
        self.s = IOSRouterSession("r1")

    def test_invalid_marker_and_translating(self):
        self.assertEqual(self.s.execute("hola"),
                         'Translating "hola"...domain server (255.255.255.255)\n'
                         "% Unknown command or computer name, or unable to find computer address\n")
        self.assertEqual(self.s.execute("show running-config"),
                         " " * 12 + "^\n% Invalid input detected at '^' marker.\n")
        self.s.execute("en")
        self.assertEqual(self.s.execute("show ip interface brif"),
                         " " * 28 + "^\n% Invalid input detected at '^' marker.\n")
        self.s.execute("conf t")
        # 'Router(config)#' (15) + 'interface ' (10): g0/3 no existe en un 2911
        self.assertEqual(self.s.execute("interface g0/3"),
                         " " * 25 + "^\n% Invalid input detected at '^' marker.\n")
        self.s.execute("int g0/0")
        # encapsulation no existe en la interfaz física ('^' tras el prefijo común con 'end')
        self.assertEqual(self.s.execute("encapsulation dot1Q 10"),
                         " " * 20 + "^\n% Invalid input detected at '^' marker.\n")
        self.assertEqual(self.s.execute("ip address 192.168.1.1 255.255.255.256"),
                         " " * 41 + "^\n% Invalid input detected at '^' marker.\n")

    def test_ambiguous_and_incomplete(self):
        self.s.execute("en")
        self.assertEqual(self.s.execute("c"), '% Ambiguous command:  "c"\n')
        self.assertEqual(self.s.execute("show ip"), "% Incomplete command.\n")
        self.s.execute("conf t")
        self.assertEqual(self.s.execute("ip route 10.0.0.0 255.0.0.0"), "% Incomplete command.\n")
        self.s.execute("int g0/0.10")
        self.assertEqual(self.s.execute("encapsulation dot1Q"), "% Incomplete command.\n")

    def test_question_mark(self):
        self.s.execute("en")
        self.assertEqual(self.s.execute("sh?"), "show")
        self.assertEqual(self.s.pending_input, "sh")
        help_ip = self.s.execute("show ip ?")      # la lista crece con ACL/NAT/DHCP (como en IOS)
        self.assertRegex(help_ip, r"  interface +IP interface status and configuration\n")
        self.assertRegex(help_ip, r"  route +IP routing table\n")
        self.assertEqual(self.s.execute("show ip route ?"),
                         "  connected  Connected networks\n  ospf       Open Shortest Path First (OSPF)\n"
                         "  static     Static routes\n"
                         "  A.B.C.D    Network to display information about\n  <cr>")
        self.assertTrue(self.s.execute("?").startswith("Exec commands:\n"))
        self.s.execute("conf t")
        self.s.execute("int g0/0.10")
        self.assertEqual(self.s.execute("encapsulation ?"), "  dot1Q  IEEE 802.1Q Virtual LAN")
        self.assertEqual(self.s.execute("encapsulation dot1Q ?"), "  <1-4094>  IEEE 802.1Q VLAN ID")
        self.assertEqual(self.s.execute("encapsulation dot1Q 10 ?"),
                         "  native  Make this as native vlan\n  <cr>")
        self.assertEqual(self.s.execute("ip address ?"), "  A.B.C.D  IP address")
        self.assertEqual(self.s.execute("interface ?"), "  GigabitEthernet  GigabitEthernet IEEE 802.3z")

    def test_subif_requires_encapsulation_and_checks(self):
        run(self.s, ["en", "conf t", "int g0/0.10"])
        self.assertEqual(self.s.execute("ip address 192.168.10.1 255.255.255.0"),
                         "% Configuring IP routing on a LAN subinterface is only allowed if that "
                         "subinterface is already configured as part of an IEEE 802.10, IEEE 802.1Q, "
                         "or ISL vLAN.")
        self.s.execute("encapsulation dot1q 10")       # 'dot1q' en minúsculas también vale
        self.s.execute("ip address 192.168.10.1 255.255.255.0")
        self.s.execute("int g0/0.11")
        self.assertEqual(self.s.execute("encapsulation dot1Q 10"),
                         "Configuration of multiple subinterfaces of the same main interface with the same "
                         "VID (10) is not permitted.\nThis VID is already configured on GigabitEthernet0/0.10.")
        self.s.execute("encapsulation dot1Q 11")
        self.assertEqual(self.s.execute("ip address 192.168.10.2 255.255.255.0"),
                         "% 192.168.10.0 overlaps with GigabitEthernet0/0.10")
        self.assertEqual(self.s.execute("ip address 192.168.11.0 255.255.255.0"),
                         "Bad mask /24 for address 192.168.11.0")
        self.assertEqual(self.s.execute("ip address 192.168.11.1 255.0.255.0"),
                         "Bad mask 0xFF00FF00 for address 192.168.11.1")

    def test_do_and_global_from_submode(self):
        run(self.s, ["en", "conf t", "int g0/0.10"])
        self.assertIn("Interface              IP-Address", self.s.execute("do sh ip int br"))
        self.assertEqual(self.s.execute("do sh ip int brx"),
                         " " * 36 + "^\n% Invalid input detected at '^' marker.\n")
        self.assertEqual(self.s.prompt, "Router(config-subif)#")
        self.s.execute("router ospf 1")             # comando global desde un submodo
        self.assertEqual(self.s.prompt, "Router(config-router)#")
        self.s.execute("int GigabitEthernet 0/1")
        self.assertEqual((self.s.prompt, self.s.ctx_iface), ("Router(config-if)#", "Gi0/1"))
        self.s.execute("ex")
        self.assertEqual(self.s.prompt, "Router(config)#")

    def test_no_interface_removes_subif(self):
        self.s.set_link("Gi0/0", True)
        run(self.s, ["en", "conf t", "int g0/0", "no sh", "int g0/0.10", "enc dot1Q 10",
                     "ip add 192.168.10.1 255.255.255.0", "exit"])
        self.s.drain_commands()
        self.s.execute("no interface g0/0.10")
        self.assertNotIn("0/0.10", self.s.execute("do sh ip int br"))
        self.assertEqual(self.s.drain_commands(), [["ip", "link", "del", "dev", "eth1.10"]])
        self.assertTrue(self.s.execute("no interface g0/0").endswith(INVALID_TAIL))


INVALID_TAIL = "^\n% Invalid input detected at '^' marker.\n"


class OspfStateTest(unittest.TestCase):
    def test_ospf_running_config_only(self):
        s = IOSRouterSession("r1")
        run(s, ["en", "conf t", "int g0/0.10", "encapsulation dot1Q 10",
                "ip address 192.168.10.1 255.255.255.0", "exit",
                "router ospf 1", "router-id 1.1.1.1",
                "network 192.168.10.0 0.0.0.255 area 0",
                "network 10.0.0.0 0.0.0.3 area 0",
                "passive-interface g0/0.10", "end"])
        sent = s.drain_commands()                  # OSPF: un guion idempotente para FRR
        self.assertTrue(all(c[:2] == ["sh", "-c"] for c in sent))
        self.assertIn("interface eth1.10|ip ospf area 0", sent[-1][2])
        self.assertIn("\nrouter ospf 1\n router-id 1.1.1.1\n log-adjacency-changes\n"
                      " passive-interface GigabitEthernet0/0.10\n"
                      " network 192.168.10.0 0.0.0.255 area 0\n"
                      " network 10.0.0.0 0.0.0.3 area 0\n!\n", s.execute("show run"))
        run(s, ["conf t", "router ospf 1", "no network 10.0.0.0 0.0.0.3 area 0", "end"])
        self.assertNotIn("10.0.0.0 0.0.0.3", s.execute("show run"))
        run(s, ["conf t", "no router ospf 1", "end"])
        self.assertNotIn("router ospf", s.execute("show run"))


class ReloadAndExitTest(unittest.TestCase):
    def test_reload_restores_startup(self):
        s = IOSRouterSession("r1")
        run(s, ["en", "conf t", "hostname A", "end", "wr", "conf t", "hostname B", "end"])
        self.assertEqual(s.execute("reload"), "")
        self.assertEqual(s.prompt, "Proceed with reload? [confirm]")
        s.execute("")
        self.assertEqual(s.prompt, "A>")

    def test_exit_closes_session(self):
        s = IOSRouterSession("r1")
        s.execute("exit")
        self.assertTrue(s.closed)


if __name__ == "__main__":
    unittest.main()
