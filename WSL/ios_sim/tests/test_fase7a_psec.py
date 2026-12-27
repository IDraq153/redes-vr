"""Hito 7a: port security (CCNA 2) en modo simulado + backend nftables (argv) y lectura
de su estado (fixture tests/fixtures/nft_psec.txt = `nft list table bridge redesvr_ps`).
"""
import os
import tempfile
import unittest

from ios_sim import IOSSession, LinuxBridgeBackend

FIX = os.path.join(os.path.dirname(__file__), "fixtures")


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


def fdb(*entries):
    """fdb(('02:00:00:00:10:01', 'eth1', 1), ...) -> salida de `bridge fdb show br br0`."""
    return "\n".join("%s dev %s vlan %d master br0" % e for e in entries)


SCRIPT = ["enable", "configure terminal", "interface fa0/1", "switchport mode access",
          "switchport port-security", "switchport port-security maximum 2",
          "switchport port-security mac-address sticky", "switchport port-security violation restrict", "end"]


class PortSecurityConfigTest(unittest.TestCase):
    def setUp(self):
        self.s = IOSSession("sw2")
        self.s.set_link("Fa0/1", True)

    def test_dynamic_port_rejected(self):
        t = run(self.s, ["en", "conf t", "int fa0/1", "switchport port-security"])
        self.assertTrue(t.endswith("Command rejected: FastEthernet0/1 is a dynamic port."))
        self.assertFalse(self.s.running["interfaces"]["Fa0/1"]["port_security"]["enabled"])

    def test_ccna_session_running_config_and_show(self):
        t = run(self.s, SCRIPT)
        self.assertNotIn("rejected", t)
        self.assertIn("interface FastEthernet0/1\n switchport mode access\n switchport port-security\n"
                      " switchport port-security maximum 2\n switchport port-security mac-address sticky\n"
                      " switchport port-security violation restrict\n!", self.s.execute("show running-config"))
        self.assertEqual(self.s.execute("show port-security"), "\n".join([
            "Secure Port MaxSecureAddr CurrentAddr SecurityViolation Security Action",
            "               (Count)       (Count)        (Count)",
            "--------------------------------------------------------------------",
            "        Fa0/1        2          0                 0         Restrict",
            "----------------------------------------------------------------------",
            "Total Addresses in System (excluding one mac per port)     : 0",
            "Max Addresses limit in System (excluding one mac per port) : 1024"]))
        self.assertIn("Port Status                : Secure-up\nViolation Mode             : Restrict",
                      self.s.execute("show port-security interface fa0/1"))

    def test_nft_commands(self):
        run(self.s, ["en", "conf t", "int fa0/1", "sw mo acc"])
        self.s.drain_commands()
        self.s.execute("switchport port-security")
        c = cmds(self.s)
        self.assertEqual(c[:5], [
            "nft add table bridge redesvr_ps",
            "nft add map bridge redesvr_ps ports { type ifname : verdict ; }",
            "nft add chain bridge redesvr_ps pre { type filter hook prerouting priority -200 ; policy accept ; }",
            "nft flush chain bridge redesvr_ps pre",
            "nft add rule bridge redesvr_ps pre iifname vmap @ports"])
        self.assertEqual(c[5:], [
            "nft add chain bridge redesvr_ps ps_eth1",
            "nft flush chain bridge redesvr_ps ps_eth1",
            "nft delete set bridge redesvr_ps ps_eth1",
            "nft add set bridge redesvr_ps ps_eth1 { type ether_addr ; size 1 ; flags dynamic ; }",
            "nft add rule bridge redesvr_ps ps_eth1 ether saddr @ps_eth1 return",
            "nft add rule bridge redesvr_ps ps_eth1 add @ps_eth1 { ether saddr } return",
            "nft add rule bridge redesvr_ps ps_eth1 counter drop",
            'nft add element bridge redesvr_ps ports { "eth1" : jump ps_eth1 }'])
        self.s.execute("switchport port-security mac-address 0002.0000.0001")
        self.assertIn("nft add element bridge redesvr_ps ps_eth1 { 00:02:00:00:00:01 }", cmds(self.s))
        self.s.execute("no switchport port-security")
        self.assertEqual(cmds(self.s), [
            'nft delete element bridge redesvr_ps ports { "eth1" : jump ps_eth1 }',
            "nft flush chain bridge redesvr_ps ps_eth1",
            "nft delete chain bridge redesvr_ps ps_eth1",
            "nft delete set bridge redesvr_ps ps_eth1"])

    def test_static_mac_limits_and_errors(self):
        run(self.s, ["en", "conf t", "int fa0/1", "sw mo acc", "sw port-sec"])
        self.assertEqual(self.s.execute("switchport port-security mac-address 0002.0000.0001"), "")
        self.assertEqual(self.s.execute("switchport port-security mac-address 0002.0000.0002"),
                         "Total secure mac-addresses on interface FastEthernet0/1 has reached maximum limit.")
        self.assertIn("multicast", self.s.execute("switchport port-security mac-address 0100.5e00.0001"))
        self.assertEqual(self.s.execute("switchport port-security maximum 2"), "")
        self.s.execute("switchport port-security mac-address 0002.0000.0002")
        self.assertEqual(self.s.execute("switchport port-security maximum 1"),
                         "Maximum is less than number of currently secured mac-addresses.")
        self.assertIn("% Invalid input", self.s.execute("switchport port-security maximum 133"))
        self.assertIn(" switchport port-security mac-address 0002.0000.0001\n"
                      " switchport port-security mac-address 0002.0000.0002", self.s.execute("do sh run"))
        self.s.execute("no switchport port-security mac-address 0002.0000.0002")
        self.assertNotIn("0002.0000.0002", self.s.execute("do sh run"))
        out = self.s.execute("do show port-security address")
        self.assertIn("   1    0002.0000.0001    SecureConfigured              Fa0/1           -", out)

    def test_range(self):
        t = run(self.s, ["en", "conf t", "interface range fa0/2 - 3", "switchport mode access",
                         "switchport port-security", "switchport port-security violation protect", "end"])
        self.assertNotIn("rejected", t)
        out = self.s.execute("show port-security")
        self.assertIn("        Fa0/2        1          0                 0          Protect", out)
        self.assertIn("        Fa0/3        1          0                 0          Protect", out)


