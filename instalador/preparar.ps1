# REDES-VR - PREPARAR el laboratorio (una sola vez). Se puede repetir sin problema.
# Se ejecuta como tu usuario; solo pide permiso de administrador si hay que instalar WSL.
# Descarga unicamente de: github.com/microsoft/WSL (lista oficial), releases.ubuntu.com,
# archive.ubuntu.com, download.docker.com, github.com/srl-labs/containerlab, Docker Hub, quay.io y Alpine.
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'comun.ps1')
. (Join-Path $PSScriptRoot 'laboratorio.ps1')

$script:GBMinimos = 10      # por debajo no se continua
$script:GBPedidos = 12      # minimo publicado (teclado y mouse): solo avisa

function Decir([string]$Texto, [string]$Color = 'Gray') {
    Write-Host $Texto -ForegroundColor $Color
    Escribir-Registro $Texto 'preparar.log'
}
function Paso([int]$n, [string]$Texto) { Decir ''; Decir "Paso $n de 5. $Texto" 'Cyan' }

# ---- consultas al equipo (funciones aparte para poder probarlas)
function Obtener-CompilacionWindows { return [Environment]::OSVersion.Version.Build }

function Probar-Virtualizacion {
    try {
        if ((Get-CimInstance Win32_ComputerSystem).HypervisorPresent) { return $true }
        return [bool](@(Get-CimInstance Win32_Processor)[0].VirtualizationFirmwareEnabled)
    } catch { return $true }      # si no se puede saber, WSL lo dira
}

function Obtener-EspacioLibreGB {
    $unidad = [IO.Path]::GetPathRoot($script:Datos)
    return [Math]::Round((New-Object IO.DriveInfo($unidad)).AvailableFreeSpace / 1GB, 1)
}

