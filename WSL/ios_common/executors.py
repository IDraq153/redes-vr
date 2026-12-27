"""Ejecutores de comandos del backend (comunes a ios_sim e ios_router).

El backend de cada emulador devuelve listas de argv; un ejecutor las corre:
  RecordingExecutor  -> no ejecuta nada (pruebas / modo simulado)
  DockerExecExecutor -> `docker exec <contenedor> argv...` sin shell; run() y run_async()
"""
import asyncio
import re
import subprocess


def format_command(cmd):
    return " ".join(cmd)


class RecordingExecutor:
    """No ejecuta nada; guarda los comandos (modo simulado / pruebas)."""

    def __init__(self):
        self.history = []

    def run(self, cmds):
        self.history.extend(cmds)
        return [(0, "", "") for _ in cmds]


class DockerExecExecutor:
    """Ejecuta cada comando con `docker exec <contenedor> argv...` (sin shell).

    `runner` se puede sustituir en pruebas. Un fallo (p. ej. ethN aún no existe
    porque no hay cable) no detiene el resto: se devuelve el código de salida.
    """

    def __init__(self, container, docker="docker", runner=None, timeout=10):
        if not re.fullmatch(r"[A-Za-z0-9_.-]{1,64}", container):
            raise ValueError("nombre de contenedor inválido")
        self.container = container
        self.docker = docker
        self.runner = runner or subprocess.run
        self.timeout = timeout

    def argv(self, cmd):
        return [self.docker, "exec", self.container] + list(cmd)

    def run(self, cmds):
        results = []
        for cmd in cmds:
            p = self.runner(self.argv(cmd), capture_output=True, text=True, timeout=self.timeout)
            results.append((p.returncode, p.stdout, p.stderr))
        return results

    async def run_async(self, cmds, timeout=None):
        """Versión asyncio para console_server.py (no bloquea el event loop).

        `timeout`: segundos por comando (por defecto self.timeout); ping/traceroute
        desde el router (hito 6.4) piden más.
        """
        results = []
        for cmd in cmds:
            proc = await asyncio.create_subprocess_exec(
                *self.argv(cmd), stdout=asyncio.subprocess.PIPE, stderr=asyncio.subprocess.PIPE)
            try:
                out, err = await asyncio.wait_for(proc.communicate(), timeout or self.timeout)
            except (asyncio.CancelledError, asyncio.TimeoutError):
                if proc.returncode is None:
                    proc.kill()          # Ctrl+Shift+6 o tiempo agotado
                raise
            results.append((proc.returncode, out.decode(errors="replace"), err.decode(errors="replace")))
        return results
