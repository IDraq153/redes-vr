"""Port security sin nftables bridge (puerto bloqueado + MAB) y 'crypto key ... modulus'.
Con salidas SIMULADAS de 'bridge'; no prueba el kernel."""
import unittest

from ios_common import netsvc
from ios_sim import psec_lock as PL
from ios_sim.session import IOSSession

PC, PC2 = "02:00:00:00:10:07", "02:00:00:00:00:99"
M1 = "0200.0000.1007"


def run(s, lines):
    return "\n".join(s.execute(l) for l in lines)


def state(locked=False, up=True, mab=True, fdb=(), dev="eth5"):
    flags = "    learning on flood on locked %s%s" % ("on" if locked else "off",
                                                      (" mab %s" % ("on" if locked else "off")) if mab else "")
    return "\n".join(["##link",
                      "12: %s@if11: <BROADCAST,MULTICAST%s,LOWER_UP> mtu 9500 master br0 state forwarding cost 19"
                      % (dev, ",UP" if up else ""), flags, "##fdb",
                      "aa:aa:aa:aa:aa:aa dev %s master br0 permanent" % dev] + list(fdb))


def locked_entry(mac):
    return "%s dev eth5 vlan 1 locked master br0" % mac


def static_entry(mac):
    return "%s dev eth5 vlan 1 master br0 static" % mac


def lines(cmds):
    return [" ".join(c) for c in cmds]


