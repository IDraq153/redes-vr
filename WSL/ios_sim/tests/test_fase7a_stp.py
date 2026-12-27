"""Hito 7a: STP básico sobre el bridge Linux y show interfaces switchport.

Ejecutar desde la carpeta que contiene ios_sim/:
    python3 -m unittest discover -s ios_sim/tests -t .
Fixtures: tests/fixtures/sysfs_br0_*.txt = salida de
    backend.stp_read_command()  (equivale a grep -r . /sys/class/net/br0/{bridge,brif})
"""
import os
import unittest

from ios_sim import IOSSession, LinuxBridgeBackend

FIX = os.path.join(os.path.dirname(__file__), "fixtures")


def fixture(name):
    with open(os.path.join(FIX, name), encoding="utf-8") as fh:
        return fh.read()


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


EXPECTED_DEFAULT_STP = "\n".join([
    "VLAN0001",
    "  Spanning tree enabled protocol ieee",
    "  Root ID    Priority    32769",
    "             Address     0001.4209.6b00",
    "             This bridge is the root",
    "             Hello Time  2 sec  Max Age 20 sec  Forward Delay 15 sec",
    "",
    "  Bridge ID  Priority    32769  (priority 32768 sys-id-ext 1)",
    "             Address     0001.4209.6b00",
    "             Hello Time  2 sec  Max Age 20 sec  Forward Delay 15 sec",
    "             Aging Time  20",
    "",
    "Interface        Role Sts Cost      Prio.Nbr Type",
    "---------------- ---- --- --------- -------- --------------------------------",
    "Fa0/1            Desg FWD 19        128.1    P2p",
    "Gi0/1            Desg FWD 4         128.25   P2p"])

EXPECTED_NONROOT = "\n".join([
    "VLAN0001",
    "  Spanning tree enabled protocol ieee",
    "  Root ID    Priority    4097",
    "             Address     0200.00aa.0001",
    "             Cost        19",
    "             Port        1(FastEthernet0/1)",
    "             Hello Time  2 sec  Max Age 20 sec  Forward Delay 15 sec",
    "",
    "  Bridge ID  Priority    32769  (priority 32768 sys-id-ext 1)",
    "             Address     0200.00aa.0002",
    "             Hello Time  2 sec  Max Age 20 sec  Forward Delay 15 sec",
    "             Aging Time  20",
    "",
    "Interface        Role Sts Cost      Prio.Nbr Type",
    "---------------- ---- --- --------- -------- --------------------------------",
    "Fa0/1            Root FWD 19        128.1    P2p",
    "Fa0/2            Altn BLK 19        128.2    P2p",
    "Fa0/3            Desg FWD 19        128.3    P2p Edge"])


class StpDefaultTest(unittest.TestCase):
    def test_new_switch_keeps_linux_bridge_unchanged(self):
        s = IOSSession("sw1", link_aware=False)
        self.assertEqual(s.bootstrap(),
                         [["ip", "link", "set", "dev", "br0", "type", "bridge", "vlan_filtering", "1"]])
        self.assertEqual(s.execute("show spanning-tree"), "No spanning tree instance exists.")

    def test_show_spanning_tree_simulated(self):
        s = IOSSession("sw2")
        s.set_link("Fa0/1", True)
        s.set_link("Gi0/1", True)
        self.assertEqual(s.execute("show spanning-tree"), EXPECTED_DEFAULT_STP)
        self.assertEqual(s.execute("sh spanning-tree vlan 1"), EXPECTED_DEFAULT_STP)
        self.assertEqual(s.execute("show spanning-tree vlan 30"),
                         "Spanning tree instance(s) for vlan 30 does not exist.")
        self.assertIn("spanning-tree mode pvst\nspanning-tree extend system-id\n!", run(s, ["en", "sh run"]))


