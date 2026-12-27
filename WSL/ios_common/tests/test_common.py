"""Pruebas de ios_common (hito 6.4): parser, filtros, almacén, básicos y que los dos
emuladores usen las MISMAS piezas."""
import os
import tempfile
import unittest

from ios_common import parser as P, pipes, basic as B, store, executors


class TestParser(unittest.TestCase):
    def setUp(self):
        self.root = P.Node()
        P.add(self.root, [("show", "Show"), ("version", "Ver")], "show_version")
        P.add(self.root, [("encapsulation", "Enc"), ("dot1Q", "802.1Q"), P.IntParam("vid", 1, 4094, "VID")], "enc")

    def test_abbrev_and_case(self):
        self.assertEqual(P.parse(self.root, "sh ver").handler, "show_version")
        r = P.parse(self.root, "enc DOT1q 10")
        self.assertEqual((r.status, r.args["vid"]), ("ok", 10))

    def test_incomplete_invalid(self):
        self.assertEqual(P.parse(self.root, "show").status, "incomplete")
        self.assertEqual(P.parse(self.root, "shox").status, "invalid")


class TestPipes(unittest.TestCase):
    TEXT = "line con 0\n password x\n login\n!\nline vty 0 4\n login\n!"

    def test_include_section(self):
        self.assertEqual(pipes.filtered(lambda c: self.TEXT, "sh run | i line"), "line con 0\nline vty 0 4")
        self.assertEqual(pipes.filtered(lambda c: self.TEXT, "sh run | sec vty"), "line vty 0 4\n login")

    def test_errors(self):
        self.assertEqual(pipes.filtered(lambda c: "", "sh run |"), "% Incomplete command.")
        self.assertIn("^", pipes.filtered(lambda c: "", "sh run | zz a"))


class TestBasicAndStore(unittest.TestCase):
    def test_secret_type7(self):
        self.assertTrue(B.check_secret(B.secret5("class"), "class"))
        self.assertFalse(B.check_secret(B.secret5("class"), "cisco"))
        self.assertTrue(B.type7("cisco").startswith("08"))

    def test_store_roundtrip(self):
        with tempfile.TemporaryDirectory() as d:
            st = store.JsonStore(d)
            st.save("ra1", {"hostname": "RA1"}, None)
            self.assertEqual(st.read("ra1")["running"]["hostname"], "RA1")
            self.assertIsNone(st.read("nada"))
            with self.assertRaises(ValueError):
                st.path("../x")


class TestShared(unittest.TestCase):
    """Los dos emuladores usan las mismas clases (no copias)."""

    def test_same_objects(self):
        import ios_sim.parser, ios_sim.backend, ios_sim.state
        import ios_router.parser, ios_router.backend, ios_router.state
        self.assertIs(ios_sim.parser.parse, ios_router.parser.parse)
        self.assertIs(ios_sim.backend.DockerExecExecutor, executors.DockerExecExecutor)
        self.assertIs(ios_router.backend.RecordingExecutor, executors.RecordingExecutor)
        self.assertTrue(issubclass(ios_sim.state.StateStore, store.JsonStore))
        self.assertTrue(issubclass(ios_router.state.StateStore, store.JsonStore))


if __name__ == "__main__":
    unittest.main()
