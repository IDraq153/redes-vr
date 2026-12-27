#!/bin/sh
# REDES-VR - Arranque de srv2, el servidor de reserva: SIN IP y SIN servicios.
# Uso (cmd del contenedor):  sh /srv2-start.sh MAC
# Mismo patrón que srv1: eth1 = bridge persistente (la tarjeta), nic1 = el cable.
# Desde su consola se configura con 'servidor' (ver /usr/local/bin/servidor).
# Solo se recupera al encender la IP guardada con 'servidor ip'; los servicios
# (web, DNS, DHCP) NUNCA arrancan solos.
MAC=${1:-02:00:00:00:30:02}
CONF=/etc/redesvr/red
LOG=/tmp/srv.log
log() { echo "$(date '+%H:%M:%S') $*" >> "$LOG"; }

rm -f /tmp/dnsmasq.pid /tmp/httpd.pid /tmp/vty-*.pid /tmp/servidor.dns /tmp/servidor.dhcp
if [ ! -e /sys/class/net/eth1 ]; then
  ip link add name eth1 type bridge 2>>"$LOG" || brctl addbr eth1 2>>"$LOG"
fi
ip link set eth1 address "$MAC" 2>>"$LOG"
ip link set eth1 up 2>>"$LOG"
ip route del default dev eth0 2>/dev/null      # aislado de la red de gestión
: > /etc/resolv.conf 2>>"$LOG"
log "eth1 listo, MAC $MAC, sin IP"

GW=
[ -r "$CONF" ] && read -r IPP GW < "$CONF" && ip addr add "$IPP" dev eth1 2>>"$LOG" && log "IP guardada $IPP"

while true; do
  p=/sys/class/net/nic1
  if [ -e "$p" ] && [ ! -e "$p/master" ]; then
    if ip link set nic1 master eth1 2>>"$LOG" || brctl addif eth1 nic1 2>>"$LOG"; then
      ip link set nic1 up
      log "nic1 (cable) agregado a eth1"
    fi
  fi
  GW=
  [ -r "$CONF" ] && read -r IPP GW < "$CONF"
  if [ -n "$GW" ] && ! ip route | grep -q "^default via $GW "; then
    ip route replace default via "$GW" dev eth1 2>/dev/null
  fi
  sleep 1
done
