"""pc_cmd - Command Prompt tipo Packet Tracer (Windows) para las laptops
Alpine/BusyBox de REDES-VR.  Solo biblioteca estandar, Python >= 3.8."""
from .backend import (BusyBoxBackend, Command, DockerExecExecutor,
                      RecordingExecutor, mask_to_prefix, prefix_to_mask,
                      validate_static)
from .session import CLEAR_SCREEN, PCSession
from .sim import SimulatedExecutor

__all__ = ["PCSession", "BusyBoxBackend", "Command", "DockerExecExecutor",
           "RecordingExecutor", "SimulatedExecutor", "CLEAR_SCREEN",
           "mask_to_prefix", "prefix_to_mask", "validate_static"]
__version__ = "6.5.0"
