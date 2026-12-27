// =============================================================================
// AulaMlsBuilder.cs  -  REDES-VR (switch capa 3 MLS1, Catalyst 3560-24)
// Menu: REDES-VR > Aula > Montar MLS1   (DataCenter.unity abierta, sin Play)
// Tambien lo llama "Montar aula" (AulaBuilder) despues de montar el rack, y "Montar TODO lo nuevo".
//
// Idempotente: borra y recrea SOLO la raiz "Aula_MLS". No mueve nada existente.
//  - Switch_1U reutilizado en la U libre justo debajo de RA1 (rotulo "MLS1 · 3560").
//  - MLS1/P01..P24 + SFP1..SFP2 + CON con el mismo metodo que SW2 (SwitchSetup.SetupPorts:
//    SphereCollider + SmartSocketInteractor + PortSocket + LED). SFP3/SFP4 del modelo quedan sin puerto
//    (el nodo mls1 solo tiene eth1..eth26).
//  - LabBridge: MLS1 -> mls1 (P0n -> ethN, SFPn -> eth(24+n)). Consola: cable Consola_PC01 + F3, igual que SW2.
//  - 3 patch cords naranjas Aula_RK07..RK09 en la repisa del rack (SW2 <-> MLS1 troncal y EtherChannel).
// Informe: Logs/mls_montaje.txt
// =============================================================================
#if UNITY_EDITOR
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class AulaMlsBuilder
{
    public const string RootName = "Aula_MLS";
    public const string DeviceId = "MLS1";
    const string Node = "mls1";
    const string SharedMat = "Assets/Models/Materials/";
    const string BackupScene = "Assets/Scenes/Respaldo/DataCenter_pre-mls.unity";
    const string LogPath = "Logs/mls_montaje.txt";
    const float Gap = 0.002f;                  // separacion con RA1 (como RA1 con SW2)
    const float CordLength = 1.2f;             // igual que Aula_RK01..06

    [MenuItem("REDES-VR/Aula/Montar MLS1", false, 206)]
    public static void Menu()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) { EditorUtility.DisplayDialog("MLS1", "Deten el Play primero.", "OK"); return; }
        var scene = EditorSceneManager.GetActiveScene();
        if (!scene.path.EndsWith("DataCenter.unity")) { EditorUtility.DisplayDialog("MLS1", "Abre Assets/Scenes/DataCenter.unity.", "OK"); return; }

        var log = new StringBuilder("Montar MLS1  " + System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + scene.path + "\n");
        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(BackupScene) == null)
        {
            SwitchSetup.EnsureFolder("Assets/Scenes/Respaldo");
            EditorSceneManager.SaveScene(scene);
            AssetDatabase.CopyAsset(scene.path, BackupScene);
            log.AppendLine("Respaldo: " + BackupScene);
        }
        else log.AppendLine("Respaldo ya existia (no se pisa): " + BackupScene);

        bool ok = Montar(log);
        if (ok)
        {
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            AssetDatabase.SaveAssets();
        }
        Escribir(log);
        EditorUtility.DisplayDialog("MLS1", (ok ? "Listo. " : "No se pudo. ") + "Revisa " + LogPath +
            (ok ? ".\nDespues: Pulido > Iluminacion > 1. Preparar y 2. Hornear." : "."), "OK");
    }

    /// <summary>Monta MLS1 en la escena abierta (sin guardar ni dialogos). False = no se toco la raiz.</summary>
    public static bool Montar(StringBuilder log)
    {
        log.AppendLine("--- MLS1 (3560) en el rack del aula ---");
        var content = GameObject.Find("Aula_Lab/Aula_Contenido");
        var sw2 = content != null ? content.transform.Find("Rack_Aula/Switch_SW2") : null;
        var ra1 = content != null ? content.transform.Find("Rack_Aula/Router_RA1") : null;
        var repisa = content != null ? content.transform.Find("Rack_Aula/Repisa_Cables") : null;
        if (sw2 == null || ra1 == null || repisa == null)
        {
            log.AppendLine("ERROR: falta Aula_Lab/Aula_Contenido/Rack_Aula (Switch_SW2, Router_RA1, Repisa_Cables). Ejecuta antes REDES-VR > Montar aula. No se toco nada.");
            return false;
        }
        if (AssetDatabase.LoadAssetAtPath<GameObject>(SwitchSetup.SwitchFbx) == null)
        {
            log.AppendLine("ERROR: falta " + SwitchSetup.SwitchFbx);
            return false;
        }

        // Frente del rack: del centro de SW2 hacia sus puertos (eje dominante, en planta).
        Bounds swB = SwitchSetup.RenderBounds(sw2.gameObject);
        var socks = SwitchSetup.GetSockets(sw2.gameObject);
        Vector3 c = Vector3.zero;
        foreach (var s in socks) c += s.position;
        if (socks.Count == 0) { log.AppendLine("ERROR: Switch_SW2 sin Socket_*"); return false; }
        Vector3 d = c / socks.Count - swB.center;
        Vector3 front = Mathf.Abs(d.x) > Mathf.Abs(d.z) ? new Vector3(Mathf.Sign(d.x), 0f, 0f) : new Vector3(0f, 0f, Mathf.Sign(d.z));

        var old = GameObject.Find(RootName);
        if (old != null) Object.DestroyImmediate(old);
        var root = new GameObject(RootName).transform;
        Undo.RegisterCreatedObjectUndo(root.gameObject, "Montar MLS1");

        // ---------------------------------------------------- switch en la U libre bajo RA1
        var holder = new GameObject("Switch_MLS1").transform;
        holder.SetParent(root, false);
        var sw = SwitchSetup.Instantiate(holder);
        sw.name = "Switch_1U";
        Bounds raB = SwitchSetup.RenderBounds(ra1.gameObject);
        Vector3 frontPoint = swB.center + front * Mathf.Abs(Vector3.Dot(swB.extents, front));
        SwitchSetup.OrientAndPlace(sw, front, frontPoint);
        Bounds b = SwitchSetup.RenderBounds(sw);
        sw.transform.position += Vector3.up * ((raB.min.y - Gap) - b.max.y);
        b = SwitchSetup.RenderBounds(sw);

        SwitchSetup.SetupPorts(sw, DeviceId);
        QuitarPuertosSobrantes(sw);
        SwitchSetup.AddBodyCollider(sw, holder, front);

        var puertos = sw.GetComponentsInChildren<PortSocket>(true);
        log.AppendLine($"U usada: bajo RA1 (RA1 {raB.min.y:0.000}..{raB.max.y:0.000} m; MLS1 {b.min.y:0.000}..{b.max.y:0.000} m; SW2 {swB.min.y:0.000}..{swB.max.y:0.000} m). " +
                       "Encima van patch panel, organizador, SW2 y RA1 sin huecos (paso ~45 mm).");
        log.AppendLine($"MLS1: {puertos.Length} puertos (P01..P24, SFP1..2, CON): {string.Join(" ", puertos.Select(p => p.portName))}");
        if (puertos.Length != 27) log.AppendLine("AVISO: se esperaban 27 puertos.");

        ComprobarHueco(b, root, log);
        Rotulo(holder, b, front, log);

        // ---------------------------------------------------- patch cords en la repisa
        Cordones(content.transform, root, log);

        int st = 0;
        foreach (var r in holder.GetComponentsInChildren<MeshRenderer>(true))
        {
            if (r.name.StartsWith("LED_") || r.GetComponent<TextMeshPro>() != null) continue;
            GameObjectUtility.SetStaticEditorFlags(r.gameObject, StaticEditorFlags.BatchingStatic);
            st++;
        }
        log.AppendLine($"Batching Static: {st} renderers.");

        // ---------------------------------------------------- LabBridge y tiempos
        var lb = LabBridgeSetup.Ensure();
        if (!lb.devices.Any(x => string.Equals(x.deviceId, DeviceId, System.StringComparison.OrdinalIgnoreCase)))
        {
            lb.devices.Add(new LabBridge.DeviceMap { deviceId = DeviceId, node = Node });
            EditorUtility.SetDirty(lb);
        }
        log.AppendLine("LabBridge: " + string.Join(", ", lb.devices.Select(x => x.deviceId + "->" + x.node)));
        AjustarTiempos(log);
        log.AppendLine("Consola: cable celeste Consola_PC01 de PC01/CON a MLS1/CON; F3 en la laptop abre 'mls1 - consola'.");
        return true;
    }

    /// <summary>Minimos de espera (tambien en valores ya guardados en la escena).</summary>
    public static void AjustarTiempos(StringBuilder log)
    {
        var lb = Object.FindAnyObjectByType<LabBridge>();
        if (lb != null && lb.timeoutSeconds < 25f) { lb.timeoutSeconds = 25f; EditorUtility.SetDirty(lb); }
        int n = 0;
        foreach (var ld in Object.FindObjectsByType<LaptopDesktop>(FindObjectsInactive.Include))
        {
            if (ld.dhcpTimeout < 20f) { ld.dhcpTimeout = 20f; EditorUtility.SetDirty(ld); }
            n++;
        }
        log.AppendLine($"Tiempos: LabBridge.timeoutSeconds = {(lb != null ? lb.timeoutSeconds.ToString("0") : "?")} s; dhcpTimeout >= 20 s en {n} LaptopDesktop.");
    }

    // ======================================================================
    static void QuitarPuertosSobrantes(GameObject sw)
    {
        foreach (var p in sw.GetComponentsInChildren<PortSocket>(true))
        {
            if (p.portName != "SFP3" && p.portName != "SFP4") continue;
            var go = p.gameObject;
            Object.DestroyImmediate(p);                                        // antes: requiere el interactor
            var sock = go.GetComponent<UnityEngine.XR.Interaction.Toolkit.Interactors.XRSocketInteractor>();
            if (sock != null) Object.DestroyImmediate(sock);
            var col = go.GetComponent<SphereCollider>();
            if (col != null) Object.DestroyImmediate(col);
        }
    }

    // Solo informa: que otras mallas cruzan el hueco (rieles del gabinete, cables visuales...).
    static void ComprobarHueco(Bounds b, Transform root, StringBuilder log)
    {
        var caja = b;
        caja.Expand(-0.006f);
        var hits = new List<string>();
        foreach (var r in Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Exclude))
            if (!r.transform.IsChildOf(root) && r.bounds.Intersects(caja)) hits.Add(r.name);
        log.AppendLine("Mallas cuya caja cruza el hueco (revisar a ojo; el gabinete y los cables visuales son normales): " +
                       (hits.Count == 0 ? "ninguna" : string.Join(", ", hits.Distinct().Take(12))));
    }

    static void Rotulo(Transform holder, Bounds b, Vector3 front, StringBuilder log)
    {
        float prof = Mathf.Abs(Vector3.Dot(b.extents, front));
        Vector3 pos = new Vector3(b.center.x, b.min.y - 0.012f, b.center.z) + front * (prof + 0.002f);
        var lab = new GameObject("Rotulo_MLS1", typeof(TextMeshPro));
        lab.transform.SetParent(holder, false);
        lab.transform.position = pos;
        lab.transform.rotation = Quaternion.LookRotation(-front, Vector3.up);
        var t = lab.GetComponent<TextMeshPro>();
        t.text = "MLS1 \u00b7 3560";
        t.fontSize = 0.18f;
        t.alignment = TextAlignmentOptions.Center;
        t.color = new Color(0.92f, 0.94f, 0.96f);
        t.rectTransform.sizeDelta = new Vector2(0.30f, 0.020f);
        log.AppendLine($"Rotulo 'MLS1 · 3560' en {V(pos)}.");
    }

    // Coordenadas Blender del aula (como AulaBuilder): Unity local = (-Bx, Bz, -By) respecto de Aula_Contenido.
    static Vector3 Bl(float x, float y, float z) => new Vector3(-x, z, -y);

    static void Cordones(Transform content, Transform root, StringBuilder log)
    {
        var boot = AssetDatabase.LoadAssetAtPath<Material>(SharedMat + "Bota_Naranja.mat");
        var cableMat = AssetDatabase.LoadAssetAtPath<Material>(SharedMat + "Cable_UTP.mat");
        var tubo = AssetDatabase.LoadAssetAtPath<Material>(SharedMat + "Cable_Tubular.mat");
        if (boot == null || cableMat == null) log.AppendLine("AVISO: faltan Bota_Naranja.mat o Cable_UTP.mat");
        var g = new GameObject("Patch_Cords_MLS").transform;
        g.SetParent(root, false);
        var rot = Quaternion.LookRotation(content.TransformDirection(Bl(0f, -1f, 0f)), Vector3.up);
        // Repisa x 3,50..4,00. Fila y = 2,54 (detras de RK01..05), libre en x 3,83..3,98
        // (RK06 esta en x 3,50..3,55 y el rollo de consola en x 3,73..3,80).
        for (int i = 0; i < 3; i++)
        {
            string id = "Aula_RK" + (7 + i).ToString("00");
            float x = 3.98f - i * 0.06f;
            var a = AulaBuilder.MakePlug(id + "_A", g, content.TransformPoint(Bl(x, 2.54f, 1.0175f)), rot, id, "A", boot);
            var bb = AulaBuilder.MakePlug(id + "_B", g, content.TransformPoint(Bl(x - 0.03f, 2.54f, 1.0175f)), rot, id, "B", boot);
            var go = new GameObject("Cable_" + id);
            go.transform.SetParent(g, false);
            var lr = go.AddComponent<LineRenderer>();
            lr.widthMultiplier = 0.006f;
            lr.sharedMaterial = cableMat;
            lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            lr.receiveShadows = false;
            var cl = go.AddComponent<CableLineRenderer>();
            cl.anchorA = AulaBuilder.Find(a, "Cable_Salida");
            cl.anchorB = AulaBuilder.Find(bb, "Cable_Salida");
            cl.cableLength = CordLength;
            if (tubo != null) go.AddComponent<CableTubular>().material = tubo;   // si no, se auto-instala en Play
        }
        log.AppendLine($"Patch cords Aula_RK07..RK09 ({CordLength:0.0} m) en la repisa del rack.");
    }

    static string V(Vector3 v) => $"({v.x:0.000}; {v.y:0.000}; {v.z:0.000})";

    static void Escribir(StringBuilder log)
    {
        try { Directory.CreateDirectory("Logs"); File.WriteAllText(LogPath, log.ToString()); } catch (IOException) { }
        Debug.Log("[MLS1]\n" + log);
    }
}
#endif
