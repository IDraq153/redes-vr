"""GET /status y persistencia de cables de bridge_api.py.

    python3 -m unittest tests_console.test_bridge_monitor -v        (mocks)
    sudo python3 -m unittest tests_console.test_bridge_monitor -v   (+ netns/veth reales)

Las pruebas con netns usan namespaces "opsN_*" (sin Docker: un `sleep` por netns hace
de contenedor) y los borran al terminar.
"""
import json
import os
import subprocess
import sys
import tempfile
import time
import unittest
from pathlib import Path

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
import bridge_api as api              # noqa: E402

DEV = """Inter-|   Receive                                                |  Transmit
 face |bytes    packets errs drop fifo frame compressed multicast|bytes    packets errs drop fifo colls carrier compressed
    lo:       0       0    0    0    0     0          0         0        0       0    0    0    0     0       0          0
  eth1:    1000      10    1    0    0     0          0         0     2000      20    2    0    0     0       0          0
"""


def iface(rx=0, tx=0, oper="up", flags=0x1003, idx=2, link=3, br=3, master=None):
    return {"rxBytes": rx, "rxPackets": 1, "rxErrors": 0, "txBytes": tx, "txPackets": 1,
            "txErrors": 0, "operstate": oper, "flags": flags, "ifindex": idx, "iflink": link,
            "brstate": br, "master": master}


class Base(unittest.TestCase):
    PATCH = ("run", "docker_pids", "read_ifaces_proc", "read_ifaces_exec", "proc_uptime",
             "cgroup_usage", "notify_switches", "STATE_FILE")

    def setUp(self):
        self.orig = {n: getattr(api, n) for n in self.PATCH}
        self.tmp = tempfile.TemporaryDirectory()
        api.STATE_FILE = Path(self.tmp.name) / "links.json"
        api.notify_switches = lambda link, up: None
        api.links.clear()
        api.sampler.reset()
        api.verify_pending = False

    def tearDown(self):
        for n, v in self.orig.items():
            setattr(api, n, v)
        api.links.clear()
        api.sampler.reset()
        api.verify_pending = False
        self.tmp.cleanup()

    def fresh(self):
        api.sampler.invalidate()
        return api.route("GET", ["status"], {})[1]


