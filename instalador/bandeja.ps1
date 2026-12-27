# REDES-VR - icono junto al reloj: estado del laboratorio, jugar, encender, apagar.
#   bandeja.ps1 -Accion abrir | jugar-pc | jugar-vr | encender | apagar | diagnostico | salir
# Una sola instancia: las siguientes dejan su orden en una carpeta y terminan.
param([ValidateSet('abrir', 'jugar-pc', 'jugar-vr', 'encender', 'apagar', 'diagnostico', 'salir')][string]$Accion = 'abrir')

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'comun.ps1')
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Asegurar-Carpetas
$ordenes = Join-Path $script:Datos 'ordenes'
New-Item -ItemType Directory -Force -Path $ordenes | Out-Null

function Dejar-Orden([string]$Nombre) {
    Set-Content -LiteralPath (Join-Path $ordenes ([Guid]::NewGuid().ToString('N') + '.txt')) -Value $Nombre
}

$nuevo = $false
$candado = New-Object Threading.Mutex($true, 'Local\REDES-VR-bandeja', [ref]$nuevo)
if (-not $nuevo) { if ($Accion -ne 'abrir') { Dejar-Orden $Accion }; exit 0 }
Get-ChildItem -LiteralPath $ordenes -Filter *.txt | Remove-Item -Force
if ($Accion -eq 'salir') { exit 0 }
[Windows.Forms.Application]::EnableVisualStyles()

# ---------------------------------------------------------------- estado
$script:estado = 'apagado'
$script:detalle = ''
$script:tarea = $null          # proceso oculto de laboratorio.ps1
$script:queHace = ''
$script:juego = $null
$script:jugarDespues = ''
$script:salirDespues = $false
$script:vuelta = 0
$script:preguntando = $false

$textos = @{ apagado = 'Laboratorio apagado'; encendiendo = 'Encendiendo el laboratorio...'
             encendido = 'Laboratorio encendido'; error = 'Error en el laboratorio'; apagando = 'Apagando el laboratorio...' }
$colores = @{ apagado = 'Gray'; encendiendo = 'Goldenrod'; encendido = 'LimeGreen'; error = 'Red'; apagando = 'Goldenrod' }

$iconos = @{}
foreach ($k in $colores.Keys) {
    $bmp = New-Object Drawing.Bitmap 32, 32
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.FillEllipse((New-Object Drawing.SolidBrush ([Drawing.Color]::FromName($colores[$k]))), 3, 3, 26, 26)
    $g.DrawEllipse((New-Object Drawing.Pen ([Drawing.Color]::White), 2), 3, 3, 26, 26)
    $g.Dispose()
    $iconos[$k] = [Drawing.Icon]::FromHandle($bmp.GetHicon())
}

$icono = New-Object Windows.Forms.NotifyIcon
$menu = New-Object Windows.Forms.ContextMenuStrip
function Nuevo-Item([string]$Texto, [scriptblock]$AlPulsar) {
    $i = New-Object Windows.Forms.ToolStripMenuItem $Texto
    if ($AlPulsar) { $i.add_Click($AlPulsar) }
    [void]$menu.Items.Add($i)
    return $i
}

function Avisar([string]$Texto, [string]$Tipo = 'Info') {
    $icono.ShowBalloonTip(8000, 'REDES-VR', $Texto, [Windows.Forms.ToolTipIcon]$Tipo)
}

function Poner-Vista([string]$Nuevo, [string]$Detalle = '') {
    $script:estado = $Nuevo
    $script:detalle = $Detalle
    $icono.Icon = $iconos[$Nuevo]
    $icono.Text = "REDES-VR: $($textos[$Nuevo])"
    $itemEstado.Text = $textos[$Nuevo]
    $ocupado = $null -ne $script:tarea
    $itemEncender.Enabled = (-not $ocupado) -and $Nuevo -ne 'encendido'
    $itemApagar.Enabled = (-not $ocupado) -and $Nuevo -ne 'apagado'
}

