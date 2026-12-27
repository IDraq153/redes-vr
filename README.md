# REDES-VR: laboratorio de redes en realidad virtual

Un data center, un aula y un almacén que recorres en realidad virtual para practicar redes. **Conectas un cable con las manos y se crea un enlace real entre contenedores Linux. Si lo sacas, el ping falla.**

![Aula con laptops](docs/img/aula.png)

[Ver el tráiler (30 s)](docs/trailer.mp4)

| | |
|---|---|
| ![Data center: pasillo entre racks](docs/img/datacenter.png) | ![Almacén: tablero de cables y equipos](docs/img/almacen.png) |
| ![Mesa de trabajo y terminal de consola](docs/img/mesa-consola.png) | ![Ping entre redes desde una laptop](docs/img/ping.png) |

## Qué es

Montas y cableas laptops, patch panels, switches y routers, y los configuras desde terminales dentro de la escena con comandos al estilo Cisco IOS. No es software de Cisco ni un emulador completo de IOS, y no reemplaza a Packet Tracer: ofrece el cableado en primera persona y tráfico movido por un kernel Linux de verdad.

| Parte | Qué hay detrás |
|---|---|
| Enlaces, ARP, ping, VLAN, rutas | Linux (veth, bridge, iproute2) |
| STP, EtherChannel | STP y bonding del kernel; una sola instancia STP por switch; PAgP se imita con LACP |
| ACL, NAT, DHCP | nftables y dnsmasq |
| CLI IOS | emulada en Python; solo un subconjunto de comandos y salidas |
| SSH y telnet | simulados: se comprueba la conectividad, sin protocolo real ni cifrado |
| CDP | se calcula a partir de los cables |
| OSPF | FRRouting |
| HSRP | VRRP (keepalived) por debajo, con comandos que imitan HSRP |
| Ambientación del data center (UPS, cámaras, sensores) | estática |

## Arquitectura en 3 capas

```mermaid
flowchart LR
  subgraph U["1. Escena: Unity + XR (Windows)"]
    C["Puertos y cables"] --> B["LabBridge (C# async)"]
    T["Terminales y laptops"]
    N["Pantalla de monitoreo"]
  end
  subgraph W["2. Puente: Python (WSL2)"]
    A["bridge_api.py :5000"]
    K["console_server.py :5001"]
  end
  subgraph L["3. Red: Containerlab + Docker"]
    E["switches, routers, PCs y servidores"]
  end
  B -- REST --> A
  N -- "GET /status" --> A
  T -- TCP --> K
  A -- "veth" --> E
  K -- "docker exec" --> E
```

## Requisitos

| Qué | Versión / detalle |
|---|---|
| Sistema | Windows 11 |
| GPU | apta para PCVR (desarrollado con una RTX 5060 y 16 GB de RAM) |
| Visor | Meta Quest 3S por **Meta Quest Link** (cable o Air Link). Es PCVR: **no hay APK** ni funciona en el visor sin PC. Sin visor puedes usar el Modo PC |
| Unity | **6000.6.9f1** (URP) |
| Linux | WSL2 con Ubuntu (usado: 24.04), con `python3` |
| Contenedores | Docker (usado: 27.5.1) y Containerlab **0.83.0** |
| Disco | el repositorio ocupa unos 230 MB; la carpeta `Library` de Unity, los paquetes y las imágenes Docker suman varios GB |

Paquetes de Unity principales (se descargan solos según [`manifest.json`](REDES-VR/Packages/manifest.json)): XR Interaction Toolkit 3.6.1, XR Hands 1.9.0, OpenXR 1.18.0, Meta OpenXR 2.6.1, AR Foundation 6.6.2, Input System 1.20.1, URP 17.6.0 y UnityWebBrowser 2.2.8 (navegador del proyector). UniTask va incluido.

## Instalación paso a paso

### 1. Clonar
No necesitas Git LFS. En PowerShell:
```powershell
git clone https://github.com/IDraq153/redes-vr.git
```

