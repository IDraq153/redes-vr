// =============================================================================
// CompilarPC.cs - REDES-VR
// Menu: REDES-VR > Compilar app de PC (Windows)
// Compila DataCenter.unity como app de Windows en BUILD\REDES-VR\app (raiz del repositorio), copia el
// laboratorio (WSL) y los guiones del instalador, y crea el ZIP y el instalador (crear-instalador.ps1).
// Menu: REDES-VR > Solo empaquetar (sin recompilar): limpia y vuelve a empaquetar lo ya compilado.
// Informe: Logs\compilar.txt (OK / FALLO y tamano). Con la plataforma activa en Windows.
// =============================================================================
#if UNITY_EDITOR
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using Debug = UnityEngine.Debug;

public static class CompilarPC
{
    const string DcScene = "Assets/Scenes/DataCenter.unity";
    const string IconoPng = "Assets/Editor/Icono/redes-vr.png";
    const string Version = "1.0.0";

    // LISTA EXPLICITA de lo que se publica: lo que no este aqui no entra, aunque exista en la carpeta.
    static readonly string[] ArchivosWsl =
    {
        "arrancar.sh", "bridge_api.py", "console_server.py", "detener.sh", "energia.py", "instalar-dc.sh",
        "ios_common/__init__.py", "ios_common/basic.py", "ios_common/cdp.py", "ios_common/commands.py",
        "ios_common/executors.py", "ios_common/l3cmds.py", "ios_common/l3proto.py", "ios_common/l3show.py",
        "ios_common/macaddr.py", "ios_common/netsvc.py", "ios_common/pager.py", "ios_common/parser.py",
        "ios_common/pipes.py", "ios_common/probe.py", "ios_common/session.py", "ios_common/store.py",
        "ios_common/sysfs.py", "ios_common/tests/__init__.py", "ios_common/tests/test_common.py",
        "ios_common/tests/test_fase7a_common.py", "ios_common/tests/test_l3proto.py", "ios_common/vty.py",
        "ios_router/__init__.py", "ios_router/__main__.py", "ios_router/acl.py", "ios_router/backend.py",
        "ios_router/commands.py", "ios_router/dhcp.py", "ios_router/extras.py", "ios_router/frr.py",
        "ios_router/hooks.py", "ios_router/interfaces.py", "ios_router/ipv4.py", "ios_router/nat.py",
        "ios_router/params.py", "ios_router/parser.py", "ios_router/probe.py", "ios_router/routing.py",
        "ios_router/session.py", "ios_router/show.py", "ios_router/state.py", "ios_router/tests/__init__.py",
        "ios_router/tests/real/netns_test.py", "ios_router/tests/real/ospf_hsrp_netns.py",
        "ios_router/tests/test_acl_nat_dhcp.py", "ios_router/tests/test_basic.py", "ios_router/tests/test_fase7a.py",
        "ios_router/tests/test_helper.py", "ios_router/tests/test_probe.py",
        "ios_router/tests/test_router_on_a_stick.py", "ios_router/tests/test_units.py", "ios_router/util.py",
        "ios_router/version.py", "ios_send.py", "ios_sim/__init__.py", "ios_sim/__main__.py", "ios_sim/backend.py",
        "ios_sim/basic.py", "ios_sim/commands.py", "ios_sim/commands_extra.py", "ios_sim/console_glue.py",
        "ios_sim/etherchannel.py", "ios_sim/interfaces.py", "ios_sim/l3.py", "ios_sim/parser.py",
        "ios_sim/portsec.py", "ios_sim/psec_lock.py", "ios_sim/session.py", "ios_sim/session_ec.py",
        "ios_sim/session_l3.py", "ios_sim/session_ops.py", "ios_sim/show.py", "ios_sim/state.py", "ios_sim/stp.py",
        "ios_sim/tests/__init__.py", "ios_sim/tests/fixtures/nft_psec.txt",
        "ios_sim/tests/fixtures/sysfs_br0_noraiz.txt", "ios_sim/tests/fixtures/sysfs_br0_raiz_bpduguard.txt",
        "ios_sim/tests/test_basic.py", "ios_sim/tests/test_ccna_session.py", "ios_sim/tests/test_fase7a_psec.py",
        "ios_sim/tests/test_fase7a_stp.py", "ios_sim/tests/test_l3_script.py", "ios_sim/tests/test_mls.py",
        "ios_sim/tests/test_psec_lock.py", "ios_sim/tests/test_stp_ec.py", "ios_sim/tests/test_units.py",
        "ios_sim/vlanlist.py", "kernel_check.py", "lab6/lab6-ros.sh", "lab6/ra1-ros.txt", "lab6/ra1-svc.txt",
        "lab6/svc-ros.sh", "lab6/sw2-ros.txt", "medir-ram.sh", "mls-lab/Dockerfile", "mls-lab/links.json",
        "mls-lab/mls-lab.clab.yml", "mls-lab/mls1.ios", "mls-lab/prueba-mls.sh", "mls-lab/sw1.ios", "pc-mac.sh",
        "pc_cmd/__init__.py", "pc_cmd/__main__.py", "pc_cmd/backend.py", "pc_cmd/parsers.py", "pc_cmd/session.py",
        "pc_cmd/sim.py", "pc_cmd/tests/__init__.py", "pc_cmd/tests/fixtures/ip_addr_all.txt",
        "pc_cmd/tests/fixtures/ip_addr_missing.txt", "pc_cmd/tests/fixtures/ip_addr_nocarrier.txt",
        "pc_cmd/tests/fixtures/ip_addr_noip.txt", "pc_cmd/tests/fixtures/ip_addr_up.txt",
        "pc_cmd/tests/fixtures/ip_neigh.txt", "pc_cmd/tests/fixtures/ip_neigh_dev.txt",
        "pc_cmd/tests/fixtures/ip_route.txt", "pc_cmd/tests/fixtures/ip_route_mgmt.txt",
        "pc_cmd/tests/fixtures/netstat.txt", "pc_cmd/tests/fixtures/nslookup_badopt.txt",
        "pc_cmd/tests/fixtures/nslookup_lab.txt", "pc_cmd/tests/fixtures/nslookup_nx.txt",
        "pc_cmd/tests/fixtures/nslookup_ok.txt", "pc_cmd/tests/fixtures/nslookup_old.txt",
        "pc_cmd/tests/fixtures/nslookup_timeout.txt", "pc_cmd/tests/fixtures/ping_bad.txt",
        "pc_cmd/tests/fixtures/ping_name_ok.txt", "pc_cmd/tests/fixtures/ping_ok.txt",
        "pc_cmd/tests/fixtures/ping_ok_slow.txt", "pc_cmd/tests/fixtures/ping_timeout.txt",
        "pc_cmd/tests/fixtures/ping_unreach.txt", "pc_cmd/tests/fixtures/traceroute_bad.txt",
        "pc_cmd/tests/fixtures/traceroute_hop1.txt", "pc_cmd/tests/fixtures/traceroute_hop2.txt",
        "pc_cmd/tests/fixtures/traceroute_star.txt", "pc_cmd/tests/fixtures/traceroute_unreach.txt",
        "pc_cmd/tests/fixtures/udhcpc_fail.txt", "pc_cmd/tests/fixtures/udhcpc_ok.txt", "pc_cmd/tests/test_pc_cmd.py",
        "pc_cmd/verificar_busybox.sh", "pc_cmd/windows.py", "preparar-distro.sh", "probar-dc.sh", "redes-vr.clab.yml",
        "reset_lab.py", "servicios/router/Dockerfile.v2", "servicios/server/Dockerfile",
        "servicios/server/dnsmasq-lab.conf", "servicios/server/srv-start.sh", "servicios/server/www/index.html",
        "srv1/dnsmasq-lab.conf", "srv1/srv-start.sh", "srv1/www/index.html", "srv2/servidor.sh", "srv2/srv2-start.sh",
        "srv2/www/index.html", "sw-bridge.sh", "sw-vlan.sh", "tests_console/__init__.py",
        "tests_console/raw_client.py", "tests_console/test_bridge_monitor.py", "tests_console/test_bridge_pcs.py",
        "tests_console/test_console_ios.py", "tests_console/test_console_pc.py", "tests_console/test_energia.py",
        "tests_console/test_remote_access.py", "tests_console/test_reset.py", "vlan-lab/Dockerfile",
        "vlan-lab/sw-vlan.sh", "vlan-lab/vlan-lab.clab.yml",
    };
    static readonly string[] ArchivosInstalador =
    {
        "Lanzador.cs", "bandeja.ps1", "comun.ps1", "crear-instalador.ps1", "desinstalar.ps1", "diagnostico.ps1",
        "instalar-portable.ps1", "laboratorio.ps1", "preparar.ps1", "redes-vr.ico", "redes-vr.iss"
    };