function Iniciar-Oculto([string]$Guion, [string[]]$Extra) {
    $a = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $PSScriptRoot $Guion)) + $Extra
    return (Start-Process -FilePath 'powershell.exe' -ArgumentList (Unir-Argumentos $a) -WindowStyle Hidden -PassThru)
}

function Pedir-Encender {
    if ($script:tarea -or $script:preguntando -or $script:estado -eq 'encendido') { return }
    $otras = @(Obtener-OtrasEnMarcha)
    if ($otras.Count -gt 0) {
        $script:preguntando = $true
        $r = [Windows.Forms.MessageBox]::Show("Tienes otras distribuciones de WSL en marcha: $($otras -join ', ').`nComparten la red: un segundo Docker puede interferir.`n`nEncender el laboratorio de todos modos?", 'REDES-VR', 'YesNo', 'Warning', 'Button2')
        $script:preguntando = $false
        if ($r -ne [Windows.Forms.DialogResult]::Yes) { $script:jugarDespues = ''; return }
    }
    Avisar 'Encendiendo el laboratorio... puede tardar unos segundos.'
    Guardar-Json 'estado.json' @{ estado = 'encendiendo'; detalle = ''; hora = (Get-Date -Format 's') }
    $script:queHace = 'encender'
    $script:tarea = Iniciar-Oculto 'laboratorio.ps1' @('-Accion', 'encender')
    $null = $script:tarea.Handle          # sin esto ExitCode puede llegar vacio en 5.1
    Poner-Vista 'encendiendo'
}

function Pedir-Apagar {
    if ($script:tarea) { return }
    $script:queHace = 'apagar'
    $script:jugarDespues = ''
    $script:tarea = Iniciar-Oculto 'laboratorio.ps1' @('-Accion', 'apagar')
    $null = $script:tarea.Handle
    Poner-Vista 'apagando'
}

function Abrir-Juego([string]$Modo) {
    if ($script:juego -and -not $script:juego.HasExited) { Avisar 'El juego ya esta abierto.'; return }
    $exe = Join-Path $script:Raiz 'app\REDES-VR.exe'
    if (-not (Test-Path -LiteralPath $exe)) { Avisar 'No encuentro el juego. Vuelve a instalar REDES-VR.' 'Error'; return }
    $arg = '-vr'
    if ($Modo -eq 'pc') { $arg = '-pc' }
    $script:juego = Start-Process -FilePath $exe -ArgumentList $arg -PassThru
}

function Pedir-Jugar([string]$Modo) {
    if ($script:estado -eq 'encendido') { Abrir-Juego $Modo; return }
    $script:jugarDespues = $Modo
    Pedir-Encender
}

function Abrir-Diagnostico { Iniciar-Oculto 'diagnostico.ps1' @() | Out-Null }

# Al cerrar el juego. Devuelve $true si hay que apagar.
function Preguntar-Apagar {
    $pref = Leer-Json 'preferencias.json'
    if ($pref -and $pref.alCerrar -eq 'apagar') { return $true }
    if ($pref -and $pref.alCerrar -eq 'dejar') { return $false }
    $f = New-Object Windows.Forms.Form
    $f.Text = 'REDES-VR'; $f.ClientSize = New-Object Drawing.Size(420, 140)
    $f.StartPosition = 'CenterScreen'; $f.FormBorderStyle = 'FixedDialog'; $f.MaximizeBox = $false; $f.MinimizeBox = $false; $f.TopMost = $true
    $t = New-Object Windows.Forms.Label
    $t.Text = 'Apagar tambien el laboratorio? (lo guardado con "write" se conserva)'
    $t.SetBounds(16, 16, 390, 40)
    $c = New-Object Windows.Forms.CheckBox
    $c.Text = 'Recordar mi respuesta'; $c.SetBounds(16, 60, 250, 24)
    $si = New-Object Windows.Forms.Button
    $si.Text = 'Apagar'; $si.DialogResult = 'Yes'; $si.SetBounds(200, 96, 100, 30)
    $no = New-Object Windows.Forms.Button
    $no.Text = 'Dejar encendido'; $no.DialogResult = 'No'; $no.SetBounds(308, 96, 100, 30)
    $f.Controls.AddRange(@($t, $c, $si, $no))
    $f.AcceptButton = $si
    $apagar = $f.ShowDialog() -eq [Windows.Forms.DialogResult]::Yes
    if ($c.Checked) {
        $v = 'dejar'
        if ($apagar) { $v = 'apagar' }
        Guardar-Json 'preferencias.json' @{ alCerrar = $v }
    }
    $f.Dispose()
    return $apagar
}

