"""Pruebas de pc_cmd con salidas reales de BusyBox (tests/fixtures/).

    python3 -m unittest discover -s pc_cmd/tests -t .
"""
import asyncio
import os
import unittest

from pc_cmd import (CLEAR_SCREEN, Command, DockerExecExecutor, PCSession,
                    SimulatedExecutor, mask_to_prefix, validate_static)
from pc_cmd import parsers as P
from pc_cmd import windows as W

FIX = os.path.join(os.path.dirname(__file__), "fixtures")


def fx(name):
    with open(os.path.join(FIX, name)) as f:
        return f.read()


class FixtureExecutor(object):
    """Contenedor falso: responde con fixtures y recuerda lo que se ejecuto.

    Cambia de fixture como lo haria el contenedor real (``ip addr add`` ->
    la interfaz pasa a tener IP, ``ip route replace`` -> hay gateway, ...).
    """

    def __init__(self):
        self.calls = []
        self.addr = "ip_addr_noip.txt"
        self.route = "ip_route_mgmt.txt"
        self.files = {}
        self.ping = {}          # destino -> fixture (o lista de fixtures)
        self.trace = {}         # (destino, salto) -> fixture
        self.nslookup = "nslookup_lab.txt"
        self.neigh = "ip_neigh.txt"
        self.udhcpc = "udhcpc_fail.txt"
        self.netstat = "netstat.txt"

    def run(self, argv, input=None):
        self.calls.append(Command(list(argv), input))
        a = argv
        if a[:3] == ["ip", "addr", "show"]:
            return 0, fx(self.addr)
        if a[:3] == ["ip", "route", "show"]:
            return 0, fx(self.route)
        if a[:3] == ["ip", "addr", "add"]:
            self.addr = "ip_addr_up.txt"
            return 0, ""
        if a[:3] == ["ip", "route", "replace"]:
            self.route = "ip_route.txt"
            return 0, ""
        if a[0] == "tee":
            self.files[a[1]] = input
            return 0, input
        if a[0] == "cat":
            if a[1] in self.files:
                return 0, self.files[a[1]]
            return 1, "cat: can't open '%s': No such file or directory\n" \
                % a[1]
        if a[0] == "ping":
            f = self.ping.get(a[-1], "ping_timeout.txt")
            if isinstance(f, list):
                f = f.pop(0) if len(f) > 1 else f[0]
            return (0 if "ok" in f else 1), fx(f)
        if a[0] == "traceroute":
            hop = int(a[a.index("-f") + 1])
            return 0, fx(self.trace.get((a[-1], hop), "traceroute_star.txt"))
        if a[0] == "nslookup":
            return 0, fx(self.nslookup)
        if a[:3] == ["ip", "neigh", "show"]:
            return 0, fx(self.neigh)
        if a[0] == "udhcpc":
            ok = "ok" in self.udhcpc
            if ok:
                self.addr = "ip_addr_up.txt"
                self.route = "ip_route.txt"
            return (0 if ok else 1), fx(self.udhcpc)
        if a[0] == "netstat":
            return 0, fx(self.netstat)
        return 0, ""

    async def run_async(self, argv, input=None):
        return self.run(argv, input)


def new_session(**kw):
    ex = FixtureExecutor()
    s = PCSession("pc1", executor=ex, sleep=lambda s: None, **kw)
    return s, ex


def check_hidden(tc, text):
    for name in ("nic1", "eth0", "eth1", "172.20.20"):
        tc.assertNotIn(name, text)


