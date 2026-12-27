"""Almacén JSON de running/startup-config, común a switches y routers.

Un archivo por equipo: <dir>/<id>.json = {"running": {...}, "startup": {...}|null}.
Switches y routers comparten la carpeta (~/redes-vr/ios_state) porque los ids difieren.
Cada paquete hereda y define `load()` con su propio `normalize`.
"""
import copy
import json
import os
import re

_ID_RE = re.compile(r"^[A-Za-z0-9_-]{1,32}$")


def clone(cfg):
    return copy.deepcopy(cfg)


def atomic_write(path, text):
    tmp = path + ".tmp"
    with open(tmp, "w", encoding="utf-8", newline="\n") as fh:
        fh.write(text)
    os.replace(tmp, path)


class JsonStore:
    def __init__(self, directory):
        self.directory = directory

    def path(self, node_id):
        if not _ID_RE.match(node_id):
            raise ValueError("id de equipo inválido: %r" % node_id)
        return os.path.join(self.directory, node_id + ".json")

    def read(self, node_id):
        """Contenido crudo del JSON o None si no existe."""
        path = self.path(node_id)
        if not os.path.exists(path):
            return None
        with open(path, "r", encoding="utf-8") as fh:
            return json.load(fh)

    def save(self, node_id, running, startup):
        os.makedirs(self.directory, exist_ok=True)
        path = self.path(node_id)
        tmp = path + ".tmp"
        with open(tmp, "w", encoding="utf-8") as fh:
            json.dump({"running": running, "startup": startup}, fh, indent=2, sort_keys=True)
        os.replace(tmp, path)   # escritura atómica