function Salir-Icono { $icono.Visible = $false; [Windows.Forms.Application]::Exit() }

# ---------------------------------------------------------------- menu
$itemEstado = Nuevo-Item 'Laboratorio apagado' $null
$itemEstado.Enabled = $false
$itemMemoria = Nuevo-Item '' $null
$itemMemoria.Enabled = $false
[void]$menu.Items.Add((New-Object Windows.Forms.ToolStripSeparator))
$null = Nuevo-Item 'Jugar con teclado y mouse' { Pedir-Jugar 'pc' }
$null = Nuevo-Item 'Jugar con visor' { Pedir-Jugar 'vr' }
$itemEncender = Nuevo-Item 'Encender laboratorio' { Pedir-Encender }
$itemApagar = Nuevo-Item 'Apagar laboratorio' { Pedir-Apagar }
$null = Nuevo-Item 'Diagnostico' { Abrir-Diagnostico }
[void]$menu.Items.Add((New-Object Windows.Forms.ToolStripSeparator))
$null = Nuevo-Item 'Volver a preguntar al cerrar el juego' { Remove-Item -LiteralPath (Join-Path $script:Datos 'preferencias.json') -Force -ErrorAction SilentlyContinue }
$claveRun = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$itemInicio = Nuevo-Item 'Mostrar este icono al iniciar Windows' {
    if ($itemInicio.Checked) { Remove-ItemProperty -Path $claveRun -Name 'REDES-VR' -ErrorAction SilentlyContinue }
    else { New-ItemProperty -Path $claveRun -Name 'REDES-VR' -Value ('"{0}" abrir' -f (Join-Path $script:Raiz 'REDES-VR-Lanzador.exe')) -PropertyType String -Force | Out-Null }
    $itemInicio.Checked = -not $itemInicio.Checked
}
$itemInicio.Checked = $null -ne (Get-ItemProperty -Path $claveRun -Name 'REDES-VR' -ErrorAction SilentlyContinue)
$null = Nuevo-Item 'Salir' {
    if ($script:estado -eq 'encendido') {
        $r = [Windows.Forms.MessageBox]::Show('El laboratorio sigue encendido. Apagarlo antes de salir?', 'REDES-VR', 'YesNoCancel', 'Question')
        if ($r -eq 'Cancel') { return }
        if ($r -eq 'Yes') { $script:salirDespues = $true; Pedir-Apagar; return }
    }
    Salir-Icono
}
$menu.add_Opening({
    $m = Obtener-MemoriaWslGB
    if ($null -eq $m) { $itemMemoria.Text = 'WSL no esta usando memoria' }
    else { $itemMemoria.Text = "Memoria de WSL (todo Linux): $m GB" }
})
$icono.ContextMenuStrip = $menu
$icono.add_DoubleClick({ Avisar "$($textos[$script:estado]). Clic derecho para ver las opciones." })
$icono.add_BalloonTipClicked({ if ($script:estado -eq 'error') { Abrir-Diagnostico } })