    [MenuItem("REDES-VR/Compilar app de PC (Windows)")]
    public static void Build()
    {
        if (EditorApplication.isPlaying) { EditorUtility.DisplayDialog("REDES-VR", "Sal del Play y vuelve a ejecutar.", "OK"); return; }
        if (!UnityEditor.SceneManagement.EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        ConInforme("Compilacion", Compilar);
    }

    [MenuItem("REDES-VR/Solo empaquetar (sin recompilar)")]
    public static void SoloEmpaquetar()
    {
        ConInforme("Empaquetado", informe =>
        {
            string root = Raiz(), paquete = Path.Combine(root, "BUILD", "REDES-VR");
            if (!File.Exists(Path.Combine(paquete, "app", "REDES-VR.exe")))
            {
                informe.AppendLine("FALLO: no hay una app compilada en " + paquete + ". Usa antes REDES-VR > Compilar app de PC (Windows).");
                return false;
            }
            informe.AppendLine("Solo empaquetado, con la app ya compilada en " + paquete);
            return LimpiarYEmpaquetar(root, paquete, informe);
        });
    }

    static string Raiz() => Path.GetFullPath(Path.Combine(Application.dataPath, "..", ".."));   // raiz del repositorio

    static void ConInforme(string que, Func<StringBuilder, bool> tarea)
    {
        var informe = new StringBuilder("REDES-VR " + Version + "  " + DateTime.Now.ToString("yyyy-MM-dd HH:mm") + "\n");
        bool bien = false;
        try { bien = tarea(informe); }
        catch (Exception e) { informe.AppendLine("FALLO: " + e.Message); Debug.LogException(e); }
        informe.AppendLine(bien ? "RESULTADO: OK" : "RESULTADO: FALLO");

        string log = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Logs", "compilar.txt"));
        Directory.CreateDirectory(Path.GetDirectoryName(log));
        File.WriteAllText(log, informe.ToString());
        if (bien) Debug.Log("[REDES-VR] " + que + " OK. " + log + "\n" + informe);
        else Debug.LogError("[REDES-VR] " + que + " con FALLO. " + log + "\n" + informe);
    }

    static bool Compilar(StringBuilder informe)
    {
        string root = Raiz();
        string fuentes = Path.Combine(root, "instalador"), wsl = Path.Combine(root, "WSL");
        if (!Directory.Exists(fuentes) || !Directory.Exists(wsl))
        {
            informe.AppendLine("FALLO: faltan las carpetas 'instalador' y 'WSL' junto a la carpeta del proyecto (" + root + ").");
            return false;
        }
        string paquete = Path.Combine(root, "BUILD", "REDES-VR");
        if (Directory.Exists(paquete)) Directory.Delete(paquete, true);       // solo la salida generada
        string app = Path.Combine(paquete, "app");
        Directory.CreateDirectory(app);
        string exe = Path.Combine(app, "REDES-VR.exe");

        // La muestra de manos no viene en el repositorio: sin ella las manos del visor salen vacias.
        if (!Directory.Exists(Path.Combine(Application.dataPath, "Samples", "XR Hands")))
        {
            informe.AppendLine("FALLO: falta la muestra de manos. Usa REDES-VR > Importar muestra de manos y vuelve a compilar.");
            return false;
        }
        Ajustar();
        var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            scenes = new[] { DcScene },
            locationPathName = exe,
            target = BuildTarget.StandaloneWindows64,
            options = BuildOptions.None
        });
        var s = report.summary;
        if (s.result != BuildResult.Succeeded)
        {
            informe.AppendLine("FALLO: la compilacion de Unity termino en " + s.result + " (errores: " + s.totalErrors + "). Mira la Consola.");
            return false;
        }

