# REDES-VR - Imagen ligera de servidor (Fase de Servicios, S1)
#   docker build -t redes-vr/server:1 server/
# Contenido: alpine:3.20 + dnsmasq 2.90 (DHCP + DNS + TFTP opcional)
#            + busybox-extras 1.36.1 (httpd; tambien trae tftp/telnetd/ftpd para fases futuras).
# NTP (fase 2) = busybox ntpd -l, que YA esta en la busybox base de Alpine (0 MB extra).
# Peso extra estimado: ~1 MB sobre alpine:3.20 (A VERIFICAR con `docker images`).
FROM alpine:3.20

RUN apk add --no-cache dnsmasq busybox-extras socat \
 && mkdir -p /srv/www /srv/tftp

# Valores por defecto horneados en la imagen. La topología puede montar otros
# encima con binds (ro) para poder editarlos sin reconstruir la imagen.
COPY dnsmasq-lab.conf /etc/dnsmasq-lab.conf
COPY www/ /srv/www/
COPY srv-start.sh /srv-start.sh

CMD ["sh", "/srv-start.sh"]
