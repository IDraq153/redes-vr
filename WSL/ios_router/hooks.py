"""Punto de enganche para protocolos compartidos (CDP en ios_common/cdp.py, a cargo de ios_sim).

Si existe `ios_common.cdp`, el router llama a las funciones que ese módulo defina
(todas opcionales):

  register_router(trees, session_cls)  trees = {modo: Node}; añadir comandos con
                                       ios_common.parser.add() y manejadores con
                                       setattr(session_cls, "h_<nombre>", funcion)
  router_global_lines(cfg)             líneas globales de la running-config
  router_iface_lines(cfg, nombre)      líneas dentro de 'interface X' (con su espacio inicial)
  router_bootstrap(session)            lista de argv a emitir al arrancar

Modos de `trees`: user priv do config config-if config-subif config-router config-line
config-std-nacl config-ext-nacl dhcp-config. Para leer el equipo real desde un show:
`self._live_show(argv, formato)`. La config propia va en cfg["ext"][<protocolo>] o en
claves nuevas de cada interfaz (ambas se conservan al guardar y cargar).
"""
import importlib

try:
    _cdp = importlib.import_module("ios_common.cdp")
except ImportError as exc:
    if getattr(exc, "name", None) != "ios_common.cdp":
        raise
    _cdp = None

PLUGINS = [m for m in (_cdp,) if m is not None]


def _call(name, *args):
    out = []
    for m in PLUGINS:
        fn = getattr(m, name, None)
        if fn is not None:
            out += fn(*args) or []
    return out


def register(trees, session_cls):
    _call("register_router", trees, session_cls)


def global_lines(cfg):
    return _call("router_global_lines", cfg)


def iface_lines(cfg, name):
    return _call("router_iface_lines", cfg, name)


def bootstrap_commands(session):
    return _call("router_bootstrap", session)
