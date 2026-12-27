# REDES-VR - instalacion desde el ZIP (lo llama Instalar.cmd). Por usuario, sin administrador.
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'comun.ps1')

$origen = $script:Raiz
$destino = Join-Path $env:LOCALAPPDATA 'Programs\REDES-VR'
if (-not (Test-Path -LiteralPath (Join-Path $origen 'app\REDES-VR.exe'))) {
    Write-Host 'Primero EXTRAE el ZIP completo (clic derecho > Extraer todo) y abre Instalar.cmd desde la carpeta extraida.' -ForegroundColor Red
    Read-Host 'Pulsa Enter para cerrar' | Out-Null; exit 1
}
Write-Host "Se copiara REDES-VR $($script:Version) en $destino"
Get-Content -LiteralPath (Join-Path $origen 'requisitos.txt') -Encoding UTF8 | Write-Host
Write-Host "Licencias: $(Join-Path $origen 'licencias.txt')"
if ((Read-Host 'Continuar? (s/n)') -notmatch '^[sS]') { exit 0 }

if ($origen -ne $destino) {
    if (Test-Path -LiteralPath $destino) {
        $o = Join-Path $script:Datos 'ordenes'
        if (Test-Path -LiteralPath $o) { Set-Content -LiteralPath (Join-Path $o 'salir.txt') -Value 'salir'; Start-Sleep -Seconds 3 }
        Remove-Item -LiteralPath $destino -Recurse -Force
    }
    New-Item -ItemType Directory -Force -Path $destino | Out-Null
    Get-ChildItem -LiteralPath $origen -Force | ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $destino -Recurse -Force }
}

$lanzador = Join-Path $destino 'REDES-VR-Lanzador.exe'
$menu = Join-Path ([Environment]::GetFolderPath('Programs')) 'REDES-VR'
New-Item -ItemType Directory -Force -Path $menu | Out-Null
$shell = New-Object -ComObject WScript.Shell
function Crear-Acceso([string]$Carpeta, [string]$Nombre, [string]$Argumento) {
    $a = $shell.CreateShortcut((Join-Path $Carpeta "$Nombre.lnk"))
    $a.TargetPath = $lanzador; $a.Arguments = $Argumento; $a.WorkingDirectory = $destino
    $a.Save()
}
Crear-Acceso $menu 'REDES-VR (teclado y mouse)' 'jugar-pc'
Crear-Acceso $menu 'REDES-VR (visor)' 'jugar-vr'
Crear-Acceso $menu 'Apagar laboratorio' 'apagar'
Crear-Acceso $menu 'Preparar laboratorio' 'preparar'
Crear-Acceso $menu 'Diagnostico de REDES-VR' 'diagnostico'
Crear-Acceso $menu 'Desinstalar REDES-VR' 'desinstalar'
Crear-Acceso ([Environment]::GetFolderPath('Desktop')) 'REDES-VR (teclado y mouse)' 'jugar-pc'

$clave = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\REDES-VR'
New-Item -Path $clave -Force | Out-Null
foreach ($p in @{ DisplayName = 'REDES-VR'; DisplayVersion = $script:Version; Publisher = 'draq'; InstallLocation = $destino
                  DisplayIcon = $lanzador; UninstallString = ('"{0}" desinstalar' -f $lanzador) }.GetEnumerator()) {
    New-ItemProperty -Path $clave -Name $p.Key -Value $p.Value -PropertyType String -Force | Out-Null
}
Write-Host 'Instalado. Accesos en el menu Inicio > REDES-VR.' -ForegroundColor Green
if ((Read-Host 'Preparar el laboratorio ahora? (s/n)') -match '^[sS]') { Start-Process -FilePath $lanzador -ArgumentList 'preparar' }