class LockBackendTest(unittest.TestCase):
    def make(self, violation="shutdown", extra=("switchport port-security mac-address sticky",)):
        s = IOSSession("sw1")
        self.assertEqual(s.psec_detect_apply("lock\n"), "lock")
        s.set_link("Fa0/5", True)
        run(s, ["enable", "configure terminal", "interface fa0/5", "switchport mode access",
                "switchport port-security", "switchport port-security violation " + violation]
            + list(extra) + ["end"])
        s.drain_commands()
        return s

    def poll(self, s, text):
        msg = s.psec_poll_apply(text)
        return msg, lines(s.drain_commands())

    def test_no_nft_commands(self):
        s = IOSSession("sw1")
        s.psec_detect_apply("lock")
        run(s, ["en", "conf t", "int fa0/5", "sw mo acc", "sw port-sec", "shut", "no shut", "end"])
        self.assertFalse([c for c in s.drain_commands() if c[0] == "nft"])
        self.assertEqual(s.psec_poll_argv(), PL.state_argv("br0"))

    def test_cable_mac_is_not_a_violation(self):
        """La MAC propia del veth (aa:c1:ab, Containerlab) no se aprende ni apaga el puerto."""
        s = self.make()
        self.poll(s, state(True, fdb=[locked_entry(PC)]))
        msg, _ = self.poll(s, state(True, fdb=[static_entry(PC), locked_entry("aa:c1:ab:0d:f1:1f")]))
        self.assertNotIn("Fa0/5", s.runtime.err_disabled)
        self.assertNotIn("VIOLATION", msg or "")
        self.poll(s, state(True, fdb=[static_entry(PC), locked_entry(PC2)]))
        self.assertIn("Fa0/5", s.runtime.err_disabled)

    def test_lock_learn_sticky_violation_and_recovery(self):
        s = self.make()
        # transición: bloquea y vacía lo anterior, sin aprenderlo
        msg, c = self.poll(s, state(fdb=["02:00:00:00:00:55 dev eth5 vlan 1 master br0"]))
        self.assertEqual(msg, "")
        self.assertEqual(c, ["bridge fdb del 02:00:00:00:00:55 dev eth5 master vlan 1",
                             "bridge link set dev eth5 learning on locked on mab on"])
        # primera MAC: sticky + entrada estática
        msg, c = self.poll(s, state(True, fdb=[locked_entry(PC)]))
        self.assertIn("bridge fdb replace %s dev eth5 master static vlan 1" % PC, c)
        self.assertIn("sticky " + M1, s.execute("show running-config"))
        self.assertEqual(self.poll(s, state(True, fdb=[static_entry(PC)])), ("", []))     # estable
        # segunda MAC: err-disable
        msg, c = self.poll(s, state(True, fdb=[static_entry(PC), locked_entry(PC2)]))
        self.assertIn("psecure-violation", msg)
        self.assertIn("0200.0000.0099", msg)
        self.assertIn("ip link set dev eth5 down", c)
        self.assertIn("bridge fdb del %s dev eth5 master vlan 1" % PC2, c)
        out = s.execute("show port-security interface fa0/5")
        self.assertIn("Secure-shutdown", out)
        self.assertIn("Security Violation Count   : 1", out)
        self.assertIn("0200.0000.0099:1", out)
        # cable repuesto (sw-vlan.sh lo levanta): se vuelve a bajar
        self.assertIn("ip link set dev eth5 down", self.poll(s, state(True, fdb=[static_entry(PC)]))[1])
        run(s, ["conf t", "int fa0/5", "shutdown", "no shutdown", "end"])
        self.assertIn("ip link set dev eth5 up", lines(s.drain_commands()))
        self.assertIn("Secure-up", s.execute("show port-security interface fa0/5"))

    def test_protect_and_restrict(self):
        for mode, count in (("protect", 0), ("restrict", 2)):
            s = self.make(mode)
            self.poll(s, state(True, fdb=[locked_entry(PC)]))
            for _ in range(2):
                msg, c = self.poll(s, state(True, fdb=[static_entry(PC), locked_entry(PC2)]))
                self.assertIn("bridge fdb del %s dev eth5 master vlan 1" % PC2, c)
                self.assertNotIn("ip link set dev eth5 down", c)
            self.assertIn("Security Violation Count   : %d" % count,
                          s.execute("show port-security interface fa0/5"))

    def test_dynamic_without_sticky_and_disable_unlocks(self):
        s = self.make(extra=())
        self.poll(s, state(True, fdb=[locked_entry(PC)]))
        self.assertIn("SecureDynamic", s.execute("show port-security address"))
        run(s, ["conf t", "int fa0/5", "no switchport port-security", "end"])
        msg, c = self.poll(s, state(True, fdb=[static_entry(PC)]))
        self.assertEqual(c, ["bridge link set dev eth5 learning on locked off mab off",
                             "bridge fdb del %s dev eth5 master vlan 1" % PC])
        self.assertIsNone(s.psec_poll_argv())

    def test_without_mab_locks_only_when_full(self):
        s = self.make(extra=("switchport port-security maximum 2",))
        self.assertEqual(self.poll(s, state(mab=False))[1], [])
        dyn = "%s dev eth5 vlan 1 master br0"
        c = self.poll(s, state(mab=False, fdb=[dyn % PC, dyn % PC2]))[1]
        self.assertEqual(c[-1], "bridge link set dev eth5 learning off locked on")

    def test_show_refresh_and_mac_table(self):
        s = self.make()
        keys = [k for k, _ in s.refresh_plan("show port-security")]
        self.assertIn("psec", keys)
        self.assertEqual(s.backend.parse_fdb(locked_entry(PC)), [])
        s.apply_refresh("psec", state(True, fdb=[locked_entry(PC)]))
        self.assertIn(M1, s.execute("show port-security address") + s.execute("enable"))

    def test_kernel_check_backend_text(self):
        import kernel_check
        self.assertEqual(kernel_check.psec_backend(lambda argv: "lock"), "lock")
        self.assertIn("MAB", kernel_check.PSEC_TEXT["lock"])

    def test_detect(self):
        self.assertEqual(PL.parse_detect("nft\n"), "nft")
        self.assertIsNone(PL.parse_detect(""))


class ModulusTest(unittest.TestCase):
    def test_probar_dc_sequence_opens_only_ssh(self):
        s = IOSSession("mls1")
        out = run(s, ["enable", "configure terminal", "hostname MLS1", "ip domain-name lab.local",
                      "username admin secret cisco123", "enable secret class",
                      "crypto key generate rsa modulus 1024", "line vty 0 4", "login local",
                      "transport input ssh", "end"])
        self.assertNotIn("% Invalid", out)
        self.assertIn("Generating 1024 bit RSA keys", out)
        r = s.running
        self.assertEqual(netsvc.vty_ports(r, r.get("rsa_bits") or r.get("ssh_bits")), [22])

    def test_general_keys(self):
        s = IOSSession("sw1")
        run(s, ["en", "conf t", "hostname S", "ip domain-name a.b"])
        self.assertIn("768 bit", s.execute("crypto key generate rsa general-keys modulus 768"))
        self.assertEqual(s.running["ssh_bits"], 768)


if __name__ == "__main__":
    unittest.main()