# ==========================================================================
class TestParsers(unittest.TestCase):
    def test_ip_addr_up(self):
        i = P.parse_ip_addr(fx("ip_addr_up.txt"))
        self.assertTrue(i["carrier"])
        self.assertEqual(i["mac"], "02:00:00:00:10:01")
        self.assertEqual(i["ipv4"], [("192.168.10.11", 24)])
        self.assertEqual(i["ipv6_link_local"], ["fe80::ff:fe00:1001"])

    def test_ip_addr_nocarrier(self):
        i = P.parse_ip_addr(fx("ip_addr_nocarrier.txt"))
        self.assertFalse(i["carrier"])
        self.assertTrue(i["admin_up"])
        self.assertEqual(i["state"], "DOWN")
        self.assertEqual(i["ipv4"], [("192.168.10.11", 24)])

    def test_ip_addr_all_selects_eth1_only(self):
        i = P.parse_ip_addr(fx("ip_addr_all.txt"))
        self.assertEqual(i["ipv4"], [("192.168.10.11", 24)])
        self.assertEqual(i["mac"], "02:00:00:00:10:01")
        n = P.parse_ip_addr(fx("ip_addr_all.txt"), "nic1")
        self.assertEqual(n["mac"], "aa:c1:ab:04:f0:63")

    def test_ip_addr_missing(self):
        self.assertIsNone(P.parse_ip_addr(fx("ip_addr_missing.txt")))

    def test_routes(self):
        self.assertEqual(P.default_gateway(P.parse_routes(fx("ip_route.txt"))),
                         "192.168.10.1")
        # la ruta por defecto de gestion (eth0) no es el gateway del alumno
        self.assertIsNone(P.default_gateway(
            P.parse_routes(fx("ip_route_mgmt.txt"))))

    def test_ping(self):
        r = P.parse_ping(fx("ping_ok.txt"))
        self.assertEqual(r["resolved"], "192.168.10.12")
        self.assertEqual(r["replies"][0]["ttl"], 64)
        self.assertAlmostEqual(r["replies"][0]["time"], 0.187)
        self.assertEqual(P.parse_ping(fx("ping_timeout.txt"))["replies"], [])
        self.assertTrue(P.parse_ping(fx("ping_bad.txt"))["bad_address"])
        self.assertTrue(P.parse_ping(fx("ping_unreach.txt"))["unreachable"])
        self.assertEqual(P.parse_ping(fx("ping_name_ok.txt"))["resolved"],
                         "192.168.20.10")

    def test_traceroute(self):
        r = P.parse_traceroute(fx("traceroute_hop2.txt"))
        self.assertEqual(r["resolved"], "192.168.20.10")
        self.assertEqual(r["hops"][2]["ip"], "192.168.20.10")
        self.assertEqual(r["hops"][2]["times"], [1.204, 0.873, None])
        s = P.parse_traceroute(fx("traceroute_star.txt"))
        self.assertEqual(s["hops"][2], {"ip": None,
                                        "times": [None, None, None]})
        self.assertTrue(P.parse_traceroute(fx("traceroute_bad.txt"))
                        ["bad_address"])

    def test_nslookup_formats(self):
        r = P.parse_nslookup(fx("nslookup_ok.txt"))
        self.assertEqual(r["server_address"], "8.8.8.8")
        self.assertEqual([a for _, a in r["answers"]],
                         ["93.184.215.14",
                          "2606:2800:21f:cb07:6820:80da:af6b:8b2c"])
        lab = P.parse_nslookup(fx("nslookup_lab.txt"))
        self.assertEqual(lab["answers"],
                         [("www.redes-vr.lab", "192.168.20.10")])
        self.assertIsNone(lab["error"])
        old = P.parse_nslookup(fx("nslookup_old.txt"))
        self.assertEqual(old["server_address"], "192.168.20.10")
        self.assertEqual(old["answers"],
                         [("www.redes-vr.lab", "192.168.20.10")])
        self.assertEqual(P.parse_nslookup(fx("nslookup_nx.txt"))["error"],
                         "nxdomain")
        self.assertEqual(P.parse_nslookup(fx("nslookup_timeout.txt"))
                         ["error"], "timeout")

    def test_neigh(self):
        n = P.parse_neigh(fx("ip_neigh.txt"))
        self.assertEqual(len(n), 3)
        self.assertEqual(n[0]["mac"], "02:00:00:00:10:02")
        self.assertEqual(n[2]["state"], "FAILED")
        d = P.parse_neigh(fx("ip_neigh_dev.txt"))
        self.assertEqual(d[1]["dev"], "eth0")

    def test_resolv_and_netstat(self):
        self.assertEqual(P.parse_resolv("# x\nnameserver 1.1.1.1\n"
                                        "search lab\n"),
                         {"nameservers": ["1.1.1.1"], "search": ["lab"]})
        n = P.parse_netstat(fx("netstat.txt"))
        self.assertEqual(n[0]["foreign"], "192.168.20.10:80")


