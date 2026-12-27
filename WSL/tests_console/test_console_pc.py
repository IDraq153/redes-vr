"""Pruebas TCP de la consola de las laptops (hito 6.5) sin Docker.

    cd ~/redes-vr && CONSOLE_TEST=1 python3 -m unittest tests_console.test_console_pc -v

Levanta console_server.handle en un puerto libre y cambia el ejecutor de las
PCs por pc_cmd.SimulatedExecutor (laptop falsa con IP 192.168.10.11/24).
"""
import asyncio
import os
import sys
import unittest

BASE = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, BASE)
os.environ.setdefault("CONSOLE_TEST", "1")

import console_server as cs          # noqa: E402
from pc_cmd import SimulatedExecutor  # noqa: E402

PROMPT = b"C:\\>"


def fake_executor(node):
    sim = SimulatedExecutor(int(node[2:]))
    sim.ipv4 = [("192.168.10.%d" % (10 + int(node[2:])), 24)]
    sim.gateway = "192.168.10.1"
    return sim


class Client(object):
    def __init__(self, reader, writer):
        self.r, self.w, self.data = reader, writer, b""

    async def send(self, text):
        self.w.write(text.encode())
        await self.w.drain()

    async def until(self, token, timeout=8.0):
        """Lee hasta que aparezca `token` despues de lo ya consumido."""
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


class TestPCConsole(unittest.TestCase):
    def setUp(self):
        self._orig = cs.pc_executor
        cs.pc_executor = fake_executor

    def tearDown(self):
        cs.pc_executor = self._orig

    def run_client(self, coro_fn):
        async def go():
            server = await asyncio.start_server(cs.handle, "127.0.0.1", 0)
            port = server.sockets[0].getsockname()[1]
            r, w = await asyncio.open_connection("127.0.0.1", port)
            c = Client(r, w)
            try:
                await c.send("pc1 80 24\n")
                await c.until(PROMPT)
                return await coro_fn(c)
            finally:
                w.close()
                server.close()
                await server.wait_closed()
        return asyncio.run(go())

    def test_banner_echo_ipconfig_crlf(self):
        async def body(c):
            await c.send("ipconfig\r")
            return await c.until(PROMPT)
        out = self.run_client(body)
        self.assertTrue(out.startswith(b"ipconfig\r\n"))             # eco + Enter
        self.assertIn(b"IPv4 Address. . . . . . . . . . . : 192.168.10.11\r\n", out)
        self.assertNotIn(b"eth1", out)
        self.assertEqual(out.count(b"\n"), out.count(b"\r\n"))        # nunca \n suelto

    def test_backspace_history_invalid(self):
        async def body(c):
            await c.send("fooo\x7f\r")
            a = await c.until(PROMPT)
            await c.send("\x1b[A")                                     # flecha arriba
            b = await c.until(b"foo")
            await c.send("\r")
            await c.until(PROMPT)
            await c.send("abc\x03")                                    # Ctrl+C sin comando
            d = await c.until(PROMPT)
            return a, b, d
        a, b, d = self.run_client(body)
        self.assertIn(b"\b \b", a)
        self.assertIn(b"Invalid Command.", a)
        self.assertIn(b"C:\\>foo", b)
        self.assertIn(b"abc^C\r\n", d)

    def test_ping_t_ctrl_c(self):
        async def body(c):
            await c.send("ping -t 192.168.10.12\r")
            await c.until(b"Reply from")
            await c.send("xyz")                                        # ignorado mientras corre
            await asyncio.sleep(1.3)
            await c.send("\x03")
            out = await c.until(PROMPT)
            await c.send("hostname\r")                                 # la consola sigue viva
            out2 = await c.until(PROMPT)
            return out, out2
        out, out2 = self.run_client(body)
        self.assertIn(b"Control-C\r\n^C\r\n", out)
        self.assertIn(b"Packets: Sent = ", out)
        self.assertNotIn(b"xyz", out)
        self.assertIn(b"PC1", out2)

    def test_static_from_session_and_exit(self):
        async def body(c):
            await c.send("ping -n 1 192.168.10.99\r")
            a = await c.until(PROMPT)
            await c.send("exit\r")
            rest = await asyncio.wait_for(c.r.read(), 5)               # el servidor cierra
            return a, rest
        a, rest = self.run_client(body)
        self.assertIn(b"Request timed out.", a)
        self.assertNotIn(PROMPT, rest)

    def test_invalid_node_and_shell_flag(self):
        self.assertTrue(cs.PC_RE.fullmatch("pc10"))
        self.assertFalse(cs.PC_RE.fullmatch("pc"))
        self.assertTrue(cs.SWITCH_RE.fullmatch("sw2"))


if __name__ == "__main__":
    unittest.main()
