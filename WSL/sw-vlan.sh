#!/bin/sh
# REDES-VR - Switch con VLANs reales, version integrada (hito 6.3).
# Evolucion de vlan-lab/sw-vlan.sh (6.1). UNICA fuente de verdad = ios_sim:
# este script NO guarda configuracion; solo LEE /ios_state/<switch>.vlan,
# que escribe ios_sim (console_server.py) en ~/redes-vr/ios_state/ y que
# containerlab monta aqui en solo lectura (persistente, sobrevive al redeploy).
#
# Modo demonio (cmd del contenedor):   sh /sw-vlan.sh sw2
#   - Crea br0 con vlan_filtering=1 (VLAN por defecto = 1).
#   - Cada 1 s agrega a br0 toda ethN (N>=1) nueva (= cable conectado) y le
#     aplica su linea del archivo; si no hay archivo o linea -> VLAN 1.
#   Los cambios en vivo (comandos IOS) los aplica ios_sim con "bridge vlan".
#
# Manual (depuracion):  docker exec clab-redes-vr-sw2 sh /sw-vlan.sh apply eth3 sw2
#                       docker exec clab-redes-vr-sw2 sh /sw-vlan.sh show
# Formato de linea:  ethN 1:u 10:t 20:t [down]   (u = sin etiqueta/PVID, t = 802.1Q, - = ninguna)
# Log: docker exec clab-redes-vr-sw2 cat /tmp/sw-vlan.log

# Capa 3 (switch 3560 y SVI/gateway del 2960): /ios_state/<switch>.l3 (ver ios_sim/l3.py).
#   sh /sw-vlan.sh l3 mls1     aplica ahora (lo llama ios_sim); el demonio repite cada 1 s.
# IOS_STATE, RUN_DIR y SYS solo se cambian en las pruebas.

IOS_STATE=${IOS_STATE:-/ios_state}
RUN_DIR=${RUN_DIR:-/tmp}
SYS=${SYS:-/sys/class/net}
LOG=$RUN_DIR/sw-vlan.log
log() { echo "$(date '+%H:%M:%S') $*" >> "$LOG"; }

valid_port() { case "$1" in eth[1-9]|eth[1-9][0-9]) return 0 ;; esac; return 1; }
valid_bond() { case "$1" in po[1-9]|po[1-4][0-9]) return 0 ;; esac; return 1; }
valid_sw()   { case "$1" in ''|*[!a-z0-9_-]*) return 1 ;; esac; return 0; }

# Linea del puerto $1 en el archivo del switch $2 (vacia si no hay)
line_of() { f="$IOS_STATE/$2.vlan"; [ -r "$f" ] && grep "^$1 " "$f" | tail -n 1; }

# Aplica al puerto (ya en br0) la pertenencia exportada por ios_sim
apply() {
  p=$1; sw=$2
  [ -e "$SYS/$p/master" ] || return 0
  l=$(line_of "$p" "$sw")
  [ -n "$l" ] || l="$p 1:u"                       # sin config = VLAN 1 (como un 2960 nuevo)
  bridge vlan del dev "$p" vid 1-4094 2>/dev/null
  down=0
  for t in ${l#* }; do
    case "$t" in
      -) ;;                                        # VLAN inexistente: puerto inactive
      down) down=1 ;;
      *:u) bridge vlan add dev "$p" vid "${t%:u}" pvid untagged 2>>"$LOG" ;;
      *:t) bridge vlan add dev "$p" vid "${t%:t}" 2>>"$LOG" ;;
    esac
  done
  if [ "$down" = 1 ]; then ip link set "$p" down; else ip link set "$p" up; fi
  case "$p" in eth25|eth26) c=4 ;; po*) c=12 ;; *) c=19 ;; esac     # costos STP de IOS
  bridge link set dev "$p" cost "$c" 2>>"$LOG"
  log "$p <- ${l#* }"
}

# ---------------------------------------------------------------------------
# Capa 3: reconciliacion idempotente con <switch>.l3
# ---------------------------------------------------------------------------
l3f() { echo "$IOS_STATE/$1.l3"; }

is_routed() { f=$(l3f "$2"); [ -r "$f" ] && grep -q "^port $1 " "$f"; }

# Hay un puerto del bridge con portadora que lleve la VLAN $1 (switch $2)?
vlan_active() {
  for d in "$SYS"/eth* "$SYS"/po*; do
    p=${d##*/}
    valid_port "$p" || valid_bond "$p" || continue
    [ -e "$d/master" ] || continue
    [ "$(cat "$d/carrier" 2>/dev/null)" = 1 ] || continue
    l=$(line_of "$p" "$2"); [ -n "$l" ] || l="$p 1:u"
    case " $l " in *" $1:u "*|*" $1:t "*) return 0 ;; esac
  done
  return 1
}

