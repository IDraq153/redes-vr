"""Hito 7a: piezas nuevas de ios_common (MAC, volcado de sysfs, MacParam)."""
import unittest

from ios_common import macaddr, sysfs, parser as P


class TestMac(unittest.TestCase):
    def test_formats(self):
        self.assertEqual(macaddr.to_ios("02:00:00:00:10:0A"), "0200.0000.100a")
        self.assertEqual(macaddr.to_ios("2.0.100A"), "0002.0000.100a")
        self.assertEqual(macaddr.to_linux("0002.4A3B.1C01"), "00:02:4a:3b:1c:01")
        self.assertIsNone(macaddr.to_ios("0002.4a3b"))
        self.assertTrue(macaddr.is_unicast("0002.4a3b.1c01"))
        self.assertFalse(macaddr.is_unicast("0100.5e00.0001"))
        self.assertEqual(macaddr.from_bridge_id("1000.020000aa0001"), (4096, "0200.00aa.0001"))
        self.assertIsNone(macaddr.from_bridge_id("basura"))

    def test_mac_param(self):
        root = P.Node()
        P.add(root, [("mac", "m"), P.MacParam("mac", "48 bit mac address")], "h")
        r = P.parse(root, "mac 0002.4A3B.1C01")
        self.assertEqual((r.status, r.args["mac"]), ("ok", "0002.4a3b.1c01"))
        self.assertEqual(P.parse(root, "mac 00:02:4a:3b:1c:01").status, "invalid")   # IOS: solo H.H.H
        self.assertEqual(P.help_query(root, "mac ")[1], [("H.H.H", "48 bit mac address")])


class TestSysfs(unittest.TestCase):
    def test_dump_argv_is_fixed_script(self):
        argv = sysfs.dump_argv(["/sys/class/net/br0/bridge/*", "/sys/class/net/br0/brif/*/*"])
        self.assertEqual(argv[:2], ["sh", "-c"])
        self.assertNotIn("br0", argv[2])                 # las rutas van como argumentos
        self.assertEqual(argv[-2:], ["/sys/class/net/br0/bridge/*", "/sys/class/net/br0/brif/*/*"])
        for bad in ("/etc/passwd", "/sys/class/net/br0/$(reboot)", "/sys/class/net/br0/../../x;y",
                    "/sys/class/net/br0/../../../etc/shadow"):
            with self.assertRaises(ValueError):
                sysfs.dump_argv([bad])

    def test_parse(self):
        v = sysfs.parse_dump("/sys/class/net/br0/bridge/root_id:8000.0242ac110002\n"
                             "sh: can't open\n/sys/class/net/br0/brif/eth1/port_no:0x1\n")
        self.assertEqual(sysfs.subtree(v, "/sys/class/net/br0/brif"), {"eth1/port_no": "0x1"})
        self.assertEqual(sysfs.to_int("0x8001"), 32769)
        self.assertEqual(sysfs.to_int("x", 7), 7)


if __name__ == "__main__":
    unittest.main()
