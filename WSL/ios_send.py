#!/usr/bin/env python3
"""ios_send.py - manda comandos a una consola IOS de console_server.py (pruebas, hito 6.4).

Uso:  python3 ios_send.py NODO archivo.txt        (una orden por línea; '#' = comentario)
      python3 ios_send.py NODO - <<'X' ... X      (desde stdin)
Pulsa RETURN al empezar (banner/login) y espera la salida de cada orden; el ping
y el traceroute del router esperan hasta que vuelve el prompt.
"""
import socket
import sys
import time

HOST, PORT = "127.0.0.1", 5001


def main():
    if len(sys.argv) != 3:
        sys.exit(__doc__)
    node, src = sys.argv[1], sys.argv[2]
    text = sys.stdin.read() if src == "-" else open(src, encoding="utf-8").read()
    lines = [l.rstrip("\n") for l in text.splitlines() if not l.lstrip().startswith("#")]
    s = socket.create_connection((HOST, PORT))
    s.sendall((node + "\n").encode())
    out = b""

    def read(wait):
        nonlocal out
        s.settimeout(wait)
        end = time.time() + wait
        try:
            while True:
                d = s.recv(65536)
                if not d:
                    return False
                out += d
                if out.rstrip().endswith((b"#", b">", b"?", b":")) and time.time() > end - wait + 0.3:
                    s.settimeout(0.3)
        except socket.timeout:
            return True

    read(1.5)
    s.sendall(b"\r")
    read(1.0)
    for l in lines:
        s.sendall(l.encode() + b"\r")
        slow = l.split()[:1] and l.split()[0].lower() in ("ping", "traceroute", "tr", "do", "ssh", "telnet", "show")
        if not read(25 if slow else 0.8):
            break
    s.close()
    sys.stdout.write(out.decode("utf-8", "replace").replace("\r", ""))


if __name__ == "__main__":
    main()
