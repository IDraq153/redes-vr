"""Nombres de interfaz estilo Cisco (Catalyst 2960-24TT) y su mapeo a Linux.

Fa0/1..Fa0/24  <->  eth1..eth24
Gi0/1..Gi0/2   <->  eth25..eth26
"""
import re

FA_PORTS = 24
GI_PORTS = 2

# (nombre largo, abreviatura, cantidad de puertos, texto de ayuda IOS, tipo de medio)
IFACE_TYPES = (
    ("FastEthernet", "Fa", FA_PORTS, "FastEthernet IEEE 802.3", "10/100BaseTX"),
    ("GigabitEthernet", "Gi", GI_PORTS, "GigabitEthernet IEEE 802.3z", "10/100/1000BaseTX"),
)

PORTS = tuple(["Fa0/%d" % n for n in range(1, FA_PORTS + 1)] +
              ["Gi0/%d" % n for n in range(1, GI_PORTS + 1)])

_SHORT = {t[1]: t for t in IFACE_TYPES}
_WORD_RE = re.compile(r"^([A-Za-z]+)(\d+)/(\d+)$")
_RANGE_ITEM_RE = re.compile(r"^\s*([A-Za-z]+)\s*(\d+)/(\d+)\s*(?:-\s*(\d+)\s*)?$")


def match_type(word):
    """'fa', 'f', 'FastEth' -> tupla del tipo; None si no coincide."""
    w = word.lower()
    if not w:
        return None
    for t in IFACE_TYPES:
        if t[0].lower().startswith(w):
            return t
    return None


def make_port(type_word, slot, num):
    t = match_type(type_word)
    if t is None or not str(slot).isdigit() or not str(num).isdigit():
        return None
    n = int(num)
    if int(slot) != 0 or not 1 <= n <= t[2]:
        return None
    return "%s0/%d" % (t[1], n)


def parse_iface_word(word):
    """'fa0/1' / 'FastEthernet0/1' / 'gi0/2' -> 'Fa0/1' ... (None si no vale)."""
    m = _WORD_RE.match(word)
    return make_port(*m.groups()) if m else None


def long_name(port):
    if port.startswith("Po"):
        return "Port-channel" + port[2:]
    return _SHORT[port[:2]][0] + port[2:]


def media_type(port):
    return _SHORT[port[:2]][4]


def port_number(port):
    return int(port.split("/")[1])


def port_to_dev(port):
    if port.startswith("Po"):
        return "po" + port[2:]
    n = port_number(port)
    return "eth%d" % (n if port.startswith("Fa") else FA_PORTS + n)


def dev_to_port(dev):
    if re.fullmatch(r"po[0-9]{1,2}", dev):
        return "Po" + dev[2:]
    m = re.fullmatch(r"eth(\d+)", dev)
    if not m:
        return None
    n = int(m.group(1))
    if 1 <= n <= FA_PORTS:
        return "Fa0/%d" % n
    if FA_PORTS < n <= FA_PORTS + GI_PORTS:
        return "Gi0/%d" % (n - FA_PORTS)
    return None


def normalize_port(text):
    """Acepta 'Fa0/1', 'fastethernet0/1', 'eth1' -> 'Fa0/1'."""
    return parse_iface_word(text.strip()) or dev_to_port(text.strip())


def parse_range(text):
    """'fa0/1 - 5 , gi0/1-2' -> ['Fa0/1', ..., 'Gi0/2'] (None si es inválido)."""
    ports = []
    for item in text.split(","):
        m = _RANGE_ITEM_RE.match(item)
        if not m:
            return None
        t = match_type(m.group(1))
        if t is None or int(m.group(2)) != 0:
            return None
        a = int(m.group(3))
        b = int(m.group(4)) if m.group(4) else a
        if not 1 <= a <= b <= t[2]:
            return None
        for n in range(a, b + 1):
            p = "%s0/%d" % (t[1], n)
            if p not in ports:
                ports.append(p)
    return ports or None
