// =============================================================================
// RoutersV2.cs  -  REDES-VR (Editor, hito M4d: routers R1, RA1 y R2 con volumen)
// Menu: REDES-VR > Modelos > M4d Routers v2 >
//   1. Aplicar    (respaldo, sobrescribe Router_1U.fbx, atlas EqRt2_, material propio EqRt2_Router)
//   2. Informe    (Logs/m4d_routers.txt: material, tris y comparacion de sockets y LED)
//   3. Revertir   (restaura FBX y .meta desde Logs/backup_m4d: lo que habia antes, M4a u original)
// No toca el switch ni EqRed_Equipos, no modifica ni guarda la escena, no borra archivos.
// OJO: si despues se vuelve a ejecutar "M4a > 1. Aplicar", el router regresa al modelo M4a.
// =============================================================================
#if UNITY_EDITOR
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

public static class RoutersV2
{
    const string Menu = "REDES-VR/Modelos/M4d Routers v2/";
    const string Datos = "Assets/Editor/Modelos/M4d_Datos~";
    const string Modelos = "Assets/Models";
    const string Mats = "Assets/Models/Materials";
    const string Texs = "Assets/Models/Texturas";
    const string Mat = "EqRt2_Router";
    const string Fbx = "Router_1U";

    static readonly string[] Texturas = { "EqRt2_Color", "EqRt2_Normal", "EqRt2_Mascara" };

    static string Raiz => Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
    static string Abs(string rel) => Path.Combine(Raiz, rel);
    static string Respaldo => Abs("Logs/backup_m4d");
    static string Antes => Path.Combine(Respaldo, "antes.txt");

