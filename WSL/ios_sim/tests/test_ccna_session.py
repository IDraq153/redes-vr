"""Sesión típica de CCNA 1/2: VLAN 10/20, puertos de acceso y troncal.

Ejecutar desde la carpeta que contiene ios_sim/:
    python3 -m unittest discover -s ios_sim/tests -t .
"""
import json
import os
import tempfile
import unittest

from ios_sim import IOSSession, RecordingExecutor


def run(session, lines):
    """Devuelve la transcripción 'prompt+comando\\nsalida' como en la consola."""
    out = []
    for line in lines:
        out.append(session.prompt + line)
        text = session.execute(line)
        if text:
            out.append(text.rstrip("\n"))
    return "\n".join(out)


CCNA_SCRIPT = [
    "enable",
    "configure terminal",
    "hostname SW-AULA",
    "vlan 10",
    "name VENTAS",
    "vlan 20",
    "name CONTABILIDAD",
    "exit",
    "interface range fa0/1 - 2",
    "switchport mode access",
    "switchport access vlan 10",
    "exit",
    "int range fa0/3-4",
    "sw mo acc",
    "sw acc vl 20",
    "int gi0/1",
    "switchport mode trunk",
    "switchport trunk allowed vlan 10,20",
    "description UPLINK-SW1",
    "end",
]

EXPECTED_VLAN_BRIEF = """
VLAN Name                             Status    Ports
---- -------------------------------- --------- -------------------------------
1    default                          active    Fa0/5, Fa0/6, Fa0/7, Fa0/8
                                                Fa0/9, Fa0/10, Fa0/11, Fa0/12
                                                Fa0/13, Fa0/14, Fa0/15, Fa0/16
                                                Fa0/17, Fa0/18, Fa0/19, Fa0/20
                                                Fa0/21, Fa0/22, Fa0/23, Fa0/24
                                                Gi0/2
10   VENTAS                           active    Fa0/1, Fa0/2
20   CONTABILIDAD                     active    Fa0/3, Fa0/4
1002 fddi-default                     act/unsup
1003 token-ring-default               act/unsup
1004 fddinet-default                  act/unsup
1005 trnet-default                    act/unsup"""

EXPECTED_TRUNK = """
Port        Mode             Encapsulation  Status        Native vlan
Gi0/1       on               802.1q         trunking      1

Port        Vlans allowed on trunk
Gi0/1       10,20

Port        Vlans allowed and active in management domain
Gi0/1       10,20

Port        Vlans in spanning tree forwarding state and not pruned
Gi0/1       10,20"""