        // nada de simbolos ni informacion de depuracion en lo que se publica
        foreach (var d in Directory.GetDirectories(app))
            if (d.EndsWith("_DoNotShip", StringComparison.OrdinalIgnoreCase) || d.EndsWith("ShipItWithYourGame", StringComparison.OrdinalIgnoreCase))
                Directory.Delete(d, true);
        foreach (var f in Directory.GetFiles(app, "*.pdb", SearchOption.AllDirectories)) File.Delete(f);

        if (Directory.GetFiles(app, "UnityWebBrowser.Engine.Cef.exe", SearchOption.AllDirectories).Length == 0)
            informe.AppendLine("AVISO: no veo el motor del navegador (CEF) en la app: el proyector no funcionara.");

        string guiones = Path.Combine(paquete, "instalador");
        if (!Copiar(wsl, Path.Combine(paquete, "WSL"), ArchivosWsl, informe) ||
            !Copiar(fuentes, guiones, ArchivosInstalador, informe) ||
            !Copiar(fuentes, paquete, new[] { "Instalar.cmd", "requisitos.txt" }, informe) ||
            !Copiar(Path.Combine(root, "docs", "licencias"), Path.Combine(paquete, "docs", "licencias"),
                    new[] { "Inter-OFL.txt", "UniTask-MIT.txt", "Unity-Companion-License-AVISO.txt" }, informe)) return false;
        string cmd = Path.Combine(paquete, "Instalar.cmd");     // cmd.exe necesita CRLF
        File.WriteAllText(cmd, File.ReadAllText(cmd).Replace("\r\n", "\n").Replace("\n", "\r\n"), Encoding.ASCII);
        var licencias = new StringBuilder();
        foreach (var n in new[] { "LICENSE", "THIRD_PARTY.md" }) licencias.AppendLine(File.ReadAllText(Path.Combine(root, n))).AppendLine();
        File.WriteAllText(Path.Combine(paquete, "licencias.txt"), licencias.ToString(), new UTF8Encoding(true));

