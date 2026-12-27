# REDES-VR: guías de laboratorio (estilo Cisco Networking Academy)

> Los comandos de los bloques `ios <equipo>` son para los emuladores de CLI del proyecto (no es software de Cisco). Las salidas esperadas son orientativas: no todos los laboratorios se han comprobado de principio a fin en el laboratorio real y en el visor. OSPF y HSRP usan las imágenes `router:3`, `mls:2` y `frr-router:2`, que construye `instalar-dc.sh`.

## Índice
| # | Laboratorio | Equipos |
|---|---|---|
| 1 | Cableado estructurado y enlace | PC, SW2 |
| 2 | Direccionamiento IPv4 y ping | PC, SW2 |
| 3 | Consola y CLI IOS | SW2 |
| 4 | VLAN de acceso | SW2 |
| 5 | Troncal 802.1Q | SW2, MLS1 |
| 6 | Router-on-a-stick | SW2, RA1 |
| 7 | Command Prompt | PC |
| 8 | Inter-VLAN con switch capa 3 | SW2, MLS1 |
| 9 | STP con un lazo | SW2, MLS1 |
| 10 | EtherChannel (LACP) | SW2, MLS1 |
| 11 | ACL | RA1 |
| 12 | NAT/PAT | RA1 |
| 13 | DHCP en router y relay | RA1, srv1 |
| 14 | SSH, syslog, NTP, CDP | RA1, SW2, srv1 |
| 15 | OSPF en triángulo | R1, RA1, R2 |
| 16 | HSRP | RA1, MLS1 |
| 17 | Avería en el data center | todo |

## 0. Preparación común

### Arranque (terminal de Ubuntu, WSL2)
Solo la primera vez, o tras copiar una versión nueva, desde la carpeta `WSL` del proyecto:
```bash
sudo bash instalar-dc.sh --redeploy
```
Cada día:
```bash
sudo bash ~/redes-vr/arrancar.sh     # Docker, laboratorio, bridge_api y console_server
sudo bash ~/redes-vr/detener.sh      # para los servicios (--lab además apaga los nodos)
```
Luego Unity → `DataCenter.unity` → Play (o la app con Link).

### Equipos de fábrica
Los switches y routers **no traen configuración predefinida**: sin hostname, todo en VLAN 1, puertos del router en `shutdown`. Lo que guardes con `copy running-config startup-config` sobrevive a un redeploy (`~/redes-vr/ios_state`). Antes de cada laboratorio, deja de fábrica cada equipo que vayas a usar:
```
enable
write erase
reload
```
Si pregunta `Save? [yes/no]`, responde `no`.

### Cables y consola
| Cable | Color | Uso habitual |
|---|---|---|
| `Aula_PC01..04` | azul | laptop `PCn/P01` ↔ `TOMA/PCnn` |
| `Aula_RK01..04` | naranja | `PP/PPnn` ↔ switch |
| `Aula_RK05` | naranja | SW2/P24 ↔ RA1/P01 |
| `Aula_RK06` | naranja | RA1/P02 ↔ PP/PP21 (hacia el data center) |
| `Aula_RK07..09` | naranja | SW2 ↔ MLS1, o repuesto |
| `DC_PPD21` | naranja | PPD/PP21 ↔ SW1/P02 |
| `DC_SRV1` | naranja | SRV1/P01 ↔ SW1/P10 |
| `Cable_1` | DC | cable suelto del data center (SW1 ↔ R1) |
| `DC_R2_01..02` | DC | en el carrito: R1 ↔ R2 y PPD/PP23 ↔ R1 o R2 |
| `DC_R2_03` | naranja | RA1/P03 ↔ PP/PP23 |
| `Consola_PC01` | celeste | PC01/CON ↔ CON de SW2, MLS1 o RA1 |
| `Consola_T2` | celeste | TERM2/CON ↔ CON en el data center (srv1, R1, R2) |

`TOMA/PCnn` = `PP/PPnn` y `PP/PP21..24` = `PPD/PP21..24` son cableado fijo (virtual).
Puertos: SW2 y MLS1 `P01..P24` = `Fa0/1..Fa0/24`; routers `P01..P04` = `Gi0/0..Gi0/3`.

- **Consola:** conecta el cable celeste al puerto `CON`, enfoca la laptop y pulsa **F3** para alternar entre PC y consola.
- **Terminal:** `?` ayuda, **Ctrl+Shift+6** aborta `ping`/`traceroute`, **F2** libera el teclado.
- **Paciencia con STP:** un puerto de switch recién conectado tarda unos 8 s en reenviar (LED ámbar y luego verde, con el monitoreo montado). `portfast` no lo acelera en este simulador.