# ==========================================================================
class TestFormatAndValidation(unittest.TestCase):
    def test_windows_labels_aligned(self):
        names = ["Media State", "Connection-specific DNS Suffix ",
                 "IPv4 Address", "Subnet Mask", "Default Gateway",
                 "Physical Address", "Link-local IPv6 Address",
                 "Autoconfiguration Enabled", "Primary Dns Suffix "]
        lens = {len(W.label(n)) for n in names}
        self.assertEqual(lens, {39})
        self.assertEqual(W.label("IPv4 Address"),
                         "   IPv4 Address. . . . . . . . . . . : ")
        self.assertEqual(W.label("Connection-specific DNS Suffix "),
                         "   Connection-specific DNS Suffix  . : ")
        self.assertEqual(W.label("Subnet Mask"),
                         "   Subnet Mask . . . . . . . . . . . : ")

    def test_masks(self):
        self.assertEqual(mask_to_prefix("255.255.255.0"), 24)
        self.assertEqual(mask_to_prefix("/26"), 26)
        self.assertEqual(mask_to_prefix("255.255.255.252"), 30)
        for bad in ("255.0.255.0", "300.0.0.0", "0.0.0.0", "33", "abc"):
            with self.assertRaises(ValueError):
                mask_to_prefix(bad)

    def test_validate_static(self):
        self.assertEqual(validate_static("192.168.10.11", "255.255.255.0",
                                         "192.168.10.1", "192.168.20.10"),
                         ("192.168.10.11", 24, "192.168.10.1",
                          "192.168.20.10"))
        with self.assertRaisesRegex(ValueError, "Invalid IP Address"):
            validate_static("192.168.10.300", "255.255.255.0")
        with self.assertRaisesRegex(ValueError, "combination"):
            validate_static("192.168.10.0", "255.255.255.0")
        with self.assertRaisesRegex(ValueError, "Invalid Default Gateway"):
            validate_static("192.168.10.11", "24", "x")
        with self.assertRaisesRegex(ValueError, "not in the same network"):
            validate_static("192.168.10.11", "24", "192.168.20.1")
        with self.assertRaisesRegex(ValueError, "Invalid DNS Server"):
            validate_static("192.168.10.11", "24", "", "1.2.3")

    def test_tracert_line(self):
        self.assertEqual(W.tracert_line(1, [0.4, 0.3, 0.2], "192.168.10.1"),
                         "  1    <1 ms    <1 ms    <1 ms  192.168.10.1\n")
        self.assertEqual(W.tracert_line(2, [None] * 3, None),
                         "  2     *        *        *     "
                         "Request timed out.\n")
        self.assertEqual(W.tracert_line(3, [12.2, None, 9.6], "10.0.0.2"),
                         "  3    12 ms     *       10 ms  10.0.0.2\n")


