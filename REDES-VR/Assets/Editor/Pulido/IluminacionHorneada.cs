// =============================================================================
// IluminacionHorneada.cs  -  REDES-VR (pulido 2a: iluminacion horneada DC + pasillo + aula)
// Menus (escena abierta = DataCenter.unity, sin Play):
//   REDES-VR > Pulido > Iluminacion > 1. Preparar (sin hornear)   idempotente
//   REDES-VR > Pulido > Iluminacion > 2. Hornear
//   REDES-VR > Pulido > Iluminacion > 3. Borrar horneado
// 1) Respaldo (escena, URP, Lighting, .meta de FBX) -> Lighting Settings propio
//    (Assets/Settings/Iluminacion/REDES-VR_Iluminacion.lighting, copia de la plantilla: GPU, 20 texel/m,
//    no direccional, AO, 2 rebotes) -> UV2 en los FBX que no la tienen -> flags Contribute GI solo a lo
//    estatico (dinamicos: cables/conectores, puerta del rack, teclado del aula, proyector, LEDs, UI, rig)
//    -> objetos chicos reciben luz por probes -> luces Baked con sombras suaves -> luminarias emisivas
//    horneadas (Luz_LED) -> light probes y reflection probes (caja) por sala -> URP: box projection.
// 2) Lightmapping.BakeAsync; al terminar escribe tamanos en Logs/iluminacion_horneado.txt.
// Nada en runtime: solo editor. Informe del paso 1: Logs/iluminacion_preparar.txt
// =============================================================================
#if UNITY_EDITOR
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

public static class IluminacionHorneada
{
    const string LightingDir = "Assets/Settings/Iluminacion";
    const string LightingPath = LightingDir + "/REDES-VR_Iluminacion.lighting";
    const string PlantillaLighting = "Assets/VRTemplateAssets/Graphics/Template Lighting Settings.lighting";
    const string UrpPath = "Assets/Settings/Project Configuration/Performance URP Config.asset";
    const string BackupScene = "Assets/Scenes/Respaldo/DataCenter_pre-iluminacion.unity";
    const string BackupDir = "_Archivo_scripts/pre-iluminacion";
    const string LedMat = "Assets/Models/Materials/Luz_LED.mat";
    const string RaizProbes = "Iluminacion_Probes";
    const float TexelPorMetro = 20f, Chico = 0.2f, Mediano = 0.6f;

    // ------------------------------------------------------------------ 1. Preparar
    [MenuItem("REDES-VR/Pulido/Iluminacion/1. Preparar (sin hornear)", false, 330)]
    public static void Preparar()
    {
        if (!Comprobar(out var scene)) return;
        var log = new StringBuilder();
        log.AppendLine("Iluminacion - Preparar  " + System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + scene.path);

        Respaldo(scene, log);
        ConfigLighting(log);
        Urp(log);

        // Renderers candidatos (activos, MeshRenderer con malla)
        var rs = Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Exclude)
                       .Where(r => r.GetComponent<MeshFilter>() != null && r.GetComponent<MeshFilter>().sharedMesh != null).ToList();

        // UV2 para lo estatico que no la tenga (FBX). Se reimportan una vez.
        var importers = new HashSet<string>();
        foreach (var r in rs)
        {
            if (!Estatico(r)) continue;
            var m = r.GetComponent<MeshFilter>().sharedMesh;
            if (m.HasVertexAttribute(VertexAttribute.TexCoord1)) continue;
            string p = AssetDatabase.GetAssetPath(m);
            if (AssetImporter.GetAtPath(p) is ModelImporter mi && !mi.generateSecondaryUV) importers.Add(p);
        }
        foreach (var p in importers)
        {
            File.Copy(p + ".meta", Path.Combine(BackupDir, Path.GetFileName(p) + ".meta"), true);
            var mi = (ModelImporter)AssetImporter.GetAtPath(p);
            mi.generateSecondaryUV = true;
            mi.SaveAndReimport();
        }
        log.AppendLine($"UV2 (Generate Lightmap UVs) activado y reimportado: {importers.Count} FBX: {string.Join(", ", importers.Select(Path.GetFileNameWithoutExtension))}");

        // Almacen: quitar el ancla provisional de probes (la sala pasa a usar sus propios probes)
        foreach (var r in Object.FindObjectsByType<Renderer>(FindObjectsInactive.Include))
            if (r.probeAnchor != null && r.probeAnchor.name == AlmacenBuilder.AnclaProvisional) { r.probeAnchor = null; EditorUtility.SetDirty(r); }