### Escritorio de la laptop
- **IP Configuration:** Static o DHCP.
- **Command Prompt** (`C:\>`): `ipconfig`, `ping`, `tracert`, `arp -a`, `nslookup`, `ssh`, `telnet`.
- **Web Browser:** navegador en texto.

---

## Lab 1: cableado estructurado y verificación de enlace
**Objetivo:** construir el camino laptop → toma → patch panel → switch y ver que sin un tramo no hay enlace.

**Cableado:** para n = 1..4, `Aula_PC0n` entre `PCn/P01` y `TOMA/PC0n`; `Aula_RK0n` entre `PP/PP0n` y `SW2/P0n`.

**IP:** ninguna.

**Comandos (consola de SW2):**
```ios sw2
enable
show ip interface brief
show interfaces status
show mac address-table
```
**Verificación:** con un solo tramo el LED sigue apagado; con los dos se enciende. `show interfaces status` muestra `connected` en Fa0/1..4 y `notconnect` en el resto. En la PC, `ipconfig /all` muestra la MAC `02-00-00-00-10-0n` aunque no haya cable.

**Errores comunes:** patch cord en `CON` (no crea enlace); tramo del rack en otro número de puerto; `bridge_api` apagado (ejecuta `arrancar.sh`).

**Preguntas:** 1) ¿Qué elemento real representa el cable virtual? 2) ¿Para qué sirve un patch panel? 3) ¿Es un equipo activo o pasivo?

## Lab 2: direccionamiento IPv4 y ping
**Objetivo:** configurar una LAN /24 y comprobar conectividad.

**Cableado:** el del Lab 1.

| PC | IP | Máscara | Puerto SW2 |
|---|---|---|---|
| PC01..PC04 | 192.168.10.11 .. .14 | 255.255.255.0 | Fa0/1..Fa0/4 |

**Pasos:** en cada laptop, IP Configuration → Static. Desde PC01:
```
ipconfig
ping 192.168.10.12
arp -a
```
Saca `Aula_PC02`, repite el ping y vuelve a conectarlo (espera unos 8 s).

**Verificación:** `Reply from 192.168.10.12: ...` y `Lost = 0 (0% loss)`. Sin cable: `Request timed out.` y `100% loss`. La IP se conserva.

**Errores comunes:** IP repetida; máscara distinta; hacer ping antes de que STP termine.

**Preguntas:** 1) ¿Cuántos hosts admite un /24? 2) ¿Por qué no hace falta gateway? 3) ¿Qué guarda `arp -a`?

## Lab 3: consola del switch y CLI IOS
**Objetivo:** recorrer los modos de IOS, asegurar y guardar.

**Cableado:** `Consola_PC01` entre PC01/CON y SW2/CON; F3.

**IP:** ninguna.

```ios sw2
enable
configure terminal
hostname SW2-AULA
enable secret class
line console 0
password cisco
login
exit
banner motd #Solo personal autorizado#
interface fa0/1
description Puesto PC01
end
show running-config
copy running-config startup-config
show startup-config
```
**Verificación:** el prompt cambia a `SW2-AULA`; `show running-config` muestra `enable secret 5 ...`; `--More--` avanza con espacio o Enter y sale con `q`.

**Errores comunes:** escribir `hostname` fuera de `(config)#`; olvidar `login` tras `password`; no guardar.

**Preguntas:** 1) ¿Running-config o startup-config: cuál sobrevive a `reload`? 2) ¿Por qué la consola es gestión fuera de banda? 3) ¿Qué hace `do`?

## Lab 4: VLAN de acceso
**Objetivo:** separar dos VLAN y demostrar el aislamiento.

**Cableado:** Lab 1 + consola a SW2.

**IP:** las del Lab 2 (todas en la misma subred, a propósito).

```ios sw2
enable
configure terminal
vlan 10
name ALUMNOS
vlan 20
name DOCENTES
exit
interface range fa0/1 - 2
switchport mode access
switchport access vlan 10
interface range fa0/3 - 4
switchport mode access
switchport access vlan 20
end
show vlan brief
show interfaces status
copy running-config startup-config
```
**Verificación:**
```
10   ALUMNOS                          active    Fa0/1, Fa0/2
20   DOCENTES                         active    Fa0/3, Fa0/4
```
PC01→PC02 y PC03→PC04: 0 % de pérdida. PC01→PC03: 100 %.

**Errores comunes:** cable en otro puerto; rango mal escrito; creer que la subred IP sustituye a la VLAN.

**Preguntas:** 1) ¿Cuántos dominios de broadcast hay ahora? 2) ¿Por qué PC01 no llega a PC03? 3) ¿Cómo podrían comunicarse?

## Lab 5: troncal 802.1Q entre SW2 y MLS1
**Objetivo:** llevar dos VLAN por un solo enlace entre switches.

