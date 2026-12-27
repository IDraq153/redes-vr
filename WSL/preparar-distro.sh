#!/bin/bash
# REDES-VR - instala Docker y Containerlab en la distribución propia "REDES-VR". Se puede repetir.
# Fuentes: download.docker.com (repositorio apt oficial) y github.com/srl-labs/containerlab.
if [ -f "$0" ] && grep -q $'\r' "$0"; then exec bash <(tr -d '\r' < "$0") "$@"; fi #
set -euo pipefail
[ "$(id -u)" = 0 ] || { echo "ejecuta como root" >&2; exit 1; }
[ -f /etc/redes-vr ] || { echo "esta no es la distribución de REDES-VR: no se toca" >&2; exit 1; }
export DEBIAN_FRONTEND=noninteractive
# la distribución propia no necesita lanzar programas de Windows (surte efecto al reiniciarla)
grep -q '^\[interop\]' /etc/wsl.conf 2>/dev/null || printf '\n[interop]\nenabled=false\nappendWindowsPath=false\n' >> /etc/wsl.conf
CLAB=0.83.0
CLAB_SHA=679bce04e29f9f96784b6415d04675bb57ab52ffac3a63277f6157ee3635b998   # checksums.txt de la versión, amd64.deb

echo "== paquetes base"
apt-get -o DPkg::Lock::Timeout=600 update -q
apt-get -o DPkg::Lock::Timeout=600 install -y -q ca-certificates curl python3 iproute2 nftables kmod procps

if ! command -v docker >/dev/null; then
  echo "== Docker (repositorio oficial)"
  install -m 0755 -d /etc/apt/keyrings
  curl -fsSL https://download.docker.com/linux/ubuntu/gpg -o /etc/apt/keyrings/docker.asc
  chmod a+r /etc/apt/keyrings/docker.asc
  . /etc/os-release
  echo "deb [arch=$(dpkg --print-architecture) signed-by=/etc/apt/keyrings/docker.asc] https://download.docker.com/linux/ubuntu $VERSION_CODENAME stable" \
    > /etc/apt/sources.list.d/docker.list
  apt-get -o DPkg::Lock::Timeout=600 update -q
  apt-get -o DPkg::Lock::Timeout=600 install -y -q docker-ce docker-ce-cli containerd.io
fi

if [ "$(containerlab version 2>/dev/null | awk '/version:/{print $2}')" != "$CLAB" ]; then
  echo "== Containerlab $CLAB"
  tmp=$(mktemp -d)
  curl -fsSL -o "$tmp/clab.deb" "https://github.com/srl-labs/containerlab/releases/download/v$CLAB/containerlab_${CLAB}_linux_amd64.deb"
  echo "$CLAB_SHA  $tmp/clab.deb" | sha256sum -c -
  apt-get -o DPkg::Lock::Timeout=600 install -y -q "$tmp/clab.deb"
  rm -rf -- "${tmp:?}"
fi

service docker start >/dev/null 2>&1 || true
for i in $(seq 1 60); do docker info >/dev/null 2>&1 && break; sleep 1; done
docker info >/dev/null 2>&1 || { echo "docker no responde" >&2; exit 1; }
echo "Docker y Containerlab listos"