# ==========================================================================
class TestTypicalSession(unittest.TestCase):
    """Poner IP, ipconfig, ping OK, ping sin respuesta, sin cable."""

    def test_full_flow(self):
        s, ex = new_session()
        self.assertEqual(s.prompt, "C:\\>")

        # 1) sin IP todavia
        out = s.execute("ipconfig")
        self.assertIn("Ethernet adapter Ethernet:", out)
        self.assertNotIn("IPv4 Address", out)
        self.assertIn("Default Gateway . . . . . . . . . : \n", out)

        # 2) IP Configuration > Static (lo que haria la UI de Unity)
        s.set_static("192.168.10.11", "255.255.255.0", "192.168.10.1",
                     "192.168.20.10")
        cmds = s.drain_commands()
        self.assertEqual([c.argv for c in cmds], [
            ["killall", "-q", "udhcpc"],
            ["ip", "-4", "addr", "flush", "dev", "eth1"],
            ["ip", "addr", "add", "192.168.10.11/24", "dev", "eth1"],
            ["ip", "route", "replace", "default", "via", "192.168.10.1",
             "dev", "eth1"],
            ["tee", "/etc/resolv.conf"],
            ["tee", "/etc/pc-cmd.mode"],
        ])
        self.assertEqual(cmds[4].input, "nameserver 192.168.20.10\n")
        self.assertNotIn("nic1", repr(cmds))
        for c in cmds:  # el llamador los ejecuta (como drain_commands de ios)
            ex.run(c.argv, c.input)

        # 3) ipconfig con IP
        out = s.execute("ipconfig")
        self.assertEqual(out, (
            "\nWindows IP Configuration\n\n"
            "\nEthernet adapter Ethernet:\n\n"
            "   Connection-specific DNS Suffix  . : \n"
            "   Link-local IPv6 Address . . . . . : fe80::ff:fe00:1001%11\n"
            "   IPv4 Address. . . . . . . . . . . : 192.168.10.11\n"
            "   Subnet Mask . . . . . . . . . . . : 255.255.255.0\n"
            "   Default Gateway . . . . . . . . . : 192.168.10.1\n\n"))
        check_hidden(self, out)

        # 4) ping OK
        ex.ping["192.168.10.12"] = "ping_ok.txt"
        out = s.execute("ping 192.168.10.12")
        self.assertEqual(out, (
            "\nPinging 192.168.10.12 with 32 bytes of data:\n"
            + "Reply from 192.168.10.12: bytes=32 time<1ms TTL=64\n" * 4
            + "\nPing statistics for 192.168.10.12:\n"
            "    Packets: Sent = 4, Received = 4, Lost = 0 (0% loss),\n"
            "Approximate round trip times in milli-seconds:\n"
            "    Minimum = 0ms, Maximum = 0ms, Average = 0ms\n\n"))
        pings = [c.argv for c in ex.calls if c.argv[0] == "ping"]
        self.assertEqual(pings[0], ["ping", "-c", "1", "-W", "1", "-s", "32",
                                    "192.168.10.12"])
        self.assertEqual(len(pings), 4)

        # 5) ping sin respuesta
        out = s.execute("ping -n 2 192.168.10.99")
        self.assertEqual(out, (
            "\nPinging 192.168.10.99 with 32 bytes of data:\n"
            "Request timed out.\nRequest timed out.\n"
            "\nPing statistics for 192.168.10.99:\n"
            "    Packets: Sent = 2, Received = 0, Lost = 2 (100% loss),\n\n"))

        # 6) sin cable (eth1 NO-CARRIER): Media disconnected
        ex.addr = "ip_addr_nocarrier.txt"
        out = s.execute("ipconfig")
        self.assertIn("   Media State . . . . . . . . . . . : "
                      "Media disconnected\n", out)
        self.assertNotIn("IPv4 Address", out)
        check_hidden(self, out)
        n_before = len([c for c in ex.calls if c.argv[0] == "ping"])
        out = s.execute("ping -n 2 192.168.10.12")
        self.assertEqual(out.count("PING: transmit failed. General failure."),
                         2)
        self.assertIn("Lost = 2 (100% loss)", out)
        # no se gasta un docker exec en cada eco sin cable
        self.assertEqual(n_before,
                         len([c for c in ex.calls if c.argv[0] == "ping"]))
        out = s.execute("ipconfig /all")
        self.assertIn("Media disconnected", out)
        self.assertIn("Physical Address. . . . . . . . . : 02-00-00-00-10-01",
                      out)

    def test_execute_applies_pending(self):
        s, ex = new_session()
        s.set_static("192.168.10.11", "/24")
        out = s.execute("ipconfig")  # sin drain: execute los aplica antes
        self.assertIn("192.168.10.11", out)
        self.assertEqual(s.drain_commands(), [])
        self.assertIn(Command(["ip", "route", "del", "default"]),
                      ex.calls)
        self.assertEqual(ex.files["/etc/resolv.conf"], "")

    def test_docker_dns_hidden(self):
        s, ex = new_session()
        ex.files["/etc/resolv.conf"] = "nameserver 127.0.0.11\noptions ndots:0\n"
        self.assertEqual(s.get_config()["dns"], [])
        self.assertNotIn("127.0.0.11", s.execute("ipconfig /all"))

    def test_ipconfig_all_static(self):
        s, ex = new_session()
        s.set_static("192.168.10.11", "255.255.255.0", "192.168.10.1",
                     "192.168.20.10")
        out = s.execute("ipconfig /all")
        for line in ("   Host Name . . . . . . . . . . . . : PC1\n",
                     "   Physical Address. . . . . . . . . : "
                     "02-00-00-00-10-01\n",
                     "   DHCP Enabled. . . . . . . . . . . : No\n",
                     "   IPv4 Address. . . . . . . . . . . : "
                     "192.168.10.11(Preferred)\n",
                     "   DNS Servers . . . . . . . . . . . : "
                     "192.168.20.10\n"):
            self.assertIn(line, out)
        check_hidden(self, out)

    def test_get_config_for_unity(self):
        s, ex = new_session()
        s.set_static("192.168.10.11", "255.255.255.0", "192.168.10.1",
                     "192.168.20.10")
        s.apply_pending()
        c = s.get_config()
        self.assertEqual((c["ip"], c["mask"], c["gateway"], c["dns"],
                          c["dhcp"], c["connected"], c["mac"]),
                         ("192.168.10.11", "255.255.255.0", "192.168.10.1",
                          ["192.168.20.10"], False, True,
                          "02:00:00:00:10:01"))


