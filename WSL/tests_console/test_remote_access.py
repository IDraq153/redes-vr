"""telnet/ssh, Ctrl+Shift+6, avisos de kernel y piezas de netsvc (sin Docker).

    CONSOLE_TEST=1 python3 -m unittest tests_console.test_remote_access -v

El transporte real (nc entre contenedores) se sustituye: parse_check devuelve el destino.
"""
import asyncio
import unittest
from unittest import mock

from tests_console.test_console_ios import Client, IOSConsoleTest, cs
from tests_console.test_console_pc import fake_executor
from ios_common import netsvc
from ios_router.backend import LinuxRouterBackend
from ios_router.interfaces import InterfaceMap
from ios_router.session import IOSRouterSession
import kernel_check


def found(node):
    return lambda text: {"node": node, "source": "192.168.10.10", "error": None}


class RemoteTest(IOSConsoleTest):
    def setUp(self):
        super().setUp()
        self.pc = cs.pc_executor
        cs.pc_executor = fake_executor

    def tearDown(self):
        cs.pc_executor = self.pc
        super().tearDown()

    def serve(self, body):
        async def go():
            server = await asyncio.start_server(cs.handle, "127.0.0.1", 0)
            writers = []

            async def open_(node):
                r, w = await asyncio.open_connection("127.0.0.1", server.sockets[0].getsockname()[1])
                writers.append(w)
                c = Client(r, w)
                await c.send(node + "\n")
                if node.startswith("pc"):
                    await c.until(b"C:\\>")
                else:
                    await c.until(b"started!\r\n")
                    await c.send("\r")
                    await c.until(b">")
                return c
            try:
                await body(open_)
            finally:
                for w in writers:
                    w.close()
                server.close()
                await server.wait_closed()
        asyncio.run(go())

    async def config(self, c, *lines):
        for line in ("enable", "configure terminal") + lines + ("end",):
            await c.send(line + "\r")
            await c.until(b"#" if line != "enable" else b"#")

    def test_telnet_from_pc_login_and_exit(self):
        async def body(open_):
            await self.config(await open_("ra1"), "hostname RA1", "enable secret class",
                              "username admin secret cisco123", "line vty 0 4", "login local", "exit")
            pc = await open_("pc1")
            with mock.patch.object(netsvc, "parse_check", found("ra1")):
                await pc.send("telnet 192.168.10.1\r")
                await pc.until(b"Username: ")
                await pc.send("admin\r")
                await pc.until(b"Password: ")
                await pc.send("cisco123\r")
                out = await pc.until(b"RA1>")
                self.assertNotIn(b"cisco123", out)
                await pc.send("enable\r")
                await pc.until(b"Password: ")
                await pc.send("class\r")
                await pc.until(b"RA1#")
                await pc.send("show users\r")
                self.assertIn(b"vty 0", await pc.until(b"RA1#"))
                await pc.send("exit\r")
                await pc.until(b"closed by foreign host]")
                await pc.until(b"C:\\>")
        self.serve(body)

    def test_switch_psec_sync_with_fake_docker(self):
        """console_server: detecta el backend, sondea y avisa (una vez) de un comando fallido."""
        dev = cs.SwitchDevice("sw9")
        for line in ("enable", "configure terminal", "interface fa0/5", "switchport mode access",
                     "switchport port-security", "end"):
            dev.session.execute(line)
        dev.session.drain_commands()
        state = ("##link\n5: eth5: <UP> mtu 1500 master br0\n    learning on locked off mab off\n##fdb\n")

        async def fake(cmd, timeout=None):
            return (0, "lock\n" if "rvr_probe" in cmd[-1] else state, "")

        async def fail(cmds, timeout=None):
            return [(2, "", "Operation not supported") for _ in cmds]
        dev.docker, dev.executor.run_async, dev.session.executor = fake, fail, None

        async def go():
            return await dev.psec_sync(), await dev.psec_sync()
        first, second = asyncio.run(go())
        self.assertIn("locked on mab on", first)
        self.assertIn("Operation not supported", first)
        self.assertEqual(second, "")

    def test_refused_and_no_password(self):
        async def body(open_):
            await self.config(await open_("ra1"), "hostname RA1")
            pc = await open_("pc1")
            with mock.patch.object(netsvc, "parse_check",
                                   lambda t: {"node": None, "source": None, "error": "refused"}):
                await pc.send("telnet 192.168.10.1\r")
                await pc.until(b"% Connection refused by remote host")
            with mock.patch.object(netsvc, "parse_check", found("ra1")):
                await pc.send("telnet 192.168.10.1\r")
                await pc.until(b"Password required, but none set")
                await pc.until(b"C:\\>")
        self.serve(body)

    def test_ctrl_shift_6_aborts_job(self):
        async def slow(dev, console):
            if console.s.take_job():
                await asyncio.sleep(60)
            return ""

        async def body(open_):
            c = await open_("ra1")
            await c.send("enable\r")
            await c.until(b"#")
            with mock.patch.object(cs.RouterDevice, "after_command", slow):
                await c.send("ping 10.0.0.1\r")
                await asyncio.sleep(0.2)
                await c.send("\x1e")
                await c.until(b"Router#", timeout=3)
                await c.send("show clock\r")
                self.assertIn(b"UTC", await c.until(b"Router#"))
        self.serve(body)


