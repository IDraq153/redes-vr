"""Direcciones MAC en los formatos de IOS (0002.4a3b.1c01) y de Linux (02:00:00:00:10:01).

Común a switch (port security, show spanning-tree, tabla MAC) y router (hito 7a).
"""
import re

_IOS_RE = re.compile(r"^([0-9A-Fa-f]{1,4})\.([0-9A-Fa-f]{1,4})\.([0-9A-Fa-f]{1,4})$")
_LINUX_RE = re.compile(r"^[0-9A-Fa-f]{2}([:-][0-9A-Fa-f]{2}){5}$")
_BARE_RE = re.compile(r"^[0-9A-Fa-f]{12}$")


def normalize(text):
    """'0002.4A3B.1C01', '00:02:4a:3b:1c:01', '00024a3b1c01' -> '00024a3b1c01' (None si no vale)."""
    text = (text or "").strip()
    m = _IOS_RE.match(text)
    if m:
        return "".join(g.zfill(4) for g in m.groups()).lower()
    if _LINUX_RE.match(text):
        return re.sub(r"[:-]", "", text).lower()
    if _BARE_RE.match(text):
        return text.lower()
    return None


def to_ios(text):
    """Cualquier formato -> 'hhhh.hhhh.hhhh' (minúsculas, como IOS)."""
    h = normalize(text)
    return None if h is None else "%s.%s.%s" % (h[0:4], h[4:8], h[8:12])


def to_linux(text):
    """Cualquier formato -> 'hh:hh:hh:hh:hh:hh' (para bridge fdb / nftables)."""
    h = normalize(text)
    return None if h is None else ":".join(h[i:i + 2] for i in range(0, 12, 2))


def is_unicast(text):
    """IOS rechaza MAC multicast/broadcast en port-security (bit I/G del primer octeto)."""
    h = normalize(text)
    return h is not None and not int(h[0:2], 16) & 1


def from_bridge_id(bid):
    """'8000.0242ac110002' (sysfs bridge_id/root_id) -> (prioridad, '0242.ac11.0002')."""
    m = re.match(r"^([0-9A-Fa-f]{4})\.([0-9A-Fa-f]{12})$", (bid or "").strip())
    if not m:
        return None
    return int(m.group(1), 16), to_ios(m.group(2))
