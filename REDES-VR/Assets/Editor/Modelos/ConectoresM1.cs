// =============================================================================
// ConectoresM1.cs  -  REDES-VR (Editor, hito M1)
// Menu: REDES-VR > Modelos > M1 Conectores >
//   1. Importar y aplicar   (respaldo, copia FBX/atlas, materiales, catalogo, escena DataCenter)
//   2. Informe de encaje    (Logs/m1_conectores.txt, midiendo con rayos contra las mallas)
//   3. Revertir
// Los archivos nuevos viven en Assets/Editor/Modelos/M1_Datos~ (Unity ignora las carpetas con ~).
// Respaldo propio: Logs/backup_m1/ y Assets/Scenes/Respaldo/DataCenter_pre-M1.unity (no se pisan).
// =============================================================================
#if UNITY_EDITOR
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

public static class ConectoresM1
{
    const string Menu = "REDES-VR/Modelos/M1 Conectores/";
    const string Datos = "Assets/Editor/Modelos/M1_Datos~";
    const string Modelos = "Assets/Models";
    const string Mats = "Assets/Models/Materials";
    const string Texs = "Assets/Models/Texturas";
    const string CatalogoPath = "Assets/Resources/" + ConectoresCatalogo.Recurso + ".asset";
    const string SceneBackup = "Assets/Scenes/Respaldo/DataCenter_pre-M1.unity";

    static readonly string[] Fbx = { "Conector_RJ45", "Conector_Consola_RJ45", "Conector_Consola_USB", "Puerto_USB_A", "Puerto_USB_Placa" };
    static readonly string[] Botas = { "Bota_Azul", "Bota_Naranja", "Bota_Celeste" };

    static string Raiz => Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
    static string Abs(string rel) => Path.Combine(Raiz, rel);
    static string Respaldo => Abs("Logs/backup_m1");

