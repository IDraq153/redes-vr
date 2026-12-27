#!/bin/bash
# REDES-VR - instala esta carpeta (Windows, /mnt/...) en ~/redes-vr de Ubuntu/WSL.
#   sudo bash instalar-dc.sh               construye imágenes, prueba y copia (no toca los nodos)
#   sudo bash instalar-dc.sh --redeploy    además recrea el laboratorio redes-vr
#   sudo bash instalar-dc.sh --restaurar [--redeploy]   vuelve al último respaldo
if [ -f "$0" ] && grep -q $'\r' "$0"; then export REDESVR_SRC="$(cd "$(dirname "$0")" && pwd)"; exec bash <(tr -d '\r' < "$0") "$@"; fi #
set -u -o pipefail
SRC=${REDESVR_SRC:-$(cd "$(dirname "$0")" && pwd)}

morir() { echo "ERROR: $*" >&2; exit 1; }
REDEPLOY=0; RESTAURAR=0
for a in "$@"; do
  case "$a" in
    --redeploy) REDEPLOY=1 ;;
    --restaurar) RESTAURAR=1 ;;
    *) morir "opción desconocida: $a (--redeploy, --restaurar)" ;;
  esac
done
[ "$(id -u)" = 0 ] || [ -n "${REDESVR_TEST:-}" ] || morir "ejecuta con sudo: sudo bash $SRC/instalar-dc.sh"
USUARIO=${SUDO_USER:-$(id -un)}
CASA=$(getent passwd "$USUARIO" | cut -d: -f6)
[ -n "$CASA" ] || morir "no encuentro el home de $USUARIO"
DEST=${REDESVR_DEST:-$CASA/redes-vr}
RESPALDOS=${REDESVR_BACKUPS:-$CASA/redes-vr-respaldos}
export REDESVR_DEST=$DEST
FRR=quay.io/frrouting/frr:containerlab-10.7.1

sin_cr() {   # quita CR de los archivos de texto bajo $1
  find "${1:?}" -type f \( -name '*.sh' -o -name '*.py' -o -name '*.yml' -o -name '*.txt' -o -name '*.ios' \
    -o -name '*.json' -o -name '*.conf' -o -name '*.html' -o -name '*.md' -o -name 'Dockerfile*' \) \
    -exec sed -i 's/\r$//' {} +
}
poner() {    # poner ORIGEN DESTINO: archivo nuevo + mv (lo montado en un nodo vivo no cambia)
  mkdir -p "$(dirname "$2")" && cp "$1" "$2.nuevo" && mv -f "$2.nuevo" "$2"
}
parar_servicios() { REDESVR_DEST=$DEST bash <(tr -d '\r' < "$SRC/detener.sh"); }
quitar_huerfanos() {   # $1 = topología: borra los contenedores de redes-vr que no declare
  local declarados c
  [ -f "$1" ] || return 0
  declarados=" $(tr -d '\r' < "$1" | sed -n '/^  nodes:/,/^  links:/p' \
    | grep -E '^    [a-z0-9]+:( *\{.*\})? *$' | sed 's/^ *//; s/:.*//' | tr '\n' ' ') "
  [ -n "${declarados// /}" ] || return 0          # topología ilegible: no se borra nada
  for c in $(docker ps -a --filter label=containerlab=redes-vr --format '{{.Names}}'); do
    case "$declarados" in
      *" ${c#clab-redes-vr-} "*) ;;
      *) docker rm -f "$c" >/dev/null && echo "  $c: fuera de la topología, borrado" ;;
    esac
  done
}
redesplegar() {
  cat <<AVISO

== REDEPLOY: se recrean los nodos de redes-vr
   Se PIERDE: IPs puestas en las PCs (IP Configuration), cables conectados, logs de los nodos
   y la config de switches/routers que no guardaste con 'write' (los routers arrancan con la
   startup-config). Se CONSERVA: ~/redes-vr/ios_state y los respaldos.
AVISO
  parar_servicios
  quitar_huerfanos "$DEST/redes-vr.clab.yml"
  (cd "$DEST" && containerlab deploy -t "$DEST/redes-vr.clab.yml" --reconfigure) || morir "falló el deploy"
  if [ -f "$DEST/energia.py" ]; then   # (un respaldo viejo restaurado no la tiene)
    (cd "$DEST" && python3 -B energia.py aplicar) || echo "  aviso: no se pudieron apagar los de reserva"
  fi
  echo "Listo. Ahora: sudo bash $DEST/arrancar.sh"
}