class UnitTest(unittest.TestCase):
    def test_vty_ports(self):
        running = {"lines": {"vty0_4": {"transport": None}}, "domain_name": None, "users": {}}
        self.assertEqual(netsvc.vty_ports(running, 0), [23])
        running.update(domain_name="lab", users={"a": 1})
        self.assertEqual(netsvc.vty_ports(running, 1024), [22, 23])
        running["lines"]["vty0_4"]["transport"] = "ssh"
        self.assertEqual(netsvc.vty_ports(running, 1024), [22])

    def test_parse_check(self):
        ok = netsvc.parse_check("x src 10.0.0.2 \nREDESVR-VTY ra1\nrc=0")
        self.assertEqual((ok["node"], ok["source"]), ("ra1", "10.0.0.2"))
        for text, err in (("nc: Connection refused\nrc=1", "refused"),
                          ("nc: Network is unreachable\nrc=1", "unreachable"),
                          ("\nrc=124", "timeout"), ("HTTP\nrc=0", "refused")):
            self.assertEqual(netsvc.parse_check(text)["error"], err, text)

    def test_parse_check_busybox_nc(self):
        route = "192.168.10.1 dev eth1 src 192.168.10.11 uid 0\n"
        for tail, err in (("\nrc=1", "refused"), ("nc: timed out\nrc=1", "timeout"),
                          ("\nrc=124", "timeout"), ("\nrc=143", "timeout")):
            self.assertEqual(netsvc.parse_check(route + tail)["error"], err, tail)
        self.assertEqual(netsvc.parse_check("\nrc=1")["error"], "refused")

    def test_syslog_and_ntp_text(self):
        msg = netsvc.syslog_message("R1", "*10:00:00.000", "%LINK-3-UPDOWN: x")
        self.assertEqual(msg, "<187>R1: *10:00:00.000: %LINK-3-UPDOWN: x")
        got = netsvc.parse_ntp("##10.0.0.1\nntpd: reply from 10.0.0.1: offset:+0.000012 delay:0.000345 "
                               "status:0x24 strat:1 refid:x\n##10.0.0.2\nntpd: timed out")
        self.assertEqual(list(got), ["10.0.0.1"])
        self.assertIn("synchronized, stratum 2", netsvc.ntp_status(["10.0.0.1"], got))
        self.assertIn("unsynchronized", netsvc.ntp_status(["10.0.0.2"], got))

    def test_kernel_warnings(self):
        out = kernel_check.warnings_for("channel-group 1 mode active", {"bonding"})
        self.assertIn("EtherChannel", "".join(out))
        self.assertFalse(kernel_check.warnings_for("channel-group 1 mode active", set()))

    def test_router_shutdown_drops_cable(self):
        backend = LinuxRouterBackend(InterfaceMap(ports=4, cable_prefix="nic"))
        s = IOSRouterSession("ra1", backend=backend)
        s.link_aware = False             # como si hubiera cable en todos los puertos
        for line in ("enable", "configure terminal", "interface g0/0", "no shutdown"):
            s.execute(line)
        s.drain_commands()
        s.execute("shutdown")
        cmds = [" ".join(getattr(c, "argv", c)) for c in s.drain_commands()]
        self.assertIn("ip link set dev nic1 down", cmds)
        s.execute("no shutdown")
        cmds = [" ".join(getattr(c, "argv", c)) for c in s.drain_commands()]
        self.assertIn("ip link set dev nic1 up", cmds)


for _name in [n for n in dir(IOSConsoleTest) if n.startswith("test_")]:
    setattr(RemoteTest, _name, None)     # que no se repitan aquí las pruebas heredadas
del IOSConsoleTest

if __name__ == "__main__":
    unittest.main()
