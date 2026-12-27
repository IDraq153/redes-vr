"""STP de fábrica y EtherChannel."""
import os
import tempfile
import unittest

from ios_sim import IOSSession, LinuxBridgeBackend
from ios_sim import etherchannel as EC


def run(s, *lines):
    out = ""
    for line in lines:
        out = s.execute(line)
    return out


def l3_file(d, node):
    with open(os.path.join(d, node + ".l3")) as fh:
        return fh.read().split("\n")[1:-1]


class StpDefaultOnTest(unittest.TestCase):
    def test_default_pvst_explicit_and_off(self):
        with tempfile.TemporaryDirectory() as d:
            s = IOSSession("sw2", store=d)
            self.assertEqual(l3_file(d, "sw2"), ["stp 32768 400 600"])
            run(s, "en", "conf t", "spanning-tree mode pvst")
            self.assertEqual(l3_file(d, "sw2"), ["stp 32768 1500 2000"])
            run(s, "no spanning-tree mode")
            self.assertEqual(l3_file(d, "sw2"), ["stp 32768 400 600"])
            run(s, "vlan 10", "exit", "no spanning-tree vlan 1")
            self.assertEqual(l3_file(d, "sw2"), ["stp 32768 400 600"])        # queda la VLAN 10
            s.drain_commands()
            run(s, "no spanning-tree vlan 10")
            self.assertEqual(l3_file(d, "sw2"), ["stp off"])
            self.assertIn(["ip", "link", "set", "dev", "br0", "type", "bridge", "stp_state", "0"],
                          s.drain_commands())
            self.assertIn("no spanning-tree vlan 1,10", run(s, "do show run"))
            run(s, "spanning-tree vlan 1")
            self.assertEqual(l3_file(d, "sw2"), ["stp 32768 400 600"])


def lab(model="sw1", **kw):
    s = IOSSession(model, **kw)
    for p in ("Fa0/23", "Fa0/24"):
        s.set_link(p, True)
    run(s, "en", "conf t", "int range fa0/23 - 24")
    return s


def status(partner="02:00:00:00:00:99", actor=61, part=61):
    lines = ["po1 bond 1", "po1 ad_aggregator 1", "po1 ad_partner_mac " + partner]
    for dev in ("eth23", "eth24"):
        lines += ["%s master po1" % dev, "%s mii_status up" % dev, "%s ad_aggregator_id 1" % dev,
                  "%s ad_actor_oper_port_state %d" % (dev, actor), "%s ad_partner_oper_port_state %d" % (dev, part)]
    return "\n".join(lines)


SUMMARY_HEAD = "Group  Port-channel  Protocol    Ports"


class EtherChannelTest(unittest.TestCase):
    def test_lacp_summary_and_run(self):
        s = lab()
        self.assertEqual(run(s, "channel-group 1 mode active"), "Creating a port-channel interface Port-channel 1")
        run(s, "exit", "interface port-channel 1", "switchport mode trunk", "end")
        for p in ("Fa0/23", "Fa0/24"):
            self.assertEqual(s.running["interfaces"][p]["mode"], "trunk")        # propagado
        out = s.execute("show etherchannel summary")
        self.assertEqual(out[out.index(SUMMARY_HEAD):].split("\n")[2],
                         "1      Po1(SU)           LACP    Fa0/23(P) Fa0/24(P)")
        cfg = s.execute("show run")
        self.assertIn("interface Port-channel1\n switchport mode trunk\n!", cfg)
        self.assertIn("interface FastEthernet0/23\n switchport mode trunk\n channel-group 1 mode active\n!", cfg)
        trunk = s.execute("show interfaces trunk")
        self.assertIn("Po1 ", trunk)
        self.assertNotIn("Fa0/23", trunk)
        self.assertIn("Po1 ", s.execute("show spanning-tree"))
        self.assertIn("Port-channel1 is up, line protocol is up (connected)",
                      s.execute("show interfaces port-channel 1"))
        self.assertIn("  Members in this channel: Fa0/23 Fa0/24", s.execute("sh int po1"))

    def test_status_from_kernel(self):
        s = lab()
        run(s, "channel-group 1 mode active", "end")
        self.assertIn("ec", [k for k, _ in s.refresh_plan("show etherchannel summary")])
        s.apply_refresh("ec", status(partner="00:00:00:00:00:00", part=0))     # sin socio LACP
        out = s.execute("show etherchannel summary")
        self.assertIn("Po1(SD)", out)
        self.assertIn("Fa0/23(I) Fa0/24(I)", out)
        s.apply_refresh("ec", status())
        self.assertIn("Fa0/23(P) Fa0/24(P)", s.execute("show etherchannel summary"))
        s.set_link("Fa0/24", False)
        self.assertIn("Fa0/23(P) Fa0/24(D)", s.execute("show etherchannel summary"))

    def test_suspended_and_protocol_mismatch(self):
        s = lab()
        run(s, "channel-group 1 mode on", "int fa0/24", "switchport access vlan 10")
        out = run(s, "do show etherchannel summary")
        self.assertIn("Fa0/23(P) Fa0/24(s)", out)
        self.assertEqual(EC.bond_lines(s.running), ["bond 1 balance-xor 1 eth23"])
        run(s, "int fa0/1")
        self.assertIn("different protocol", run(s, "channel-group 1 mode active"))
        self.assertIsNone(s.running["interfaces"]["Fa0/1"]["channel_group"])

    def test_export_persistence_and_removal(self):
        with tempfile.TemporaryDirectory() as d:
            s = lab("mls1", store=d)
            run(s, "switchport trunk encapsulation dot1q", "switchport mode trunk",
                "channel-group 2 mode passive")
            self.assertIn("bond 2 802.3ad 0 eth23 eth24", l3_file(d, "mls1"))
            with open(os.path.join(d, "mls1.vlan")) as fh:
                vlan = fh.read()
            self.assertIn("eth23 -\n", vlan)
            self.assertIn("po2 1:u\n", vlan)
            self.assertIn(["sh", "/sw-vlan.sh", "l3", "mls1"], s.drain_commands())
            again = IOSSession("mls1", store=d)
            self.assertEqual(again.running["interfaces"]["Po2"]["mode"], "trunk")
            run(s, "exit", "no interface port-channel 2")
            self.assertNotIn("bond", " ".join(l3_file(d, "mls1")))
            self.assertIsNone(s.running["interfaces"]["Fa0/23"]["channel_group"])

    def test_stp_cost(self):
        self.assertEqual(LinuxBridgeBackend().stp_port_model(lab().running, "Fa0/1")["cost"], 19)


if __name__ == "__main__":
    unittest.main()
