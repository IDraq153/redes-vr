"""OSPF / HSRP: comandos, running-config, guion del contenedor y formatos (sin kernel)."""
import os
import subprocess
import tempfile
import unittest

from ios_common import l3proto as P, l3show as V
from ios_router.session import IOSRouterSession
from ios_sim.session import IOSSession


def run(s, lines):
    return [s.execute(x) for x in lines]


def router():
    s = IOSRouterSession("r1")
    run(s, ["en", "conf t", "int g0/0", "ip address 10.0.12.1 255.255.255.252", "no shut",
            "int g0/1", "ip address 192.168.1.2 255.255.255.0", "no shut", "exit"])
    s.drain_commands()
    return s


class OspfTest(unittest.TestCase):
    def test_wildcard_and_explicit_area(self):
        s = router()
        run(s, ["router ospf 1", "network 10.0.12.1 0.0.0.0 area 0", "int g0/1", "ip ospf 1 area 2",
                "ip ospf network point-to-point", "end"])
        script = s.proto_script()
        self.assertIn("interface eth1|ip ospf area 0\n", script)     # /32 en un enlace /30, como IOS
        self.assertIn("interface eth2|ip ospf area 2\n", script)
        self.assertIn("interface eth2|ip ospf network point-to-point\n", script)
        self.assertIn("router ospf|ospf router-id 192.168.1.2\n", script)
        self.assertIn(" ip ospf 1 area 2", s.execute("show run"))

    def test_cost_reference_timers_passive(self):
        s = router()
        run(s, ["router ospf 1", "network 0.0.0.0 255.255.255.255 area 0", "auto-cost reference-bandwidth 10000",
                "passive-interface default", "no passive-interface g0/0", "int g0/0", "ip ospf hello-interval 5",
                "end"])
        script = s.proto_script()
        self.assertIn("interface eth1|ip ospf cost 10\n", script)
        self.assertIn("interface eth1|ip ospf dead-interval 20\n", script)
        self.assertNotIn("interface eth1|ip ospf passive", script)
        self.assertIn("interface eth2|ip ospf passive\n", script)
        text = s.execute("show run")
        self.assertIn(" passive-interface default\n no passive-interface GigabitEthernet0/0\n", text)

    def test_removing_ospf_sends_stop(self):
        s = router()
        run(s, ["router ospf 1", "network 10.0.0.0 0.255.255.255 area 0", "exit"])
        s.drain_commands()
        s.execute("no router ospf 1")
        cmds = s.drain_commands()
        self.assertEqual(cmds, [["sh", "-c", P.stop_script()]])

    def test_old_state_without_protocols_emits_nothing(self):
        s = router()
        s.bootstrap()
        self.assertFalse([c for c in s.drain_commands() if "frr" in " ".join(c)])

    def test_floating_static_metric(self):
        s = router()
        s.set_link("Gi0/0", True)
        run(s, ["router ospf 1", "exit", "ip route 172.16.0.0 255.255.0.0 10.0.12.2 200"])
        self.assertIn(["ip", "route", "replace", "172.16.0.0/16", "via", "10.0.12.2", "dev", "eth1",
                       "metric", str(200 << 24)], s.drain_commands())
        s.execute("no ip route 172.16.0.0 255.255.0.0 10.0.12.2 200")
        self.assertIn(["ip", "route", "del", "172.16.0.0/16", "metric", str(200 << 24)], s.drain_commands())

    def test_adjacency_messages(self):
        itfs = router().p_ifaces()
        sec = V.sections('##neighbor\n{"neighbors":{"2.2.2.2":[{"state":"Full/DR","ifaceName":"eth1:10.0.12.1"}]}}\n')
        msgs, state = V.adjacency_messages("1", {}, itfs, sec)
        self.assertEqual(msgs, ["%OSPF-5-ADJCHG: Process 1, Nbr 2.2.2.2 on GigabitEthernet0/0 "
                                "from LOADING to FULL, Loading Done"])
        msgs, _ = V.adjacency_messages("1", state, itfs, V.sections("##neighbor\n{}\n"))
        self.assertIn("from FULL to DOWN", msgs[0])


class HsrpTest(unittest.TestCase):
    def setUp(self):
        self.s = router()
        run(self.s, ["int g0/1", "standby version 2", "standby 1 ip 192.168.1.254", "standby 1 priority 110",
                     "standby 1 preempt", "standby 1 track g0/0", "standby 1 authentication md5 key-string abc"])

    def test_conf(self):
        script = self.s.proto_script()
        for text in ("virtual_router_id 2", "priority 110", "eth1 weight -10", "00:00:0c:9f:f0:01",
                     "auth_type PASS"):
            self.assertIn(text, script)
        self.assertNotIn("nopreempt", script)
        run(self.s, ["no standby 1 preempt"])
        self.assertIn("nopreempt", self.s.proto_script())
        run(self.s, ["no standby 1"])
        self.assertEqual(self.s.proto_script(), "")

    def test_running_config(self):
        text = self.s.execute("do show run")
        self.assertIn(" standby version 2\n standby 1 ip 192.168.1.254\n standby 1 priority 110\n"
                      " standby 1 preempt\n standby 1 authentication md5 key-string abc\n"
                      " standby 1 track GigabitEthernet0/0\n", text)

    def test_show_and_messages(self):
        itfs = self.s.p_ifaces()
        for i in itfs:
            i["up"] = True
        data = ("VRRP Instance = h1-eth2\n   State = BACKUP\n   Master router = 192.168.1.3\n"
                "   Master priority = 120\n   Effective priority = 110\n##now 100\n"
                "##hs /tmp/rvr/h1-eth2.state\nBACKUP 90\n")
        brief = V.show_standby_brief(itfs, data, self.s.p_long)
        self.assertRegex(brief, r"Gi0/1 +1 +110 P Standby +192\.168\.1\.3 +local +192\.168\.1\.254")
        self.assertIn("Active router is 192.168.1.3, priority 120", V.show_standby(itfs, data, self.s.p_long))
        msgs, _ = V.hsrp_messages({}, itfs, data, self.s.p_long)
        self.assertEqual(msgs, ["%HSRP-5-STATECHANGE: GigabitEthernet0/1 Grp 1 state Listen -> Standby"])

    def test_acl_and_nat_see_virtual_mac_traffic(self):
        run(self.s, ["exit", "access-list 1 permit any", "int g0/1", "ip access-group 1 in"])
        sent = " ".join(" ".join(c) for c in self.s.drain_commands())
        self.assertIn('iifname { "eth2", "h1-eth2" }', sent)


