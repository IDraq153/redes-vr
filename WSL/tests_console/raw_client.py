#!/usr/bin/env python3
"""Cliente de consola en modo raw (como el TerminalPanel de Unity).

    python3 ~/redes-vr/tests_console/raw_client.py pc1 [80 24]

Las teclas van tal cual (Ctrl+C = \\x03, Enter = \\r). Ctrl+] sale.
"""
import os
import select
import socket
import sys
import termios
import tty

node = " ".join(sys.argv[1:]) or "pc1 80 24"
s = socket.create_connection(("127.0.0.1", 5001))
s.sendall((node + "\n").encode())
fd = sys.stdin.fileno()
old = termios.tcgetattr(fd)
tty.setraw(fd)
try:
    while True:
        r, _, _ = select.select([s, fd], [], [])
        if s in r:
            data = s.recv(4096)
            if not data:
                break
            os.write(sys.stdout.fileno(), data)
        if fd in r:
            k = os.read(fd, 1024)
            if b"\x1d" in k:          # Ctrl+]
                break
            s.sendall(k)
finally:
    termios.tcsetattr(fd, termios.TCSADRAIN, old)
    print("\r\n[cliente cerrado]")