**Cableado:** PC01 y PC03 como en el Lab 1 hacia SW2/P01 y P03. PC02 y PC04: `Aula_PC02/04` a su toma y `Aula_RK02/04` de `PP/PP02` y `PP/PP04` a `MLS1/P02` y `MLS1/P04`. Troncal: `Aula_RK07` SW2/P23 ↔ MLS1/P23.

| PC | IP | VLAN | Switch y puerto |
|---|---|---|---|
| PC01 | 192.168.10.11/24 | 10 | SW2 Fa0/1 |
| PC02 | 192.168.10.12/24 | 10 | MLS1 Fa0/2 |
| PC03 | 192.168.10.13/24 | 20 | SW2 Fa0/3 |
| PC04 | 192.168.10.14/24 | 20 | MLS1 Fa0/4 |

```ios sw2
enable
configure terminal
vlan 10
vlan 20
exit
interface fa0/1
switchport mode access
switchport access vlan 10
interface fa0/3
switchport mode access
switchport access vlan 20
interface fa0/23
switchport mode trunk
switchport trunk allowed vlan 10,20
end
show interfaces trunk
```
MLS1 es un 3560: antes de `mode trunk` hay que fijar la encapsulación.
```ios mls1
enable
configure terminal
vlan 10
vlan 20
exit
interface fa0/2
switchport mode access
switchport access vlan 10
interface fa0/4
switchport mode access
switchport access vlan 20
interface fa0/23
switchport trunk encapsulation dot1q
switchport mode trunk
switchport trunk allowed vlan 10,20
end
show interfaces trunk
```
**Verificación:** `Fa0/23  on  802.1q  trunking  1` y `Vlans allowed on trunk 10,20`. PC01→PC02 y PC03→PC04: 0 % de pérdida; PC01→PC04: 100 %.

**Errores comunes:** troncal en un solo extremo (no hay DTP aquí); olvidar crear la VLAN en el segundo switch; `allowed vlan` incompleto.

**Preguntas:** 1) ¿Dónde va la etiqueta 802.1Q? 2) ¿Qué es la VLAN nativa? 3) ¿Qué pasa si quitas la 20 de `allowed`?

## Lab 6: router-on-a-stick
**Objetivo:** enrutar entre VLAN con subinterfaces.

**Cableado:** 4 PCs a SW2/P01..P04 (Lab 1) y `Aula_RK05` SW2/P24 ↔ RA1/P01. Consola a SW2 y luego a RA1.

| Equipo | Interfaz | IP /24 | Gateway |
|---|---|---|---|
| RA1 | g0/0.10 | 192.168.10.1 | n/a |
| RA1 | g0/0.20 | 192.168.20.1 | n/a |
| PC01, PC02 | VLAN 10 | 192.168.10.11, .12 | 192.168.10.1 |
| PC03, PC04 | VLAN 20 | 192.168.20.13, .14 | 192.168.20.1 |

```ios sw2
enable
configure terminal
vlan 10
name ALUMNOS
vlan 20
name DOCENTES
exit
interface range fa0/1 - 2
switchport mode access
switchport access vlan 10
interface range fa0/3 - 4
switchport mode access
switchport access vlan 20
interface fa0/24
switchport mode trunk
switchport trunk allowed vlan 10,20
end
copy running-config startup-config
```
```ios ra1
enable
configure terminal
hostname RA1
interface g0/0
no shutdown
interface g0/0.10
encapsulation dot1Q 10
ip address 192.168.10.1 255.255.255.0
interface g0/0.20
encapsulation dot1Q 20
ip address 192.168.20.1 255.255.255.0
end
show ip interface brief
show ip route
copy running-config startup-config
```
**Verificación:**
```
GigabitEthernet0/0.10  192.168.10.1    YES manual up                    up
C       192.168.10.0/24 is directly connected, GigabitEthernet0/0.10
C       192.168.20.0/24 is directly connected, GigabitEthernet0/0.20
```
PC01→192.168.20.13: 0 % de pérdida; `tracert` muestra 2 saltos (192.168.10.1 y destino).

**Errores comunes:** olvidar `no shutdown` en g0/0; SW2/P24 en acceso; PC sin gateway.

**Preguntas:** 1) ¿Por qué el puerto hacia el router es troncal? 2) ¿Qué hace `encapsulation dot1Q 10`? 3) ¿Qué limitación tiene este diseño?

## Lab 7: Command Prompt
**Objetivo:** diagnosticar desde la PC.

**Cableado, IP y configuración:** las del Lab 6 (sin Lab 6, usa el Lab 2).

```
ipconfig /all
ping 192.168.10.1
ping 192.168.20.13
arp -a
tracert 192.168.20.13
```
**Verificación:** `IPv4 Address` y `Default Gateway` correctos; `Reply from ... TTL=63` hacia otra VLAN; `arp -a` lista el gateway con MAC en formato `xx-xx-xx-xx-xx-xx`.