        // Flags y modo de GI por renderer
        int gi = 0, mapa = 0, probes = 0, din = 0, quitado = 0;
        var porRaiz = new Dictionary<string, int>();
        foreach (var r in rs)
        {
            var go = r.gameObject;
            var f = GameObjectUtility.GetStaticEditorFlags(go);
            if (!Estatico(r))
            {
                if ((f & (StaticEditorFlags.ContributeGI | StaticEditorFlags.ReflectionProbeStatic)) != 0)
                {
                    GameObjectUtility.SetStaticEditorFlags(go, f & ~(StaticEditorFlags.ContributeGI | StaticEditorFlags.ReflectionProbeStatic));
                    quitado++;
                }
                din++;
                continue;
            }
            GameObjectUtility.SetStaticEditorFlags(go, f | StaticEditorFlags.ContributeGI | StaticEditorFlags.ReflectionProbeStatic | StaticEditorFlags.BatchingStatic);
            gi++;
            string raiz = r.transform.root.name; porRaiz[raiz] = porRaiz.TryGetValue(raiz, out var k) ? k + 1 : 1;

            float dim = r.bounds.size.magnitude;
            bool tieneUv2 = r.GetComponent<MeshFilter>().sharedMesh.HasVertexAttribute(VertexAttribute.TexCoord1);
            var so = new SerializedObject(r);
            // Piezas combinadas que ya usaban probes: sus UV2 se solapan, no sirven para lightmap
            bool combinadaProbes = r.transform.root.name == "Combinado_Fijos" && r.receiveGI == ReceiveGI.LightProbes;
            if (dim < Chico || !tieneUv2 || combinadaProbes)
            {
                r.receiveGI = ReceiveGI.LightProbes; probes++;
            }
            else
            {
                r.receiveGI = ReceiveGI.Lightmaps; mapa++;
                var s = so.FindProperty("m_ScaleInLightmap");
                if (s != null) { s.floatValue = dim < Mediano ? 0.5f : 1f; so.ApplyModifiedPropertiesWithoutUndo(); }
            }
            r.shadowCastingMode = r.shadowCastingMode == ShadowCastingMode.Off ? ShadowCastingMode.Off : ShadowCastingMode.On;
        }
        log.AppendLine($"Renderers estaticos con Contribute GI: {gi} (lightmap {mapa}, probes {probes}); dinamicos/excluidos {din} (flags GI quitados a {quitado})");
        log.AppendLine("  por raiz: " + string.Join(", ", porRaiz.OrderByDescending(x => x.Value).Select(x => $"{x.Key} {x.Value}")));