        // Unity copia entera StreamingAssets: hay que saber si hay algo ahi.
        if (Directory.Exists(Path.Combine(Application.dataPath, "StreamingAssets")))
            informe.AppendLine("AVISO: existe Assets/StreamingAssets y se copia entera a la app: revisa app\\REDES-VR_Data\\StreamingAssets.");
        long bytes = Directory.GetFiles(paquete, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
        informe.AppendLine("OK: app compilada en " + paquete + " (" + (bytes / 1048576) + " MB, " + (int)s.totalTime.TotalSeconds + " s)");
        return LimpiarYEmpaquetar(root, paquete, informe);
    }

    // Recorta las rutas de los .pdb, comprueba que no quede ninguna ruta tuya y crea ZIP, instalador y sumas.
    static bool LimpiarYEmpaquetar(string root, string paquete, StringBuilder informe)
    {
        var personales = new[] { Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), root };
        bool recortado = LimpiarRutasPdb.Carpeta(Path.Combine(paquete, "app"), personales, informe);
        bool limpio = SinRutasPersonales(paquete, root, informe) && recortado;
        bool empaquetado = Empaquetar(Path.Combine(root, "instalador", "crear-instalador.ps1"), paquete, informe);
        if (!limpio) informe.AppendLine("NO PUBLIQUES estos archivos hasta revisar lo de arriba.");
        return empaquetado && SumasLimpias(paquete, informe) && limpio;
    }

    // SHA256SUMS.txt se publica tal cual: solo lineas "hash  nombre", sin rutas ni mensajes.
    static bool SumasLimpias(string paquete, StringBuilder informe)
    {
        string f = Path.Combine(Path.GetDirectoryName(paquete), "SHA256SUMS.txt");
        var forma = new System.Text.RegularExpressions.Regex(@"^[0-9a-f]{64}  [^\\/:]+$");
        var lineas = File.Exists(f) ? File.ReadAllLines(f) : new string[0];
        if (lineas.Length > 0 && lineas.All(l => forma.IsMatch(l))) return true;
        informe.AppendLine("FALLO: SHA256SUMS.txt falta o tiene lineas que no son 'hash  nombre'. No lo publiques.");
        return false;
    }

    // Quedan guardados en ProjectSettings.
    static void Ajustar()
    {
        var nbt = NamedBuildTarget.Standalone;
        // La app de PC usa Mono: no hace falta instalar el modulo IL2CPP de Windows en Unity Hub.
        PlayerSettings.SetScriptingBackend(nbt, ScriptingImplementation.Mono2x);
        PlayerSettings.productName = "REDES-VR";
        PlayerSettings.bundleVersion = Version;
        PlayerSettings.fullScreenMode = FullScreenMode.FullScreenWindow;
        PlayerSettings.resizableWindow = true;
        PlayerSettings.allowFullscreenSwitch = true;       // Alt+Enter: ventana / pantalla completa
        PlayerSettings.forceSingleInstance = true;
        var icono = AssetDatabase.LoadAssetAtPath<Texture2D>(IconoPng);
        if (icono != null)
            PlayerSettings.SetIcons(nbt, Enumerable.Repeat(icono, PlayerSettings.GetIconSizes(nbt, IconKind.Any).Length).ToArray(), IconKind.Any);
    }

    static bool Copiar(string origen, string destino, string[] archivos, StringBuilder informe)
    {
        foreach (var relativo in archivos)
        {
            string de = Path.Combine(origen, relativo), a = Path.Combine(destino, relativo);
            if (!File.Exists(de)) { informe.AppendLine("FALLO: falta " + de); return false; }
            Directory.CreateDirectory(Path.GetDirectoryName(a));
            File.Copy(de, a, true);
        }
        return true;
    }

    // Busca en lo que se va a publicar (texto y binarios) tu carpeta de usuario o la ruta del proyecto.
    static bool SinRutasPersonales(string paquete, string root, StringBuilder informe)
    {
        var latin = Encoding.GetEncoding(28591);          // un caracter por byte
        var buscadas = new[] { Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), root }
            .Where(r => !string.IsNullOrEmpty(r) && r.Length > 3)
            .SelectMany(r => new[] { r.Replace('/', '\\'), r.Replace('\\', '/') })
            .Distinct()
            .SelectMany(r => new[] { latin.GetString(Encoding.UTF8.GetBytes(r)), latin.GetString(Encoding.Unicode.GetBytes(r)) })
            .ToArray();
        bool limpio = true;
        foreach (var f in Directory.GetFiles(paquete, "*", SearchOption.AllDirectories))
        {
            string texto = latin.GetString(File.ReadAllBytes(f));
            if (!buscadas.Any(b => texto.IndexOf(b, StringComparison.OrdinalIgnoreCase) >= 0)) continue;
            informe.AppendLine("REVISAR: contiene una ruta de tu PC: " + f.Substring(paquete.Length + 1));
            limpio = false;
        }
        return limpio;
    }

    static bool Empaquetar(string guion, string paquete, StringBuilder informe)
    {
        var info = new ProcessStartInfo("powershell.exe",
            "-NoProfile -ExecutionPolicy Bypass -File \"" + guion + "\" -Paquete \"" + paquete + "\"")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        EditorUtility.DisplayProgressBar("REDES-VR", "Creando el ZIP y el instalador...", 0.9f);
        try
        {
            using var p = Process.Start(info);
            var errores = p.StandardError.ReadToEndAsync();
            string salida = p.StandardOutput.ReadToEnd().TrimEnd();
            p.WaitForExit();
            // cada bloque en sus propias lineas, aunque el programa no termine la ultima
            if (salida.Length > 0) informe.AppendLine(salida);
            if (errores.Result.Trim().Length > 0) informe.AppendLine(errores.Result.Trim());
            return p.ExitCode == 0;
        }
        finally { EditorUtility.ClearProgressBar(); }
    }
}
#endif