**Errores comunes:** `General failure` (la PC no tiene IP); `Request timed out` (falta un tramo o gateway); probar a los pocos segundos de cablear.

**Preguntas:** 1) ¿Por qué baja el TTL? 2) ¿Por qué no aparece la MAC del destino de otra VLAN? 3) ¿Qué orden de pruebas usarías ante una falla?

---

## Lab 8: inter-VLAN con switch capa 3
**Objetivo:** enrutar entre VLAN con SVI en MLS1.

**Cableado:** 4 PCs a SW2/P01..P04 y `Aula_RK07` SW2/P23 ↔ MLS1/P23.

| Equipo | Interfaz | IP /24 | Gateway |
|---|---|---|---|
| MLS1 | Vlan10 / Vlan20 | 192.168.10.1 / 192.168.20.1 | n/a |
| PC01, PC02 | VLAN 10 | 192.168.10.11, .12 | 192.168.10.1 |
| PC03, PC04 | VLAN 20 | 192.168.20.13, .14 | 192.168.20.1 |

```ios sw2
enable
configure terminal
vlan 10
vlan 20
exit
interface range fa0/1 - 2
switchport mode access
switchport access vlan 10
interface range fa0/3 - 4
switchport mode access
switchport access vlan 20
interface fa0/23
switchport mode trunk
end
```
```ios mls1
enable
configure terminal
hostname MLS1
ip routing
vlan 10
vlan 20
exit
interface fa0/23
switchport trunk encapsulation dot1q
switchport mode trunk
interface vlan 10
ip address 192.168.10.1 255.255.255.0
no shutdown
interface vlan 20
ip address 192.168.20.1 255.255.255.0
no shutdown
end
show ip route
show ip interface brief
copy running-config startup-config
```
**Verificación:**
```
C        192.168.10.0/24 is directly connected, Vlan10
C        192.168.20.0/24 is directly connected, Vlan20
```
Ping entre VLAN: 0 % de pérdida.

**Errores comunes:** olvidar `ip routing`; VLAN sin crear en MLS1 (la SVI queda down); troncal sin encapsulación.

**Preguntas:** 1) ¿Cuándo está `up` una SVI? 2) ¿Ventaja frente al Lab 6? 3) ¿Qué hace `no switchport`?

## Lab 9: STP con un lazo físico
**Objetivo:** identificar la raíz, el puerto bloqueado y la reconvergencia.

**Cableado:** `Aula_RK07` SW2/P23 ↔ MLS1/P23 y `Aula_RK08` SW2/P22 ↔ MLS1/P22. PC01 a SW2/P01 y PC02: `Aula_RK02` de `PP/PP02` a `MLS1/P02`.

**IP:** PC01 192.168.10.11/24, PC02 192.168.10.12/24 (VLAN 1).

```ios mls1
enable
configure terminal
hostname MLS1
spanning-tree vlan 1 root primary
end
show spanning-tree
```
```ios sw2
enable
configure terminal
hostname SW2
interface fa0/1
spanning-tree portfast
end
show spanning-tree
```
Deja `ping -t 192.168.10.12` en PC01, saca el cable que está en reenvío y observa. Para parar el ping: Ctrl+C.

**Verificación:** MLS1 muestra `This bridge is the root`. En SW2 un puerto queda `Root FWD` y el otro `Altn BLK`. Al cortar el activo se pierden algunos pings (del orden de 8 s o más; sin medir en WSL) y el bloqueado pasa a reenviar.

**No desactives STP con el lazo puesto:** la tormenta de broadcast es real y puede colgar WSL.

**Errores comunes:** esperar convergencia instantánea; `portfast` en un enlace entre switches; el LED ámbar no es una avería.

**Límite:** una sola instancia STP por switch, no una por VLAN.

**Preguntas:** 1) ¿Cómo se elige la raíz? 2) ¿Por qué se bloquea un puerto? 3) ¿Qué pasaría sin STP?

## Lab 10: EtherChannel con LACP
**Objetivo:** unir dos enlaces en un canal lógico.

**Cableado:** el del Lab 9.

**IP:** la del Lab 9.

Aplica **primero la misma configuración a los dos miembros** y luego crea el canal. Conviene desconectar `Aula_RK08` mientras configuras.
```ios sw2
enable
configure terminal
interface range fa0/22 - 23
switchport mode trunk
channel-group 1 mode active
end
show etherchannel summary
show spanning-tree
```
```ios mls1
enable
configure terminal
interface range fa0/22 - 23
switchport trunk encapsulation dot1q
switchport mode trunk
channel-group 1 mode active
end
show etherchannel summary
```
**Verificación:**
```
1      Po1(SU)           LACP    Fa0/22(P) Fa0/23(P)
```
STP ve un solo enlace (`Po1`), sin puertos bloqueados. Al sacar un cable el ping sigue.

