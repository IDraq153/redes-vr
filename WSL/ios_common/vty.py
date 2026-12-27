"""SessionView: una sesión vty sobre el MISMO equipo que la consola.

La running-config y el estado del equipo son los de la sesión base; el modo, el prompt,
las preguntas pendientes, etc. son propios. Cada acceso intercambia esos campos de forma
síncrona (sin await en medio), así que es seguro dentro del bucle asyncio.
"""
from contextlib import contextmanager

_FIELDS = {
    "mode": lambda: "user", "closed": lambda: False, "_pending": lambda: None,
    "_hidden": lambda: False, "pending_input": lambda: "", "history": list,
    "ctx_ports": list, "ctx_vlans": list, "ctx_lines": list, "ctx_svi": lambda: None,
    "ctx_iface": lambda: None, "ctx_pid": lambda: None, "ctx_acl": lambda: None,
    "ctx_pool": lambda: None, "terminal_length": lambda: None, "_job": lambda: None,
    "_do_offset": lambda: 0, "_line": lambda: "", "monitor": lambda: False,
    "vty_line": lambda: None,
}


class SessionView:
    def __init__(self, base, vty_line):
        state = {k: f() for k, f in _FIELDS.items() if hasattr(base, k)}
        state["vty_line"] = vty_line
        object.__setattr__(self, "_base", base)
        object.__setattr__(self, "_state", state)

    @contextmanager
    def _swap(self):
        base, state = self._base, self._state
        saved = {k: getattr(base, k, None) for k in state}
        for k, v in state.items():
            setattr(base, k, v)
        try:
            yield base
        finally:
            for k in state:
                state[k] = getattr(base, k)
                setattr(base, k, saved[k])

    def __getattr__(self, name):
        if name in self._state:
            return self._state[name]
        with self._swap() as base:
            value = getattr(base, name)
        if not callable(value):
            return value

        def call(*args, **kwargs):
            with self._swap() as base:
                return getattr(base, name)(*args, **kwargs)
        return call

    def __setattr__(self, name, value):
        if name in self._state:
            self._state[name] = value
        else:
            setattr(self._base, name, value)
