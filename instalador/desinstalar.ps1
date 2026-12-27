# REDES-VR - apaga el laboratorio y quita lo creado. La distribucion propia se borra solo si se pide.
#   desinstalar.ps1 [-BorrarDistro] [-Portable] [-Preguntar]
param([switch]$BorrarDistro, [switch]$Portable, [switch]$Preguntar)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'comun.ps1')
. (Join-Path $PSScriptRoot 'laboratorio.ps1')

function Cerrar-Icono {
    $o = Join-Path $script:Datos 'ordenes'
    if (Test-Path -LiteralPath $o) { Set-Content -LiteralPath (Join-Path $o 'salir.txt') -Value 'salir'; Start-Sleep -Seconds 3 }
}

function Invocar-Desinstalacion([bool]$Borrar) {
    Cerrar-Icono
    try { Apagar-Laboratorio | Out-Null } catch { Escribir-Registro $_.Exception.Message }
    foreach ($k in @('Run', 'RunOnce')) {
        foreach ($n in @('REDES-VR', 'REDES-VR-preparar')) {
            Remove-ItemProperty -Path "HKCU:\Software\Microsoft\Windows\CurrentVersion\$k" -Name $n -ErrorAction SilentlyContinue
        }
    }
    if ($Borrar -and (Probar-Distro)) {
        if (Probar-DistroPropia) {
            $r = Invocar-Wsl @('--unregister', $script:Distro)
            if ($r.Codigo -ne 0) { Escribir-Registro "No se pudo borrar la distribucion: $($r.Salida)"; return 1 }
            Remove-Item -LiteralPath $script:Datos -Recurse -Force -ErrorAction SilentlyContinue
        } else { Escribir-Registro "La distribucion '$($script:Distro)' no la creo este programa: no se toca." }
    }
    return 0
}

if ($MyInvocation.InvocationName -ne '.') {
    if ($Preguntar) {
        Add-Type -AssemblyName System.Windows.Forms
        if ([Windows.Forms.MessageBox]::Show('Desinstalar REDES-VR?', 'REDES-VR', 'YesNo', 'Question') -ne 'Yes') { exit 0 }
        $BorrarDistro = [Windows.Forms.MessageBox]::Show("Borrar tambien la distribucion Linux propia '$($script:Distro)'?`nSe pierden las configuraciones guardadas con write. Ninguna otra se toca.", 'REDES-VR', 'YesNo', 'Warning', 'Button2') -eq 'Yes'
    }
    $codigo = Invocar-Desinstalacion ([bool]$BorrarDistro)
    if ($Portable) {
        Remove-Item -LiteralPath (Join-Path ([Environment]::GetFolderPath('Programs')) 'REDES-VR') -Recurse -Force -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath (Join-Path ([Environment]::GetFolderPath('Desktop')) 'REDES-VR (teclado y mouse).lnk') -Force -ErrorAction SilentlyContinue
        Remove-Item -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\REDES-VR' -Recurse -Force -ErrorAction SilentlyContinue
        # solo la carpeta donde instala instalar-portable.ps1
        $esperada = Join-Path $env:LOCALAPPDATA 'Programs\REDES-VR'
        if ($script:Raiz -eq $esperada) {
            Start-Process -FilePath 'cmd.exe' -WindowStyle Hidden -WorkingDirectory $env:TEMP -ArgumentList ('/c timeout /t 3 /nobreak >nul & rmdir /s /q "{0}"' -f $esperada)
        }
    }
    exit $codigo
}
