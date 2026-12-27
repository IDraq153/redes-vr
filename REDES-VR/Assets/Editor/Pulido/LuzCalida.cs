// =============================================================================
// LuzCalida.cs  -  REDES-VR (luz calida y menos intensa en las 4 salas)
// Menu: REDES-VR > Pulido > Iluminacion > Luz calida > 1. Aplicar / 2. Revertir
// Aplicar (se puede repetir: pone valores absolutos):
//  - 9 luces horneadas: foco hacia abajo (Spot) color calido; asi el techo ya no recibe luz directa a 15 cm.
//    Ojo: la intensidad de un foco NO se compara con la de una luz puntual (el numero sube, la luz total baja).
//  - Luminarias: material propio Luz_Luminaria (Luz_LED no se toca: lo usa tambien el piloto del lector de tarjeta).
//  - Panel_Luz (paneles del techo del Data Center): emision calida y mas baja.
// Despues: Iluminacion > 1. Preparar y 2. Hornear (sin hornear no se ve el cambio).
//  - Post-proceso: el renderer en uso no tenia PostProcessData (no habia tonemapping); Aplicar se lo pone.
//    "3. Post-proceso si - no" lo quita o pone para comparar, sin tocar luces ni hornear. Afecta tambien al build del Quest.
// Revertir usa los valores guardados en _Archivo_scripts/luz_calida_estado.json. Informe: Logs/luz_calida.txt
// =============================================================================
#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

public static class LuzCalida
{
    const string Menu = "REDES-VR/Pulido/Iluminacion/Luz calida/";
    const string LedPath = "Assets/Models/Materials/Luz_LED.mat";
    const string LumPath = "Assets/Models/Materials/Luz_Luminaria.mat";
    const string PanelPath = "Assets/DataCenter/Materials/Panel_Luz.mat";
    const string RendererConPost = "Assets/Settings/Project Configuration/Standalone Preset.asset";

    static readonly Color Calido = new Color(1f, 0.93f, 0.84f);              // color de las luces
    static readonly Color EmisionLum = new Color(1.8f, 1.6f, 1.3f);          // luminarias (antes 5, 4.85, 4.6)
    static readonly Color EmisionPanel = new Color(1.0f, 0.89f, 0.72f);      // paneles DC (antes 2.55, 2.76, 3)

    struct Luz
    {
        public string ruta; public Vector3 pos; public float intensidad, alcance, angulo, interior;
        public Luz(string r, float x, float y, float z, float i, float a, float ang, float inte)
        { ruta = r; pos = new Vector3(x, y, z); intensidad = i; alcance = a; angulo = ang; interior = inte; }
    }

    static readonly Luz[] Tabla =
    {
        //       ruta                             x      y      z     int  alcance angulo interior
        new Luz("DataCenter/Luces/Luz_0",        0f,  2.9f,  -3f,    15f, 7f, 170f, 90f),
        new Luz("DataCenter/Luces/Luz_1",        0f,  2.9f,   3f,    15f, 7f, 170f, 90f),
        new Luz("DataCenter/Luces/Luz_2",     -2.3f,  2.9f,   0f,    15f, 7f, 170f, 90f),
        new Luz("DataCenter/Luces/Luz_3",      2.3f,  2.9f,   0f,    15f, 7f, 170f, 90f),
        new Luz("Aula_Lab/Luz_Aula_1",        -1.7f,  2.9f, -17.85f, 23f, 9f, 174f, 130f),
        new Luz("Aula_Lab/Luz_Aula_2",        -1.7f,  2.9f, -13.85f, 23f, 9f, 174f, 130f),
        new Luz("Aula_Lab/Luz_Pasillo",          0f,  2.7f,  -8.2f,   6.3f, 5f, 168f, 100f),
        new Luz("Almacen/Luces/Luz_Almacen_1",  -3f,  2.6f,  -6.75f, 17f, 5f, 168f, 70f),
        new Luz("Almacen/Luces/Luz_Almacen_2",  -3f,  2.6f,  -9.65f, 17f, 5f, 168f, 70f),
    };

