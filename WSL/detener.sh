#!/bin/bash
# REDES-VR - detiene bridge_api y console_server lanzados por arrancar.sh.
#   sudo bash detener.sh          solo los dos servicios
#   sudo bash detener.sh --lab    además apaga los nodos (containerlab destroy, solo redes-vr)
if [ -f "$0" ] && grep -q $'\r' "$0"; then exec bash <(tr -d '\r' < "$0") "$@"; fi #
CASA=$(getent passwd "${SUDO_USER:-$(id -un)}" | cut -d: -f6)
DEST=${REDESVR_DEST:-$CASA/redes-vr}
for s in bridge_api console_server; do
  f=$DEST/logs/$s.pid
  pid=$(cat "$f" 2>/dev/null)
  if [ -n "$pid" ] && grep -q "$s.py" "/proc/$pid/cmdline" 2>/dev/null; then
    kill "$pid" 2>/dev/null
    for i in $(seq 1 30); do kill -0 "$pid" 2>/dev/null || break; sleep 0.2; done
    kill -0 "$pid" 2>/dev/null && kill -9 "$pid" 2>/dev/null
    echo "$s detenido (pid $pid)"
  fi
  rm -f -- "${f:?}"
  pgrep -af "python3.*$s\.py" >/dev/null 2>&1 && echo "AVISO: queda otro $s.py abierto en alguna terminal: ciérralo (Ctrl+C)"
done
if [ "${1:-}" = --lab ]; then containerlab destroy -t "$DEST/redes-vr.clab.yml"; fi
true
