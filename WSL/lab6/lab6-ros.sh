#!/bin/bash
# REDES-VR - Lab 6 router-on-a-stick SIN Unity (hito 6.4). Requiere bridge_api.py y console_server.py.
#   bash lab6/lab6-ros.sh          cables + config IOS + IPs de PCs + pings
#   bash lab6/lab6-ros.sh --sin-config   tras un redeploy: solo cables + IPs + pings
#                                        (la config de RA1 debe volver de su startup-config)
cd "$(dirname "$0")/.." || exit 1
API=http://127.0.0.1:5000
cable() {   # cable ID nodoA ifA nodoB ifB  (borra antes por si quedó en la lista de bridge_api)
  curl -s -X DELETE "$API/links/$1" >/dev/null
  printf '%s: ' "$1"
  curl -s -X POST "$API/links" -d "{\"cableId\":\"$1\",\"a\":{\"node\":\"$2\",\"iface\":\"$3\"},\"b\":{\"node\":\"$4\",\"iface\":\"$5\"}}" \
    | grep -o '"up": [a-z]*\|"error": "[^"]*"'
}
pcip() {    # pcip N IP GATEWAY  (IP en eth1, nunca en nic1; ver pc-mac.sh)
  sudo docker exec "clab-redes-vr-pc$1" sh -c \
    "ip -4 addr flush dev eth1; ip addr add $2/24 dev eth1; ip route replace default via $3 dev eth1"
}
echo "== Cables: PC01..PC04 -> SW2 Fa0/1..Fa0/4, SW2 Fa0/24 -> RA1 g0/0"
for i in 1 2 3 4; do cable "T$i" "pc$i" nic1 sw2 "eth$i"; done
cable T24 sw2 eth24 ra1 eth1
if [ "$1" != "--sin-config" ]; then
  echo "== SW2";  python3 ios_send.py sw2 lab6/sw2-ros.txt | tail -25
  echo "== RA1";  python3 ios_send.py ra1 lab6/ra1-ros.txt | tail -32
fi
echo "== IPs de las PCs"
pcip 1 192.168.10.11 192.168.10.1
pcip 2 192.168.10.12 192.168.10.1
pcip 3 192.168.20.13 192.168.20.1
pcip 4 192.168.20.14 192.168.20.1
sleep 12                 # STP: ~8 s hasta que los puertos reenvian
echo "== Pings"
for t in "1 192.168.10.1" "1 192.168.10.12" "1 192.168.20.13" "1 192.168.20.14" "3 192.168.10.11" "4 192.168.10.12"; do
  set -- $t
  r=$(sudo docker exec "clab-redes-vr-pc$1" ping -c 3 -W 1 "$2" | grep -o '[0-9]*% packet loss')
  echo "pc$1 -> $2 : $r"
done
echo "== RA1: ping / traceroute"
printf 'enable\nping 192.168.20.13\ntraceroute 192.168.10.11\nshow running-config | include encapsulation|ip address 192\n' \
  | python3 ios_send.py ra1 - | tail -30
