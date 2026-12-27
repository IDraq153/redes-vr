#!/bin/bash
# REDES-VR - valida el switch capa 3 en WSL (no toca el laboratorio redes-vr).
#   sudo bash mls-lab/prueba-mls.sh           despliega, prueba y destruye
#   sudo bash mls-lab/prueba-mls.sh --dejar   deja el laboratorio encendido
cd "$(dirname "$0")" || exit 1
[ "$(id -u)" = 0 ] || exec sudo bash "$(basename "$0")" "$@"
LAB=mls-lab; TOPO=mls-lab.clab.yml; OK=0; FALLO=0

dx()  { local n=$1; shift; docker exec "clab-$LAB-$n" "$@"; }
# ios <id> <contenedor|-> : comandos IOS por stdin
ios() {
  local id=$1 node=$2 extra=()
  [ "$node" = - ] || extra=(--docker "clab-$LAB-$node")
  (cd .. && python3 -W ignore -m ios_sim --switch "$id" --state-dir mls-lab/ios_state \
     --links-file mls-lab/links.json "${extra[@]}")
}
check() {   # check "nombre" comando...
  local name=$1; shift
  if "$@" >/dev/null 2>&1; then echo "OK    $name"; OK=$((OK+1)); else echo "FALLO $name"; FALLO=$((FALLO+1)); fi
}
pings()   { dx "$1" ping -c 3 -W 1 "$2"; }
nopings() { ! dx "$1" ping -c 2 -W 1 "$2"; }
fin() {
  if [ "$1" != --dejar ]; then
    containerlab destroy -t "$TOPO" --cleanup >/dev/null 2>&1
    rm -rf ios_state
  fi
}

docker image inspect redes-vr/switch:1 >/dev/null 2>&1 || docker build -q -t redes-vr/switch:1 ../vlan-lab || exit 1
docker image inspect redes-vr/mls:2 >/dev/null 2>&1 || docker build -q -t redes-vr/mls:2 . || exit 1

modprobe bonding 2>/dev/null           # EtherChannel
containerlab destroy -t "$TOPO" --cleanup >/dev/null 2>&1
rm -rf ios_state; mkdir -p ios_state
echo "== Config IOS (antes del deploy, como una startup-config)"
ios sw1 - < sw1.ios >/dev/null || exit 1
ios mls1 - < mls1.ios >/dev/null || exit 1
echo "== Deploy"
containerlab deploy -t "$TOPO" >/dev/null || { echo "FALLO deploy"; exit 1; }
sleep 20      # STP (listening + learning) y SVI

echo "== Inter-VLAN con SVI"
check "pc1 -> su gateway (SVI Vlan10)"           pings pc1 192.168.10.1
check "pc1 -> pc2 (misma VLAN)"                  pings pc1 192.168.10.12
check "pc1 (VLAN10) -> pc3 (VLAN20)"             pings pc1 192.168.20.13
check "pc4 (VLAN20) -> pc2 (VLAN10)"             pings pc4 192.168.10.12
echo "== Puerto enrutado (no switchport)"
check "eth5 del MLS fuera de br0"                sh -c "! docker exec clab-$LAB-mls ip -o link show eth5 | grep -q 'master br0'"
check "pc1 -> pc5 (10.0.0.2)"                    pings pc1 10.0.0.2
check "pc5 -> pc3"                               pings pc5 192.168.20.13
echo "== SVI de gestion del 2960"
check "pc1 -> SW 192.168.10.2 (misma VLAN)"      pings pc1 192.168.10.2
check "pc3 -> SW 192.168.10.2 (ip default-gateway)" pings pc3 192.168.10.2
echo "== STP con lazo"
check "STP encendido con forward_delay 4 s"      sh -c "[ \"\$(docker exec clab-$LAB-sw cat /sys/class/net/br0/bridge/stp_state /sys/class/net/br0/bridge/forward_delay | tr '\n' ' ')\" = '1 400 ' ]"
BLK=$( { dx sw bridge link show; dx mls bridge link show; } | grep -c 'state blocking')
check "exactamente 1 puerto bloqueado (hay $BLK)" test "$BLK" = 1
A=$(dx pc1 cat /sys/class/net/eth1/statistics/rx_packets); sleep 3
B=$(dx pc1 cat /sys/class/net/eth1/statistics/rx_packets)
check "sin tormenta de broadcast ($((B-A)) tramas en 3 s)" test $((B-A)) -lt 500
check "show spanning-tree muestra Altn BLK"      sh -c "printf 'enable\nshow spanning-tree\n' | (cd .. && python3 -W ignore -m ios_sim --switch sw1 --state-dir mls-lab/ios_state --docker clab-$LAB-sw) | grep -q 'Altn BLK'"
FWD=$(dx sw bridge link show | grep -E ' eth2[34][@:].*state forwarding' | grep -oE 'eth2[34]' | head -1)
dx sw ip link set "$FWD" down; sleep 15
check "cae la troncal activa ($FWD) y la otra toma el relevo" pings pc1 192.168.20.13
dx sw ip link set "$FWD" up; sleep 12

