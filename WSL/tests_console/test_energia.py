"""Almacén de equipos: encendido/apagado (energia.py, bridge_api, console_server, medir-ram.sh).

Docker y containerlab son SIMULADOS; la consola es TCP real.
    CONSOLE_TEST=1 python3 -m unittest tests_console.test_energia -v
"""
import asyncio
import json
import os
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
from ios_common import cdp            # noqa: E402

TOPO = BASE / "redes-vr.clab.yml"
ACTUALES = "sw1 r1 sw2 mls1 ra1 r2 srv1 pc1 pc2 pc3 pc4 pc5 pc6 pc7 pc8 pc9 pc10".split()


class Temporal(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.dir = Path(self.tmp.name)
        self.env = os.environ.get("POWER_STATE")
        os.environ["POWER_STATE"] = str(self.dir / "power_state.json")

    def tearDown(self):
        if self.env is None:
            os.environ.pop("POWER_STATE", None)
        else:
            os.environ["POWER_STATE"] = self.env
        self.tmp.cleanup()


class TestEstado(Temporal):
    def test_topologia_y_fabrica(self):
        nodos = energia.nodos_topologia(TOPO)
        self.assertEqual(sorted(nodos), sorted(ACTUALES + list(energia.RESERVA)))
        for n in nodos:
            self.assertEqual(energia.estado(n), "off" if n in energia.RESERVA else "on", n)

    def test_persiste_booting_ciclo_y_archivo_roto(self):
        energia.guardar("sw3", True, 30)
        self.assertEqual(energia.estado("sw3"), "booting")
        energia.guardar("sw3", True)
        self.assertEqual(energia.estado("sw3"), "on")
        energia.guardar("sw1", False)
        self.assertEqual((energia.estado("sw1"), energia.info("sw1")["ciclo"]), ("off", 1))
        energia.ruta_estado().write_text("{basura")
        self.assertEqual((energia.estado("sw1"), energia.estado("sw3")), ("on", "off"))

    def test_faltan_distingue_apagado_de_ausente(self):
        docker = {n: True for n in energia.nodos_topologia(TOPO)}
        docker["sw3"] = False                     # apagado a propósito
        docker["sw1"] = False                     # debería estar encendido
        del docker["r4"]

        def run(args, timeout=30):
            n = args[-1][len("clab-redes-vr-"):]
            return (0, str(docker[n]).lower(), "") if n in docker else (1, "", "no such")
        self.assertEqual(sorted(energia.faltan(energia.nodos_topologia(TOPO), run)), ["r4", "sw1"])

    def test_aplicar_apaga_los_de_reserva(self):
        parados = []

        def run(args, timeout=30):
            if args[0] == "inspect":
                return 0, "true", ""
            parados.append((args[0], args[-1][len("clab-redes-vr-"):]))
            return 0, "", ""
        energia.aplicar(energia.nodos_topologia(TOPO), self.dir, run)
        self.assertEqual(sorted(parados), sorted(("stop", n) for n in energia.RESERVA))

    def test_macs_sin_repetir_entre_los_23(self):
        from ios_sim.l3 import bridge_mac
        macs = []
        for n in energia.nodos_topologia(TOPO):
            if energia.SWITCH_RE.match(n):
                macs.append(bridge_mac(n))
            elif energia.ROUTER_RE.match(n):
                macs += [cs.router_mac(n, i) for i in range(1, 5)]
            elif n.startswith("pc"):
                macs.append("02:00:00:00:10:%02x" % int(n[2:]))
        yml = TOPO.read_text(encoding="utf-8")
        macs += ["02:00:00:00:30:01", "02:00:00:00:30:02"]
        self.assertEqual(len(macs), len(set(macs)))
        self.assertIn("cmd: sh /srv2-start.sh 02:00:00:00:30:02", yml)
        self.assertNotIn("192.168.30.10", yml.split("    srv2:")[1])

    def test_config_no_guardada_se_pierde(self):
        from ios_sim.session import IOSSession
        from ios_router import IOSRouterSession
        for cls, node in ((IOSSession, "sw3"), (IOSRouterSession, "r3")):
            s = cls(node, store=str(self.dir))
            for line in ("enable", "configure terminal", "hostname GUARDADO", "end", "write",
                         "configure terminal", "hostname SINGUARDAR", "end"):
                s.execute(line)
            energia.restablecer_config(node, self.dir)
            data = json.loads((self.dir / (node + ".json")).read_text())
            self.assertEqual(data["running"]["hostname"], "GUARDADO", node)
            self.assertEqual(json.loads((self.dir / (node + ".cdp")).read_text())["hostname"], "GUARDADO")


class TestRevision(Temporal):
    """Regresiones de la revisión independiente (B2, M1, M3)."""

    def test_reserva_sin_reinicio_automatico(self):
        yml = TOPO.read_text(encoding="utf-8")
        for n in energia.nodos_topologia(TOPO):
            bloque = yml.split("\n    %s:" % n)[1].split("\n\n")[0].split("\n    sw4:")[0]
            sin = 'restart-policy: "no"' in bloque.split("cmd:")[0]
            self.assertEqual(sin, n in energia.RESERVA, n)
        self.assertEqual([n for n in ("r1", "ra1", "sw1", "r3") if energia.es_frr(TOPO, n)], ["r1"])

    def test_restaurar_no_deja_huerfanos(self):
        """instalar-dc.sh --restaurar a la topología de 17, con docker y containerlab falsos."""
        for con_redeploy in (False, True):
            d = self.dir / str(con_redeploy)
            dest, resp, fake = d / "dest", d / "resp", d / "bin"
            viejo = resp / "redes-vr-1" / "archivos"
            for p in (dest, viejo, fake):
                p.mkdir(parents=True)
            yml = TOPO.read_text(encoding="utf-8")
            (dest / "redes-vr.clab.yml").write_text(yml)
            sin_reserva = yml.split("    # --- Almacén:")[0] + "  links: []\n"
            (viejo / "redes-vr.clab.yml").write_text(sin_reserva)
            (resp / "redes-vr-1" / "NUEVOS.txt").write_text("")
            log = d / "log"
            nombres = "".join("clab-redes-vr-%s\n" % n for n in energia.nodos_topologia(TOPO))
            (fake / "docker").write_text(
                "#!/bin/sh\necho \"docker $*\" >> %s\ncase $1 in ps) cat <<'X'\n%sX\n;; esac\n" % (log, nombres))
            (fake / "containerlab").write_text(
                "#!/bin/sh\necho \"clab $1 $(grep -c '^    sw3:' \"$3\")\" >> %s\n" % log)
            for p in fake.iterdir():
                p.chmod(0o755)
            env = dict(os.environ, PATH=str(fake) + os.pathsep + os.environ["PATH"], REDESVR_TEST="1",
                       REDESVR_DEST=str(dest), REDESVR_BACKUPS=str(resp))
            args = ["bash", str(BASE / "instalar-dc.sh"), "--restaurar"] + (["--redeploy"] if con_redeploy else [])
            r = subprocess.run(args, env=env, capture_output=True, text=True, timeout=60)
            self.assertEqual(r.returncode, 0, r.stdout + r.stderr)
            lineas = log.read_text().splitlines()
            borrados = sorted(x.split("clab-redes-vr-")[1] for x in lineas if x.startswith("docker rm"))
            self.assertEqual(borrados[:6] if not con_redeploy else sorted(set(borrados)),
                             sorted(energia.RESERVA))
            self.assertNotIn("--all", " ".join(lineas))
            for x in lineas:
                if x.startswith("docker ps"):
                    self.assertIn("label=containerlab=redes-vr", x)
            clab = [x for x in lineas if x.startswith("clab")]
            # destroy con la topología instalada (con sw3) y deploy con la vieja
            self.assertEqual(clab, ["clab destroy 1", "clab deploy 0"] if con_redeploy else [])

    def test_probar_no_da_ok_sin_respuesta(self):
        texto = (BASE / "probar-dc.sh").read_text(encoding="utf-8")
        funcion = next(l for l in texto.splitlines() if l.startswith("sin_dnsmasq()"))
        for salida, esperado in (("echo no", 0), ("echo si", 1), ("return 1", 1)):
            r = subprocess.run(["bash", "-c", "dx() { %s; }\n%s\nsin_dnsmasq srv2" % (salida, funcion)])
            self.assertEqual(r.returncode, esperado, salida)
        self.assertIn('*"Device ID"*) ok "CDP: sw3 apagado no aparece"', texto)
        self.assertIn('if S=$(dx srv2 ip -4 -o addr show dev eth1 2>&1) && [ -z "$S" ]', texto)


class TestApi(Temporal):
    def setUp(self):
        super().setUp()
        self.orig = (api.run, api.notify_switches, api.notify_console, api.STATE_FILE,
                     api.CONSOLE_STATE, api.docker_pids)
        self.docker = {n: n not in energia.RESERVA for n in energia.nodos_topologia(TOPO)}
        self.ifaces = set()                       # (nodo, iface) con veth
        self.peer = {}
        self.avisos, self.links_msgs = [], []
        api.STATE_FILE = self.dir / "links.json"
        api.CONSOLE_STATE = self.dir
        api.run = self.fake
        api.notify_console = self.avisos.append
        api.notify_switches = lambda link, up: self.links_msgs.append(up)
        api.links.clear()
        api.sampler.reset()
        api.verify_pending = False

    def tearDown(self):
        (api.run, api.notify_switches, api.notify_console, api.STATE_FILE,
         api.CONSOLE_STATE, api.docker_pids) = self.orig
        api.links.clear()
        api.sampler.reset()
        super().tearDown()

    def fake(self, cmd, timeout=20):
        def node(name):
            return name.split(":")[0][len("clab-redes-vr-"):]
        if cmd[:2] == ["docker", "inspect"]:
            n = node(cmd[-1])
            return (0, str(self.docker[n]).lower(), "") if n in self.docker else (1, "", "no")
        if cmd[:2] == ["docker", "stop"]:
            n = node(cmd[-1])
            self.assertEqual(cmd[2:4], ["-t", "0"])
            self.docker[n] = False
            for end in [e for e in self.ifaces if e[0] == n]:
                self.ifaces.discard(end)
                self.ifaces.discard(self.peer.pop(end))
            return 0, "", ""
        if cmd[:2] == ["docker", "start"]:
            self.docker[node(cmd[-1])] = True
            return 0, "", ""
        if cmd[:2] == ["docker", "exec"]:
            n = node(cmd[2])
            if not self.docker[n]:
                return 1, "", "not running"
            if cmd[3] == "cat":
                return (0, "up", "") if (n, cmd[4].split("/")[4]) in self.ifaces else (1, "", "")
            return 0, "", ""
        if cmd[:4] == ["containerlab", "tools", "veth", "create"]:
            a, b = ((node(x), x.split(":")[1]) for x in (cmd[5], cmd[7]))
            if not (self.docker[a[0]] and self.docker[b[0]]) or {a, b} & self.ifaces:
                return 1, "", "no se puede"
            self.ifaces |= {a, b}
            self.peer[a], self.peer[b] = b, a
            return 0, "", ""
        raise AssertionError(cmd)

    def power(self, node, on):
        return api.route("POST", ["devices", node, "power"], {"on": on})[1]

    def link(self, cid, a, ai, b, bi):
        return api.route("POST", ["links"], {"cableId": cid, "a": {"node": a, "iface": ai},
                                             "b": {"node": b, "iface": bi}})

    def error(self, status, *args):
        with self.assertRaises(api.ApiError) as c:
            api.route(*args)
        self.assertEqual(c.exception.status, status, c.exception.message)

    def test_get_post_e_idempotencia(self):
        self.assertEqual(api.route("GET", ["devices", "sw3", "power"], {})[1],
                         {"node": "sw3", "on": False, "power": "off", "reserva": True})
        r = self.power("sw3", True)
        self.assertEqual((r["power"], r["changed"], self.docker["sw3"]), ("booting", True, True))
        self.assertFalse(self.power("sw3", True)["changed"])
        r = self.power("sw3", False)
        self.assertEqual((r["power"], r["changed"], self.docker["sw3"]), ("off", True, False))
        self.assertFalse(self.power("sw3", False)["changed"])
        self.assertEqual(self.avisos, ["power sw3 on", "power sw3 off"])

    def test_errores(self):
        self.error(400, "GET", ["devices", "pc1", "power"], {})
        self.error(404, "GET", ["devices", "sw9", "power"], {})
        self.error(404, "POST", ["devices", "sw3;rm", "power"], {"on": True})
        self.error(400, "POST", ["devices", "sw3", "power"], {"on": "true"})
        self.error(400, "POST", ["devices", "sw3", "power"], {})
        del self.docker["sw3"]
        self.error(409, "POST", ["devices", "sw3", "power"], {"on": True})

    def test_cable_a_equipo_apagado(self):
        st, r = self.link("c1", "sw3", "eth1", "sw2", "eth1")
        self.assertEqual((st, r["up"], r["a"]["state"]), (201, False, None))
        self.assertEqual(self.ifaces, set())
        self.error(409, "POST", ["links"], {"cableId": "c2", "a": {"node": "sw2", "iface": "eth1"},
                                            "b": {"node": "pc1", "iface": "nic1"}})
        self.assertEqual(api.route("GET", ["cables"], {})[1]["links"], [])    # CDP no lo ve
        api.docker_pids = lambda: {}
        api.restore_links()                                                    # no se olvida
        self.assertEqual(list(api.links), ["c1"])
        self.power("sw3", True)
        self.assertEqual(self.ifaces, {("sw3", "eth1"), ("sw2", "eth1")})
        self.assertTrue(api.link_status("c1")["up"])
        self.assertEqual(len(api.route("GET", ["cables"], {})[1]["links"]), 1)
        self.power("sw3", False)
        self.assertFalse(api.link_status("c1")["up"])
        self.assertEqual(self.links_msgs[-1], False)
        api.route("DELETE", ["links", "c1"], {})
        self.assertEqual(api.links, {})

    def test_router_apagado_guarda_el_puerto(self):
        self.link("c1", "r3", "eth1", "r4", "eth1")
        self.power("r3", True)
        self.assertEqual(self.ifaces, set())                                   # r4 sigue apagado
        self.power("r4", True)
        self.assertEqual(self.ifaces, {("r3", "nic1"), ("r4", "nic1")})

    def test_status(self):
        api.docker_pids = lambda: {n: 0 for n in self.docker}
        self.power("sw1", False)
        nodes = api.route("GET", ["status"], {}, "todos=1")[1]["nodes"]
        self.assertEqual({n["node"] for n in nodes[17:]}, set(energia.RESERVA))
        by = {n["node"]: n for n in nodes}
        self.assertEqual((by["sw1"]["power"], by["sw1"]["reserva"], by["sw1"]["running"]),
                         ("off", False, False))
        self.assertEqual((by["sw3"]["power"], by["sw3"]["reserva"]), ("off", True))
        for campo in ("node", "running", "uptime", "cpu", "mem", "ifaces"):
            self.assertIn(campo, by["sw1"])

    def test_post_simultaneos(self):
        res = []
        hilos = [threading.Thread(target=lambda on=on: res.append(self.power("sw4", on)))
                 for on in [True, False] * 5]
        for h in hilos:
            h.start()
        for h in hilos:
            h.join()
        self.assertEqual(len(res), 10)
        self.assertEqual(self.docker["sw4"], energia.encendido("sw4"))

    def test_status_por_defecto_solo_los_17(self):
        api.docker_pids = lambda: {n: 0 for n in self.docker}
        self.power("sw3", True)                                   # ni una reserva encendida entra
        nodes = api.route("GET", ["status"], {})[1]["nodes"]
        self.assertEqual(sorted(n["node"] for n in nodes), sorted(ACTUALES))
        self.assertEqual(len(api.route("GET", ["status"], {}, "todos=1")[1]["nodes"]), 23)
        self.assertEqual(len(api.sampler.cache["nodes"]), 23)       # la caché no se recorta

    def test_reconcilia_tras_reiniciar_docker(self):
        self.power("sw1", False)                  # uno de los 17 apagado por el usuario
        self.power("sw3", True)                   # una reserva encendida
        self.docker["sw1"] = True                 # restart=always
        self.docker["sw3"] = False                # restart=no
        self.assertEqual(api.route("GET", ["devices", "sw3", "power"], {})[1]["power"], "off")
        self.assertEqual(api.route("GET", ["devices", "sw1", "power"], {})[1]["power"], "on")
        api.reconcile_power()
        self.assertEqual((self.docker["sw1"], self.docker["sw3"]), (False, True))
        self.assertEqual((energia.encendido("sw1"), energia.encendido("sw3")), (False, True))

    def test_status_para_lo_que_docker_arranco_solo(self):
        self.power("sw1", False)
        self.docker["sw1"] = True
        api.docker_pids = lambda: {n: 0 for n in self.docker} | {"sw1": os.getpid()}
        api.sampler.stray = set()
        orig = api.STRAY_AFTER
        api.STRAY_AFTER = -2
        try:
            api.route("GET", ["status"], {})
            for _ in range(100):
                if not self.docker["sw1"]:
                    break
                time.sleep(0.05)
        finally:
            api.STRAY_AFTER = orig
        self.assertFalse(self.docker["sw1"])

    def test_apagado_interrumpido_descarta_lo_no_guardado(self):
        from ios_sim.session import IOSSession
        s = IOSSession("sw3", store=str(self.dir))
        for line in ("enable", "configure terminal", "hostname SINGUARDAR", "end"):
            s.execute(line)
        energia.guardar("sw3", False)             # murió entre 'docker stop' y el restablecer
        self.assertFalse(self.power("sw3", False)["changed"])
        self.power("sw3", True)
        data = json.loads((self.dir / "sw3.json").read_text())
        self.assertEqual(data["running"]["hostname"], "Switch")

    def test_cable_no_restaurado_se_informa_y_reintenta(self):
        self.link("c1", "sw3", "eth1", "sw2", "eth1")
        fallos = [2]                              # el primer intento y el primer reintento fallan
        real = self.fake

        def flaky(cmd, timeout=20):
            if cmd[:2] == ["containerlab", "tools"] and fallos[0]:
                fallos[0] -= 1
                return 1, "", "falló"
            return real(cmd, timeout)
        api.run = flaky
        orig = api.RETRY_DELAYS
        api.RETRY_DELAYS = (0.05, 0.05, 0.05)
        try:
            r = self.power("sw3", True)
            self.assertEqual(r["failedCables"], ["c1"])
            self.assertFalse(api.link_status("c1")["up"])
            for _ in range(100):
                if api.link_status("c1")["up"]:
                    break
                time.sleep(0.05)
            self.assertTrue(api.link_status("c1")["up"])
            self.assertEqual(self.power("sw3", True)["failedCables"], [])
            # fallo permanente: los reintentos se acaban y el cable queda registrado
            self.power("sw3", False)
            fallos[0] = 99
            self.assertEqual(self.power("sw3", True)["failedCables"], ["c1"])
            time.sleep(0.5)
            self.assertEqual(99 - fallos[0], 4)
            self.assertIn("c1", api.links)
        finally:
            api.RETRY_DELAYS = orig

    def test_espera_a_frr_sin_bloquear(self):
        real = self.fake
        listo = threading.Event()
        visto = []

        def frr(cmd, timeout=20):
            if cmd[:2] == ["docker", "exec"] and "vtysh" in cmd:
                visto.append(energia.estado("r1"))
                return 0, "zebra ospfd watchfrr" if listo.is_set() else "watchfrr", ""
            return real(cmd, timeout)
        api.run = frr
        self.power("r1", False)
        hilo = threading.Thread(target=self.power, args=("r1", True))
        hilo.start()
        time.sleep(0.3)
        self.assertTrue(hilo.is_alive())
        self.assertEqual(self.power("sw3", True)["changed"], True)       # los demás no esperan
        self.assertEqual(energia.estado("r1"), "off")     # aún nadie aplica la startup
        listo.set()
        hilo.join(5)
        self.assertEqual(energia.estado("r1"), "booting")
        self.assertEqual(set(visto), {"off"})

    def test_cdp(self):
        links = [{"a": {"node": "sw2", "iface": "eth1"}, "b": {"node": "sw3", "iface": "eth1"}}]
        api.links["c"] = dict(links[0])
        self.assertEqual(cdp.neighbors("sw2", api.route("GET", ["cables"], {})[1]["links"]), [])
        energia.guardar("sw3", True)
        found = cdp.neighbors("sw2", api.route("GET", ["cables"], {})[1]["links"])
        self.assertEqual([e["node"] for e in found], ["sw3"])


async def no_docker(self, cmd, timeout=None):
    return (1, "", "sin docker")


async def no_apply(self):
    self.session.drain_commands()


class TestConsola(Temporal):
    def setUp(self):
        super().setUp()
        self.orig = (cs.STATE_DIR, cs.IOSDevice.docker, cs.IOSDevice.apply_pending, cs.POWER_POLL)
        cs.STATE_DIR = self.dir
        cs.IOSDevice.docker, cs.IOSDevice.apply_pending, cs.POWER_POLL = no_docker, no_apply, 0.05
        cs.DEVICES.clear()

    def tearDown(self):
        cs.STATE_DIR, cs.IOSDevice.docker, cs.IOSDevice.apply_pending, cs.POWER_POLL = self.orig
        cs.DEVICES.clear()
        super().tearDown()

    def test_muda_arranque_y_corte(self):
        async def leer(r, seg):
            out = b""
            try:
                while True:
                    d = await asyncio.wait_for(r.read(4096), seg)
                    if not d:
                        raise EOFError(out)
                    out += d
            except asyncio.TimeoutError:
                return out

        async def go():
            server = await asyncio.start_server(cs.handle, "127.0.0.1", 0)
            r, w = await asyncio.open_connection("127.0.0.1", server.sockets[0].getsockname()[1])
            try:
                w.write(b"sw3\n\r\r")
                self.assertEqual(await leer(r, 0.5), b"")          # apagado: muda
                energia.guardar("sw3", True, 0.6)
                text = await leer(r, 1.0)
                self.assertIn(b"System Bootstrap", text)
                self.assertIn(b"Press RETURN to get started", text)
                w.write(b"\r")
                self.assertIn(b"Switch>", await leer(r, 0.5))
                energia.guardar("sw3", False)                      # sin aviso: lo detecta solo
                await cs.power_changed("sw3", False)
                await leer(r, 0.3)
                w.write(b"enable\r")
                self.assertEqual(await leer(r, 0.5), b"")          # muda, sin cerrar
                self.assertNotIn("sw3", cs.DEVICES)
                energia.guardar("sw3", True)
                self.assertIn(b"Press RETURN", await leer(r, 0.6))
            finally:
                w.close()
                server.close()
                await server.wait_closed()
        asyncio.run(go())

    def test_aviso_de_cable_a_apagado(self):
        async def go():
            server = await asyncio.start_server(cs.handle_ctrl, "127.0.0.1", 0)
            r, w = await asyncio.open_connection("127.0.0.1", server.sockets[0].getsockname()[1])
            w.write(b"link sw3 eth1 up\n")
            self.assertEqual(await r.readline(), b"ERR apagado\n")
            w.write(b"power sw3 off\n")
            self.assertEqual(await r.readline(), b"ok\n")
            w.close()
            server.close()
            await server.wait_closed()
        asyncio.run(go())
        self.assertNotIn("sw3", cs.DEVICES)


# Medición real del WSL del usuario (17 nodos): mezcla KiB y MiB
MEDIDA = """r2 1.094MiB|pc8 1.113MiB|pc1 1.117MiB|pc6 1.039MiB|pc9 704KiB|pc3 700KiB|ra1 1.117MiB|
mls1 1.527MiB|sw1 824KiB|srv1 2.219MiB|pc2 1.109MiB|pc4 1.285MiB|pc10 712KiB|r1 34.88MiB|
pc5 700KiB|pc7 708KiB|sw2 1.125MiB"""


class TestMedirRam(unittest.TestCase):
    def medir(self, disponible_mib):
        with tempfile.TemporaryDirectory() as tmp:
            rows = [x.split() for x in MEDIDA.replace("\n", "").split("|")]
            stats = "".join("clab-redes-vr-%s|%s / 5.79GiB\n" % (n, m) for n, m in rows)
            free = ("               total        used        free      shared  buff/cache   available\n"
                    "Mem:      6215958528   724566016  3920000000     5000000  1728000000  %d\n"
                    "Swap:     2147483648           0  2147483648\n" % (disponible_mib * 1024 * 1024))
            fakes = {"free": "cat <<'X'\n%sX\n" % free,
                     "docker": "case $1 in stats) cat <<'X'\n%sX\n;; esac\n" % stats,
                     "ps": "echo '28960 python3 -B /home/x/redes-vr/bridge_api.py'\n"
                           "echo '32448 python3 -B /home/x/redes-vr/console_server.py'\n"}
            for name, body in fakes.items():
                p = Path(tmp) / name
                p.write_text("#!/bin/sh\n" + body)
                p.chmod(0o755)
            env = dict(os.environ, PATH=tmp + os.pathsep + os.environ["PATH"])
            r = subprocess.run(["bash", str(BASE / "medir-ram.sh")], env=env, capture_output=True,
                               text=True, timeout=60)
            self.assertEqual(r.returncode, 0, r.stderr)
            return r.stdout

    def test_unidades_y_veredictos(self):
        out = self.medir(5236)
        self.assertIn("en 17 contenedores", out)
        self.assertIn("total      51.9 MiB", out)
        self.assertIn("bridge_api      28.3 MiB", out)
        self.assertIn("console_server  31.7 MiB", out)
        self.assertIn("3 x 34.9", out)
        self.assertIn("VEREDICTO: ALCANZA", out)
        self.assertIn("VEREDICTO: JUSTO", self.medir(700))
        self.assertIn("VEREDICTO: NO ALCANZA", self.medir(200))


class TestProtoGuardado(Temporal):
    def test_arranque_regenera_el_proto_viejo(self):
        from ios_sim.session import IOSSession
        s = IOSSession("mls1", store=str(self.dir))
        for line in ("en", "conf t", "ip routing", "router ospf 1", "network 10.0.0.0 0.255.255.255 area 0", "end"):
            s.execute(line)
        s._save()
        proto = self.dir / "mls1.proto"
        bueno = proto.read_text()
        proto.write_text("# guion de la versión anterior\n")
        anterior, cs.STATE_DIR = cs.STATE_DIR, self.dir
        try:
            cs.refrescar_proto()
        finally:
            cs.STATE_DIR = anterior
        self.assertEqual(proto.read_text(), bueno)


if __name__ == "__main__":
    unittest.main()