# ==========================================================================
class TestPing(unittest.TestCase):
    def test_ping_t_ctrl_c(self):
        ex = FixtureExecutor()
        ex.addr = "ip_addr_up.txt"
        ex.ping["192.168.10.12"] = "ping_ok.txt"
        holder = {}
        n = [0]

        def fake_sleep(sec):
            n[0] += 1
            if n[0] == 3:
                holder["s"].interrupt()
        s = PCSession("pc1", executor=ex, sleep=fake_sleep)
        holder["s"] = s
        out = s.execute("ping -t 192.168.10.12")
        self.assertEqual(out.count("Reply from"), 3)
        self.assertIn("Sent = 3, Received = 3, Lost = 0 (0% loss)", out)
        self.assertTrue(out.endswith("Control-C\n^C\n"))
        # la siguiente orden ya no esta interrumpida
        out = s.execute("ping -n 1 192.168.10.12")
        self.assertNotIn("Control-C", out)

    def test_ping_hostname_and_times(self):
        s, ex = new_session()
        ex.addr = "ip_addr_up.txt"
        ex.ping["www.redes-vr.lab"] = "ping_name_ok.txt"
        out = s.execute("ping -n 1 www.redes-vr.lab")
        self.assertIn("Pinging www.redes-vr.lab [192.168.20.10] with 32 bytes"
                      " of data:\n", out)
        self.assertIn("Reply from 192.168.20.10: bytes=32 time=2ms TTL=63",
                      out)
        self.assertIn("Minimum = 2ms, Maximum = 2ms, Average = 2ms", out)
        self.assertIn("Ping statistics for 192.168.20.10:", out)

    def test_ping_mixed_stats(self):
        s, ex = new_session()
        ex.addr = "ip_addr_up.txt"
        ex.ping["192.168.20.10"] = ["ping_ok_slow.txt", "ping_timeout.txt",
                                    "ping_ok_slow.txt"]
        out = s.execute("ping -n 3 192.168.20.10")
        self.assertIn("Sent = 3, Received = 2, Lost = 1 (33% loss)", out)
        self.assertIn("Request timed out.", out)

    def test_ping_errors(self):
        s, ex = new_session()
        ex.addr = "ip_addr_up.txt"
        ex.ping["noexiste"] = "ping_bad.txt"
        self.assertEqual(s.execute("ping noexiste"),
                         "Ping request could not find host noexiste. Please "
                         "check the name and try again.\n\n")
        ex.ping["8.8.8.8"] = "ping_unreach.txt"
        out = s.execute("ping -n 1 8.8.8.8")
        self.assertIn("PING: transmit failed. General failure.", out)
        self.assertIn("Bad value for option -n", s.execute("ping -n 0 1.1.1.1"))
        self.assertIn("Usage: ping", s.execute("ping"))
        # sin inyeccion de opciones hacia BusyBox
        self.assertIn("could not find host", s.execute("ping ;reboot"))
        self.assertIn("Bad option", s.execute("ping --help"))

    def test_ping_size_and_timeout(self):
        s, ex = new_session()
        ex.addr = "ip_addr_up.txt"
        ex.ping["192.168.10.12"] = "ping_ok.txt"
        out = s.execute("ping -n 1 -l 64 -w 3000 192.168.10.12")
        self.assertIn("with 64 bytes of data", out)
        self.assertIn("bytes=64", out)
        self.assertIn(["ping", "-c", "1", "-W", "3", "-s", "64",
                       "192.168.10.12"], [c.argv for c in ex.calls])


