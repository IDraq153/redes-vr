// =============================================================================
// AulaImportSetup.cs  -  REDES-VR (Editor, hito 5.3 - bloque 1)
// Menus:
//   REDES-VR > Aula > 0. Respaldar DataCenter.unity
//       Copia Assets/Scenes/DataCenter.unity a Assets/Scenes/Respaldo/DataCenter_pre-5.3.unity
//       (si ya existe, no la pisa). La copia NO entra en la build.
//   REDES-VR > Aula > 1. Preparar modelos (escala, materiales, normal maps)
//       - FBX del aula: escala 1,0 (useFileScale), sin camaras/luces/animacion.
//       - Materiales URP COMPARTIDOS en Assets/Models/Materials (uno por nombre, para batching):
//         cada material embebido del FBX se remapea al compartido del mismo nombre.
//         Plastico_Negro = semimate (smoothness 0,3). Crea Bota_Naranja (#FF6A0D) y Bota_Celeste (#00B7EB).
//         LED_On / LED_Off se remapean a los de Assets/ConectorTest/Materials (los que usa PortSocket).
//       - Texturas *_N_* / *Normal* -> Texture Type = Normal map.
//       - Reimporta (AulaModelPostprocessor deja los *_Colision sin MeshRenderer y con MeshCollider).
//       Idempotente: se puede ejecutar varias veces.
//   REDES-VR > Aula > 2. Informe de importacion y orientacion
//       Escribe REDES-VR/Logs/aula_informe.txt: escala, rotacion de la raiz, tamano, colisiones,
//       materiales y, para cada empty, si su +Y de Blender sale como transform.forward en Unity.
//       Solo lectura: no modifica la escena ni los assets.
// Ejecutar SIEMPRE con el Play apagado.
// =============================================================================
#if UNITY_EDITOR
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class AulaImportSetup
{
    const string ModelsDir = "Assets/Models";
    public const string SharedMatDir = "Assets/Models/Materials";
    const string LedDir = "Assets/ConectorTest/Materials";
    const string SceneDC = "Assets/Scenes/DataCenter.unity";
    const string BackupDir = "Assets/Scenes/Respaldo";
    const string BackupScene = BackupDir + "/DataCenter_pre-5.3.unity";

    // ------------------------------------------------------------ 0. RESPALDO
    [MenuItem("REDES-VR/Aula/0. Respaldar DataCenter.unity", false, 200)]
    public static void Backup()
    {
        if (!NotPlaying()) return;
        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(BackupScene) != null)
        {
            Debug.Log("[Aula] El respaldo ya existe (no se pisa): " + BackupScene);
            return;
        }
        var active = EditorSceneManager.GetActiveScene();
        if (active.path == SceneDC && active.isDirty)
        {
            if (!EditorUtility.DisplayDialog("REDES-VR", "DataCenter.unity tiene cambios sin guardar.\n" +
                "El respaldo se hace del archivo en disco (sin esos cambios). ¿Seguir?", "Seguir", "Cancelar")) return;
        }
        SwitchSetup.EnsureFolder(BackupDir);
        if (AssetDatabase.CopyAsset(SceneDC, BackupScene))
            Debug.Log("[Aula] Respaldo creado: " + BackupScene);
        else
            Debug.LogError("[Aula] No pude copiar " + SceneDC);
    }

    // ------------------------------------------------------ 1. PREPARAR MODELOS
    [MenuItem("REDES-VR/Aula/1. Preparar modelos (escala, materiales, normal maps)", false, 201)]
    public static void PrepareModels()
    {
        if (!NotPlaying()) return;
        SwitchSetup.EnsureFolder(SharedMatDir);
        var log = new StringBuilder();

        // 1a) Normal maps
        foreach (var guid in AssetDatabase.FindAssets("t:Texture2D", new[] { ModelsDir }))
        {
            string p = AssetDatabase.GUIDToAssetPath(guid);
            string n = Path.GetFileNameWithoutExtension(p);
            if (!(n.Contains("_N_") || n.EndsWith("_N") || n.Contains("Normal"))) continue;
            var ti = AssetImporter.GetAtPath(p) as TextureImporter;
            if (ti == null || ti.textureType == TextureImporterType.NormalMap) continue;
            ti.textureType = TextureImporterType.NormalMap;
            ti.SaveAndReimport();
            log.AppendLine("Normal map: " + p);
        }

        // 1b) Ajustes del importador + primera reimportacion (colisiones)
        var paths = AulaModelPaths();
        foreach (var p in paths)
        {
            var mi = (ModelImporter)AssetImporter.GetAtPath(p);
            bool changed = false;
            if (mi.globalScale != 1f) { mi.globalScale = 1f; changed = true; }
            if (!mi.useFileScale) { mi.useFileScale = true; changed = true; }
            if (mi.importCameras) { mi.importCameras = false; changed = true; }
            if (mi.importLights) { mi.importLights = false; changed = true; }
            if (mi.importAnimation) { mi.importAnimation = false; changed = true; }
            if (mi.materialImportMode != ModelImporterMaterialImportMode.ImportViaMaterialDescription)
            { mi.materialImportMode = ModelImporterMaterialImportMode.ImportViaMaterialDescription; changed = true; }
            // Reimportar siempre la primera vez para que corra AulaModelPostprocessor.
            mi.SaveAndReimport();
            if (changed) log.AppendLine("Importador ajustado: " + p);
        }

        // 1c) Materiales compartidos + remap por nombre
        var shared = new Dictionary<string, Material>();
        foreach (var g in AssetDatabase.FindAssets("t:Material", new[] { SharedMatDir }))
        {
            var m = AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(g));
            if (m != null) shared[m.name] = m;
        }
        var ledOn = AssetDatabase.LoadAssetAtPath<Material>(LedDir + "/LED_On.mat");
        var ledOff = AssetDatabase.LoadAssetAtPath<Material>(LedDir + "/LED_Off.mat");

        foreach (var p in paths)
        {
            var mi = (ModelImporter)AssetImporter.GetAtPath(p);
            var map = mi.GetExternalObjectMap();
            bool changed = false;

            foreach (var src in AssetDatabase.LoadAllAssetRepresentationsAtPath(p).OfType<Material>())
            {
                string n = src.name;
                Material target;
                if (n == "LED_On" && ledOn != null) target = ledOn;
                else if (n == "LED_Off" && ledOff != null) target = ledOff;
                else if (!shared.TryGetValue(n, out target))
                {
                    target = CopyToUrp(src);
                    AssetDatabase.CreateAsset(target, SharedMatDir + "/" + n + ".mat");
                    shared[n] = target;
                    log.AppendLine($"Material compartido creado: {n} (desde {Path.GetFileName(p)}, shader {src.shader.name})");
                }
                else
                {
                    // Mismo nombre en otro FBX: avisar si difiere (manda el compartido).
                    Color a = Col(src), b = Col(target);
                    if (Mathf.Abs(a.r - b.r) + Mathf.Abs(a.g - b.g) + Mathf.Abs(a.b - b.b) > 0.06f)
                        log.AppendLine($"AVISO: {n} de {Path.GetFileName(p)} tiene otro color ({a}) que el compartido ({b}); se usa el compartido.");
                }
                var id = new AssetImporter.SourceAssetIdentifier(typeof(Material), n);
                if (!map.TryGetValue(id, out var cur) || cur != target)
                {
                    mi.AddRemap(id, target);
                    changed = true;
                }
            }
            if (changed) { mi.SaveAndReimport(); log.AppendLine("Remap de materiales: " + p); }
        }

        // 1d) Ajustes de diseno
        if (shared.TryGetValue("Plastico_Negro", out var pn))
        {
            pn.SetFloat("_Smoothness", 0.3f);
            pn.SetFloat("_Glossiness", 0.3f);
            EditorUtility.SetDirty(pn);
        }
        shared.TryGetValue("Bota_Azul", out var azul);
        EnsureBota("Bota_Naranja", new Color32(0xFF, 0x6A, 0x0D, 0xFF), azul, shared, log);
        EnsureBota("Bota_Celeste", new Color32(0x00, 0xB7, 0xEB, 0xFF), azul, shared, log);

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        log.AppendLine($"Materiales compartidos en {SharedMatDir}: {shared.Count}");
        Debug.Log("[Aula] Preparar modelos: listo.\n" + log);
    }

    static void EnsureBota(string name, Color c, Material azul, Dictionary<string, Material> shared, StringBuilder log)
    {
        string path = SharedMatDir + "/" + name + ".mat";
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m == null)
        {
            m = azul != null ? new Material(azul) : new Material(Shader.Find("Universal Render Pipeline/Lit"));
            m.name = name;
            AssetDatabase.CreateAsset(m, path);
            log.AppendLine("Material creado: " + name);
        }
        // M1: si la bota usa el atlas T_Conector_* el color va en la textura (no tintar).
        if (m.GetTexture("_BaseMap") != null) c = Color.white;
        m.SetColor("_BaseColor", c);
        m.SetColor("_Color", c);
        EditorUtility.SetDirty(m);
        shared[name] = m;
    }

    // Copia el material embebido. Si no es URP/Lit, crea uno Lit con color, textura, normal y emision.
    static Material CopyToUrp(Material src)
    {
        const string lit = "Universal Render Pipeline/Lit";
        Material m;
        if (src.shader != null && src.shader.name == lit) m = new Material(src);
        else
        {
            m = new Material(Shader.Find(lit));
            m.SetColor("_BaseColor", Col(src));
            if (src.HasProperty("_BaseMap") && src.GetTexture("_BaseMap") != null) m.SetTexture("_BaseMap", src.GetTexture("_BaseMap"));
            else if (src.HasProperty("_MainTex") && src.GetTexture("_MainTex") != null) m.SetTexture("_BaseMap", src.GetTexture("_MainTex"));
            if (src.HasProperty("_BumpMap") && src.GetTexture("_BumpMap") != null)
            { m.SetTexture("_BumpMap", src.GetTexture("_BumpMap")); m.EnableKeyword("_NORMALMAP"); }
            if (src.HasProperty("_EmissionColor") && src.GetColor("_EmissionColor").maxColorComponent > 0.01f)
            { m.EnableKeyword("_EMISSION"); m.SetColor("_EmissionColor", src.GetColor("_EmissionColor")); }
            if (src.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", src.GetFloat("_Smoothness"));
            if (src.HasProperty("_Metallic")) m.SetFloat("_Metallic", src.GetFloat("_Metallic"));
        }
        m.name = src.name;
        m.enableInstancing = false;   // SRP Batcher se encarga
        return m;
    }

    static Color Col(Material m)
    {
        if (m.HasProperty("_BaseColor")) return m.GetColor("_BaseColor");
        if (m.HasProperty("_Color")) return m.GetColor("_Color");
        return Color.white;
    }

    // -------------------------------------------------------------- 2. INFORME
    // Direccion esperada (ejes de BLENDER) del +Y de cada empty, por prefijo de nombre.
    static readonly (string fbx, string prefix, Vector3 dir)[] Expected =
    {
        ("Aula", "ScreenAnchor_Proyeccion", new Vector3(0, -1, 0)),
        ("Aula", "Pos_PatchPanel", new Vector3(-1, 0, 0)),
        ("Aula", "Pos_Organizador_Aula", new Vector3(-1, 0, 0)),
        ("Aula", "Pos_Switch_Aula", new Vector3(-1, 0, 0)),
        ("Pasillo", "Pos_Puerta_DC", new Vector3(0, -1, 0)),
        ("Pasillo", "Pos_Puerta_Aula", new Vector3(0, 1, 0)),
        ("Mesa_Aula", "Socket_TomaPC", new Vector3(0, 0, 1)),
        ("Laptop", "ScreenAnchor", new Vector3(0, -1, 0)),
        ("Laptop", "Socket_P01", new Vector3(-1, 0, 0)),
        ("Patch_Panel", "Puerto_PP", new Vector3(0, -1, 0)),
        ("Conector_RJ45", "Attach_Punta", new Vector3(0, 1, 0)),
        ("Conector_RJ45", "Cable_Salida", new Vector3(0, 1, 0)),
    };

    // Puntos conocidos del aula (coordenadas de Blender) para deducir la conversion de ejes.
    static readonly (string name, Vector3 blender)[] KnownAula =
    {
        ("Pos_PatchPanel", new Vector3(3.53f, 2.0f, 1.55f)),
        ("Pos_Organizador_Aula", new Vector3(3.53f, 2.0f, 1.5056f)),
        ("Pos_Switch_Aula", new Vector3(3.53f, 2.0f, 1.4611f)),
        ("ScreenAnchor_Proyeccion", new Vector3(-0.6f, 3.98f, 1.75f)),
    };

    /// <summary>Conversion Blender -> Unity (espacio de la raiz del FBX): unity[i] = sign[i] * blender[axis[i]].</summary>
    public struct AxisMap
    {
        public int[] axis; public float[] sign; public float residual;
        public Vector3 Apply(Vector3 b) => new Vector3(sign[0] * b[axis[0]], sign[1] * b[axis[1]], sign[2] * b[axis[2]]);
        public override string ToString()
        {
            if (axis == null) return "(sin datos)";
            string[] n = { "x", "y", "z" };
            var parts = new string[3];
            for (int i = 0; i < 3; i++) parts[i] = (sign[i] < 0 ? "-B" : "B") + n[axis[i]];
            return "Unity(x,y,z) = (" + string.Join(", ", parts) + $")  (residuo {residual:0.0000} m)";
        }
    }

    /// <summary>Deduce la conversion de ejes con los empties conocidos de Aula.fbx (posiciones relativas a la raiz).</summary>
    public static AxisMap DeduceAxisMap(Transform aulaRoot)
    {
        var pairs = new List<(Vector3 b, Vector3 u)>();
        foreach (var k in KnownAula)
        {
            var t = Find(aulaRoot, k.name);
            if (t != null) pairs.Add((k.blender, aulaRoot.InverseTransformPoint(t.position)));
        }
        var map = new AxisMap { axis = new int[3], sign = new float[3], residual = float.MaxValue };
        if (pairs.Count < 2) return map;
        float total = 0f;
        for (int i = 0; i < 3; i++)
        {
            float best = float.MaxValue;
            for (int j = 0; j < 3; j++)
                for (int s = -1; s <= 1; s += 2)
                {
                    float e = 0f;
                    foreach (var pr in pairs) { float d = pr.u[i] - s * pr.b[j]; e += d * d; }
                    if (e < best) { best = e; map.axis[i] = j; map.sign[i] = s; }
                }
            total += best;
        }
        map.residual = Mathf.Sqrt(total / pairs.Count);
        return map;
    }

    [MenuItem("REDES-VR/Aula/2. Informe de importacion y orientacion", false, 202)]
    public static void Report()
    {
        if (!NotPlaying()) return;
        var sb = new StringBuilder();
        sb.AppendLine("REDES-VR - Informe de importacion del aula - " + System.DateTime.Now);

        // Conversion de ejes deducida de Aula.fbx
        var aulaGo = Spawn(ModelsDir + "/Aula.fbx");
        AxisMap map = default;
        if (aulaGo != null)
        {
            map = DeduceAxisMap(aulaGo.transform);
            sb.AppendLine("Conversion de ejes (Aula.fbx): " + map);
            Object.DestroyImmediate(aulaGo);
        }
        else sb.AppendLine("ERROR: no encuentro Aula.fbx");

        foreach (var p in AulaModelPaths().Concat(new[] { ModelsDir + "/Switch_1U.fbx" }))
        {
            var go = Spawn(p);
            if (go == null) { sb.AppendLine("\nNO ENCONTRADO: " + p); continue; }
            string fbx = Path.GetFileNameWithoutExtension(p);
            var mi = (ModelImporter)AssetImporter.GetAtPath(p);
            var root = go.transform;

            sb.AppendLine($"\n=== {fbx}  (globalScale {mi.globalScale}, useFileScale {mi.useFileScale}, raiz rot {root.localEulerAngles}, escala {root.localScale})");
            var rends = go.GetComponentsInChildren<Renderer>(true);
            if (rends.Length > 0)
            {
                var b = SwitchSetup.RenderBounds(go);
                sb.AppendLine($"  Tamano visible (m): {b.size.x:0.000} x {b.size.y:0.000} x {b.size.z:0.000}   renderers {rends.Length}");
            }
            var mats = rends.SelectMany(r => r.sharedMaterials).Where(m => m != null).Distinct().ToList();
            sb.AppendLine("  Materiales: " + string.Join(", ", mats.Select(m =>
                m.name + (AssetDatabase.GetAssetPath(m).StartsWith(SharedMatDir) || AssetDatabase.GetAssetPath(m).StartsWith(LedDir) ? "" : "(EMBEBIDO)"))));

            foreach (var t in root.GetComponentsInChildren<Transform>(true))
            {
                if (t.name.EndsWith("_Colision"))
                    sb.AppendLine($"  Colision {t.name}: MeshRenderer={(t.GetComponent<MeshRenderer>() != null ? "SI (mal)" : "no")}, MeshCollider={(t.GetComponent<MeshCollider>() != null ? "si" : "NO (mal)")}");
                if (t.name == "Gabinete_Rack_Puerta" || t.name == "Puerta_DataCenter")
                {
                    var r = t.GetComponent<Renderer>();
                    sb.AppendLine($"  {t.name}: pivote {V(root.InverseTransformPoint(t.position))}" +
                                  (r != null ? $", centro malla {V(root.InverseTransformPoint(r.bounds.center))}, tamano {V(r.bounds.size)}" : ""));
                }
            }

            // Empties con direccion esperada
            foreach (var e in Expected.Where(x => x.fbx == fbx))
            {
                Vector3 want = map.axis != null ? root.TransformDirection(map.Apply(e.dir)) : Vector3.zero;
                foreach (var t in root.GetComponentsInChildren<Transform>(true).Where(t => t.name.StartsWith(e.prefix)))
                {
                    string verdict;
                    float ang = Vector3.Angle(t.forward, want);
                    if (ang < 5f) verdict = "OK (+Y Blender = forward)";
                    else if (ang > 175f) verdict = "AL REVES (forward opuesto)";
                    else verdict = "OTRO EJE: " + WhichAxis(t, want) + $" ({ang:0}° del forward)";
                    sb.AppendLine($"  {t.name,-26} pos {V(root.InverseTransformPoint(t.position))}  fwd {V(root.InverseTransformDirection(t.forward))}  up {V(root.InverseTransformDirection(t.up))}  -> {verdict}");
                }
            }
            if (fbx == "Switch_1U")
            {
                var s = Find(root, "Socket_P01");
                if (s != null) sb.AppendLine($"  Socket_P01 (referencia) fwd {V(root.InverseTransformDirection(s.forward))} up {V(root.InverseTransformDirection(s.up))}");
            }
            Object.DestroyImmediate(go);
        }

        string file = Path.GetFullPath(Path.Combine(Application.dataPath, "../Logs/aula_informe.txt"));
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        File.WriteAllText(file, sb.ToString());
        Debug.Log("[Aula] Informe escrito en " + file + "\n" + sb);
    }

    // ------------------------------------------------------- 3. VOLCADO
    [MenuItem("REDES-VR/Aula/3. Volcado de jerarquia (diagnostico)", false, 203)]
    public static void Dump()
    {
        if (!NotPlaying()) return;
        var sb = new StringBuilder();
        foreach (var n in new[] { "Mesa_Aula", "Laptop", "Patch_Panel", "Conector_RJ45", "Raton", "Silla_Aula", "Organizador_1U", "Pasillo", "Aula", "Cables_Aula" })
        {
            var go = Spawn(ModelsDir + "/" + n + ".fbx");
            if (go == null) continue;
            var root = go.transform;
            sb.AppendLine("\n=== " + n);
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
            {
                int depth = 0; for (var p = t; p != root && p != null; p = p.parent) depth++;
                var r = t.GetComponent<Renderer>();
                sb.Append(new string(' ', depth * 2)).Append(t.name)
                  .Append($"  pos {V(root.InverseTransformPoint(t.position))}  localRot {V(t.localEulerAngles)}")
                  .Append($"  fwd {V(root.InverseTransformDirection(t.forward))}  up {V(root.InverseTransformDirection(t.up))}");
                if (r != null)
                {
                    var b = r.bounds;
                    sb.Append($"  | malla centro {V(root.InverseTransformPoint(b.center))} min {V(root.InverseTransformPoint(b.min))} max {V(root.InverseTransformPoint(b.max))}");
                }
                sb.AppendLine();
            }
            Object.DestroyImmediate(go);
        }
        string file = Path.GetFullPath(Path.Combine(Application.dataPath, "../Logs/aula_jerarquia.txt"));
        File.WriteAllText(file, sb.ToString());
        Debug.Log("[Aula] Volcado escrito en " + file);
    }

    static string WhichAxis(Transform t, Vector3 want)
    {
        var axes = new (string n, Vector3 v)[] { ("+forward", t.forward), ("-forward", -t.forward), ("+up", t.up), ("-up", -t.up), ("+right", t.right), ("-right", -t.right) };
        var best = axes.OrderBy(a => Vector3.Angle(a.v, want)).First();
        return $"la direccion esperada es {best.n}";
    }

    // --------------------------------------------------------------- HELPERS
    public static List<string> AulaModelPaths()
    {
        var list = new List<string>();
        foreach (var n in AulaModelPostprocessor.AulaModels)
        {
            string p = ModelsDir + "/" + n + ".fbx";
            if (AssetImporter.GetAtPath(p) is ModelImporter) list.Add(p);
        }
        return list;
    }

    // Copia temporal oculta (no ensucia la escena).
    static GameObject Spawn(string path)
    {
        var asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
        if (asset == null) return null;
        var go = Object.Instantiate(asset);
        go.hideFlags = HideFlags.HideAndDontSave;
        go.transform.position = Vector3.zero;
        return go;
    }

    public static Transform Find(Transform root, string name)
    {
        foreach (var t in root.GetComponentsInChildren<Transform>(true)) if (t.name == name) return t;
        return null;
    }

    static string V(Vector3 v) => $"({v.x:0.000}; {v.y:0.000}; {v.z:0.000})";

    static bool NotPlaying()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) { Debug.LogError("[Aula] Sal del Play primero."); return false; }
        return true;
    }
}
#endif