    [Serializable] class LuzGuardada
    {
        public string ruta; public int tipo; public float intensidad, alcance, angulo, interior; public bool temperatura;
        public Color color; public Vector3 pos; public Quaternion rot;
    }
    [Serializable] class Estado
    {
        public List<LuzGuardada> luces = new List<LuzGuardada>();
        public bool hayPanel; public Color panel;
        public bool hayPost; public string postRenderer, postOriginal;       // postOriginal vacio = no tenia
    }

    static string Raiz => Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
    static string EstadoPath => Path.Combine(Raiz, "_Archivo_scripts/luz_calida_estado.json");
    static string LogPath => Path.Combine(Raiz, "Logs/luz_calida.txt");

    [MenuItem(Menu + "1. Aplicar", false, 340)]
    public static void Aplicar()
    {
        var log = new StringBuilder();
        if (!Empezar("Aplicar", log)) return;
        var scene = EditorSceneManager.GetActiveScene();
        AssetDatabase.Refresh();
        if (!AssetDatabase.IsValidFolder("Assets/Scenes/Respaldo")) AssetDatabase.CreateFolder("Assets/Scenes", "Respaldo");
        string copia = "Assets/Scenes/Respaldo/DataCenter_pre-luzcalida_" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".unity";
        if (!EditorSceneManager.SaveScene(scene, copia, true)) { log.AppendLine("ERROR: no pude respaldar la escena. No se cambio nada."); Terminar(log, true); return; }
        log.AppendLine("Respaldo de la escena: " + copia);

        Poner(scene, log);
        PonerPost(true, log);
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        AssetDatabase.SaveAssets();
        log.AppendLine("Escena guardada. FALTA HORNEAR: Iluminacion > 1. Preparar y despues 2. Hornear (no hace falta Combinar).");
        bool ok = Comprobar(scene, log);
        Terminar(log, true, ok);
    }

