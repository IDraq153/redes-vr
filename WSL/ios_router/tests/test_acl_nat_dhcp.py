"""ACL, NAT/PAT, servidor DHCP y comandos del día a día (simulado; el kernel real en tests/real/)."""
import tempfile
import unittest

from ios_router import IOSRouterSession, RecordingExecutor


def run(s, *lines):
    return "\n".join(t for t in (s.execute(l) for l in lines) if t)


def session(**kw):
    s = IOSRouterSession("r1", **kw)
    for p in ("Gi0/0", "Gi0/1"):
        s.set_link(p, True)
    run(s, "enable", "conf t", "int g0/0", "ip add 192.168.10.1 255.255.255.0", "no shut",
        "int g0/1", "ip add 200.1.1.1 255.255.255.0", "no shut", "exit")
    s.drain_commands()
    return s


def nft(cmds, table):
    return [c[1] for c in cmds if c[0] == "nft" and table in c[1]]


class AclTest(unittest.TestCase):
    def test_numbered_syntax_show_and_running_config(self):
        s = session()
        run(s, "access-list 10 deny host 192.168.10.11", "access-list 10 permit 192.168.10.77 0.0.0.255",
            "access-list 100 permit tcp 192.168.10.0 0.0.0.255 host 10.0.0.5 eq 80 log",
            "access-list 100 deny udp any range 1000 2000 any gt 53")
        self.assertEqual(run(s, "do show access-lists"),
                         "Standard IP access list 10\n    10 deny   192.168.10.11\n"
                         "    20 permit 192.168.10.0, wildcard bits 0.0.0.255\n"
                         "Extended IP access list 100\n"
                         "    10 permit tcp 192.168.10.0 0.0.0.255 host 10.0.0.5 eq www log\n"
                         "    20 deny udp any range 1000 2000 any gt domain")
        cfg = run(s, "do show run")
        self.assertIn("access-list 10 deny   192.168.10.11\naccess-list 10 permit 192.168.10.0 0.0.0.255\n", cfg)
        self.assertEqual(s.drain_commands(), [])                  # sin aplicar: nada en el kernel
        run(s, "no access-list 100 permit ip any any")            # IOS borra la lista entera
        self.assertNotIn("access list 100", run(s, "do show access-lists"))

    def test_named_sequences_and_errors(self):
        s = session()
        run(s, "ip access-list extended WEB")
        self.assertEqual(s.prompt, "Router(config-ext-nacl)#")
        run(s, "permit tcp any any eq 443", "5 deny ip host 1.1.1.1 any", "remark prueba")
        out = run(s, "do show access-lists WEB")
        self.assertEqual(out, "Extended IP access list WEB\n    5 deny ip host 1.1.1.1 any\n"
                              "    10 permit tcp any any eq 443")
        self.assertEqual(s.execute("5 permit ip any any"), "% Duplicate sequence number")
        self.assertEqual(s.execute("permit tcp any"), "% Incomplete command.\n")
        self.assertEqual(s.execute("permit xyz any any"), " " * (len(s.prompt) + 7) + "^\n"
                         "% Invalid input detected at '^' marker.\n")
        self.assertIn("host", s.execute("permit tcp ?"))
        self.assertIn("established", s.execute("permit tcp any any ?"))
        run(s, "no 5")
        self.assertNotIn("1.1.1.1", run(s, "do show access-lists"))

    def test_apply_generates_nft_and_show_ip_interface(self):
        s = session()
        run(s, "access-list 1 deny 192.168.10.11", "access-list 1 permit any", "int g0/0",
            "ip access-group 1 in")
        script = nft(s.drain_commands(), "redesvr_acl")[-1]
        self.assertIn('pre iifname "eth1" jump acl0', script)
        self.assertIn("reject with icmp type admin-prohibited", script)
        out = run(s, "do show ip interface g0/0")
        self.assertIn("  Inbound  access list is 1\n", out)
        self.assertIn("  Outgoing access list is not set", out)
        self.assertIn(" ip access-group 1 in\n", run(s, "do show run"))
        run(s, "no ip access-group 1 in")
        self.assertIn("delete table", nft(s.drain_commands(), "redesvr_acl")[-1])

    def test_access_class_and_live_counters_job(self):
        s = session(live=True)
        run(s, "access-list 5 permit any", "line vty 0 4", "access-class 5 in", "end")
        self.assertIn("inp tcp dport { 22, 23 }", nft(s.drain_commands(), "redesvr_acl")[-1])
        self.assertEqual(s.execute("show access-lists | include permit"), "")
        job = s.take_job()
        name = job["format"]("")
        self.assertEqual(name, "    10 permit any")
        from ios_router import acl
        c = acl.counter_name(s.running["acls"][0], s.running["acls"][0]["entries"][0])
        self.assertEqual(job["format"]("\tcounter %s {\n\t\tpackets 1 bytes 84\n\t}" % c), "    10 permit any (1 match)")