if [ "$RESTAURAR" = 1 ]; then
  ULTIMO=$(ls -1d "$RESPALDOS"/redes-vr-* 2>/dev/null | sort | tail -n 1)
  [ -n "$ULTIMO" ] && [ -d "$ULTIMO/archivos" ] || morir "no hay respaldos en $RESPALDOS"
  echo "== Restaurando $ULTIMO (ios_state y bridge_links.json se quedan como están)"
  docker info >/dev/null 2>&1 || service docker start >/dev/null 2>&1
  for i in $(seq 1 30); do docker info >/dev/null 2>&1 && break; sleep 1; done
  docker info >/dev/null 2>&1 || morir "docker no responde; no se ha restaurado nada"
  parar_servicios
  # 'deploy --reconfigure' solo destruye los nodos de la topología que se le pasa: hay que
  # destruir con la INSTALADA antes de poner la vieja, o quedarían contenedores huérfanos.
  if [ "$REDEPLOY" = 1 ] && [ -f "$DEST/redes-vr.clab.yml" ]; then
    (cd "$DEST" && containerlab destroy -t "$DEST/redes-vr.clab.yml") \
      || morir "no pude destruir el laboratorio actual; no se ha restaurado nada"
  fi
  quitar_huerfanos "$ULTIMO/archivos/redes-vr.clab.yml"   # sin --redeploy: solo los que sobran
  while IFS= read -r -d '' f; do
    f=${f#./}
    case "$f" in ios_state/*|bridge_links.json|power_state.json*|logs/*|_resultados/*) continue ;; esac
    poner "$ULTIMO/archivos/$f" "$DEST/$f" || morir "no pude restaurar $f"
  done < <(cd "$ULTIMO/archivos" && find . -type f -print0)
  while IFS= read -r f; do          # lo que la instalación añadió (nunca ios_state ni rutas raras)
    case "$f" in ''|/*|*..*|ios_state/*) continue ;; esac
    rm -f -- "${DEST:?}/${f:?}"
  done < "$ULTIMO/NUEVOS.txt"
  chown -R "$USUARIO" "$DEST" 2>/dev/null || true
  echo "Archivos restaurados."
  if [ "$REDEPLOY" = 1 ]; then redesplegar; else
    echo "Los nodos vivos no cambian hasta un redeploy: añade --redeploy."; fi
  exit 0
fi

echo "== 1. Comprobaciones"
command -v docker >/dev/null || morir "falta docker"
command -v containerlab >/dev/null || morir "falta containerlab"
command -v python3 >/dev/null || morir "falta python3"
docker info >/dev/null 2>&1 || service docker start >/dev/null 2>&1
for i in $(seq 1 30); do docker info >/dev/null 2>&1 && break; sleep 1; done
docker info >/dev/null 2>&1 || morir "docker no responde"
LIBRE=$(df -Pk "$CASA" | awk 'NR==2{print $4}')
[ "$LIBRE" -ge 2000000 ] || morir "poco espacio libre en $CASA ($((LIBRE / 1024)) MB; hacen falta 2 GB)"
for m in bonding 8021q dummy macvlan; do modprobe "$m" 2>/dev/null || echo "  aviso: no se pudo cargar el módulo $m"; done

echo "== 2. Copia de trabajo (sin CR)"
STAGE=$(mktemp -d) || morir "mktemp"
trap 'rm -rf -- "${STAGE:?}"' EXIT
(cd "$SRC" && tar -cf - --exclude=__pycache__ --exclude=_fase7a --exclude=_resultados --exclude=_respaldo \
   --exclude=ios_state --exclude=logs --exclude='clab-*' --exclude=bridge_links.json --exclude='power_state.json*' --exclude='*.log' \
   --exclude='*.zip' .) | tar -xf - -C "$STAGE" || morir "no pude copiar $SRC"
sin_cr "$STAGE"
[ -f "$STAGE/redes-vr.clab.yml" ] || morir "$SRC no parece la carpeta WSL del proyecto"

echo "== 3. Imágenes (si una falla no se toca nada)"
construir() {   # construir etiqueta args...
  local tag=$1; shift
  echo "  $tag"
  (cd "$STAGE" && docker build -q -t "$tag" "$@") >/dev/null || morir "no se pudo construir $tag; no se ha cambiado $DEST"
}
construir redes-vr/switch:1 vlan-lab
construir redes-vr/server:1 servicios/server
construir redes-vr/mls:2 mls-lab
construir redes-vr/router:3 -f servicios/router/Dockerfile.v2 servicios/router
construir redes-vr/frr-router:2 -f servicios/router/Dockerfile.v2 --build-arg BASE=$FRR servicios/router

echo "== 4. Pruebas unitarias"
for d in ios_common ios_sim ios_router pc_cmd tests_console; do
  t=$d/tests; [ "$d" = tests_console ] && t=$d
  if ! (cd "$STAGE" && CONSOLE_TEST=1 PYTHONDONTWRITEBYTECODE=1 timeout 300 python3 -m unittest discover -s "$t" -t .) \
       >"$STAGE/.pruebas" 2>&1; then
    tail -n 30 "$STAGE/.pruebas"; morir "fallan las pruebas de $d; no se ha cambiado $DEST"
  fi
  echo "  $d: $(grep '^Ran' "$STAGE/.pruebas")"
done
rm -f -- "${STAGE:?}/.pruebas"

echo "== 5. Comparar, respaldar y copiar"
CAMBIOS=(); NUEVOS=()
while IFS= read -r -d '' f; do
  f=${f#./}
  if [ ! -e "$DEST/$f" ]; then CAMBIOS+=("$f"); NUEVOS+=("$f")
  elif ! cmp -s "$STAGE/$f" "$DEST/$f"; then CAMBIOS+=("$f"); fi
done < <(cd "$STAGE" && find . -type f -print0)
echo "  ${#CAMBIOS[@]} archivos distintos (${#NUEVOS[@]} nuevos)"
if [ "${#CAMBIOS[@]}" -gt 0 ]; then
  if [ -d "$DEST" ]; then
    R=$RESPALDOS/redes-vr-$(date +%Y%m%d-%H%M%S)
    [ ! -e "$R" ] || R=$R-$$
    mkdir -p "$R/archivos" || morir "no pude crear $R"
    (cd "$DEST" && tar -cf - --exclude=__pycache__ --exclude='clab-*' .) | tar -xf - -C "$R/archivos" \
      || morir "falló el respaldo; no se ha cambiado $DEST"
    printf '%s\n' "${NUEVOS[@]:-}" > "$R/NUEVOS.txt"
    chown -R "$USUARIO" "$RESPALDOS" 2>/dev/null || true
    echo "  respaldo: $R"
  fi
  for f in "${CAMBIOS[@]}"; do echo "    $f"; poner "$STAGE/$f" "$DEST/$f" || morir "no pude copiar $f"; done
fi
mkdir -p "$DEST/ios_state" "$DEST/logs"
find "${DEST:?}" -maxdepth 3 -name '*.sh' -exec chmod +x {} +
chown -R "$USUARIO" "$DEST" 2>/dev/null || true

if [ "$REDEPLOY" = 1 ]; then redesplegar; else
  cat <<FIN

Instalado en $DEST. Los nodos que ya corrían siguen con las imágenes y guiones viejos.
Para aplicarlo (recrea el laboratorio): sudo bash $SRC/instalar-dc.sh --redeploy
FIN
fi
