"""Consola interactiva para probar el emulador de router sin Unity.

  python3 -m ios_router --router r1 --state-dir ./estado --show-commands      # simulado
  sudo python3 -m ios_router --router r1 --state-dir ./estado \\
       --docker clab-redes-vr-r1 --show-commands                               # aplica de verdad
  python3 -m ios_router --model 1941                                           # 2 puertos Gi0/0-0/1

Pseudo-comandos de prueba (no son IOS, empiezan con '!'):
  !link g0/0 up | down     simula conectar/desconectar el cable del puerto físico
  !relay                   muestra el relay DHCP de 'ip helper-address'
"""
import argparse
import sys

from .backend import DockerExecExecutor, LinuxRouterBackend, format_command
from .interfaces import InterfaceMap, MODELS, parse_iface_word, is_sub
from .session import IOSRouterSession

try:
    import readline  # noqa: F401
except ImportError:  # Windows sin readline
    readline = None


def main(argv=None):
    ap = argparse.ArgumentParser(prog="ios_router")
    ap.add_argument("--router", default="r1", help="id del router (nombre del JSON)")
    ap.add_argument("--state-dir", default=None, help="carpeta donde guardar <router>.json")
    ap.add_argument("--model", default="2911", choices=sorted(MODELS), help="1941 (2 Gi) o 2911 (3 Gi)")
    ap.add_argument("--ports", type=int, default=None, help="forzar cantidad de Gi0/x (p. ej. 4)")
    ap.add_argument("--offset", type=int, default=1, help="Gi0/N -> eth(N+offset)")
    ap.add_argument("--docker", default=None, help="contenedor donde aplicar los comandos")
    ap.add_argument("--bootstrap", action="store_true", help="aplicar toda la config al arrancar")
    ap.add_argument("--frr-ospf", action="store_true", help="traducir router ospf a vtysh (borrador)")
    ap.add_argument("--cable-prefix", default=None,
                    help="puertos persistentes: veth del cable (p. ej. nic); shutdown lo baja (hito 7a)")
    ap.add_argument("--persistent", action="store_true",
                    help="ethN existe siempre (bridge persistente): link_aware=False")
    ap.add_argument("--show-commands", action="store_true", help="mostrar los comandos Linux generados")
    args = ap.parse_args(argv)

    backend = LinuxRouterBackend(InterfaceMap(ports=args.ports, offset=args.offset, model=args.model,
                                              cable_prefix=args.cable_prefix),
                                 frr_ospf=args.frr_ospf)
    executor = DockerExecExecutor(args.docker) if args.docker else None
    s = IOSRouterSession(args.router, store=args.state_dir, backend=backend, executor=executor,
                         link_aware=not args.persistent, live=executor is not None)
    if executor is not None:
        rc, out, err = executor.run([backend.links_command()])[0]
        msg = s.sync_links(out)
        if msg:
            print(msg)
    if args.bootstrap:
        s.bootstrap()

    def flush():
        for cmd in s.drain_commands():
            if args.show_commands:
                print("  [linux] " + format_command(cmd))

    flush()
    print("\nPress RETURN to get started!\n")
    prefill = ""
    while not s.closed:
        if readline is not None and prefill:
            readline.set_startup_hook(lambda: readline.insert_text(prefill))
        try:
            line = input(s.prompt)
        except (EOFError, KeyboardInterrupt):
            print()
            break
        finally:
            if readline is not None:
                readline.set_startup_hook(None)
        if line.startswith("!link"):
            parts = line.split()
            port = parse_iface_word(parts[1]) if len(parts) == 3 else None
            if port is None or is_sub(port) or port not in s.ports or parts[2] not in ("up", "down"):
                print("uso: !link g0/0 up|down")
            else:
                print(s.set_link(port, parts[2] == "up"))
            flush()
            continue
        if line.strip() == "!relay":
            plan = s.relay_plan()
            print("relay DHCP: " + (", ".join("%s -> %s" % p for p in plan) or "ninguno"))
            continue
        out = s.execute(line)
        if out:
            print(out)
        prefill = s.pending_input
        if prefill and readline is None:
            print("(?) " + prefill)
        flush()
        job = s.take_job()                      # ping, show con datos del equipo
        if job is not None:
            if executor is None:
                print(job["format"](""))
            else:
                executor.timeout = job["timeout"]
                rc, out_, err = executor.run([job["argv"]])[0]
                executor.timeout = 10
                print(job["format"](out_ + "\n" + err))
    return 0


if __name__ == "__main__":
    sys.exit(main())
