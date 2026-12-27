# REDES-VR - (para quien publica) empaqueta BUILD\REDES-VR en ZIP y, si hay Inno Setup, en instalador.
# Lo llama el menu REDES-VR > Compilar app de PC (Windows).
param([string]$Paquete = (Join-Path (Split-Path -Parent $PSScriptRoot) 'BUILD\REDES-VR'))
$ErrorActionPreference = 'Stop'
$version = '1.0.0'
$Paquete = [IO.Path]::GetFullPath($Paquete)
$salida = Split-Path -Parent $Paquete
$zip = Join-Path $salida "REDES-VR-$version-portatil.zip"
$instalador = Join-Path $salida "REDES-VR-$version-instalador.exe"
$archivoSumas = Join-Path $salida 'SHA256SUMS.txt'
foreach ($viejo in @($archivoSumas, $zip, $instalador)) {      # no dejar nada de una compilacion anterior
    if (Test-Path -LiteralPath $viejo) { Remove-Item -LiteralPath $viejo -Force }
}
if (-not (Test-Path -LiteralPath (Join-Path $Paquete 'app\REDES-VR.exe'))) { Write-Output "FALLO: no esta la app compilada en $Paquete"; exit 1 }

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) { Write-Output "FALLO: no encuentro el compilador de C# de Windows ($csc)"; exit 1 }
$exe = Join-Path $Paquete 'REDES-VR-Lanzador.exe'
& $csc /nologo /target:winexe /optimize+ /platform:anycpu "/out:$exe" "/win32icon:$(Join-Path $Paquete 'instalador\redes-vr.ico')" /reference:System.Windows.Forms.dll (Join-Path $Paquete 'instalador\Lanzador.cs')
if ($LASTEXITCODE -ne 0) { Write-Output 'FALLO: no compilo el lanzador'; exit 1 }

$hechos = @()
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($Paquete, $zip, 'Optimal', $false)
$hechos += $zip

$iscc = @((Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
          (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe'),
          (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')) | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if ($iscc) {
    # se guarda lo que escribe: deja mensajes sin salto de linea; solo interesa si falla
    $mensajes = & $iscc /Q "/DOrigen=$Paquete" "/DSalida=$salida" (Join-Path $Paquete 'instalador\redes-vr.iss')
    if ($LASTEXITCODE -ne 0) { $mensajes | Write-Output; Write-Output 'FALLO: Inno Setup no pudo crear el instalador'; exit 1 }
    $hechos += $instalador
} else {
    Write-Output 'AVISO: no esta Inno Setup 6 (winget install -e --id JRSoftware.InnoSetup). Solo se creo el ZIP.'
}

# Los mensajes van fuera de $sumas: el archivo solo lleva lineas "hash  nombre".
$sumas = @()
foreach ($f in $hechos) {
    $i = Get-Item -LiteralPath $f
    Write-Output ('OK: {0}  ({1:N0} MB)' -f $f, ($i.Length / 1MB))
    if ($i.Length -ge 2GB) { Write-Output 'AVISO: supera 2 GB, GitHub Releases no lo acepta.' }
    $sumas += '{0}  {1}' -f (Get-FileHash -LiteralPath $f -Algorithm SHA256).Hash.ToLowerInvariant(), $i.Name
}
Set-Content -LiteralPath $archivoSumas -Value $sumas -Encoding Ascii
Write-Output "SHA-256 en $archivoSumas"
