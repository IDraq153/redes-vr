"""Consola IOS por TCP sin Docker: mls1, paginación '--More--' (switch y router).

    CONSOLE_TEST=1 python3 -m unittest tests_console.test_console_ios -v
"""
import asyncio
import os
import sys
import tempfile
import unittest
from pathlib import Path

BASE = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, BASE)
os.environ.setdefault("CONSOLE_TEST", "1")

import console_server as cs          # noqa: E402

MORE = b" --More-- "


async def no_docker(self, cmd, timeout=None):
    return (1, "", "sin docker")


async def no_apply(self):
    self.session.drain_commands()


class Client:
    def __init__(self, r, w):
        self.r, self.w, self.data = r, w, b""

    async def send(self, text):
        self.w.write(text.encode())
        await self.w.drain()

    async def until(self, token, timeout=5.0):
        async def loop():
            while token not in self.data:
                chunk = await self.r.read(4096)
                if not chunk:
                    raise EOFError(self.data)
                self.data += chunk
        await asyncio.wait_for(loop(), timeout)
        i = self.data.index(token) + len(token)
        got, self.data = self.data[:i], self.data[i:]
        return got


class IOSConsoleTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.orig = (cs.STATE_DIR, cs.IOSDevice.docker, cs.IOSDevice.apply_pending)
        cs.STATE_DIR = Path(self.tmp.name)
        cs.IOSDevice.docker, cs.IOSDevice.apply_pending = no_docker, no_apply
        cs.DEVICES.clear()

    def tearDown(self):
        cs.STATE_DIR, cs.IOSDevice.docker, cs.IOSDevice.apply_pending = self.orig
        cs.DEVICES.clear()
        self.tmp.cleanup()

    def run_client(self, hello, body):
        async def go():
            server = await asyncio.start_server(cs.handle, "127.0.0.1", 0)
            r, w = await asyncio.open_connection("127.0.0.1", server.sockets[0].getsockname()[1])
            c = Client(r, w)
            try:
                await c.send(hello + "\n")
                await c.until(b"Press RETURN to get started!\r\n")
                await c.send("\r")
                await c.until(b">")
                await c.send("enable\r")
                await c.until(b"#")
                return await body(c)
            finally:
                w.close()
                server.close()
                await server.wait_closed()
        return asyncio.run(go())

    def test_more_space_enter_quit(self):
        async def body(c):
            await c.send("show running-config\r\n")
            first = await c.until(MORE)
            self.assertEqual(first.count(b"\r\n"), 10)          # eco + 9 líneas (filas 10)
            await c.send(" ")
            page = await c.until(MORE)
            self.assertTrue(page.startswith(cs.ERASE.encode()))
            self.assertEqual(page.count(b"\r\n"), 9)
            await c.send("\r\n")                                # Enter = una línea
            line = await c.until(MORE)
            self.assertEqual(line.count(b"\r\n"), 1)
            await c.send("q")
            end = await c.until(b"Switch#")
            self.assertEqual(end, (cs.ERASE + "Switch#").encode())
            await c.send("show clock\r")
            self.assertIn(b"UTC", await c.until(b"Switch#"))
        self.run_client("sw1 80 10", body)

    def test_terminal_length_zero_and_no_size(self):
        async def body(c):
            await c.send("terminal length 0\r")
            await c.until(b"Switch#")
            await c.send("show running-config\r")
            out = await c.until(b"Switch#")
            self.assertNotIn(MORE, out)
            self.assertIn(b"end", out)
        self.run_client("sw1 80 10", body)

        async def plain(c):
            await c.send("show running-config\r")
            self.assertNotIn(MORE, await c.until(b"Switch#"))
        self.run_client("sw1", plain)

    def test_router_pages_too(self):
        async def body(c):
            await c.send("show running-config\r")
            await c.until(MORE)
            await c.send("q")
            await c.until(b"#")
            await c.send("term len 0\r")
            await c.until(b"#")
            await c.send("show running-config\r")
            self.assertNotIn(MORE, await c.until(b"#"))
        self.run_client("ra1 80 10", body)

    def test_mls_console_and_link_notice(self):
        async def body(c):
            await c.send("show version\r")
            await c.until(MORE)
            await c.send("q")
            await c.until(b"Switch#")
            self.assertEqual(cs.DEVICES["mls1"].session.model, "3560")
            self.assertTrue(cs.DEVICES["mls1"].session.ask_save_on_reload)
        self.run_client("mls1 80 12", body)
        self.assertTrue(cs.LINK_RE.fullmatch("link mls1 eth3 up"))


if __name__ == "__main__":
    unittest.main()
