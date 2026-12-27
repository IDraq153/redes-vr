// =============================================================================
// R2Builder.cs  -  REDES-VR
// Menu: REDES-VR > DC > Activar R2   (DataCenter.unity abierta, sin Play). Idempotente.
// Convierte DC_Rediseno/Rack_A3_Lab/R2_reservado en un router real (mismo metodo que R1 y RA1):
// PortSocket R2/P01..P04 + CON, LEDs reales, collider de cuerpo, rotulo "R2", LabBridge R2 -> r2,
// patch cords DC_R2_01..02 (Carrito) y DC_R2_03 (repisa del rack del aula) y alcance de las consolas.
// Informe: Logs/r2_montaje.txt. Lo llaman tambien "Montar DC" y "Montar TODO".
// OJO: el nodo "r2" tiene que existir en el laboratorio WSL (containerlab + console_server).
// =============================================================================
#if UNITY_EDITOR
using System.IO;
using System.Linq;
using System.Text;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class R2Builder
{
    const string RootName = "DC_Rediseno";
    const string GroupName = "DC_R2";
    const string SharedMat = "Assets/Models/Materials/";
    const string BackupScene = "Assets/Scenes/Respaldo/DataCenter_pre-r2.unity";
    const string LogPath = "Logs/r2_montaje.txt";
    const float MargenCable = 0.5f;          // holgura sobre la distancia en linea recta
    const float ConsolaMax = 6f;             // mas alla, T1/T2 no llegan (otra sala)

    [MenuItem("REDES-VR/DC/Activar R2", false, 122)]
    public static void Menu()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) { EditorUtility.DisplayDialog("R2", "Deten el Play primero.", "OK"); return; }
        var scene = EditorSceneManager.GetActiveScene();
        if (!scene.path.EndsWith("DataCenter.unity")) { EditorUtility.DisplayDialog("R2", "Abre Assets/Scenes/DataCenter.unity.", "OK"); return; }
        var log = new StringBuilder("Activar R2  " + System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\n");
        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(BackupScene) == null)
        {
            SwitchSetup.EnsureFolder("Assets/Scenes/Respaldo");
            if (!EditorSceneManager.SaveScene(scene) || !AssetDatabase.CopyAsset(scene.path, BackupScene))
            { EditorUtility.DisplayDialog("R2", "No se pudo respaldar la escena. No se toco nada.", "OK"); return; }
            log.AppendLine("Respaldo: " + BackupScene);
        }
        bool ok = Activar(log);
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        AssetDatabase.SaveAssets();
        Directory.CreateDirectory("Logs");
        File.WriteAllText(LogPath, log.ToString());
        Debug.Log("[R2]\n" + log);
        EditorUtility.DisplayDialog("R2", (ok ? "R2 activo." : "Con fallos.") + " Revisa " + LogPath, "OK");
    }

    public static bool Activar(StringBuilder log)
    {
        var rootGo = GameObject.Find(RootName);
        var lab = rootGo != null ? rootGo.transform.Find("Rack_A3_Lab") : null;
        var r2 = lab != null ? lab.Find("R2") ?? lab.Find("R2_reservado") : null;
        if (r2 == null) { log.AppendLine("ERROR: no existe DC_Rediseno/Rack_A3_Lab/R2_reservado (ejecuta antes REDES-VR > Montar DC)"); return false; }
        var rack = GameObject.Find("/DataCenter")?.transform.Find("Racks/Rack_A3");
        Vector3 front = rack != null ? rack.forward : Vector3.right;
        r2.name = "R2";

        // El rotulo sale del router: si no, falsea los limites que usan SetupPorts y el collider
        var rotulo = lab.Find("Rotulo_R2") ?? r2.Find("Rotulo_R2");
        if (rotulo != null)
        {
            rotulo.SetParent(lab, true);
            GameObjectUtility.SetStaticEditorFlags(rotulo.gameObject, 0);
            var t = rotulo.GetComponent<TextMeshPro>();
            if (t != null) { t.text = "R2"; t.color = Color.white; EditorUtility.SetDirty(t); }
        }

        SwitchSetup.SetupPorts(r2.gameObject, "R2");
        var viejo = lab.Find("Router_Colision_R2");
        if (viejo != null) Object.DestroyImmediate(viejo.gameObject);
        SwitchSetup.AddBodyCollider(r2.gameObject, lab, front);
        var col = lab.Find("Switch_Colision");
        if (col != null) col.name = "Router_Colision_R2";

        var puertos = r2.GetComponentsInChildren<PortSocket>(true);
        int conLed = puertos.Count(p => p.portName != "CON" && p.led != null);
        bool puertosOk = puertos.Length == 5 && conLed == 4 && puertos.Any(p => p.portName == "CON");
        log.AppendLine($"R2: {puertos.Length} puertos ({string.Join(", ", puertos.Select(p => p.portName))}), {conLed} con LED" +
                       (puertosOk ? "" : "  AVISO: se esperaban P01..P04 (con LED) y CON"));

        LabBridgeSetup.Ensure();
        log.AppendLine("LabBridge: R2 -> r2 (el nodo r2 debe existir en el laboratorio WSL)");

        bool cordones = Cordones(rootGo.transform, log);
        bool consolas = Consolas(log);
        return puertosOk && cordones && consolas;
    }

    // ------------------------------------------------------------------ patch cords
    static bool Cordones(Transform root, StringBuilder log)
    {
        var old = root.Find(GroupName);
        if (old != null) Object.DestroyImmediate(old.gameObject);
        var g = new GameObject(GroupName).transform;
        g.SetParent(root, false);
        var boot = AssetDatabase.LoadAssetAtPath<Material>(SharedMat + "Bota_Naranja.mat");
        var cableMat = AssetDatabase.LoadAssetAtPath<Material>(SharedMat + "Cable_UTP.mat");
        if (boot == null || cableMat == null) log.AppendLine("AVISO: faltan Bota_Naranja.mat o Cable_UTP.mat");

        var cart = GameObject.Find("Carrito");
        int puestos = 0;
        if (cart != null)
        {
            var c = cart.transform;
            float topY = c.position.y + c.lossyScale.y * 0.5f + 0.03f;
            Quaternion rot = Quaternion.LookRotation(-c.forward, Vector3.up);
            var sitios = new System.Collections.Generic.List<Vector3>();
            foreach (float z in new[] { 0f, 0.04f, -0.14f, -0.05f, 0.09f })
                for (float x = -0.25f; x <= 0.251f; x += 0.05f)
                    sitios.Add(new Vector3(c.position.x, topY, c.position.z) + c.right * x + c.forward * z);
            string[] ids = { "DC_R2_01", "DC_R2_02" };
            foreach (var id in ids)
                if (Cordon(g, id, sitios, rot, false, boot, cableMat, 2.0f)) puestos++;
            log.AppendLine($"DC_R2_01 (R1 <-> R2) y DC_R2_02 (PPD/PP23 <-> R1/R2), 2,0 m: {puestos}/2 sobre el Carrito");
        }
        else log.AppendLine("AVISO: no encuentro el Carrito (ejecuta Montar DC)");

        // Lado aula del riser: RA1/P03 (Gi0/2) <-> PP/PP23
        var rk = GameObject.Find("Aula_RK05_A");
        if (rk != null)
        {
            Vector3 back = -rk.transform.forward; back.y = 0f; back.Normalize();
            Vector3 side = Vector3.Cross(Vector3.up, back);
            var sitios = new System.Collections.Generic.List<Vector3>();
            // primero la fila x = -5,04 (la de RK06), entre RK06 y el rollo de consola y pasado el rollo
            sitios.Add(rk.transform.position + back * 0.09f + side * 0.06f);
            sitios.Add(rk.transform.position + back * 0.09f + side * 0.15f);
            foreach (float k in new[] { 0.09f, 0.045f })
                for (float s = -0.3f; s <= 0.301f; s += 0.045f)
                    sitios.Add(rk.transform.position + back * k + side * s);
            if (Cordon(g, "DC_R2_03", sitios, rk.transform.rotation, true, boot, cableMat, 1.2f))
            { puestos++; log.AppendLine("DC_R2_03 (aula, RA1/P03 = Gi0/2 <-> PP/PP23), 1,2 m: en la repisa del rack del aula"); }
            else log.AppendLine("AVISO: sin hueco libre en la repisa del aula para DC_R2_03");
        }
        else log.AppendLine("AVISO: no encuentro Aula_RK05_A (Montar aula): sin DC_R2_03");
        return puestos == 3;
    }

    static bool Libre(Vector3 pos, Quaternion rot)
    {
        var hits = Physics.OverlapBox(pos + rot * new Vector3(0f, 0.001f, -0.024f), new Vector3(0.012f, 0.012f, 0.028f),
                                      rot, ~0, QueryTriggerInteraction.Ignore);
        return !hits.Any(h => h.GetComponentInParent<CableConnector>() != null);
    }

    // hay mueble (no otro conector) justo debajo del punto
    static bool Apoyado(Vector3 p) =>
        Physics.RaycastAll(p + Vector3.up * 0.02f, Vector3.down, 0.1f, ~0, QueryTriggerInteraction.Ignore)
               .Any(h => h.collider.GetComponentInParent<CableConnector>() == null);

    static bool Cordon(Transform g, string id, System.Collections.Generic.List<Vector3> sitios, Quaternion rot,
                       bool exigirApoyo, Material boot, Material cableMat, float largo)
    {
        var usados = new System.Collections.Generic.List<Vector3>();
        Physics.SyncTransforms();
        foreach (var p in sitios)
        {
            if (usados.Count == 2) break;
            if (usados.Count == 1 && Vector3.Distance(usados[0], p) < 0.049f) continue;
            if (!Libre(p, rot)) continue;
            if (exigirApoyo && !(Apoyado(p) && Apoyado(p + rot * new Vector3(0f, 0f, -0.024f))       // punta, centro
                                 && Apoyado(p + rot * new Vector3(0f, 0f, -0.047f)))) continue;          // y cola
            usados.Add(p);
        }
        if (usados.Count < 2) return false;
        var a = AulaBuilder.MakePlug(id + "_A", g, usados[0], rot, id, "A", boot);
        var b = AulaBuilder.MakePlug(id + "_B", g, usados[1], rot, id, "B", boot);
        var go = new GameObject("Cable_" + id);
        go.transform.SetParent(g, false);
        var lr = go.AddComponent<LineRenderer>();
        lr.widthMultiplier = 0.006f;
        lr.sharedMaterial = cableMat;
        lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        lr.receiveShadows = false;
        var cl = go.AddComponent<CableLineRenderer>();
        cl.anchorA = AulaImportSetup.Find(a, "Cable_Salida");
        cl.anchorB = AulaImportSetup.Find(b, "Cable_Salida");
        cl.cableLength = largo;
        Physics.SyncTransforms();
        return true;
    }

    // ------------------------------------------------------------------ consolas T1 / T2
    static bool Consolas(StringBuilder log)
    {
        var puertos = Object.FindObjectsByType<PortSocket>(FindObjectsInactive.Include);
        var cables = Object.FindObjectsByType<CableLineRenderer>(FindObjectsInactive.Include);
        bool ok = true;
        foreach (var (term, cableId) in new[] { ("TERM1", "Consola_1"), ("TERM2", "Consola_T2") })
        {
            var tp = puertos.FirstOrDefault(p => p.deviceId == term && p.portName == "CON");
            var cl = cables.FirstOrDefault(c => c.anchorA != null && c.anchorA.GetComponentInParent<CableConnector>() != null &&
                                               c.anchorA.GetComponentInParent<CableConnector>().cableId == cableId);
            if (tp == null || cl == null) { log.AppendLine($"AVISO consola: falta {term}/CON o el cable {cableId}"); ok = false; continue; }
            foreach (var dev in new[] { "R2", "MLS1" })
            {
                var dp = puertos.FirstOrDefault(p => p.deviceId == dev && p.portName == "CON");
                if (dp == null) { log.AppendLine($"AVISO consola: {dev}/CON no esta en la escena"); if (dev == "R2") ok = false; continue; }
                float dist = Vector3.Distance(tp.transform.position, dp.transform.position);
                if (dist + MargenCable > ConsolaMax)
                {
                    log.AppendLine($"INFO consola: {term} NO llega a {dev} (a {dist:0.0} m, otra sala). Usa la consola de la laptop PC01 (Consola_PC01).");
                    if (dev == "R2") ok = false;
                    continue;
                }
                float necesita = dist + MargenCable;
                if (cl.cableLength < necesita)
                {
                    float nuevo = Mathf.Ceil(necesita * 2f) / 2f;
                    log.AppendLine($"  {cableId}: {cl.cableLength:0.0} m -> {nuevo:0.0} m (para llegar a {dev})");
                    cl.cableLength = nuevo;
                    if (nuevo > 3f) { cl.useFloor = true; cl.floorY = 0f; }
                    EditorUtility.SetDirty(cl);
                }
                log.AppendLine($"  consola {term} -> {dev}: {dist:0.00} m, cable {cl.cableLength:0.0} m: OK");
            }
        }
        return ok;
    }
}
#endif