# ==========================================================================
class TestOtherCommands(unittest.TestCase):
    def test_tracert(self):
        s, ex = new_session()
        ex.addr = "ip_addr_up.txt"
        ex.trace[("192.168.20.10", 1)] = "traceroute_hop1.txt"
        ex.trace[("192.168.20.10", 2)] = "traceroute_hop2.txt"
        out = s.execute("tracert 192.168.20.10")
        self.assertEqual(out, (
            "\nTracing route to 192.168.20.10 over a maximum of 30 hops\n\n"
            "  1    <1 ms    <1 ms    <1 ms  192.168.10.1\n"
            "  2     1 ms    <1 ms     *     192.168.20.10\n"
            "\nTrace complete.\n\n"))
        tr = [c.argv for c in ex.calls if c.argv[0] == "traceroute"]
        self.assertEqual(tr[0], ["traceroute", "-n", "-f", "1", "-m", "1",
                                 "-q", "3", "-w", "1", "192.168.20.10"])
        self.assertEqual(len(tr), 2)

    def test_tracert_timeouts_and_max_hops(self):
        s, ex = new_session()
        ex.trace[("10.9.9.9", 1)] = "traceroute_hop1.txt"
        out = s.execute("tracert -h 3 10.9.9.9")
        self.assertIn("over a maximum of 3 hops", out)
        self.assertEqual(out.count("Request timed out."), 2)
        self.assertIn("Trace complete.", out)
        ex.trace[("noexiste", 1)] = "traceroute_bad.txt"
        self.assertEqual(s.execute("tracert noexiste"),
                         "Unable to resolve target system name noexiste.\n\n")

    def test_tracert_no_cable_and_unreachable(self):
        s, ex = new_session()
        ex.addr = "ip_addr_nocarrier.txt"
        self.assertEqual(s.execute("tracert 192.168.20.13"),
                         "Unable to contact IP driver. General failure.\n\n")
        self.assertFalse([c for c in ex.calls if c.argv[0] == "traceroute"])
        ex.addr = "ip_addr_up.txt"
        ex.trace[("192.168.20.13", 1)] = "traceroute_unreach.txt"
        out = s.execute("tracert 192.168.20.13")
        self.assertIn("  1  192.168.10.11  reports: Destination host "
                      "unreachable.\n\nTrace complete.", out)
        self.assertTrue(P.parse_traceroute(fx("traceroute_unreach.txt"))
                        ["hops"][1]["unreach"])

    def test_nslookup(self):
        s, ex = new_session()
        out = s.execute("nslookup www.redes-vr.lab")
        self.assertEqual(out, ("Server:  UnKnown\nAddress:  192.168.20.10\n\n"
                               "Non-authoritative answer:\n"
                               "Name:    www.redes-vr.lab\n"
                               "Address:  192.168.20.10\n\n"))
        ex.nslookup = "nslookup_ok.txt"
        out = s.execute("nslookup example.com 8.8.8.8")
        self.assertIn("Addresses:  93.184.215.14\n          2606:", out)
        ex.nslookup = "nslookup_nx.txt"
        self.assertIn("*** UnKnown can't find nada.lab: Non-existent domain",
                      s.execute("nslookup nada.lab"))
        ex.nslookup = "nslookup_timeout.txt"
        ex.files["/etc/resolv.conf"] = "nameserver 192.168.20.10\n"
        out = s.execute("nslookup www.redes-vr.lab")
        self.assertIn("DNS request timed out.", out)
        self.assertIn("Address:  192.168.20.10", out)

    def test_nslookup_without_extended_options(self):
        s, ex = new_session()
        seq = ["nslookup_badopt.txt", "nslookup_lab.txt"]
        orig = ex.run

        def run(argv, input=None):
            if argv[0] == "nslookup":
                ex.nslookup = seq.pop(0)
            return orig(argv, input)
        ex.run = run
        out = s.execute("nslookup www.redes-vr.lab")
        self.assertIn("Address:  192.168.20.10\n\n", out)
        ns = [c.argv for c in ex.calls if c.argv[0] == "nslookup"]
        self.assertEqual(ns, [["nslookup", "-timeout=2", "-retry=1",
                               "www.redes-vr.lab"],
                              ["nslookup", "www.redes-vr.lab"]])

    def test_arp(self):
        s, ex = new_session()
        ex.addr = "ip_addr_up.txt"
        out = s.execute("arp -a")
        self.assertEqual(out, (
            "\nInterface: 192.168.10.11 --- 0xb\n"
            "  Internet Address      Physical Address      Type\n"
            "  192.168.10.12         02-00-00-00-10-02     dynamic\n"
            "  192.168.10.1          02-00-00-00-00-01     dynamic\n\n"))
        ex.neigh = "ip_neigh_dev.txt"
        out = s.execute("arp -a")
        self.assertNotIn("172.20.20.1", out)
        self.assertNotIn("192.168.10.13", out)
        ex.neigh = "ip_addr_missing.txt"
        self.assertEqual(s.execute("arp -a"), "No ARP Entries Found.\n\n")
        s.execute("arp -d")
        self.assertIn(["ip", "neigh", "flush", "dev", "eth1"],
                      [c.argv for c in ex.calls])

    def test_netstat_hides_management(self):
        s, ex = new_session()
        ex.addr = "ip_addr_up.txt"
        out = s.execute("netstat")
        self.assertIn("  TCP    192.168.10.11:49812    192.168.20.10:80"
                      "       ESTABLISHED", out)
        check_hidden(self, out)

    def test_misc(self):
        s, ex = new_session()
        self.assertEqual(s.execute("foo"), "Invalid Command.\n\n")
        self.assertEqual(s.execute(""), "")
        self.assertIn("Available Commands", s.execute("help"))
        self.assertEqual(s.execute("?"), s.execute("help"))
        self.assertEqual(s.execute("cls"), CLEAR_SCREEN)
        self.assertIn("Windows IP Configuration", s.execute("IPCONFIG"))
        self.assertIn("Error: unrecognized", s.execute("ipconfig /foo"))
        self.assertIn("flushed", s.execute("ipconfig /flushdns"))
        self.assertEqual(s.execute("hostname"), "PC1\n\n")
        s.execute("exit")
        self.assertTrue(s.closed)