class SwitchL3Test(unittest.TestCase):
    def test_3560_writes_proto_and_2960_has_no_standby(self):
        with tempfile.TemporaryDirectory() as d:
            s = IOSSession("mls1", store=d)
            run(s, ["en", "conf t", "ip routing", "vlan 10", "int vlan 10",
                    "ip address 192.168.10.2 255.255.255.0", "standby 10 ip 192.168.10.1", "router ospf 1",
                    "network 192.168.10.0 0.0.0.255 area 0", "end"])
            with open(d + "/mls1.proto", encoding="utf-8") as fh:
                script = fh.read()
            self.assertIn("interface vlan10|ip ospf area 0", script)
            self.assertIn("vrrp_instance h10-vlan10", script)
            self.assertIn("router ospf 1", s.execute("show run"))
            self.assertIn("standby 10 ip 192.168.10.1", s.execute("show run"))
        two = IOSSession("sw1")
        run(two, ["en", "conf t", "int vlan 1"])
        self.assertIn("Invalid input", two.execute("standby 1 ip 10.0.0.1"))


# grep de BusyBox (imagen de FRR): con -f y un archivo de patrones vacío no devuelve nada
GREP = """#!/bin/sh
case "$1" in -*f) [ -s "$2" ] || exit 1 ;; esac
exec %s "$@"
"""
# FRR falso: apunta lo que recibe y recuerda si existe 'router ospf'
VTYSH = """#!/bin/sh
if [ "$1" = -c ]; then [ -e $T/router ] && echo 'router ospf'; exit 0; fi
cat "$2" >> $T/sent
grep -qx 'router ospf' "$2" && touch $T/router
grep -qx 'no router ospf' "$2" && rm -f $T/router
exit 0
"""


class BusyBoxGrepTest(unittest.TestCase):
    """Regresión: el bloque de FRR del guion, ejecutado con sh y el grep de BusyBox."""

    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.t = tmp.name
        real = subprocess.check_output(["sh", "-c", "command -v grep"], text=True).strip()
        for name, text in (("grep", GREP % real), ("vtysh", VTYSH)):
            with open(os.path.join(self.t, name), "w") as fh:
                fh.write(text)
            os.chmod(os.path.join(self.t, name), 0o755)

    def aplicar(self, lines):
        """Aplica el estado deseado `lines`; devuelve lo que ha recibido FRR esta vez."""
        with open(os.path.join(self.t, "frr.want"), "w") as fh:
            fh.write("".join(x + "\n" for x in lines))
        sent = os.path.join(self.t, "sent")
        if os.path.exists(sent):
            os.remove(sent)
        block = P._FRR.replace("/proc/sys/", self.t + "/nada/")       # nunca el kernel real
        env = dict(os.environ, PATH=self.t + os.pathsep + os.environ["PATH"], T=self.t, D=self.t)
        subprocess.run(["sh", "-c", "up() { :; }\ndaemon() { :; }\n" + block], env=env, check=True)
        if not os.path.exists(sent):
            return ""
        with open(sent) as fh:
            return fh.read()

    def auto_rid(self):
        """router ospf sin 'router-id', como en el caso que fallaba."""
        s = router()
        run(s, ["router ospf 1", "network 10.0.0.0 0.255.255.255 area 0", "end"])
        return P.frr_lines(s.running, s.p_ifaces())

    def test_first_apply_sends_router_ospf(self):
        sent = self.aplicar(self.auto_rid())
        self.assertIn("router ospf\n log-adjacency-changes\n", sent)
        self.assertIn("interface eth1\n ip ospf area 0\n", sent)
        self.assertEqual(self.aplicar(self.auto_rid()), "")

    def test_removing_everything_sends_no_router_ospf(self):
        self.aplicar(self.auto_rid())
        self.assertIn("no router ospf\n", self.aplicar([]))

    def test_heals_when_frr_lacks_router_ospf(self):
        self.aplicar(self.auto_rid())
        os.remove(os.path.join(self.t, "router"))        # dado por aplicado, pero FRR no lo tiene
        self.assertIn("router ospf\n log-adjacency-changes\n", self.aplicar(self.auto_rid()))


if __name__ == "__main__":
    unittest.main()
