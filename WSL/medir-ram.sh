#!/bin/bash
# REDES-VR - mide la RAM de WSL y estima lo que costarían los 6 equipos de reserva.
#   sudo bash medir-ram.sh        no cambia nada (solo free, docker stats/inspect y ps)
if [ -f "$0" ] && grep -q $'\r' "$0"; then exec bash <(tr -d '\r' < "$0") "$@"; fi #
command -v python3 >/dev/null || { echo "falta python3" >&2; exit 1; }
FREE=$(LC_ALL=C free -b) || { echo "no pude ejecutar free" >&2; exit 1; }
if STATS=$(docker stats --no-stream --format '{{.Name}}|{{.MemUsage}}' 2>/dev/null); then
  IMGS=$(docker ps --format '{{.Names}}|{{.Image}}|{{.ID}}' 2>/dev/null)
else
  STATS=; IMGS=
  echo "AVISO: docker no responde (¿sin sudo o sin arrancar?): no hay datos por contenedor"
fi
PS=$(ps -eo rss=,args= 2>/dev/null)
FREE="$FREE" STATS="$STATS" IMGS="$IMGS" PS="$PS" exec python3 -I -B - <<'PY'
import os
import re

MIB = 1024.0 * 1024.0
UNIT = {"b": 1, "kb": 1000, "mb": 1000 ** 2, "gb": 1000 ** 3, "tb": 1000 ** 4,
        "kib": 1024, "mib": 1024 ** 2, "gib": 1024 ** 3, "tib": 1024 ** 4}
MARGEN_BIEN, MARGEN_JUSTO = 1024, 300          # MiB disponibles que deben quedar


def a_mib(text):
    """'34.88MiB', '704KiB', '1.2GiB', '900kB' -> MiB (None si no se entiende)."""
    m = re.match(r"\s*([0-9]+(?:[.,][0-9]+)?)\s*([A-Za-z]+)", text or "")
    if not m or m.group(2).lower() not in UNIT:
        return None
    return float(m.group(1).replace(",", ".")) * UNIT[m.group(2).lower()] / MIB


def corto(name):
    return name[len("clab-redes-vr-"):] if name.startswith("clab-redes-vr-") else name


print("== RAM de WSL")
disponible = None
for line in os.environ["FREE"].splitlines():
    f = line.split()
    if f[:1] == ["Mem:"] and len(f) >= 7:
        total, usada, disponible = (int(f[i]) / MIB for i in (1, 2, 6))
        print("  total %.0f MiB   usada %.0f MiB   disponible %.0f MiB" % (total, usada, disponible))
    elif f[:1] == ["Swap:"] and len(f) >= 3:
        print("  swap  %.0f MiB   en uso %.0f MiB" % (int(f[1]) / MIB, int(f[2]) / MIB))

mem = {}
for line in os.environ["STATS"].splitlines():
    name, _, uso = line.partition("|")
    v = a_mib(uso.split("/")[0])
    if name.startswith("clab-redes-vr-") and v is not None:
        mem[corto(name)] = v
imagen, ids = {}, set()
for line in os.environ["IMGS"].splitlines():
    f = line.split("|")
    if len(f) == 3 and f[0].startswith("clab-redes-vr-"):
        imagen[corto(f[0])] = f[1]
        ids.add(f[2][:12])

print("\n== Memoria por contenedor (docker stats)")
for n in sorted(mem, key=lambda n: -mem[n]):
    print("  %-6s %8.1f MiB  %s" % (n, mem[n], imagen.get(n, "")))
print("  total  %8.1f MiB en %d contenedores" % (sum(mem.values()), len(mem)))
print("\n== Por imagen")
grupos = {}
for n, v in mem.items():
    grupos.setdefault(imagen.get(n, "(desconocida)"), []).append(v)
for img, vs in sorted(grupos.items(), key=lambda x: -sum(x[1])):
    print("  %-40s %2d x %6.1f = %7.1f MiB" % (img, len(vs), sum(vs) / len(vs), sum(vs)))

print("\n== Servicios y procesos auxiliares (docker stats no los cuenta)")
shims, servicios = [], {}
for line in os.environ["PS"].splitlines():
    f = line.split(None, 1)
    if len(f) != 2 or not f[0].isdigit():
        continue
    rss, args = int(f[0]) / 1024.0, f[1]
    for s in ("bridge_api", "console_server"):
        if re.search(r"python3\S*( -\S+)* \S*%s\.py" % s, args):
            servicios[s] = servicios.get(s, 0) + rss
    m = re.search(r"containerd-shim\S*.* -id ([0-9a-f]{12})", args)
    if m and m.group(1) in ids:
        shims.append(rss)
for s in ("bridge_api", "console_server"):
    print("  %-15s %s" % (s, "%.1f MiB" % servicios[s] if s in servicios else "no está corriendo"))
if shims:
    shim = sum(shims) / len(shims)
    print("  containerd-shim %.1f MiB en %d procesos (%.1f MiB c/u)" % (sum(shims), len(shims), shim))
else:
    shim = 12.0
    print("  containerd-shim no medido (¿sin sudo?): supongo %.0f MiB por contenedor" % shim)

print("\n== Coste estimado de los 6 equipos de reserva ENCENDIDOS")
EQUIVALE = (("sw3", "sw2"), ("sw4", "sw2"), ("mls2", "mls1"), ("r3", "r2"), ("r4", "r2"), ("srv2", "srv1"))
if not all(e in mem for _, e in EQUIVALE):
    falta = sorted({e for _, e in EQUIVALE if e not in mem})
    print("  no puedo estimar: no están corriendo %s" % ", ".join(falta))
    print("\nVEREDICTO: sin datos (arranca el laboratorio y repite con sudo)")
    raise SystemExit(0)
coste = {}
for nuevo, eq in EQUIVALE:
    coste[nuevo] = mem[eq] + shim
    print("  %-5s como %-5s %6.1f + shim %4.1f = %6.1f MiB" % (nuevo, eq, mem[eq], shim, coste[nuevo]))
base = sum(coste.values())
# r1 corre FRR: es la referencia de lo que añade OSPF (cota alta, incluye su base)
frr = mem.get("r1", 35.0)
extra = 3 * frr
total = base + extra
print("  OSPF (FRR) en r3, r4 y mls2: 3 x %.1f = %.1f MiB (referencia: r1)" % (frr, extra))
print("  TOTAL sin OSPF %.0f MiB; con OSPF %.0f MiB" % (base, total))
if disponible is None:
    print("\nVEREDICTO: sin datos de 'free'")
    raise SystemExit(0)
queda = disponible - total
if queda >= MARGEN_BIEN:
    print("\nVEREDICTO: ALCANZA (quedarían unos %.0f MiB disponibles)" % queda)
else:
    print("\nVEREDICTO: %s (quedarían unos %.0f MiB disponibles)"
          % ("JUSTO" if queda >= MARGEN_JUSTO else "NO ALCANZA", queda))
    print("Qué quitar primero (un equipo apagado no gasta RAM): 1) deja apagado srv2; 2) no actives")
    print("OSPF en mls2/r3/r4; 3) apaga sw4 y r4. Si aún no basta, cierra otros programas o sube")
    print("'memory' en .wslconfig.")
PY
