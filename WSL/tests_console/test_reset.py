"""POST /reset (reset_lab.py): deja el laboratorio de fábrica sin redeploy.

Docker es SIMULADO (cada contenedor = una carpeta; el guion de limpieza se ejecuta con sh
de verdad sobre ella). Las sesiones IOS, el estado en disco y console_server (TCP) son reales.
    CONSOLE_TEST=1 python3 -m unittest tests_console.test_reset -v
"""
import asyncio
import fcntl
import json
import os
import socket
import subprocess
import sys
import tempfile
import threading
import time
import unittest
from pathlib import Path

BASE = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(BASE))
os.environ.setdefault("CONSOLE_TEST", "1")

import bridge_api as api              # noqa: E402
import console_server as cs           # noqa: E402
import energia                        # noqa: E402
import reset_lab                      # noqa: E402
from ios_sim.session import IOSSession               # noqa: E402
from ios_router import IOSRouterSession              # noqa: E402

TOPO = BASE / "redes-vr.clab.yml"
NODOS = energia.nodos_topologia(TOPO)
SUCIO_SW = ("enable", "configure terminal", "hostname SUCIO", "vlan 10", "name VENTAS", "exit",
            "enable secret clave123", "interface fa0/1", "switchport mode access",
            "switchport access vlan 10", "end", "write")
SUCIO_R = ("enable", "configure terminal", "hostname SUCIO", "enable secret clave123",
           "interface g0/0", "ip address 10.0.0.1 255.255.255.0", "no shutdown", "exit",
           "access-list 1 permit any", "ip dhcp pool LAN", "network 10.0.0.0 255.255.255.0", "exit",
           "router ospf 1", "network 10.0.0.0 0.0.0.255 area 0", "end", "write")


class Lab:
    """docker y containerlab falsos con estado."""

    def __init__(self, root):
        self.root = root
        self.running = {n: n not in energia.RESERVA for n in NODOS}
        self.veth = {}                # (nodo, iface) -> (nodo, iface)
        self.ips = {}                 # nodo -> [ip]
        self.stops, self.fail_stop = [], set()
        self.down = False
        for n in NODOS:
            for d in ("tmp", "etc/frr", "etc/redesvr", "var/log", "var/run"):
                (root / n / d).mkdir(parents=True)

    def f(self, n, path):
        return self.root / n / path.lstrip("/")

    def __call__(self, cmd, timeout=20):
        def node(x):
            return x.split(":")[0][len("clab-redes-vr-"):]
        if self.down:
            return 1, "", "Cannot connect to the Docker daemon"
        if cmd[:2] == ["docker", "ps"]:
            return 0, "\n".join("clab-redes-vr-" + n for n in self.running), ""
        if cmd[:2] == ["docker", "inspect"]:
            n = node(cmd[-1])
            return (0, str(self.running[n]).lower(), "") if n in self.running else (1, "", "no")
        if cmd[:2] == ["docker", "stop"]:
            n = node(cmd[-1])
            if n in self.fail_stop:
                return 1, "", "no quiere parar"
            self.stops.append(n)
            self.running[n] = False
            self.ips.pop(n, None)                              # netns nueva
            for end in [e for e in self.veth if e[0] == n]:
                self.veth.pop(self.veth.pop(end, None), None)
            return 0, "", ""
        if cmd[:2] == ["docker", "start"]:
            n = node(cmd[-1])
            self.running[n] = True
            if n.startswith("pc") and not self.f(n, "/etc/pc-cmd.mode").exists():
                self.f(n, "/etc/resolv.conf").write_text("")   # como pc-mac.sh
            return 0, "", ""
        if cmd[:2] == ["docker", "exec"]:
            n = node(cmd[2])
            if not self.running[n]:
                return 1, "", "not running"
            if cmd[3] == "cat":
                return (0, "up", "") if (n, cmd[4].split("/")[4]) in self.veth else (1, "", "")
            if cmd[3:5] == ["sh", "-c"] and "frr.conf" in cmd[5]:
                guion = cmd[5]
                for d in ("/tmp", "/etc", "/var"):
                    guion = guion.replace(" %s/" % d, " %s%s/" % (self.root / n, d))
                p = subprocess.run(["sh", "-c", guion], capture_output=True, text=True)
                return p.returncode, p.stdout, p.stderr
            return 0, "", ""
        if cmd[:4] == ["containerlab", "tools", "veth", "create"]:
            a, b = ((node(x), x.split(":")[1]) for x in (cmd[5], cmd[7]))
            self.veth[a], self.veth[b] = b, a
            return 0, "", ""
        raise AssertionError(cmd)


