#!/bin/bash
# REDES-VR - Servicios S1 en redes-vr SIN Unity (DHCP relay + DNS + Web).
# Requiere bridge_api.py y console_server.py corriendo y el redeploy con srv1.
#   bash lab6/svc-ros.sh             Lab 6 (lab6-ros.sh) + cables de servicios + config RA1 + pruebas
#   bash lab6/svc-ros.sh --sin-config   tras un redeploy (RA1 vuelve de su startup-config)
#   bash lab6/svc-ros.sh --limpiar      borra los cables T* de prueba (antes de probar en Unity)
cd "$(dirname "$0")/.." || exit 1
API=http://127.0.0.1:5000
P=clab-redes-vr
FAIL=0
ok() { if [ "$1" = 0 ]; then echo "  OK    $2"; else echo "  FALLO $2"; FAIL=$((FAIL+1)); fi; }
cable() {
  curl -s -X DELETE "$API/links/$1" >/dev/null
  printf '%s: ' "$1"
  curl -s -X POST "$API/links" -d "{\"cableId\":\"$1\",\"a\":{\"node\":\"$2\",\"iface\":\"$3\"},\"b\":{\"node\":\"$4\",\"iface\":\"$5\"}}" \
    | grep -o '"up": [a-z]*\|"error": "[^"]*"'
}
if [ "$1" = "--limpiar" ]; then
  for c in T1 T2 T3 T4 T24 T21 T10; do printf '%s ' "$c"; curl -s -X DELETE "$API/links/$c" | head -c 80; echo; done
  exit 0
fi
echo "######## Lab 6 (router-on-a-stick) ########"
bash lab6/lab6-ros.sh $1
echo "######## Servicios S1 ########"
echo "== Cables: RA1 g0/1 (P02) -> SW1 Fa0/2 (par 21) y srv1 -> SW1 Fa0/10"
cable T21 ra1 eth2 sw1 eth2
cable T10 srv1 eth1 sw1 eth10
if [ "$1" != "--sin-config" ]; then
  echo "== RA1 (g0/1 + ip helper-address)"; python3 ios_send.py ra1 lab6/ra1-svc.txt | tail -30
fi
sleep 12                 # STP (~8 s) y relay
echo "== srv1";  sudo docker exec $P-srv1 cat /tmp/srv.log | tail -8
echo "== RA1 relay"; sudo docker exec $P-ra1 sh -c 'cat /tmp/relay.pid 2>/dev/null; ps | grep [d]nsmasq; tail -n 3 /tmp/relay.log'
sudo docker exec $P-ra1 ping -c 2 -W 1 192.168.30.10 >/dev/null; ok $? "ra1 -> srv1 192.168.30.10"
echo "== PC01 a DHCP por la API (como IP Configuration > DHCP)"
R=$(curl -s -m 20 -X POST "$API/pcs/1/ipconfig" -d '{"mode":"dhcp"}'); echo "  $R"
echo "$R" | grep -q '"ok": true'; ok $? "POST /pcs/1/ipconfig dhcp"
IP=$(sudo docker exec $P-pc1 sh -c "ip -4 addr show dev eth1 | awk '/inet /{print \$2}'")
case "$IP" in 192.168.10.1[0-9][0-9]/24) r=0 ;; *) r=1 ;; esac; ok $r "pc1 IP del pool VLAN 10: ${IP:-ninguna}"
echo "  resolv.conf: $(sudo docker exec $P-pc1 cat /etc/resolv.conf | tr '\n' ' ')"
for t in 192.168.30.1 192.168.30.10 192.168.20.13; do
  sudo docker exec $P-pc1 ping -c 3 -W 1 $t | grep -o '[0-9]*% packet loss' | sed "s/^/  pc1 -> $t : /"
  sudo docker exec $P-pc1 ping -c 2 -W 1 $t >/dev/null; ok $? "ping pc1 -> $t"
done
echo "== Command Prompt (pc_cmd): ipconfig /all y nslookup"
sudo docker exec $P-pc1 nslookup web.lab 2>&1 | sed 's/^/  /'
sudo docker exec $P-pc1 nslookup web.lab 2>&1 | grep -q 'Address: 192.168.30.10'; ok $? "nslookup web.lab -> 192.168.30.10"
sudo docker exec $P-pc3 nslookup pc1.lab 192.168.30.10 2>&1 | grep -q 'Address: 192.168.10.1'; ok $? "nslookup pc1.lab (registro DHCP) desde pc3"
echo "== Navegador (POST /pcs/1/http)"
R=$(curl -s -m 20 -X POST "$API/pcs/1/http" -d '{"url":"http://web.lab"}')
echo "$R" | head -c 200; echo
echo "$R" | grep -q 'LAB REDES - Servidor Web'; ok $? "pc1 abre http://web.lab"
R=$(curl -s -m 20 -X POST "$API/pcs/1/http" -d '{"url":"http://noexiste.lab"}'); echo "  $R" | head -c 200; echo
echo "$R" | grep -q 'Host Name Unresolved'; ok $? "nombre inexistente -> Host Name Unresolved"
echo "== Inter-VLAN sigue en 0 %"
for t in "3 192.168.10.12" "4 192.168.10.12" "2 192.168.20.14"; do
  set -- $t
  r=$(sudo docker exec "$P-pc$1" ping -c 3 -W 1 "$2" | grep -o '[0-9]*% packet loss'); echo "  pc$1 -> $2 : $r"
  [ "$r" = "0% packet loss" ]; ok $? "pc$1 -> $2 sin perdida"
done
echo "== srv1 concesiones"; sudo docker exec $P-srv1 cat /tmp/dnsmasq.leases
echo "== Resultado servicios: $FAIL fallo(s)"