class StpConfigTest(unittest.TestCase):
    def setUp(self):
        self.s = IOSSession("sw2")
        for p in ("Fa0/1", "Gi0/1"):
            self.s.set_link(p, True)
        run(self.s, ["enable", "configure terminal", "vlan 10", "vlan 20", "exit"])
        self.s.drain_commands()

    def test_rapid_pvst_and_priorities(self):
        t = run(self.s, ["spanning-tree mode rapid-pvst"])
        self.assertEqual(t, "SW(config)#spanning-tree mode rapid-pvst".replace("SW", "Switch"))
        self.assertEqual(cmds(self.s), [       # STP ya encendido de fábrica: solo cambia la línea global
            "ip link set dev br0 type bridge stp_state 1 priority 32768 forward_delay 400 max_age 600"])
        self.assertIn("% Bridge Priority must be in increments of 4096.",
                      self.s.execute("spanning-tree vlan 10 priority 100"))
        self.s.execute("spanning-tree vlan 1,10 priority 4096")
        self.assertEqual(cmds(self.s), [
            "ip link set dev br0 type bridge stp_state 1 priority 4096 forward_delay 400 max_age 600"])
        self.s.execute("spanning-tree vlan 20 root secondary")
        self.assertEqual(cmds(self.s), [])                              # Linux sigue con la menor
        run_cfg = self.s.execute("do show running-config")
        self.assertIn("spanning-tree mode rapid-pvst\nspanning-tree extend system-id\n"
                      "spanning-tree vlan 1,10 priority 4096\nspanning-tree vlan 20 priority 28672\n!", run_cfg)
        out = self.s.execute("do show spanning-tree vlan 1")
        self.assertIn("  Spanning tree enabled protocol rstp", out)
        self.assertIn("  Bridge ID  Priority    4097  (priority 4096 sys-id-ext 1)", out)
        run(self.s, ["int gi0/1", "switchport mode trunk", "exit"])        # VLAN 10 con un puerto activo
        self.assertIn("  Bridge ID  Priority    4106  (priority 4096 sys-id-ext 10)",
                      self.s.execute("do show spanning-tree vlan 10"))
        self.assertIn("  Bridge ID  Priority    28692  (priority 28672 sys-id-ext 20)",
                      self.s.execute("do show spanning-tree vlan 20"))
        self.s.execute("no spanning-tree vlan 1,10 priority")
        self.s.execute("spanning-tree vlan 20 root primary")
        self.assertIn("spanning-tree vlan 20 priority 24576", self.s.execute("do show run"))
        self.s.execute("no spanning-tree vlan 20 root")
        self.s.execute("spanning-tree mode pvst")          # explícito = temporizadores reales
        self.assertEqual(cmds(self.s)[-1], "ip link set dev br0 type bridge stp_state 1 priority 32768 "
                                           "forward_delay 1500 max_age 2000")

    def test_portfast_and_bpduguard(self):
        t = run(self.s, ["interface fa0/1", "switchport mode access", "spanning-tree portfast"])
        self.assertIn("%Warning: portfast should only be enabled on ports connected to a single\n", t)
        self.assertIn("%Portfast has been configured on FastEthernet0/1 but will only\n"
                      " have effect when the interface is in a non-trunking mode.", t)
        self.assertEqual(cmds(self.s), [])                              # portfast: el kernel no cambia
        self.s.execute("spanning-tree bpduguard enable")                # STP ya activo de fábrica
        self.assertEqual(cmds(self.s), ["bridge link set dev eth1 cost 19 guard on"])
        self.assertIn("Fa0/1            Desg FWD 19        128.1    P2p Edge", self.s.execute("do sh spanning-tree"))
        self.assertIn("interface FastEthernet0/1\n switchport mode access\n spanning-tree portfast\n"
                      " spanning-tree bpduguard enable\n!", self.s.execute("do show run"))
        self.s.execute("spanning-tree bpduguard disable")
        self.assertEqual(cmds(self.s), ["bridge link set dev eth1 cost 19 guard off"])

    def test_range_and_trunk_is_not_edge(self):
        run(self.s, ["interface range gi0/1 - 2", "switchport mode trunk", "spanning-tree portfast"])
        self.assertIn("Gi0/1            Desg FWD 4         128.25   P2p\n", self.s.execute("do show spanning-tree") + "\n")


class StpSysfsTest(unittest.TestCase):
    def test_non_root_from_fixture(self):
        s = IOSSession("sw2")
        for p in ("Fa0/1", "Fa0/2", "Fa0/3"):
            s.set_link(p, True)
        run(s, ["en", "conf t", "int fa0/3", "sw mo acc", "spanning-tree portfast", "end"])
        self.assertEqual(s.update_stp(fixture("sysfs_br0_noraiz.txt")), "")
        self.assertEqual(s.execute("show spanning-tree"), EXPECTED_NONROOT)

    def test_bpduguard_err_disable_from_fixture(self):
        s = IOSSession("sw2")
        for p in ("Fa0/1", "Fa0/3"):
            s.set_link(p, True)
        run(s, ["en", "conf t", "int fa0/3", "sw mo acc", "spanning-tree bpduguard enable", "end"])
        s.drain_commands()
        msg = s.update_stp(fixture("sysfs_br0_raiz_bpduguard.txt"))
        self.assertEqual(msg, "\n".join([
            "%SPANTREE-2-BLOCK_BPDUGUARD: Received BPDU on port FastEthernet0/3 with BPDU Guard enabled. "
            "Disabling port.",
            "%PM-4-ERR_DISABLE: bpduguard error detected on Fa0/3, putting Fa0/3 in err-disable state"]))
        self.assertEqual(cmds(s), ["ip link set dev eth3 down"])
        self.assertIn("This bridge is the root", s.execute("show spanning-tree"))
        self.assertIn("Fa0/3                        err-disabled 1", s.execute("show interfaces status"))
        self.assertNotIn("Fa0/3   ", s.execute("show spanning-tree"))
        run(s, ["conf t", "int fa0/3", "shutdown", "no shutdown", "end"])
        self.assertIn("Fa0/3                        connected    1", s.execute("show interfaces status"))

    def test_read_command(self):
        argv = LinuxBridgeBackend().stp_read_command()
        self.assertEqual(argv[-2:], ["/sys/class/net/br0/bridge/*", "/sys/class/net/br0/brif/*/*"])


