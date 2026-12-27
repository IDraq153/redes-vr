# Imagen del switch capa 3 de REDES-VR: bridge con VLAN (iproute2), port security
# (nftables), relay DHCP (dnsmasq), OSPF (FRR), HSRP (keepalived = VRRP + arping).
#   sudo docker build -t redes-vr/mls:2 mls-lab
FROM alpine:3.20
RUN apk add --no-cache iproute2 nftables dnsmasq socat frr keepalived iputils-arping \
 && mkdir -p /etc/frr && touch /etc/frr/vtysh.conf
CMD ["tail", "-f", "/dev/null"]
