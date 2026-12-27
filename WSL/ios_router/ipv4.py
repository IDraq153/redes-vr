"""Utilidades IPv4 (enteros de 32 bits) sin el módulo ipaddress, para mensajes IOS exactos."""
import re

_IP_RE = re.compile(r"^(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})$")


def parse_ip(text):
    """'192.168.10.1' -> int; None si no es una dirección válida."""
    m = _IP_RE.match(text or "")
    if not m:
        return None
    parts = [int(g) for g in m.groups()]
    if any(p > 255 for p in parts):
        return None
    return (parts[0] << 24) | (parts[1] << 16) | (parts[2] << 8) | parts[3]


def fmt_ip(n):
    return "%d.%d.%d.%d" % ((n >> 24) & 255, (n >> 16) & 255, (n >> 8) & 255, n & 255)


def len_to_mask(length):
    return (0xFFFFFFFF << (32 - length)) & 0xFFFFFFFF if length else 0


def mask_to_len(mask):
    """Máscara contigua -> longitud; None si no es contigua."""
    inv = (~mask) & 0xFFFFFFFF
    if inv & (inv + 1):
        return None
    return 32 - inv.bit_length()


def network(ip, length):
    return ip & len_to_mask(length)


def contains(net, length, ip):
    return network(ip, length) == net


def overlaps(net_a, len_a, net_b, len_b):
    short = min(len_a, len_b)
    return network(net_a, short) == network(net_b, short)


def classful_len(ip):
    first = ip >> 24
    if first < 128:
        return 8
    if first < 192:
        return 16
    return 24


def cidr(ip_text, mask_text):
    """('192.168.10.1', '255.255.255.0') -> '192.168.10.1/24'."""
    return "%s/%d" % (ip_text, mask_to_len(parse_ip(mask_text)))