class TestMock(Base):
    def setUp(self):
        super().setUp()
        self.lab = {
            "sw1": {"eth0": iface(), "br0": iface(), "eth1": iface(idx=10, link=11, master="br0")},
            "pc1": {"eth0": iface(), "eth1": iface(), "nic1": iface(idx=11, link=10, master="eth1")},
        }
        self.pids = {"sw1": 101, "pc1": 102, "r1": 0}
        self.calls = []

        def pids():
            self.calls.append("pids")
            return dict(self.pids)
        api.docker_pids = pids
        api.read_ifaces_proc = lambda pid: {101: self.lab["sw1"], 102: self.lab["pc1"]}.get(pid)
        api.read_ifaces_exec = lambda node: None
        api.proc_uptime = lambda pid: 60
        api.cgroup_usage = lambda pid: (None, 4096)
        api.links["L_pc1-nic1_sw1-eth1"] = {"a": {"node": "pc1", "iface": "nic1", "ip": None},
                                           "b": {"node": "sw1", "iface": "eth1", "ip": None}}

    def test_parse_net_dev(self):
        d = api.parse_net_dev(DEV)["eth1"]
        self.assertEqual((d["rxBytes"], d["rxErrors"], d["txBytes"], d["txPackets"]), (1000, 1, 2000, 20))

    def test_status_shape_and_filtering(self):
        s = self.fresh()
        self.assertTrue(s["ok"])
        nodes = {n["node"]: n for n in s["nodes"]}
        self.assertEqual([i["iface"] for i in nodes["sw1"]["ifaces"]], ["eth1"])   # ni eth0 ni br0
        self.assertEqual([i["iface"] for i in nodes["pc1"]["ifaces"]], ["nic1"])   # eth1 = bridge
        self.assertEqual((nodes["r1"]["running"], nodes["r1"]["cpu"]), (False, -1))
        self.assertEqual((nodes["sw1"]["uptime"], nodes["sw1"]["mem"]), (60, 4096))
        self.assertEqual(s["links"][0]["up"], True)
        self.assertEqual(s["events"], [])                                          # base, sin eventos
        json.dumps(s)

    def test_rates_cache_and_events(self):
        self.fresh()
        self.lab["sw1"]["eth1"].update(rxBytes=1000, txBytes=250)
        time.sleep(0.2)
        api.sampler.invalidate()
        e = [n for n in api.sampler.sample()["nodes"] if n["node"] == "sw1"][0]["ifaces"][0]
        self.assertTrue(10000 < e["rxBps"] <= 40000, e["rxBps"])
        self.assertTrue(2500 < e["txBps"] <= 10000, e["txBps"])
        self.assertIs(api.sampler.sample(), api.sampler.cache)                     # cache 1 s
        self.assertEqual(self.calls.count("pids"), 1)                              # PID cacheados

        self.lab["sw1"]["eth1"].update(flags=0x1002, operstate="down")             # shutdown
        self.lab["pc1"]["nic1"].update(operstate="lowerlayerdown")
        texts = [(x["node"], x["text"]) for x in self.fresh()["events"]]
        self.assertIn(("sw1", "%LINK-5-CHANGED: Interface FastEthernet0/1, changed state to "
                              "administratively down"), texts)
        self.assertIn(("sw1", "%LINEPROTO-5-UPDOWN: Line protocol on Interface FastEthernet0/1, "
                              "changed state to down"), texts)
        self.assertIn(("pc1", "nic1: link down"), texts)

    def test_stp_and_dead_pid(self):
        self.lab["sw1"]["eth1"]["brstate"] = 1
        self.assertEqual(self.fresh()["links"][0]["b"]["stp"], "listening")
        api.read_ifaces_proc = lambda pid: None
        s = self.fresh()                        # lectura fallida: no revienta ni inventa eventos
        self.assertEqual(s["events"], [])
        self.assertEqual(s["links"][0]["up"], False)

    def test_docker_down(self):
        def boom():
            raise api.ApiError(500, "docker ps fallo")
        api.docker_pids = boom
        s = self.fresh()
        self.assertEqual((s["ok"], s["nodes"]), (False, []))
        api.save_links()
        api.restore_links()                     # sin Docker no se borra nada
        self.assertTrue(api.verify_pending)
        self.assertIn("L_pc1-nic1_sw1-eth1", api.links)

    def test_restore_drop_and_adopt(self):
        api.links["L_viejo"] = {"a": {"node": "sw1", "iface": "eth9", "ip": None},
                                "b": {"node": "pc1", "iface": "nic9", "ip": None}}
        api.save_links()
        api.restore_links()
        self.assertEqual(list(api.links), ["L_pc1-nic1_sw1-eth1"])
        api.STATE_FILE.write_text("{basura")    # archivo roto: se recupera desde los veth
        api.restore_links()
        self.assertEqual(list(api.links), ["L_pc1-nic1_sw1-eth1"])
        self.assertEqual(list(json.loads(api.STATE_FILE.read_text())["links"]), list(api.links))

    def test_make_link_id_like_unity(self):
        self.assertEqual(api.make_link_id(("r1", "eth1"), ("sw1", "eth1")), "L_r1-eth1_sw1-eth1")
        long_id = api.make_link_id(("srv1", "eth111111111111111111111111"), ("sw1", "eth10"))
        self.assertRegex(long_id, r"^L_[0-9a-f]{8}$")

    def test_names(self):
        self.assertEqual(api.ios_name("ra1", "eth2"), "GigabitEthernet0/1")
        self.assertEqual(api.ios_name("sw2", "eth25"), "GigabitEthernet0/1")
        self.assertEqual(api.cable_port("srv1", "nic1"), "eth1")
        self.assertIsNone(api.cable_port("r1", "eth1"))


def can_netns():
    if not hasattr(os, "geteuid") or os.geteuid() != 0:
        return False
    try:
        ok = subprocess.run(["ip", "netns", "add", "ops_probe"], capture_output=True).returncode == 0
        subprocess.run(["ip", "netns", "del", "ops_probe"], capture_output=True)
        return ok
    except OSError:
        return False