### 2. WSL2, Docker y Containerlab
En PowerShell como administrador (si aún no tienes Ubuntu):
```powershell
wsl --install -d Ubuntu-24.04
```
Dentro de Ubuntu:
```bash
curl -fsSL https://get.docker.com | sudo sh
bash -c "$(curl -sL https://get.containerlab.dev)" -- -v 0.83.0
```
Revisa los pasos oficiales de [Docker](https://docs.docker.com/engine/install/ubuntu/) y [Containerlab](https://containerlab.dev/install/) si algo cambia.

### 3. Construir y arrancar el laboratorio
En Ubuntu, entra en la carpeta `WSL` del clon (cambia la ruta por la tuya; `C:\` se ve como `/mnt/c/`):
```bash
cd /mnt/c/ruta/a/redes-vr/WSL
sudo bash instalar-dc.sh --redeploy   # solo la primera vez: construye imágenes, corre las pruebas y despliega
sudo bash ~/redes-vr/arrancar.sh      # cada vez que quieras usarlo
```
Deja esa terminal abierta. Para parar: `sudo bash ~/redes-vr/detener.sh` (con `--lab` apaga también los nodos).

### 4. Abrir en Unity
1. En Unity Hub instala **6000.6.9f1** y usa **Add → Add project from disk** con la carpeta `REDES-VR`.
2. La primera apertura tarda: importa los recursos y descarga los paquetes. El navegador UnityWebBrowser y su motor vienen del registro `https://upr.voltstro.dev`, que ya está declarado en `manifest.json`; acepta el registro si Unity lo pregunta.
3. Abre `Assets/Scenes/DataCenter.unity`.

#### Para desarrolladores: muestra de manos
La muestra **HandVisualizer** de XR Hands no está en el repositorio porque su licencia no permite publicar el código fuente. Al abrir el proyecto, el Editor la importa solo desde el paquete (una vez por sesión) y lo avisa en la consola. Si no aparece, usa **REDES-VR → Importar muestra de manos**. Si después de importarla las manos siguen vacías, vuelve a abrir la escena sin guardar.

### 5. Elegir cómo jugar (con Play apagado)

**Con teclado y mouse:** menú **REDES-VR → Modo PC → ON**.

**Con Meta Quest 3S:**
1. Instala la app de PC de Meta Quest Link y conecta el visor.
2. En sus ajustes generales, déjala como runtime OpenXR activo.
3. En Unity: **REDES-VR → Modo PC → OFF** y **REDES-VR → Simulador XR → OFF**. El simulador viene activado y, si no lo apagas, toma el control de la cámara aunque tengas el visor puesto.
4. Activa Link dentro del visor.

### 6. Play
Pulsa **Play**.

## Prueba en 5 minutos

Con el laboratorio recién instalado (todo en VLAN 1):

1. En el aula, conecta el cable `Aula_PC01` entre el puerto `P01` de la laptop PC01 y su toma `TOMA/PC01`; repite con `Aula_PC02` en PC02.
2. En el rack del aula, conecta `Aula_RK01` entre `PP/PP01` y `SW2/P01`, y `Aula_RK02` entre `PP/PP02` y `SW2/P02`.
3. En cada laptop abre **IP Configuration** (Static): PC01 `192.168.10.11` y PC02 `192.168.10.12`, máscara `255.255.255.0`.
4. Espera unos segundos (STP) y en PC01 abre **Command Prompt**: `ping 192.168.10.12`. Debe responder.
5. Saca uno de los cables y repite el ping: `Request timed out.`

## Controles

### Visor (controles por defecto de XR Interaction Toolkit)
| Acción | Cómo |
|---|---|
| Moverte | joystick izquierdo |
| Girar y teletransportarte | joystick derecho |
| Agarrar y conectar cables, mover equipos | botón de agarre (grip) |
| Pulsar botones y menús | apunta y usa el gatillo, o toca con la mano |

Para un giro más cómodo: **REDES-VR → Locomoción → Confort** (con Play apagado).

### Teclado y mouse (Modo PC)
| Acción | Tecla |
|---|---|
| Moverte / mirar | `W A S D` / mouse |
| Correr / agacharte | `Shift` / `C` o `Ctrl` |
| Agarrar, soltar, enchufar, sacar, usar | clic izquierdo |
| Soltar lo que llevas | `G` |
| Zoom | clic derecho mantenido + rueda |
| Acercar o alejar lo que llevas / girarlo | rueda / `R` + mouse o rueda |
| Cambiar de extremo de un cable del tablero | `X` |
| Salir de una terminal | `Esc` o `F2` (`Shift+Esc` envía ESC al equipo) |
| Alternar PC y consola en la laptop | `F3` |
| Sensibilidad del mouse | `F5` / `F6` |
| Reiniciar todo | `F9` dos veces |
| Ayuda en pantalla / liberar el cursor | `F1` / `Esc` |

En una terminal: `?` muestra ayuda y `Ctrl+Shift+6` aborta `ping` o `traceroute`.

## Qué puedes hacer

**Data center:** recorrer el pasillo entre racks, cablear switch, routers, servidor y patch panel, configurar equipos desde la terminal de consola, ver enlaces y tráfico en la pantalla de monitoreo.

**Aula:** usar las laptops (IP Configuration, Command Prompt y navegador de texto), cablear hasta el rack con SW2, MLS1 y RA1, configurar por cable de consola, escribir en la pizarra, mover sillas y encender el proyector (abre YouTube, necesita internet).

**Almacén:** tomar equipos de reserva, montarlos en un rack eligiendo la U, conectarles corriente desde la PDU, encenderlos y cablearlos con los cables del tablero.

## Los 17 laboratorios

Guía completa: [docs/guias-laboratorio.md](docs/guias-laboratorio.md).

1. Cableado estructurado y enlace
2. Direccionamiento IPv4 y ping
3. Consola y CLI IOS
4. VLAN de acceso
5. Troncal 802.1Q
6. Router-on-a-stick
7. Command Prompt
8. Inter-VLAN con switch capa 3
9. STP con un lazo
10. EtherChannel (LACP)
11. ACL
12. NAT/PAT
13. DHCP en router y relay
14. SSH, syslog, NTP y CDP
15. OSPF en triángulo
16. HSRP
17. Avería en el data center

## Reiniciar todo

Pulsa el botón rojo **REINICIAR TODO** (data center o aula), o `F9` dos veces. Borra configuraciones, IP y cables, y deja la escena como al arrancar. Para recrear los contenedores desde cero: `sudo bash instalar-dc.sh --redeploy`.

## Problemas comunes

| Síntoma | Solución |
|---|---|
| `Backend no disponible` o los cables no crean enlace | `sudo bash ~/redes-vr/arrancar.sh` y deja la terminal de Ubuntu abierta |
| La cámara vuela o no se ven las manos con el visor | Play apagado → **REDES-VR → Simulador XR → OFF** y **Modo PC → OFF** |
| El visor queda en negro | comprueba que Link esté activo y sea el runtime OpenXR antes de pulsar Play |
| Errores de paquetes al abrir | revisa tu conexión y el registro `upr.voltstro.dev`; cierra y vuelve a abrir Unity |
| LED apagado | falta un tramo del cableado |
| LED ámbar unos segundos | es STP: espera |
| Sin consola | revisa el cable celeste en `CON` y pulsa `F3` |
| `falta la imagen redes-vr/...` | `sudo bash instalar-dc.sh` desde la carpeta `WSL` |
| `docker no responde` | `sudo service docker start` |
| Funciones de red que no responden en WSL | `sudo python3 ~/redes-vr/kernel_check.py` (módulos del kernel) |
| Una configuración reaparece | estaba guardada: `write erase` y `reload` |
| Diagnóstico general | `sudo bash probar-dc.sh` (recrea el laboratorio de fábrica) |

## Limitaciones

- El rendimiento en el visor no se ha medido: no se garantizan 72/90 FPS.
- No todos los laboratorios se han comprobado de principio a fin en Unity y en el visor.
- La CLI cubre un subconjunto de IOS.
- Solo Windows con WSL2.

## Aviso

Proyecto educativo independiente. No está afiliado ni respaldado por Cisco Systems ni por Meta. Cisco, IOS, Catalyst, Packet Tracer y CCNA son marcas de Cisco; Meta y Quest, de Meta.

## Autor

draq ([@IDraq153](https://github.com/IDraq153))

## Licencia

El código y los modelos propios se publican bajo la licencia [MIT](LICENSE). Los componentes de terceros (muestras y recursos de Unity, fuentes, texturas, UniTask) conservan su propia licencia: ver [THIRD_PARTY.md](THIRD_PARTY.md).
