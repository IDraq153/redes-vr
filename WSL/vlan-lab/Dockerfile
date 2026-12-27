# REDES-VR - Imagen ligera de switch (Fase 6.1)
# alpine:3.20 + iproute2 (comando "bridge" con soporte de VLAN; el "ip" de
# BusyBox no sabe crear bridges con vlan_filtering).
# Construir:  docker build -t redes-vr/switch:1 ~/vlan-lab
FROM alpine:3.20
RUN apk add --no-cache iproute2 socat
CMD ["tail", "-f", "/dev/null"]
