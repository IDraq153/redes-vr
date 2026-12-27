"""Lectura de /sys/class/net/... en UNA sola llamada al contenedor (hito 7a).

`dump_argv(paths)` devuelve un argv (sh -c con un guion FIJO; las rutas se validan y se
pasan como argumentos posicionales, nunca dentro del guion) que imprime cada archivo
legible como 'ruta:valor', igual que `grep -r . DIR`. `parse_dump(texto)` lo convierte
en {ruta: valor}. Lo usa ios_sim para `show spanning-tree` (bridge/* y brif/*/*).
"""
import re

_SAFE_PATH = re.compile(r"^/sys/class/net/[A-Za-z0-9_.-]{1,15}(/[A-Za-z0-9_.*-]+)*$")

# Para cada argumento (un glob): imprime 'archivo:contenido' de los archivos regulares
# legibles. Los archivos de solo escritura (flush) se saltan. Sin datos del usuario.
_SCRIPT = ('for g in "$@"; do for f in $g; do '
           '[ -f "$f" ] && [ -r "$f" ] && v=$(cat "$f" 2>/dev/null) && echo "$f:$v"; '
           'done; done; true')


def dump_argv(globs):
    for g in globs:
        if not _SAFE_PATH.match(g) or "/." in g:          # sin '..' ni archivos ocultos
            raise ValueError("ruta sysfs no permitida: %r" % g)
    return ["sh", "-c", _SCRIPT, "sysfs-dump"] + list(globs)


def parse_dump(text):
    """'ruta:valor' por línea -> {ruta: valor}. Ignora líneas sin ':' (errores, vacías)."""
    out = {}
    for line in (text or "").splitlines():
        path, sep, value = line.partition(":")
        if sep and path.startswith("/"):
            out[path.strip()] = value.strip()
    return out


def subtree(values, prefix):
    """{ruta: valor} -> {resto_de_la_ruta: valor} para las rutas bajo `prefix/`."""
    prefix = prefix.rstrip("/") + "/"
    return {p[len(prefix):]: v for p, v in values.items() if p.startswith(prefix)}


def to_int(text, default=None):
    """'32768' / '0x8001' -> int."""
    try:
        t = (text or "").strip()
        return int(t, 16) if t.lower().startswith("0x") else int(t)
    except ValueError:
        return default
