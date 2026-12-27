# REDES-VR 1.0.0

Primera versión instalable: no hace falta Unity.

## Qué incluye
- Data center, aula y almacén con cableado en primera persona y 17 laboratorios.
- Juego con teclado y mouse, o con Meta Quest 3S por Meta Quest Link (PCVR). Sin visor entra solo en modo teclado.
- Instalador por usuario y ZIP portátil.
- Preparación del laboratorio en una distribución WSL propia (`REDES-VR`): Ubuntu 24.04, Docker y Containerlab 0.83.0.
- Icono junto al reloj para encender, apagar y diagnosticar, con avisos de Windows.
- Indicador del laboratorio dentro del juego y cierre con `F10` dos veces.
- El puente del laboratorio solo admite conexiones desde el propio equipo y rechaza cambios enviados desde páginas web.

## Instalar, apagar y desinstalar
1. Descarga `REDES-VR-1.0.0-instalador.exe` (o el ZIP portátil, **Extraer todo** y `Instalar.cmd`).
2. Deja marcado **Preparar el laboratorio**: se hace una vez y necesita internet. Si falta WSL, Windows pedirá permiso de administrador y quizá reiniciar.
3. El laboratorio corre en segundo plano. Para apagarlo: clic derecho en el icono junto al reloj → **Apagar laboratorio**.
4. Para quitarlo: menú Inicio → **Desinstalar REDES-VR**.

Para abrir el proyecto en Unity, sigue el apartado [Para desarrolladores](https://github.com/IDraq153/redes-vr#para-desarrolladores).

## Requisitos

Se necesita un PC: no hay APK y el visor solo no basta.

| PC | Teclado y mouse, mínimo | Teclado y mouse, recomendado | Con visor, mínimo | Con visor, recomendado |
|---|---|---|---|---|
| Windows 11 (64 bits) | 21H2 | al día | 21H2 | al día |
| Procesador | i5-8400 / Ryzen 5 3600 | i5-12400 / Ryzen 5 5600 | i5-8400 / Ryzen 5 3600 | i7-10700 / Ryzen 7 5700X |
| RAM | 8 GB | 16 GB | 12 GB | 16 GB |
| Gráfica | GTX 1050 / RX 560 | GTX 1660 / RX 6600 | GTX 1060 6 GB, GTX 1660 / RX 580 8 GB | RTX 2060 / RX 6600 XT o superior |
| DirectX | 11 | 12 | 11 | 12 |
| Disco libre | 12 GB | 20 GB SSD | 15 GB | 25 GB SSD |
| USB (cable) | - | - | USB 3 | USB-C 3.2 |

Siempre: virtualización activada e internet para descargar y preparar el laboratorio.

| Visor | Detalle |
|---|---|
| Modelo | Meta Quest 3S; Quest 3, 2 y Pro deberían funcionar (sin probar) |
| Conexión | cable USB-C 3.2 de 5 Gbps o más, o Air Link con Wi-Fi de 5 GHz |
| Software | visor y app Meta Horizon Link actualizados |

Meta no admite todas las gráficas (tampoco Intel Arc ni, según su lista, las integradas): revisa la [lista oficial](https://www.meta.com/help/quest/140991407990979/). Los mínimos combinan datos oficiales y estimaciones propias sin probar en esos equipos; el [README](https://github.com/IDraq153/redes-vr#requisitos) indica cuál es cuál.

Los archivos no tienen firma digital: Windows SmartScreen puede mostrar un aviso. Comprueba la suma SHA-256.

## Comprobar la descarga
Compara el resultado de este comando con `SHA256SUMS.txt`:
```powershell
Get-FileHash .\REDES-VR-1.0.0-instalador.exe -Algorithm SHA256
```

## Limitaciones conocidas
- La versión instalada no se ha probado con el visor ni en un Windows limpio.
- Rendimiento en el visor sin medir.
- Si otra distribución de WSL o Docker Desktop tiene contenedores en marcha, pueden interferir.
- La CLI cubre un subconjunto de IOS; no es software de Cisco.