    // Lo llama AlmacenBuilder al volver a montar el almacen: solo actua si la luz calida esta aplicada.
    public static void ReaplicarSiActiva()
    {
        if (!File.Exists(EstadoPath) || JsonUtility.FromJson<Estado>(File.ReadAllText(EstadoPath)).luces.Count == 0) return;
        var log = new StringBuilder("Luz calida: reaplicada al montar el almacen  " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\n");
        var scene = EditorSceneManager.GetActiveScene();
        Poner(scene, log);
        Terminar(log, false, Comprobar(scene, log));
    }

    static void Poner(UnityEngine.SceneManagement.Scene scene, StringBuilder log)
    {
        var estado = File.Exists(EstadoPath) ? JsonUtility.FromJson<Estado>(File.ReadAllText(EstadoPath)) : new Estado();

        // ---- luces
        foreach (var t in Tabla)
        {
            var l = Buscar(scene, t.ruta);
            if (l == null) { log.AppendLine("  AVISO: no esta " + t.ruta); continue; }
            var tr = l.transform;
            if (!estado.luces.Any(g => g.ruta == t.ruta))           // solo la primera vez: son los valores originales
                estado.luces.Add(new LuzGuardada { ruta = t.ruta, tipo = (int)l.type, intensidad = l.intensity, alcance = l.range,
                    angulo = l.spotAngle, interior = l.innerSpotAngle, temperatura = l.useColorTemperature, color = l.color, pos = tr.position, rot = tr.rotation });
            string antes = Describir(l);
            l.type = LightType.Spot;
            tr.SetPositionAndRotation(t.pos, Quaternion.Euler(90f, 0f, 0f));
            l.spotAngle = t.angulo; l.innerSpotAngle = t.interior;
            l.intensity = t.intensidad; l.range = t.alcance;
            l.useColorTemperature = false; l.color = Calido;
            l.lightmapBakeType = LightmapBakeType.Baked; l.shadows = LightShadows.Soft;
            Marcar(l); Marcar(tr);
            log.AppendLine("  " + t.ruta + ": " + antes + "  ->  " + Describir(l));
        }

        // ---- paneles del techo del Data Center
        var panel = AssetDatabase.LoadAssetAtPath<Material>(PanelPath);
        if (panel != null)
        {
            if (!estado.hayPanel) { estado.panel = panel.GetColor("_EmissionColor"); estado.hayPanel = true; }
            log.AppendLine("  Panel_Luz emision: " + panel.GetColor("_EmissionColor") + " -> " + EmisionPanel);
            panel.SetColor("_EmissionColor", EmisionPanel);
            EditorUtility.SetDirty(panel);
        }
        else log.AppendLine("  AVISO: no esta " + PanelPath);

        Directory.CreateDirectory(Path.GetDirectoryName(EstadoPath));
        File.WriteAllText(EstadoPath, JsonUtility.ToJson(estado, true));

        // ---- luminarias: material propio
        var led = AssetDatabase.LoadAssetAtPath<Material>(LedPath);
        if (led == null) { log.AppendLine("  AVISO: no esta " + LedPath); return; }
        var lum = AssetDatabase.LoadAssetAtPath<Material>(LumPath);
        if (lum == null) { lum = new Material(led); AssetDatabase.CreateAsset(lum, LumPath); }
        lum.EnableKeyword("_EMISSION");
        lum.SetColor("_BaseColor", new Color(0.92f, 0.87f, 0.76f));
        lum.SetColor("_EmissionColor", EmisionLum);
        lum.globalIlluminationFlags = MaterialGlobalIlluminationFlags.BakedEmissive;
        EditorUtility.SetDirty(lum);
        int n = Cambiar(scene, led, lum, true);
        log.AppendLine("  Luminarias con Luz_Luminaria (emision " + EmisionLum + "): " + n + " renderers cambiados ahora, "
                       + Renderers(scene).Count(r => r.sharedMaterials.Contains(lum)) + " en total");
    }

    // Compara lo que hay en la escena con la tabla. Deja en el informe cada luz, lo que falta y OK / FALLO.
    static bool Comprobar(UnityEngine.SceneManagement.Scene scene, StringBuilder log)
    {
        var mal = new List<string>();
        var c = CultureInfo.InvariantCulture;
        log.AppendLine("--- Comprobacion de lo aplicado");
        foreach (var t in Tabla)
        {
            var l = Buscar(scene, t.ruta);
            if (l == null) { mal.Add("FALTA la luz " + t.ruta); continue; }
            var p = l.transform.position;
            log.AppendLine(string.Format(c, "  {0}: pos ({1:0.00}, {2:0.00}, {3:0.00}) angulo exterior {4:0} interior {5:0} int {6:0.0} color ({7:0.00}, {8:0.00}, {9:0.00}) modo {10}",
                t.ruta, p.x, p.y, p.z, l.spotAngle, l.innerSpotAngle, l.intensity, l.color.r, l.color.g, l.color.b, l.lightmapBakeType));
            if (l.type != LightType.Spot || (p - t.pos).sqrMagnitude > 0.0001f || !Cerca(l.spotAngle, t.angulo) || !Cerca(l.innerSpotAngle, t.interior)
                || !Cerca(l.intensity, t.intensidad) || !Cerca(l.range, t.alcance) || !Cerca(l.color, Calido)
                || l.lightmapBakeType != LightmapBakeType.Baked || Vector3.Dot(l.transform.forward, Vector3.down) < 0.999f)
                mal.Add("NO coincide con la tabla: " + t.ruta);
            if (!l.isActiveAndEnabled) mal.Add("Luz apagada: " + t.ruta);
        }

        var panel = AssetDatabase.LoadAssetAtPath<Material>(PanelPath);
        if (panel == null) mal.Add("FALTA el material " + PanelPath);
        else if (!Cerca(panel.GetColor("_EmissionColor"), EmisionPanel)) mal.Add("Panel_Luz no tiene la emision nueva");
        if (AssetDatabase.LoadAssetAtPath<Material>(LedPath) == null) mal.Add("FALTA el material " + LedPath);
        var lum = AssetDatabase.LoadAssetAtPath<Material>(LumPath);
        if (lum == null) mal.Add("FALTA el material " + LumPath);
        else
        {
            if (!Cerca(lum.GetColor("_EmissionColor"), EmisionLum)) mal.Add("Luz_Luminaria no tiene la emision nueva");
            var con = Renderers(scene).Where(r => r.sharedMaterials.Contains(lum)).Select(r => r.name).ToList();
            var esperadas = new List<string> { "Aula_Luminarias", "Pasillo_Luminarias", "Realismo_Techo_Luz_LED" };
            if (scene.GetRootGameObjects().Any(g => g.name == "Almacen")) esperadas.Add("Sala_Luminarias");
            foreach (var n in esperadas) if (!con.Contains(n)) mal.Add("FALTA Luz_Luminaria en la luminaria " + n);
        }

        ComprobarPost(scene, log, mal);

        foreach (var m in mal) log.AppendLine("  " + m);
        log.AppendLine(mal.Count == 0 ? "RESULTADO: OK (9 luces, paneles y luminarias como la tabla; post-proceso activo)" : "RESULTADO: FALLO (" + mal.Count + " problemas, arriba)");
        return mal.Count == 0;
    }

    static bool Cerca(float a, float b) => Mathf.Abs(a - b) < 0.01f;
    static bool Cerca(Color a, Color b) => Cerca(a.r, b.r) && Cerca(a.g, b.g) && Cerca(a.b, b.b);

    [MenuItem(Menu + "2. Revertir", false, 341)]
    public static void Revertir()
    {
        var log = new StringBuilder();
        if (!Empezar("Revertir", log)) return;
        if (!File.Exists(EstadoPath)) { log.AppendLine("La luz calida no esta aplicada (no existe " + EstadoPath + ")."); Terminar(log, true); return; }
        var scene = EditorSceneManager.GetActiveScene();
        var estado = JsonUtility.FromJson<Estado>(File.ReadAllText(EstadoPath));
        foreach (var g in estado.luces)
        {
            var l = Buscar(scene, g.ruta);
            if (l == null) { log.AppendLine("  AVISO: no esta " + g.ruta); continue; }
            l.type = (LightType)g.tipo; l.intensity = g.intensidad; l.range = g.alcance;
            l.spotAngle = g.angulo; l.innerSpotAngle = g.interior; l.useColorTemperature = g.temperatura; l.color = g.color;
            l.transform.SetPositionAndRotation(g.pos, g.rot);
            Marcar(l); Marcar(l.transform);
            log.AppendLine("  " + g.ruta + " -> " + Describir(l));
        }
        RestaurarPost(estado, log);
        var panel = AssetDatabase.LoadAssetAtPath<Material>(PanelPath);
        if (panel != null && estado.hayPanel) { panel.SetColor("_EmissionColor", estado.panel); EditorUtility.SetDirty(panel); }
        var led = AssetDatabase.LoadAssetAtPath<Material>(LedPath);
        var lum = AssetDatabase.LoadAssetAtPath<Material>(LumPath);
        if (led != null && lum != null) log.AppendLine("  Luminarias de vuelta a Luz_LED: " + Cambiar(scene, lum, led, false));
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        AssetDatabase.SaveAssets();
        File.Copy(EstadoPath, EstadoPath + ".revertido", true);
        File.Delete(EstadoPath);
        log.AppendLine("Escena guardada. Para verlo: Iluminacion > 1. Preparar y 2. Hornear.");
        Terminar(log, true);
    }

    // ------------------------------------------------------------------ post-proceso
    [MenuItem(Menu + "3. Post-proceso si - no", false, 342)]
    public static void AlternarPost()
    {
        var log = new StringBuilder("\nLuz calida - Post-proceso si - no  " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\n");
        var datos = DatosRenderer(out _);
        if (datos == null) log.AppendLine("FALLO: no encuentro el renderer del pipeline activo.");
        else PonerPost(new SerializedObject(datos).FindProperty("postProcessData").objectReferenceValue == null, log);
        Directory.CreateDirectory(Path.GetDirectoryName(LogPath));
        File.AppendAllText(LogPath, log.ToString());
        Debug.Log("[Luz calida] " + log);
    }

    // El renderer por defecto del pipeline que esta en uso (segun el nivel de calidad activo).
    static ScriptableObject DatosRenderer(out UniversalRenderPipelineAsset urp)
    {
        urp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
        if (urp == null) return null;
        var so = new SerializedObject(urp);
        var lista = so.FindProperty("m_RendererDataList");
        var indice = so.FindProperty("m_DefaultRendererIndex");
        if (lista == null || indice == null || indice.intValue < 0 || indice.intValue >= lista.arraySize) return null;
        return lista.GetArrayElementAtIndex(indice.intValue).objectReferenceValue as ScriptableObject;
    }

    static void PonerPost(bool activar, StringBuilder log)
    {
        var datos = DatosRenderer(out _);
        if (datos == null) { log.AppendLine("  FALTA: renderer del pipeline activo; post-proceso sin cambios"); return; }
        var so = new SerializedObject(datos);
        var campo = so.FindProperty("postProcessData");
        if (campo == null) { log.AppendLine("  FALTA: el renderer no tiene postProcessData"); return; }

        var estado = File.Exists(EstadoPath) ? JsonUtility.FromJson<Estado>(File.ReadAllText(EstadoPath)) : new Estado();
        if (!estado.hayPost)                                                 // solo la primera vez: valor original
        {
            estado.hayPost = true;
            estado.postRenderer = AssetDatabase.GetAssetPath(datos);
            estado.postOriginal = campo.objectReferenceValue != null ? AssetDatabase.GetAssetPath(campo.objectReferenceValue) : "";
            Directory.CreateDirectory(Path.GetDirectoryName(EstadoPath));
            File.WriteAllText(EstadoPath, JsonUtility.ToJson(estado, true));
        }

        if (activar && campo.objectReferenceValue == null)
        {
            var fuente = AssetDatabase.LoadAssetAtPath<ScriptableObject>(RendererConPost);
            var dato = fuente != null ? new SerializedObject(fuente).FindProperty("postProcessData").objectReferenceValue : null;
            if (dato == null) { log.AppendLine("  FALTA: PostProcessData en " + RendererConPost); return; }
            campo.objectReferenceValue = dato;
        }
        else if (!activar) campo.objectReferenceValue = null;
        so.ApplyModifiedProperties();
        EditorUtility.SetDirty(datos);
        AssetDatabase.SaveAssets();
        log.AppendLine("  Post-proceso " + (activar ? "ACTIVADO" : "DESACTIVADO") + " en " + AssetDatabase.GetAssetPath(datos));
    }

    static void RestaurarPost(Estado estado, StringBuilder log)
    {
        if (!estado.hayPost) return;
        var datos = AssetDatabase.LoadAssetAtPath<ScriptableObject>(estado.postRenderer);
        if (datos == null) { log.AppendLine("  AVISO: no esta el renderer " + estado.postRenderer); return; }
        var so = new SerializedObject(datos);
        so.FindProperty("postProcessData").objectReferenceValue =
            string.IsNullOrEmpty(estado.postOriginal) ? null : AssetDatabase.LoadMainAssetAtPath(estado.postOriginal);
        so.ApplyModifiedProperties();
        EditorUtility.SetDirty(datos);
        log.AppendLine("  Post-proceso como antes en " + estado.postRenderer);
    }

    static void ComprobarPost(UnityEngine.SceneManagement.Scene scene, StringBuilder log, List<string> mal)
    {
        var datos = DatosRenderer(out var urp);
        if (datos == null) { mal.Add("FALTA: renderer del pipeline activo"); return; }
        bool conDatos = new SerializedObject(datos).FindProperty("postProcessData")?.objectReferenceValue != null;
        log.AppendLine("  Renderer " + AssetDatabase.GetAssetPath(datos) + ": PostProcessData " + (conDatos ? "SI" : "NO") + "; HDR " + (urp.supportsHDR ? "SI" : "NO"));
        if (!conDatos) mal.Add("Post-proceso inactivo: el renderer no tiene PostProcessData");
        if (!urp.supportsHDR) mal.Add("El pipeline activo no tiene HDR");

        var cam = Camera.main;
        var data = cam != null ? cam.GetComponent<UniversalAdditionalCameraData>() : null;
        bool camOk = data != null && data.renderPostProcessing;
        log.AppendLine("  Camara principal " + (cam != null ? cam.name : "(no hay)") + ": renderPostProcessing " + (camOk ? "SI" : "NO"));
        if (!camOk) mal.Add("La camara principal no tiene Post Processing");

        bool neutral = UnityEngine.Object.FindObjectsByType<Volume>(FindObjectsInactive.Exclude).Any(v =>
            v.enabled && v.isGlobal && v.weight > 0f && v.sharedProfile != null && data != null && (data.volumeLayerMask.value & (1 << v.gameObject.layer)) != 0
            && v.sharedProfile.TryGet(out Tonemapping tm) && tm.active && tm.mode.overrideState && tm.mode.value == TonemappingMode.Neutral);
        log.AppendLine("  Volume global con Tonemapping Neutral: " + (neutral ? "SI" : "NO"));
        if (!neutral) mal.Add("No hay Volume global activo con Tonemapping Neutral (Iluminacion > 4. Post-proceso)");
    }

    // ------------------------------------------------------------------ utilidades
    static bool Empezar(string que, StringBuilder log)
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) { EditorUtility.DisplayDialog("Luz calida", "Deten el Play primero.", "OK"); return false; }
        var scene = EditorSceneManager.GetActiveScene();
        if (!scene.path.EndsWith("DataCenter.unity")) { EditorUtility.DisplayDialog("Luz calida", "Abre Assets/Scenes/DataCenter.unity.", "OK"); return false; }
        log.AppendLine("Luz calida - " + que + "  " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "  " + scene.path);
        return true;
    }