        Luces(log);
        Emisivas(log);
        Probes(log);

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        AssetDatabase.SaveAssets();
        Escribir("iluminacion_preparar.txt", log);
        EditorUtility.DisplayDialog("Iluminacion", "Preparado (sin hornear).\nRevisa Logs/iluminacion_preparar.txt y luego usa 2. Hornear.", "OK");
    }

    // ------------------------------------------------------------------ 2. Hornear
    [MenuItem("REDES-VR/Pulido/Iluminacion/2. Hornear", false, 331)]
    public static void Hornear()
    {
        if (!Comprobar(out var scene)) return;
        if (Lightmapping.lightingSettings == null || AssetDatabase.GetAssetPath(Lightmapping.lightingSettings) != LightingPath)
        { EditorUtility.DisplayDialog("Iluminacion", "Primero ejecuta 1. Preparar.", "OK"); return; }
        if (!EditorUtility.DisplayDialog("Iluminacion", "Va a hornear DC + pasillo + aula con la GPU (varios minutos).\n" +
            "Recomendado: cerrar WSL (wsl --shutdown) y no usar el Editor mientras tanto.", "Hornear", "Cancelar")) return;
        Lightmapping.bakeCompleted -= AlTerminar;
        Lightmapping.bakeCompleted += AlTerminar;
        _t0 = EditorApplication.timeSinceStartup;
        if (!Lightmapping.BakeAsync()) Debug.LogError("[Iluminacion] No se pudo iniciar el horneado.");
        else Debug.Log("[Iluminacion] Horneando... (barra de progreso abajo a la derecha)");
    }

    static double _t0;

    static void AlTerminar()
    {
        Lightmapping.bakeCompleted -= AlTerminar;
        var scene = EditorSceneManager.GetActiveScene();
        var log = new StringBuilder();
        log.AppendLine("Iluminacion - Horneado  " + System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + scene.path);
        log.AppendLine($"Tiempo: {(EditorApplication.timeSinceStartup - _t0) / 60.0:0.0} min");
        var lm = LightmapSettings.lightmaps;
        log.AppendLine($"Lightmaps: {lm.Length}");
        foreach (var d in lm)
            if (d.lightmapColor != null) log.AppendLine($"  {d.lightmapColor.name} {d.lightmapColor.width}x{d.lightmapColor.height} {d.lightmapColor.format}");
        string carpeta = Path.Combine(Path.GetDirectoryName(scene.path), Path.GetFileNameWithoutExtension(scene.path));
        if (Directory.Exists(carpeta))
        {
            long total = 0;
            foreach (var f in Directory.GetFiles(carpeta).Where(x => !x.EndsWith(".meta")))
            { var fi = new FileInfo(f); total += fi.Length; log.AppendLine($"  {fi.Name}  {fi.Length / 1048576.0:0.0} MB"); }
            log.AppendLine($"Disco de la carpeta {carpeta}: {total / 1048576.0:0.0} MB");
        }
        EditorSceneManager.SaveScene(scene);
        Escribir("iluminacion_horneado.txt", log);
    }

    // ------------------------------------------------------------------ 3. Borrar
    [MenuItem("REDES-VR/Pulido/Iluminacion/3. Borrar horneado", false, 332)]
    public static void Borrar()
    {
        if (!Comprobar(out var scene)) return;
        if (!EditorUtility.DisplayDialog("Iluminacion", "Borra los lightmaps y probes horneados de la escena abierta (los ajustes quedan).", "Borrar", "Cancelar")) return;
        Lightmapping.Clear();
        Lightmapping.ClearLightingDataAsset();
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        Debug.Log("[Iluminacion] Horneado borrado.");
    }

    // ------------------------------------------------------------------ pasos
    static bool Comprobar(out UnityEngine.SceneManagement.Scene scene)
    {
        scene = EditorSceneManager.GetActiveScene();
        if (EditorApplication.isPlayingOrWillChangePlaymode) { EditorUtility.DisplayDialog("Iluminacion", "Deten el Play primero.", "OK"); return false; }
        if (!scene.path.EndsWith("DataCenter.unity")) { EditorUtility.DisplayDialog("Iluminacion", "Abre Assets/Scenes/DataCenter.unity.", "OK"); return false; }
        if (Lightmapping.isRunning) { EditorUtility.DisplayDialog("Iluminacion", "Ya se esta horneando.", "OK"); return false; }
        return true;
    }

    static void Respaldo(UnityEngine.SceneManagement.Scene scene, StringBuilder log)
    {
        Directory.CreateDirectory(BackupDir);
        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(BackupScene) == null)
        {
            EditorSceneManager.SaveScene(scene);
            AssetDatabase.CopyAsset(scene.path, BackupScene);
            log.AppendLine("Respaldo de la escena: " + BackupScene);
        }
        else log.AppendLine("Respaldo de la escena ya existia (no se pisa): " + BackupScene);
        string urpBk = Path.Combine(BackupDir, "Performance URP Config.asset");
        if (!File.Exists(urpBk)) File.Copy(UrpPath, urpBk);
        log.AppendLine("Respaldo URP: " + urpBk + " (los .meta de FBX que se cambien tambien se copian ahi)");
    }

    static void ConfigLighting(StringBuilder log)
    {
        if (!AssetDatabase.IsValidFolder(LightingDir)) AssetDatabase.CreateFolder("Assets/Settings", "Iluminacion");
        if (AssetDatabase.LoadAssetAtPath<LightingSettings>(LightingPath) == null) AssetDatabase.CopyAsset(PlantillaLighting, LightingPath);
        var ls = AssetDatabase.LoadAssetAtPath<LightingSettings>(LightingPath);
        var so = new SerializedObject(ls);
        void F(string n, float v) { var p = so.FindProperty(n); if (p == null) { log.AppendLine("  (sin " + n + ")"); return; } if (p.propertyType == SerializedPropertyType.Float) p.floatValue = v; else if (p.propertyType == SerializedPropertyType.Boolean) p.boolValue = v != 0; else p.intValue = (int)v; }
        F("m_EnableBakedLightmaps", 1); F("m_EnableRealtimeLightmaps", 0);
        F("m_BakeBackend", 2);                 // Progressive GPU
        F("m_BakeResolution", TexelPorMetro);
        F("m_LightmapMaxSize", 2048); F("m_Padding", 3);
        F("m_LightmapsBakeMode", 0);           // no direccional (la mitad de disco)
        F("m_AO", 1); F("m_AOMaxDistance", 0.6f);
        F("m_PVRDirectSampleCount", 32); F("m_PVRSampleCount", 256); F("m_PVREnvironmentSampleCount", 128);
        F("m_PVRBounces", 2);
        so.ApplyModifiedPropertiesWithoutUndo();
        Lightmapping.lightingSettings = ls;
        log.AppendLine($"Lighting Settings: {LightingPath} (GPU, {TexelPorMetro} texel/m, max 2048, no direccional, AO 0,6 m, 2 rebotes, 32/256/128 muestras)");
    }

    static void Urp(StringBuilder log)
    {
        var urp = AssetDatabase.LoadMainAssetAtPath(UrpPath);
        if (urp == null) { log.AppendLine("AVISO: no encontre " + UrpPath); return; }
        var so = new SerializedObject(urp);
        foreach (var n in new[] { "m_ReflectionProbeBoxProjection", "m_ReflectionProbeBlending" })
        {
            var p = so.FindProperty(n);
            if (p == null) continue;
            if (p.propertyType == SerializedPropertyType.Boolean) p.boolValue = true; else p.intValue = 1;
        }
        so.ApplyModifiedPropertiesWithoutUndo();
        EditorUtility.SetDirty(urp);
        log.AppendLine("URP (Performance URP Config): Reflection Probe Box Projection + Blending = ON");
    }

    // Estatico = activo, marcado Batching Static o hijo de las salas, y NO dinamico.
    static bool Estatico(Renderer r)
    {
        var t = r.transform;
        if (t.root.name == "Environment" || t.root.name.StartsWith("DataCenter_backup")) return false;
        if (t.GetComponentInParent<Rigidbody>() != null || t.GetComponentInParent<Canvas>() != null) return false;
        if (t.GetComponentInParent<CableConnector>() != null || t.GetComponentInParent<RackDoor>() != null ||
            t.GetComponentInParent<PuertaCorredera>() != null) return false;
        if (t.GetComponentInParent<LaptopTerminalManager>(true) != null || t.GetComponentInParent<ProyectorAula>(true) != null) return false;
        if (t.GetComponentInParent<Unity.XR.CoreUtils.XROrigin>() != null) return false;
        for (var p = t; p != null; p = p.parent) if (p.name.StartsWith("LED_") || p.name == "Imagen_Proyectada" || p.name == "Haz_Proyector") return false;
        return (GameObjectUtility.GetStaticEditorFlags(r.gameObject) & (StaticEditorFlags.BatchingStatic | StaticEditorFlags.ContributeGI)) != 0;
    }

    static void Luces(StringBuilder log)
    {
        int n = 0;
        foreach (var l in Object.FindObjectsByType<Light>(FindObjectsInactive.Exclude))
        {
            if (l.GetComponentInParent<ProyectorAula>(true) != null) continue;      // Luz_Pantalla: tiempo real (se apaga con el proyector)
            if (l.transform.root.name == "Environment" && l.type != LightType.Directional) continue;   // la direccional (sol) si: debe dejar de atravesar techos
            l.lightmapBakeType = LightmapBakeType.Baked;
            l.shadows = LightShadows.Soft;
            if (l.type == LightType.Directional) l.shadowAngle = 1f; else l.shapeRadius = 0.06f;
            EditorUtility.SetDirty(l);
            n++;
            log.AppendLine($"  Luz {Ruta(l.transform)} {l.type} int {l.intensity:0.##} rango {l.range:0.#} -> Baked, sombras suaves");
        }
        log.AppendLine($"Luces horneadas: {n}");
    }

    static void Emisivas(StringBuilder log)
    {
        var m = AssetDatabase.LoadAssetAtPath<Material>(LedMat);
        if (m == null) { log.AppendLine("AVISO: no encontre " + LedMat); return; }
        m.EnableKeyword("_EMISSION");
        if (m.HasProperty("_EmissionColor") && m.GetColor("_EmissionColor").maxColorComponent < 0.1f) m.SetColor("_EmissionColor", new Color(5f, 4.85f, 4.6f));
        m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.BakedEmissive;
        EditorUtility.SetDirty(m);
        log.AppendLine($"Luz_LED: emisiva horneada (Baked Emissive), color {m.GetColor("_EmissionColor")}");
    }

    // Light probes (rejilla) y reflection probes (caja) por sala.
    static void Probes(StringBuilder log)
    {
        var vieja = GameObject.Find(RaizProbes);
        if (vieja != null) Object.DestroyImmediate(vieja);
        var raiz = new GameObject(RaizProbes).transform;

        var salas = new List<(string, Bounds)>();
        var piso = GameObject.Find("/DataCenter/Sala/Piso");
        if (piso != null && piso.GetComponent<Collider>() != null)
        { var b = piso.GetComponent<Collider>().bounds; b.min = new Vector3(b.min.x, 0f, b.min.z); b.max = new Vector3(b.max.x, 3.2f, b.max.z); salas.Add(("DataCenter", b)); }
        // con el almacen montado, Pasillo_Colision esta apagado y vale PasilloH_Colision
        foreach (var n in new[] { "Pasillo_Colision", "PasilloH_Colision", "Aula_Colision" })
        {
            var go = Object.FindObjectsByType<MeshCollider>(FindObjectsInactive.Exclude).FirstOrDefault(c => c.name == n && c.enabled);
            if (go != null) salas.Add((n.Replace("PasilloH", "Pasillo").Replace("_Colision", ""), go.bounds));
        }
        if (GameObject.Find("/" + AlmacenBuilder.Raiz) != null)   // interior del plano
        { var b = new Bounds(); b.SetMinMax(new Vector3(-4.9f, 0f, -11.1f), new Vector3(-1.1f, 2.8f, -5.3f)); salas.Add(("Almacen", b)); }
        Physics.SyncTransforms();
        var focos = Object.FindObjectsByType<Light>(FindObjectsInactive.Exclude)
            .Where(l => l.enabled && l.type == LightType.Spot && l.lightmapBakeType == LightmapBakeType.Baked).ToList();
        foreach (var (nombre, b) in salas)
        {
            // Reflection probe (caja = sala)
            var rgo = new GameObject("Reflexion_" + nombre);
            rgo.transform.SetParent(raiz, false);
            rgo.transform.position = new Vector3(b.center.x, 1.4f, b.center.z);
            var rp = rgo.AddComponent<ReflectionProbe>();
            rp.mode = ReflectionProbeMode.Baked;
            rp.boxProjection = true;
            rp.size = b.size;
            rp.center = b.center - rgo.transform.position;
            rp.resolution = 128;
            rp.importance = 1;
            rp.blendDistance = 0.5f;

            // Light probes: rejilla ~1,6 m a 0,4 / 1,3 / 2,3 m de alto, sin meterse en colliders
            var lgo = new GameObject("Probes_" + nombre);
            lgo.transform.SetParent(raiz, false);
            var lp = lgo.AddComponent<LightProbeGroup>();
            var pts = new List<Vector3>();
            float m = 0.3f, paso = 1.6f;
            int nx = Mathf.Max(2, Mathf.CeilToInt((b.size.x - 2 * m) / paso) + 1), nz = Mathf.Max(2, Mathf.CeilToInt((b.size.z - 2 * m) / paso) + 1);
            foreach (float y in new[] { 0.4f, 1.3f, 2.3f })
                for (int i = 0; i < nx; i++)
                    for (int j = 0; j < nz; j++)
                    {
                        var p = new Vector3(Mathf.Lerp(b.min.x + m, b.max.x - m, i / (float)(nx - 1)), y, Mathf.Lerp(b.min.z + m, b.max.z - m, j / (float)(nz - 1)));
                        // fila alta: ninguna sonda a menos de 1 m de un foco horneado (quemaria los objetos en alto); se baja
                        if (y > 2f)
                            foreach (var l in focos)
                            {
                                var d = p - l.transform.position;
                                if (d.sqrMagnitude < 1f) p.y = l.transform.position.y - Mathf.Sqrt(1f - d.x * d.x - d.z * d.z);
                            }
                        if (Physics.CheckSphere(p, 0.08f, ~0, QueryTriggerInteraction.Ignore)) continue;
                        pts.Add(p);
                    }
            lp.probePositions = pts.ToArray();
            log.AppendLine($"Sala {nombre}: caja centro {b.center:F2} tam {b.size:F2}; reflection probe 128 (caja); {pts.Count} light probes");
        }
    }

    static void Escribir(string archivo, StringBuilder log)
    {
        string f = Path.GetFullPath(Path.Combine(Application.dataPath, "../Logs/" + archivo));
        File.WriteAllText(f, log.ToString());
        Debug.Log("[Iluminacion] " + f + "\n" + log);
    }

    static string Ruta(Transform t) { string s = t.name; while (t.parent != null) { t = t.parent; s = t.name + "/" + s; } return s; }
}
#endif