# ---------------------------------------------------------------- reloj
function Procesar-Vuelta {
    $script:vuelta++
    if ($script:tarea -and $script:tarea.HasExited) {
        $codigo = $script:tarea.ExitCode
        $hizo = $script:queHace
        $script:tarea = $null
        $info = Leer-Json 'estado.json'
        if ($codigo -ne 0) {
            $motivo = 'No se pudo completar la operacion.'
            if ($info -and $info.detalle) { $motivo = $info.detalle }
            $script:jugarDespues = ''; $script:salirDespues = $false
            Poner-Vista 'error' $motivo
            Avisar "$motivo Pulsa este aviso, o icono de REDES-VR > Diagnostico." 'Error'
        } elseif ($hizo -eq 'encender') {
            Poner-Vista 'encendido'
            Avisar 'Laboratorio encendido. Para apagarlo: icono de REDES-VR junto al reloj > Apagar laboratorio.'
            if ($script:jugarDespues) { $m = $script:jugarDespues; $script:jugarDespues = ''; Abrir-Juego $m }
        } else {
            Poner-Vista 'apagado'
            Avisar 'Laboratorio apagado, memoria liberada (Windows puede tardar un minuto en recuperarla).'
            if ($script:salirDespues) { Salir-Icono; return }
            if ($script:jugarDespues) { Pedir-Encender }
        }
    }
    if ($script:juego -and $script:juego.HasExited) {
        $script:juego = $null
        if ($script:estado -eq 'encendido' -and (Preguntar-Apagar)) { Pedir-Apagar }
    }
    # cada 5 s: detecta cambios hechos por fuera (ya estaba encendido, se apago Windows Linux, etc.)
    if (-not $script:tarea -and ($script:vuelta % 5) -eq 1) {
        $vivo = Probar-Laboratorio
        if ($vivo -and -not (Probar-EnMarcha)) {
            # responde otro: no es nuestro laboratorio
            if ($script:detalle -ne $script:PuertoOcupado) {
                Poner-Vista 'error' $script:PuertoOcupado
                Poner-Estado 'error' $script:PuertoOcupado
                Avisar $script:PuertoOcupado 'Error'
            }
        }
        elseif ($vivo -and $script:estado -ne 'encendido') { Poner-Vista 'encendido'; Poner-Estado 'encendido' }
        elseif (-not $vivo -and ($script:estado -eq 'encendido' -or $script:detalle -eq $script:PuertoOcupado)) { Poner-Vista 'apagado'; Poner-Estado 'apagado' }
    }
    foreach ($f in @(Get-ChildItem -LiteralPath $ordenes -Filter *.txt)) {
        $o = ([string](Get-Content -LiteralPath $f.FullName -TotalCount 1)).Trim()
        Remove-Item -LiteralPath $f.FullName -Force
        switch ($o) {
            'jugar-pc' { Pedir-Jugar 'pc' }
            'jugar-vr' { Pedir-Jugar 'vr' }
            'encender' { Pedir-Encender }
            'apagar' { Pedir-Apagar }
            'diagnostico' { Abrir-Diagnostico }
            'salir' { Salir-Icono }
        }
    }
}

$reloj = New-Object Windows.Forms.Timer
$reloj.Interval = 1000
$reloj.add_Tick({
    $reloj.Stop()            # los dialogos no deben reentrar
    try { Procesar-Vuelta } catch { Escribir-Registro "bandeja: $($_.Exception.Message)" }
    finally { $reloj.Start() }
})

Poner-Vista 'apagado'
$icono.Visible = $true
if ($Accion -ne 'abrir') { Dejar-Orden $Accion }
else { Avisar 'REDES-VR esta junto al reloj. Clic derecho en el icono (puede estar en la flecha ^).' }
$reloj.Start()
try { [Windows.Forms.Application]::Run() }
finally { $reloj.Stop(); $icono.Visible = $false; $icono.Dispose(); $candado.Dispose() }
