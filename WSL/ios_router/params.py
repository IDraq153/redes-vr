"""Parámetros del parser específicos del router (IPv4, interfaz Gi, área OSPF)."""
import re

from .parser import Param
from .ipv4 import parse_ip, fmt_ip
from .interfaces import (IFACE_TYPES, LOOPBACK, SHOW_LOOPBACK_HELP, match_type, match_loopback,
                         make_loopback, parse_iface_word, parse_iface_number)


class IPv4Param(Param):
    """A.B.C.D. Devuelve el texto normalizado ('010.1.1.1' -> '10.1.1.1')."""

    def match(self, tokens, i, line):
        n = parse_ip(tokens[i].text)
        return (fmt_ip(n), 1) if n is not None else None

    def help_lines(self):
        return [("A.B.C.D", self.text)]


class RouterIfaceParam(Param):
    """'g0/0', 'gi0/0.10', 'lo0' (1 token) o 'GigabitEthernet 0/0.10', 'loopback 0' (2 tokens)."""

    def match(self, tokens, i, line):
        name = parse_iface_word(tokens[i].text)
        if name:
            return name, 1
        if i + 1 < len(tokens) and re.fullmatch(r"[A-Za-z]+", tokens[i].text):
            if match_type(tokens[i].text):
                name = parse_iface_number(tokens[i].text, tokens[i + 1].text)
                if name:
                    return name, 2
            if match_loopback(tokens[i].text) and tokens[i + 1].text.isdigit():
                name = make_loopback(tokens[i + 1].text)
                if name:
                    return name, 2
        return None

    def help_lines(self):
        lines = [(t[0], t[2]) for t in IFACE_TYPES]
        return lines + ([(LOOPBACK[0], LOOPBACK[2])] if SHOW_LOOPBACK_HELP else [])


class AreaParam(Param):
    """Área OSPF: '<0-4294967295>' o 'A.B.C.D'. Se guarda tal como se escribió."""

    def match(self, tokens, i, line):
        t = tokens[i].text
        if t.isdigit() and int(t) <= 4294967295:
            return str(int(t)), 1
        n = parse_ip(t)
        return (fmt_ip(n), 1) if n is not None else None

    def help_lines(self):
        return [("<0-4294967295>", "OSPF area ID as a decimal value"),
                ("A.B.C.D", "OSPF area ID in IP address format")]