@unittest.skipUnless(can_netns(), "requiere root y netns")
class TestNetns(Base):
    NODES = ("sw1", "pc1", "r1")

    def setUp(self):
        super().setUp()
        self.ns = {n: f"ops{os.getpid()}_{n}" for n in self.NODES}
        self.procs = {}
        for n, ns in self.ns.items():
            subprocess.run(["ip", "netns", "add", ns], check=True)
            self.procs[n] = subprocess.Popen(["ip", "netns", "exec", ns, "sleep", "300"])
        time.sleep(0.3)
        real_run = self.orig["run"]

        def fake_run(cmd, timeout=20):
            if cmd[:2] == ["docker", "exec"]:
                return real_run(["ip", "netns", "exec", self.ns[cmd[2].rsplit("-", 1)[1]], *cmd[3:]], timeout)
            if cmd[:4] == ["containerlab", "tools", "veth", "create"]:
                (ca, ia), (cb, ib) = cmd[5].split(":"), cmd[7].split(":")
                return real_run(["ip", "link", "add", ia, "netns", self.ns[ca.rsplit("-", 1)[1]],
                                 "type", "veth", "peer", "name", ib, "netns", self.ns[cb.rsplit("-", 1)[1]]], timeout)
            raise AssertionError(cmd)
        api.run = fake_run
        api.docker_pids = lambda: {n: p.pid for n, p in self.procs.items()}
        api.read_ifaces_exec = lambda node: self.fail("no debe hacer falta docker exec")

    def tearDown(self):
        for p in self.procs.values():
            p.kill()
            p.wait()
        for ns in self.ns.values():
            subprocess.run(["ip", "netns", "del", ns], capture_output=True)
        super().tearDown()

    def nsrun(self, node, *cmd):
        return subprocess.run(["ip", "netns", "exec", self.ns[node], *cmd], capture_output=True, text=True)

    def test_full_cycle(self):
        st, r = api.route("POST", ["links"], {"cableId": "L_pc1-nic1_sw1-eth1",
                          "a": {"node": "sw1", "iface": "eth1"}, "b": {"node": "sw1", "iface": "eth2"}})
        self.assertEqual(st, 201)
        api.route("DELETE", ["links", "L_pc1-nic1_sw1-eth1"], {})
        # enlace real sw1:eth1 <-> pc1:eth2 (sin bridge: este kernel no lo tiene)
        api.route("POST", ["links"], {"cableId": "c1", "a": {"node": "sw1", "iface": "eth1"},
                                      "b": {"node": "pc1", "iface": "nic1"}})
        self.nsrun("sw1", "ip", "addr", "add", "10.9.0.1/24", "dev", "eth1")
        self.nsrun("pc1", "ip", "addr", "add", "10.9.0.2/24", "dev", "nic1")
        s = self.fresh()
        self.assertTrue(s["links"][0]["up"], s["links"])
        self.assertGreaterEqual([n for n in s["nodes"] if n["node"] == "sw1"][0]["uptime"], 0)
        ping = subprocess.Popen(["ip", "netns", "exec", self.ns["pc1"], "ping", "-i", "0.05", "-c", "30",
                                 "-s", "1000", "10.9.0.1"], stdout=subprocess.DEVNULL)
        ping.wait()
        link = self.fresh()["links"][0]
        self.assertGreater(link["txBps"], 20000)
        self.assertGreater(link["rxBps"], 20000)

        self.nsrun("sw1", "ip", "link", "set", "eth1", "down")          # shutdown real
        time.sleep(0.2)
        s = self.fresh()
        self.assertFalse(s["links"][0]["up"])
        self.assertTrue(any("administratively down" in e["text"] for e in s["events"]), s["events"])
        self.nsrun("sw1", "ip", "link", "set", "eth1", "up")
        time.sleep(0.2)
        self.assertTrue(self.fresh()["links"][0]["up"])

        # reinicio de bridge_api: memoria vacia, se lee el archivo y se verifica
        api.links.clear()
        api.restore_links()
        self.assertEqual(list(api.links), ["c1"])
        self.assertTrue(api.route("GET", ["links", "c1"], {})[1]["up"])
        # archivo perdido: se adopta el veth con el id de Unity
        api.STATE_FILE.unlink()
        api.restore_links()
        self.assertEqual(list(api.links), ["L_pc1-nic1_sw1-eth1"])
        # cable borrado por fuera (redeploy): POST con el mismo id ya no da 409
        self.nsrun("sw1", "ip", "link", "del", "eth1")
        st, r = api.route("POST", ["links"], {"cableId": "L_pc1-nic1_sw1-eth1",
                          "a": {"node": "sw1", "iface": "eth1"}, "b": {"node": "pc1", "iface": "nic1"}})
        self.assertEqual(st, 201)
        api.route("DELETE", ["links", "L_pc1-nic1_sw1-eth1"], {})
        self.assertEqual(api.links, {})
        self.assertEqual(json.loads(api.STATE_FILE.read_text())["links"], {})


if __name__ == "__main__":
    unittest.main()
