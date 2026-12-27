; REDES-VR - instalador (Inno Setup 6.3 o posterior). Lo compila crear-instalador.ps1.
#define Version "1.0.0"
#ifndef Origen
  #define Origen "..\BUILD\REDES-VR"
#endif
#ifndef Salida
  #define Salida "..\BUILD"
#endif

[Setup]
AppId={{7B0E2C54-9E1F-4B7A-A1D3-5E8C6F2A9D10}
AppName=REDES-VR
AppVersion={#Version}
AppPublisher=draq
AppPublisherURL=https://github.com/IDraq153/redes-vr
DefaultDirName={localappdata}\Programs\REDES-VR
DisableDirPage=yes
DefaultGroupName=REDES-VR
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.22000
LicenseFile={#Origen}\licencias.txt
InfoBeforeFile={#Origen}\requisitos.txt
OutputDir={#Salida}
OutputBaseFilename=REDES-VR-{#Version}-instalador
SetupIconFile={#Origen}\instalador\redes-vr.ico
UninstallDisplayIcon={app}\REDES-VR-Lanzador.exe
Compression=lzma2
SolidCompression=yes
WizardStyle=modern

[Languages]
Name: "es"; MessagesFile: "compiler:Languages\Spanish.isl"

[Tasks]
Name: "escritorio"; Description: "Crear un acceso directo en el escritorio"

[InstallDelete]
Type: filesandordirs; Name: "{app}\app"
Type: filesandordirs; Name: "{app}\WSL"

[Files]
Source: "{#Origen}\*"; DestDir: "{app}"; Excludes: "Instalar.cmd"; Flags: recursesubdirs createallsubdirs ignoreversion

[Icons]
Name: "{group}\REDES-VR (teclado y mouse)"; Filename: "{app}\REDES-VR-Lanzador.exe"; Parameters: "jugar-pc"
Name: "{group}\REDES-VR (visor)"; Filename: "{app}\REDES-VR-Lanzador.exe"; Parameters: "jugar-vr"
Name: "{group}\Apagar laboratorio"; Filename: "{app}\REDES-VR-Lanzador.exe"; Parameters: "apagar"
Name: "{group}\Preparar laboratorio"; Filename: "{app}\REDES-VR-Lanzador.exe"; Parameters: "preparar"
Name: "{group}\Diagnóstico de REDES-VR"; Filename: "{app}\REDES-VR-Lanzador.exe"; Parameters: "diagnostico"
Name: "{group}\Desinstalar REDES-VR"; Filename: "{uninstallexe}"
Name: "{userdesktop}\REDES-VR (teclado y mouse)"; Filename: "{app}\REDES-VR-Lanzador.exe"; Parameters: "jugar-pc"; Tasks: escritorio

[Run]
Filename: "{app}\REDES-VR-Lanzador.exe"; Parameters: "preparar"; Description: "Preparar el laboratorio ahora (necesario la primera vez)"; Flags: postinstall nowait skipifsilent

[Code]
function EjecutarGuion(const Guion, Extra: String): Boolean;
var
  Codigo: Integer;
begin
  Result := Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'), '-NoProfile -ExecutionPolicy Bypass -File "' + ExpandConstant('{app}\instalador\') + Guion + '"' + Extra,
    '', SW_HIDE, ewWaitUntilTerminated, Codigo) and (Codigo = 0);
end;

{ Antes de actualizar: cerrar el icono y apagar el laboratorio }
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if FileExists(ExpandConstant('{app}\instalador\desinstalar.ps1')) then
    EjecutarGuion('desinstalar.ps1', '');
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Extra: String;
begin
  if CurUninstallStep <> usUninstall then exit;
  Extra := '';
  if not UninstallSilent then
    if MsgBox('¿Borrar también la distribución Linux propia "REDES-VR"?' + #13#10 +
              'Se pierden las configuraciones guardadas con write. Ninguna otra distribución se toca.',
              mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
      Extra := ' -BorrarDistro';
  if not EjecutarGuion('desinstalar.ps1', Extra) then
    if not UninstallSilent then
      MsgBox('No se pudo apagar o borrar el laboratorio. Puedes borrarlo tú con: wsl --unregister REDES-VR', mbInformation, MB_OK);
end;
