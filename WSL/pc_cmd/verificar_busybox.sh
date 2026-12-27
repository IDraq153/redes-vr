#!/bin/sh
# Hito 6.5 - Verifica en el BusyBox real (Alpine) lo que pc_cmd da por supuesto.
# Uso (en Ubuntu, con el laboratorio desplegado):
#   sudo sh ~/redes-vr/pc_cmd/verificar_busybox.sh [pc10]
# Usa una PC SIN cable (por defecto pc10) y deja su estado como estaba:
# guarda la ruta por defecto original y la restaura al final.
N=${1:-pc10}
C=clab-redes-vr-$N
X="docker exec $C"
ok()  { echo "  [OK]    $*"; }
bad() { echo "  [FALLA] $*"; }

echo "== Contenedor $C"
$X sh -c 'busybox | head -1' || { echo "no existe $C"; exit 1; }
ORIG_DEF=$($X ip route show default | head -1)
echo "   ruta por defecto original: ${ORIG_DEF:-(ninguna)}"
echo "   eth1: $($X ip addr show dev eth1 | head -1)"

echo "== 1a) ip -4 addr flush dev eth1"
$X ip addr add 10.99.99.1/24 dev eth1 && $X ip addr add 10.99.99.2/24 dev eth1
$X ip -4 addr flush dev eth1; RC=$?
if [ $RC -eq 0 ] && ! $X ip addr show dev eth1 | grep -q 'inet '; then ok "flush quita todas las IPv4"; else bad "rc=$RC"; $X ip addr show dev eth1; fi

echo "== 1b) killall -q udhcpc (sin proceso)"
$X killall -q udhcpc; echo "   rc=$? (1 = no habia proceso; lo importante es que no imprima error de opcion)"

echo "== 1c) traceroute -n -f 1 -m 1 -q 3 -w 1"
OUT=$($X traceroute -n -f 1 -m 1 -q 3 -w 1 127.0.0.1 2>&1)
echo "$OUT" | sed 's/^/   | /'
echo "$OUT" | grep -qi 'usage\|unrecognized\|invalid' && bad "opcion no aceptada" || ok "opciones aceptadas"

echo "== 1d) nslookup -timeout=2 -retry=1"
OUT=$($X nslookup -timeout=2 -retry=1 localhost 127.0.0.1 2>&1)
echo "$OUT" | sed 's/^/   | /'
echo "$OUT" | grep -qi 'unrecognized\|invalid option\|usage:' && bad "no acepta -timeout (pc_cmd repite sin la opcion)" || ok "opciones aceptadas"

echo "== 3) /usr/share/udhcpc/default.script"
$X ls -l /usr/share/udhcpc/default.script && ok "existe" || bad "no existe"

echo "== 2/4) ip route replace default via 192.168.10.1 dev eth1 (eth1 sin cable)"
$X ip addr add 192.168.10.250/24 dev eth1
$X ip route replace default via 192.168.10.1 dev eth1; RC=$?
$X ip route show | sed 's/^/   | /'
[ $RC -eq 0 ] && ok "rc=0 con NO-CARRIER" || bad "rc=$RC"
echo "   ip route del default -> rc:"; $X ip route del default; echo "   $?"
echo "   ip route del default (sin ruta) -> rc y mensaje:"; $X ip route del default; echo "   $?"

echo "== 5) udhcpc sin servidor (lo que hace ipconfig /renew)"
$X timeout 10 udhcpc -i eth1 -f -n -q -t 3 -T 1 2>&1 | sed 's/^/   | /'

echo "== Restaurar"
$X ip -4 addr flush dev eth1
if [ -n "$ORIG_DEF" ]; then $X ip route replace $ORIG_DEF; fi
$X ip route show | sed 's/^/   | /'

echo "== 6) PCSession real (ipconfig /all, ping sin cable)"
cd "$(dirname "$0")/.." && python3 - "$N" "$C" <<'PY'
import sys
from pc_cmd import PCSession, DockerExecExecutor
s = PCSession(sys.argv[1], executor=DockerExecExecutor(sys.argv[2]), ping_interval=0.2)
print(s.execute("ipconfig /all"))
print(s.execute("ping -n 2 192.168.10.1"))
print(s.get_config())
PY
