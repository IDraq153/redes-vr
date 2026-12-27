"""Listas de VLAN estilo IOS: '10,20,30-35' <-> [10, 20, 30, ..., 35]."""
import re

VLAN_MIN, VLAN_MAX = 1, 4094
ALL = "1-4094"
NONE = "none"


def parse_vlan_list(text):
    """Devuelve la lista ordenada de VLANs, o None si el texto no es válido."""
    if not text or not re.fullmatch(r"[0-9,\-]+", text):
        return None
    out = set()
    for part in text.split(","):
        if not part:
            return None
        a, sep, b = part.partition("-")
        if not a.isdigit() or (sep and not b.isdigit()):
            return None
        lo = int(a)
        hi = int(b) if sep else lo
        if not VLAN_MIN <= lo <= hi <= VLAN_MAX:
            return None
        out.update(range(lo, hi + 1))
    return sorted(out)


def compress(vids):
    """[1,10,11,12,20] -> '1,10-12,20'  (lista vacía -> 'none')."""
    vids = sorted(set(vids))
    if not vids:
        return NONE
    parts, start, prev = [], vids[0], vids[0]
    for v in vids[1:] + [None]:
        if v is not None and v == prev + 1:
            prev = v
            continue
        if prev - start >= 2:
            parts.append("%d-%d" % (start, prev))
        elif prev == start:
            parts.append(str(start))
        else:
            parts.append("%d,%d" % (start, prev))
        if v is not None:
            start = prev = v
    return ",".join(parts)


def expand(spec):
    """Inverso de compress: '1-4094' / 'none' / '10,20' -> lista."""
    if spec == NONE:
        return []
    return parse_vlan_list(spec) or []