**Errores comunes:** miembros con distinta configuración (`(s)`); `passive` en ambos lados; WSL sin el módulo `bonding`.

**Límite:** `desirable/auto` (PAgP) se emula con LACP.

**Preguntas:** 1) ¿Por qué STP no bloquea el segundo cable? 2) ¿Qué combinaciones LACP forman canal? 3) ¿Qué significa `(I)`?

## Lab 11: ACL extendida
**Objetivo:** permitir ping y bloquear la web desde la VLAN 10.

**Cableado:** Lab 6 + `Aula_RK06` RA1/P02 ↔ PP/PP21, `DC_PPD21` PPD/PP21 ↔ SW1/P02 y `DC_SRV1` SRV1/P01 ↔ SW1/P10. (En el Editor, en Play: `REDES-VR > Cables > Conectar todo`.)

| Equipo | Interfaz | IP /24 |
|---|---|---|
| RA1 | g0/1 | 192.168.30.1 |
| srv1 | eth1 | 192.168.30.10 (gateway .1, ya configurado) |

**Base:** haz el Lab 6 y añade:
```ios ra1
enable
configure terminal
interface g0/0
no shutdown
interface g0/0.10
encapsulation dot1Q 10
ip address 192.168.10.1 255.255.255.0
interface g0/0.20
encapsulation dot1Q 20
ip address 192.168.20.1 255.255.255.0
interface g0/1
ip address 192.168.30.1 255.255.255.0
no shutdown
exit
ip access-list extended SIN-WEB
deny tcp 192.168.10.0 0.0.0.255 host 192.168.30.10 eq 80
permit ip any any
exit
interface g0/0.10
ip access-group SIN-WEB in
end
show access-lists
show ip interface g0/0.10
```
**Verificación:** desde PC01, `ping 192.168.30.10` responde y Web Browser a `http://web.lab` (o `http://192.168.30.10`) falla; desde PC03 abre. `show access-lists`:
```
Extended IP access list SIN-WEB
    10 deny tcp 192.168.10.0 0.0.0.255 host 192.168.30.10 eq www (N matches)
    20 permit ip any any (N matches)
```
(Si la PC usa nombres, configura DNS 192.168.30.10.)

**Errores comunes:** olvidar `permit` (deny implícito); máscara en vez de wildcard; aplicar `out` en la interfaz equivocada.

**Preguntas:** 1) ¿Dónde se coloca una ACL extendida? 2) ¿Qué hace el deny implícito? 3) ¿Cómo la escribirías como estándar y qué perderías?

## Lab 12: NAT con sobrecarga (PAT)
**Objetivo:** traducir las LAN a la IP de g0/1.

**Cableado y base:** los del Lab 11 (quita antes la ACL: `no ip access-group SIN-WEB in`).

**IP:** la del Lab 11.

```ios ra1
enable
configure terminal
access-list 1 permit 192.168.10.0 0.0.0.255
access-list 1 permit 192.168.20.0 0.0.0.255
interface g0/0.10
ip nat inside
interface g0/0.20
ip nat inside
interface g0/1
ip nat outside
exit
ip nat inside source list 1 interface g0/1 overload
end
show ip nat translations
show ip nat statistics
```
Haz `ping 192.168.30.10` desde PC01 y PC03 y repite el `show`.

**Verificación:** filas con `Inside global` 192.168.30.1 e `Inside local` 192.168.10.11 o 192.168.20.13; `Outside global` 192.168.30.10.

**Errores comunes:** `inside`/`outside` invertidos; ACL sin la red origen; mirar la tabla sin generar tráfico.

**Preguntas:** 1) ¿Qué distingue PAT de NAT dinámico? 2) ¿Qué es inside local e inside global? 3) ¿Por qué el servidor no ve la IP privada?

## Lab 13: DHCP en el router y relay
**Objetivo:** repartir direcciones desde RA1 y luego desde srv1 con `ip helper-address`.

**Cableado:** el del Lab 11. PCs en DHCP.

| VLAN | Pool en RA1 (parte A) | Pool en srv1 (parte B) |
|---|---|---|
| 10 | .11 en adelante | .100 a .199 |
| 20 | .11 en adelante | .100 a .199 |

**Parte A (servidor en RA1):** sobre la base del Lab 11, sin ACL ni NAT.
```ios ra1
enable
configure terminal
ip dhcp excluded-address 192.168.10.1 192.168.10.10
ip dhcp excluded-address 192.168.20.1 192.168.20.10
ip dhcp pool ALUMNOS
network 192.168.10.0 255.255.255.0
default-router 192.168.10.1
dns-server 192.168.30.10
exit
ip dhcp pool DOCENTES
network 192.168.20.0 255.255.255.0
default-router 192.168.20.1
dns-server 192.168.30.10
end
show ip dhcp pool
show ip dhcp binding
```
En cada PC: IP Configuration → DHCP (o `ipconfig /renew`).

