#!/bin/bash
# REDES-VR - docker + laboratorio (si falta) + bridge_api.py y console_server.py en segundo plano.
#   sudo bash arrancar.sh      logs en ~/redes-vr/logs/
if [ -f "$0" ] && grep -q $'\r' "$0"; then exec bash <(tr -d '\r' < "$0") "$@"; fi #
[ "$(id -u)" = 0 ] || [ -n "${REDESVR_TEST:-}" ] || { echo "ejecuta con sudo: sudo bash arrancar.sh" >&2; exit 1; }
CASA=$(getent passwd "${SUDO_USER:-$(id -un)}" | cut -d: -f6)
DEST=${REDESVR_DEST:-$CASA/redes-vr}
TOPO=$DEST/redes-vr.clab.yml
[ -f "$TOPO" ] || { echo "no existe $TOPO: ejecuta antes instalar-dc.sh" >&2; exit 1; }
mkdir -p "$DEST/logs" "$DEST/ios_state"

docker info >/dev/null 2>&1 || service docker start
for i in $(seq 1 30); do docker info >/dev/null 2>&1 && break; sleep 1; done
docker info >/dev/null 2>&1 || { echo "docker no responde" >&2; exit 1; }
for m in bonding 8021q dummy macvlan; do modprobe "$m" 2>/dev/null; done
(cd "$DEST" && python3 -B kernel_check.py) || echo "AVISO: revisa las funciones que faltan (arriba)"

# imágenes propias de la topología (redes-vr/mls:1, router:2, ...)
for img in $(grep -oE 'image: redes-vr/[A-Za-z0-9._-]+:[A-Za-z0-9._-]+' "$TOPO" | awk '{print $2}' | sort -u); do
  docker image inspect "$img" >/dev/null 2>&1 || { echo "falta la imagen $img: sudo bash instalar-dc.sh" >&2; exit 1; }
done

# Se despliega solo si FALTA un nodo: un equipo apagado a propósito (energia.py) no cuenta.
FALTAN=$(cd "$DEST" && python3 -B energia.py faltan) || { echo "no pude consultar los nodos" >&2; exit 1; }
if [ -n "$FALTAN" ]; then
  echo "Laboratorio: faltan nodos ($FALTAN); desplegando..."
  (cd "$DEST" && python3 -B energia.py huerfanos)
  (cd "$DEST" && containerlab deploy -t "$TOPO" --reconfigure) || { echo "falló el deploy" >&2; exit 1; }
else
  echo "Laboratorio: nodos presentes"
fi
# tras un deploy arrancan todos: se apagan los de reserva y los que estaban apagados
(cd "$DEST" && python3 -B energia.py aplicar) || echo "AVISO: no pude aplicar el encendido/apagado"

for s in bridge_api console_server; do
  if pgrep -f "python3.*$s\.py" >/dev/null 2>&1; then echo "$s ya está corriendo"; continue; fi
  [ -f "$DEST/logs/$s.log" ] && mv -f "$DEST/logs/$s.log" "$DEST/logs/$s.log.1"
  (cd "$DEST" && { PYTHONUNBUFFERED=1 setsid nohup python3 -B "$DEST/$s.py" >"$DEST/logs/$s.log" 2>&1 </dev/null &
   echo $! > "$DEST/logs/$s.pid"; })
  sleep 1
  if kill -0 "$(cat "$DEST/logs/$s.pid")" 2>/dev/null; then echo "$s iniciado (log: $DEST/logs/$s.log)"
  else echo "FALLO: $s no arrancó:"; tail -n 15 "$DEST/logs/$s.log"; exit 1; fi
done
echo "Listo. Unity: Play. Para parar: sudo bash $DEST/detener.sh"
echo "(deja abierta una terminal de Ubuntu: si cierras todas, WSL puede apagarse)"
