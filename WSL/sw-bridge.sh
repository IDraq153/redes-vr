#!/bin/sh
# SW2 del aula: convierte el contenedor Alpine en un switch L2.
# Crea br0 y le agrega cada interfaz ethN nueva (eth0 = gestion de containerlab, se ignora).
# Log: docker exec clab-redes-vr-sw2 cat /tmp/sw-bridge.log
LOG=/tmp/sw-bridge.log
log() { echo "$(date '+%H:%M:%S') $*" >> "$LOG"; }

if ! ip link show br0 >/dev/null 2>&1; then
  ip link add name br0 type bridge 2>>"$LOG" || brctl addbr br0 2>>"$LOG"
fi
ip link set br0 up
log "br0 listo"

while true; do
  for p in /sys/class/net/eth*; do
    [ -e "$p" ] || continue
    i=${p##*/}
    [ "$i" = "eth0" ] && continue
    if [ ! -e "$p/master" ]; then
      if ip link set "$i" master br0 2>>"$LOG" || brctl addif br0 "$i" 2>>"$LOG"; then
        ip link set "$i" up
        log "$i agregado a br0"
      fi
    fi
  done
  sleep 1
done