**Parte B (relay):**
```ios ra1
enable
configure terminal
no ip dhcp pool ALUMNOS
no ip dhcp pool DOCENTES
interface g0/0.10
ip helper-address 192.168.30.10
interface g0/0.20
ip helper-address 192.168.30.10
end
show ip interface g0/0.10
```
**Verificación:** parte A, `ipconfig` muestra 192.168.10.x (x ≥ 11) y la PC sale en `show ip dhcp binding`. Parte B, direcciones .100 a .199 y `Helper address is 192.168.30.10`.

**Errores comunes:** pedir DHCP antes de que el puerto reenvíe (repite); helper en la interfaz equivocada; con pool y helper en la misma subred, gana el relay.

**Preguntas:** 1) ¿Qué son DORA? 2) ¿Por qué el broadcast no cruza el router? 3) ¿Para qué se excluyen direcciones?

## Lab 14: administración remota (SSH, syslog, NTP, CDP)
**Objetivo:** gestionar RA1 por la red y ver a los vecinos.

**Cableado y base:** los del Lab 11 sin ACL.

**IP:** RA1 192.168.10.1; srv1 192.168.30.10.

```ios ra1
enable
configure terminal
hostname RA1
ip domain-name lab.local
username admin secret cisco123
enable secret class
crypto key generate rsa modulus 1024
ip ssh version 2
line vty 0 4
login local
transport input ssh
exit
logging host 192.168.30.10
ntp server 192.168.30.10
end
show ip ssh
show ntp status
show logging
show cdp neighbors
show cdp neighbors detail
copy running-config startup-config
```
```ios sw2
enable
configure terminal
hostname SW2
cdp run
end
show cdp neighbors
```
Desde PC01: `ssh -l admin 192.168.10.1`, clave `cisco123`, `enable`, clave `class`, `show users`, `exit`. Prueba `telnet 192.168.10.1` (debe rechazar).

**Verificación:** `SSH Enabled - version 2.0`; `Clock is synchronized`; `show users` lista `vty 0 ... admin`; SW2 ve a RA1 por `Fas 0/24`. En Ubuntu: `sudo docker exec clab-redes-vr-srv1 cat /var/log/remote.log`.

**Límite importante:** SSH y telnet **no son el protocolo real ni cifran**. Se comprueba la conectividad y `console_server` sirve la sesión. CDP se calcula a partir de los cables.

**Errores comunes:** generar la clave sin `hostname` ni dominio; olvidar `login local`; esperar ver paquetes SSH en una captura.

**Preguntas:** 1) ¿Por qué no usar telnet? 2) ¿Para qué sirve la hora sincronizada en los logs? 3) ¿Por qué CDP puede ser un riesgo?

## Lab 15: OSPF en triángulo (R1, RA1, R2)
> **Estado:** OSPF (FRR) probado sobre netns en la nube; **sin validar en WSL, Unity ni visor**. Los comandos pasan por el emulador.

**Objetivo:** formar adyacencias, ver rutas dinámicas y comprobar que un enlace caído se rodea por el otro camino.

**Antes (Editor, sin Play):** `REDES-VR > DC > Montar TODO lo nuevo` (crea R2 en el rack A3 y sus cordones).

**Cableado:** 4 PCs y troncal del Lab 6 (`Aula_RK05` SW2/P24 ↔ RA1/P01), y el triángulo:

| Lado | Cordones | Puertos |
|---|---|---|
| R1 ↔ R2 | `DC_R2_01` | R1/P02 ↔ R2/P02 |
| R1 ↔ RA1 | `DC_R2_03` en el aula y `DC_R2_02` en el data center | RA1/P03 ↔ PP/PP23 y PPD/PP23 ↔ R1/P03 |
| R2 ↔ RA1 | `Aula_RK08` en el aula y `Cable_1` en el data center | RA1/P04 ↔ PP/PP22 y PPD/PP22 ↔ R2/P01 |

Consolas: R1 y R2 desde las terminales T1/T2 del data center; RA1 con `Consola_PC01`.

| Equipo | Interfaz | IP | Área | Router ID |
|---|---|---|---|---|
| R1 | g0/1 (a R2) | 10.0.12.1/30 | 0 | 1.1.1.1 |
| R1 | g0/2 (a RA1) | 10.0.13.1/30 | 0 | |
| R1 | Loopback0 | 172.16.1.1/24 | 0 | |
| R2 | g0/1 (a R1) | 10.0.12.2/30 | 0 | 3.3.3.3 |
| R2 | g0/0 (a RA1) | 10.0.23.1/30 | 0 | |
| R2 | Loopback0 | 172.16.3.1/24 | 0 (1 en multiárea) | |
| RA1 | g0/2 (a R1) | 10.0.13.2/30 | 0 | 2.2.2.2 |
| RA1 | g0/3 (a R2) | 10.0.23.2/30 | 0 | |
| RA1 | g0/0.10, g0/0.20 | 192.168.10.1, 192.168.20.1 /24 | 0 | |

