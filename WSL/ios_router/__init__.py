"""ios_router — emulador de CLI Cisco IOS para routers ISR 1941/2911 (hito 6.4 de REDES-VR).

Solo biblioteca estándar (Python >= 3.8). Paquete hermano de ios_sim (switch):
  parser.py               -> reexporta ios_common/parser.py (compartido con ios_sim, hito 6.4)
  params.py / commands.py -> parámetros IPv4/interfaz/área y árboles por modo
  session.py              -> IOSRouterSession: modos (> # (config) (config-if) (config-subif) (config-router))
  state.py                -> running/startup en JSON por router (StateStore de ios_common.store)
  version.py              -> show version / show flash: de un ISR 2911
  (enable secret, banner, line, username, filtros '|': ios_common.session, como ios_sim)
  routing.py / show.py    -> estado de interfaces, tabla de rutas y formato de los show
  backend.py              -> traducción a iproute2 (argv, modo simulado) + ejecutores de ios_sim
  frr.py                  -> borrador de traducción de OSPF a vtysh (Fase 7)
"""
from .session import IOSRouterSession
from .state import StateStore, default_config
from .interfaces import InterfaceMap
from .backend import LinuxRouterBackend, RecordingExecutor, DockerExecExecutor

__all__ = ["IOSRouterSession", "StateStore", "default_config", "InterfaceMap",
           "LinuxRouterBackend", "RecordingExecutor", "DockerExecExecutor"]
__version__ = "0.1.0"