# ==========================================================================
class TestDhcp(unittest.TestCase):
    def test_release_renew_static(self):
        s, ex = new_session()
        for opt in ("/release", "/renew"):
            self.assertIn("no adapter is in the state permissible",
                          s.execute("ipconfig " + opt))

    def test_set_dhcp_and_renew(self):
        s, ex = new_session()
        s.set_dhcp(request=False)
        cmds = s.drain_commands()
        self.assertEqual(cmds[-1], Command(["tee", "/etc/pc-cmd.mode"],
                                           "dhcp\n"))
        for c in cmds:
            ex.run(c.argv, c.input)
        out = s.execute("ipconfig /renew")
        self.assertIn("unable to\ncontact your DHCP server", out)
        ex.udhcpc = "udhcpc_ok.txt"
        out = s.execute("ipconfig /renew")
        self.assertIn("IPv4 Address. . . . . . . . . . . : 192.168.10.11",
                      out)
        self.assertIn(["udhcpc", "-i", "eth1", "-f", "-n", "-q", "-t", "8",
                       "-T", "2", "-x", "hostname:pc1"], [c.argv for c in ex.calls])
        self.assertIn("DHCP Enabled. . . . . . . . . . . : Yes",
                      s.execute("ipconfig /all"))
        s.execute("ipconfig /release")
        self.assertIn(["ip", "-4", "addr", "flush", "dev", "eth1"],
                      [c.argv for c in ex.calls])
        ex.addr = "ip_addr_nocarrier.txt"
        self.assertIn("media\ndisconnected", s.execute("ipconfig /renew"))


