"""BasicSessionMixin: lo común de la sesión de consola IOS (switch y router).

Requisitos de la clase que lo usa:
  atributos  running, startup, mode, closed, history, ctx_lines, clock_offset,
             _pending, _hidden
  métodos    _save(), version_text(), flash_text()
Aporta: prompt de contraseña sin eco (hide_input), login de 'line con 0', enable con
secret/password, copy/write/erase, y los manejadores de la configuración básica.
"""
import calendar
import time

from . import basic as B
from .store import clone

INVALID = "% Invalid input detected at '^' marker."
HISTORY_SIZE = 20


class BasicSessionMixin:
    # --- preguntas pendientes ---------------------------------------------------
    @property
    def hide_input(self):
        """True si lo que se teclea ahora es una contraseña (la consola no debe hacer eco)."""
        return self._pending is not None and self._hidden

    def _ask(self, question, callback, hidden=False):
        self._pending = (question, callback)
        self._hidden = hidden
        return ""

    def _take_pending(self, line):
        """Responde a la pregunta pendiente con `line`."""
        _, callback = self._pending
        self._pending = None
        self._hidden = False
        return callback(line.strip())

    def _remember(self, line):
        if line.strip():
            self.history = (self.history + [line.strip()])[-HISTORY_SIZE:]

    # --- inicio de la consola ------------------------------------------------------
    def console_start(self):
        """Al pulsar RETURN: banner MOTD y, si 'line con 0' tiene login, la clave.

        Si hace falta contraseña deja una pregunta pendiente ('Password: ', sin eco)
        y la consola queda en modo usuario solo si acierta.
        """
        self.mode, self.closed = "user", False
        self._pending, self._hidden = None, False
        out = []
        if self.running["banner_motd"]:
            out.append(self.running["banner_motd"])
        con = self.running["lines"]["con"]
        if con["login"] == "local":
            out.append("\nUser Access Verification\n")
            self._login_local(3)
        elif con["login"] and con["password"]:
            out.append("\nUser Access Verification\n")
            self._login_password(con["password"], 3)
        elif con["login"]:
            out.append("% Password required, but none set")
        return "\n".join(out)

    # --- acceso remoto (telnet / ssh) --------------------------------------------------
    vty_line = None          # None = consola; número = sesión vty (ios_common.vty)

    def vty_start(self, proto, user=None):
        """Banner y autenticación de una conexión entrante, según 'line vty 0 4'."""
        line = self.running["lines"]["vty0_4" if (self.vty_line or 0) <= 4 else "vty5_15"]
        out = []
        if self.running["banner_motd"]:
            out.append(self.running["banner_motd"])
        if proto == "ssh":
            self._ssh_password(user, line["login"] == "local", 3)
        elif line["login"] == "local":
            out.append("\nUser Access Verification\n")
            self._login_local(3)
        elif line["login"] and line["password"]:
            out.append("\nUser Access Verification\n")
            self._login_password(line["password"], 3)
        elif line["login"]:
            self.closed = True
            out.append("\nPassword required, but none set")
        return "\n".join(out)

    def _ssh_password(self, user, local, tries):
        def done(answer):
            u = self.running["users"].get(user)
            ok = local and u is not None and (
                (u.get("secret") and B.check_secret(u["secret"], answer)) or
                (u.get("password") is not None and u.get("password") == answer))
            if ok:
                if u.get("privilege", 1) == 15:
                    self.mode = "priv"
                return ""
            if tries > 1:
                self._ssh_password(user, local, tries - 1)
                return ""
            self.closed = True
            return "% Login invalid"
        self._ask("Password: ", done, hidden=True)

    def _remote(self, proto, host, user=None, port=None):
        host = (self.running.get("hosts") or {}).get(host, host)
        if not B.valid_ip(host):
            return "%% Bad IP address or host name\n%% Unknown command or computer name, or unable " \
                   "to find computer address"
        self._job = {"kind": "remote", "proto": proto, "host": host, "user": user,
                     "port": port or (22 if proto == "ssh" else 23)}
        return ""

    def h_telnet(self, a):
        return self._remote("telnet", a["host"], port=a.get("port"))

    def h_ssh(self, a):
        return self._remote("ssh", a["host"], user=a["user"])

    def _login_password(self, pw, tries):
        def done(answer):
            if answer == pw:
                return ""
            if tries > 1:
                self._login_password(pw, tries - 1)
                return ""
            self.closed = True            # IOS corta la sesión tras 3 intentos
            return "% Bad passwords"
        self._ask("Password: ", done, hidden=True)

    def _login_local(self, tries):
        def got_user(user):
            def got_pw(pw):
                u = self.running["users"].get(user)
                ok = u is not None and ((u.get("secret") and B.check_secret(u["secret"], pw)) or
                                        (u.get("password") is not None and u.get("password") == pw))
                if ok:
                    if u.get("privilege", 1) == 15:
                        self.mode = "priv"
                    return ""
                if tries > 1:
                    self._login_local(tries - 1)
                    return "% Login invalid\n"
                self.closed = True
                return "% Login invalid"
            self._ask("Password: ", got_pw, hidden=True)
            return ""
        self._ask("Username: ", got_user)

    # ======================================================================
    # EXEC comunes
    # ======================================================================
    def h_enable(self, a):
        secret, pw = self.running["enable_secret"], self.running["enable_password"]
        if not secret and not pw and self.vty_line is not None:
            return "% No password set"
        if not secret and not pw:
            self.mode = "priv"
            return ""

        def attempt(tries):
            def done(answer):
                ok = B.check_secret(secret, answer) if secret else answer == pw
                if ok:
                    self.mode = "priv"
                    return ""
                if tries > 1:
                    attempt(tries - 1)
                    return ""
                return "% Bad secrets\n" if secret else "% Bad passwords\n"
            self._ask("Password: ", done, hidden=True)
        attempt(3)
        return ""

    def h_disable(self, a):
        self.mode = "user"

    def h_exit_exec(self, a):
        self.closed = True
        self.mode = "user"
        if self.vty_line is not None:
            return ""
        return "\n%s con0 is now available\n\nPress RETURN to get started." % self.hostname

    def h_configure(self, a):
        self.mode = "config"
        return "Enter configuration commands, one per line.  End with CNTL/Z."

    def _write(self):
        self.startup = clone(self.running)
        self._save()
        return "Building configuration...\n[OK]"

    def h_write_mem(self, a):
        return self._write()

    def h_copy_run_start(self, a):
        def done(answer):
            if answer not in ("", "startup-config"):
                return "%%Error opening flash:%s (Permission denied)" % answer
            return self._write()
        return self._ask("Destination filename [startup-config]? ", done)

    def h_erase_start(self, a):
        def done(answer):
            if answer.lower() not in ("", "y", "yes"):
                return ""
            self.startup = None
            self._save()
            return "[OK]\nErase of nvram: complete\n%SYS-7-NV_BLOCK_INIT: Initialized the geometry of nvram"
        return self._ask("Erasing the nvram filesystem will remove all configuration files! Continue? [confirm]",
                         done)

    # --- show / exec básicos -----------------------------------------------------------
    def h_show_version(self, a):
        return self.version_text()

    def h_show_clock(self, a):
        return B.show_clock(self.clock_offset)

    def h_show_history(self, a):
        return "\n".join("  " + h for h in self.history)

    def h_show_flash(self, a):
        return self.flash_text()

    def h_terminal_length(self, a):
        return ""                       # sin paginador: la terminal tiene historial de 1.000 líneas

    def h_clock_set(self, a):
        t = B.parse_clock(a["when"])
        if t is None:
            return "% Incomplete command."
        self.clock_offset = calendar.timegm(t.timetuple()) - time.time()
        return ""

    # ======================================================================
    # Configuración global básica
    # ======================================================================
    def h_enable_secret(self, a):
        self.running["enable_secret"] = B.secret5(a["pw"])

    def h_enable_password(self, a):
        self.running["enable_password"] = a["pw"]

    def h_no_enable_secret(self, a):
        self.running["enable_secret"] = None

    def h_no_enable_password(self, a):
        self.running["enable_password"] = None

    def h_service_pe(self, a):
        self.running["service_pe"] = True

    def h_no_service_pe(self, a):
        self.running["service_pe"] = False

    def h_banner_motd(self, a):
        text = a["text"]
        delim, rest = text[0], text[1:]
        if delim in rest:                                   # banner motd #Solo personal autorizado#
            self.running["banner_motd"] = rest[:rest.index(delim)]
            return ""
        parts = [rest] if rest else []                      # varias líneas, como IOS

        def more(line):
            if delim in line:
                parts.append(line[:line.index(delim)])
                self.running["banner_motd"] = "\n".join(parts)
                self._save()
                return ""
            parts.append(line)
            self._ask("", more)
            return ""
        self._ask("", more)
        return "Enter TEXT message.  End with the character '%s'." % delim

    def h_no_banner_motd(self, a):
        self.running["banner_motd"] = None

    def h_domain_lookup(self, a):
        self.running["domain_lookup"] = True

    def h_no_domain_lookup(self, a):
        self.running["domain_lookup"] = False

    def h_domain_name(self, a):
        self.running["domain_name"] = a["name"]

    def h_no_domain_name(self, a):
        self.running["domain_name"] = None

    def h_default_gateway(self, a):
        if not B.valid_ip(a["ip"]):
            return INVALID
        self.running["default_gateway"] = a["ip"]

    def h_no_default_gateway(self, a):
        self.running["default_gateway"] = None

    def _user(self, a):
        u = self.running["users"].setdefault(a["user"], {"privilege": 1, "secret": None, "password": None})
        if "priv" in a:
            u["privilege"] = a["priv"]
        return u

    def h_username_secret(self, a):
        u = self._user(a)
        u["secret"], u["password"] = B.secret5(a["pw"]), None

    def h_username_password(self, a):
        u = self._user(a)
        u["password"], u["secret"] = a["pw"], None

    def h_no_username(self, a):
        self.running["users"].pop(a["user"], None)

    def h_line_con(self, a):
        self.ctx_lines = ["con"]
        self.mode = "config-line"

    def h_line_vty(self, a):
        first = a["first"]
        last = a.get("last", first)
        if last < first:
            return "%Invalid line number"
        self.ctx_lines = ([k for k, lo, hi in (("vty0_4", 0, 4), ("vty5_15", 5, 15))
                           if first <= hi and last >= lo])
        self.mode = "config-line"

    # ======================================================================
    # config-line
    # ======================================================================
    def _lines(self):
        return [self.running["lines"][k] for k in self.ctx_lines]

    def h_line_password(self, a):
        for ln in self._lines():
            ln["password"] = a["pw"]

    def h_no_line_password(self, a):
        for ln in self._lines():
            ln["password"] = None

    def h_login(self, a):
        for ln in self._lines():
            ln["login"] = "password"
        if any(ln["password"] is None for ln in self._lines()):
            return "% Login disabled on line 0, until 'password' is set" if self.ctx_lines == ["con"] else ""

    def h_login_local(self, a):
        for ln in self._lines():
            ln["login"] = "local"

    def h_no_login(self, a):
        for ln in self._lines():
            ln["login"] = None

    def h_logging_sync(self, a):
        for ln in self._lines():
            ln["logging_sync"] = True

    def h_no_logging_sync(self, a):
        for ln in self._lines():
            ln["logging_sync"] = False

    def h_exec_timeout(self, a):
        for ln in self._lines():
            ln["exec_timeout"] = [a["m"], a.get("s", 0)]

    def h_no_exec_timeout(self, a):
        for ln in self._lines():
            ln["exec_timeout"] = None

    def _transport(self, kind):
        if "con" in self.ctx_lines:
            return INVALID
        for ln in self._lines():
            ln["transport"] = kind

    def h_transport_all(self, a):
        return self._transport("all")

    def h_transport_none(self, a):
        return self._transport("none")

    def h_transport_ssh(self, a):
        return self._transport("ssh")

    def h_transport_telnet(self, a):
        return self._transport("telnet")