SW2: la configuración del Lab 6.

```ios r1
enable
configure terminal
hostname R1
interface loopback 0
ip address 172.16.1.1 255.255.255.0
interface g0/1
ip address 10.0.12.1 255.255.255.252
no shutdown
interface g0/2
ip address 10.0.13.1 255.255.255.252
no shutdown
exit
router ospf 1
router-id 1.1.1.1
network 10.0.12.0 0.0.0.3 area 0
network 10.0.13.0 0.0.0.3 area 0
network 172.16.1.0 0.0.0.255 area 0
end
```
```ios r2
enable
configure terminal
hostname R2
interface loopback 0
ip address 172.16.3.1 255.255.255.0
interface g0/0
ip address 10.0.23.1 255.255.255.252
no shutdown
interface g0/1
ip address 10.0.12.2 255.255.255.252
no shutdown
exit
router ospf 1
router-id 3.3.3.3
network 10.0.12.0 0.0.0.3 area 0
network 10.0.23.0 0.0.0.3 area 0
network 172.16.3.0 0.0.0.255 area 0
end
```
```ios ra1
enable
configure terminal
hostname RA1
interface g0/0
no shutdown
interface g0/0.10
encapsulation dot1Q 10
ip address 192.168.10.1 255.255.255.0
interface g0/0.20
encapsulation dot1Q 20
ip address 192.168.20.1 255.255.255.0
interface g0/2
ip address 10.0.13.2 255.255.255.252
no shutdown
interface g0/3
ip address 10.0.23.2 255.255.255.252
no shutdown
exit
router ospf 1
router-id 2.2.2.2
network 10.0.13.0 0.0.0.3 area 0
network 10.0.23.0 0.0.0.3 area 0
network 192.168.10.0 0.0.0.255 area 0
network 192.168.20.0 0.0.0.255 area 0
passive-interface g0/0.10
passive-interface g0/0.20
end
```
**Espera unos 40 s:** en enlaces Ethernet OSPF elige DR y BDR antes de llegar a `FULL` (verás `%OSPF-5-ADJCHG`). No es una avería.

```ios ra1
enable
show ip ospf neighbor
show ip ospf interface brief
show ip route ospf
show ip protocols
```
**Verificación:** RA1 tiene dos vecinos `FULL` (1.1.1.1 y 3.3.3.3). Aparecen rutas `O` a 172.16.1.1/32, 172.16.3.1/32 y 10.0.12.0/30 (esta por dos caminos de igual coste). PC01 hace ping a 172.16.1.1 y 172.16.3.1. Saca `DC_R2_03`: la ruta a 172.16.1.1 pasa por R2 tras unos segundos.

**Opcional, multiárea:** mueve el loopback de R2 al área 1 (R2 pasa a ser ABR) y busca `O IA` en R1 y RA1.
```ios r2
enable
configure terminal
router ospf 1
no network 172.16.3.0 0.0.0.255 area 0
network 172.16.3.0 0.0.0.255 area 1
end
```
**Errores comunes:** wildcard mal escrita; `passive-interface` en un enlace entre routers; mirar antes de los 40 s; cordón en otro puerto.

**Límites:** un solo proceso OSPF, sin autenticación, áreas stub/NSSA ni virtual-link; el formato de las salidas es aproximado. Los loopbacks no se pudieron probar en la nube.

**Preguntas:** 1) ¿Cómo se elige el router ID y el DR? 2) ¿Para qué sirve `passive-interface`? 3) ¿Qué es un ABR?

## Lab 16: HSRP (gateway redundante) entre RA1 y MLS1
> **Estado:** **por debajo es VRRP (keepalived)**, no HSRP de Cisco; los comandos y `show standby` imitan a IOS. Probado sobre netns en la nube entre routers; en la SVI de MLS1 **sin probar**, y sin validar en WSL, Unity ni visor.

**Objetivo:** que las PCs conserven el gateway aunque caiga un equipo.

**Cableado:** 4 PCs a SW2/P01..P04; `Aula_RK05` SW2/P24 ↔ RA1/P01; `Aula_RK07` SW2/P23 ↔ MLS1/P23.

| Equipo | Interfaz | IP /24 | Rol |
|---|---|---|---|
| RA1 | g0/0 | 192.168.10.2 | activo (prioridad 110) |
| MLS1 | Vlan10 | 192.168.10.3 | standby |
| Virtual | grupo 10 | 192.168.10.1 | gateway de las PCs |