    // ================================================================ 1
    [MenuItem(Menu + "1. Importar y aplicar", false, 300)]
    public static void Aplicar()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) { Debug.LogError("[M1] Sal del Play primero."); return; }
        var scene = EditorSceneManager.GetActiveScene();
        if (!scene.path.EndsWith("DataCenter.unity")) { Debug.LogError("[M1] Abre DataCenter.unity."); return; }
        if (!Directory.Exists(Abs(Datos))) { Debug.LogError("[M1] Falta " + Datos); return; }

        HacerRespaldo(scene);
        Copiar();
        AssetDatabase.Refresh();
        AjustarTexturas();
        var cat = Materiales();
        Importar(cat);
        Catalogo(cat);
        int[] n = AplicarEscena(cat);

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        AssetDatabase.SaveAssets();
        ParchearImportAula();
        Debug.Log($"[M1] Listo: {n[0]} conectores con fisica, {n[1]} con cambio visual, {n[2]} puertos USB.");
        Informe();
    }

    const string ImportAula = "Assets/Editor/Aula/AulaImportSetup.cs";

    // "Aula/1. Preparar modelos" tinta Bota_Naranja/Celeste: con atlas eso teñiria hilos y contactos.
    // Se inserta una condicion en EnsureBota (idempotente). Va al final porque provoca recompilacion.
    static void ParchearImportAula()
    {
        string p = Abs(ImportAula);
        if (!File.Exists(p)) { Debug.LogWarning("[M1] No encuentro " + ImportAula); return; }
        Guardar(ImportAula);
        string s = File.ReadAllText(p);
        if (s.Contains("// M1:")) return;
        const string marca = "m.SetColor(\"_BaseColor\", c);";
        int i = s.IndexOf(marca, System.StringComparison.Ordinal);
        if (i < 0 || s.IndexOf(marca, i + 1, System.StringComparison.Ordinal) >= 0)
        {
            Debug.LogWarning("[M1] EnsureBota cambio: no parcheo. No uses 'Preparar modelos' sin revisarlo.");
            return;
        }
        int ini = s.LastIndexOf('\n', i) + 1;
        string sangria = s.Substring(ini, i - ini), nl = s.Contains("\r\n") ? "\r\n" : "\n";
        s = s.Insert(ini, sangria + "// M1: si la bota usa el atlas T_Conector_* el color va en la textura (no tintar)." + nl +
                          sangria + "if (m.GetTexture(\"_BaseMap\") != null) c = Color.white;" + nl);
        File.WriteAllText(p, s, new UTF8Encoding(true));
        AssetDatabase.ImportAsset(ImportAula);
    }

    static void HacerRespaldo(UnityEngine.SceneManagement.Scene scene)
    {
        Directory.CreateDirectory(Respaldo);
        foreach (var f in Fbx) { Guardar($"{Modelos}/{f}.fbx"); Guardar($"{Modelos}/{f}.fbx.meta"); }
        foreach (var m in Botas) Guardar($"{Mats}/{m}.mat");
        SwitchSetup.EnsureFolder("Assets/Scenes/Respaldo");
        if (!File.Exists(Abs(SceneBackup)))
        {
            EditorSceneManager.SaveScene(scene, SceneBackup, true);   // copia, no cambia la escena abierta
            Debug.Log("[M1] Respaldo de escena: " + SceneBackup);
        }
    }

    static void Guardar(string rel)
    {
        string o = Abs(rel), d = Path.Combine(Respaldo, Path.GetFileName(rel));
        if (File.Exists(o) && !File.Exists(d)) File.Copy(o, d);
    }

    static void Copiar()
    {
        SwitchSetup.EnsureFolder(Texs);
        foreach (var f in Fbx) File.Copy(Abs($"{Datos}/{f}.fbx"), Abs($"{Modelos}/{f}.fbx"), true);
        foreach (var p in Directory.GetFiles(Abs(Datos), "*.png"))
            File.Copy(p, Abs($"{Texs}/{Path.GetFileName(p)}"), true);
    }

    static void AjustarTexturas()
    {
        foreach (var n in new[] { "Azul", "Naranja", "Celeste", "Morada", "MS" })
        {
            var ti = AssetImporter.GetAtPath($"{Texs}/T_Conector_{n}.png") as TextureImporter;
            if (ti == null) { Debug.LogError("[M1] Falta la textura " + n); continue; }
            ti.textureType = TextureImporterType.Default;
            ti.sRGBTexture = n != "MS";
            ti.alphaSource = TextureImporterAlphaSource.FromInput;
            ti.maxTextureSize = 256;
            ti.wrapMode = TextureWrapMode.Clamp;
            ti.textureCompression = TextureImporterCompression.CompressedHQ;
            ti.mipmapEnabled = true;
            ti.SaveAndReimport();
        }
    }

    static Texture2D Tex(string n) => AssetDatabase.LoadAssetAtPath<Texture2D>($"{Texs}/T_Conector_{n}.png");

    static ConectoresCatalogo Materiales()
    {
        var cat = AssetDatabase.LoadAssetAtPath<ConectoresCatalogo>(CatalogoPath);
        if (cat == null)
        {
            SwitchSetup.EnsureFolder("Assets/Resources");
            cat = ScriptableObject.CreateInstance<ConectoresCatalogo>();
            AssetDatabase.CreateAsset(cat, CatalogoPath);
        }
        var lit = Shader.Find("Universal Render Pipeline/Lit");
        Material Bota(string color)
        {
            string path = $"{Mats}/Bota_{color}.mat";
            var m = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (m == null) { m = new Material(lit) { name = "Bota_" + color }; AssetDatabase.CreateAsset(m, path); }
            m.SetTexture("_BaseMap", Tex(color));
            m.SetTexture("_MainTex", Tex(color));
            m.SetColor("_BaseColor", Color.white);
            m.SetColor("_Color", Color.white);
            m.SetTexture("_MetallicGlossMap", Tex("MS"));
            m.EnableKeyword("_METALLICSPECGLOSSMAP");
            m.SetFloat("_Smoothness", 1f);          // multiplica el alfa del mapa
            m.SetFloat("_SmoothnessTextureChannel", 0f);
            m.enableInstancing = true;
            EditorUtility.SetDirty(m);
            return m;
        }
        cat.botaAzul = Bota("Azul");
        cat.botaNaranja = Bota("Naranja");
        cat.botaCeleste = Bota("Celeste");
        cat.botaMorada = Bota("Morada");

        string pc = $"{Mats}/Conector_Cristal.mat";
        var c = AssetDatabase.LoadAssetAtPath<Material>(pc);
        if (c == null) { c = new Material(lit) { name = "Conector_Cristal" }; AssetDatabase.CreateAsset(c, pc); }
        // URP Lit transparente, alfa premultiplicado (conserva el brillo), una cara, sin refraccion.
        c.SetFloat("_Surface", 1f);
        c.SetFloat("_Blend", 0f);
        c.SetFloat("_BlendModePreserveSpecular", 1f);
        c.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.One);
        c.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        c.SetFloat("_SrcBlendAlpha", (float)UnityEngine.Rendering.BlendMode.One);
        c.SetFloat("_DstBlendAlpha", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        c.SetFloat("_ZWrite", 0f);
        c.SetFloat("_Cull", 2f);
        c.SetOverrideTag("RenderType", "Transparent");
        c.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        c.EnableKeyword("_ALPHAPREMULTIPLY_ON");
        c.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
        c.SetShaderPassEnabled("ShadowCaster", false);
        c.SetShaderPassEnabled("DepthOnly", false);
        var col = new Color(0.85f, 0.90f, 0.96f, 0.20f);
        c.SetColor("_BaseColor", col);
        c.SetColor("_Color", col);
        c.SetFloat("_Metallic", 0f);
        c.SetFloat("_Smoothness", 0.92f);
        c.enableInstancing = true;
        EditorUtility.SetDirty(c);
        cat.cristal = c;
        AssetDatabase.SaveAssets();
        return cat;
    }

    static void Importar(ConectoresCatalogo cat)
    {
        var mats = new Dictionary<string, Material>
        {
            { "Bota_Azul", cat.botaAzul }, { "Bota_Celeste", cat.botaCeleste }, { "Conector_Cristal", cat.cristal }
        };
        foreach (var f in Fbx)
        {
            string p = $"{Modelos}/{f}.fbx";
            var mi = AssetImporter.GetAtPath(p) as ModelImporter;
            if (mi == null) { Debug.LogError("[M1] No se importo " + p); continue; }
            mi.globalScale = 1f;
            mi.useFileScale = true;
            mi.importCameras = false;
            mi.importLights = false;
            mi.importAnimation = false;
            mi.meshCompression = ModelImporterMeshCompression.Off;
            mi.materialImportMode = ModelImporterMaterialImportMode.ImportViaMaterialDescription;
            foreach (var kv in mats)
                mi.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), kv.Key), kv.Value);
            mi.SaveAndReimport();
        }
    }

    static Mesh Malla(string fbx, string nombre)
    {
        var m = AssetDatabase.LoadAllAssetsAtPath($"{Modelos}/{fbx}.fbx").OfType<Mesh>().FirstOrDefault(x => x.name == nombre);
        if (m == null) Debug.LogError($"[M1] No encuentro la malla '{nombre}' en {fbx}.fbx");
        return m;
    }

    static void Catalogo(ConectoresCatalogo cat)
    {
        cat.activo = true;
        cat.troncales = (string[])ConectoresCatalogo.TroncalesDefecto.Clone();
        cat.rj45Plug = Malla("Conector_RJ45", "Plug");
        cat.rj45Bota = Malla("Conector_RJ45", "Bota");
        cat.consolaPlug = Malla("Conector_Consola_RJ45", "Plug");
        cat.consolaBota = Malla("Conector_Consola_RJ45", "Bota");
        cat.usbBota = Malla("Conector_Consola_USB", "Bota");
        cat.puertoLaptop = Malla("Puerto_USB_A", "Puerto_USB_A");
        cat.puertoTerminal = Malla("Puerto_USB_Placa", "Puerto_USB_Placa");
        EditorUtility.SetDirty(cat);
        AssetDatabase.SaveAssets();
    }

    static List<CableConnector> Conectores() =>
        Object.FindObjectsByType<CableConnector>(FindObjectsInactive.Include).OrderBy(c => c.cableId).ThenBy(c => c.endpoint).ToList();

    static int[] AplicarEscena(ConectoresCatalogo cat)
    {
        int fis = 0, vis = 0;
        foreach (var plug in Conectores())
        {
            var v = ConectorVisual.Instalar(plug, cat);
            if (v != null)
            {
                vis++;
                foreach (var r in v.ocultos) Anotar(r);
                if (v.anclaMovida != null) Anotar(v.anclaMovida);
                if (v.botaCambiada != null) Anotar(v.botaCambiada);
            }
            if (plug.GetComponent<ConectorFisica>() == null) plug.gameObject.AddComponent<ConectorFisica>();
            fis++;
        }
        int puertos = ConectorVisual.InstalarPuertos(cat);
        foreach (var t in Object.FindObjectsByType<Transform>(FindObjectsInactive.Include))
            if (t.name.StartsWith("Puerto_CON_") && t.TryGetComponent<Renderer>(out var r)) Anotar(r);
        return new[] { fis, vis, puertos };
    }

    static void Anotar(Object o)
    {
        EditorUtility.SetDirty(o);
        if (PrefabUtility.IsPartOfPrefabInstance(o)) PrefabUtility.RecordPrefabInstancePropertyModifications(o);
    }

    // ================================================================ 2
    public const float EntraRj45 = 15f, EntraUsb = 11f;   // mm de malla por delante de Attach_Punta

    [MenuItem(Menu + "2. Informe de encaje", false, 301)]
    public static void Informe()
    {
        var sb = new StringBuilder();
        sb.AppendLine("M1 - informe de encaje - " + System.DateTime.Now);
        sb.AppendLine("Medidas en mm desde el Attach, positivo = hacia dentro del equipo. 'cara' = 4 rayos alrededor del puerto,");
        sb.AppendLine("'fondo' = rayo central. RJ45 entra 15 mm; USB-A entra 11 mm. Colisionadores no incluidos (solo mallas).");
        var mallas = Object.FindObjectsByType<MeshFilter>(FindObjectsInactive.Exclude)
            .Where(f => f.sharedMesh != null && f.TryGetComponent<MeshRenderer>(out var r) && r.enabled &&
                        f.GetComponentInParent<CableConnector>() == null && !f.name.StartsWith("M1_") &&
                        !f.name.StartsWith("LED_") && !f.name.StartsWith("Tubo"))
            .ToList();

        var puertos = Object.FindObjectsByType<PortSocket>(FindObjectsInactive.Exclude)
            .OrderBy(p => p.deviceId).ThenBy(p => p.portName);
        int avisos = 0;
        foreach (var p in puertos)
        {
            var sock = p.GetComponent<XRSocketInteractor>();
            Transform a = sock != null && sock.attachTransform != null ? sock.attachTransform : p.transform;
            bool usb = ConectorVisual.EsPuertoUsb(p);
            float entra = usb ? EntraUsb : EntraRj45;
            var cerca = mallas.Where(f => { var b = f.GetComponent<Renderer>().bounds; b.Expand(0.04f); return b.Contains(a.position); }).ToList();
            var tris = cerca.Select(f => (f.sharedMesh.vertices, f.sharedMesh.triangles, f.transform.localToWorldMatrix)).ToList();

            float fondo = Rayo(tris, a, Vector3.zero);
            float cara = float.PositiveInfinity;
            foreach (var d in new[] { new Vector3(0.0075f, 0, 0), new Vector3(-0.0075f, 0, 0), new Vector3(0, 0.0062f, 0), new Vector3(0, -0.0062f, 0) })
                cara = Mathf.Min(cara, Rayo(tris, a, d));

            string estado;
            if (float.IsInfinity(cara) && float.IsInfinity(fondo)) { estado = "SIN MALLA (revisar)"; avisos++; }
            else if (cara > 1.0f) { estado = $"FLOTA: la cara esta {cara:0.0} mm mas adentro"; avisos++; }
            else if (fondo - cara > 4f)
                estado = fondo >= entra ? $"hueco, holgura al fondo {fondo - entra:0.0}" : $"hueco: la punta cruza el fondo {entra - fondo:0.0} (oculta tras pared opaca)";
            else estado = "puerto plano: la punta queda oculta dentro del equipo";
            sb.AppendLine($"{p.deviceId + "/" + p.portName,-16} {(usb ? "USB " : "RJ45")} cara {F(cara)} fondo {F(fondo)}  " +
                          $"pestana hacia {Dir(a.up)}  {estado}");
        }
        var conectores = Conectores();
        sb.AppendLine();
        sb.AppendLine($"Conectores: {conectores.Count}; con ConectorVisual: {conectores.Count(c => c.GetComponent<ConectorVisual>() != null)}; " +
                      $"de consola: {conectores.Count(c => c.IsConsole)}; puertos con aviso: {avisos}");
        string file = Abs("Logs/m1_conectores.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        File.WriteAllText(file, sb.ToString());
        Debug.Log($"[M1] Informe: {file} ({avisos} avisos)");
    }

    static string F(float v) => float.IsInfinity(v) ? "  --- " : v.ToString("+0.0;-0.0;0.0").PadLeft(6);

    static string Dir(Vector3 v) => Mathf.Abs(v.y) > 0.7f ? (v.y > 0 ? "arriba" : "abajo") : $"horizontal ({v.x:0.0};{v.z:0.0})";

    // Distancia (mm) desde el plano del Attach al primer triangulo, lanzando desde 12 mm fuera.
    static float Rayo(List<(Vector3[] v, int[] t, Matrix4x4 m)> mallas, Transform a, Vector3 desvio)
    {
        const float atras = 0.012f;
        Vector3 dir = a.forward;
        Vector3 o = a.position + a.right * desvio.x + a.up * desvio.y - dir * atras;
        float mejor = float.PositiveInfinity;
        foreach (var (v, t, m) in mallas)
        {
            var inv = m.inverse;
            Vector3 lo = inv.MultiplyPoint3x4(o), ld = inv.MultiplyVector(dir);   // sin normalizar: t queda en metros de mundo
            for (int i = 0; i + 2 < t.Length; i += 3)
            {
                Vector3 p0 = v[t[i]], e1 = v[t[i + 1]] - p0, e2 = v[t[i + 2]] - p0;
                Vector3 h = Vector3.Cross(ld, e2);
                float det = Vector3.Dot(e1, h);
                if (Mathf.Abs(det) < 1e-12f) continue;
                Vector3 s = lo - p0;
                float u = Vector3.Dot(s, h) / det;
                if (u < 0f || u > 1f) continue;
                Vector3 q = Vector3.Cross(s, e1);
                float w = Vector3.Dot(ld, q) / det;
                if (w < 0f || u + w > 1f) continue;
                float d = Vector3.Dot(e2, q) / det;
                if (d > 0f && d < mejor && d < atras + 0.05f) mejor = d;
            }
        }
        return float.IsInfinity(mejor) ? mejor : (mejor - atras) * 1000f;
    }

    // ================================================================ 3
    [MenuItem(Menu + "3. Revertir", false, 302)]
    public static void Revertir()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) { Debug.LogError("[M1] Sal del Play primero."); return; }
        var scene = EditorSceneManager.GetActiveScene();
        if (!scene.path.EndsWith("DataCenter.unity")) { Debug.LogError("[M1] Abre DataCenter.unity."); return; }
        if (!Directory.Exists(Respaldo)) { Debug.LogError("[M1] No hay respaldo en " + Respaldo); return; }

        var cat = AssetDatabase.LoadAssetAtPath<ConectoresCatalogo>(CatalogoPath);
        if (cat != null) { cat.activo = false; EditorUtility.SetDirty(cat); AssetDatabase.SaveAssets(); }

        foreach (var v in Object.FindObjectsByType<ConectorVisual>(FindObjectsInactive.Include))
        {
            foreach (var r in v.ocultos) if (r != null) { r.enabled = true; Anotar(r); }
            if (v.anclaMovida != null) { v.anclaMovida.localPosition = v.anclaOriginal; Anotar(v.anclaMovida); }
            if (v.botaCambiada != null) { v.botaCambiada.sharedMaterial = v.botaOriginal; Anotar(v.botaCambiada); }
            if (v.visualRj45 != null) Object.DestroyImmediate(v.visualRj45);   // solo objetos creados por M1
            if (v.visualUsb != null) Object.DestroyImmediate(v.visualUsb);
            Object.DestroyImmediate(v);
        }
        foreach (var f in Object.FindObjectsByType<ConectorFisica>(FindObjectsInactive.Include)) Object.DestroyImmediate(f);
        foreach (var t in Object.FindObjectsByType<Transform>(FindObjectsInactive.Include))
        {
            if (t == null) continue;
            if (t.name == ConectorVisual.NombrePuerto) Object.DestroyImmediate(t.gameObject);
            else if (t.name.StartsWith("Puerto_CON_") && t.TryGetComponent<Renderer>(out var r)) { r.enabled = true; Anotar(r); }
        }

        foreach (var f in Fbx) { Restaurar($"{Modelos}/{f}.fbx"); Restaurar($"{Modelos}/{f}.fbx.meta"); }
        foreach (var m in Botas) Restaurar($"{Mats}/{m}.mat");
        Restaurar(ImportAula);
        AssetDatabase.Refresh();
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        Debug.Log("[M1] Revertido. Los assets nuevos (Puerto_USB_*, atlas, Bota_Morada, Conector_Cristal) quedan sin uso.");
    }

    static void Restaurar(string rel)
    {
        string d = Path.Combine(Respaldo, Path.GetFileName(rel));
        if (File.Exists(d)) File.Copy(d, Abs(rel), true);
    }
}
#endif
