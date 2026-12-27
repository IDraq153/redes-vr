#!/bin/sh
# REDES-VR - comando 'servidor' de srv2.
CONF=/etc/redesvr/red
DNSCONF=/tmp/servidor-dnsmasq.conf

ayuda() {
  cat <<'AYUDA'
uso: servidor ip 192.168.30.20/24 [GATEWAY]   pone la IP y la guarda (sobrevive a apagar)
     servidor ip quitar                       quita la IP
     servidor web on|off                      página web (puerto 80)
     servidor dns on|off                      DNS (web.lab y srv2.lab = este servidor)
     servidor dhcp on|off                     reparte .100-.199 de su red /24
     servidor estado
Los servicios se apagan con el equipo: hay que volver a activarlos.
AYUDA
}
ip_actual() { ip -4 -o addr show dev eth1 2>/dev/null | awk '{print $4; exit}'; }
es_ip() { echo "$1" | grep -Eq '^((25[0-5]|2[0-4][0-9]|1?[0-9]?[0-9])\.){3}(25[0-5]|2[0-4][0-9]|1?[0-9]?[0-9])$'; }
vivo() { [ -s "/tmp/$1.pid" ] && kill -0 "$(cat "/tmp/$1.pid")" 2>/dev/null; }
parar() { vivo "$1" && kill "$(cat "/tmp/$1.pid")" 2>/dev/null; rm -f "/tmp/$1.pid"; }
activo() { [ -e "/tmp/servidor.$1" ]; }

dnsmasq_reiniciar() {   # un solo dnsmasq para DNS y DHCP
  parar dnsmasq
  activo dns || activo dhcp || return 0
  ipp=$(ip_actual); ip=${ipp%/*}
  [ -n "$ipp" ] || { echo "primero ponle IP: servidor ip A.B.C.D/24"; return 1; }
  {
    echo "interface=eth1"
    echo "bind-interfaces"
    echo "no-resolv"
    echo "dhcp-leasefile=/tmp/dnsmasq.leases"
    if activo dns; then echo "address=/web.lab/$ip"; echo "address=/srv2.lab/$ip"; else echo "port=0"; fi
    if activo dhcp; then
      red=${ip%.*}
      echo "dhcp-range=$red.100,$red.199,255.255.255.0,12h"
      gw=$(awk '{print $2}' "$CONF" 2>/dev/null)
      [ -z "$gw" ] || echo "dhcp-option=option:router,$gw"
      activo dns && echo "dhcp-option=option:dns-server,$ip"
    fi
  } > "$DNSCONF"
  sleep 0.2
  dnsmasq -k --user=root -C "$DNSCONF" </dev/null >>/tmp/dnsmasq.out 2>&1 &
  echo $! > /tmp/dnsmasq.pid
  sleep 0.5
  vivo dnsmasq || { echo "dnsmasq no arrancó:"; tail -n 3 /tmp/dnsmasq.out; return 1; }
}

case "$1" in
  ip)
    if [ "$2" = quitar ]; then
      ip -4 addr flush dev eth1; rm -f "$CONF" /tmp/servidor.dns /tmp/servidor.dhcp; parar dnsmasq
      echo "IP quitada"; exit 0
    fi
    dir=${2%/*}; pre=${2#*/}
    case "$2" in */*) ;; *) ayuda; exit 1 ;; esac
    es_ip "$dir" && echo "$pre" | grep -Eq '^([89]|[12][0-9]|30)$' || { echo "IP no válida: $2"; exit 1; }
    [ -z "$3" ] || es_ip "$3" || { echo "gateway no válido: $3"; exit 1; }
    ip -4 addr flush dev eth1
    ip addr add "$2" dev eth1 || exit 1
    [ -z "$3" ] || ip route replace default via "$3" dev eth1 || echo "aviso: el gateway no está en esa red"
    mkdir -p /etc/redesvr && echo "$2 $3" > "$CONF"
    dnsmasq_reiniciar
    echo "eth1 = $2 ${3:+gateway $3}" ;;
  web)
    case "$2" in
      on) vivo httpd && { echo "la web ya está activa"; exit 0; }
          busybox-extras httpd -f -p 80 -h /srv/www </dev/null >>/tmp/httpd.out 2>&1 &
          echo $! > /tmp/httpd.pid; sleep 0.3
          vivo httpd && echo "web activa" || { echo "no arrancó"; exit 1; } ;;
      off) parar httpd; echo "web parada" ;;
      *) ayuda; exit 1 ;;
    esac ;;
  dns|dhcp)
    case "$2" in
      on) [ -n "$(ip_actual)" ] || { echo "primero ponle IP: servidor ip A.B.C.D/24"; exit 1; }
          if [ "$1" = dhcp ]; then case "$(ip_actual)" in */24) ;; *) echo "el DHCP necesita una máscara /24"; exit 1 ;; esac; fi
          : > "/tmp/servidor.$1"
          dnsmasq_reiniciar || { rm -f "/tmp/servidor.$1"; exit 1; }
          echo "$1 activo" ;;
      off) rm -f "/tmp/servidor.$1"; dnsmasq_reiniciar; echo "$1 parado" ;;
      *) ayuda; exit 1 ;;
    esac ;;
  estado)
    echo "IP: $(ip_actual || true)"
    vivo httpd && echo "web: on" || echo "web: off"
    activo dns && vivo dnsmasq && echo "dns: on" || echo "dns: off"
    activo dhcp && vivo dnsmasq && echo "dhcp: on" || echo "dhcp: off" ;;
  *) ayuda ;;
esac
