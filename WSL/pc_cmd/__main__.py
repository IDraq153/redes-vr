"""Consola de prueba en la terminal.

  python3 -m pc_cmd --node pc1                         # simulada (sin Docker)
  sudo python3 -m pc_cmd --node pc1 --docker clab-redes-vr-pc1   # real

Comandos extra de la demo (empiezan con '!'):
  !static IP MASCARA [GATEWAY] [DNS]   IP Configuration > Static
  !dhcp                                IP Configuration > DHCP
  !config                              get_config() (lo que leeria Unity)
  !cable up|down                       solo en modo simulado
  !pool IP/PFX GW [DNS]                servidor DHCP simulado
Ctrl+C corta 'ping -t' / 'tracert'.  'exit' sale.
"""
import argparse
import sys
import threading

from .backend import DockerExecExecutor
from .session import PCSession
from .sim import SimulatedExecutor


def main(argv=None):
    ap = argparse.ArgumentParser(prog="pc_cmd")
    ap.add_argument("--node", default="pc1")
    ap.add_argument("--docker", metavar="CONTENEDOR",
                    help="ejecutar en el contenedor real")
    ap.add_argument("--show-commands", action="store_true",
                    help="mostrar los argv que se mandan al contenedor")
    a = ap.parse_args(argv)

    if a.docker:
        ex = DockerExecExecutor(a.docker)
        sim = None
    else:
        num = int("".join(c for c in a.node if c.isdigit()) or 1)
        ex = sim = SimulatedExecutor(num)
    if a.show_commands:
        inner = ex

        class Show(object):
            def run(self, argv, input=None):
                sys.stderr.write("  [exec] %s\n" % " ".join(argv))
                return inner.run(argv, input)
        ex = Show()
    s = PCSession(a.node, executor=ex)
    print("Packet Tracer PC Command Line 1.0 (REDES-VR %s)" % a.node.upper())

    while not s.closed:
        try:
            line = input(s.prompt)
        except (EOFError, KeyboardInterrupt):
            print()
            break
        if line.startswith("!"):
            demo(s, sim, line[1:].split())
            continue
        t = threading.Thread(
            target=s.execute,
            args=(line, lambda x: (sys.stdout.write(x), sys.stdout.flush())))
        t.start()
        while t.is_alive():
            try:
                t.join(0.1)
            except KeyboardInterrupt:
                s.interrupt()
    return 0


def demo(s, sim, args):
    try:
        if args[:1] == ["static"]:
            print(s.set_static(*args[1:5]))
            s.apply_pending()
        elif args[:1] == ["dhcp"]:
            s.set_dhcp()
            s.apply_pending()
        elif args[:1] == ["config"]:
            for k, v in s.get_config().items():
                print("  %-16s %s" % (k, v))
        elif args[:1] == ["cable"] and sim:
            sim.connected = args[1:2] == ["up"]
        elif args[:1] == ["pool"] and sim:
            ip, _, p = args[1].partition("/")
            sim.dhcp_pool = (ip, int(p or 24), args[2],
                             args[3] if len(args) > 3 else None)
        else:
            print(__doc__)
    except (ValueError, IndexError, TypeError) as exc:
        print("Error:", exc)


if __name__ == "__main__":
    sys.exit(main())