# RAM instalada. 0 = no se pudo saber.
function Obtener-RamGB {
    try {
        $b = (Get-CimInstance Win32_PhysicalMemory | Measure-Object -Property Capacity -Sum).Sum
        if (-not $b) { $b = (Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory }
        return [Math]::Round($b / 1GB, 1)
    } catch { return 0 }
}

# Avisos que no detienen la preparacion. Los margenes cubren la memoria reservada por el equipo.
function Avisar-Requisitos([double]$Ram, [double]$Libre, [bool]$MirarDisco) {
    if ($Ram -gt 0) {
        if ($Ram -lt 7.5) { Decir "Aviso: hay $Ram GB de RAM y el minimo son 8 GB. Puede ir muy lento." 'Yellow' }
        elseif ($Ram -lt 11.5) { Decir "Aviso: con $Ram GB de RAM puedes jugar con teclado y mouse; para el visor se piden 12 GB (16 recomendados)." 'Yellow' }
        elseif ($Ram -lt 15.5) { Decir "Aviso: hay $Ram GB de RAM; se recomiendan 16 GB." 'Yellow' }
    }
    if ($MirarDisco) {
        if ($Libre -lt $script:GBPedidos) { Decir "Aviso: hay $Libre GB libres y el minimo son $($script:GBPedidos) GB (15 con visor). Libera espacio en cuanto puedas." 'Yellow' }
        elseif ($Libre -lt 20) { Decir "Aviso: hay $Libre GB libres; se recomiendan 20 GB (25 con visor)." 'Yellow' }
    }
}

function Probar-Internet {
    foreach ($u in @('https://download.docker.com/linux/ubuntu/gpg', 'https://github.com', $script:Lista)) {
        try { Invoke-WebRequest -Uri $u -Method Head -UseBasicParsing -TimeoutSec 20 | Out-Null }
        catch { Escribir-Registro "Sin acceso a $u : $($_.Exception.Message)" 'preparar.log'; return $false }
    }
    return $true
}

# WSL2 necesita la caracteristica "Plataforma de maquina virtual" (InstallState 1 = activa).
function Probar-PlataformaVM {
    try {
        $f = Get-CimInstance Win32_OptionalFeature -Filter "Name='VirtualMachinePlatform'"
        return (-not $f -or $f.InstallState -eq 1)
    } catch { return $true }
}

function Confirmar-OtrasDistros([string[]]$Otras) {
    Decir "Tienes otras distribuciones en marcha: $($Otras -join ', ')." 'Yellow'
    Decir 'Comparten la red de WSL con REDES-VR: un segundo Docker puede interferir con ellas y con el laboratorio.' 'Yellow'
    return ((Read-Host 'Continuar de todos modos? (s/n)') -match '^[sS]')
}

function Instalar-Wsl {
    Decir 'Windows pedira permiso de administrador para activar WSL (Subsistema de Windows para Linux).'
    try {
        $p = Start-Process -FilePath "$env:SystemRoot\System32\wsl.exe" -ArgumentList '--install --no-distribution' -Verb RunAs -Wait -PassThru
        return ($p.ExitCode -eq 0 -or $p.ExitCode -eq 3010)
    } catch { return $false }
}

function Programar-Reanudacion {
    $exe = Join-Path $script:Raiz 'REDES-VR-Lanzador.exe'
    $clave = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\RunOnce'
    try { New-ItemProperty -Path $clave -Name 'REDES-VR-preparar' -Value ('"{0}" preparar' -f $exe) -PropertyType String -Force | Out-Null }
    catch { Decir 'Despues de reiniciar, abre "Preparar laboratorio" en el menu Inicio.' 'Yellow' }
}

# Imagen oficial de Ubuntu 24.04 para WSL: direccion y SHA-256 salen de la lista de Microsoft.
function Obtener-ImagenUbuntu {
    $j = Invoke-RestMethod -Uri $script:Lista -UseBasicParsing
    $e = @($j.ModernDistributions.Ubuntu | Where-Object { $_.Name -eq 'Ubuntu-24.04' })[0]
    if (-not $e) { throw 'La lista oficial de Microsoft ya no incluye Ubuntu 24.04.' }
    $url = [string]$e.Amd64Url.Url
    $suma = ([string]$e.Amd64Url.Sha256) -replace '^0x', ''
    if ($url -notmatch '^https://(releases|cdimages?|cloud-images)\.ubuntu\.com/') { throw "Direccion de Ubuntu no oficial: $url" }
    return @{ Url = $url; Sha256 = $suma }
}

function Descargar-Archivo([string]$Url, [string]$Destino) {
    $previo = $ProgressPreference
    $ProgressPreference = 'SilentlyContinue'      # la barra de 5.1 hace la descarga muy lenta
    try { Invoke-WebRequest -Uri $Url -OutFile $Destino -UseBasicParsing }
    finally { $ProgressPreference = $previo }
}

function Crear-Distro {
    $img = Obtener-ImagenUbuntu
    $desc = Join-Path $script:Datos 'descargas'
    New-Item -ItemType Directory -Force -Path $desc | Out-Null
    $archivo = Join-Path $desc 'ubuntu-24.04.wsl'
    if (-not (Test-Path -LiteralPath $archivo) -or (Get-FileHash -LiteralPath $archivo -Algorithm SHA256).Hash -ne $img.Sha256) {
        Decir "Descargando Ubuntu 24.04 (unos cientos de MB) desde $($img.Url)"
        Descargar-Archivo $img.Url $archivo
    }
    if ((Get-FileHash -LiteralPath $archivo -Algorithm SHA256).Hash -ne $img.Sha256) {
        Remove-Item -LiteralPath $archivo -Force
        throw 'La descarga de Ubuntu llego danada (no coincide la suma SHA-256). Vuelve a intentarlo.'
    }
    $disco = Join-Path $script:Datos 'distro'
    New-Item -ItemType Directory -Force -Path $disco | Out-Null
    Decir "Creando la distribucion propia '$($script:Distro)'. No se toca ninguna otra que tengas."
    $r = Invocar-Wsl @('--import', $script:Distro, $disco, $archivo, '--version', '2')
    if ($r.Codigo -ne 0) { throw "WSL no pudo crear la distribucion:`n$($r.Salida)" }
    Guardar-Json 'distro.json' @{ creada = $script:Distro }
    Ejecutar-EnDistro @('touch', '/etc/redes-vr') | Out-Null
    Remove-Item -LiteralPath $archivo -Force -ErrorAction SilentlyContinue
}

function Explicar-FalloWsl([string]$Salida) {
    if ($Salida -match '0x80370102|HYPERV_NOT|virtualiz|0x80370114') {
        return 'La virtualizacion esta desactivada. Activala en el BIOS/UEFI del equipo (Intel VT-x o AMD-V / SVM) y repite este paso.'
    }
    return $Salida
}

# Devuelve: 0 listo, 1 fallo, 3 hay que reiniciar
function Invocar-Preparacion {
    Asegurar-Carpetas
    Decir "REDES-VR $($script:Version) - preparar el laboratorio" 'White'
    Decir 'Puede tardar bastante la primera vez, segun tu internet. No cierres esta ventana.'
    Decir "Registro: $(Join-Path $script:Datos 'registros\preparar.log')"

    Paso 1 'Comprobando el equipo'
    if ((Obtener-CompilacionWindows) -lt 22000) { Decir 'Hace falta Windows 11.' 'Red'; return 1 }
    if (-not (Probar-Virtualizacion)) {
        Decir 'La virtualizacion esta desactivada. Activala en el BIOS/UEFI del equipo (Intel VT-x o AMD-V / SVM) y vuelve a abrir "Preparar laboratorio".' 'Red'
        return 1
    }
    $libre = Obtener-EspacioLibreGB
    $nueva = -not (Probar-Distro)      # el disco solo importa si aun no esta creada
    if ($nueva -and $libre -lt $script:GBMinimos) {
        Decir "Poco espacio en disco: hay $libre GB libres y hacen falta unos $($script:GBMinimos) GB." 'Red'; return 1
    }
    if (-not (Probar-Internet)) { Decir 'No hay conexion a internet (o un cortafuegos la bloquea). Conectate y repite.' 'Red'; return 1 }
    Avisar-Requisitos (Obtener-RamGB) $libre $nueva
    Decir 'Equipo correcto.' 'Green'

    Paso 2 'WSL2 (Linux dentro de Windows)'
    if (-not (Probar-Wsl) -or -not (Probar-PlataformaVM)) {
        $previo = Leer-Json 'reinicio.json'
        if ($previo -and $previo.intentos -ge 2) {
            Remove-Item -LiteralPath (Join-Path $script:Datos 'reinicio.json') -Force -ErrorAction SilentlyContinue    # permite reintentar
            Decir 'WSL sigue sin funcionar despues de reiniciar. Comprueba que la virtualizacion este activada en el BIOS, ejecuta "wsl --update" en PowerShell y repite.' 'Red'
            return 1
        }
        if (-not (Instalar-Wsl)) { Decir 'No se pudo instalar WSL (se cancelo el permiso o fallo la descarga).' 'Red'; return 1 }
        if (-not (Probar-Wsl)) { Invocar-Wsl @('--update') | Out-Null }      # WSL antiguo de Windows
        $n = 1
        if ($previo) { $n = $previo.intentos + 1 }
        Guardar-Json 'reinicio.json' @{ intentos = $n }
        Programar-Reanudacion
        Decir 'Hay que REINICIAR Windows. Al volver a entrar, la preparacion continua sola.' 'Yellow'
        return 3
    }
    Remove-Item -LiteralPath (Join-Path $script:Datos 'reinicio.json') -Force -ErrorAction SilentlyContinue
    Decir 'WSL listo.' 'Green'
    $otras = @(Obtener-OtrasEnMarcha)
    if ($otras.Count -gt 0 -and -not (Confirmar-OtrasDistros $otras)) { Decir 'Cancelado. Cierralas y repite "Preparar laboratorio".' 'Yellow'; return 1 }

    Paso 3 "Ubuntu 24.04 propia para REDES-VR"
    if (Probar-Distro) {
        if (-not (Probar-Marca)) {
            Decir "Ya tienes una distribucion llamada '$($script:Distro)' que no creo este programa. No se toca. Cambiale el nombre o borrala tu mismo y repite." 'Red'
            return 1
        }
        Decir 'Ya existe.' 'Green'
    } else {
        try { Crear-Distro } catch { Decir (Explicar-FalloWsl $_.Exception.Message) 'Red'; return 1 }
        Decir 'Creada.' 'Green'
    }

    Paso 4 'Docker y Containerlab dentro de Ubuntu'
    $wsl = Join-Path $script:Raiz 'WSL'
    $origen = Convertir-Ruta $wsl
    $r = Ejecutar-EnDistro @('bash', "$origen/preparar-distro.sh") -Mostrar
    Escribir-Registro $r.Salida 'preparar.log'
    if ($r.Codigo -ne 0) {
        Decir 'Fallo la instalacion dentro de Ubuntu (el motivo aparece arriba y en el registro).' 'Red'
        Decir 'Suele ser internet: comprueba la conexion y repite.' 'Yellow'
        return 1
    }
    Decir 'Docker y Containerlab listos.' 'Green'

    Paso 5 'Construyendo el laboratorio (equipos de red)'
    Iniciar-Vigia
    $r = Ejecutar-EnDistro @('bash', "$origen/instalar-dc.sh", '--redeploy') -Mostrar
    Escribir-Registro $r.Salida 'preparar.log'
    if ($r.Codigo -ne 0) {
        Decir 'No se pudo construir el laboratorio (el motivo aparece arriba y en el registro). Repite "Preparar laboratorio".' 'Red'
        return 1
    }
    Guardar-Json 'preparado.json' @{ version = $script:Version }
    Apagar-Laboratorio | Out-Null
    Decir ''
    Decir 'LISTO. Abre "REDES-VR (teclado y mouse)" o "REDES-VR (visor)".' 'Green'
    return 0
}

if ($MyInvocation.InvocationName -ne '.') {
    $codigo = 1
    try { $codigo = Invocar-Preparacion }
    catch { Decir "Error inesperado: $($_.Exception.Message)" 'Red' }
    if ($codigo -eq 3) {
        if ((Read-Host 'Reiniciar ahora? (s/n)') -match '^[sS]') { Restart-Computer }
    } else { Read-Host 'Pulsa Enter para cerrar' | Out-Null }
    exit $codigo
}