class CCNASessionTest(unittest.TestCase):
    def setUp(self):
        self.s = IOSSession("sw2")
        for p in ("Fa0/1", "Fa0/3", "Gi0/1"):       # cables conectados
            self.s.set_link(p, True)
        self.s.drain_commands()
        self.transcript = run(self.s, CCNA_SCRIPT)

    def test_prompts_and_modes(self):
        expected = "\n".join([
            "Switch>enable",
            "Switch#configure terminal",
            "Enter configuration commands, one per line.  End with CNTL/Z.",
            "Switch(config)#hostname SW-AULA",
            "SW-AULA(config)#vlan 10",
            "SW-AULA(config-vlan)#name VENTAS",
            "SW-AULA(config-vlan)#vlan 20",
            "SW-AULA(config-vlan)#name CONTABILIDAD",
            "SW-AULA(config-vlan)#exit",
            "SW-AULA(config)#interface range fa0/1 - 2",
            "SW-AULA(config-if-range)#switchport mode access",
            "SW-AULA(config-if-range)#switchport access vlan 10",
            "SW-AULA(config-if-range)#exit",
            "SW-AULA(config)#int range fa0/3-4",
            "SW-AULA(config-if-range)#sw mo acc",
            "SW-AULA(config-if-range)#sw acc vl 20",
            "SW-AULA(config-if-range)#int gi0/1",
            "SW-AULA(config-if)#switchport mode trunk",
            "SW-AULA(config-if)#switchport trunk allowed vlan 10,20",
            "SW-AULA(config-if)#description UPLINK-SW1",
            "SW-AULA(config-if)#end",
            "%SYS-5-CONFIG_I: Configured from console by console",
        ])
        self.assertEqual(self.transcript, expected)
        self.assertEqual(self.s.prompt, "SW-AULA#")

    def test_show_vlan_brief(self):
        self.assertEqual(self.s.execute("show vlan brief"), EXPECTED_VLAN_BRIEF)
        self.assertEqual(self.s.execute("sh vlan br"), EXPECTED_VLAN_BRIEF)
        self.assertEqual(self.s.execute("sh vl"), EXPECTED_VLAN_BRIEF)

    def test_show_interfaces_trunk(self):
        self.assertEqual(self.s.execute("show interfaces trunk"), EXPECTED_TRUNK)
        self.s.set_link("Gi0/1", False)               # sin cable no hay troncal operativa
        self.assertEqual(self.s.execute("sh int trunk"), "")

    def test_show_interfaces_status(self):
        lines = self.s.execute("show interfaces status").split("\n")
        self.assertEqual(lines[1], "Port      Name               Status       Vlan       Duplex  Speed Type")
        self.assertEqual(lines[2], "Fa0/1                        connected    10         a-full  a-100 10/100BaseTX")
        self.assertEqual(lines[3], "Fa0/2                        notconnect   10           auto   auto 10/100BaseTX")
        self.assertEqual(lines[5], "Fa0/4                        notconnect   20           auto   auto 10/100BaseTX")
        self.assertEqual(lines[26],
                         "Gi0/1     UPLINK-SW1         connected    trunk      a-full a-1000 10/100/1000BaseTX")
        self.assertEqual(len(lines), 2 + 26)

    def test_running_config(self):
        run_cfg = self.s.execute("show running-config")
        self.assertTrue(run_cfg.startswith("Building configuration...\n\nCurrent configuration : "))
        self.assertIn("\nhostname SW-AULA\n", run_cfg)
        self.assertIn("\ninterface FastEthernet0/1\n switchport access vlan 10\n switchport mode access\n!\n",
                      run_cfg)
        self.assertIn("\ninterface FastEthernet0/4\n switchport access vlan 20\n switchport mode access\n!\n",
                      run_cfg)
        self.assertIn("\ninterface FastEthernet0/5\n!\n", run_cfg)
        self.assertIn("\ninterface GigabitEthernet0/1\n description UPLINK-SW1\n"
                      " switchport trunk allowed vlan 10,20\n switchport mode trunk\n!\n", run_cfg)
        self.assertTrue(run_cfg.rstrip().endswith("\nend"))
        # el contador de bytes coincide con el cuerpo
        size = int(run_cfg.split("Current configuration : ")[1].split(" bytes")[0])
        body = run_cfg.split(" bytes\n", 1)[1]
        self.assertEqual(size, len(body))

    def test_backend_commands_for_linked_ports(self):
        cmds = [" ".join(c) for c in self.s.drain_commands()]
        self.assertIn("bridge vlan del dev eth1 vid 1", cmds)
        self.assertIn("bridge vlan add dev eth1 vid 10 pvid untagged", cmds)
        self.assertIn("bridge vlan add dev eth3 vid 20 pvid untagged", cmds)
        # troncal Gi0/1 = eth25: 10 y 20 etiquetadas, la nativa 1 no está permitida
        self.assertIn("bridge vlan add dev eth25 vid 10", cmds)
        self.assertIn("bridge vlan add dev eth25 vid 20", cmds)
        self.assertEqual(cmds[-1], "bridge vlan del dev eth25 vid 1")
        # Fa0/2 y Fa0/4 no tienen cable: no se tocan todavía
        self.assertFalse(any(" eth2 " in c or " eth4 " in c for c in cmds))
        # al conectar Fa0/2 se aplica su config
        msg = self.s.set_link("Fa0/2", True)
        self.assertEqual(msg, "%LINK-3-UPDOWN: Interface FastEthernet0/2, changed state to up\n"
                              "%LINEPROTO-5-UPDOWN: Line protocol on Interface FastEthernet0/2, changed state to up")
        self.assertEqual([" ".join(c) for c in self.s.drain_commands()],
                         ["bridge vlan del dev eth2 vid 1", "bridge vlan add dev eth2 vid 10 pvid untagged"])

    def test_copy_run_start_and_persistence(self):
        with tempfile.TemporaryDirectory() as d:
            s = IOSSession("sw2", store=d)
            run(s, CCNA_SCRIPT)
            self.assertEqual(s.execute("copy run start"), "")
            self.assertEqual(s.prompt, "Destination filename [startup-config]? ")
            self.assertEqual(s.execute(""), "Building configuration...\n[OK]")
            self.assertEqual(s.prompt, "SW-AULA#")
            with open(os.path.join(d, "sw2.json"), encoding="utf-8") as fh:
                data = json.load(fh)
            self.assertEqual(data["startup"]["vlans"]["10"]["name"], "VENTAS")
            self.assertEqual(data["running"]["interfaces"]["Gi0/1"]["mode"], "trunk")
            # nueva sesión (otra conexión de consola): mismo switch y misma config
            s2 = IOSSession("sw2", store=d)
            self.assertEqual(s2.prompt, "SW-AULA>")
            s2.execute("en")
            self.assertEqual(s2.execute("sh vlan br"), EXPECTED_VLAN_BRIEF)
            self.assertIn("hostname SW-AULA", s2.execute("show startup-config"))
            self.assertEqual(s2.execute("write memory"), "Building configuration...\n[OK]")


