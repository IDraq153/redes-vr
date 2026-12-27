#!/bin/sh
# REDES-VR - Switch con VLANs reales (Fase 6.1). Evolucion de sw-bridge.sh.
#
# Modo demonio (cmd del contenedor):   sh /sw-vlan.sh
#   - Crea br0 con vlan_filtering=1 (VLAN por defecto = 1).
#   - Cada 1 s agrega a br0 todo puerto ethN (N>=1) que aparezca (cable nuevo)
#     y le aplica su configuracion guardada; si no tiene, queda en VLAN 1.
#
# Configuracion (docker exec <switch> sh /sw-vlan.sh ...):
#   access  ethN VID         puerto de acceso en la VLAN VID (sin etiqueta)
#   trunk   ethN VID,VID...  troncal 802.1Q: VLANs etiquetadas + nativa VLAN 1
#   default ethN             vuelve a VLAN 1 (borra su configuracion)
#   show                     = bridge vlan show
# La configuracion se guarda en /tmp/sw-vlan.conf y se reaplica si el cable
# se saca y se vuelve a conectar (como la config de un switch real).
# Log: cat /tmp/sw-vlan.log

CONF=/tmp/sw-vlan.conf
LOG=/tmp/sw-vlan.log
log() { echo "$(date '+%H:%M:%S') $*" >> "$LOG"; }

usage() {
  echo "uso: sw-vlan.sh [access ethN VID | trunk ethN VID,VID | default ethN | show]" >&2
  exit 1
}

valid_port() { case "$1" in eth[1-9]|eth[1-9][0-9]) return 0 ;; esac; return 1; }
valid_vid() {
  case "$1" in ''|*[!0-9]*) return 1 ;; esac
  [ "$1" -ge 1 ] && [ "$1" -le 4094 ]
}

# Linea guardada del puerto ($1) en CONF, p. ej. "eth1 access 10"
conf_of() { [ -r "$CONF" ] && grep "^$1 " "$CONF" | tail -n 1; }

conf_set() {   # $1 = puerto, resto = linea completa
  p=$1; shift
  touch "$CONF"
  grep -v "^$p " "$CONF" > "$CONF.tmp"; mv "$CONF.tmp" "$CONF"
  [ -n "$*" ] && echo "$*" >> "$CONF"
}

# Aplica al puerto la configuracion guardada (o VLAN 1). Si el puerto aun no
# esta en br0, no hace nada: el demonio la aplica al agregarlo.
apply() {
  p=$1
  [ -e "/sys/class/net/$p/master" ] || return 0
  bridge vlan del dev "$p" vid 1-4094 2>/dev/null
  set -- $(conf_of "$p")
  case "$2" in
    access)
      bridge vlan add dev "$p" vid "$3" pvid untagged ;;
    trunk)
      bridge vlan add dev "$p" vid 1 pvid untagged
      for v in $(echo "$3" | tr ',' ' '); do bridge vlan add dev "$p" vid "$v"; done ;;
    *)
      bridge vlan add dev "$p" vid 1 pvid untagged ;;
  esac
}

daemon() {
  if [ ! -e /sys/class/net/br0 ]; then
    ip link add name br0 type bridge vlan_filtering 1 vlan_default_pvid 1 2>>"$LOG"
  fi
  if [ "$(cat /sys/class/net/br0/bridge/vlan_filtering 2>/dev/null)" = "1" ]; then
    ip link set br0 up
    log "br0 listo (vlan_filtering=1)"
  else
    log "ERROR: br0 sin vlan_filtering (falta iproute2 o soporte del kernel)"
  fi
  while true; do
    for d in /sys/class/net/eth*; do
      p=${d##*/}
      valid_port "$p" || continue
      if [ ! -e "$d/master" ]; then
        if ip link set "$p" master br0 2>>"$LOG"; then
          ip link set "$p" up
          apply "$p"
          log "$p agregado a br0 ($(conf_of "$p" | cut -d' ' -f2- || true))"
        fi
      fi
    done
    sleep 1
  done
}

case "$1" in
  ''|daemon) daemon ;;
  access)
    valid_port "$2" && valid_vid "$3" || usage
    conf_set "$2" "$2 access $3"; apply "$2"; log "$2 -> access VLAN $3" ;;
  trunk)
    valid_port "$2" && [ -n "$3" ] || usage
    for v in $(echo "$3" | tr ',' ' '); do valid_vid "$v" || usage; done
    conf_set "$2" "$2 trunk $3"; apply "$2"; log "$2 -> trunk $3 (nativa 1)" ;;
  default)
    valid_port "$2" || usage
    conf_set "$2"; apply "$2"; log "$2 -> VLAN 1" ;;
  show) bridge vlan show ;;
  *) usage ;;
esac