    // ================================================================ 1
    [MenuItem(Menu + "1. Aplicar", false, 340)]
    public static void Aplicar()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) { Debug.LogError("[M4d] Sal del Play primero."); return; }
        if (!File.Exists(Abs($"{Datos}/{Fbx}.fbx"))) { Debug.LogError($"[M4d] Falta {Datos}/{Fbx}.fbx"); return; }
        foreach (var t in Texturas)
            if (!File.Exists(Abs($"{Datos}/{t}.png"))) { Debug.LogError($"[M4d] Falta {Datos}/{t}.png"); return; }

        // Respaldo: solo la primera vez (nunca se pisa con los archivos ya cambiados).
        Directory.CreateDirectory(Respaldo);
        Guardar($"{Modelos}/{Fbx}.fbx");
        Guardar($"{Modelos}/{Fbx}.fbx.meta");
        if (!File.Exists(Antes)) File.WriteAllLines(Antes, Foto().ToArray());

        SwitchSetup.EnsureFolder(Texs);
        SwitchSetup.EnsureFolder(Mats);
        foreach (var t in Texturas) File.Copy(Abs($"{Datos}/{t}.png"), Abs($"{Texs}/{t}.png"), true);
        File.Copy(Abs($"{Datos}/{Fbx}.fbx"), Abs($"{Modelos}/{Fbx}.fbx"), true);
        AssetDatabase.Refresh();
        AjustarTexturas();
        var mat = CrearMaterial();
        if (mat == null) return;

        var mi = AssetImporter.GetAtPath($"{Modelos}/{Fbx}.fbx") as ModelImporter;
        if (mi == null) { Debug.LogError("[M4d] No se importo " + Fbx); return; }
        mi.RemoveRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), "EqRed_Equipos"));   // resto de M4a
        mi.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), Mat), mat);
        mi.SaveAndReimport();
        AssetDatabase.SaveAssets();
        Debug.Log("[M4d] Aplicado. La escena no se modifico.");
        Informe();
    }

    static void Guardar(string rel)
    {
        string o = Abs(rel), d = Path.Combine(Respaldo, Path.GetFileName(rel));
        if (File.Exists(o) && !File.Exists(d)) File.Copy(o, d);
    }

    static void AjustarTexturas()
    {
        foreach (var n in Texturas)
        {
            var ti = AssetImporter.GetAtPath($"{Texs}/{n}.png") as TextureImporter;
            if (ti == null) { Debug.LogError("[M4d] Falta la textura " + n); continue; }
            bool normal = n == "EqRt2_Normal";
            ti.textureType = normal ? TextureImporterType.NormalMap : TextureImporterType.Default;
            if (!normal)
            {
                ti.sRGBTexture = n == "EqRt2_Color";
                ti.alphaSource = TextureImporterAlphaSource.FromInput;
                ti.alphaIsTransparency = false;
            }
            ti.maxTextureSize = 1024;
            ti.wrapMode = TextureWrapMode.Clamp;
            ti.anisoLevel = 8;          // el frente se mira muy en angulo
            ti.mipmapEnabled = true;
            ti.textureCompression = TextureImporterCompression.CompressedHQ;
            ti.SaveAndReimport();
        }
    }

    static Texture2D Tex(string n) => AssetDatabase.LoadAssetAtPath<Texture2D>($"{Texs}/{n}.png");

    static Material CrearMaterial()
    {
        var lit = Shader.Find("Universal Render Pipeline/Lit");
        if (lit == null) { Debug.LogError("[M4d] No encuentro el shader URP Lit."); return null; }
        string path = $"{Mats}/{Mat}.mat";
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m == null) { m = new Material(lit) { name = Mat }; AssetDatabase.CreateAsset(m, path); }
        m.SetTexture("_BaseMap", Tex("EqRt2_Color"));
        m.SetTexture("_MainTex", Tex("EqRt2_Color"));
        m.SetColor("_BaseColor", Color.white);
        m.SetColor("_Color", Color.white);
        m.SetTexture("_BumpMap", Tex("EqRt2_Normal"));
        m.EnableKeyword("_NORMALMAP");
        m.SetTexture("_MetallicGlossMap", Tex("EqRt2_Mascara"));
        m.EnableKeyword("_METALLICSPECGLOSSMAP");
        m.SetFloat("_Smoothness", 1f);          // multiplica el alfa de la mascara
        m.SetFloat("_SmoothnessTextureChannel", 0f);
        m.enableInstancing = true;
        EditorUtility.SetDirty(m);
        AssetDatabase.SaveAssets();
        return m;
    }

    // ================================================================ 2
    // Instancias en la escena abierta: padres de los nodos *_Body.
    static List<Transform> Instancias() =>
        Object.FindObjectsByType<Transform>(FindObjectsInactive.Include)
            .Where(t => t.name == "Router_1U_Body" && t.parent != null)
            .Select(t => t.parent).ToList();

    static string Ruta(Transform t) => t.parent == null ? t.name : Ruta(t.parent) + "/" + t.name;

    // Una linea por socket y LED: ruta|x|y|z (mundo, metros).
    static List<string> Foto()
    {
        var l = new List<string>();
        var ci = CultureInfo.InvariantCulture;
        foreach (var i in Instancias())
            foreach (var t in i.GetComponentsInChildren<Transform>(true))
                if (t.name.StartsWith("Socket_") || t.name.StartsWith("LED_"))
                    l.Add(string.Format(ci, "{0}|{1:F6}|{2:F6}|{3:F6}", Ruta(t), t.position.x, t.position.y, t.position.z));
        l.Sort(System.StringComparer.Ordinal);
        return l;
    }

    [MenuItem(Menu + "2. Informe", false, 341)]
    public static void Informe()
    {
        var sb = new StringBuilder();
        sb.AppendLine("M4d - informe de routers - " + System.DateTime.Now);
        int avisos = 0;
        var inst = Instancias();
        foreach (var i in inst)
        {
            int tris = 0, mallas = 0;
            var mats = new List<string>();
            foreach (var mf in i.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf.sharedMesh == null) continue;
                mallas++;
                tris += mf.sharedMesh.triangles.Length / 3;
                if (mf.name.EndsWith("_Body") && mf.TryGetComponent<MeshRenderer>(out var r))
                    mats.Add(r.sharedMaterial != null ? r.sharedMaterial.name : "NINGUNO");
            }
            bool bien = mats.Count == 1 && mats[0] == Mat;
            if (!bien) avisos++;
            sb.AppendLine($"{Ruta(i)}: {tris} tris, {mallas} mallas, material del cuerpo {string.Join(",", mats)}{(bien ? "" : "  AVISO")}");
        }

        if (File.Exists(Antes))
        {
            var antes = File.ReadAllLines(Antes);
            var ahora = Foto();
            float peor = 0f;
            int distintos = antes.Length == ahora.Count ? 0 : 1;
            for (int k = 0; k < Mathf.Min(antes.Length, ahora.Count); k++)
            {
                var a = antes[k].Split('|');
                var b = ahora[k].Split('|');
                if (a[0] != b[0]) { distintos++; continue; }
                float d = Vector3.Distance(V(a), V(b)) * 1000f;
                peor = Mathf.Max(peor, d);
                if (d > 0.01f) distintos++;
            }
            avisos += distintos;
            sb.AppendLine($"Sockets y LED: antes {antes.Length}, ahora {ahora.Count}, peor desplazamiento {peor:0.000} mm, diferencias {distintos}");
        }
        else sb.AppendLine("Sin foto previa (ejecuta 1. Aplicar).");

        sb.AppendLine($"Instancias: {inst.Count} (en DataCenter se esperan 3: R1, RA1, R2). Avisos: {avisos}");
        string file = Abs("Logs/m4d_routers.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        File.WriteAllText(file, sb.ToString());
        Debug.Log($"[M4d] Informe: {file} ({avisos} avisos)\n{sb}");
    }

    static Vector3 V(string[] p)
    {
        var ci = CultureInfo.InvariantCulture;
        return new Vector3(float.Parse(p[1], ci), float.Parse(p[2], ci), float.Parse(p[3], ci));
    }

    // ================================================================ 3
    [MenuItem(Menu + "3. Revertir", false, 342)]
    public static void Revertir()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) { Debug.LogError("[M4d] Sal del Play primero."); return; }
        if (!Directory.Exists(Respaldo)) { Debug.LogError("[M4d] No hay respaldo en " + Respaldo); return; }
        Restaurar($"{Modelos}/{Fbx}.fbx");
        Restaurar($"{Modelos}/{Fbx}.fbx.meta");
        AssetDatabase.Refresh();
        AssetDatabase.ImportAsset($"{Modelos}/{Fbx}.fbx");
        Debug.Log("[M4d] Revertido. El material EqRt2_Router y las texturas EqRt2_ quedan sin uso.");
    }

    static void Restaurar(string rel)
    {
        string d = Path.Combine(Respaldo, Path.GetFileName(rel));
        if (File.Exists(d)) File.Copy(d, Abs(rel), true);
    }
}
#endif
