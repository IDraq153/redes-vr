"""Paginación '--More--' de IOS. La usa la consola (console_server), no la sesión.

    pager = Pager(texto, session.terminal_length)      # 0 = sin pausas
    out, more = pager.first()                          # si more: escribir out + MORE
    out, more = pager.key(" " | "\\r" | "q")            # espacio = página, Enter = línea
Antes de escribir `out` tras una tecla hay que borrar el aviso con ERASE.
"""
MORE = " --More-- "
ERASE = "\r" + " " * len(MORE) + "\r"


class Pager:
    def __init__(self, text, length=24):
        self.lines = text.rstrip("\n").split("\n")
        self.page = max(length - 1, 1) if length else 0

    def _take(self, n):
        out, self.lines = self.lines[:n], self.lines[n:]
        return "\n".join(out), bool(self.lines)

    def first(self):
        return self._take(self.page or len(self.lines))

    def key(self, ch):
        if ch == " ":
            return self._take(self.page)
        if ch in ("\r", "\n"):
            return self._take(1)
        self.lines = []                                # q, Ctrl+C o cualquier otra
        return "", False
