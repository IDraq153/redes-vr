#!/bin/sh
# REDES-VR - Tarjeta de red de las laptops del aula (hito 5.2; DHCP: servicios S1).
# Uso (desde redes-vr.clab.yml): sh /pc-mac.sh N    (N = 1..10)
#
#  - eth1 = bridge PERSISTENTE con MAC fija 02:00:00:00:10:NN. Es la tarjeta de
#    red que usa el alumno: conserva IP y MAC aunque no haya cable.
#  - nic1 = el cable (veth que crea y borra bridge_api.py). Cada 1 s, si existe
#    y esta suelto, se agrega a eth1.
# Log: docker exec clab-redes-vr-pcN cat /tmp/pc-mac.log
MAC=$(printf '02:00:00:00:10:%02x' "$1")
LOG=/tmp/pc-mac.log
log() { echo "$(date '+%H:%M:%S') $*" >> "$LOG"; }

if [ ! -e /sys/class/net/eth1 ]; then
  ip link add name eth1 type bridge 2>>"$LOG" || brctl addbr eth1 2>>"$LOG"
fi
if [ ! -e /sys/class/net/eth1/bridge ]; then
  log "ERROR: eth1 no existe o no es un bridge"
else
  ip link set eth1 address "$MAC" 2>>"$LOG"
  ip link set eth1 up 2>>"$LOG"
  log "eth1 listo, MAC $MAC"
fi

# El cable (nic1) nace con una MAC propia de Containerlab (aa:c1:ab:...). Si el kernel
# manda IPv6 (DAD/MLD) por nic1 antes de unirlo a eth1, el switch ve una segunda MAC y
# port-security cuenta una violacion falsa. Las interfaces nuevas nacen sin IPv6; eth1 no cambia.
echo 1 > /proc/sys/net/ipv6/conf/default/disable_ipv6 2>>"$LOG"

# Hito 6.5: la laptop queda AISLADA de la red de gestion de Containerlab (eth0):
# sin ruta por defecto por eth0 (docker exec sigue funcionando) y sin el DNS
# interno de Docker (127.0.0.11). Solo en el primer arranque: si pc_cmd ya
# guardo una config (/etc/pc-cmd.mode), no se toca el resolv.conf del alumno.
if ip route del default dev eth0 2>/dev/null; then
  log "ruta por defecto de gestion (eth0) eliminada"
fi
if [ ! -e /etc/pc-cmd.mode ]; then
  : > /etc/resolv.conf 2>>"$LOG" && log "resolv.conf vacio (sin DNS de Docker)"
fi

# Servicios S1 (DHCP): /etc/resolv.conf es un bind mount de Docker y el script de
# udhcpc de Alpine lo reemplaza con `mv` (falla). Se le hace escribir en
# /etc/resolv.conf.dhcp y un hook post-bound/post-renew lo copia truncando.
mkdir -p /etc/udhcpc/post-bound /etc/udhcpc/post-renew
echo 'RESOLV_CONF=/etc/resolv.conf.dhcp' > /etc/udhcpc/udhcpc.conf
printf '#!/bin/sh\n[ -s /etc/resolv.conf.dhcp ] && cat /etc/resolv.conf.dhcp > /etc/resolv.conf\nexit 0\n' \
  > /etc/udhcpc/post-bound/resolv
cp /etc/udhcpc/post-bound/resolv /etc/udhcpc/post-renew/resolv
chmod +x /etc/udhcpc/post-bound/resolv /etc/udhcpc/post-renew/resolv
log "udhcpc preparado (resolv.conf por hook)"

while true; do
  p=/sys/class/net/nic1
  if [ -e "$p" ] && [ ! -e "$p/master" ]; then
    if ip link set nic1 master eth1 2>>"$LOG" || brctl addif eth1 nic1 2>>"$LOG"; then
      ip link set nic1 up
      log "nic1 (cable) agregado a eth1"
    fi
  fi
  sleep 1
done
