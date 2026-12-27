"""Hito 6.3b: configuracion basica de un switch (practica tipica de CCNA 1)."""
import unittest

from ios_sim.session import IOSSession
from ios_sim.basic import type7


def run(s, *lines):
    return [s.execute(l) for l in lines]


class BasicSwitchConfigTest(unittest.TestCase):
    def setUp(self):
        self.s = IOSSession("sw2")
        self.s.set_link("Fa0/1", True)

    def test_ccna1_basic_config(self):
        s = self.s
        run(s, "enable", "configure terminal", "hostname S1", "no ip domain-lookup",
            "enable secret class", "line con 0", "password cisco", "login", "logging synchronous",
            "exit", "line vty 0 15", "password cisco", "login", "transport input telnet", "exit",
            "service password-encryption", "banner motd #Solo personal autorizado#",
            "interface vlan 1", "ip address 192.168.10.2 255.255.255.0", "no shutdown", "exit",
            "ip default-gateway 192.168.10.1", "end")
        self.assertEqual(s.prompt, "S1#")
        run_cfg = s.execute("show running-config")
        for want in ("service password-encryption", "hostname S1", "enable secret 5 $1$mERr$",
                     "no ip domain-lookup", "interface Vlan1\n ip address 192.168.10.2 255.255.255.0\n!",
                     "ip default-gateway 192.168.10.1", "banner motd ^CSolo personal autorizado^C",
                     "line con 0\n password 7 " + type7("cisco") + "\n logging synchronous\n login",
                     "line vty 0 4\n password 7 " + type7("cisco") + "\n login\n transport input telnet"):
            self.assertIn(want, run_cfg)
        brief = s.execute("show ip interface brief")
        self.assertIn("Vlan1                  192.168.10.2    YES manual up                    up", brief)

        # Nueva consola: banner + clave de consola (sin eco) + enable secret
        out = s.console_start()
        self.assertIn("Solo personal autorizado", out)
        self.assertIn("User Access Verification", out)
        self.assertEqual(s.prompt, "Password: ")
        self.assertTrue(s.hide_input)
        s.execute("mala")
        self.assertEqual(s.prompt, "Password: ")       # segundo intento
        s.execute("cisco")
        self.assertEqual(s.prompt, "S1>")
        s.execute("enable")
        self.assertEqual(s.prompt, "Password: ")
        self.assertTrue(s.hide_input)
        s.execute("class")
        self.assertEqual(s.prompt, "S1#")
        self.assertIn("enable", s.execute("show history"))

    def test_bad_enable_and_domain_lookup(self):
        s = self.s
        run(s, "en", "conf t", "enable password clave", "no ip domain-lookup", "end", "disable")
        s.execute("en")
        for _ in range(3):
            out = s.execute("x")
        self.assertIn("% Bad passwords", out)
        self.assertEqual(s.prompt, "Switch>")
        self.assertTrue(s.execute("hola").startswith('Translating "hola"\n%'))

    def test_show_commands(self):
        s = self.s
        self.assertIn("WS-C2960-24TT-L", s.execute("show version"))
        self.assertIn("UTC", s.execute("show clock"))
        self.assertIn("FastEthernet0/1 is up, line protocol is up (connected)", s.execute("sh int f0/1"))
        self.assertIn("Vlan1 is administratively down", s.execute("show interfaces vlan 1"))
        self.assertEqual(s.execute("terminal length 0"), "")
        run(s, "en")
        s.execute("clock set 10:30:00 29 Nov 2026")
        self.assertIn("10:3", s.execute("show clock"))
        self.assertIn("Nov 29 2026", s.execute("show clock"))
        self.assertIn("c2960-lanbasek9", s.execute("show flash:"))

    def test_multiline_banner_and_usernames(self):
        s = self.s
        run(s, "en", "conf t")
        self.assertIn("End with the character '$'", s.execute("banner motd $"))
        run(s, "Linea 1", "Linea 2 $", "username admin privilege 15 secret cisco123",
            "line con 0", "login local", "end")
        self.assertIn("banner motd ^CLinea 1\nLinea 2 ^C", s.execute("show run"))
        self.assertIn("username admin privilege 15 secret 5 $1$", s.execute("show run"))
        s.console_start()
        self.assertEqual(s.prompt, "Username: ")
        s.execute("admin")
        self.assertTrue(s.hide_input)
        s.execute("cisco123")
        self.assertEqual(s.prompt, "Switch#")           # privilegio 15 entra directo a #

    def test_help_new_commands(self):
        s = self.s
        run(s, "en", "conf t")
        self.assertIn("secret", s.execute("enable ?"))
        self.assertIn("Vlan", s.execute("interface ?"))
        run(s, "line vty 0 4")
        self.assertIn("transport", s.execute("?"))
        self.assertEqual(s.prompt, "Switch(config-line)#")
        run(s, "int vlan 10")                            # comando global desde submodo
        self.assertEqual(s.prompt, "Switch(config-if)#")
        self.assertIn("% Inconsistent address and mask", s.execute("ip address 10.0.0.1 255.0.255.0"))


if __name__ == "__main__":
    unittest.main()


class PipeTest(unittest.TestCase):
    def test_pipes(self):
        s = IOSSession("sw2")
        run(s, "en", "conf t", "hostname S1", "line vty 0 15", "password cisco", "login", "end")
        self.assertEqual(s.execute("show run | include hostname"), "hostname S1")
        sec = s.execute("sh run | sec vty")
        self.assertIn("line vty 0 4\n password cisco\n login", sec)
        self.assertTrue(s.execute("show running-config | begin line con").startswith("line con 0"))
        self.assertNotIn("Fa", s.execute("show ip int br | exclude Fast"))
        self.assertIn("Invalid", s.execute("show run | xyz algo"))