echo "== ip helper-address (DHCP a traves del MLS; servidor dnsmasq en pc5)"
dx pc5 dnsmasq --user=root --conf-file=/dev/null --port=0 --interface=eth1 --dhcp-authoritative \
  --dhcp-range=192.168.20.100,192.168.20.150,255.255.255.0,1h --dhcp-option=3,192.168.20.1 \
  --dhcp-leasefile=/tmp/dhcp.leases --log-dhcp --log-facility=/tmp/dnsmasq.log \
  || echo "AVISO: dnsmasq no arranco en pc5"
check "pc4 recibe IP 192.168.20.1xx"             sh -c "docker exec clab-$LAB-pc4 sh -c 'ip addr flush dev eth1; udhcpc -i eth1 -n -q -t 8' >/dev/null 2>&1; docker exec clab-$LAB-pc4 ip -4 addr show eth1 | grep -q '192.168.20.1[0-5][0-9]/'"
dx pc4 sh -c 'ip addr flush dev eth1; ip addr add 192.168.20.14/24 dev eth1; ip route replace default via 192.168.20.1'

echo "== Sacar y meter el cable del puerto enrutado"
dx mls ip link del eth5; sleep 2
containerlab tools veth create -a "clab-$LAB-mls:eth5" -b "clab-$LAB-pc5:eth1" >/dev/null 2>&1
dx pc5 sh -c 'ip link set eth1 up; ip addr flush dev eth1; ip addr add 10.0.0.2/30 dev eth1; ip route replace default via 10.0.0.1'
sleep 12
check "pc1 -> pc5 tras reconectar (la config se conserva)" pings pc1 10.0.0.2

echo "== Cambios en vivo y comandos desde el switch"
printf 'enable\nconfigure terminal\nno ip routing\nend\n' | ios mls1 mls >/dev/null
check "'no ip routing' corta el inter-VLAN"      nopings pc1 192.168.20.13
printf 'enable\nconfigure terminal\nip routing\nend\n' | ios mls1 mls >/dev/null
sleep 2
check "'ip routing' lo devuelve"                 pings pc1 192.168.20.13
OUT=$(printf 'enable\nping 192.168.10.11\n' | ios mls1 mls)
check "ping desde el MLS con salida IOS"         sh -c 'echo "$1" | grep -Eq "Success rate is (60|80|100) percent"' _ "$OUT"
OUT=$(printf 'enable\nshow ip route\nshow arp\nshow interfaces fa0/5\n' | ios mls1 mls)
check "show ip route con C/L"                    sh -c 'echo "$1" | grep -q "C        192.168.10.0/24 is directly connected, Vlan10"' _ "$OUT"
check "show arp con datos reales"                sh -c 'echo "$1" | grep -Eq "192.168.10.11 +0"' _ "$OUT"
check "contadores reales en show interfaces"     sh -c 'echo "$1" | grep -Eq " [1-9][0-9]* packets input"' _ "$OUT"

echo "== EtherChannel (Fa0/23-24)"
chan() {   # chan <modo en sw> <modo en mls>
  printf 'enable\nconfigure terminal\ninterface range fa0/23 - 24\nno channel-group\nchannel-group 1 mode %s\nend\n' "$1" | ios sw1 sw >/dev/null
  printf 'enable\nconfigure terminal\ninterface range fa0/23 - 24\nno channel-group\nchannel-group 1 mode %s\nend\n' "$2" | ios mls1 mls >/dev/null
  sleep 15
}
summary() { printf 'enable\nshow etherchannel summary\n' | ios "$1" "$2" | grep -E '^1 +Po1'; }
chan active active
S=$(summary sw1 sw)
check "LACP active/active: Po1(SU) con 2 puertos P"  sh -c 'echo "$1" | grep -q "Po1(SU).*Fa0/23(P) Fa0/24(P)"' _ "$S"
check "Po1 esta en br0 con 2 esclavos"              sh -c "[ \$(docker exec clab-$LAB-sw ip -o link show master po1 | wc -l) = 2 ]"
check "sin puertos bloqueados por STP (un solo enlace logico)" sh -c "! { docker exec clab-$LAB-sw bridge link show; docker exec clab-$LAB-mls bridge link show; } | grep -q 'state blocking'"
check "inter-VLAN por el EtherChannel"              pings pc1 192.168.20.13
dx sw ip link set eth23 down; sleep 5
check "cae un miembro y sigue el trafico"           pings pc1 192.168.20.13
S=$(summary sw1 sw)
check "el miembro caido ya no esta en P"            sh -c '! echo "$1" | grep -q "Fa0/23(P)"' _ "$S"
dx sw ip link set eth23 up; sleep 8
chan on on
S=$(summary mls1 mls)
check "modo on/on agrupa"                           sh -c 'echo "$1" | grep -q "Po1(SU)"' _ "$S"
check "trafico con modo on"                         pings pc1 192.168.20.13
chan on active
S=$(summary mls1 mls)
check "on contra active: el lado LACP no agrupa"    sh -c 'echo "$1" | grep -q "Po1(SD)"' _ "$S"
chan passive passive
echo "INFO  passive/passive (en IOS no forma canal): $(summary sw1 sw)"

echo "== RESULTADO: $OK OK, $FALLO FALLO"
fin "$1"
[ "$FALLO" = 0 ]
