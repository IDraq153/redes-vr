// =============================================================================
// CompilarPC.cs - REDES-VR (Fase 4)
// Menu: REDES-VR > Compilar app de PC (Windows)
// Compila DataCenter.unity como app de Windows (PCVR con Quest Link) en
// BUILD\REDES-VR.exe, en la raiz del repositorio. Con la plataforma activa en Windows (no cambia a Android).
// =============================================================================
#if UNITY_EDITOR
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

public static class CompilarPC
{
    const string DcScene = "Assets/Scenes/DataCenter.unity";

    [MenuItem("REDES-VR/Compilar app de PC (Windows)")]
    public static void Build()
    {
        if (EditorApplication.isPlaying) { EditorUtility.DisplayDialog("REDES-VR", "Sal del Play y vuelve a ejecutar.", "OK"); return; }
        if (!EditorSceneManager_SaveOk()) return;

        string root = Path.GetFullPath(Path.Combine(Application.dataPath, "..", ".."));   // raiz del repositorio
        string dir = Path.Combine(root, "BUILD");
        Directory.CreateDirectory(dir);
        string exe = Path.Combine(dir, "REDES-VR.exe");

        // La app de PC usa Mono: no hace falta instalar el modulo IL2CPP de Windows en Unity Hub.
        UnityEditor.Build.NamedBuildTarget nbt = UnityEditor.Build.NamedBuildTarget.Standalone;
        PlayerSettings.SetScriptingBackend(nbt, ScriptingImplementation.Mono2x);

        var opts = new BuildPlayerOptions
        {
            scenes = new[] { DcScene },
            locationPathName = exe,
            target = BuildTarget.StandaloneWindows64,
            options = BuildOptions.None
        };
        var report = BuildPipeline.BuildPlayer(opts);
        var s = report.summary;
        if (s.result == BuildResult.Succeeded)
            Debug.Log("[REDES-VR] Build de PC OK (" + (s.totalSize / 1048576) + " MB, " + (int)s.totalTime.TotalSeconds + " s): " + exe);
        else
            Debug.LogError("[REDES-VR] Build de PC fallo: " + s.result + " (errores: " + s.totalErrors + "). Mira la Consola.");
    }

    static bool EditorSceneManager_SaveOk() => UnityEditor.SceneManagement.EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo();
}
#endif