class NatTest(unittest.TestCase):
    def test_pat_static_and_translations(self):
        s = session(live=True)
        run(s, "access-list 1 permit 192.168.10.0 0.0.0.255", "int g0/0", "ip nat inside",
            "int g0/1", "ip nat outside", "exit", "ip nat inside source list 1 interface g0/1 overload",
            "ip nat inside source static 192.168.10.5 200.1.1.5")
        cmds = s.drain_commands()
        script = nft(cmds, "redesvr_nat")[-1]
        self.assertIn("masquerade", script)
        self.assertIn("dnat to 192.168.10.5", script)
        self.assertIn(["ip", "addr", "replace", "200.1.1.5/32", "dev", "eth2"], cmds)
        cfg = run(s, "do show run")
        self.assertIn("ip nat inside source list 1 interface GigabitEthernet0/1 overload\n"
                      "ip nat inside source static 192.168.10.5 200.1.1.5\n", cfg)
        run(s, "end", "show ip nat translations")
        out = s.take_job()["format"](
            "icmp     1 29 src=192.168.10.10 dst=8.8.8.8 type=8 code=0 id=7 src=8.8.8.8 dst=200.1.1.1 "
            "type=0 code=0 id=7 mark=0 use=1\n"
            "tcp      6 300 ESTABLISHED src=192.168.10.1 dst=192.168.10.9 sport=1 dport=2 "
            "src=192.168.10.9 dst=192.168.10.1 sport=2 dport=1 [ASSURED] use=1\n##counters\n")
        self.assertEqual(out.splitlines()[1:], [
            "--- 200.1.1.5          192.168.10.5       ---                ---",
            "icmp 200.1.1.1:7        192.168.10.10:7    8.8.8.8:7          8.8.8.8:7"])

    def test_errors(self):
        s = session()
        self.assertEqual(s.execute("ip nat inside source list 1 pool X"), "%Pool X not found")
        self.assertIn("different subnets", s.execute("ip nat pool P 10.0.0.1 10.0.1.5 netmask 255.255.255.0"))
        run(s, "ip nat pool P 200.1.1.10 200.1.1.12 prefix-length 24", "ip nat inside source list 1 pool P")
        self.assertIn("in use", s.execute("no ip nat pool P"))
        self.assertIn("ip nat inside source list 1 pool P\n", run(s, "do show run"))


