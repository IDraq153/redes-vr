// =============================================================================
// EquiposSrvM4.cs  -  REDES-VR (Editor, hito M4b: servidores, patch panel, ciegos y rack cerrado)
// Menu: REDES-VR > Modelos > M4b Servidores y paneles >
//   1. Aplicar   (respaldo, copia FBX/atlas, material EqSrv_Atlas, variantes de panel ciego)
//   2. Informe   (Logs/m4b_equipos.txt)
//   3. Revertir
// Datos en Assets/Editor/Modelos/M4b_Datos~ (Unity ignora las carpetas con ~).
// Respaldo propio: Logs/backup_m4b/ y Assets/Scenes/Respaldo/DataCenter_pre-M4b.unity (no se pisan).
// Idempotente. Tras "Montar DC" repetir el paso 1 (las variantes de los ciegos viven en la escena).
// =============================================================================
#if UNITY_EDITOR
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class EquiposSrvM4
{
    const string Menu = "REDES-VR/Modelos/M4b Servidores y paneles/";
    const string Datos = "Assets/Editor/Modelos/M4b_Datos~";
    const string Modelos = "Assets/Models";
    const string Mats = "Assets/Models/Materials";
    const string Texs = "Assets/Models/Texturas";
    const string Gen = "Assets/Models/Generados";
    const string SceneBackup = "Assets/Scenes/Respaldo/DataCenter_pre-M4b.unity";
    const float PasoUv = 86f / 1024f;      // alto de cada variante de ciego en el atlas

    static readonly string[] Fbx = { "Servidor_1U", "Servidor_2U", "Patch_Panel", "Panel_Ciego_1U", "Panel_Ciego_2U", "Rack_Cerrado" };
    static readonly string[] Atlas = { "EqSrv_Atlas_C", "EqSrv_Atlas_N", "EqSrv_Atlas_MS" };
    static readonly int[] Patron = { 0, 1, 0, 2, 0, 0, 2, 1, 0, 2, 1 };   // reparto de variantes

    static string Abs(string rel) => Path.Combine(Path.GetFullPath(Path.Combine(Application.dataPath, "..")), rel);

    static bool Listo(out UnityEngine.SceneManagement.Scene scene)
    {
        scene = EditorSceneManager.GetActiveScene();
        if (EditorApplication.isPlayingOrWillChangePlaymode) { Debug.LogError("[M4b] Sal del Play primero."); return false; }
        if (!scene.path.EndsWith("DataCenter.unity")) { Debug.LogError("[M4b] Abre DataCenter.unity."); return false; }
        return true;
    }

    // ================================================================ 1
    [MenuItem(Menu + "1. Aplicar", false, 340)]
    public static void Aplicar()
    {
        if (!Listo(out var scene)) return;
        foreach (var f in Fbx)
            if (!File.Exists(Abs($"{Datos}/{f}.fbx"))) { Debug.LogError($"[M4b] Falta {Datos}/{f}.fbx"); return; }

        // respaldo (nunca se pisa)
        Directory.CreateDirectory(Abs("Logs/backup_m4b"));
        foreach (var f in Fbx)
            foreach (var ext in new[] { ".fbx", ".fbx.meta" })
            {
                string o = Abs($"{Modelos}/{f}{ext}"), d = Abs($"Logs/backup_m4b/{f}{ext}");
                if (File.Exists(o) && !File.Exists(d)) File.Copy(o, d);
            }
        SwitchSetup.EnsureFolder("Assets/Scenes/Respaldo");
        if (!File.Exists(Abs(SceneBackup))) EditorSceneManager.SaveScene(scene, SceneBackup, true);

        SwitchSetup.EnsureFolder(Texs);
        foreach (var t in Atlas) File.Copy(Abs($"{Datos}/{t}.png"), Abs($"{Texs}/{t}.png"), true);
        AssetDatabase.Refresh();
        foreach (var t in Atlas) Textura(t);
        var mat = CrearMaterial();

        foreach (var f in Fbx)
        {
            string p = $"{Modelos}/{f}.fbx";
            File.Copy(Abs($"{Datos}/{f}.fbx"), Abs(p), true);
            AssetDatabase.ImportAsset(p, ImportAssetOptions.ForceUpdate);
            var mi = AssetImporter.GetAtPath(p) as ModelImporter;
            if (mi == null) { Debug.LogError("[M4b] No se importo " + p); return; }
            mi.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), "EqSrv_Atlas"), mat);
            mi.SaveAndReimport();
        }

        int n = Variantes();
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        AssetDatabase.SaveAssets();
        Debug.Log($"[M4b] Aplicado. Paneles ciegos con variante de textura: {n}.");
        Informe();
    }

    static void Textura(string n)
    {
        var ti = AssetImporter.GetAtPath($"{Texs}/{n}.png") as TextureImporter;
        if (ti == null) { Debug.LogError("[M4b] Falta la textura " + n); return; }
        bool normal = n.EndsWith("_N");
        ti.textureType = normal ? TextureImporterType.NormalMap : TextureImporterType.Default;
        if (!normal) ti.sRGBTexture = !n.EndsWith("_MS");
        ti.alphaSource = TextureImporterAlphaSource.FromInput;
        ti.maxTextureSize = 1024;
        ti.wrapMode = TextureWrapMode.Clamp;
        ti.mipmapEnabled = true;
        ti.anisoLevel = 4;
        ti.textureCompression = TextureImporterCompression.CompressedHQ;
        ti.SaveAndReimport();
    }

    static Texture2D Tex(string n) => AssetDatabase.LoadAssetAtPath<Texture2D>($"{Texs}/{n}.png");

    static Material CrearMaterial()
    {
        SwitchSetup.EnsureFolder(Mats);
        string path = Mats + "/EqSrv_Atlas.mat";
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m == null)
        {
            m = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = "EqSrv_Atlas" };
            AssetDatabase.CreateAsset(m, path);
        }
        m.SetTexture("_BaseMap", Tex("EqSrv_Atlas_C"));
        m.SetTexture("_MainTex", Tex("EqSrv_Atlas_C"));
        m.SetColor("_BaseColor", Color.white);
        m.SetColor("_Color", Color.white);
        m.SetTexture("_BumpMap", Tex("EqSrv_Atlas_N"));
        m.EnableKeyword("_NORMALMAP");
        m.SetTexture("_MetallicGlossMap", Tex("EqSrv_Atlas_MS"));
        m.EnableKeyword("_METALLICSPECGLOSSMAP");
        m.SetFloat("_Smoothness", 1f);            // multiplica el alfa del mapa
        EditorUtility.SetDirty(m);
        AssetDatabase.SaveAssets();
        return m;
    }

    // -------------------------------------------------------------- variantes de ciegos
    static List<MeshFilter> Ciegos() =>
        Object.FindObjectsByType<MeshFilter>(FindObjectsInactive.Include)
              .Where(f => f.name == "Panel_Placa")
              .OrderBy(f => f.transform.position.x).ThenBy(f => f.transform.position.z).ThenBy(f => f.transform.position.y)
              .ToList();

    static Mesh MallaBase(MeshFilter mf)
    {
        var src = PrefabUtility.GetCorrespondingObjectFromSource(mf);
        return src != null ? src.sharedMesh : null;
    }

    static int Variantes()
    {
        SwitchSetup.EnsureFolder(Gen);
        var hechas = new Dictionary<string, Mesh>();
        int i = 0, n = 0;
        foreach (var mf in Ciegos())
        {
            var b = MallaBase(mf);
            if (b == null) { Debug.LogWarning("[M4b] Ciego sin prefab de origen: " + mf.transform.parent.name); continue; }
            int k = Patron[i++ % Patron.Length];
            Mesh m = b;
            if (k > 0)
            {
                string fbx = Path.GetFileNameWithoutExtension(AssetDatabase.GetAssetPath(b));
                string nombre = $"EqSrv_{fbx}_v{k}";
                if (!hechas.TryGetValue(nombre, out m))
                {
                    m = Variante(b, nombre, k);
                    hechas[nombre] = m;
                }
                n++;
            }
            mf.sharedMesh = m;
            EditorUtility.SetDirty(mf);
            PrefabUtility.RecordPrefabInstancePropertyModifications(mf);
        }
        return n;
    }

    static Mesh Variante(Mesh baseMesh, string nombre, int k)
    {
        var copia = Object.Instantiate(baseMesh);
        copia.name = nombre;
        var uv = copia.uv;                        // uv2 (lightmap) se conserva
        if (uv.Length == 0) Debug.LogWarning("[M4b] No pude leer las UV de " + baseMesh.name);
        for (int i = 0; i < uv.Length; i++) uv[i].y -= k * PasoUv;
        if (uv.Length > 0) copia.uv = uv;
        string path = $"{Gen}/{nombre}.asset";
        var ex = AssetDatabase.LoadAssetAtPath<Mesh>(path);
        if (ex != null) { EditorUtility.CopySerialized(copia, ex); EditorUtility.SetDirty(ex); Object.DestroyImmediate(copia); return ex; }
        AssetDatabase.CreateAsset(copia, path);
        return copia;
    }

    // ================================================================ 2
    [MenuItem(Menu + "2. Informe", false, 341)]
    public static void Informe()
    {
        var sb = new StringBuilder("M4b - informe - " + System.DateTime.Now + "\n");
        foreach (var f in Fbx)
        {
            var go = AssetDatabase.LoadAssetAtPath<GameObject>($"{Modelos}/{f}.fbx");
            if (go == null) { sb.AppendLine("FALTA " + f); continue; }
            int sub = 0; long tris = 0;
            var mats = new HashSet<string>();
            foreach (var mf in go.GetComponentsInChildren<MeshFilter>(true))
            {
                var r = mf.GetComponent<MeshRenderer>();
                if (r == null || mf.sharedMesh == null || mf.name.StartsWith("LED")) continue;
                sub += mf.sharedMesh.subMeshCount;
                for (int s = 0; s < mf.sharedMesh.subMeshCount; s++) tris += (long)mf.sharedMesh.GetIndexCount(s) / 3;
                foreach (var m in r.sharedMaterials) mats.Add(m != null ? m.name : "(null)");
            }
            sb.AppendLine($"{f}: submallas {sub} (sin LED), tris {tris}, materiales {string.Join(", ", mats)}");
            foreach (var t in go.GetComponentsInChildren<Transform>(true))
                if (t.name.StartsWith("Socket_") || t.name == "Puerto_PP01" || t.name == "Puerto_PP24")
                {
                    var p = go.transform.InverseTransformPoint(t.position) * 1000f;
                    sb.AppendLine($"   {t.name}: ({p.x:0.00}; {p.y:0.00}; {p.z:0.00}) mm");
                }
        }
        var c = Ciegos();
        int v = c.Count(mf => mf.sharedMesh != null && mf.sharedMesh.name.StartsWith("EqSrv_"));
        sb.AppendLine($"Escena: {c.Count} paneles ciegos, {v} con variante.");
        string file = Abs("Logs/m4b_equipos.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        File.WriteAllText(file, sb.ToString());
        Debug.Log("[M4b] Informe: " + file + "\n" + sb);
    }

    // ================================================================ 3
    [MenuItem(Menu + "3. Revertir", false, 342)]
    public static void Revertir()
    {
        if (!Listo(out var scene)) return;
        if (!File.Exists(Abs("Logs/backup_m4b/Servidor_1U.fbx"))) { Debug.LogError("[M4b] No hay respaldo en Logs/backup_m4b."); return; }
        foreach (var mf in Ciegos())
            if (mf.sharedMesh != null && mf.sharedMesh.name.StartsWith("EqSrv_") && MallaBase(mf) != null)
                PrefabUtility.RevertObjectOverride(mf, InteractionMode.AutomatedAction);
        foreach (var f in Fbx)
        {
            foreach (var ext in new[] { ".fbx", ".fbx.meta" })
                File.Copy(Abs($"Logs/backup_m4b/{f}{ext}"), Abs($"{Modelos}/{f}{ext}"), true);
            AssetDatabase.ImportAsset($"{Modelos}/{f}.fbx", ImportAssetOptions.ForceUpdate);
        }
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        Debug.Log("[M4b] Revertido (FBX, meta y variantes). El material y las texturas EqSrv_ quedan sin uso.");
    }
}
#endif
