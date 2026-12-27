"""Hito 6.4: comandos básicos de IOS en el router (los mismos de ios_sim 6.3b, vía ios_common)."""
import tempfile
import unittest

from ios_router import IOSRouterSession


def cfg_session():
    s = IOSRouterSession("ra1")
    for c in ("enable", "configure terminal"):
        s.execute(c)
    return s


class TestRouterBasic(unittest.TestCase):
    def test_enable_secret_and_login(self):
        s = cfg_session()
        for c in ("hostname RA1", "enable secret class", "line con 0", "password cisco", "login", "end"):
            s.execute(c)
        run = s.execute("show running-config")
        self.assertIn("enable secret 5 $1$", run)
        self.assertIn("line con 0\n password cisco\n login\n!\nline aux 0", run)
        # nueva conexion de consola: pide la clave de linea y luego la de enable, sin eco
        s.console_start()
        self.assertEqual(s.prompt, "Password: ")
        self.assertTrue(s.hide_input)
        s.execute("cisco")
        self.assertEqual(s.prompt, "RA1>")
        s.execute("enable")
        self.assertTrue(s.hide_input)
        self.assertEqual(s.execute("mala"), "")
        s.execute("class")
        self.assertEqual(s.prompt, "RA1#")

    def test_banner_service_pe_users(self):
        s = cfg_session()
        for c in ("banner motd #Solo personal autorizado#", "service password-encryption",
                  "username admin privilege 15 secret adm1n", "enable password cisco", "no ip domain-lookup",
                  "line vty 0 4", "password cisco", "login local", "transport input ssh", "end"):
            s.execute(c)
        run = s.execute("sh run")
        self.assertIn("service password-encryption\n", run)
        self.assertIn("enable password 7 ", run)
        self.assertIn("username admin privilege 15 secret 5 $1$", run)
        self.assertIn("no ip domain-lookup\nspanning-tree mode pvst", run)
        self.assertIn("banner motd ^CSolo personal autorizado^C", run)
        self.assertIn("line vty 0 4\n password 7 ", run)
        self.assertIn(" login local\n transport input ssh\n", run)
        self.assertIn("Solo personal autorizado", s.console_start())
        self.assertEqual(s.execute("xyz"), 'Translating "xyz"\n% Unknown command or computer name, '
                                           'or unable to find computer address\n')

    def test_pipes_version_history(self):
        s = cfg_session()
        for c in ("interface g0/0", "ip address 10.0.0.1 255.255.255.0", "no shutdown", "end"):
            s.execute(c)
        self.assertEqual(s.execute("show run | include ip address 10"), " ip address 10.0.0.1 255.255.255.0")
        self.assertEqual(s.execute("sh run | begin line con").split("\n")[0], "line con 0")
        self.assertIn("CISCO2911/K9", s.execute("show version"))
        self.assertIn("3 Gigabit Ethernet interfaces", s.execute("show version"))
        self.assertIn("flash0:", s.execute("show flash:"))
        self.assertIn("  interface g0/0", s.execute("show history"))
        self.assertTrue(s.execute("show clock").startswith("*"))

    def test_config_line_prompt_and_help(self):
        s = cfg_session()
        s.execute("line console 0")
        self.assertEqual(s.prompt, "Router(config-line)#")
        self.assertIn("login", s.execute("?"))
        s.execute("interface g0/1")                          # comando global desde config-line
        self.assertEqual(s.prompt, "Router(config-if)#")

    def test_persist_basic(self):
        with tempfile.TemporaryDirectory() as d:
            s = IOSRouterSession("ra1", store=d)
            for c in ("enable", "conf t", "enable secret class", "end", "copy run start", ""):
                s.execute(c)
            s2 = IOSRouterSession("ra1", store=d)
            self.assertIsNotNone(s2.running["enable_secret"])
            self.assertEqual(s2.startup["enable_secret"], s2.running["enable_secret"])


if __name__ == "__main__":
    unittest.main()
