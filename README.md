# REDES-VR: laboratorio de redes en realidad virtual

Un data center, un aula y un almacén que recorres en realidad virtual para practicar redes. **Conectas un cable con las manos y se crea un enlace real entre contenedores Linux. Si lo sacas, el ping falla.**

![Aula con laptops](docs/img/aula.png)

[Ver el tráiler (30 s)](docs/trailer.mp4)

| | |
|---|---|
| ![Data center: pasillo entre racks](docs/img/datacenter.png) | ![Almacén: tablero de cables y equipos](docs/img/almacen.png) |
| ![Mesa de trabajo y terminal de consola](docs/img/mesa-consola.png) | ![Ping entre redes desde una laptop](docs/img/ping.png) |

## Elige tu entrada

| [**Jugar (instalador)**](https://github.com/IDraq153/redes-vr/releases/latest) | [**Desarrolladores (abrir en Unity)**](#para-desarrolladores) |
|:--:|:--:|
| Descargas, instalas y juegas. Sin Unity. | Clonas el proyecto y lo abres en Unity. |

## Requisitos

El visor solo no basta: REDES-VR se ejecuta en un PC con Windows. **No hay APK** y no se instala en el Quest.

### 1. PC en modo teclado y mouse (sin visor)

| Qué | Mínimo | Recomendado |
|---|---|---|
| Sistema | Windows 11 Home o Pro de 64 bits, 21H2 (compilación 22000) | Windows 11 Home o Pro al día desde Windows Update |
| Procesador | Intel Core i5-8400 o AMD Ryzen 5 3600 | Intel Core i5-12400 o AMD Ryzen 5 5600 |
| RAM | 8 GB | 16 GB |
| Gráfica | GeForce GTX 1050 (2 GB) o Radeon RX 560 (4 GB) | GeForce GTX 1660 (6 GB) o Radeon RX 6600 (8 GB) |
| DirectX | 11 | 12 |
| Disco libre | 12 GB | 20 GB en SSD |
| Virtualización | Intel VT-x o AMD-V / SVM activada en el BIOS/UEFI | igual |
| Internet | para descargar, preparar el laboratorio y actualizar | conexión de banda ancha (25 Mbps o más) |

El disco cuenta la app, el laboratorio (Ubuntu y las imágenes de Docker) y margen para actualizaciones.

### 2. PC con visor (PCVR por Meta Horizon Link, antes Meta Quest Link)

| Qué | Mínimo | Recomendado |
|---|---|---|
| Sistema | Windows 11 Home o Pro de 64 bits, 21H2 (compilación 22000) | Windows 11 Home o Pro al día |
| Procesador | Intel Core i5-8400 o AMD Ryzen 5 3600 | Intel Core i7-10700 o AMD Ryzen 7 5700X |
| RAM | 12 GB | 16 GB |
| Gráfica NVIDIA | GTX 1060 de sobremesa 6 GB o GTX 1660 | RTX 2060 (6 GB) o superior |
| Gráfica AMD | Radeon RX 580 (8 GB) | Radeon RX 6600 XT (8 GB) o superior |
| DirectX | 11 | 12 |
| Disco libre | 15 GB | 25 GB en SSD |
| USB | 1 puerto USB 3 (para cable) | 1 puerto USB-C 3.2 |
| Virtualización e internet | como en modo teclado | como en modo teclado |

**Gráficas que Meta no admite para Link:** Intel Arc; NVIDIA Titan Z, GTX 1050 Ti, GTX 1060 de 3 GB, GTX 1060M, GTX 1650 y RTX 2050; AMD series R200 y R300 y RX 560; y las gráficas de estación de trabajo. Las integradas no figuran en la lista de admitidas. Meta tampoco recomienda la RTX 3050 de portátil ni la 3050 Ti. En un portátil, comprueba el modelo exacto en la [lista oficial](https://www.meta.com/help/quest/140991407990979/), que puede cambiar.

### 3. Visor y conexión

| Qué | Mínimo | Recomendado |
|---|---|---|
| Visor | Meta Quest 3S (con el que se desarrolla). Quest 3, Quest 2 y Quest Pro: deberían funcionar, **sin probar** | Meta Quest 3S |
| Software | sistema del visor y app Meta Horizon Link del PC actualizados a la última versión | igual |
| Con cable (Link) | cable USB-C 3.2 de al menos 5 Gbps | además, 3 m de largo o más |
| Sin cable (Air Link) | router con Wi-Fi de 5 GHz y visor y PC en la misma red | PC por cable Ethernet, canal de 80 MHz, router Wi-Fi 6 en la misma habitación |
| Control | mandos del visor | mandos. El seguimiento de manos está incluido, pero por Link puede exigir activar las funciones para desarrolladores en la app del PC; sin probar en la app compilada |
| Espacio | de pie o sentado en un sitio, moviéndote con el joystick | zona de juego de 2 × 2 m libre |

### De dónde salen estos datos

- **Oficial:** [requisitos de PC, gráficas y cable de Meta](https://www.meta.com/help/quest/140991407990979/) (su mínimo es i5-4590 o Ryzen 5 1500X, 8 GB y Windows 10), [conexión por Link y Air Link](https://www.meta.com/help/quest/509273027107091/), [ajustes de Wi-Fi para Air Link](https://www.meta.com/help/quest/2094726341404944/), procesadores admitidos por Windows 11 [Intel](https://learn.microsoft.com/en-us/windows-hardware/design/minimum/supported/windows-11-25h2-supported-intel-processors) y [AMD](https://learn.microsoft.com/en-us/windows-hardware/design/minimum/supported/windows-11-25h2-supported-amd-processors), [requisitos de Unity 6](https://docs.unity.com/en-us/engine/6000.6/manual/get-started/install-and-upgrade/getting-started-installing-unity/system-requirements) y [WSL](https://learn.microsoft.com/en-us/windows/wsl/install).
- **Estimación nuestra:** los modelos de ejemplo de procesador y gráfica del modo teclado, los procesadores recomendados con visor (i7-10700 y Ryzen 7 5700X), el router Wi-Fi 6, la RAM, el disco, la velocidad de internet, el espacio de juego y todo lo que endurece el mínimo de Meta (se pide Windows 11 y se suma el laboratorio). No se ha probado en equipos con esos mínimos ni se han medido los FPS en el visor.
- **Medido:** el laboratorio usa unos 700 MB de memoria con 17 nodos (WSL limitado a 6 GB); encender el proyector suma unos 1,2 GB.
- **Equipo de desarrollo (dato, no requisito):** Ryzen 7 5700G, GeForce RTX 5060 y 16 GB de RAM.

## Descargar e instalar

Todo este apartado describe la **versión con instalador**. No necesita Unity ni saber usar Linux.

**La versión instalada todavía no se ha probado con el visor ni en un Windows limpio.**

1. Entra en [**Releases**](https://github.com/IDraq153/redes-vr/releases/latest) y descarga `REDES-VR-1.0.0-instalador.exe`.
2. Ábrelo y sigue los pasos. Se instala solo para tu usuario, sin permiso de administrador. Como no está firmado, Windows puede avisarte: lee [el aviso de Windows](#el-aviso-de-windows-al-instalar).
3. Al terminar, deja marcado **Preparar el laboratorio**. Se hace una sola vez, necesita internet y va explicando cada paso. Si falta WSL, Windows pedirá permiso de administrador y quizá reiniciar; al volver continúa solo.
4. Abre **REDES-VR (teclado y mouse)** o **REDES-VR (visor)** desde el menú Inicio. El laboratorio se enciende solo y después se abre el juego.
5. Para cerrar el juego: `F10` dos veces o `Alt+F4`. Te preguntará si apagar también el laboratorio.

Si no hay instalador, descarga `REDES-VR-1.0.0-portatil.zip`, usa **Extraer todo** y abre `Instalar.cmd`.

### Comprobaciones antes de preparar

El instalador, al preparar el laboratorio, comprueba Windows, virtualización, RAM y disco. Se detiene si Windows es anterior a 11, si la virtualización está desactivada o si hay menos de 10 GB libres; lo demás solo genera un aviso. Procesador y gráfica no se comprueban.

### Encender y apagar el laboratorio

Junto al reloj (quizá dentro de la flecha `^`) aparece el icono de REDES-VR: gris apagado, amarillo encendiendo, verde encendido, rojo error.
Windows te avisa cuando enciende y cuando se apaga; el laboratorio corre en segundo plano, sin ventanas.
**Para apagarlo:** clic derecho en el icono → **Apagar laboratorio** (o el acceso *Apagar laboratorio* del menú Inicio). Lo guardado con `write` se conserva.
El laboratorio no arranca con Windows (en el menú puedes elegir que el icono aparezca al iniciar sesión). El menú muestra la memoria que está usando Linux (WSL) en ese momento.

### El aviso de Windows al instalar

Los archivos no tienen firma digital, así que SmartScreen puede mostrar «Windows protegió su PC». Descarga solo desde la página Releases de este repositorio y comprueba que la suma coincide con `SHA256SUMS.txt`:
```powershell
Get-FileHash .\REDES-VR-1.0.0-instalador.exe -Algorithm SHA256
```
Si coincide y decides confiar, **Más información → Ejecutar de todas formas** permite ese archivo concreto. No desactives SmartScreen ni el antivirus. Si tu equipo tiene *Control de aplicaciones inteligentes*, puede bloquearlo sin opción de continuar: no lo desactives por esto.

### Desinstalar

Menú Inicio → **Desinstalar REDES-VR**. Pregunta si quieres borrar también su distribución Linux propia (`REDES-VR`); REDES-VR no modifica ni borra ninguna otra distribución.
Ojo: todas las distribuciones de WSL comparten la red. Si tienes otra en marcha (o Docker Desktop), un segundo Docker puede interferir con ella y con el laboratorio; antes de preparar o encender se te avisa y pide confirmación.

### Problemas con la versión instalada

Primero abre **Diagnóstico** (icono junto al reloj).

| Síntoma | Solución |
|---|---|
| En el juego dice *Sin conexión* | icono de REDES-VR → **Encender laboratorio** |
| «La virtualización está desactivada» | actívala en el BIOS/UEFI y repite **Preparar laboratorio** |
| La preparación se corta | revisa internet y espacio; repetirla es seguro |
| No enciende y usas otra distribución con Docker o Docker Desktop | todas comparten la red de WSL: detén esos contenedores (o cierra Docker Desktop) y reintenta |
| Otro programa usa el puerto 5000 | ciérralo |
| Con visor, se abre en modo teclado | activa Link en el visor **antes** de abrir el juego |
| LED apagado | falta un tramo del cableado |
| LED ámbar unos segundos | es STP: espera |
| Sin consola | revisa el cable celeste en `CON` y pulsa `F3` |
| Una configuración reaparece | estaba guardada: `write erase` y `reload` |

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

## Prueba en 5 minutos

Con el laboratorio recién preparado (todo en VLAN 1):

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
| Cerrar el juego | `Alt+F4` (la versión con instalador añade `F10` dos veces) |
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

Pulsa el botón rojo **REINICIAR TODO** (data center o aula), o `F9` dos veces. Borra configuraciones, IP y cables, y deja la escena como al arrancar.

## Limitaciones

- El rendimiento en el visor no se ha medido: no se garantizan 72/90 FPS.
- No todos los laboratorios se han comprobado de principio a fin.
- La CLI cubre un subconjunto de IOS.
- Solo Windows 11 con WSL2.

## Para desarrolladores

### Arquitectura en 3 capas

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

### Requisitos de desarrollo

Se suman a los de [requisitos](#requisitos) del modo que vayas a probar.

| Qué | Mínimo | Recomendado |
|---|---|---|
| Sistema | Windows 11 de 64 bits | Windows 11 al día |
| RAM | 16 GB | 32 GB |
| Disco libre | 30 GB | 50 GB en SSD |
| Unity | **6000.6.9f1** (URP) | la misma versión |
| Linux | WSL2 con Ubuntu y `python3` | Ubuntu 24.04 (la usada) |
| Contenedores | Docker y Containerlab **0.83.0** | Docker 27.5.1 (la usada) |

RAM y disco son estimaciones: Unity recomienda 8 GB para el Editor y aquí se suma el laboratorio; se desarrolla con 16 GB. El repositorio ocupa unos 230 MB; la carpeta `Library`, los paquetes y las imágenes Docker suman varios GB.

Paquetes de Unity principales (se descargan solos según [`manifest.json`](REDES-VR/Packages/manifest.json)): XR Interaction Toolkit 3.6.1, XR Hands 1.9.0, OpenXR 1.18.0, Meta OpenXR 2.6.1, AR Foundation 6.6.2, Input System 1.20.1, URP 17.6.0 y UnityWebBrowser 2.2.8 (navegador del proyector). UniTask va incluido.

### Abrir el proyecto en Unity

#### 1. Clonar
No necesitas Git LFS. En PowerShell:
```powershell
git clone https://github.com/IDraq153/redes-vr.git
```

#### 2. WSL2, Docker y Containerlab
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

#### 3. Construir y arrancar el laboratorio
En Ubuntu, entra en la carpeta `WSL` del clon (cambia la ruta por la tuya; `C:\` se ve como `/mnt/c/`):
```bash
cd /mnt/c/ruta/a/redes-vr/WSL
sudo bash instalar-dc.sh --redeploy   # solo la primera vez: construye imágenes, corre las pruebas y despliega
sudo bash ~/redes-vr/arrancar.sh      # cada vez que quieras usarlo
```
Deja esa terminal abierta. Para parar: `sudo bash ~/redes-vr/detener.sh` (con `--lab` apaga también los nodos).

#### 4. Abrir en Unity
1. En Unity Hub instala **6000.6.9f1** y usa **Add → Add project from disk** con la carpeta `REDES-VR`.
2. La primera apertura tarda: importa los recursos y descarga los paquetes. El navegador UnityWebBrowser y su motor vienen del registro `https://upr.voltstro.dev`, que ya está declarado en `manifest.json`; acepta el registro si Unity lo pregunta.
3. Abre `Assets/Scenes/DataCenter.unity`.

**Muestra de manos**
La muestra **HandVisualizer** de XR Hands no está en el repositorio porque su licencia no permite publicar el código fuente. Al abrir el proyecto, el Editor la importa solo desde el paquete (una vez por sesión) y lo avisa en la consola. Si no aparece, usa **REDES-VR → Importar muestra de manos**. Si después de importarla las manos siguen vacías, vuelve a abrir la escena sin guardar.

#### 5. Elegir cómo jugar (con Play apagado)

**Con teclado y mouse:** menú **REDES-VR → Modo PC → ON**.

**Con Meta Quest 3S:**
1. Instala la app de PC de Meta Quest Link y conecta el visor.
2. En sus ajustes generales, déjala como runtime OpenXR activo.
3. En Unity: **REDES-VR → Modo PC → OFF** y **REDES-VR → Simulador XR → OFF**. El simulador viene activado y, si no lo apagas, toma el control de la cámara aunque tengas el visor puesto.
4. Activa Link dentro del visor.
5. Opcional, para un giro más cómodo: **REDES-VR → Locomoción → Confort** (con Play apagado).

#### 6. Play
Pulsa **Play**.

Para recrear los contenedores: `sudo bash instalar-dc.sh --redeploy`. Módulos del kernel: `sudo python3 ~/redes-vr/kernel_check.py`. Diagnóstico completo: `sudo bash probar-dc.sh` (recrea el laboratorio de fábrica).

### Problemas comunes al desarrollar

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

### Compilar y publicar

1. Instala Inno Setup 6: `winget install -e --id JRSoftware.InnoSetup`.
2. Con Play apagado: **REDES-VR → Compilar app de PC (Windows)**. Revisa `REDES-VR/Logs/compilar.txt`.
   Si ya compilaste y solo quieres rehacer los paquetes, usa **REDES-VR → Solo empaquetar (sin recompilar)**.
3. En `BUILD/` quedan el instalador, el ZIP portátil y `SHA256SUMS.txt`. Adjúntalos a un Release `v1.0.0` (máximo 2 GB por archivo). Nunca subas binarios al repositorio.

Fuentes que usa la preparación: la [lista oficial de distribuciones de WSL](https://github.com/microsoft/WSL/blob/master/distributions/DistributionInfo.json), Ubuntu (`releases.ubuntu.com`), [Docker](https://docs.docker.com/engine/install/ubuntu/), [Containerlab](https://github.com/srl-labs/containerlab/releases/tag/v0.83.0), Docker Hub, quay.io y Alpine.

## Aviso

Proyecto educativo independiente. No está afiliado ni respaldado por Cisco Systems ni por Meta. Cisco, IOS, Catalyst, Packet Tracer y CCNA son marcas de Cisco; Meta y Quest, de Meta.

## Autor

draq ([@IDraq153](https://github.com/IDraq153))

## Licencia

El código y los modelos propios se publican bajo la licencia [MIT](LICENSE). Los componentes de terceros (muestras y recursos de Unity, fuentes, texturas, UniTask) conservan su propia licencia: ver [THIRD_PARTY.md](THIRD_PARTY.md).