class ErrorsAndHelpTest(unittest.TestCase):
    def setUp(self):
        self.s = IOSSession("sw1")

    def test_invalid_input_marker(self):
        self.s.execute("enable")
        # 'Switch#' (7) + 'show vlan ' (10) + 'bri' (3) -> '^' bajo la 'f'
        self.assertEqual(self.s.execute("show vlan brif"),
                         " " * 20 + "^\n% Invalid input detected at '^' marker.\n")
        self.assertEqual(self.s.execute("configure termnal"),
                         "                     ^\n% Invalid input detected at '^' marker.\n")
        self.s.execute("conf t")
        # 'Switch(config)#' = 15; 'vlan ' = 5 -> '^' bajo el 5000
        self.assertEqual(self.s.execute("vlan 5000"),
                         " " * 20 + "^\n% Invalid input detected at '^' marker.\n")
        self.assertEqual(self.s.execute("interface fa0/25"),
                         " " * 25 + "^\n% Invalid input detected at '^' marker.\n")

    def test_user_mode_restrictions(self):
        out = self.s.execute("show running-config")
        self.assertEqual(out, " " * 12 + "^\n% Invalid input detected at '^' marker.\n")
        self.assertIn("Unknown command or computer name", self.s.execute("conf"))

    def test_translating_unknown_word(self):
        self.assertEqual(self.s.execute("hola"),
                         'Translating "hola"...domain server (255.255.255.255)\n'
                         "% Unknown command or computer name, or unable to find computer address\n")

    def test_ambiguous_and_incomplete(self):
        self.s.execute("en")
        self.assertEqual(self.s.execute("c"), '% Ambiguous command:  "c"\n')
        self.assertEqual(self.s.execute("configure"), "% Incomplete command.\n")
        self.s.execute("conf t")
        self.s.execute("int fa0/1")
        self.assertEqual(self.s.execute("switchport access vlan"), "% Incomplete command.\n")
        self.assertEqual(self.s.execute("switchport trunk allowed vlan a 10"),
                         '% Ambiguous command:  "switchport trunk allowed vlan a 10"\n')

    def test_question_mark(self):
        self.s.execute("en")
        self.assertEqual(self.s.execute("sh?"), "show")
        self.assertEqual(self.s.pending_input, "sh")
        self.assertEqual(self.s.execute("show vlan ?"),
                         "  brief  VTP all VLAN status in brief\n  <cr>")
        self.assertTrue(self.s.execute("?").startswith("Exec commands:\n"))
        self.s.execute("conf t")
        self.s.execute("int gi0/1")
        self.assertEqual(self.s.execute("switchport mode ?"),
                         "  access  Set trunking mode to ACCESS unconditionally\n"
                         "  trunk   Set trunking mode to TRUNK unconditionally")
        self.assertEqual(self.s.execute("switchport access vlan ?"),
                         "  <1-4094>  VLAN ID of the VLAN when this port is in access mode")
        self.assertEqual(self.s.execute("xyz?"), "% Unrecognized command")

    def test_do_command(self):
        self.s.execute("en")
        self.s.execute("conf t")
        self.assertIn("1    default", self.s.execute("do sh vlan br"))
        self.assertEqual(self.s.execute("do sh vlan brx"),
                         " " * 28 + "^\n% Invalid input detected at '^' marker.\n")
        self.assertEqual(self.s.prompt, "Switch(config)#")

    def test_abbreviations_and_long_names(self):
        self.s.execute("en")
        self.s.execute("conf t")
        self.s.execute("int FastEthernet 0/7")
        self.assertEqual(self.s.ctx_ports, ["Fa0/7"])
        self.s.execute("int g0/2")
        self.assertEqual(self.s.ctx_ports, ["Gi0/2"])
        self.s.execute("int range fa0/1 - 3 , gi0/1 - 2")
        self.assertEqual(self.s.ctx_ports, ["Fa0/1", "Fa0/2", "Fa0/3", "Gi0/1", "Gi0/2"])
        self.assertEqual(self.s.prompt, "Switch(config-if-range)#")
        # comando global desde un submodo: IOS sale del submodo y lo ejecuta
        self.s.execute("vlan 30")
        self.assertEqual(self.s.prompt, "Switch(config-vlan)#")
        self.s.execute("ex")
        self.assertEqual(self.s.prompt, "Switch(config)#")


