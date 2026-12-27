# REDES-VR - funciones comunes (Windows PowerShell 5.1, sin dependencias).
# Las usan preparar.ps1, laboratorio.ps1, bandeja.ps1, diagnostico.ps1 y desinstalar.ps1.

$script:Version   = '1.0.0'
$script:Distro    = 'REDES-VR'     # distribucion WSL PROPIA; nunca se toca ninguna otra
$script:Lista     = 'https://raw.githubusercontent.com/microsoft/WSL/master/distributions/DistributionInfo.json'
$script:UrlSalud  = 'http://127.0.0.1:5000/health'

$base = $env:LOCALAPPDATA
if (-not $base) { $base = [Environment]::GetFolderPath('LocalApplicationData') }
$script:Datos     = Join-Path $base 'REDES-VR'              # estado, registros, distribucion
$script:Raiz      = Split-Path -Parent $PSScriptRoot        # carpeta instalada
$env:WSL_UTF8 = '1'                                         # sin esto wsl.exe escribe en UTF-16
# y PowerShell 5.1 debe leerlo como UTF-8 (rutas de usuarios con tilde)
try { [Console]::OutputEncoding = New-Object Text.UTF8Encoding($false) } catch { Write-Verbose $_.Exception.Message }

function Asegurar-Carpetas {
    foreach ($d in @($script:Datos, (Join-Path $script:Datos 'registros'))) {
        if (-not (Test-Path -LiteralPath $d)) { New-Item -ItemType Directory -Force -Path $d | Out-Null }
    }
}

function Escribir-Registro([string]$Texto, [string]$Archivo = 'redes-vr.log') {
    Asegurar-Carpetas
    $ruta = Join-Path (Join-Path $script:Datos 'registros') $Archivo
    $linea = '{0}  {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $Texto
    try { Add-Content -LiteralPath $ruta -Value $linea -Encoding UTF8 } catch { Write-Verbose $_.Exception.Message }
}

function Leer-Json([string]$Nombre) {
    $ruta = Join-Path $script:Datos $Nombre
    if (-not (Test-Path -LiteralPath $ruta)) { return $null }
    try { return (Get-Content -LiteralPath $ruta -Raw -Encoding UTF8 | ConvertFrom-Json) } catch { return $null }
}

function Guardar-Json([string]$Nombre, $Objeto) {
    Asegurar-Carpetas
    $ruta = Join-Path $script:Datos $Nombre
    # Sin BOM y por sustitucion: el juego puede estar leyendo el archivo
    [IO.File]::WriteAllText("$ruta.tmp", ($Objeto | ConvertTo-Json -Compress), (New-Object Text.UTF8Encoding($false)))
    Move-Item -LiteralPath "$ruta.tmp" -Destination $ruta -Force
}

function Poner-Estado([string]$Estado, [string]$Detalle = '') {
    Guardar-Json 'estado.json' @{ estado = $Estado; detalle = $Detalle; hora = (Get-Date -Format 's') }
}

# ---------------------------------------------------------------- WSL
# Ejecuta wsl.exe y devuelve @{ Codigo; Salida }. No lanza excepciones por el codigo de salida.
function Invocar-Wsl([string[]]$Argumentos, [switch]$Mostrar) {
    $previo = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'      # en 5.1, stderr redirigido lanzaria con 'Stop'
    try {
        $salida = & 'wsl.exe' @Argumentos 2>&1 | ForEach-Object {
            $s = ([string]$_).Replace([string][char]0, '')
            if ($Mostrar) { Write-Host "   $s" -ForegroundColor DarkGray }      # pasos largos: que se vea el avance
            $s
        }
        return @{ Codigo = $LASTEXITCODE; Salida = (@($salida) -join "`n") }
    } catch {
        return @{ Codigo = -1; Salida = $_.Exception.Message }
    } finally { $ErrorActionPreference = $previo }
}

function Probar-Wsl {
    # 'wsl --version' solo existe en el WSL actual (el que admite --import de archivos .wsl)
    return ((Invocar-Wsl @('--version')).Codigo -eq 0)
}

function Listar-Distros([switch]$EnMarcha) {
    $a = @('--list', '--quiet')
    if ($EnMarcha) { $a = @('--list', '--running', '--quiet') }
    $r = Invocar-Wsl $a
    if ($r.Codigo -ne 0) { return @() }
    return @($r.Salida -split "`n" | ForEach-Object { $_.Trim() } | Where-Object { $_ })
}

function Probar-Distro { return (@(Listar-Distros) -contains $script:Distro) }

# Marca que solo tiene la distribucion creada por este programa.
function Probar-Marca {
    return ((Invocar-Wsl @('-d', $script:Distro, '-u', 'root', '--exec', 'test', '-f', '/etc/redes-vr')).Codigo -eq 0)
}

# Para BORRAR se exige las dos cosas: el registro de que la creamos y la marca dentro.
function Probar-DistroPropia {
    $reg = Leer-Json 'distro.json'
    if (-not ($reg -and $reg.creada -eq $script:Distro)) { return $false }
    return (Probar-Marca)
}

function Probar-EnMarcha { return (@(Listar-Distros -EnMarcha) -contains $script:Distro) }

# Las distribuciones comparten la red de WSL: un segundo Docker o el puerto 5000 pueden chocar.
function Obtener-OtrasEnMarcha { return @(Listar-Distros -EnMarcha | Where-Object { $_ -ne $script:Distro }) }

$script:PuertoOcupado = 'El puerto 5000 esta ocupado por otro programa u otra distribucion de WSL. Cierralo y vuelve a intentarlo.'

function Ejecutar-EnDistro([string[]]$Orden, [switch]$Mostrar) {
    return (Invocar-Wsl (@('-d', $script:Distro, '-u', 'root', '--exec') + $Orden) -Mostrar:$Mostrar)
}

function Convertir-Ruta([string]$Ruta) {
    $r = Ejecutar-EnDistro @('wslpath', '-a', ($Ruta -replace '\\', '/'))
    if ($r.Codigo -ne 0) { throw "No se pudo traducir la ruta '$Ruta' dentro de Linux: $($r.Salida)" }
    return $r.Salida.Trim()
}

# ---------------------------------------------------------------- laboratorio
function Probar-Laboratorio {
    try {
        $p = [Net.HttpWebRequest]::Create($script:UrlSalud)
        $p.Proxy = $null; $p.Timeout = 2000
        $resp = $p.GetResponse()
        try { $texto = (New-Object IO.StreamReader($resp.GetResponseStream())).ReadToEnd() } finally { $resp.Close() }
        return ($texto -match '"lab"\s*:\s*"redes-vr"')
    } catch { return $false }
}

# Memoria real de la maquina virtual de WSL (la comparten todas las distribuciones). $null = no esta.
function Obtener-MemoriaWslGB {
    $p = @(Get-Process -Name 'vmmemWSL', 'vmmem' -ErrorAction SilentlyContinue)
    if ($p.Count -eq 0) { return $null }
    return [Math]::Round((($p | Measure-Object -Property WorkingSet64 -Sum).Sum / 1GB), 1)
}

function Unir-Argumentos([string[]]$Argumentos) {
    return (($Argumentos | ForEach-Object { if ($_ -match '[\s"]') { '"' + ($_ -replace '"', '\"') + '"' } else { $_ } }) -join ' ')
}