# Deja en el dispositivo $1 exactamente la direccion $2 ('-' = ninguna)
set_addr() {
  cur=$(ip -4 -o addr show dev "$1" 2>/dev/null | awk '{print $4}' | tr '\n' ' ')
  want=$2; [ "$want" = - ] && want=""
  [ "$cur" = "${want:+$want }" ] && return 0
  ip -4 addr flush dev "$1" 2>>"$LOG"
  [ -z "$want" ] || ip addr add "$want" brd + dev "$1" 2>>"$LOG"
}

# Sube/baja $1 segun $2 (up|down) solo si cambia
set_state() {
  if ip -o link show dev "$1" 2>/dev/null | grep -q '[<,]UP[,>]'; then now=up; else now=down; fi
  [ "$now" = "$2" ] || ip link set dev "$1" "$2" 2>>"$LOG"
}

sc() { sysctl -q -w "$1" >/dev/null 2>&1 || true; }

lock() {
  i=0
  while ! mkdir "$RUN_DIR/l3.lock" 2>/dev/null; do
    i=$((i + 1)); [ "$i" -ge 50 ] && { rmdir "$RUN_DIR/l3.lock" 2>/dev/null; i=0; }
    sleep 0.1
  done
}
unlock() { rmdir "$RUN_DIR/l3.lock" 2>/dev/null; }

l3_routes() {   # $1 = archivo .l3
  : > "$RUN_DIR/l3.routes.new"
  grep -E '^(route|gateway) ' "$1" | while read -r kind a b c; do
    case "$kind" in
      route)   [ "$a" = 0.0.0.0/0 ] && a=default
               echo "$a $b $c" >> "$RUN_DIR/l3.routes.new" ;;
      gateway) echo "default via $a" >> "$RUN_DIR/l3.routes.new" ;;
    esac
  done
  if [ -r "$RUN_DIR/l3.routes" ]; then
    while read -r pfx rest; do
      grep -q "^$pfx " "$RUN_DIR/l3.routes.new" || ip route del "$pfx" proto static 2>/dev/null
    done < "$RUN_DIR/l3.routes"
  fi
  # 'replace' cada vez: el kernel borra la ruta cuando cae la interfaz y asi vuelve
  while read -r pfx kw val; do
    ip route replace "$pfx" "$kw" "$val" proto static 2>/dev/null
  done < "$RUN_DIR/l3.routes.new"
  mv "$RUN_DIR/l3.routes.new" "$RUN_DIR/l3.routes"
}

l3_relay() {    # $1 = archivo .l3 : ip helper-address -> dnsmasq --dhcp-relay
  want=$(grep '^relay ' "$1" 2>/dev/null)
  old=$(cat "$RUN_DIR/l3.relay" 2>/dev/null)
  pid=$(cat "$RUN_DIR/relay.pid" 2>/dev/null)
  if [ "$want" = "$old" ]; then
    [ -z "$want" ] && return 0
    [ -n "$pid" ] && kill -0 "$pid" 2>/dev/null && return 0
  fi
  [ -n "$pid" ] && kill "$pid" 2>/dev/null
  rm -f "$RUN_DIR/relay.pid"
  printf '%s' "$want" > "$RUN_DIR/l3.relay"
  [ -n "$want" ] || return 0
  command -v dnsmasq >/dev/null 2>&1 || { log "ERROR: ip helper-address sin dnsmasq en la imagen"; return 0; }
  args=$(printf '%s\n' "$want" | while read -r _ ip srv; do
           case "$ip$srv" in *[!0-9.]*) continue ;; esac
           printf -- '--dhcp-relay=%s,%s ' "$ip" "$srv"
         done)
  sleep 0.3
  # shellcheck disable=SC2086
  dnsmasq -k --user=root --port=0 --except-interface=eth0 --log-dhcp \
    --log-facility="$RUN_DIR/relay.log" $args </dev/null >>"$RUN_DIR/relay.log" 2>&1 &
  echo $! > "$RUN_DIR/relay.pid"
}

# Hay una linea 'bond' que incluya el puerto $1 (switch $2)?
is_member() { f=$(l3f "$2"); [ -r "$f" ] && grep -Eq "^bond .* $1( |\$)" "$f"; }

master_of() { [ -e "$SYS/$1/master" ] && basename "$(readlink -f "$SYS/$1/master")"; }

