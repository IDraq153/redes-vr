// REDES-VR-Lanzador.exe: abre los guiones de PowerShell sin ventanas negras.
// Lo compila crear-instalador.ps1 con el compilador de C# que trae Windows (C# 5).
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

[assembly: AssemblyTitle("REDES-VR")]
[assembly: AssemblyProduct("REDES-VR")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

static class Lanzador
{
    [STAThread]
    static int Main(string[] args)
    {
        string accion = args.Length > 0 ? args[0].ToLowerInvariant() : "abrir";
        string guion, extra = "";
        bool visible = false;
        switch (accion)
        {
            case "preparar": guion = "preparar.ps1"; visible = true; break;
            case "desinstalar": guion = "desinstalar.ps1"; extra = " -Portable -Preguntar"; break;
            case "abrir": case "jugar-pc": case "jugar-vr": case "encender": case "apagar": case "diagnostico": case "salir":
                guion = "bandeja.ps1"; extra = " -Accion " + accion; break;
            default: return 1;
        }
        string raiz = AppDomain.CurrentDomain.BaseDirectory;
        string ruta = Path.Combine(Path.Combine(raiz, "instalador"), guion);
        var info = new ProcessStartInfo("powershell.exe",
            "-NoProfile -ExecutionPolicy Bypass -File \"" + ruta + "\"" + extra);
        info.UseShellExecute = false;
        info.CreateNoWindow = !visible;
        info.WorkingDirectory = Path.GetTempPath();
        try { Process.Start(info); return 0; }
        catch (Exception e) { MessageBox.Show("No se pudo abrir PowerShell: " + e.Message, "REDES-VR"); return 1; }
    }
}
