"""Hito 6.4: ping / traceroute con salida IOS (formato a partir de salidas reales de BusyBox)."""
import unittest

from ios_router import IOSRouterSession
from ios_router import probe

BB_PING_OK = """PING 192.168.20.11 (192.168.20.11): 72 data bytes
80 bytes from 192.168.20.11: seq=1 ttl=63 time=0.210 ms
80 bytes from 192.168.20.11: seq=2 ttl=63 time=0.101 ms
80 bytes from 192.168.20.11: seq=3 ttl=63 time=1.400 ms
80 bytes from 192.168.20.11: seq=4 ttl=63 time=0.090 ms

--- 192.168.20.11 ping statistics ---
5 packets transmitted, 4 packets received, 20% packet loss
"""
BB_TRACE = """traceroute to 192.168.20.11 (192.168.20.11), 10 hops max, 46 byte packets
 1  192.168.10.1  0.019 ms  0.010 ms  0.008 ms
 2  *  *  *
 3  192.168.20.11  1.231 ms  0.020 ms  0.016 ms
"""


class TestProbe(unittest.TestCase):
    def test_ping_session_job(self):
        s = IOSRouterSession("ra1")
        out = s.execute("ping 192.168.20.11")
        self.assertEqual(out, "Type escape sequence to abort.\n"
                              "Sending 5, 100-byte ICMP Echos to 192.168.20.11, timeout is 2 seconds:")
        job = s.take_job()
        self.assertEqual(job["argv"][0], "ping")
        self.assertIn("192.168.20.11", job["argv"])
        self.assertIsNone(s.take_job())
        self.assertEqual(job["format"](BB_PING_OK),
                         ".!!!!\nSuccess rate is 80 percent (4/5), round-trip min/avg/max = 1/1/1 ms")

    def test_ping_fail_and_repeat(self):
        self.assertEqual(probe.format_ping("ping: sendto: Network unreachable\n"),
                         ".....\nSuccess rate is 0 percent (0/5)")
        s = IOSRouterSession("ra1")
        s.execute("enable")
        self.assertIn("Sending 2,", s.execute("ping 10.0.0.1 repeat 2"))
        self.assertEqual(s.take_job()["argv"][3], "2")

    def test_ping_all_ok_iputils(self):
        txt = "\n".join("64 bytes from 1.1.1.1: icmp_seq=%d ttl=64 time=0.5 ms" % i for i in range(1, 6))
        self.assertEqual(probe.format_ping(txt).split("\n")[0], "!!!!!")

    def test_traceroute(self):
        s = IOSRouterSession("ra1")
        s.execute("enable")
        self.assertEqual(s.execute("traceroute 192.168.20.11"),
                         "Type escape sequence to abort.\nTracing the route to 192.168.20.11")
        out = s.take_job()["format"](BB_TRACE).split("\n")
        self.assertEqual(out.pop(0), "")
        self.assertEqual(out[0], "  1   192.168.10.1    0 msec    0 msec    0 msec")
        self.assertEqual(out[1].split(), ["2", "*", "*", "*"])
        self.assertTrue(out[2].startswith("  3   192.168.20.11   1 msec"))

    def test_do_ping_and_help(self):
        s = IOSRouterSession("ra1")
        for c in ("enable", "conf t"):
            s.execute(c)
        self.assertIn("Sending 5", s.execute("do ping 192.168.10.1"))
        self.assertIn("A.B.C.D", IOSRouterSession("x").execute("ping ?"))


if __name__ == "__main__":
    unittest.main()