# EtherChannel: 'bond N modo lacp_active ethX...' -> poN (bonding del kernel)
l3_bonds() {    # $1 = archivo .l3, $2 = switch
  for d in "$SYS"/po*; do                              # borrar los que sobran o cambiaron de modo
    [ -e "$d" ] || continue
    n=${d##*/po}
    want=$(awk -v n="$n" '$1=="bond" && $2==n {print $3" "$4}' "$1")
    [ -n "$want" ] && [ "$want" = "$(cat "$RUN_DIR/bond.$n" 2>/dev/null)" ] && continue
    ip link del dev "po$n" 2>>"$LOG"
    rm -f "$RUN_DIR/bond.$n"
  done
  grep '^bond ' "$1" | while read -r _ n mode act members; do
    valid_bond "po$n" || continue
    case "$mode" in 802.3ad|balance-xor) ;; *) continue ;; esac
    if [ ! -e "$SYS/po$n" ]; then
      ip link add name "po$n" type bond mode "$mode" miimon 100 2>>"$LOG" || { log "ERROR: sin bonding en el kernel (modprobe bonding)"; continue; }
      if [ "$mode" = 802.3ad ]; then
        ip link set dev "po$n" type bond lacp_rate fast 2>>"$LOG"
        [ "$act" = 0 ] && ip link set dev "po$n" type bond lacp_active off 2>>"$LOG"
      fi
      echo "$mode $act" > "$RUN_DIR/bond.$n"
    fi
    for d in "$SYS"/eth*; do                           # sacar los que ya no son miembros
      p=${d##*/}
      [ "$(master_of "$p")" = "po$n" ] || continue
      case " $members " in *" $p "*) ;; *) ip link set dev "$p" nomaster 2>>"$LOG"; ip link set dev "$p" up 2>>"$LOG" ;; esac
    done
    for p in $members; do
      valid_port "$p" && [ -e "$SYS/$p" ] || continue
      [ "$(master_of "$p")" = "po$n" ] && continue
      ip link set dev "$p" down 2>>"$LOG"              # el bond solo admite esclavos apagados
      ip link set dev "$p" nomaster 2>>"$LOG"
      ip link set dev "$p" master "po$n" 2>>"$LOG"
      ip link set dev "$p" up 2>>"$LOG"
    done
    if [ ! -e "$SYS/po$n/master" ]; then
      ip link set dev "po$n" up 2>>"$LOG"
      ip link set dev "po$n" master br0 2>>"$LOG" && apply "po$n" "$2"
    fi
  done
}

l3_sync_locked() {
  sw=$1; f=$(l3f "$sw")
  [ -f "$f" ] || return 0
  # 1) ajustes globales (solo si el switch usa capa 3: linea 'routing')
  routing=$(awk '$1=="routing"{print $2}' "$f")
  if [ -n "$routing" ]; then
    [ "$routing" = 1 ] || routing=0
    sc net.ipv4.ip_forward="$routing"
    sc net.ipv4.conf.all.ignore_routes_with_linkdown=1
    sc net.ipv4.conf.all.arp_ignore=1
    sc net.ipv4.conf.all.arp_announce=2
    ip route del default dev eth0 2>/dev/null          # la gestion de Docker no es una salida
  fi
  mac=$(awk '$1=="mac"{print $2}' "$f")
  if [ -n "$mac" ] && [ "$(cat "$SYS/br0/address" 2>/dev/null)" != "$mac" ]; then
    ip link set dev br0 address "$mac" 2>>"$LOG"
  fi
  # STP del kernel (tambien tras redesplegar); solo cuando cambia la linea
  stp=$(grep '^stp ' "$f")
  if [ -n "$stp" ] && [ "$stp" != "$(cat "$RUN_DIR/l3.stp" 2>/dev/null)" ]; then
    echo "$stp" | { read -r _ prio fd age
      if [ "$prio" = off ]; then ip link set dev br0 type bridge stp_state 0 2>>"$LOG"
      else ip link set dev br0 type bridge stp_state 1 priority "$prio" forward_delay "$fd" max_age "$age" 2>>"$LOG"; fi; }
  fi
  printf '%s' "$stp" > "$RUN_DIR/l3.stp"
  l3_bonds "$f" "$sw"
  # 2) SVI: borrar las que ya no estan y crear/actualizar el resto
  for d in "$SYS"/vlan*; do
    [ -e "$d" ] || continue
    v=${d##*/vlan}
    grep -q "^svi $v " "$f" && continue
    ip link del dev "vlan$v" 2>>"$LOG"
    if [ "$v" = 1 ]; then bridge vlan add dev br0 vid 1 self pvid untagged 2>>"$LOG"
    else bridge vlan del dev br0 vid "$v" self 2>>"$LOG"; fi
  done
  grep '^svi ' "$f" | while read -r _ v adm addr; do
    case "$v" in ''|*[!0-9]*) continue ;; esac
    if [ ! -e "$SYS/vlan$v" ]; then
      bridge vlan add dev br0 vid "$v" self 2>>"$LOG"      # etiquetada hacia la CPU
      ip link add link br0 name "vlan$v" type vlan id "$v" 2>>"$LOG" || continue
    fi
    set_addr "vlan$v" "$addr"
    if [ "$adm" = up ] && vlan_active "$v" "$sw"; then set_state "vlan$v" up; else set_state "vlan$v" down; fi
  done
  # 3) puertos enrutados (no switchport): fuera de br0; los que dejan de serlo vuelven
  for p in $(cat "$RUN_DIR/l3.ports" 2>/dev/null); do
    is_routed "$p" "$sw" && continue
    [ -e "$SYS/$p" ] || continue
    ip -4 addr flush dev "$p" 2>>"$LOG"
    ip link set dev "$p" master br0 2>>"$LOG" && apply "$p" "$sw"
  done
  awk '$1=="port"{print $2}' "$f" > "$RUN_DIR/l3.ports"
  grep '^port ' "$f" | while read -r _ p adm addr; do
    valid_port "$p" && [ -e "$SYS/$p" ] || continue
    [ -e "$SYS/$p/master" ] && ip link set dev "$p" nomaster 2>>"$LOG"
    set_addr "$p" "$addr"
    set_state "$p" "$adm"
  done
  # 4) rutas y 5) relay DHCP
  l3_routes "$f"
  l3_relay "$f"
  l3_proto "$sw"
}

