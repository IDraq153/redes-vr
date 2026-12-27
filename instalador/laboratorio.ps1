# REDES-VR - enciende o apaga el laboratorio sin mostrar ventanas.
#   laboratorio.ps1 -Accion encender | apagar | estado
# Codigos de salida: 0 bien, 1 fallo, 2 falta preparar el laboratorio.
param([ValidateSet('encender', 'apagar', 'estado', '')][string]$Accion = '')

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'comun.ps1')

# WSL apaga una distribucion sin procesos abiertos desde Windows: este proceso oculto la mantiene viva.
function Iniciar-Vigia {
    $reg = Leer-Json 'vigia.json'
    if ($reg) {
        $p = Get-Process -Id $reg.id -ErrorAction SilentlyContinue
        if ($p -and $p.ProcessName -eq 'wsl') { return }
    }
    $p = Start-Process -FilePath 'wsl.exe' -WindowStyle Hidden -PassThru `
        -ArgumentList (Unir-Argumentos @('-d', $script:Distro, '-u', 'root', '--exec', 'sleep', 'infinity'))
    Guardar-Json 'vigia.json' @{ id = $p.Id }
}

function Encender-Laboratorio([int]$Espera = 90) {
    if (Probar-Laboratorio) {
        # solo es el nuestro si nuestra distribucion esta en marcha (mirar ANTES de crear el vigia)
        if (-not (Probar-EnMarcha)) { Poner-Estado 'error' $script:PuertoOcupado; return 1 }
        Iniciar-Vigia
        Poner-Estado 'encendido'
        return 0
    }
    if (-not (Probar-Distro)) {
        Poner-Estado 'error' 'El laboratorio aun no esta preparado. Abre "Preparar laboratorio" en el menu Inicio.'
        return 2
    }
    Poner-Estado 'encendiendo'
    Iniciar-Vigia
    $r = Ejecutar-EnDistro @('bash', '/root/redes-vr/arrancar.sh')
    Escribir-Registro $r.Salida 'laboratorio.log'
    if ($r.Codigo -ne 0) {
        $motivo = 'No se pudo encender el laboratorio. Abre Diagnostico para ver el motivo.'
        if ($r.Salida -match 'No such file') { $motivo = 'Falta terminar la preparacion. Abre "Preparar laboratorio".' }
        elseif ($r.Salida -match 'docker no responde') { $motivo = 'Docker no responde. Reinicia Windows y vuelve a intentarlo.' }
        elseif ($r.Salida -match 'Address already in use') { $motivo = 'Puertos 5000-5002 ocupados: cierra el otro programa o distribucion.' }
        elseif ($r.Salida -match 'falta la imagen') { $motivo = 'Faltan piezas del laboratorio. Abre "Preparar laboratorio".' }
        Poner-Estado 'error' $motivo
        return 1
    }
    $reloj = [Diagnostics.Stopwatch]::StartNew()
    do {
        if (Probar-Laboratorio) { Poner-Estado 'encendido'; return 0 }
        Start-Sleep -Seconds 1
    } while ($reloj.Elapsed.TotalSeconds -lt $Espera)
    Poner-Estado 'error' 'El laboratorio arranco pero no responde. Apagalo, vuelve a encenderlo y, si sigue, abre Diagnostico.'
    return 1
}

# Para servicios y contenedores. Lo guardado con 'write' queda en /root/redes-vr/ios_state.
function Apagar-Laboratorio {
    if ((Probar-Distro) -and (@(Listar-Distros -EnMarcha) -contains $script:Distro)) {
        $r = Ejecutar-EnDistro @('bash', '/root/redes-vr/detener.sh', '--lab')
        Escribir-Registro $r.Salida 'laboratorio.log'
        # SOLO la distribucion propia; nunca 'wsl --shutdown'
        $t = Invocar-Wsl @('--terminate', $script:Distro)
        if ($t.Codigo -ne 0) {
            Escribir-Registro $t.Salida 'laboratorio.log'
            Poner-Estado 'error' 'No se pudo apagar el laboratorio. Reinicia Windows para liberarlo.'
            return 1
        }
    }
    Remove-Item -LiteralPath (Join-Path $script:Datos 'vigia.json') -Force -ErrorAction SilentlyContinue
    Poner-Estado 'apagado'
    return 0
}

if ($MyInvocation.InvocationName -ne '.' -and $Accion) {
    try {
        switch ($Accion) {
            'encender' { exit (Encender-Laboratorio) }
            'apagar' { exit (Apagar-Laboratorio) }
            'estado' { if (Probar-Laboratorio) { Write-Output 'encendido'; exit 0 } else { Write-Output 'apagado'; exit 1 } }
        }
    } catch {
        Escribir-Registro $_.Exception.Message 'laboratorio.log'
        Poner-Estado 'error' 'Ocurrio un error inesperado. Abre Diagnostico.'
        exit 1
    }
}