class PortSecurityViolationTest(unittest.TestCase):
    def setUp(self):
        self.s = IOSSession("sw2")
        self.s.set_link("Fa0/1", True)
        run(self.s, ["en", "conf t", "int fa0/1", "sw mo acc", "sw port-sec", "end"])
        self.s.drain_commands()

    def test_shutdown_mode_err_disable_and_recovery(self):
        self.assertEqual(self.s.update_mac_table(fdb(("02:00:00:00:10:01", "eth1", 1))), "")
        msg = self.s.update_mac_table(fdb(("02:00:00:00:10:01", "eth1", 1), ("02:00:00:00:10:02", "eth1", 1)))
        self.assertEqual(msg, "\n".join([
            "%PM-4-ERR_DISABLE: psecure-violation error detected on Fa0/1, putting Fa0/1 in err-disable state",
            "%PORT_SECURITY-2-PSECURE_VIOLATION: Security violation occurred, caused by MAC address "
            "0200.0000.1002 on port FastEthernet0/1.",
            "%LINEPROTO-5-UPDOWN: Line protocol on Interface FastEthernet0/1, changed state to down",
            "%LINK-3-UPDOWN: Interface FastEthernet0/1, changed state to down"]))
        self.assertEqual(cmds(self.s), ["ip link set dev eth1 down"])
        self.assertIn("Fa0/1                        err-disabled 1", self.s.execute("show interfaces status"))
        self.assertIn("FastEthernet0/1 is down, line protocol is down (err-disabled)",
                      self.s.execute("show interfaces fa0/1"))
        info = self.s.execute("show port-security interface fa0/1")
        self.assertIn("Port Status                : Secure-shutdown", info)
        self.assertIn("Last Source Address:Vlan   : 0200.0000.1002:1", info)
        self.assertIn("Security Violation Count   : 1", info)
        self.assertEqual(self.s.set_link("Fa0/1", False), "")         # sin mensajes en err-disable
        self.assertEqual(self.s.set_link("Fa0/1", True), "")
        self.assertEqual(cmds(self.s)[-1], "ip link set dev eth1 down")  # sigue abajo al reconectar
        t = run(self.s, ["conf t", "int fa0/1", "shutdown", "no shutdown"])
        self.assertIn("%LINK-5-CHANGED: Interface FastEthernet0/1, changed state to administratively down\n"
                      "Switch(config-if)#no shutdown\n%LINK-3-UPDOWN: Interface FastEthernet0/1, changed state to up",
                      t)
        c = cmds(self.s)
        self.assertIn("nft flush chain bridge redesvr_ps ps_eth1", c)    # se vacían las dinámicas
        self.assertEqual(c[-1], "ip link set dev eth1 up")
        self.assertIn("Port Status                : Secure-up", self.s.execute("do sh port-security int fa0/1"))

    def test_restrict_and_protect_count(self):
        run(self.s, ["conf t", "int fa0/1", "sw port-sec viol restrict", "end"])
        table = fdb(("02:00:00:00:10:01", "eth1", 1), ("02:00:00:00:10:02", "eth1", 1))
        self.assertEqual(self.s.update_mac_table(table), "")
        self.assertIn("Security Violation Count   : 1", self.s.execute("sh port-security int fa0/1"))
        self.assertNotIn("err-disabled", self.s.execute("show interfaces status"))
        run(self.s, ["conf t", "int fa0/1", "sw port-sec viol protect", "end"])
        self.s.update_mac_table(table)
        self.assertIn("Security Violation Count   : 1", self.s.execute("sh port-security int fa0/1"))

    def test_sticky_goes_to_running_and_startup(self):
        with tempfile.TemporaryDirectory() as d:
            s = IOSSession("sw2", store=d)
            s.set_link("Fa0/1", True)
            run(s, ["en", "conf t", "int fa0/1", "sw mo acc", "sw port-sec", "sw port-sec max 2", "end"])
            s.update_mac_table(fdb(("02:00:00:00:10:01", "eth1", 1)))          # dinámica
            run(s, ["conf t", "int fa0/1", "switchport port-security mac-address sticky", "end"])
            s.update_mac_table(fdb(("02:00:00:00:10:01", "eth1", 1), ("02:00:00:00:10:02", "eth1", 1)))
            self.assertIn(" switchport port-security mac-address sticky\n"
                          " switchport port-security mac-address sticky 0200.0000.1001\n"
                          " switchport port-security mac-address sticky 0200.0000.1002\n",
                          s.execute("show running-config"))
            self.assertIn("nft add element bridge redesvr_ps ps_eth1 { 02:00:00:00:10:01, 02:00:00:00:10:02 }",
                          cmds(s))
            s.execute("write memory")
            s2 = IOSSession("sw2", store=d)
            self.assertEqual(s2.startup["interfaces"]["Fa0/1"]["port_security"]["sticky_macs"],
                             [[1, "0200.0000.1001"], [1, "0200.0000.1002"]])
            boot = [" ".join(c) for c in s2.bootstrap()]
            self.assertIn("nft delete table bridge redesvr_ps", boot)
            self.assertIn("nft add element bridge redesvr_ps ps_eth1 { 02:00:00:00:10:01, 02:00:00:00:10:02 }",
                          boot)
            run(s2, ["en", "conf t", "int fa0/1", "no switchport port-security mac-address sticky", "end"])
            self.assertNotIn("sticky", s2.execute("show running-config"))
            self.assertIn("SecureDynamic", s2.execute("show port-security address"))