# OSPF y HSRP: <switch>.proto es un guion idempotente que escribe ios_sim
l3_proto() {
  g="$IOS_STATE/$1.proto"
  [ -f "$g" ] || return 0
  cmp -s "$g" "$RUN_DIR/l3.proto" && return 0
  cp "$g" "$RUN_DIR/l3.proto"
  sh "$RUN_DIR/l3.proto" >>"$LOG" 2>&1 || log "ERROR: fallo al aplicar OSPF/HSRP"
}

l3_sync() { lock; l3_sync_locked "$1"; unlock; }

daemon() {
  sw=$1
  valid_sw "$sw" || { log "ERROR: falta el nombre del switch (sh /sw-vlan.sh sw2)"; sw=none; }
  rmdir "$RUN_DIR/l3.lock" 2>/dev/null
  # apagar y encender (docker stop/start) conserva /tmp: nada de lo anterior vale
  rm -f "$RUN_DIR"/l3.* "$RUN_DIR"/bond.* "$RUN_DIR"/relay.pid "$RUN_DIR"/vty-*.pid
  if [ "$RUN_DIR" = /tmp ]; then rm -rf /tmp/rvr; rm -f /var/run/keepalived.pid /var/run/vrrp.pid; fi
  : > "$RUN_DIR/l3.proto"                          # contenedor (re)arrancado: reaplicar
  if [ ! -e "$SYS/br0" ]; then
    ip link add name br0 type bridge vlan_filtering 1 vlan_default_pvid 1 2>>"$LOG"
  fi
  if [ "$(cat "$SYS/br0/bridge/vlan_filtering" 2>/dev/null)" = "1" ]; then
    # STP encendido de fabrica, como un switch real (~8 s hasta forwarding)
    ip link set dev br0 type bridge stp_state 1 priority 32768 forward_delay 400 max_age 600 2>>"$LOG"
    ip link set br0 up
    log "br0 listo (vlan_filtering=1), config $IOS_STATE/$sw.vlan"
  else
    log "ERROR: br0 sin vlan_filtering (falta iproute2: imagen redes-vr/switch:1)"
  fi
  while true; do
    l3_sync "$sw"                                  # antes de agregar puertos: STP ya activo
    for d in "$SYS"/eth*; do
      p=${d##*/}
      valid_port "$p" || continue                  # eth0 = gestion, se ignora
      if [ ! -e "$d/master" ] && ! is_routed "$p" "$sw" && ! is_member "$p" "$sw"; then
        if ip link set "$p" master br0 2>>"$LOG"; then
          apply "$p" "$sw"
        fi
      fi
    done
    sleep 1
  done
}

case "$1" in
  apply) { valid_port "$2" || valid_bond "$2"; } && valid_sw "$3" || { echo "uso: sw-vlan.sh apply ethN swN" >&2; exit 1; }
         apply "$2" "$3" ;;
  show)  bridge vlan show ;;
  l3)    valid_sw "$2" || { echo "uso: sw-vlan.sh l3 <switch>" >&2; exit 1; }
         l3_sync "$2" ;;
  *)     daemon "$1" ;;
esac
