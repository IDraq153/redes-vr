"""Consola interactiva para probar el emulador sin Unity.

  python3 -m ios_sim --switch sw2 --state-dir ./estado            # simulado
  python3 -m ios_sim --switch sw2 --show-commands                 # ver comandos Linux
  sudo python3 -m ios_sim --switch sw2 --docker clab-redes-vr-sw2 # aplicar de verdad

Pseudo-comandos de prueba (no son IOS, empiezan con '!'):
  !link fa0/1 up | down     simula conectar/desconectar un cable (sin cable no
                            se generan comandos para esa ethN; ver --all-ports)
  !fdb                      (solo con --docker) lee la tabla MAC del bridge
  !mac fa0/1 0002.0000.0001 [vlan]   (hito 7a) simula una trama con esa MAC de origen
                            (port security: aprende, sticky o violación)
  !stp                      (solo con --docker) lee /sys/class/net/br0 para show spanning-tree
  !psec                     (solo con --docker) sondea port security (nftables o puerto bloqueado)
"""
import argparse
import sys

from .backend import DockerExecExecutor, LinuxBridgeBackend, format_command
from . import psec_lock
from .interfaces import normalize_port, port_to_dev
from ios_common import cdp, macaddr
from .session import IOSSession

try:
    import readline  # noqa: F401  (historial y edición de línea si existe)
except ImportError:  # Windows sin readline
    readline = None


def main(argv=None):
    ap = argparse.ArgumentParser(prog="ios_sim")
    ap.add_argument("--switch", default="sw1", help="id del switch (nombre del JSON)")
    ap.add_argument("--state-dir", default=None, help="carpeta donde guardar <switch>.json")
    ap.add_argument("--docker", default=None, help="contenedor donde aplicar los comandos")
    ap.add_argument("--bootstrap", action="store_true", help="aplicar toda la config al arrancar")
    ap.add_argument("--model", default=None, choices=("2960", "3560"), help="por defecto: mls* = 3560")
    ap.add_argument("--links-file", default=None, help="JSON de cables para CDP (sin bridge_api)")
    ap.add_argument("--all-ports", action="store_true",
                    help="aplicar cambios a todas las ethN aunque no haya cable")
    ap.add_argument("--show-commands", action="store_true", help="mostrar los comandos Linux generados")
    ap.add_argument("--stp", default="auto", choices=("auto", "on", "off"),
                    help="STP del kernel en br0 (hito 7a): auto = solo si se configura spanning-tree")
    ap.add_argument("--stp-impl", default="kernel", choices=("kernel", "mstpd"), help="802.1D del kernel o mstpd")
    args = ap.parse_args(argv)

    executor = DockerExecExecutor(args.docker) if args.docker else None
    s = IOSSession(args.switch, store=args.state_dir, executor=executor,
                   backend=LinuxBridgeBackend(stp=args.stp, stp_impl=args.stp_impl),
                   link_aware=not args.all_ports, model=args.model)
    s.ask_save_on_reload = True
    if args.links_file:
        s.link_provider = lambda: cdp.file_links(args.links_file)
    if executor is not None:
        s.psec_detect_apply(executor.run([psec_lock.detect_argv()])[0][1])
    if executor is not None and not args.all_ports:
        rc, out, err = executor.run([s.backend.links_command()])[0]
        s.sync_links(out)          # puertos con cable -> se les aplica la config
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
            port = normalize_port(parts[1]) if len(parts) == 3 else None
            if port is None or parts[2] not in ("up", "down"):
                print("uso: !link fa0/1 up|down")
            else:
                print(s.set_link(port, parts[2] == "up"))
            flush()
            continue
        if line.strip() == "!fdb" and executor is not None:
            rc, out, err = executor.run([s.backend.fdb_command()])[0]
            msg = s.update_mac_table(out)
            print("tabla MAC actualizada (%d entradas)" % len(s.runtime.macs))
            if msg:
                print(msg)
            flush()
            continue
        if line.startswith("!mac"):
            parts = line.split()
            port = normalize_port(parts[1]) if len(parts) in (3, 4) else None
            mac = macaddr.to_ios(parts[2]) if port else None
            if port is None or mac is None or (len(parts) == 4 and not parts[3].isdigit()):
                print("uso: !mac fa0/1 0002.0000.0001 [vlan]")
            else:
                vlan = int(parts[3]) if len(parts) == 4 else s.running["interfaces"][port]["access_vlan"]
                entries = [e for e in s.runtime.macs if e["mac"] != mac] + [{"vlan": vlan, "mac": mac, "port": port}]
                text = "\n".join("%s dev %s vlan %d master br0"
                                 % (macaddr.to_linux(e["mac"]), port_to_dev(e["port"]), e["vlan"])
                                 for e in entries)
                msg = s.update_mac_table(text)
                if msg:
                    print(msg)
            flush()
            continue
        if line.strip() in ("!stp", "!psec") and executor is not None:
            if line.strip() == "!stp":
                rc, out, err = executor.run([s.backend.stp_read_command()])[0]
                msg = s.update_stp(out)
            else:
                argv = s.psec_poll_argv()
                msg = s.psec_poll_apply(executor.run([argv])[0][1]) if argv else ""
            print(msg or "(estado leído)")
            flush()
            continue
        if executor is not None:
            for key, argv in s.refresh_plan(line):
                rc, stdout, _ = executor.run([argv])[0]
                if rc == 0:
                    msg = s.apply_refresh(key, stdout)
                    if msg and key != "links":
                        print(msg)
        out = s.execute(line)
        if out:
            print(out)
        job = s.take_job()
        if job is not None:
            if executor is None:
                print("(simulado: ping/traceroute necesita --docker)")
            else:
                executor.timeout = job["timeout"]
                rc, stdout, err = executor.run([job["argv"]])[0]
                print(job["format"](stdout + "\n" + err))
                executor.timeout = 10
        prefill = s.pending_input
        if prefill and readline is None:
            print("(?) " + prefill)
        flush()
    return 0


if __name__ == "__main__":
    sys.exit(main())