class Base(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.dir = Path(self.tmp.name)
        self.orig = (api.run, api.notify_switches, api.notify_console, api.STATE_FILE,
                     api.CONSOLE_STATE, energia.ARRANQUE, api.FRR_WAIT, os.environ.get("POWER_STATE"))
        os.environ["POWER_STATE"] = str(self.dir / "power_state.json")
        self.state = self.dir / "ios_state"
        self.state.mkdir()
        self.lab = Lab(self.dir / "nodos")
        api.run = self.lab
        self.avisos = []
        api.notify_console = lambda m: self.avisos.append(m)
        api.notify_switches = lambda link, up: None
        api.STATE_FILE = self.dir / "bridge_links.json"
        api.CONSOLE_STATE = self.state
        api.FRR_WAIT = 0
        energia.ARRANQUE = 0.05
        api.links.clear()
        api.sampler.reset()
        api.verify_pending = False
        api.reinicio = reset_lab.Reinicio(api)

    def tearDown(self):
        (api.run, api.notify_switches, api.notify_console, api.STATE_FILE,
         api.CONSOLE_STATE, energia.ARRANQUE, api.FRR_WAIT, env) = self.orig
        if env is None:
            os.environ.pop("POWER_STATE", None)
        else:
            os.environ["POWER_STATE"] = env
        api.links.clear()
        api.sampler.reset()
        api.reinicio = reset_lab.Reinicio(api)
        self.tmp.cleanup()

    def ensuciar(self):
        for n in ("sw1", "sw2", "mls1", "sw3"):
            s = IOSSession(n, store=str(self.state))
            for line in SUCIO_SW:
                s.execute(line)
        for n in ("r1", "ra1", "r2", "r3"):
            s = IOSRouterSession(n, store=str(self.state))
            for line in SUCIO_R:
                s.execute(line)
        api.route("POST", ["devices", "sw3", "power"], {"on": True})
        api.route("POST", ["devices", "sw1", "power"], {"on": False})
        for cid, a, ai, b, bi in (("c1", "pc1", "nic1", "sw2", "eth1"),
                                  ("c2", "ra1", "eth1", "sw2", "eth2"),
                                  ("c3", "sw3", "eth1", "sw4", "eth1")):
            api.route("POST", ["links"], {"cableId": cid, "a": {"node": a, "iface": ai},
                                          "b": {"node": b, "iface": bi}})
        self.lab.ips["pc1"] = ["192.168.10.11/24"]
        for n, path, text in (("pc1", "/etc/pc-cmd.mode", "static"),
                              ("pc1", "/etc/resolv.conf", "nameserver 9.9.9.9\n"),
                              ("srv2", "/etc/redesvr/red", "192.168.30.20/24 192.168.30.1\n"),
                              ("srv1", "/tmp/dnsmasq.leases", "x\n"),
                              ("srv1", "/var/log/remote.log", "x\n"),
                              ("r1", "/etc/frr/frr.conf", "hostname r1\nrouter ospf\n!\n"),
                              ("ra1", "/tmp/.ios_router_boot", ""),
                              ("mls1", "/tmp/rvr/ka.conf", "x"),
                              ("r1", "/etc/frr/zebra.conf", "ip route 0.0.0.0/0 10.0.0.2\n"),
                              ("r1", "/etc/frr/staticd.conf", "ip route 10.9.0.0/24 10.0.0.2\n"),
                              ("ra1", "/etc/frr/mgmtd.conf", "hostname SUCIO\n")):
            p = self.lab.f(n, path)
            p.parent.mkdir(parents=True, exist_ok=True)
            p.write_text(text)

    def reiniciar(self):
        code, st = api.route("POST", ["reset"], {})
        self.assertEqual(code, 202)
        api.reinicio.thread.join(30)
        return api.route("GET", ["reset"], {})[1]

    def assert_fabrica(self):
        for n in NODOS:
            if energia.NODO_RE.match(n):
                self.assertEqual(energia.estado(n), "off" if n in energia.RESERVA else "on", n)
            self.assertEqual(self.lab.running[n], n not in energia.RESERVA, n)
        self.assertEqual(api.links, {})
        self.assertEqual(json.loads(api.STATE_FILE.read_text())["links"], {})
        self.assertEqual(self.lab.veth, {})
        self.assertEqual(self.lab.ips, {})
        self.assertEqual(list(self.state.iterdir()), [])
        for n, path in (("pc1", "/etc/pc-cmd.mode"), ("srv2", "/etc/redesvr/red"),
                        ("srv1", "/tmp/dnsmasq.leases"), ("srv1", "/var/log/remote.log"),
                        ("ra1", "/tmp/.ios_router_boot"), ("mls1", "/tmp/rvr/ka.conf")):
            self.assertFalse(self.lab.f(n, path).exists(), (n, path))
        self.assertEqual(self.lab.f("pc1", "/etc/resolv.conf").read_text(), "")
        frr = self.lab.f("r1", "/etc/frr/frr.conf")
        self.assertEqual(frr.read_text() if frr.exists() else "", "")
        for n, f in (("r1", "zebra"), ("r1", "staticd"), ("ra1", "mgmtd")):
            conf = self.lab.f(n, f"/etc/frr/{f}.conf")
            self.assertEqual(conf.read_text() if conf.exists() else "", "", (n, f))
        self.assertFalse(api.reinicio.marca.exists())


class TestReset(Base):
    def test_queda_de_fabrica_y_no_reaparece(self):
        self.ensuciar()
        self.assertTrue(list(self.state.glob("*.json")))
        st = self.reiniciar()
        self.assertEqual((st["estado"], st["ok"], st["fallos"], st["progreso"]), ("listo", True, [], 100))
        self.assert_fabrica()
        copia = Path(st["respaldo"])
        self.assertEqual(json.loads((copia / "ios_state" / "sw2.json").read_text())["startup"]["hostname"],
                         "SUCIO")
        self.assertEqual(sorted(json.loads((copia / "bridge_links.json").read_text())["links"]),
                         ["c1", "c2", "c3"])
        self.assertTrue((copia / "power_state.json").exists())
        # arranque nuevo: aplicar energía, releer cables y abrir sesiones
        energia.aplicar(NODOS, self.state, lambda a, timeout=30: self.lab(["docker", *a]))
        self.assertEqual(api.load_links(), {})
        for n in ("sw1", "sw2", "mls1", "sw3", "r1", "ra1", "r2", "r3"):
            es_sw = energia.SWITCH_RE.match(n)
            s = (IOSSession if es_sw else IOSRouterSession)(n, store=str(self.state))
            self.assertEqual(s.running["hostname"], "Switch" if es_sw else "Router", n)
            self.assertFalse(s.startup, n)
            self.assertNotIn("SUCIO", json.dumps(s.running))
            self.assertFalse(s.running.get("ospf"), n)
            self.assertFalse(s.running.get("acls"), n)

    def test_de_fabrica_igual_a_recien_instalado(self):
        nuevo = self.dir / "nuevo"
        antes = IOSSession("sw1", store=str(nuevo)).running
        self.ensuciar()
        self.reiniciar()
        self.assertEqual(IOSSession("sw1", store=str(self.state)).running, antes)

    def test_dos_veces_seguidas(self):
        self.assertTrue(self.reiniciar()["ok"])
        self.assertTrue(self.reiniciar()["ok"])
        self.assert_fabrica()

    def test_uno_a_la_vez_y_bloquea_cambios(self):
        suelta = threading.Event()
        real = self.lab.__class__.__call__
        api.run = lambda cmd, timeout=20: (suelta.wait(10), real(self.lab, cmd))[1]
        self.assertEqual(api.route("POST", ["reset"], {})[0], 202)
        for args in (("POST", ["reset"], {}), ("POST", ["links"], {}), ("DELETE", ["links", "c1"], {}),
                     ("POST", ["devices", "sw3", "power"], {"on": True}), ("GET", ["pcs", "1", "ipconfig"], {}),
                     ("POST", ["lab", "destroy"], {})):
            with self.assertRaises(api.ApiError) as c:
                api.route(*args)
            self.assertEqual(c.exception.status, 409, args)
        with self.assertRaises(api.ApiError):
            api.create_link({"cableId": "x", "a": {"node": "pc1", "iface": "nic1"},
                             "b": {"node": "sw2", "iface": "eth1"}})
        self.assertEqual(api.route("GET", ["reset"], {})[1]["estado"], "en_curso")
        suelta.set()
        api.reinicio.thread.join(30)
        self.assertEqual(api.route("GET", ["reset"], {})[1]["estado"], "listo")

    def test_respaldos_solo_cinco_y_no_toca_otros(self):
        raiz = self.dir / "ios_state_respaldos"
        for n in ["mio", "reset-viejo"] + ["reset-20200101-00000%d" % i for i in range(7)]:
            (raiz / n).mkdir(parents=True)
        self.reiniciar()
        resets = sorted(p.name for p in raiz.iterdir())
        self.assertIn("mio", resets)
        self.assertIn("reset-viejo", resets)
        self.assertEqual(len([n for n in resets if reset_lab.RESPALDO_RE.match(n)]), 5)
        self.assertNotIn("reset-20200101-000002", resets)
        self.assertIn("reset-20200101-000006", resets)

    def test_sin_docker_o_sin_laboratorio_no_toca_nada(self):
        self.ensuciar()
        antes = {p.name: p.read_bytes() for p in self.state.iterdir()}
        power = energia.ruta_estado().read_bytes()
        for preparar in (lambda: setattr(self.lab, "down", True),
                         lambda: (setattr(self.lab, "down", False), self.lab.running.pop("sw2"))):
            preparar()
            st = self.reiniciar()
            self.assertEqual((st["estado"], st["ok"], bool(st["fallos"])), ("error", False, True))
            self.assertEqual({p.name: p.read_bytes() for p in self.state.iterdir()}, antes)
            self.assertEqual(energia.ruta_estado().read_bytes(), power)
            self.assertEqual(len(api.links), 3)
            self.assertFalse(api.reinicio.marca.exists())

    def test_un_equipo_falla_se_informa(self):
        self.lab.fail_stop.add("sw2")
        st = self.reiniciar()
        self.assertEqual(st["estado"], "error")
        self.assertIn("sw2", " ".join(st["fallos"]))
        self.assertEqual(energia.estado("sw2"), "on")
        self.assertEqual(list(api.links), [])

    def test_caida_a_mitad_se_reanuda(self):
        class Muerte(BaseException):
            pass
        for punto in ("_cortar", "_borrar_estado", "_encender"):
            self.ensuciar()
            api.reinicio = reset_lab.Reinicio(api)

            def muere(*a):
                raise Muerte()
            setattr(api.reinicio, punto, muere)
            self.reiniciar()
            self.assertTrue(api.reinicio.marca.exists(), punto)
            copia = json.loads(api.reinicio.marca.read_text())["respaldo"]
            total = len(list((self.dir / "ios_state_respaldos").iterdir()))
            api.reinicio = reset_lab.Reinicio(api)           # bridge_api arranca de nuevo
            self.assertTrue(api.reinicio.pendiente())
            api.reinicio.start(resume=True)
            api.reinicio.thread.join(30)
            st = api.reinicio.status()
            self.assertEqual((st["ok"], st["respaldo"]), (True, copia), (punto, st["fallos"]))
            self.assertEqual(len(list((self.dir / "ios_state_respaldos").iterdir())), total)
            self.assert_fabrica()

    def test_solo_desde_el_mismo_equipo(self):
        ok = {"X-RedesVR-Reset": "1"}

        def pedir(ip, method="GET", headers=ok, propia="127.0.0.1"):
            h = api.Handler.__new__(api.Handler)
            h.path, h.client_address, h.headers = "/reset", (ip, 1), headers
            h.connection = type("S", (), {"getsockname": lambda s: (propia, 5000)})()
            out = []
            h._reply = lambda status, obj: out.append(status)
            h._handle(method)
            return out[0]
        self.assertEqual(pedir("192.168.1.50"), 403)
        self.assertEqual(pedir("192.168.1.50", "POST"), 403)
        self.assertEqual(pedir("127.0.0.1"), 200)
        self.assertEqual(pedir("172.20.0.5", propia="172.20.0.5"), 200)      # llega por su propia IP
        self.assertEqual(pedir("127.0.0.1", "POST", {}), 403)
        self.assertEqual(pedir("127.0.0.1", "POST", {**ok, "Origin": "http://mala.example"}), 403)
        self.assertEqual(pedir("127.0.0.1", "POST", {**ok, "Origin": "null"}), 403)
        self.assertFalse(api.reinicio.active)

    def test_respeta_candado_de_otra_tarea(self):
        self.ensuciar()
        raiz = self.dir / "ios_state_respaldos"
        raiz.mkdir(exist_ok=True)
        antes = {p.name: p.read_bytes() for p in self.state.iterdir()}

        def rechazado(texto):
            with self.assertRaises(api.ApiError) as c:
                api.route("POST", ["reset"], {})
            self.assertEqual(c.exception.status, 409)
            self.assertIn(texto, c.exception.message)
            self.assertFalse(api.reinicio.active)
            self.assertEqual({p.name: p.read_bytes() for p in self.state.iterdir()}, antes)
        with open(raiz / ".trailer.lock", "a") as f:            # otra tarea del laboratorio en marcha
            fcntl.flock(f, fcntl.LOCK_EX)
            rechazado("lo está usando")
        (raiz / "REPOSICION_PENDIENTE").write_text("x")
        rechazado("sin reponer")
        (raiz / "REPOSICION_PENDIENTE").unlink()
        # y mientras reinicia, otra tarea del laboratorio no puede tomar el candado
        suelta = threading.Event()
        api.run = lambda cmd, timeout=20: (suelta.wait(10), self.lab(cmd))[1]
        api.route("POST", ["reset"], {})
        orden = ["flock", "-n", str(raiz / ".trailer.lock"), "true"]
        self.assertNotEqual(subprocess.run(orden).returncode, 0)
        suelta.set()
        api.reinicio.thread.join(30)
        self.assertEqual(subprocess.run(orden).returncode, 0)

    def test_reanudacion_fallida_restaura_y_caduca(self):
        self.ensuciar()
        api.reinicio.marca.write_text(json.dumps({"respaldo": "x", "cuando": time.time()}))
        llamadas = []
        real = (api.reconcile_power, api.restore_links)
        api.reconcile_power = lambda *a, **k: llamadas.append("energia")
        api.restore_links = lambda: llamadas.append("cables")
        try:
            self.lab.down = True
            api.reinicio.al_arrancar()
            api.reinicio.thread.join(30)
            self.assertEqual(api.reinicio.status()["estado"], "error")
            self.assertEqual(llamadas, ["energia", "cables"])
            self.assertFalse(api.reinicio.marca.exists())
            self.lab.down = False
            # marca de hace días: no se reinicia nada
            llamadas.clear()
            api.reinicio = reset_lab.Reinicio(api)
            api.reinicio.marca.write_text(json.dumps({"respaldo": "x", "cuando": time.time() - 3 * 86400}))
            api.reinicio.al_arrancar()
            self.assertEqual((api.reinicio.thread, llamadas), (None, ["energia", "cables"]))
            self.assertFalse(api.reinicio.marca.exists())
            self.assertTrue(list(self.state.glob("*.json")))
            # otra tarea del laboratorio lo tiene al arrancar: tampoco, y la marca caduca
            llamadas.clear()
            (self.dir / "ios_state_respaldos" / "REPOSICION_PENDIENTE").write_text("x")
            api.reinicio.marca.write_text(json.dumps({"respaldo": "x", "cuando": time.time()}))
            api.reinicio.al_arrancar()
            self.assertEqual((api.reinicio.thread, llamadas), (None, ["energia", "cables"]))
            self.assertFalse(api.reinicio.marca.exists())
        finally:
            api.reconcile_power, api.restore_links = real

    def test_borrado_indica_si_llego_a_cambiar_algo(self):
        self.lab.down = True
        self.assertFalse(self.reiniciar()["borrado"])
        self.lab.down = False
        self.lab.fail_stop.add("sw2")
        st = self.reiniciar()
        self.assertEqual((st["estado"], st["borrado"]), ("error", True))


class TestConConsolaReal(Base):
    """console_server de verdad (TCP 5001/5002 en puertos libres) con sesiones abiertas."""

    def setUp(self):
        super().setUp()

        async def no_docker(dev, cmd, timeout=None):
            return (1, "", "sin docker")

        async def no_apply(dev):
            dev.session.drain_commands()
        self.cs_orig = (cs.STATE_DIR, cs.IOSDevice.docker, cs.IOSDevice.apply_pending, api.CONSOLE_CTRL)
        cs.STATE_DIR = self.state
        cs.IOSDevice.docker, cs.IOSDevice.apply_pending = no_docker, no_apply
        cs.DEVICES.clear()
        cs.SESSIONS.clear()
        self.loop = asyncio.new_event_loop()
        self.thread = threading.Thread(target=self.loop.run_forever, daemon=True)
        self.thread.start()

        async def serve():
            return (await asyncio.start_server(cs.handle, "127.0.0.1", 0),
                    await asyncio.start_server(cs.handle_ctrl, "127.0.0.1", 0))
        self.servers = asyncio.run_coroutine_threadsafe(serve(), self.loop).result(5)
        self.port = self.servers[0].sockets[0].getsockname()[1]
        api.CONSOLE_CTRL = ("127.0.0.1", self.servers[1].sockets[0].getsockname()[1])
        api.notify_console = self.orig[2]                    # el aviso real
        energia.ARRANQUE = 1.0                               # que se vea el arranque
        self.socks, self.buf = [], {}

    def tearDown(self):
        for s in self.socks:
            s.close()

        async def close():
            for s in self.servers:
                s.close()
            tasks = [t for t in asyncio.all_tasks() if t is not asyncio.current_task()]
            for t in tasks:
                t.cancel()
            await asyncio.gather(*tasks, return_exceptions=True)
        asyncio.run_coroutine_threadsafe(close(), self.loop).result(5)
        self.loop.call_soon_threadsafe(self.loop.stop)
        self.thread.join(5)
        self.loop.close()
        cs.STATE_DIR, cs.IOSDevice.docker, cs.IOSDevice.apply_pending, api.CONSOLE_CTRL = self.cs_orig
        cs.DEVICES.clear()
        super().tearDown()

    def until(self, s, token):
        data, end = self.buf.pop(s, b""), time.time() + 8
        while token not in data:
            self.assertLess(time.time(), end, data)
            chunk = s.recv(4096)
            self.assertTrue(chunk, data)
            data += chunk
        i = data.index(token) + len(token)
        self.buf[s] = data[i:]                               # lo que sobra es para la siguiente
        return data[:i]

    def consola(self, node):
        s = socket.create_connection(("127.0.0.1", self.port), timeout=8)
        self.socks.append(s)
        s.sendall((node + "\n").encode())
        self.until(s, b"started!\r\n")
        s.sendall(b"\r")
        self.until(s, b">")
        return s

    def cmd(self, s, line, token):
        s.sendall((line + "\r").encode())
        return self.until(s, token)

    def test_sesion_abierta_no_vuelve_a_escribir_lo_viejo(self):
        s = self.consola("sw1")
        for line, token in (("enable", b"#"), ("configure terminal", b")#"), ("hostname SUCIO", b"SUCIO(config)#"),
                            ("end", b"SUCIO#"), ("write", b"SUCIO#"), ("configure terminal", b")#")):
            self.cmd(s, line, token)
        vieja = cs.DEVICES["sw1"]
        st = self.reiniciar()
        self.assertEqual((st["ok"], st["fallos"]), (True, []))
        self.assertTrue(vieja.dead)
        self.assertIsNone(vieja.session.store)
        # la MISMA conexión ve el arranque del equipo de fábrica
        self.until(s, b"[OK]")
        self.until(s, b"started!\r\n")
        s.sendall(b"\r")
        self.until(s, b"Switch>")
        self.cmd(s, "enable", b"Switch#")
        vieja.session.execute("hostname OTRA_VEZ")       # aunque algo use la sesión vieja
        for p in self.state.iterdir():
            self.assertNotIn(b"SUCIO", p.read_bytes(), p.name)
        fresca = IOSSession("sw1", store=str(self.state))
        self.assertEqual((fresca.running["hostname"], bool(fresca.startup)), ("Switch", False))


if __name__ == "__main__":
    unittest.main()
