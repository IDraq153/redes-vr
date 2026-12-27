#!/bin/sh
# REDES-VR - Arranque del servidor srv1 (Fase de Servicios, S1).
# Uso (cmd del contenedor):  sh /srv-start.sh [IP/PREFIJO] [GATEWAY] [MAC]
#   por defecto:             sh /srv-start.sh 192.168.30.10/24 192.168.30.1 02:00:00:00:30:0a
#
# Red (mismo patron que pc-mac.sh):
#  - eth1 = bridge PERSISTENTE con MAC e IP fijas: es la tarjeta del servidor;
#    conserva IP/MAC aunque se saque el cable.
#  - nic1 = el cable (veth de containerlab o de bridge_api.py). Cada 1 s, si existe
#    y esta suelto, se agrega a eth1.
#  - Aislado de la red de gestion: sin ruta por defecto por eth0; la ruta por
#    defecto va al router (RA1 Gi0/1).
# Servicios (supervisados: si uno muere se relanza):
#  - dnsmasq  (DHCP + DNS; TFTP si se activa en /etc/dnsmasq-lab.conf)
#  - httpd    (BusyBox, puerto 80, /srv/www)
#  - ntpd     (BusyBox, servidor stratum 1 sin peers) solo si SRV_NTP=1   [fase 2]
#  - syslog   (socat UDP 514 -> /var/log/remote.log) solo si SRV_SYSLOG=1 y hay socat [fase 2]
# Logs: docker exec clab-<lab>-srv1 cat /tmp/srv.log /tmp/dnsmasq.log /tmp/httpd.out

IPP=${1:-192.168.30.10/24}
GW=${2:-192.168.30.1}
MAC=${3:-02:00:00:00:30:0a}
IP=${IPP%/*}
CONF=/etc/dnsmasq-lab.conf
WWW=/srv/www
LOG=/tmp/srv.log
log() { echo "$(date '+%H:%M:%S') $*" >> "$LOG"; }

case "$IPP" in */*) ;; *) log "ERROR: IP sin prefijo ($IPP), uso: srv-start.sh 192.168.30.10/24 GW MAC"; IPP="$IPP/24" ;; esac

# Apagar y encender (docker stop/start) conserva /tmp: los PID anteriores no valen.
rm -f /tmp/dnsmasq.pid /tmp/httpd.pid /tmp/ntpd.pid /tmp/syslog.pid /tmp/vty-*.pid

# ---------- 1. Tarjeta de red persistente ----------
if [ ! -e /sys/class/net/eth1 ]; then
  ip link add name eth1 type bridge 2>>"$LOG" || brctl addbr eth1 2>>"$LOG"
fi
if [ ! -e /sys/class/net/eth1/bridge ]; then
  log "ERROR: eth1 no existe o no es un bridge"
else
  ip link set eth1 address "$MAC" 2>>"$LOG"
  ip link set eth1 up 2>>"$LOG"
  ip -4 addr show dev eth1 | grep -q "inet $IP/" || ip addr add "$IPP" dev eth1 2>>"$LOG"
  log "eth1 listo, MAC $MAC, IP $IPP, gateway $GW"
fi

if ip route del default dev eth0 2>/dev/null; then
  log "ruta por defecto de gestion (eth0) eliminada"
fi
# El propio servidor se resuelve con su dnsmasq (no el DNS interno de Docker).
# Se trunca y escribe (no mv): /etc/resolv.conf es un bind mount de Docker.
printf 'search lab\nnameserver %s\n' "$IP" > /etc/resolv.conf 2>>"$LOG"

ensure_route() {
  ip route | grep -q "^default via $GW " && return 0
  ip route replace default via "$GW" dev eth1 2>/dev/null && log "ruta por defecto via $GW"
}

# ---------- 2. Servicios ----------
mkdir -p /var/log
cat > /tmp/syslog-rx.sh <<'RX'
printf '%s %s %s\n' "$(date '+%b %e %T')" "$SOCAT_PEERADDR" "$(cat)" >> /var/log/remote.log
RX
if dnsmasq --test -C "$CONF" >>"$LOG" 2>&1; then
  log "dnsmasq: sintaxis de $CONF OK"
else
  log "ERROR: dnsmasq --test fallo con $CONF (ver lineas anteriores)"
fi

# start NOMBRE comando...  (en primer plano dentro de un subshell; guarda el PID)
start() {
  n=$1; shift
  "$@" >>"/tmp/$n.out" 2>&1 &
  echo $! > "/tmp/$n.pid"
  log "$n iniciado (pid $!): $*"
}
alive() { [ -s "/tmp/$1.pid" ] && kill -0 "$(cat "/tmp/$1.pid")" 2>/dev/null; }

services() {
  alive dnsmasq || start dnsmasq dnsmasq -k -C "$CONF"
  alive httpd   || start httpd   busybox-extras httpd -f -v -p 80 -h "$WWW"
  if [ "$SRV_NTP" = 1 ]; then
    alive ntpd || start ntpd ntpd -n -l -I eth1
  fi
  # syslog: BusyBox syslogd NO recibe por red (solo envia); se recibe con socat (UDP 514)
  if [ "$SRV_SYSLOG" = 1 ]; then
    if command -v socat >/dev/null 2>&1; then
      alive syslog || start syslog socat -u UDP4-RECVFROM:514,fork "EXEC:sh /tmp/syslog-rx.sh"
    else
      log "AVISO: sin socat (reconstruir redes-vr/server:1): no se recibe syslog"
    fi
  fi
}

# ---------- 3. Bucle: cable + ruta + supervision ----------
n=0
while true; do
  p=/sys/class/net/nic1
  if [ -e "$p" ] && [ ! -e "$p/master" ]; then
    if ip link set nic1 master eth1 2>>"$LOG" || brctl addif eth1 nic1 2>>"$LOG"; then
      ip link set nic1 up
      log "nic1 (cable) agregado a eth1"
    fi
  fi
  ensure_route
  # supervision cada 5 s (relanza con pausa natural de 5 s si un servicio cae en bucle)
  [ $((n % 5)) -eq 0 ] && services
  n=$((n + 1))
  sleep 1
done
