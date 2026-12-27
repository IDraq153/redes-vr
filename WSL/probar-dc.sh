#!/bin/bash
# REDES-VR - prueba integral en WSL. Imprime OK/FALLO y guarda _resultados/probar-dc-FECHA.log
#   sudo bash probar-dc.sh         pide confirmación
#   sudo bash probar-dc.sh --si    sin preguntar
#   sudo bash probar-dc.sh --solo mls,ssh,psec [--si]   solo esas secciones (--ayuda: nombres)
# Empieza y termina con el laboratorio DE FÁBRICA (lo recrea dos veces). Tu config anterior NO se
# borra: se mueve a ~/redes-vr/ios_state_respaldos/antes-FECHA/.
if [ -f "$0" ] && grep -q $'\r' "$0"; then export REDESVR_SRC="$(cd "$(dirname "$0")" && pwd)"; exec bash <(tr -d '\r' < "$0") "$@"; fi #
ayuda() {
  cat <<'AYUDA'
uso: sudo bash probar-dc.sh [--si] [--solo SECCION[,SECCION]]
Secciones (entre corchetes, lo que se ejecuta además porque lo necesita):
  mls     switch capa 3 aparte (mls-lab); no toca redes-vr
  base    17 nodos arriba y bridge_api
  ros     router-on-a-stick + DHCP + DNS + Web
  svi     VLAN 50 + SVI en mls1
  acl     ACL en RA1                               [ros]
  nat     NAT/PAT en RA1                           [ros]
  cdp     CDP                                      [ros]
  shut    shutdown real en el router               [ros]
  ssh     SSH/telnet a RA1 y SSH a la SVI de mls1  [ros, svi]
  syslog  Syslog y NTP contra srv1                 [ros, ssh]
  ospf    OSPF triángulo y reconvergencia          [ros, ssh]
  hsrp    HSRP R1/R2                               [ospf]
  psec    port security en sw1 (Fa0/5, pc7)
  almacen equipos de reserva y encendido/apagado real
AYUDA
}
TODAS="mls base ros svi acl nat cdp shut ssh syslog ospf hsrp psec almacen"
SI=0; SOLO=
while [ $# -gt 0 ]; do
  case "$1" in
    --si) SI=1 ;;
    --solo) SOLO=${2:-}; [ -n "$SOLO" ] || { ayuda >&2; exit 1; }; shift ;;
    --solo=*) SOLO=${1#--solo=} ;;
    --ayuda|-h|--help) ayuda; exit 0 ;;
    *) echo "opción desconocida: $1" >&2; ayuda >&2; exit 1 ;;
  esac
  shift
done
QUIERO=" "
pide() {   # añade una sección y sus dependencias
  case "$QUIERO" in *" $1 "*) return ;; esac
  QUIERO="$QUIERO$1 "
  case "$1" in
    acl|nat|cdp|shut) pide ros ;;
    ssh) pide ros; pide svi ;;
    syslog|ospf) pide ros; pide ssh ;;
    hsrp) pide ospf ;;
  esac
}
for x in $(echo "${SOLO:-$TODAS}" | tr ',' ' '); do
  case " $TODAS " in *" $x "*) pide "$x" ;; *) echo "sección desconocida: $x" >&2; ayuda >&2; exit 1 ;; esac
done
quiere() { case "$QUIERO" in *" $1 "*) return 0 ;; esac; return 1; }
[ "$(id -u)" = 0 ] || { echo "ejecuta con sudo: sudo bash probar-dc.sh" >&2; exit 1; }
SRC=${REDESVR_SRC:-$(cd "$(dirname "$0")" && pwd)}
CASA=$(getent passwd "${SUDO_USER:-$(id -un)}" | cut -d: -f6)
DEST=${REDESVR_DEST:-$CASA/redes-vr}
export REDESVR_DEST=$DEST
[ -f "$DEST/redes-vr.clab.yml" ] || { echo "instala antes: sudo bash instalar-dc.sh" >&2; exit 1; }
if [ "$SI" = 0 ] && [ "$QUIERO" != " mls " ]; then
  read -r -p "Se recreará redes-vr (se pierden IPs de PCs, cables y config sin guardar). ¿Seguir? [s/N] " r
  [ "$r" = s ] || [ "$r" = S ] || exit 1
