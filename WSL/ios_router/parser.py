"""Parser genérico: desde el hito 6.4 vive en ios_common/parser.py (compartido con
ios_sim). Este módulo solo lo reexporta para no cambiar los imports del paquete."""
from ios_common.parser import (Token, tokenize, Param, IntParam, WordParam, LineParam,  # noqa: F401
                               Node, add, Result, parse, help_query, format_help)