class StpBackendOptionsTest(unittest.TestCase):
    def test_stp_on_bootstrap(self):
        s = IOSSession("sw1", backend=LinuxBridgeBackend(stp="on"), link_aware=False)
        boot = [" ".join(c) for c in s.bootstrap()]
        self.assertEqual(boot[1], "ip link set dev br0 type bridge stp_state 1 priority 32768 "
                                  "forward_delay 400 max_age 600")
        self.assertIn("bridge link set dev eth24 cost 19", boot)
        self.assertIn("bridge link set dev eth26 cost 4", boot)

    def test_mstpd(self):
        s = IOSSession("sw2", backend=LinuxBridgeBackend(stp_impl="mstpd"))
        s.set_link("Fa0/1", True)
        run(s, ["en", "conf t", "spanning-tree mode rapid-pvst", "spanning-tree vlan 1 priority 8192",
                "int fa0/1", "sw mo acc", "spanning-tree portfast"])
        self.assertEqual(cmds(s), [
            "ip link set dev br0 type bridge stp_state 1", "mstpctl addbridge br0",
            "mstpctl setforcevers br0 rstp", "mstpctl settreeprio br0 0 8",
            "mstpctl setportpathcost br0 eth1 19", "mstpctl setportadminedge br0 eth1 no",
            "mstpctl setportautoedge br0 eth1 no", "mstpctl setbpduguard br0 eth1 no",
            "mstpctl setforcevers br0 rstp", "mstpctl settreeprio br0 0 2",
            "mstpctl setportpathcost br0 eth1 19", "mstpctl setportadminedge br0 eth1 yes",
            "mstpctl setportautoedge br0 eth1 no", "mstpctl setbpduguard br0 eth1 no"])

    def test_bad_options(self):
        with self.assertRaises(ValueError):
            LinuxBridgeBackend(stp="yes")


class SwitchportTest(unittest.TestCase):
    def test_show_interfaces_switchport(self):
        s = IOSSession("sw2")
        s.set_link("Fa0/1", True)
        s.set_link("Gi0/1", True)
        run(s, ["en", "conf t", "vlan 10", "name VENTAS", "int fa0/1", "sw mo acc", "sw acc vl 10",
                "int fa0/2", "sw acc vl 30", "no vlan 30", "int gi0/1", "sw mo tr", "sw tr all vl 1,10", "end"])
        out = s.execute("show interfaces fa0/1 switchport")
        self.assertEqual(out.splitlines()[:9], [
            "Name: Fa0/1", "Switchport: Enabled", "Administrative Mode: static access",
            "Operational Mode: static access", "Administrative Trunking Encapsulation: dot1q",
            "Operational Trunking Encapsulation: native", "Negotiation of Trunking: Off",
            "Access Mode VLAN: 10 (VENTAS)", "Trunking Native Mode VLAN: 1 (default)"])
        self.assertTrue(out.endswith("Appliance trust: none"))
        fa2 = s.execute("show interfaces fa0/2 switchport")
        self.assertIn("Administrative Mode: dynamic auto\nOperational Mode: down\n", fa2)
        self.assertIn("Negotiation of Trunking: On", fa2)
        self.assertIn("Access Mode VLAN: 30 (Inactive)", fa2)
        gi = s.execute("show interfaces gi0/1 switchport")
        self.assertIn("Operational Mode: trunk\nAdministrative Trunking Encapsulation: dot1q\n"
                      "Operational Trunking Encapsulation: dot1q", gi)
        self.assertIn("Trunking VLANs Enabled: 1,10", gi)
        allp = s.execute("show interfaces switchport")
        self.assertEqual(allp.count("Name: "), 26)
        self.assertIn("Appliance trust: none\n\nName: Fa0/2", allp)
        self.assertIn("switchport", s.execute("show interfaces fa0/1 ?"))


if __name__ == "__main__":
    unittest.main()
