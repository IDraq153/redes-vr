"""Filtros de salida de IOS: 'show run | include|exclude|begin|section PATRON' (hito 6.3b)."""
import re

INVALID = "% Invalid input detected at '^' marker."
PIPES = ("include", "exclude", "begin", "section")


def split_pipe(line):
    """'show run | i vty' -> ('show run', ('include', 'vty')).

    Sin '|' -> (linea, None). Error de sintaxis -> (comando, texto_del_error).
    """
    if "|" not in line:
        return line, None
    cmd, _, rest = line.partition("|")
    parts = rest.split(None, 1)
    if not parts:
        return cmd, "% Incomplete command."
    kind = [p for p in PIPES if p.startswith(parts[0].lower())]
    if len(kind) != 1:
        return cmd, " " * (len(cmd) + 2) + "^\n" + INVALID
    if len(parts) < 2:
        return cmd, "% Incomplete command."
    return cmd.rstrip(), (kind[0], parts[1].strip())


def apply_pipe(text, kind, pattern):
    try:
        rx = re.compile(pattern)
    except re.error:
        rx = re.compile(re.escape(pattern))
    lines = text.split("\n")
    if kind == "include":
        return "\n".join(l for l in lines if rx.search(l))
    if kind == "exclude":
        return "\n".join(l for l in lines if not rx.search(l))
    if kind == "begin":
        for i, l in enumerate(lines):
            if rx.search(l):
                return "\n".join(lines[i:])
        return ""
    out, keep = [], False                              # section: bloque que empieza sin sangría
    for l in lines:
        if l and not l.startswith(" "):
            keep = bool(rx.search(l))
        if keep and l.strip() != "!":
            out.append(l)
    return "\n".join(out)


def filtered(dispatch, line):
    """Ejecuta `dispatch(comando)` y aplica el filtro '|' si lo hay."""
    cmd, pipe = split_pipe(line)
    out = dispatch(cmd)
    if pipe is None:
        return out
    return apply_pipe(out, *pipe) if isinstance(pipe, tuple) else pipe
