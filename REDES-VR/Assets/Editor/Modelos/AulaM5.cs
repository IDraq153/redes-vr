// =============================================================================
// AulaM5.cs - REDES-VR (Editor, hito M5 v2: laptop, raton, mesa, silla, terminal y teclado del aula)
// Menu: REDES-VR > Modelos > M5 Aula > 1. Aplicar / 2. Informe / 3. Revertir
// Dirigido por tablas (Modelos, Materiales). Solo sobrescribe FBX (mismos nombres, .meta y GUID):
// la escena se actualiza sola al reimportar. No borra nada. Datos en Assets/Editor/Modelos/M5_Datos~.
// Si falta un modelo o su textura, avisa y sigue con los demas.
// Respaldo: Logs/backup_m5 (la primera vez, nunca se pisa) y Assets/Scenes/Respaldo/DataCenter_pre-M5.unity.
// =============================================================================
#if UNITY_EDITOR
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class AulaM5
{
    const string Modelos = "Assets/Models/";

    class Atlas
    {
        public string material, albedo, normal, ms;   // normal y ms son opcionales
        public bool suavidadEnAlfa;                   // se usa solo si no hay mapa ms
    }

    static readonly Atlas[] Materiales =
    {
        new Atlas { material = "Aula5_Atlas",  albedo = "T_Aula5_Atlas_1K.png",  normal = null, ms = null, suavidadEnAlfa = true },
        new Atlas { material = "Aula5B_Atlas", albedo = "T_Aula5B_Atlas_1K.png", normal = "T_Aula5B_Atlas_N.png", ms = "T_Aula5B_Atlas_MS.png", suavidadEnAlfa = true },
    };

    // modelo -> material de atlas que necesita
    static readonly (string fbx, string material)[] Tabla =
    {
        ("Laptop", "Aula5_Atlas"),
        ("Raton", "Aula5_Atlas"),
        ("Mesa_Aula", "Aula5_Atlas"),
        ("Silla_Aula", "Aula5B_Atlas"),
        ("Terminal_Consola", "Aula5B_Atlas"),
        ("Teclado_Carcasa", "Aula5B_Atlas"),
    };

    // Cambios buscados (no cuentan como fallo en el informe)
    static readonly string[] Esperados = { "T|Laptop|LED_P01", "B|Laptop|LED_P01", "B|Mesa_Aula|Mesa_Etiquetas" };
    const string Escena = "Assets/Scenes/DataCenter.unity";
    const string Respaldo = "Assets/Scenes/Respaldo/DataCenter_pre-M5.unity";

    static string Proyecto => Path.GetDirectoryName(Application.dataPath);
    static string Datos => Path.Combine(Application.dataPath, "Editor/Modelos/M5_Datos~");
    static string Backup => Path.Combine(Proyecto, "Logs/backup_m5");
    static string Antes(string n) => Path.Combine(Backup, "antes_" + n + ".txt");
    static string Disco(string asset) => Path.Combine(Proyecto, asset);

    [MenuItem("REDES-VR/Modelos/M5 Aula/1. Aplicar", false, 500)]
    public static void Aplicar()
    {
        if (!SinPlay()) return;
        var shader = Shader.Find("Universal Render Pipeline/Lit");
        if (shader == null) { Debug.LogError("[M5] No encuentro el shader URP/Lit. No se cambio nada."); return; }

        var listos = new List<(string fbx, Atlas atlas)>();
        foreach (var (fbx, nombre) in Tabla)
        {
            var at = System.Array.Find(Materiales, x => x.material == nombre);
            if (!File.Exists(Path.Combine(Datos, fbx + ".fbx"))) Debug.LogWarning("[M5] Falta " + fbx + ".fbx en M5_Datos~: se omite.");
            else if (!File.Exists(Disco(Modelos + fbx + ".fbx"))) Debug.LogWarning("[M5] No existe " + Modelos + fbx + ".fbx: se omite.");
            else if (!File.Exists(Path.Combine(Datos, at.albedo))) Debug.LogWarning("[M5] Falta " + at.albedo + ": se omite " + fbx + ".");
            else listos.Add((fbx, at));
        }
        if (listos.Count == 0) { Debug.LogError("[M5] No hay nada que aplicar."); return; }

        // 1) respaldo (la primera vez de cada modelo; nunca se pisa)
        Directory.CreateDirectory(Backup);
        foreach (var (fbx, _) in listos)
        {
            if (!File.Exists(Antes(fbx))) File.WriteAllText(Antes(fbx), Foto(fbx));
            foreach (var ext in new[] { ".fbx", ".fbx.meta" })
            {
                string dst = Path.Combine(Backup, fbx + ext);
                if (!File.Exists(dst)) File.Copy(Disco(Modelos + fbx + ext), dst);
            }
        }
        SwitchSetup.EnsureFolder("Assets/Scenes/Respaldo");
        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(Respaldo) == null && !AssetDatabase.CopyAsset(Escena, Respaldo))
        { Debug.LogError("[M5] No pude respaldar la escena. No se cambio ningun modelo."); return; }

        // 2) atlas y materiales
        var mats = new Dictionary<string, Material>();
        foreach (var (_, at) in listos)
            if (!mats.ContainsKey(at.material)) mats[at.material] = CrearMaterial(at, shader);

        // 3) modelos
        foreach (var (fbx, at) in listos)
        {
            string p = Modelos + fbx + ".fbx";
            File.Copy(Path.Combine(Datos, fbx + ".fbx"), Disco(p), true);
            AssetDatabase.ImportAsset(p, ImportAssetOptions.ForceUpdate);
            var mi = (ModelImporter)AssetImporter.GetAtPath(p);
            foreach (var kv in mats) mi.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), kv.Key), kv.Value);
            mi.SaveAndReimport();
        }
        AssetDatabase.Refresh();
        var escena = EditorSceneManager.GetActiveScene();
        if (escena.path == Escena) EditorSceneManager.MarkSceneDirty(escena);   // se guarda a mano tras revisar
        Informe();
    }

    static Texture2D Textura(string archivo, bool color, bool normal)
    {
        if (archivo == null || !File.Exists(Path.Combine(Datos, archivo))) return null;
        string p = Modelos + archivo;
        File.Copy(Path.Combine(Datos, archivo), Disco(p), true);
        AssetDatabase.ImportAsset(p, ImportAssetOptions.ForceUpdate);
        var ti = (TextureImporter)AssetImporter.GetAtPath(p);
        ti.textureType = normal ? TextureImporterType.NormalMap : TextureImporterType.Default;
        ti.sRGBTexture = color;
        ti.mipmapEnabled = true;
        ti.alphaSource = TextureImporterAlphaSource.FromInput;
        ti.alphaIsTransparency = false;
        ti.maxTextureSize = 1024;
        ti.textureCompression = TextureImporterCompression.CompressedHQ;
        ti.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<Texture2D>(p);
    }

    static Material CrearMaterial(Atlas at, Shader shader)
    {
        var albedo = Textura(at.albedo, true, false);
        var normal = Textura(at.normal, false, true);
        var ms = Textura(at.ms, false, false);
        string ruta = Modelos + "Materials/" + at.material + ".mat";
        var mat = AssetDatabase.LoadAssetAtPath<Material>(ruta);
        if (mat == null) { mat = new Material(shader); AssetDatabase.CreateAsset(mat, ruta); }
        mat.SetTexture("_BaseMap", albedo);
        mat.SetColor("_BaseColor", Color.white);
        mat.SetFloat("_Metallic", 0f);
        if (normal != null) { mat.SetTexture("_BumpMap", normal); mat.EnableKeyword("_NORMALMAP"); }
        if (ms != null)
        {
            mat.SetTexture("_MetallicGlossMap", ms);
            mat.EnableKeyword("_METALLICSPECGLOSSMAP");
            mat.SetFloat("_Smoothness", 1f);
        }
        else if (at.suavidadEnAlfa)
        {
            mat.SetFloat("_Smoothness", 1f);
            mat.SetFloat("_SmoothnessTextureChannel", 1f);
            mat.EnableKeyword("_SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A");
        }
        else mat.SetFloat("_Smoothness", 0.3f);
        EditorUtility.SetDirty(mat);
        AssetDatabase.SaveAssets();
        return mat;
    }

    [MenuItem("REDES-VR/Modelos/M5 Aula/2. Informe", false, 501)]
    public static void Informe()
    {
        if (!SinPlay()) return;
        var sb = new StringBuilder("M5 Aula v2 - " + System.DateTime.Now + "\n");
        int total = 0;
        foreach (var (n, _) in Tabla)
        {
            sb.AppendLine("== " + n);
            var go = AssetDatabase.LoadAssetAtPath<GameObject>(Modelos + n + ".fbx");
            if (go == null) { sb.AppendLine("NO ENCONTRADO"); continue; }
            if (!File.Exists(Antes(n))) sb.AppendLine("Sin foto previa (no aplicado): solo estado actual.");
            else
            {
                int fallos = 0;
                var ahora = Leer(Foto(n));
                foreach (var kv in Leer(File.ReadAllText(Antes(n))))
                {
                    if (System.Array.IndexOf(Esperados, kv.Key) >= 0) continue;
                    if (!ahora.TryGetValue(kv.Key, out var v)) { sb.AppendLine("FALTA " + kv.Key); fallos++; continue; }
                    float max = 0f;
                    for (int i = 0; i < v.Length && i < kv.Value.Length; i++) max = Mathf.Max(max, Mathf.Abs(v[i] - kv.Value[i]));
                    if (max > 0.00002f) { sb.AppendLine("DIFIERE " + kv.Key + " max " + max.ToString("0.000000", CultureInfo.InvariantCulture)); fallos++; }
                }
                sb.AppendLine("Transformaciones y bounds contra la foto previa. Fallos: " + fallos);
                total += fallos;
            }
            foreach (var mf in go.GetComponentsInChildren<MeshFilter>(true))
            {
                var m = mf.sharedMesh;
                var r = mf.GetComponent<MeshRenderer>();
                if (m == null || r == null) continue;
                long tris = 0;
                for (int s = 0; s < m.subMeshCount; s++) tris += (long)m.GetIndexCount(s) / 3;
                var nombres = new List<string>();
                foreach (var mm in r.sharedMaterials) nombres.Add(mm != null ? mm.name : "NULO");
                sb.AppendLine($"{mf.name}: submallas {m.subMeshCount}, tris {tris}, UV2 {(m.uv2.Length > 0 ? "si" : "no")}, {string.Join(",", nombres)}");
            }
        }
        string file = Path.Combine(Proyecto, "Logs/m5_aula.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        File.WriteAllText(file, sb.ToString());
        if (total > 0) Debug.LogWarning("[M5] " + file + "\n" + sb); else Debug.Log("[M5] " + file + "\n" + sb);
    }

    [MenuItem("REDES-VR/Modelos/M5 Aula/3. Revertir", false, 502)]
    public static void Revertir()
    {
        if (!SinPlay()) return;
        int n = 0;
        foreach (var (fbx, _) in Tabla)
        {
            string a = Path.Combine(Backup, fbx + ".fbx"), b = Path.Combine(Backup, fbx + ".fbx.meta");
            if (!File.Exists(a) || !File.Exists(b)) continue;
            string p = Modelos + fbx + ".fbx";
            File.Copy(a, Disco(p), true);
            File.Copy(b, Disco(p + ".meta"), true);
            AssetDatabase.ImportAsset(p, ImportAssetOptions.ForceUpdate);
            n++;
        }
        AssetDatabase.Refresh();
        Debug.Log("[M5] Revertidos " + n + " modelos (FBX y .meta). Atlas y materiales nuevos quedan sin uso.");
    }

    // ------------------------------------------------------------------ foto de transformaciones y bounds
    static string Foto(string n)
    {
        var sb = new StringBuilder();
        var ci = CultureInfo.InvariantCulture;
        var go = AssetDatabase.LoadAssetAtPath<GameObject>(Modelos + n + ".fbx");
        if (go != null)
        {
            var root = go.transform;
            foreach (var t in go.GetComponentsInChildren<Transform>(true))
            {
                var p = t.localPosition; var q = t.localRotation; var s = t.localScale;
                if (q.w < 0f) q = new Quaternion(-q.x, -q.y, -q.z, -q.w);
                string id = n + "|" + (t == root ? "(raiz)" : t.name);
                sb.AppendLine("T|" + id + "=" + string.Join(";", new[] { p.x, p.y, p.z, q.x, q.y, q.z, q.w, s.x, s.y, s.z }.Select(f => f.ToString("R", ci))));
                var mf = t.GetComponent<MeshFilter>();
                var mc = t.GetComponent<MeshCollider>();
                var mesh = mf != null ? mf.sharedMesh : (mc != null ? mc.sharedMesh : null);
                if (mesh == null) continue;
                var b = mesh.bounds;
                var a = b.min; var c = b.max;
                sb.AppendLine("B|" + id + "=" + string.Join(";", new[] { a.x, a.y, a.z, c.x, c.y, c.z }.Select(f => f.ToString("R", ci))));
            }
        }
        return sb.ToString();
    }

    static Dictionary<string, float[]> Leer(string texto)
    {
        var d = new Dictionary<string, float[]>();
        foreach (var linea in texto.Split('\n'))
        {
            int i = linea.IndexOf('=');
            if (i < 0) continue;
            var partes = linea.Substring(i + 1).Trim().Split(';');
            var v = new float[partes.Length];
            for (int k = 0; k < v.Length; k++) v[k] = float.Parse(partes[k], CultureInfo.InvariantCulture);
            d[linea.Substring(0, i)] = v;
        }
        return d;
    }

    static bool SinPlay()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) { Debug.LogError("[M5] Sal del Play primero."); return false; }
        return true;
    }
}
#endif
