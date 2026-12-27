"""Interfaces de un ISR 1941/2911 de Packet Tracer y su mapeo a Linux.

Nombres canónicos internos: 'Gi0/0' (física) y 'Gi0/0.10' (subinterfaz).
Mapeo por defecto (configurable con InterfaceMap):
    Gi0/N    <-> eth(N+1)          (Gi0/0 = eth1 = R1/P01 en Unity/LabBridge)
    Gi0/N.S  <-> eth(N+1).S        (dispositivo VLAN de Linux; el VID lo da
                                    'encapsulation dot1Q', no el número S)
    LoN      <-> loN               (hito 7a: interfaz 'dummy' de Linux)
Con puertos persistentes (ethN = bridge, cable = nicN; ver redes-vr.clab.yml)
`InterfaceMap(cable_prefix="nic")` da el veth del cable: nic(N+1) (hito 7a).
"""
import re

# (nombre largo, abreviatura, texto de ayuda IOS)
IFACE_TYPES = (
    ("GigabitEthernet", "Gi", "GigabitEthernet IEEE 802.3z"),
)
MODELS = {"1941": 2, "2911": 3}      # puertos Gi0/x integrados
DEFAULT_MODEL = "2911"
SUB_MAX = 4294967295
IFNAMSIZ = 15                         # límite de nombres de interfaz en Linux

# Loopback (hito 7a): se acepta 'lo0', 'Loopback0', 'loopback 0'. No sale en la ayuda
# de 'interface ?' para no cambiar la salida fijada por las pruebas de 6.4
# (IOS sí la lista: poner SHOW_LOOPBACK_HELP = True si se acepta ese cambio).
LOOPBACK = ("Loopback", "Lo", "Loopback interface")
LOOP_MAX = 2147483647
SHOW_LOOPBACK_HELP = False

_SHORT = {t[1]: t for t in IFACE_TYPES}
_SHORT["Lo"] = LOOPBACK
_LOOP_WORD_RE = re.compile(r"^([A-Za-z]+)(\d+)$")
_WORD_RE = re.compile(r"^([A-Za-z]+)(\d+)/(\d+)(?:\.(\d+))?$")
_NUM_RE = re.compile(r"^(\d+)/(\d+)(?:\.(\d+))?$")


def match_type(word):
    """'g', 'gi', 'GigabitEth' -> tupla del tipo; None si no coincide."""
    w = word.lower()
    if not w:
        return None
    for t in IFACE_TYPES:
        if t[0].lower().startswith(w):
            return t
    return None


def make_name(type_word, slot, port, sub=None):
    """Valida la SINTAXIS (slot 0, puerto 0-9, sub 1-4294967295). La existencia
    del puerto según el modelo la comprueba la sesión."""
    t = match_type(type_word)
    if t is None or int(slot) != 0 or not 0 <= int(port) <= 9:
        return None
    name = "%s0/%d" % (t[1], int(port))
    if sub is not None:
        if not 1 <= int(sub) <= SUB_MAX:
            return None
        name += ".%d" % int(sub)
    return name


def match_loopback(word):
    """'l', 'lo', 'Loop' -> True (prefijo de 'loopback')."""
    return bool(word) and "loopback".startswith(word.lower())


def make_loopback(num):
    n = int(num)
    return "Lo%d" % n if 0 <= n <= LOOP_MAX else None


def parse_iface_word(word):
    """'g0/0' / 'GigabitEthernet0/0.10' / 'lo0' -> 'Gi0/0' / 'Gi0/0.10' / 'Lo0' (None si no vale)."""
    m = _WORD_RE.match(word)
    if m:
        return make_name(*m.groups())
    m = _LOOP_WORD_RE.match(word)
    if m and match_loopback(m.group(1)):
        return make_loopback(m.group(2))
    return None


def parse_iface_number(type_word, text):
    m = _NUM_RE.match(text)
    return make_name(type_word, *m.groups()) if m else None


def is_sub(name):
    return "." in name


def is_loop(name):
    return name.startswith("Lo")


def loop_number(name):
    return int(name[2:])


def parent(name):
    return name.split(".")[0]


def sub_number(name):
    return int(name.split(".")[1]) if is_sub(name) else 0


def port_index(name):
    if is_loop(name):
        return loop_number(name)
    return int(parent(name).split("/")[1])


def long_name(name):
    return _SHORT[name[:2]][0] + name[2:]


def sort_key(name):
    return (name[:2], port_index(name), sub_number(name))


class InterfaceMap:
    """Puertos físicos del modelo y su nombre Linux.

    ports:     cantidad de Gi0/x (2 = 1941, 3 = 2911; 4 si se usan los 4 RJ45
               del modelo Router_1U de Unity).
    offset:    Gi0/N -> eth(N+offset). Por defecto 1 (eth0 es la gestión de Docker).
    overrides: {'Gi0/2': 'eth9'} para casos especiales.
    """

    def __init__(self, ports=None, offset=1, overrides=None, model=DEFAULT_MODEL, cable_prefix=None):
        n = MODELS[model] if ports is None else int(ports)
        self.model = model
        self.physical = tuple("Gi0/%d" % i for i in range(n))
        self.offset = offset
        self.overrides = dict(overrides or {})
        # hito 7a: puertos persistentes (ethN bridge + cable nicN). Con "nic", 'shutdown'
        # baja también nicN para que el equipo de enfrente vea el enlace caído.
        self.cable_prefix = cable_prefix

    def cable_dev(self, port):
        """veth del cable del puerto físico (nicN) o None si el puerto ES el veth."""
        if not self.cable_prefix or is_loop(port):
            return None
        return "%s%d" % (self.cable_prefix, port_index(port) + self.offset)

    def dev(self, name):
        if is_loop(name):
            return "lo%d" % loop_number(name)
        p = parent(name)
        base = self.overrides.get(p, "eth%d" % (port_index(p) + self.offset))
        return base + (".%d" % sub_number(name) if is_sub(name) else "")

    def port_of_dev(self, dev):
        for p in self.physical:
            if self.dev(p) == dev:
                return p
        return None

    def valid(self, name):
        """El puerto existe en este modelo y el nombre Linux cabe en IFNAMSIZ."""
        if is_loop(name):
            return 0 <= loop_number(name) <= LOOP_MAX
        return parent(name) in self.physical and len(self.dev(name)) <= IFNAMSIZ
