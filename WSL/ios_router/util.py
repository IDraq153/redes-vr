"""Utilidades compartidas por los módulos de funciones del router (ACL, NAT, DHCP, extras)."""
from ios_common.pipes import apply_pipe, split_pipe

from .ipv4 import parse_ip, fmt_ip


def sh(script):
    """argv de un guion de shell FIJO o construido solo con valores validados/entrecomillados."""
    return ["sh", "-c", script]


def pipe_wrap(line, fmt):
    """Aplica '| include ...' de `line` a la salida de un trabajo asíncrono."""
    pipe = split_pipe(line)[1]
    if not isinstance(pipe, tuple):
        return fmt
    return lambda out: apply_pipe(fmt(out), *pipe)


class LiveMixin:
    """`show` que necesitan leer el equipo real.

    live=True (laboratorio): la sesión deja un trabajo (take_job()) que console_server
    ejecuta en el contenedor. live=False (simulado): se formatea sin datos.
    """

    def _live_show(self, argv, fmt, timeout=8):
        if not self.live:
            return fmt("")
        self._job = {"kind": "show", "argv": argv, "timeout": timeout,
                     "format": pipe_wrap(self._line, fmt)}
        return ""

    def _marker_at(self, column):
        """'^' en la columna `column` de la línea tecleada."""
        return " " * (len(self.prompt) + self._do_offset + column) + "^\n% Invalid input detected at '^' marker.\n"


def ip_int(text):
    return parse_ip(text)


__all__ = ["sh", "pipe_wrap", "LiveMixin", "parse_ip", "fmt_ip"]