# ==========================================================================
class TestAsyncAndExecutor(unittest.TestCase):
    def test_execute_async_streams(self):
        s, ex = new_session()
        ex.addr = "ip_addr_up.txt"
        ex.ping["192.168.10.12"] = "ping_ok.txt"
        chunks = []

        async def write(t):
            chunks.append(t)

        async def go():
            return await s.execute_async("ping -n 2 192.168.10.12", write)
        out = asyncio.run(go())
        self.assertEqual("".join(chunks), out)
        self.assertGreater(len(chunks), 3)  # salio por partes (streaming)

    def test_async_interrupt_real_sleep(self):
        ex = FixtureExecutor()
        ex.addr = "ip_addr_up.txt"
        ex.ping["192.168.10.12"] = "ping_ok.txt"
        s = PCSession("pc1", executor=ex, ping_interval=0.2)

        async def go():
            task = asyncio.ensure_future(
                s.execute_async("ping -t 192.168.10.12"))
            await asyncio.sleep(0.5)
            s.interrupt()
            return await task
        out = asyncio.run(go())
        self.assertTrue(out.endswith("Control-C\n^C\n"))
        self.assertGreaterEqual(out.count("Reply from"), 2)

    def test_docker_executor_argv(self):
        d = DockerExecExecutor("clab-redes-vr-pc1")
        self.assertEqual(d._argv(["ip", "addr"], False),
                         ["docker", "exec", "clab-redes-vr-pc1", "ip",
                          "addr"])
        self.assertEqual(d._argv(["tee", "/x"], True)[:3],
                         ["docker", "exec", "-i"])
        for bad in ("pc1; rm -rf /", "-it", "", "a b"):
            with self.assertRaises(ValueError):
                DockerExecExecutor(bad)
        with self.assertRaises(ValueError):
            PCSession("pc1;x")


# ==========================================================================
class TestSimulated(unittest.TestCase):
    def test_simulated_end_to_end(self):
        sim = SimulatedExecutor(1)
        s = PCSession("pc1", executor=sim, sleep=lambda x: None)
        s.set_static("192.168.10.11", "255.255.255.0", "192.168.10.1",
                     "192.168.20.10")
        self.assertIn("Reply from 192.168.10.12", s.execute("ping -n 1 "
                                                             "192.168.10.12"))
        self.assertIn("Request timed out", s.execute("ping -n 1 "
                                                      "192.168.10.99"))
        self.assertIn("Trace complete", s.execute("tracert www.redes-vr.lab"))
        sim.connected = False
        out = s.execute("ipconfig")
        self.assertIn("Media disconnected", out)
        sim.connected = True
        sim.dhcp_pool = ("192.168.10.100", 24, "192.168.10.1",
                         "192.168.20.10")
        s.set_dhcp()
        c = s.get_config()
        self.assertEqual((c["ip"], c["dhcp"]), ("192.168.10.100", True))
        for line in ("ipconfig", "ipconfig /all", "arp -a", "netstat",
                     "tracert 192.168.20.10", "nslookup www.redes-vr.lab"):
            check_hidden(self, s.execute(line))


if __name__ == "__main__":
    unittest.main()
