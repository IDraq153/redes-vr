# REDES-VR - diagnostico en lenguaje claro. Guarda un informe y lo abre.
param([switch]$SinAbrir)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'comun.ps1')

function Obtener-Diagnostico {
    $l = New-Object Collections.Generic.List[string]
    $l.Add("REDES-VR $($script:Version) - diagnostico $(Get-Date -Format 's')")
    $ok = { param($b) if ($b) { '[OK]    ' } else { '[FALLA] ' } }
    $wsl = Probar-Wsl
    $l.Add((& $ok $wsl) + 'WSL instalado')
    $hay = $wsl -and (Probar-Distro)
    $l.Add((& $ok $hay) + "Distribucion propia '$($script:Distro)' (si falla: Preparar laboratorio)")
    $salud = Probar-Laboratorio
    $l.Add((& $ok $salud) + 'El laboratorio responde en 127.0.0.1:5000 (normal que falle si esta apagado)')
    if (-not $salud) {
        $ocupado = $false
        $c = New-Object Net.Sockets.TcpClient
        try { $c.Connect('127.0.0.1', 5000); $ocupado = $true } catch { $ocupado = $false } finally { $c.Close() }
        if ($ocupado) { $l.Add('[FALLA] Otro programa usa el puerto 5000: cierralo (o la otra distribucion que lo use).') }
    }
    $mem = Obtener-MemoriaWslGB
    if ($null -ne $mem) { $l.Add("Memoria usada ahora por WSL (todas las distribuciones): $mem GB") }
    if ($hay -and (@(Listar-Distros -EnMarcha) -contains $script:Distro)) {
        foreach ($p in @(@('Docker', @('docker', 'info', '--format', '{{.ServerVersion}}')),
                         @('Containerlab', @('containerlab', 'version')),
                         @('Contenedores', @('docker', 'ps', '--format', '{{.Names}} {{.Status}}')))) {
            $r = Ejecutar-EnDistro $p[1]
            $l.Add(''); $l.Add("--- $($p[0]) (codigo $($r.Codigo))"); $l.Add($r.Salida)
        }
    }
    foreach ($n in @('laboratorio.log', 'preparar.log')) {
        $f = Join-Path (Join-Path $script:Datos 'registros') $n
        if (Test-Path -LiteralPath $f) { $l.Add(''); $l.Add("--- ultimas lineas de $n"); $l.AddRange([string[]]@(Get-Content -LiteralPath $f -Tail 30 -Encoding UTF8)) }
    }
    return ($l -join "`r`n")
}

if ($MyInvocation.InvocationName -ne '.') {
    Asegurar-Carpetas
    $f = Join-Path (Join-Path $script:Datos 'registros') 'diagnostico.txt'
    Set-Content -LiteralPath $f -Value (Obtener-Diagnostico) -Encoding UTF8
    if (-not $SinAbrir) { Start-Process -FilePath 'notepad.exe' -ArgumentList ('"{0}"' -f $f) }
}