class DhcpTest(unittest.TestCase):
    def test_pool_to_dnsmasq(self):
        s = session()
        run(s, "ip dhcp excluded-address 192.168.10.2 192.168.10.9", "ip dhcp pool LAN",
            "network 192.168.10.0 255.255.255.0", "default-router 192.168.10.1", "dns-server 8.8.8.8 1.1.1.1",
            "domain-name lab.local", "lease infinite")
        self.assertEqual(s.prompt, "Router(dhcp-config)#")
        script = s.drain_commands()[-1][2]
        self.assertIn("--dhcp-range=set:p0,192.168.10.10,192.168.10.254,255.255.255.0,infinite", script)
        self.assertIn("--dhcp-option=tag:p0,6,8.8.8.8,1.1.1.1", script)
        self.assertIn("ip dhcp pool LAN\n network 192.168.10.0 255.255.255.0\n default-router 192.168.10.1\n",
                      run(s, "do show run"))
        out = run(s, "do show ip dhcp pool")
        self.assertIn(" Excluded addresses             : 8", out)
        run(s, "exit", "no service dhcp")
        self.assertNotIn("dnsmasq -k", s.drain_commands()[-1][2])

    def test_domain_name_cannot_inject_shell(self):
        s = session()
        run(s, "ip dhcp pool A", "network 10.0.0.0 /24")
        self.assertIn("Invalid input", s.execute("domain-name a;reboot"))


class DayToDayTest(unittest.TestCase):
    def test_counters_arp_from_real_output(self):
        s = session(live=True)
        s.execute("end")
        s.execute("show interfaces g0/0")
        out = s.take_job()["format"]("/sys/class/net/eth1/address:02:00:01:aa:bb:01\n"
                                     "/sys/class/net/eth1/statistics/rx_packets:12\n"
                                     "/sys/class/net/eth1/statistics/rx_bytes:900\n")
        self.assertIn("address is 0200.01aa.bb01", out)
        self.assertIn("     12 packets input, 900 bytes", out)
        s.execute("show arp")
        out = s.take_job()["format"]("192.168.10.10 dev eth1 lladdr 02:00:00:00:10:01 REACHABLE\n##links\n"
                                     "3: eth1: <UP> mtu 1500\\    link/ether 02:00:01:aa:bb:01 brd ff:ff:ff:ff:ff:ff")
        self.assertIn("Internet  192.168.10.10            0   0200.0000.1001  ARPA   GigabitEthernet0/0", out)

    def test_ssh_logging_ping_and_persistence(self):
        with tempfile.TemporaryDirectory() as d:
            s = IOSRouterSession("r7", store=d, executor=RecordingExecutor())
            run(s, "en", "conf t")
            self.assertIn("hostname other than Router", s.execute("crypto key generate rsa"))
            run(s, "hostname R7", "ip domain-name lab.local", "crypto key generate rsa")
            self.assertEqual(s.prompt, "How many bits in the modulus [512]: ")
            self.assertIn("[OK]", s.execute("1024"))
            run(s, "ip ssh version 2", "ip host SRV 10.0.0.5", "logging host 10.0.0.9",
                "access-list 7 permit any", "end", "wr")
            s2 = IOSRouterSession("r7", store=d)
            self.assertEqual(s2.running, s.running)
            run(s2, "enable")
            self.assertIn("SSH Enabled - version 2.0", s2.execute("show ip ssh"))
            self.assertIn("10.0.0.5", s2.execute("ping SRV"))
            self.assertEqual(s2.take_job()["argv"][-1], "10.0.0.5")
            self.assertIn("Unrecognized host", s2.execute("ping nada"))
            self.assertIn("%SYS-5-CONFIG_I", s.execute("show logging"))

    def test_reload_asks_to_save_only_on_real_device(self):
        s = IOSRouterSession("r1", link_aware=False)
        run(s, "en", "conf t", "hostname X", "end", "reload")
        self.assertIn("Save? [yes/no]", s.prompt)
        s.execute("no")
        self.assertEqual(s.prompt, "Proceed with reload? [confirm]")
        s.execute("")
        self.assertEqual(s.prompt, "Router>")

    def test_ping_unreachable_marks(self):
        from ios_router import probe
        out = probe.format_ping("From 10.0.0.1 icmp_seq=1 Packet filtered\n1 packets transmitted, 0 received", 5)
        self.assertTrue(out.startswith("UUUUU\n"))


if __name__ == "__main__":
    unittest.main()