```ios sw2
enable
configure terminal
vlan 10
exit
interface range fa0/1 - 4
switchport mode access
switchport access vlan 10
interface range fa0/23 - 24
switchport mode access
switchport access vlan 10
end
```
```ios ra1
enable
configure terminal
hostname RA1
interface g0/0
ip address 192.168.10.2 255.255.255.0
no shutdown
standby 10 ip 192.168.10.1
standby 10 priority 110
standby 10 preempt
end
show standby brief
```
```ios mls1
enable
configure terminal
hostname MLS1
ip routing
vlan 10
exit
interface fa0/23
switchport mode access
switchport access vlan 10
interface vlan 10
ip address 192.168.10.3 255.255.255.0
no shutdown
standby 10 ip 192.168.10.1
standby 10 preempt
end
show standby brief
```
PCs: 192.168.10.11 a .14, gateway 192.168.10.1. Deja `ping -t 192.168.10.1` en PC01 y ejecuta `shutdown` en `g0/0` de RA1; después `no shutdown`.

**Verificación:** RA1 `Active`, MLS1 `Standby`. Al apagar RA1, MLS1 pasa a `Active` y el ping vuelve en unos 10 s (`%HSRP-5-STATECHANGE`). Con `preempt`, RA1 recupera el rol. La MAC virtual es `0000.0c07.ac0a`.

**Diferencias con HSRP real:** en el activo, `Standby router is unknown`; no hay estados Speak ni Listen; el hold lo calcula VRRP.

**Errores comunes:** grupo o IP virtual distintos; gateway de la PC apuntando a la IP real; olvidar `preempt`.

**Preguntas:** 1) ¿Qué MAC usa la IP virtual? 2) ¿Qué hace `preempt`? 3) ¿En qué se diferencian HSRP y VRRP?

## Lab 17: avería en el data center
**Objetivo:** encontrar y corregir 5 fallos con un método (físico → VLAN → IP → servicios).

**Cableado:** el del Lab 11. **IP:** la del Lab 6 y 11, con PCs en DHCP por relay.

**Preparación (instructor, sin que el alumno mire).** Primero deja funcionando los Labs 6, 11 (sin ACL) y 13 parte B. Después siembra:
```ios sw2
enable
configure terminal
interface fa0/2
switchport access vlan 20
interface fa0/24
switchport trunk allowed vlan 10
end
```
```ios ra1
enable
configure terminal
interface g0/0.20
ip address 192.168.21.1 255.255.255.0
interface g0/0.10
no ip helper-address 192.168.30.10
ip helper-address 192.168.30.100
exit
ip access-list extended MANT
deny tcp any host 192.168.30.10 eq 80
permit ip any any
exit
interface g0/0.10
ip access-group MANT in
end
```
**Tickets para el alumno:** (a) PC02 no está en su red; (b) la VLAN 20 no llega a ningún lado; (c) PC01 no obtiene IP; (d) la web no abre.

**Comandos de diagnóstico:**
```ios sw2
enable
show vlan brief
show interfaces trunk
```
```ios ra1
enable
show ip interface brief
show ip interface g0/0.10
show access-lists
show running-config
```

<details><summary>Solución (instructor)</summary>

| # | Fallo | Corrección |
|---|---|---|
| 1 | Fa0/2 en VLAN 20 | `switchport access vlan 10` |
| 2 | Troncal sin VLAN 20 | `switchport trunk allowed vlan 10,20` |
| 3 | g0/0.20 en 192.168.21.1 | `ip address 192.168.20.1 255.255.255.0` |
| 4 | Helper a .100 | `no ip helper-address 192.168.30.100` e `ip helper-address 192.168.30.10` |
| 5 | ACL `MANT` bloquea el puerto 80 | `no ip access-group MANT in` |
</details>

**Verificación:** PCs con DHCP, pings entre VLAN al 0 % y `http://web.lab` abre.

**Errores comunes:** cambiar varias cosas a la vez; guardar antes de comprobar; no revisar los LED.

**Preguntas:** 1) ¿Qué fallo ocultaba a otro? 2) ¿Qué comando te dio más información? 3) ¿Cómo documentarías la avería?

---

## Anexo: problemas comunes
| Síntoma | Causa | Solución |
|---|---|---|
| LED apagado | falta un tramo del cableado | revisa los dos tramos |
| LED ámbar unos segundos | STP | espera |
| Sin consola | cable celeste o F3 | revisa `CON` |
| `Backend no disponible` | servicios parados | `sudo bash ~/redes-vr/arrancar.sh` |
| Config que "vuelve" tras redeploy | estaba guardada | `write erase` + `reload` |
| Algo falla en WSL | módulos del kernel | `sudo python3 ~/redes-vr/kernel_check.py` |
| Diagnóstico general | n/a | `sudo bash probar-dc.sh` (recrea el laboratorio de fábrica) |
