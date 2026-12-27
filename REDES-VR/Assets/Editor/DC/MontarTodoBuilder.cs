// =============================================================================
// MontarTodoBuilder.cs  -  REDES-VR
// Menu: REDES-VR > DC > Montar TODO lo nuevo (dic 2026)   (DataCenter.unity abierta, sin Play)
// Ejecuta en orden MLS1, R2, monitoreo, realismo del DC, puertas/lector, ambiente sonoro y detalles/letreros (repetible). Un solo respaldo previo
// (Scenes/Respaldo/DataCenter_pre-montar-todo.unity; el realismo conserva ademas el suyo).
// Si un paso falla queda anotado y se sigue con los demas. Informe: Logs/montar_todo.txt
// El realismo se llama por reflexion: si RealismoDCBuilder.cs no esta en el proyecto, el paso se omite.
// =============================================================================
#if UNITY_EDITOR
using System;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class MontarTodoBuilder
{
    const string BackupScene = "Assets/Scenes/Respaldo/DataCenter_pre-montar-todo.unity";
    const string LogPath = "Logs/montar_todo.txt";

    [MenuItem("REDES-VR/DC/Montar TODO lo nuevo (dic 2026)", false, 100)]
    public static void Montar()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) { EditorUtility.DisplayDialog("Montar TODO", "Deten el Play primero.", "OK"); return; }
        var scene = EditorSceneManager.GetActiveScene();
        if (!scene.path.EndsWith("DataCenter.unity")) { EditorUtility.DisplayDialog("Montar TODO", "Abre Assets/Scenes/DataCenter.unity.", "OK"); return; }

        var log = new StringBuilder("Montar TODO lo nuevo  " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + scene.path + "\n");

        // Un solo respaldo, antes de tocar nada. Sin respaldo no se sigue.
        try
        {
            if (AssetDatabase.LoadAssetAtPath<SceneAsset>(BackupScene) == null)
            {
                SwitchSetup.EnsureFolder("Assets/Scenes/Respaldo");
                if (!EditorSceneManager.SaveScene(scene) || !AssetDatabase.CopyAsset(scene.path, BackupScene))
                    throw new IOException("no se pudo copiar " + scene.path);
                log.AppendLine("Respaldo: " + BackupScene);
            }
            else log.AppendLine("Respaldo ya existia (no se pisa): " + BackupScene);
        }
        catch (Exception e)
        {
            log.AppendLine("ERROR respaldo: " + e.Message + ". No se toco nada.");
            Escribir(log);
            EditorUtility.DisplayDialog("Montar TODO", "No se pudo respaldar. Revisa " + LogPath, "OK");
            return;
        }

        var resumen = new StringBuilder("Paso | Resultado\n-----|----------\n");
        string antes = Medir();
        Paso("1. MLS1", log, resumen, () => AulaMlsBuilder.Montar(log));
        Paso("2. Router R2", log, resumen, () => R2Builder.Activar(log));
        Paso("3. Monitoreo", log, resumen, () => MonitoreoBuilder.MontarEnEscena(log, false));
        Paso("4. Realismo DC", log, resumen, () => Realismo(log));
        Paso("5. Puertas y lector", log, resumen, () => PuertasBuilder.Configurar(log));
        Paso("6. Ambiente sonoro", log, resumen, () => AmbienteBuilder.Montar(log));
        // al final: comprueba los letreros contra lo que ya montaron los pasos anteriores (informe en detalles_montaje.txt)
        Paso("7. Detalles (recolocar)", log, resumen, DetallesBuilder.Recolocar);

        try
        {
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            AssetDatabase.SaveAssets();
        }
        catch (Exception e) { resumen.AppendLine("Guardar escena | FALLO (" + e.Message + ")"); }

        log.AppendLine().AppendLine("=== Resumen ===").Append(resumen);
        log.AppendLine("Escena antes:   " + antes);
        log.AppendLine("Escena despues: " + Medir());
        log.AppendLine("MLS1 se recreo: repite Modelos > M4c Switches v2 > 1. Aplicar.");
        log.AppendLine("Falta: Pulido > Iluminacion > 1. Preparar y 2. Hornear (antes: wsl --shutdown).");
        Escribir(log);
        EditorUtility.DisplayDialog("Montar TODO", resumen + "\nRevisa " + LogPath +
            ".\nDespues HORNEA: wsl --shutdown, Pulido > Iluminacion > 1. Preparar y 2. Hornear.", "OK");
    }

    // Renderers activos, materiales compartidos distintos y triangulos de toda la escena
    static string Medir()
    {
        int n = 0; long tris = 0;
        var mats = new System.Collections.Generic.HashSet<Material>();
        foreach (var r in UnityEngine.Object.FindObjectsByType<Renderer>(FindObjectsInactive.Exclude))
        {
            if (!r.enabled) continue;
            n++;
            foreach (var m in r.sharedMaterials) if (m != null) mats.Add(m);
            var mf = r.GetComponent<MeshFilter>();
            if (mf != null && mf.sharedMesh != null)
                for (int s = 0; s < mf.sharedMesh.subMeshCount; s++) tris += (long)mf.sharedMesh.GetIndexCount(s) / 3;
        }
        return $"{n} renderers, {mats.Count} materiales, {tris:N0} triangulos";
    }

    static void Paso(string nombre, StringBuilder log, StringBuilder resumen, Func<bool> accion)
    {
        log.AppendLine().AppendLine("=== " + nombre + " ===");
        try { resumen.AppendLine(nombre + (accion() ? " | OK" : " | FALLO (ver informe)")); }
        catch (Exception e)
        {
            var real = e is TargetInvocationException && e.InnerException != null ? e.InnerException : e;
            log.AppendLine("ERROR: " + real);
            resumen.AppendLine(nombre + " | FALLO (" + real.Message + ")");
            Debug.LogException(real);
        }
    }

    // RealismoDCBuilder.Colocar() no devuelve resultado: se lee su informe.
    static bool Realismo(StringBuilder log)
    {
        var tipo = Type.GetType("RealismoDCBuilder") ?? typeof(MontarTodoBuilder).Assembly.GetType("RealismoDCBuilder");
        var colocar = tipo?.GetMethod("Colocar", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
        if (colocar == null) { log.AppendLine("RealismoDCBuilder no esta en el proyecto: paso omitido."); return false; }

        const string informe = "Logs/realismo_dc.txt";
        var antes = File.Exists(informe) ? File.GetLastWriteTimeUtc(informe) : DateTime.MinValue;
        colocar.Invoke(null, null);
        if (!File.Exists(informe) || File.GetLastWriteTimeUtc(informe) == antes) { log.AppendLine("El realismo no escribio " + informe); return false; }
        var texto = File.ReadAllText(informe);
        log.Append(texto);
        return texto.Contains("Piezas colocadas:") && !texto.Contains("FALTA") && !texto.Contains("ERROR");
    }

    static void Escribir(StringBuilder log)
    {
        try { Directory.CreateDirectory("Logs"); File.WriteAllText(LogPath, log.ToString()); } catch (IOException) { }
        Debug.Log("[Montar TODO]\n" + log);
    }
}
#endif