class BehaviourTest(unittest.TestCase):
    def setUp(self):
        self.s = IOSSession("sw1")
        run(self.s, ["en", "conf t"])

    def test_access_vlan_autocreate_and_vlan_delete(self):
        self.s.execute("int fa0/5")
        self.assertEqual(self.s.execute("switchport access vlan 30"),
                         "% Access VLAN does not exist. Creating vlan 30")
        self.s.execute("exit")
        self.assertIn("30   VLAN0030                         active    Fa0/5", self.s.execute("do sh vlan br"))
        self.assertEqual(self.s.execute("no vlan 1"), "% Default VLAN 1 may not be deleted.")
        self.s.execute("no vlan 30")
        self.assertNotIn("VLAN0030", self.s.execute("do sh vlan br"))
        self.assertIn("Fa0/5                        inactive     30", self.s.execute("do sh int status"))

    def test_vlan1_name_protected(self):
        self.s.execute("vlan 1")
        self.assertEqual(self.s.execute("name X"), "Default VLAN 1 may not have its name changed.")

    def test_shutdown_messages(self):
        self.s.set_link("Fa0/1", True)
        self.s.execute("int fa0/1")
        self.assertEqual(self.s.execute("shutdown"),
                         "%LINK-5-CHANGED: Interface FastEthernet0/1, changed state to administratively down\n"
                         "%LINEPROTO-5-UPDOWN: Line protocol on Interface FastEthernet0/1, changed state to down")
        self.assertEqual(self.s.drain_commands()[-1], ["ip", "link", "set", "dev", "eth1", "down"])
        self.assertIn("Fa0/1                        disabled     1", self.s.execute("do sh int status"))
        self.assertEqual(self.s.execute("no shutdown"),
                         "%LINK-3-UPDOWN: Interface FastEthernet0/1, changed state to up\n"
                         "%LINEPROTO-5-UPDOWN: Line protocol on Interface FastEthernet0/1, changed state to up")
        self.assertEqual(self.s.drain_commands()[-1], ["ip", "link", "set", "dev", "eth1", "up"])

    def test_trunk_allowed_variants_and_native(self):
        self.s.set_link("Gi0/2", True)
        run(self.s, ["vlan 10,20,30", "exit", "int gi0/2", "sw mode trunk", "sw trunk allowed vlan 10,20",
                     "sw tr al vl add 30", "sw tr al vl remove 20", "sw trunk native vlan 30"])
        ifc = self.s.running["interfaces"]["Gi0/2"]
        self.assertEqual(ifc["trunk_allowed"], "10,30")
        self.s.drain_commands()
        self.s.execute("switchport trunk allowed vlan all")
        cmds = [" ".join(c) for c in self.s.drain_commands()]
        self.assertEqual(cmds, ["bridge vlan add dev eth26 vid 1", "bridge vlan add dev eth26 vid 20"])
        self.assertIn(" switchport trunk native vlan 30\n switchport mode trunk\n",
                      self.s.execute("do show run"))
        self.s.execute("switchport trunk allowed vlan none")
        self.assertIn(" switchport trunk allowed vlan none\n", self.s.execute("do show run"))
        self.s.execute("switchport trunk allowed vlan except 1-9")
        self.assertEqual(ifc["trunk_allowed"], "10-4094")

    def test_mac_address_table(self):
        fdb = ("02:00:00:00:10:01 dev eth1 vlan 10 master br0\n"
               "33:33:00:00:00:01 dev eth1 self permanent\n"
               "02:00:00:00:10:03 dev eth3 vlan 20 master br0\n"
               "02:00:00:00:10:03 dev eth25 vlan 20 master br0\n")
        self.s.update_mac_table(fdb)
        out = self.s.execute("do show mac address-table")
        self.assertEqual(out, "\n".join([
            "          Mac Address Table",
            "-------------------------------------------",
            "",
            "Vlan    Mac Address       Type        Ports",
            "----    -----------       --------    -----",
            "",
            "  10    0200.0000.1001    DYNAMIC     Fa0/1",
            "  20    0200.0000.1003    DYNAMIC     Fa0/3",
            "  20    0200.0000.1003    DYNAMIC     Gi0/1",
        ]))
        self.assertNotIn("Fa0/1", self.s.execute("do sh mac address-table vlan 20"))
        self.assertIn("Gi0/1", self.s.execute("do sh mac-address-table interface gi0/1"))

    def test_reload_restores_startup(self):
        run(self.s, ["hostname A", "end", "wr", "conf t", "hostname B", "end"])
        self.assertEqual(self.s.execute("reload"), "")
        self.assertEqual(self.s.prompt, "Proceed with reload? [confirm]")
        self.s.execute("")
        self.assertEqual(self.s.prompt, "A>")

    def test_exit_closes_session(self):
        run(self.s, ["end", "disable"])
        self.assertEqual(self.s.prompt, "Switch>")
        self.s.execute("exit")
        self.assertTrue(self.s.closed)


class ExecutorTest(unittest.TestCase):
    def test_recording_executor(self):
        ex = RecordingExecutor()
        s = IOSSession("sw1", executor=ex, link_aware=False)
        run(s, ["en", "conf t", "int fa0/24", "sw acc vl 10"])
        self.assertEqual(ex.history[-1], ["bridge", "vlan", "add", "dev", "eth24", "vid", "10", "pvid", "untagged"])

    def test_bootstrap(self):
        s = IOSSession("sw1", link_aware=False)
        cmds = s.bootstrap()
        self.assertEqual(cmds, [["ip", "link", "set", "dev", "br0", "type", "bridge", "vlan_filtering", "1"]])


if __name__ == "__main__":
    unittest.main()