fi
FECHA=$(date +%Y%m%d-%H%M%S)
mkdir -p "$SRC/_resultados"
LOG=$SRC/_resultados/probar-dc-$FECHA.log
exec > >(tee "$LOG") 2>&1
cd "$DEST" || exit 1
API=http://127.0.0.1:5000
P=clab-redes-vr
OK=0; FALLO=0
ok()    { echo "OK    $1"; OK=$((OK+1)); }
mal()   { echo "FALLO $1"; FALLO=$((FALLO+1)); }
check() { local n=$1; shift; if "$@" >/dev/null 2>&1; then ok "$n"; else mal "$n"; fi; }
tiene() { if printf '%s' "$2" | grep -Eq -- "$3"; then ok "$1"; else mal "$1"; printf '%s\n' "$2" | tail -n 8 | sed 's/^/      | /'; fi; }
dx()    { local n=$1; shift; docker exec "$P-$n" "$@"; }
ios()   { local n=$1; shift; printf '%s\n' "$@" | python3 -B ios_send.py "$n" -; }
cable() {
  curl -s -X DELETE "$API/links/$1" >/dev/null
  curl -s -X POST "$API/links" -d "{\"cableId\":\"$1\",\"a\":{\"node\":\"$2\",\"iface\":\"$3\"},\"b\":{\"node\":\"$4\",\"iface\":\"$5\"}}" >/dev/null
}