class PortSecurityNftStatusTest(unittest.TestCase):
    def test_parse_fixture(self):
        with open(os.path.join(FIX, "nft_psec.txt"), encoding="utf-8") as fh:
            text = fh.read()
        st = LinuxBridgeBackend.parse_psec_status(text)
        self.assertEqual(st["Fa0/1"], {"macs": ["0200.0000.1001"], "drops": 7})
        self.assertEqual(st["Fa0/2"]["macs"], ["0200.0000.1002", "0200.0000.1012", "0200.0000.1022"])
        s = IOSSession("sw2")
        s.set_link("Fa0/1", True)
        s.set_link("Fa0/2", True)
        run(s, ["en", "conf t", "int fa0/1", "sw mo acc", "sw port-sec", "int fa0/2", "sw mo acc", "sw port-sec",
                "sw port-sec max 3", "sw port-sec mac-address sticky", "end"])
        s.drain_commands()
        msg = s.update_port_security(text)
        self.assertIn("%PM-4-ERR_DISABLE: psecure-violation error detected on Fa0/1", msg)
        self.assertIn("caused by MAC address 0000.0000.0000", msg)    # nftables no dice qué MAC fue
        self.assertIn(" switchport port-security mac-address sticky 0200.0000.1022", s.execute("show run"))
        self.assertEqual(s.update_port_security(text), "")            # mismo contador: sin cambios
        self.assertEqual(LinuxBridgeBackend().psec_status_command(), ["nft", "list", "table", "bridge", "redesvr_ps"])


if __name__ == "__main__":
    unittest.main()
