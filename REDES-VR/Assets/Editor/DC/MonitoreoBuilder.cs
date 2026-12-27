// =============================================================================
// MonitoreoBuilder.cs  -  REDES-VR (sala NOC)
// Menú: REDES-VR > DC > Montar monitoreo   (DataCenter.unity abierta, sin Play)
// Requiere antes "Montar DC" (crea Pantalla_Monitoreo / Monitor_UI).
// Idempotente: recrea la raíz "DC_Monitoreo" (MonitorClient + LedTrafico) y deja un
// solo MonitorPanel en Monitor_UI (desactiva el texto provisional, no lo borra).
// Si se vuelve a ejecutar "Montar DC", repetir este menú (Monitor_UI se recrea).
// Nada es estático: no hace falta re-hornear la iluminación.
// Respaldo (una vez): Assets/Scenes/Respaldo/DataCenter_pre-monitoreo.unity
// Informe: Logs/monitoreo_montaje.txt
// =============================================================================
#if UNITY_EDITOR
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class MonitoreoBuilder
{
    const string RootName = "DC_Monitoreo";
    const string BackupScene = "Assets/Scenes/Respaldo/DataCenter_pre-monitoreo.unity";
    const string LogPath = "Logs/monitoreo_montaje.txt";

    [MenuItem("REDES-VR/DC/Montar monitoreo", false, 121)]
    public static void Montar()
    {
        var scene = EditorSceneManager.GetActiveScene();
        if (EditorApplication.isPlayingOrWillChangePlaymode) { EditorUtility.DisplayDialog("Monitoreo", "Detén el Play primero.", "OK"); return; }
        if (!scene.path.EndsWith("DataCenter.unity")) { EditorUtility.DisplayDialog("Monitoreo", "Abre Assets/Scenes/DataCenter.unity.", "OK"); return; }

        var log = new StringBuilder();
        bool ok = MontarEnEscena(log, true);
        if (ok)
        {
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            AssetDatabase.SaveAssets();
        }
        Escribir(log);
        EditorUtility.DisplayDialog("Monitoreo", ok ? "Listo. Revisa " + LogPath : "Falta Monitor_UI: ejecuta antes REDES-VR > Montar DC.", "OK");
    }

    /// <summary>Monta en la escena abierta sin dialogos ni guardar (lo usa "Montar TODO lo nuevo").</summary>
    public static bool MontarEnEscena(StringBuilder log, bool conRespaldo)
    {
        var scene = EditorSceneManager.GetActiveScene();
        log.AppendLine("Montar monitoreo  " + System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));

        var canvas = Object.FindObjectsByType<Canvas>(FindObjectsInactive.Include).FirstOrDefault(c => c.name == "Monitor_UI");
        if (canvas == null)
        {
            log.AppendLine("ERROR: no existe Monitor_UI (ejecuta antes REDES-VR > Montar DC). No se tocó nada.");
            return false;
        }

        if (!conRespaldo) { }
        else if (AssetDatabase.LoadAssetAtPath<SceneAsset>(BackupScene) == null)
        {
            if (!AssetDatabase.IsValidFolder("Assets/Scenes/Respaldo")) AssetDatabase.CreateFolder("Assets/Scenes", "Respaldo");
            EditorSceneManager.SaveScene(scene);
            AssetDatabase.CopyAsset(scene.path, BackupScene);
            log.AppendLine("Respaldo: " + BackupScene);
        }
        else log.AppendLine("Respaldo ya existía (no se pisa): " + BackupScene);

        var bridge = LabBridgeSetup.Ensure();

        var old = GameObject.Find(RootName);
        if (old != null) Object.DestroyImmediate(old);
        var root = new GameObject(RootName);
        Undo.RegisterCreatedObjectUndo(root, "Montar monitoreo");

        var client = root.AddComponent<MonitorClient>();
        client.bridge = bridge;
        client.baseUrl = bridge.baseUrl;
        var leds = root.AddComponent<LedTrafico>();
        leds.client = client;
        leds.bridge = bridge;
        leds.ledAmbar = SwitchSetup.Emissive("LED_Ambar", new Color(1f, 0.55f, 0.02f), 3f);
        log.AppendLine($"{RootName}: MonitorClient ({client.baseUrl}, cada {client.intervalo} s) + LedTrafico (ámbar = LED_Ambar)");

        foreach (var p in canvas.GetComponents<MonitorPanel>()) Object.DestroyImmediate(p);
        var panel = canvas.gameObject.AddComponent<MonitorPanel>();
        panel.client = client;
        int apagados = 0;
        foreach (Transform c in canvas.transform)
            if (c.name == "Fondo" || c.name == "Texto") { c.gameObject.SetActive(false); apagados++; }
        var rt = (RectTransform)canvas.transform;
        log.AppendLine($"Monitor_UI: MonitorPanel añadido, {apagados} elementos provisionales desactivados, " +
                       $"tamaño {rt.sizeDelta.x}x{rt.sizeDelta.y}, escala {rt.lossyScale.x}");

        // LED que gobernará LedTrafico: solo PortSocket con LED y mapeados en LabBridge
        var porEquipo = new SortedDictionary<string, int>();
        var sinMapa = new SortedDictionary<string, int>();
        foreach (var p in Object.FindObjectsByType<PortSocket>(FindObjectsInactive.Exclude))
        {
            if (p.led == null || p.portName == "CON") continue;
            bool mapeado = bridge.devices.Any(d => string.Equals(d.deviceId, p.deviceId, System.StringComparison.OrdinalIgnoreCase));
            var t = mapeado ? porEquipo : sinMapa;
            t.TryGetValue(p.deviceId, out int n);
            t[p.deviceId] = n + 1;
        }
        log.AppendLine("LED reales: " + (porEquipo.Count == 0 ? "NINGUNO (!)" : string.Join(", ", porEquipo.Select(k => k.Key + "=" + k.Value))));
        if (sinMapa.Count > 0)
            log.AppendLine("Puertos con LED sin equipo en LabBridge (no se tocan): " + string.Join(", ", sinMapa.Select(k => k.Key + "=" + k.Value)));

        log.AppendLine();
        log.AppendLine("Qué debe verse en Play:");
        log.AppendLine(" 1. Pantalla: NOC, CONECTADO, reloj, tabla de equipos, enlaces, gráfico y eventos.");
        log.AppendLine(" 2. Sin bridge_api.py: SIN CONEXIÓN con reintento 2/4/8/16/30 s; al arrancarlo, vuelve sola.");
        log.AppendLine(" 3. Cable entre dos puertos: LED verde; con ping entre las PC parpadea; sin tráfico queda fijo.");
        log.AppendLine(" 4. shutdown en un puerto del switch: LED apagado y evento %LINK-5-CHANGED.");

        return true;
    }

    static void Escribir(StringBuilder log)
    {
        try { Directory.CreateDirectory("Logs"); File.WriteAllText(LogPath, log.ToString()); } catch (IOException) { }
        Debug.Log("[Monitoreo]\n" + log);
    }
}
#endif