fabrica() {   # $1 = carpeta donde apartar el ios_state actual (se mueve, no se borra)
  bash "$DEST/detener.sh"
  mkdir -p "$DEST/ios_state_respaldos/$1" "$DEST/ios_state"
  for f in "$DEST"/ios_state/* "$DEST"/bridge_links.json "$DEST"/power_state.json; do
    [ -e "$f" ] && mv -- "$f" "$DEST/ios_state_respaldos/$1/"
  done
  (cd "$DEST" && python3 -B energia.py huerfanos)
  containerlab deploy -t "$DEST/redes-vr.clab.yml" --reconfigure >/dev/null || return 1
  bash "$DEST/arrancar.sh" || return 1
  sleep 5
}
fin() {
  trap - EXIT
  echo "== Volviendo a fábrica"
  fabrica "prueba-$FECHA" >/dev/null 2>&1 && echo "laboratorio de fábrica listo" || echo "AVISO: no pude volver a fábrica"
  echo "Tu config anterior: $DEST/ios_state_respaldos/antes-$FECHA/ (para recuperarla, cópiala a ios_state/ y redesplega)"
  echo "== RESULTADO: $OK OK, $FALLO FALLO   (log: $LOG)"
}

echo "== REDES-VR prueba integral $FECHA"; uname -r
python3 -B kernel_check.py
echo "secciones:$QUIERO"
if quiere mls; then
echo "== Switch capa 3 aparte (mls-lab): VLAN+SVI, STP, EtherChannel"
R=$(bash mls-lab/prueba-mls.sh 2>&1); echo "$R"
OK=$((OK + $(echo "$R" | grep -c '^OK '))); FALLO=$((FALLO + $(echo "$R" | grep -c '^FALLO ')))
echo "$R" | grep -q '== RESULTADO' || mal "prueba-mls.sh no llegó al final"
fi
if [ "$QUIERO" = " mls " ]; then
  echo "== RESULTADO: $OK OK, $FALLO FALLO   (log: $LOG)"; exit 0
fi

echo "== Laboratorio redes-vr de fábrica"
trap fin EXIT
fabrica "antes-$FECHA" || { mal "no se pudo desplegar o arrancar"; exit 1; }
if quiere base; then
ABAJO=0
for n in sw1 r1 sw2 mls1 ra1 r2 srv1 pc1 pc2 pc3 pc4 pc5 pc6 pc7 pc8 pc9 pc10; do
  [ "$(docker inspect -f '{{.State.Running}}' "$P-$n" 2>/dev/null)" = true ] || { mal "nodo $n apagado"; ABAJO=1; }
done
[ "$ABAJO" = 0 ] && ok "17 nodos arriba"
tiene "bridge_api /status" "$(curl -s -m 10 $API/status)" '"ok": true'
fi

espera() { local s=$1; shift; local i; for i in $(seq 1 "$s"); do "$@" >/dev/null 2>&1 && return 0; sleep 1; done; return 1; }
contiene() { dx "$1" sh -c "$2" 2>&1 | grep -Eq -- "$3"; }
vecinos()  { [ "$(dx "$1" vtysh -c 'show ip ospf neighbor' 2>/dev/null | grep -c 'Full/')" = "$2" ]; }
ruta()     { contiene r1 "ip route show 192.168.30.0/24" "$1"; }
hsrp()     { ios "$1" enable 'show standby brief' | grep -Eq "^Gi0/2.* $2 "; }

if quiere ros; then
echo "== Router-on-a-stick + DHCP (relay) + DNS + Web (lab6/svc-ros.sh)"
R=$(bash lab6/svc-ros.sh 2>&1); echo "$R"
OK=$((OK + $(echo "$R" | grep -c '^  OK '))); FALLO=$((FALLO + $(echo "$R" | grep -c '^  FALLO ')))
for t in 192.168.10.12 192.168.20.13; do check "pc1 -> $t (lab 6)" dx pc1 ping -c 3 -W 1 $t; done
fi

if quiere svi; then
echo "== VLAN + SVI en mls1"
cable P5 pc5 nic1 mls1 eth1
ios mls1 enable "configure terminal" "vlan 50" exit "interface fa0/1" "switchport mode access" \
  "switchport access vlan 50" "interface vlan 50" "ip address 192.168.50.1 255.255.255.0" "no shutdown" end >/dev/null
dx pc5 sh -c 'ip -4 addr flush dev eth1; ip addr add 192.168.50.5/24 dev eth1'
sleep 12
check "pc5 -> SVI Vlan50 de mls1" dx pc5 ping -c 3 -W 1 192.168.50.1
fi

if quiere acl; then
echo "== ACL en RA1"
ios ra1 enable "configure terminal" "ip access-list extended PRUEBA" "deny icmp any host 192.168.30.10" \
  "permit ip any any" "interface g0/0.10" "ip access-group PRUEBA in" end >/dev/null
if dx pc1 ping -c 2 -W 1 192.168.30.10 >/dev/null 2>&1; then mal "la ACL bloquea el ping"; else ok "la ACL bloquea el ping"; fi
tiene "show access-lists cuenta coincidencias" "$(ios ra1 enable 'show access-lists')" 'match'
ios ra1 enable "configure terminal" "interface g0/0.10" "no ip access-group PRUEBA in" exit \
  "no ip access-list extended PRUEBA" end >/dev/null
check "sin ACL vuelve el ping" dx pc1 ping -c 2 -W 1 192.168.30.10
fi

if quiere nat; then
echo "== NAT/PAT en RA1"
ios ra1 enable "configure terminal" "access-list 1 permit 192.168.10.0 0.0.0.255" "interface g0/0.10" \
  "ip nat inside" "interface g0/1" "ip nat outside" exit "ip nat inside source list 1 interface g0/1 overload" end >/dev/null
dx pc1 ping -c 3 -W 1 192.168.30.10 >/dev/null 2>&1
tiene "show ip nat translations (PAT)" "$(ios ra1 enable 'show ip nat translations')" '192\.168\.30\.1[: ].*192\.168\.10\.'
ios ra1 enable "configure terminal" "no ip nat inside source list 1 interface g0/1 overload" \
  "interface g0/0.10" "no ip nat inside" "interface g0/1" "no ip nat outside" end >/dev/null
fi

if quiere cdp; then
echo "== CDP"
tiene "RA1 ve a SW2 y SW1" "$(ios ra1 enable 'show cdp neighbors' | tr '\n' ' ')" 'Gig 0/0.*Gig 0/1'
tiene "SW2 ve a RA1" "$(ios sw2 enable 'show cdp neighbors')" 'Gig 0/0'
fi

if quiere shut; then
echo "== shutdown real en el router"
ios ra1 enable "configure terminal" "interface g0/0" shutdown end >/dev/null; sleep 2
tiene "SW2 pierde el enlace Fa0/24" "$(dx sw2 cat /sys/class/net/eth24/operstate)" 'down'
ios ra1 enable "configure terminal" "interface g0/0" "no shutdown" end >/dev/null; sleep 12
tiene "no shutdown lo recupera" "$(dx sw2 cat /sys/class/net/eth24/operstate)" '^up'
fi

if quiere ssh; then
echo "== SSH y telnet (sesión IOS por la red; sin cifrado real)"
ios ra1 enable "configure terminal" "hostname RA1" "ip domain-name lab.local" "username admin secret cisco123" \
  "enable secret class" "crypto key generate rsa modulus 1024" "line vty 0 4" "login local" \
  "transport input ssh telnet" end >/dev/null
tiene "ssh desde PC01" "$(ios pc1 'ssh -l admin 192.168.10.1' cisco123 enable class 'show users' exit)" 'vty 0 +admin'
tiene "telnet desde PC01" "$(ios pc1 'telnet 192.168.10.1' admin cisco123 exit)" 'RA1>'
tiene "clave mala rechazada" "$(ios pc1 'ssh -l admin 192.168.10.1' x x x)" 'Login invalid'
ios ra1 enable class "configure terminal" "line vty 0 4" "transport input ssh" end >/dev/null
tiene "telnet cerrado con 'transport input ssh'" "$(ios pc1 'telnet 192.168.10.1')" 'refused'
tiene "ssh desde SW2 (sin IP) falla" "$(ios sw2 enable 'ssh -l admin 192.168.10.1')" 'unreachable'

echo "== SSH a la SVI de mls1 (desde PC05, Vlan50)"
ios mls1 enable "configure terminal" "hostname MLS1" "ip domain-name lab.local" "username admin secret cisco123" \
  "enable secret class" "crypto key generate rsa modulus 1024" "line vty 0 4" "login local" \
  "transport input ssh" end >/dev/null
tiene "ssh desde PC05 a la SVI de mls1" "$(ios pc5 'ssh -l admin 192.168.50.1' cisco123 enable class 'show users' exit)" 'vty 0 +admin'
fi

if quiere syslog; then
echo "== Syslog y NTP contra srv1"
ios ra1 enable class "configure terminal" "logging host 192.168.30.10" "ntp server 192.168.30.10" \
  "interface g0/2" "no shutdown" shutdown end >/dev/null
sleep 3
tiene "srv1 recibe el syslog de RA1" "$(dx srv1 cat /var/log/remote.log 2>&1)" 'RA1: .*%(LINK|SYS)-'
tiene "NTP responde desde srv1" "$(ios ra1 enable class 'show ntp status')" 'Clock is synchronized'
fi

if quiere ospf; then
echo "== OSPF: triángulo R1-RA1-R2"
cable O1 r1 eth1 ra1 eth3
cable O2 ra1 eth4 r2 eth1
cable O3 r1 eth2 r2 eth2
cable H1 pc6 nic1 mls1 eth2
cable H2 r1 eth3 mls1 eth3
cable H3 r2 eth3 mls1 eth4
ios mls1 enable class "configure terminal" "vlan 60" exit "interface range fa0/2 - 4" "switchport mode access" \
  "switchport access vlan 60" end >/dev/null
ios r1 enable "configure terminal" "hostname R1" "interface g0/0" "ip address 10.0.12.1 255.255.255.252" "no shutdown" \
  "interface g0/1" "ip address 10.0.13.1 255.255.255.252" "no shutdown" \
  "interface g0/2" "ip address 192.168.60.2 255.255.255.0" "no shutdown" \
  "standby 1 ip 192.168.60.1" "standby 1 priority 110" "standby 1 preempt" "standby 1 track g0/0 20" exit \
  "router ospf 1" "router-id 1.1.1.1" "network 10.0.0.0 0.255.255.255 area 0" \
  "network 192.168.60.0 0.0.0.255 area 0" "passive-interface g0/2" end >/dev/null
ios ra1 enable class "configure terminal" "interface g0/2" "ip address 10.0.12.2 255.255.255.252" "no shutdown" \
  "interface g0/3" "ip address 10.0.23.1 255.255.255.252" "no shutdown" exit \
  "router ospf 1" "router-id 2.2.2.2" "network 10.0.0.0 0.255.255.255 area 0" \
  "network 192.168.30.0 0.0.0.255 area 0" "passive-interface g0/1" end >/dev/null
ios r2 enable "configure terminal" "hostname R2" "interface g0/0" "ip address 10.0.23.2 255.255.255.252" "no shutdown" \
  "interface g0/1" "ip address 10.0.13.2 255.255.255.252" "no shutdown" \
  "interface g0/2" "ip address 192.168.60.3 255.255.255.0" "no shutdown" \
  "standby 1 ip 192.168.60.1" "standby 1 preempt" exit \
  "router ospf 1" "router-id 3.3.3.3" "network 10.0.0.0 0.255.255.255 area 0" \
  "network 192.168.60.0 0.0.0.255 area 0" "passive-interface g0/2" end >/dev/null
dx pc6 sh -c 'ip -4 addr flush dev eth1; ip addr add 192.168.60.10/24 dev eth1; ip route replace default via 192.168.60.1 dev eth1'
check "R1 tiene 2 vecinos FULL" espera 90 vecinos r1 2
check "RA1 tiene 2 vecinos FULL" espera 30 vecinos ra1 2
check "R2 tiene 2 vecinos FULL" espera 30 vecinos r2 2
check "R1 aprende 192.168.30.0/24 por OSPF vía RA1" espera 30 ruta 'via 10\.0\.12\.2 .*proto ospf'
tiene "show ip route en R1 (O)" "$(ios r1 enable 'show ip route')" 'O +192\.168\.30\.0.*\[110/2\] via 10\.0\.12\.2'
tiene "show ip ospf neighbor" "$(ios r1 enable 'show ip ospf neighbor')" '3\.3\.3\.3 +1 +FULL'
check "pc6 -> srv1 por el gateway virtual" espera 40 dx pc6 ping -c 2 -W 1 192.168.30.10

echo "== OSPF: corte del enlace R1-RA1 y reconvergencia"
ios ra1 enable class "configure terminal" "interface g0/2" shutdown end >/dev/null
check "R1 reconverge por R2" espera 60 ruta 'via 10\.0\.13\.2 .*proto ospf'
check "pc6 -> srv1 tras el corte" espera 30 dx pc6 ping -c 2 -W 1 192.168.30.10
ios ra1 enable class "configure terminal" "interface g0/2" "no shutdown" end >/dev/null
check "R1 vuelve al camino por RA1" espera 90 ruta 'via 10\.0\.12\.2 .*proto ospf'
fi

if quiere hsrp; then
echo "== HSRP R1 (activo) / R2"
check "R1 es Active" espera 30 hsrp r1 Active
check "R2 es Standby" espera 30 hsrp r2 Standby
ios r1 enable "configure terminal" "interface g0/2" shutdown end >/dev/null
check "failover: R2 pasa a Active" espera 30 hsrp r2 Active
check "failover: pc6 -> gateway virtual" espera 20 dx pc6 ping -c 2 -W 1 192.168.60.1
check "failover: pc6 -> srv1" espera 60 dx pc6 ping -c 2 -W 1 192.168.30.10
tiene "MAC virtual HSRP en la PC" "$(dx pc6 ip neigh show 192.168.60.1)" '00:00:0c:07:ac:01'
ios r1 enable "configure terminal" "interface g0/2" "no shutdown" end >/dev/null
check "preempt: R1 recupera Active" espera 60 hsrp r1 Active
check "pc6 -> srv1 con R1 de vuelta" espera 40 dx pc6 ping -c 2 -W 1 192.168.30.10
fi

if quiere psec; then
echo "== Port security en sw1 Fa0/5 (pc7 -> pc8): maximum 1, sticky, violation shutdown"
MAC7=02:00:00:00:10:07; OTRA=02:00:00:00:00:99
cable PS1 pc7 nic1 sw1 eth5
cable PS2 pc8 nic1 sw1 eth6
dx pc7 sh -c "ip link set eth1 address $MAC7; ip -4 addr flush dev eth1; ip addr add 192.168.70.7/24 dev eth1"
dx pc8 sh -c 'ip -4 addr flush dev eth1; ip addr add 192.168.70.8/24 dev eth1'
ios sw1 enable "configure terminal" "interface fa0/5" "switchport mode access" "switchport port-security" \
  "switchport port-security mac-address sticky" "switchport port-security violation shutdown" end >/dev/null
psint() { ios sw1 enable 'show port-security interface fa0/5'; }
psdiag() {
  echo "      -- diagnóstico: bridge link / fdb / log de console_server"
  { dx sw1 bridge -d link show dev eth5; dx sw1 bridge fdb show dev eth5
    grep -E 'port-security|sw1\] fallo' "$DEST/logs/console_server.log" | tail -n 5; } 2>&1 | sed 's/^/      | /'
}
pspc()   { dx pc7 ping -c 2 -W 1 192.168.70.8; }
pssube() { dx pc7 sh -c "ip link set eth1 address $MAC7"
           ios sw1 enable "configure terminal" "interface fa0/5" shutdown "no shutdown" end >/dev/null; }
check "pc7 -> pc8 con la MAC aprendida" espera 30 pspc
sleep 3
S=$(psint)
tiene "show port-security: Secure-up" "$S" 'Port Status +: Secure-up'
tiene "1 MAC sticky" "$S" 'Sticky MAC Addresses +: 1'
tiene "show port-security address tiene la MAC de pc7" "$(ios sw1 enable 'show port-security address')" '0200\.0000\.1007 +SecureSticky'
tiene "running-config guarda la sticky" "$(ios sw1 enable 'show running-config')" 'mac-address sticky 0200\.0000\.1007'
KERNEL=$(dx sw1 sh -c 'nft list table bridge redesvr_ps 2>/dev/null; bridge -d link show dev eth5; bridge fdb show dev eth5' 2>&1)
tiene "el kernel lo aplica (puerto bloqueado o nft)" "$KERNEL" 'locked on|ps_eth5'
dx pc7 sh -c "ip link set eth1 address $OTRA"
for i in 1 2 3 4 5 6; do pspc >/dev/null 2>&1; psint | grep -q 'Secure-shutdown' && break; sleep 1; done
S=$(psint)
tiene "MAC nueva: Secure-shutdown (err-disabled)" "$S" 'Port Status +: Secure-shutdown'
tiene "cuenta la violación" "$S" 'Security Violation Count +: [1-9]'
tiene "guarda la MAC infractora" "$S" 'Last Source Address:Vlan +: 0200\.0000\.0099'
tiene "Fa0/5 caído de verdad" "$(dx sw1 cat /sys/class/net/eth5/operstate)" 'down'
case "$S" in *Secure-shutdown*) ;; *) psdiag ;; esac
pssube
check "shutdown/no shutdown recupera (pc7 -> pc8)" espera 40 pspc
tiene "vuelve a Secure-up" "$(psint)" 'Port Status +: Secure-up'

echo "== Port security: violation restrict"
ios sw1 enable "configure terminal" "interface fa0/5" "switchport port-security violation restrict" end >/dev/null
dx pc7 sh -c "ip link set eth1 address $OTRA"
for i in 1 2 3 4; do pspc >/dev/null 2>&1; sleep 1; done
if pspc >/dev/null 2>&1; then mal "restrict descarta a la MAC nueva"; psdiag; else ok "restrict descarta a la MAC nueva"; fi
sleep 3
S=$(psint)
tiene "restrict: el puerto sigue Secure-up" "$S" 'Port Status +: Secure-up'
tiene "restrict: cuenta violaciones" "$S" 'Security Violation Count +: [1-9]'
dx pc7 sh -c "ip link set eth1 address $MAC7"
check "la MAC segura sigue pasando" espera 20 pspc
ios sw1 enable "configure terminal" "interface fa0/5" "no switchport port-security mac-address sticky" \
  "no switchport port-security" "no switchport port-security violation" end >/dev/null
sleep 4
dx pc7 sh -c "ip link set eth1 address $OTRA"
check "sin port-security la MAC nueva pasa" espera 30 pspc
dx pc7 sh -c "ip link set eth1 address $MAC7"
fi

if quiere almacen; then
echo "== Almacén: equipos de reserva y encendido/apagado"
RESERVA="sw3 sw4 mls2 r3 r4 srv2"
estado()   { curl -s -m 10 "$API/devices/$1/power"; }
poder()    { curl -s -m 30 -X POST "$API/devices/$1/power" -d "{\"on\":$2}"; }
enciende() { local n; for n in "$@"; do poder "$n" true >/dev/null; done; sleep 7; }
apaga()    { local n; for n in "$@"; do poder "$n" false >/dev/null; done; sleep 2; }
enlace()   { curl -s -m 10 "$API/links/$1"; }
arriba()   { enlace "$1" | grep -q '"up": true}$'; }
corre()    { [ "$(docker inspect -f '{{.State.Running}}' "$P-$1" 2>/dev/null)" = "$2" ]; }
consola() {   # consola NODO muda|arranque  (arranque: enciende el nodo con la consola ya abierta)
  python3 -B - "$1" "$2" <<'PY'
import json, socket, sys, time, urllib.request
node, modo = sys.argv[1], sys.argv[2]
s = socket.create_connection(("127.0.0.1", 5001), timeout=3)
s.sendall((node + "\n").encode())
def leer(seg):
    out, fin = b"", time.time() + seg
    while time.time() < fin:
        s.settimeout(max(0.05, fin - time.time()))
        try:
            d = s.recv(4096)
        except socket.timeout:
            break
        if not d:
            sys.exit("la consola se cerró")
        out += d
    return out.decode("utf-8", "replace")
s.sendall(b"\r\r")
if leer(2):
    sys.exit("respondió estando apagado")
if modo == "arranque":
    urllib.request.urlopen(urllib.request.Request("http://127.0.0.1:5000/devices/%s/power" % node,
                                                  data=b'{"on": true}', method="POST"), timeout=30)
    texto = leer(9)
    s.sendall(b"\r")
    texto += leer(2)
    if "Press RETURN to get started" not in texto or "Switch>" not in texto:
        sys.exit("sin texto de arranque: %r" % texto)
PY
}
for n in $RESERVA; do
  if corre "$n" false && estado "$n" | grep -q '"power": "off"'; then ok "$n existe y arranca apagado"
  else mal "$n existe y arranca apagado"; fi
done
tiene "/status: solo los 17 de siempre" "$(curl -s -m 10 $API/status | python3 -B -c '
import json,sys
n=json.load(sys.stdin)["nodes"]
print(len(n), sum(x["reserva"] for x in n))')" '^17 0$'
tiene "/status?todos=1: 23 nodos y los de reserva al final" "$(curl -s -m 10 "$API/status?todos=1" | python3 -B -c '
import json,sys
n=json.load(sys.stdin)["nodes"]
print(len(n), " ".join(x["node"] for x in n[17:]))')" '^23 mls2 r3 r4 srv2 sw3 sw4$'
check "consola de sw3 apagado: muda" consola sw3 muda
cable ALM1 sw3 eth1 sw2 eth12   # Fa0/12: libre (lab6 usa Fa0/1-4 y 24)
tiene "cable sw3-sw2 con sw3 apagado: abajo" "$(enlace ALM1)" '"up": false}$'
check "encender sw3: la consola abierta muestra el arranque" consola sw3 arranque
check "cable sw3-sw2 sube al encender" espera 20 arriba ALM1
ios sw3 enable "configure terminal" "hostname SINGUARDAR" end >/dev/null
apaga sw3; enciende sw3
S=$(ios sw3 enable 'show running-config')
tiene "sin 'write' el hostname se pierde" "$S" 'hostname Switch'
ios sw3 enable "configure terminal" "hostname SW3GUARDADO" end write >/dev/null
apaga sw3; enciende sw3
tiene "con 'write' se conserva" "$(ios sw3 enable 'show running-config')" 'hostname SW3GUARDADO'
tiene "CDP: sw2 ve a sw3 encendido" "$(ios sw2 enable 'show cdp neighbors')" 'SW3GUARDADO'
apaga sw3
tiene "vecino: enlace abajo con sw3 apagado" "$(enlace ALM1)" '"up": false}$'
S=$(ios sw2 enable 'show cdp neighbors' 2>&1)
case "$S" in
  *SW3GUARDADO*) mal "CDP: sw3 apagado no aparece" ;;
  *"Device ID"*) ok "CDP: sw3 apagado no aparece" ;;
  *) mal "CDP: sw3 apagado no aparece (la consola de sw2 no respondió)" ;;
esac

enciende r3 r4
cable ALM2 r3 eth1 r4 eth1
ios r3 enable "configure terminal" "interface g0/0" "ip address 10.0.34.1 255.255.255.252" "no shutdown" end >/dev/null
ios r4 enable "configure terminal" "interface g0/0" "ip address 10.0.34.2 255.255.255.252" "no shutdown" end >/dev/null
sleep 3
tiene "r3 -> r4 con ping" "$(ios r3 enable 'ping 10.0.34.2')" '!!!'

enciende mls2
cable ALM3 pc9 nic1 mls2 eth1
ios mls2 enable "configure terminal" "vlan 70" exit "interface fa0/1" "switchport mode access" \
  "switchport access vlan 70" "interface vlan 70" "ip address 192.168.70.1 255.255.255.0" "no shutdown" end >/dev/null
dx pc9 sh -c 'ip -4 addr flush dev eth1; ip addr add 192.168.70.9/24 dev eth1'
check "pc9 -> SVI Vlan70 de mls2" espera 30 dx pc9 ping -c 2 -W 1 192.168.70.1

enciende srv2
sin_dnsmasq() { [ "$(dx "$1" sh -c 'pidof dnsmasq >/dev/null && echo si || echo no' 2>/dev/null)" = no ]; }
if S=$(dx srv2 ip -4 -o addr show dev eth1 2>&1) && [ -z "$S" ]; then ok "srv2 sin IP"; else mal "srv2 sin IP"; fi
check "srv2 sin DHCP" sin_dnsmasq srv2
tiene "srv2 con MAC propia" "$(dx srv2 cat /sys/class/net/eth1/address)" '02:00:00:00:30:02'
check "srv2: 'servidor ip' y 'servidor dhcp on'" dx srv2 sh -c 'servidor ip 192.168.80.2/24 && servidor dhcp on'
apaga srv2; enciende srv2
tiene "srv2 conserva la IP guardada" "$(dx srv2 ip -4 -o addr show dev eth1)" '192\.168\.80\.2/24'
check "el DHCP no arranca solo" sin_dnsmasq srv2

# r1 (FRR real) con cable a r3 (de reserva, así no depende de lo que dejen otras secciones):
# FULL, apagar, encender, FULL y ruta aprendida otra vez (10.0.34.0/30, la red r3-r4).
# Sin router-id a propósito: es el caso en que FRR se quedaba sin 'router ospf'.
full_con()  { dx "$1" vtysh -c 'show ip ospf neighbor' 2>/dev/null | grep -Eq "Full/.* $2 "; }
ruta_r3()   { dx r1 ip route show 10.0.34.0/30 2>/dev/null | grep -Eq 'via 10\.99\.0\.2 .*proto ospf'; }
sin_r1()    { local s; s=$(dx r3 vtysh -c 'show ip ospf neighbor' 2>/dev/null) || return 1
              printf '%s' "$s" | grep -q 'Neighbor ID' && ! printf '%s' "$s" | grep -q ' 10\.99\.0\.1 '; }
curl -s -X DELETE "$API/links/O1" >/dev/null       # en la prueba completa, O1 ocupa r1 eth1
cable ALM4 r1 eth1 r3 eth2
ios r3 enable "configure terminal" "interface g0/1" "ip address 10.99.0.2 255.255.255.0" "no shutdown" exit \
  "router ospf 1" "network 10.99.0.0 0.0.0.255 area 0" "network 10.0.34.0 0.0.0.3 area 0" end >/dev/null
ios r1 enable "configure terminal" "no router ospf 1" "interface g0/0" "ip address 10.99.0.1 255.255.255.0" \
  "no shutdown" exit "router ospf 1" "network 10.99.0.0 0.0.0.255 area 0" end write >/dev/null
check "r1-r3: adyacencia FULL antes de apagar" espera 90 full_con r1 '10\.99\.0\.2'
check "r1 aprende 10.0.34.0/30 por OSPF" espera 60 ruta_r3
apaga r1
check "r1 apagado: r3 pierde el vecino" espera 60 sin_r1
enciende r1
tiene "r1 tras encender: la configuración OSPF vuelve" "$(ios r1 enable 'show running-config')" 'network 10\.99\.0\.0 0\.0\.0\.255 area 0'
check "r1 tras encender: adyacencia FULL otra vez" espera 120 full_con r1 '10\.99\.0\.2'
check "r1 tras encender: vuelve la ruta por OSPF" espera 60 ruta_r3
ios r1 enable "configure terminal" "no router ospf 1" "interface g0/0" "no ip address" shutdown end write >/dev/null

for c in ALM1 ALM2 ALM3 ALM4; do curl -s -X DELETE "$API/links/$c" >/dev/null; done
dx pc9 sh -c 'ip -4 addr flush dev eth1'
apaga $RESERVA
for n in $RESERVA; do corre "$n" false || mal "$n debía quedar apagado"; done
fi
exit 0
