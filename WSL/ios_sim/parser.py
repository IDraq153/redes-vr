"""Parser del switch: el genérico (árbol, abreviaturas, '?', errores) está en
ios_common/parser.py desde el hito 6.4; aquí quedan los parámetros propios del
Catalyst (lista de VLAN, Fa0/N, interface vlan N, interface range)."""
import re

from ios_common.parser import (Token, tokenize, Param, IntParam, WordParam, LineParam,  # noqa: F401
                               Node, add, Result, parse, help_query, format_help)
from .interfaces import IFACE_TYPES, match_type, make_port, parse_iface_word, parse_range
from .vlanlist import parse_vlan_list


class VlanListParam(Param):
    def match(self, tokens, i, line):
        v = parse_vlan_list(tokens[i].text)
        return (v, 1) if v else None

    def help_lines(self):
        return [("WORD", self.text)]


class IfaceParam(Param):
    """'fa0/1' (1 token) o 'FastEthernet 0/1' (2 tokens)."""

    def match(self, tokens, i, line):
        port = parse_iface_word(tokens[i].text)
        if port:
            return port, 1
        if (i + 1 < len(tokens) and re.fullmatch(r"[A-Za-z]+", tokens[i].text)
                and match_type(tokens[i].text)):
            m = re.fullmatch(r"(\d+)/(\d+)", tokens[i + 1].text)
            if m:
                port = make_port(tokens[i].text, m.group(1), m.group(2))
                if port:
                    return port, 2
        return None

    def help_lines(self):
        return [(t[0], t[3]) for t in IFACE_TYPES]


class SviParam(Param):
    """'vlan1', 'vlan 1', 'Vlan 10', 'vl1' (hito 6.3b: interface vlan N)."""
    _RE = re.compile(r"(?i)^v(?:l(?:an?)?)?(\d*)$")

    def match(self, tokens, i, line):
        m = self._RE.match(tokens[i].text)
        if not m:
            return None
        if m.group(1):
            vid, n = int(m.group(1)), 1
        elif i + 1 < len(tokens) and tokens[i + 1].text.isdigit():
            vid, n = int(tokens[i + 1].text), 2
        else:
            return None
        return (vid, n) if 1 <= vid <= 4094 else None

    def help_lines(self):
        return [("Vlan", "Catalyst Vlans")]


class RangeParam(Param):
    """Resto de la línea con la sintaxis de 'interface range'."""

    def match(self, tokens, i, line):
        ports = parse_range(line[tokens[i].start:])
        return (ports, len(tokens) - i) if ports else None

    def help_lines(self):
        return [(t[0], t[3]) for t in IFACE_TYPES]
