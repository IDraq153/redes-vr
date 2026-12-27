"""Pruebas de GET/POST /pcs/{n}/ipconfig de bridge_api.py (hito 6.5), sin Docker.

    cd ~/redes-vr && python3 -m unittest tests_console.test_bridge_pcs -v
"""
import os
import sys
import unittest

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
import bridge_api as api              # noqa: E402
from pc_cmd import SimulatedExecutor  # noqa: E402


class TestPcsIpconfig(unittest.TestCase):
    def setUp(self):
        self.sims = {}
        self._orig = api.pc_executor

        def fake(node):                   # un contenedor falso por PC, con estado
            return self.sims.setdefault(node, SimulatedExecutor(int(node[2:])))
        api.pc_executor = fake

    def tearDown(self):
        api.pc_executor = self._orig

    def test_get_empty(self):
        st, c = api.route("GET", ["pcs", "3", "ipconfig"], {})
        self.assertEqual(st, 200)
        self.assertEqual((c["node"], c["hostname"], c["mode"], c["ip"], c["mac"],
                          c["connected"]), ("pc3", "PC3", "static", None,
                                            "02:00:00:00:10:03", True))

    def test_static_then_get(self):
        st, r = api.route("POST", ["pcs", "1", "ipconfig"],
                          {"mode": "static", "ip": "192.168.10.11",
                           "mask": "255.255.255.0", "gateway": "192.168.10.1",
                           "dns": ""})
        self.assertEqual((st, r["ok"], r["message"]), (200, True, "Configuration applied."))
        self.assertEqual((r["config"]["ip"], r["config"]["gateway"], r["config"]["dns"]),
                         ("192.168.10.11", "192.168.10.1", None))
        st, c = api.route("GET", ["pcs", "1", "ipconfig"], {})
        self.assertEqual((c["ip"], c["mask"], c["prefix"]), ("192.168.10.11", "255.255.255.0", 24))
        # cambiar la IP NO suma una secundaria (flush)
        api.route("POST", ["pcs", "1", "ipconfig"],
                  {"mode": "static", "ip": "192.168.10.21", "mask": "/24"})
        self.assertEqual(self.sims["pc1"].ipv4, [("192.168.10.21", 24)])
        self.assertIsNone(api.route("GET", ["pcs", "1", "ipconfig"], {})[1]["gateway"])

    def test_validation_400(self):
        cases = [({"ip": "192.168.10.300", "mask": "255.255.255.0"}, "Invalid IP Address."),
                 ({"ip": "192.168.10.11", "mask": "255.0.255.0"}, "Invalid Subnet Mask."),
                 ({"ip": "192.168.10.11", "mask": "24", "gateway": "10.0.0.1"},
                  "Default Gateway is not in the same network."),
                 ({"ip": "192.168.10.11", "mask": "24", "dns": "1.2.3"}, "Invalid DNS Server.")]
        for body, msg in cases:
            body["mode"] = "static"
            with self.assertRaises(api.ApiError) as cm:
                api.route("POST", ["pcs", "2", "ipconfig"], body)
            self.assertEqual((cm.exception.status, cm.exception.message), (400, msg))
        for bad in (["pcs", "x", "ipconfig"], ["pcs", "0", "ipconfig"]):
            with self.assertRaises(api.ApiError):
                api.route("GET", bad, {})
        with self.assertRaises(api.ApiError):
            api.route("POST", ["pcs", "2", "ipconfig"], {"mode": "otro"})

    def test_dhcp(self):
        st, r = api.route("POST", ["pcs", "5", "ipconfig"], {"mode": "dhcp"})
        self.assertEqual((r["ok"], r["message"], r["config"]["mode"]),
                         (False, "DHCP failed. No DHCP server responded.", "dhcp"))
        self.sims["pc5"].dhcp_pool = ("192.168.10.100", 24, "192.168.10.1", "192.168.20.10")
        st, r = api.route("POST", ["pcs", "5", "ipconfig"], {"mode": "dhcp"})
        self.assertEqual((r["ok"], r["config"]["ip"], r["config"]["dns"]),
                         (True, "192.168.10.100", "192.168.20.10"))
        self.sims["pc5"].connected = False
        st, r = api.route("POST", ["pcs", "5", "ipconfig"], {"mode": "dhcp"})
        self.assertEqual(r["message"], "DHCP failed. Media disconnected.")

    def test_missing_container_404(self):
        class Dead(object):
            def run(self, argv, input=None):
                return 1, "Error: No such container: clab-redes-vr-pc9\n"

            async def run_async(self, argv, input=None):
                return self.run(argv, input)
        api.pc_executor = lambda node: Dead()
        with self.assertRaises(api.ApiError) as cm:
            api.route("GET", ["pcs", "9", "ipconfig"], {})
        self.assertEqual(cm.exception.status, 404)


if __name__ == "__main__":
    unittest.main()