    static void Terminar(StringBuilder log, bool dialogo, bool ok = true)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(LogPath));
        File.WriteAllText(LogPath, log.ToString());
        if (ok) Debug.Log("[Luz calida] " + LogPath + "\n" + log);
        else Debug.LogError("[Luz calida] FALLO, ver " + LogPath + "\n" + log);
        if (dialogo) EditorUtility.DisplayDialog("Luz calida", (ok ? "Listo." : "FALLO: algo falta o no coincide.") + " Detalle en Logs/luz_calida.txt", "OK");
    }

    static Light Buscar(UnityEngine.SceneManagement.Scene scene, string ruta)
    {
        int corte = ruta.IndexOf('/');
        var raiz = scene.GetRootGameObjects().FirstOrDefault(g => g.name == ruta.Substring(0, corte));
        var t = raiz != null ? raiz.transform.Find(ruta.Substring(corte + 1)) : null;
        return t != null ? t.GetComponent<Light>() : null;
    }

    static string Describir(Light l)
        => string.Format(CultureInfo.InvariantCulture, "{0} int {1} alcance {2} color ({3:0.00},{4:0.00},{5:0.00}) y {6:0.00}",
                         l.type, l.intensity, l.range, l.color.r, l.color.g, l.color.b, l.transform.position.y);

    static IEnumerable<MeshRenderer> Renderers(UnityEngine.SceneManagement.Scene scene)
        => scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<MeshRenderer>(true));

    // Solo luminarias (por nombre): el piloto del lector y cualquier otro LED conservan Luz_LED.
    static int Cambiar(UnityEngine.SceneManagement.Scene scene, Material de, Material a, bool soloLuminarias)
    {
        int n = 0;
        foreach (var r in Renderers(scene))
        {
            if (soloLuminarias && !(r.name.Contains("Lumin") || r.name.StartsWith("Realismo_Techo_"))) continue;
            var mats = r.sharedMaterials;
            bool cambio = false;
            for (int i = 0; i < mats.Length; i++) if (mats[i] == de) { mats[i] = a; cambio = true; }
            if (!cambio) continue;
            r.sharedMaterials = mats;
            Marcar(r); n++;
        }
        return n;
    }

    static void Marcar(UnityEngine.Object o)
    {
        EditorUtility.SetDirty(o);
        if (PrefabUtility.IsPartOfPrefabInstance(o)) PrefabUtility.RecordPrefabInstancePropertyModifications(o);
    }
}
#endif
