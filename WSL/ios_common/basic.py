"""Configuración básica de IOS común a switch y router (CCNA 1, hito 6.3b -> ios_common 6.4).

Estado y formato: enable secret/password, service password-encryption, banner motd,
username, ip domain-lookup/domain-name, ip default-gateway, line con 0 / line vty,
clock set. Lo específico del equipo (SVI del switch, show version) va en cada paquete.
"""
import base64
import datetime
import hashlib
import ipaddress
import time

# Cisco "type 7" (Vigenere de IOS, reversible): lo que muestra la running-config con
# 'service password-encryption'.
_XLAT = "dsfd;kfoA,.iyewrkldJKDHSUBsgvca69834ncxv9873254k;fg87"


def type7(plain, seed=8):
    return "%02d" % seed + "".join("%02X" % (ord(c) ^ ord(_XLAT[(seed + i) % len(_XLAT)]))
                                   for i, c in enumerate(plain))


def secret5(plain, salt="mERr"):
    """Imitacion de 'enable secret 5 $1$...' (md5-crypt): no reversible, determinista."""
    h = base64.b64encode(hashlib.md5((salt + plain).encode()).digest()).decode()
    h = h.replace("+", ".").replace("=", "")[:22]
    return "$1$%s$%s" % (salt, h)


def check_secret(stored, plain):
    return stored == secret5(plain, stored.split("$")[2] if stored.count("$") >= 3 else "mERr")


def default_line():
    return {"password": None, "login": None, "logging_sync": False, "exec_timeout": None,
            "transport": None}


def valid_ip(text):
    try:
        ipaddress.IPv4Address(text)
        return True
    except ValueError:
        return False


def valid_mask(text):
    try:
        ipaddress.IPv4Network("0.0.0.0/" + text)
        return valid_ip(text)
    except ValueError:
        return False


def pw_text(cfg, plain):
    """Como se ve una password en la running-config."""
    return ("7 " + type7(plain)) if cfg.get("service_pe") else plain


# --- reloj ------------------------------------------------------------------
_BOOT = time.time()


def now(offset):
    return datetime.datetime.utcfromtimestamp(time.time() + offset)


def show_clock(offset):
    t = now(offset)
    return "*%d:%02d:%02d.%03d UTC %s" % (t.hour, t.minute, t.second, t.microsecond // 1000,
                                          t.strftime("%a %b %d %Y").replace(" 0", " "))


def parse_clock(text):
    """'10:30:00 29 nov 2026' o '10:30:00 nov 29 2026' -> datetime (None si no vale)."""
    for fmt in ("%H:%M:%S %d %b %Y", "%H:%M:%S %b %d %Y", "%H:%M %d %b %Y", "%H:%M %b %d %Y"):
        try:
            return datetime.datetime.strptime(" ".join(text.split()), fmt)
        except ValueError:
            continue
    return None


def uptime():
    s = int(time.time() - _BOOT)
    d, s = divmod(s, 86400)
    h, s = divmod(s, 3600)
    m = s // 60
    parts = (["%d days" % d] if d else []) + (["%d hours" % h] if h else []) + ["%d minutes" % m]
    return ", ".join(parts)




def default_basic():
    """Campos básicos de la config (se mezclan con default_config de cada equipo)."""
    vty = default_line()
    vty["login"] = "password"            # 'line vty 0 4 / login' por defecto (2960 e ISR)
    vty2 = dict(vty)
    return {
        "enable_secret": None,           # hash $1$...
        "enable_password": None,         # texto plano (se cifra al mostrar si hay service p-e)
        "service_pe": False,
        "banner_motd": None,
        "domain_lookup": True,
        "domain_name": None,
        "default_gateway": None,
        "users": {},                     # nombre -> {"privilege": 1, "secret": hash | None, "password": txt | None}
        "lines": {"con": default_line(), "vty0_4": vty, "vty5_15": vty2},
    }


BASIC_SCALARS = ("enable_secret", "enable_password", "service_pe", "banner_motd", "domain_lookup",
                 "domain_name", "default_gateway")


def normalize_basic(base, cfg):
    """Copia sobre `base` (default_config del equipo) los campos básicos de `cfg`."""
    for k in BASIC_SCALARS:
        if k in cfg:
            base[k] = cfg[k]
    base["users"].update(cfg.get("users", {}))
    for k, line in cfg.get("lines", {}).items():
        if k in base["lines"]:
            base["lines"][k].update(line)
    return base


# --- formato en la running-config ---------------------------------------------
def line_block(cfg, title, line, vty):
    L = [title]
    if line["exec_timeout"] is not None:
        m, sec = line["exec_timeout"]
        L.append(" exec-timeout %d %d" % (m, sec))
    if line["password"]:
        L.append(" password %s" % pw_text(cfg, line["password"]))
    if line["logging_sync"]:
        L.append(" logging synchronous")
    if line["login"] == "local":
        L.append(" login local")
    elif line["login"]:
        L.append(" login")
    if vty and line["transport"]:
        L.append(" transport input %s" % line["transport"])
    return L


def service_pe_line(cfg):
    return "service password-encryption" if cfg["service_pe"] else "no service password-encryption"


def enable_lines(cfg):
    L = []
    if cfg["enable_secret"]:
        L.append("enable secret 5 %s" % cfg["enable_secret"])
    if cfg["enable_password"]:
        L.append("enable password %s" % pw_text(cfg, cfg["enable_password"]))
    return L


def domain_lines(cfg):
    L = []
    if not cfg["domain_lookup"]:
        L.append("no ip domain-lookup")
    if cfg["domain_name"]:
        L.append("ip domain-name %s" % cfg["domain_name"])
    return L


def user_lines(cfg):
    L = []
    for name in sorted(cfg["users"]):
        u = cfg["users"][name]
        pr = " privilege %d" % u["privilege"] if u.get("privilege", 1) != 1 else ""
        if u.get("secret"):
            L.append("username %s%s secret 5 %s" % (name, pr, u["secret"]))
        else:
            L.append("username %s%s password %s" % (name, pr, pw_text(cfg, u.get("password") or "")))
    return L


def banner_lines(cfg):
    if cfg["banner_motd"] is None:
        return []
    return ["banner motd ^C%s^C" % cfg["banner_motd"], "!"]
