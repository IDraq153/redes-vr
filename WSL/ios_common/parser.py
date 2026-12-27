"""Parser genérico tipo IOS: árbol de comandos, abreviaturas, '?' y errores.

Común a ios_sim (switch) e ios_router (router) desde el hito 6.4. Proviene del
parser de ios_sim (6.2) con el único cambio de ios_router: las palabras clave
se comparan sin distinguir mayúsculas (`dot1Q`). Los parámetros específicos de
cada equipo (VLAN, Fa0/N, Gi0/N.S, IPv4...) viven en cada paquete.
"""
import re


class Token:
    __slots__ = ("text", "start")

    def __init__(self, text, start):
        self.text, self.start = text, start


def tokenize(line):
    return [Token(m.group(), m.start()) for m in re.finditer(r"\S+", line)]


# --- parámetros ---------------------------------------------------------------
class Param:
    def __init__(self, name, text=""):
        self.name, self.text = name, text

    def match(self, tokens, i, line):
        """Devuelve (valor, tokens_consumidos) o None."""
        raise NotImplementedError

    def help_lines(self):
        return []


class IntParam(Param):
    def __init__(self, name, lo, hi, text):
        super().__init__(name, text)
        self.lo, self.hi = lo, hi

    def match(self, tokens, i, line):
        t = tokens[i].text
        if t.isdigit() and self.lo <= int(t) <= self.hi:
            return int(t), 1
        return None

    def help_lines(self):
        return [("<%d-%d>" % (self.lo, self.hi), self.text)]


class WordParam(Param):
    def match(self, tokens, i, line):
        return tokens[i].text, 1

    def help_lines(self):
        return [("WORD", self.text)]


class MacParam(Param):
    """H.H.H (formato IOS). Devuelve 'hhhh.hhhh.hhhh' en minúsculas (hito 7a)."""

    def match(self, tokens, i, line):
        from .macaddr import to_ios
        t = tokens[i].text
        if "." not in t:
            return None
        mac = to_ios(t)
        return (mac, 1) if mac else None

    def help_lines(self):
        return [("H.H.H", self.text)]


class LineParam(Param):
    """Consume el resto de la línea (description, do)."""

    def match(self, tokens, i, line):
        return line[tokens[i].start:].rstrip(), len(tokens) - i

    def help_lines(self):
        return [("LINE", self.text)]


# --- árbol --------------------------------------------------------------------
class Node:
    def __init__(self, keyword=None, help="", param=None):
        self.keyword, self.help, self.param = keyword, help, param
        self.children = []
        self.handler = None


def add(root, spec, handler):
    """spec: lista de (palabra, ayuda) o Param."""
    node = root
    for item in spec:
        if isinstance(item, Param):
            found = next((c for c in node.children if c.param is not None
                          and c.param.name == item.name and type(c.param) is type(item)), None)
            if found is None:
                found = Node(param=item)
                node.children.append(found)
        else:
            kw, text = item
            found = next((c for c in node.children if c.keyword == kw), None)
            if found is None:
                found = Node(keyword=kw, help=text)
                node.children.append(found)
        node = found
    node.handler = handler
    return node


class Result:
    def __init__(self, status, node=None, args=None, pos=0, index=0):
        self.status = status        # ok | empty | invalid | ambiguous | incomplete
        self.node = node
        self.args = args or {}
        self.pos = pos              # columna del error (para el '^')
        self.index = index          # índice del token con error

    @property
    def handler(self):
        return self.node.handler if self.node else None


def _common_prefix(a, b):
    n = 0
    for x, y in zip(a, b):
        if x != y:
            break
        n += 1
    return n


def _walk(root, tokens, line):
    node, args, i = root, {"_pos": {}}, 0
    while i < len(tokens):
        tok = tokens[i]
        low = tok.text.lower()
        kws = [c for c in node.children if c.keyword]
        exact = [c for c in kws if c.keyword.lower() == low]
        cand = exact or [c for c in kws if c.keyword.lower().startswith(low)]
        if len(cand) == 1:
            node = cand[0]
            i += 1
            continue
        if len(cand) > 1:
            return Result("ambiguous", node, args, tok.start, i)
        for c in node.children:
            if c.param is None:
                continue
            r = c.param.match(tokens, i, line)
            if r is not None:
                args[c.param.name] = r[0]
                args["_pos"][c.param.name] = tok.start
                i += r[1]
                node = c
                break
        else:
            off = max([_common_prefix(low, c.keyword.lower()) for c in kws] or [0])
            return Result("invalid", node, args, tok.start + off, i)
    return Result("ok", node, args)


def parse(root, line):
    tokens = tokenize(line)
    if not tokens:
        return Result("empty")
    res = _walk(root, tokens, line)
    if res.status == "ok" and res.node.handler is None:
        res.status = "incomplete"
    return res


def help_query(root, text):
    """Ayuda para `text?`.

    Devuelve (status, payload):
      ("list", [(etiqueta, ayuda), ...])  -> 'show ?'
      ("partial", [palabras])             -> 'sh?'
      ("invalid", pos) / ("ambiguous", None) / ("unrecognized", None)
    """
    tokens = tokenize(text)
    partial = None
    if tokens and text and not text[-1].isspace():
        partial = tokens.pop()
    res = _walk(root, tokens, text)
    if res.status == "invalid":
        return "invalid", res.pos
    if res.status == "ambiguous":
        return "ambiguous", None
    node = res.node
    if partial is not None:
        low = partial.text.lower()
        words = sorted(c.keyword for c in node.children
                       if c.keyword and c.keyword.lower().startswith(low))
        return ("partial", words) if words else ("unrecognized", None)
    lines = sorted(((c.keyword, c.help) for c in node.children if c.keyword),
                   key=lambda kv: kv[0].lower())
    for c in node.children:
        if c.param is not None:
            lines += c.param.help_lines()
    if node.handler is not None:
        lines.append(("<cr>", ""))
    return "list", lines


def format_help(lines):
    width = max(len(label) for label, _ in lines)
    return "\n".join(("  %-*s  %s" % (width, label, text)).rstrip() for label, text in lines)
