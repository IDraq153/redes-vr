"""ios_sim — emulador de CLI Cisco IOS para switches (Fase 6.2 de REDES-VR).

Solo biblioteca estándar. Capas:
  parser.py / commands.py  -> árbol de comandos, abreviaturas, '?', errores IOS
  session.py               -> modos (> # (config)# ...), manejadores
  state.py                 -> running/startup-config en JSON por switch
  show.py                  -> formato de los show
  backend.py               -> traducción a Linux bridge (argv, modo simulado)
"""
from .session import IOSSession
from .state import StateStore, default_config
from .backend import LinuxBridgeBackend, RecordingExecutor, DockerExecExecutor

__all__ = ["IOSSession", "StateStore", "default_config", "LinuxBridgeBackend",
           "RecordingExecutor", "DockerExecExecutor"]
__version__ = "0.1.0"
