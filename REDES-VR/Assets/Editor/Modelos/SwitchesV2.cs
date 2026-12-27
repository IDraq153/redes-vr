// =============================================================================
// SwitchesV2.cs  -  REDES-VR (Editor, hito M4c: switches v2 y variante capa 3 para MLS1)
// Menu: REDES-VR > Modelos > M4c Switches v2 >
//   1. Aplicar   (respaldo, Switch_1U.fbx v2, Switch_L3_1U.fbx, atlas EqSw2_/EqSw2L3_,
//                 y cambia SOLO sharedMesh/material del renderer Switch_1U_Body de MLS1)
//   2. Informe   (Logs/m4c_switches.txt)
//   3. Revertir  (restaura Switch_1U.fbx + .meta anteriores y el cuerpo de MLS1; no borra nada)
// Repetir "Montar MLS1" => volver a ejecutar 1. Aplicar.
// No toca objetos, sockets, LED, deviceId ni componentes. No toca el router ni EqRed_Equipos.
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

public static class SwitchesV2
{
    const string Menu = "REDES-VR/Modelos/M4c Switches v2/";
    const string Datos = "Assets/Editor/Modelos/M4c_Datos~";
    const string Modelos = "Assets/Models";
    const string Mats = "Assets/Models/Materials";
    const string Texs = "Assets/Models/Texturas";
    const string FbxAcceso = "Assets/Models/Switch_1U.fbx";
    const string FbxL3 = "Assets/Models/Switch_L3_1U.fbx";
    const string Cuerpo = "Switch_1U_Body";
    const string MatAcceso = "EqSw2_Equipos";
    const string MatL3 = "EqSw2_Equipos_L3";
    const string IdL3 = "MLS1";
    const string CopiaEscena = "Assets/Scenes/Respaldo/DataCenter_pre-M4c.unity";

    static readonly string[] Fbx = { "Switch_1U", "Switch_L3_1U" };
    static readonly string[] Prefijos = { "EqSw2_", "EqSw2L3_" };
    static readonly string[] Mapas = { "Color", "Normal", "Mascara" };

    static string Abs(string rel) => Path.Combine(Path.GetFullPath(Path.Combine(Application.dataPath, "..")), rel);
    static string Respaldo => Abs("Logs/backup_m4c");
    static string Antes => Path.Combine(Respaldo, "antes.txt");

    // ================================================================ 1
    [MenuItem(Menu + "1. Aplicar", false, 330)]
    public static void Aplicar()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) { Debug.LogError("[M4c] Sal del Play primero."); return; }
        var faltan = Fbx.Select(f => $"{Datos}/{f}.fbx")
            .Concat(Prefijos.SelectMany(p => Mapas.Select(m => $"{Datos}/{p}{m}.png")))
            .Where(r => !File.Exists(Abs(r))).ToList();
        if (faltan.Count > 0) { Debug.LogError("[M4c] Faltan datos: " + string.Join(", ", faltan)); return; }

        // Respaldo: solo la primera vez (nunca se pisa con los archivos ya cambiados).
        Directory.CreateDirectory(Respaldo);
        Guardar(FbxAcceso);
        Guardar(FbxAcceso + ".meta");
        if (!File.Exists(Antes)) File.WriteAllLines(Antes, Foto().ToArray());

        SwitchSetup.EnsureFolder(Texs);
        SwitchSetup.EnsureFolder(Mats);
        foreach (var p in Prefijos)
            foreach (var m in Mapas) File.Copy(Abs($"{Datos}/{p}{m}.png"), Abs($"{Texs}/{p}{m}.png"), true);
        foreach (var f in Fbx) File.Copy(Abs($"{Datos}/{f}.fbx"), Abs($"{Modelos}/{f}.fbx"), true);
        AssetDatabase.Refresh();
        foreach (var p in Prefijos) AjustarTexturas(p);

        var acceso = CrearMaterial(MatAcceso, Prefijos[0]);
        var capa3 = CrearMaterial(MatL3, Prefijos[1]);
        if (acceso == null || capa3 == null) return;
        if (!Importar(FbxAcceso, MatAcceso, acceso) || !Importar(FbxL3, MatL3, capa3)) return;
        AssetDatabase.SaveAssets();

        var mallaL3 = AssetDatabase.LoadAllAssetsAtPath(FbxL3).OfType<Mesh>().FirstOrDefault(m => m.name == Cuerpo);
        if (mallaL3 == null) { Debug.LogError($"[M4c] No encuentro la malla {Cuerpo} en {FbxL3}"); return; }
        CambiarMls(mallaL3, new[] { capa3 });
        Informe();
    }

    static void Guardar(string rel)
    {
        string o = Abs(rel), d = Path.Combine(Respaldo, Path.GetFileName(rel));
        if (File.Exists(o) && !File.Exists(d)) File.Copy(o, d);
    }

    static bool Importar(string fbx, string nombreMat, Material mat)
    {
        var mi = AssetImporter.GetAtPath(fbx) as ModelImporter;
        if (mi == null) { Debug.LogError("[M4c] No se importo " + fbx); return false; }
        if (fbx == FbxL3 && AssetImporter.GetAtPath(FbxAcceso) is ModelImporter src)
        {   // mismos ajustes de importacion que el switch de acceso
            mi.globalScale = src.globalScale;
            mi.useFileScale = src.useFileScale;
            mi.meshCompression = src.meshCompression;
            mi.isReadable = src.isReadable;
            mi.importCameras = src.importCameras;
            mi.importLights = src.importLights;
            mi.importAnimation = src.importAnimation;
        }
        mi.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), nombreMat), mat);
        mi.SaveAndReimport();
        return true;
    }

    static void AjustarTexturas(string prefijo)
    {
        foreach (var n in Mapas)
        {
            var ti = AssetImporter.GetAtPath($"{Texs}/{prefijo}{n}.png") as TextureImporter;
            if (ti == null) { Debug.LogError("[M4c] Falta la textura " + prefijo + n); continue; }
            bool normal = n == "Normal";
            ti.textureType = normal ? TextureImporterType.NormalMap : TextureImporterType.Default;
            if (!normal)
            {
                ti.sRGBTexture = n == "Color";
                ti.alphaSource = TextureImporterAlphaSource.FromInput;
                ti.alphaIsTransparency = false;
            }
            ti.maxTextureSize = 1024;
            ti.wrapMode = TextureWrapMode.Clamp;
            ti.anisoLevel = 8;
            ti.mipmapEnabled = true;
            ti.textureCompression = TextureImporterCompression.CompressedHQ;
            ti.SaveAndReimport();
        }
    }

    static Material CrearMaterial(string nombre, string prefijo)
    {
        var lit = Shader.Find("Universal Render Pipeline/Lit");
        if (lit == null) { Debug.LogError("[M4c] No encuentro el shader URP Lit."); return null; }
        string path = $"{Mats}/{nombre}.mat";
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m == null) { m = new Material(lit) { name = nombre }; AssetDatabase.CreateAsset(m, path); }
        Texture2D T(string n) => AssetDatabase.LoadAssetAtPath<Texture2D>($"{Texs}/{prefijo}{n}.png");
        m.SetTexture("_BaseMap", T("Color"));
        m.SetTexture("_MainTex", T("Color"));
        m.SetColor("_BaseColor", Color.white);
        m.SetColor("_Color", Color.white);
        m.SetTexture("_BumpMap", T("Normal"));
        m.EnableKeyword("_NORMALMAP");
        m.SetTexture("_MetallicGlossMap", T("Mascara"));
        m.EnableKeyword("_METALLICSPECGLOSSMAP");
        m.SetFloat("_Smoothness", 1f);          // multiplica el alfa de la mascara
        m.SetFloat("_SmoothnessTextureChannel", 0f);
        m.enableInstancing = true;
        EditorUtility.SetDirty(m);
        return m;
    }

    // ================================================================ escena
    // Switches de la escena abierta: padres de los nodos Switch_1U_Body.
    static List<Transform> Instancias() =>
        Object.FindObjectsByType<Transform>(FindObjectsInactive.Include)
            .Where(t => t.name == Cuerpo && t.parent != null)
            .Select(t => t.parent).ToList();

    static bool EsL3(Transform sw) => sw.GetComponentsInChildren<PortSocket>(true).Any(p => p.deviceId == IdL3);

    static void CambiarMls(Mesh malla, Material[] mats)
    {
        var escena = EditorSceneManager.GetActiveScene();
        var mls = Instancias().Where(EsL3).ToList();
        if (mls.Count == 0)
        {
            Debug.LogWarning("[M4c] No hay MLS1 en la escena abierta. Abre DataCenter.unity (o ejecuta Montar MLS1) y repite.");
            return;
        }
        bool limpia = !escena.isDirty;
        if (!File.Exists(Abs(CopiaEscena)))
        {
            SwitchSetup.EnsureFolder("Assets/Scenes/Respaldo");
            EditorSceneManager.SaveScene(escena, CopiaEscena, true);
        }
        int n = 0;
        foreach (var sw in mls)
        {
            var body = sw.Find(Cuerpo);
            var mf = body != null ? body.GetComponent<MeshFilter>() : null;
            var mr = body != null ? body.GetComponent<MeshRenderer>() : null;
            if (mf == null || mr == null) { Debug.LogWarning("[M4c] MLS1 sin MeshFilter/MeshRenderer en " + Cuerpo); continue; }
            if (mf.sharedMesh == malla && mr.sharedMaterials.SequenceEqual(mats)) continue;
            mf.sharedMesh = malla;
            mr.sharedMaterials = mats;
            foreach (Component c in new Component[] { mf, mr })
            {
                EditorUtility.SetDirty(c);
                if (PrefabUtility.IsPartOfPrefabInstance(c)) PrefabUtility.RecordPrefabInstancePropertyModifications(c);
            }
            n++;
        }
        if (n == 0) return;
        EditorSceneManager.MarkSceneDirty(escena);
        if (limpia) EditorSceneManager.SaveScene(escena);
        else Debug.LogWarning("[M4c] La escena ya tenia cambios sin guardar: guardala tu (Ctrl+S) para conservar el cambio de MLS1.");
    }

    // ================================================================ 2
    static string Ruta(Transform t) => t.parent == null ? t.name : Ruta(t.parent) + "/" + t.name;

    static List<string> Foto()
    {
        var ci = CultureInfo.InvariantCulture;
        var l = new List<string>();
        foreach (var i in Instancias())
            foreach (var t in i.GetComponentsInChildren<Transform>(true))
                if (t.name.StartsWith("Socket_") || t.name.StartsWith("LED_"))
                    l.Add(string.Format(ci, "{0}|{1:F6}|{2:F6}|{3:F6}", Ruta(t), t.position.x, t.position.y, t.position.z));
        l.Sort(System.StringComparer.Ordinal);
        return l;
    }

    [MenuItem(Menu + "2. Informe", false, 331)]
    public static void Informe()
    {
        var sb = new StringBuilder();
        sb.AppendLine("M4c - informe de switches v2 - " + System.DateTime.Now);
        int avisos = 0;
        var inst = Instancias();
        foreach (var i in inst)
        {
            bool l3 = EsL3(i);
            var body = i.Find(Cuerpo);
            var mf = body != null ? body.GetComponent<MeshFilter>() : null;
            var mr = body != null ? body.GetComponent<MeshRenderer>() : null;
            string fbx = mf != null && mf.sharedMesh != null ? AssetDatabase.GetAssetPath(mf.sharedMesh) : "NINGUNO";
            string mat = mr != null && mr.sharedMaterial != null ? mr.sharedMaterial.name : "NINGUNO";
            int tris = 0, renderers = 0;
            foreach (var f in i.GetComponentsInChildren<MeshFilter>(true))
                if (f.sharedMesh != null) { renderers++; tris += f.sharedMesh.triangles.Length / 3; }
            bool bien = fbx == (l3 ? FbxL3 : FbxAcceso) && mat == (l3 ? MatL3 : MatAcceso) && tris <= 6000;
            if (!bien) avisos++;
            sb.AppendLine($"{Ruta(i)}{(l3 ? " (MLS1)" : "")}: {tris} tris, {renderers} mallas, malla {fbx}, material {mat}{(bien ? "" : "  AVISO")}");
        }
        if (File.Exists(Antes))
        {
            var antes = File.ReadAllLines(Antes);
            var ahora = Foto();
            var previo = antes.Select(a => a.Split('|')).GroupBy(a => a[0]).ToDictionary(g => g.Key, g => g.First());
            float peor = 0f;
            int distintos = System.Math.Abs(antes.Length - ahora.Count);
            foreach (var linea in ahora)
            {
                var b = linea.Split('|');
                if (!previo.TryGetValue(b[0], out var a)) { distintos++; continue; }
                float d = Vector3.Distance(V(a), V(b)) * 1000f;
                peor = Mathf.Max(peor, d);
                if (d > 0.01f) distintos++;
            }
            avisos += distintos;
            sb.AppendLine($"Sockets y LED: antes {antes.Length}, ahora {ahora.Count}, peor desplazamiento {peor:0.000} mm, diferencias {distintos}");
        }
        else sb.AppendLine("Sin foto previa (ejecuta 1. Aplicar).");
        sb.AppendLine($"Switches: {inst.Count} (en DataCenter se esperan 3, uno MLS1). Avisos: {avisos}");
        string file = Abs("Logs/m4c_switches.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        File.WriteAllText(file, sb.ToString());
        Debug.Log($"[M4c] Informe: {file} ({avisos} avisos)\n{sb}");
    }

    static Vector3 V(string[] p)
    {
        var ci = CultureInfo.InvariantCulture;
        return new Vector3(float.Parse(p[1], ci), float.Parse(p[2], ci), float.Parse(p[3], ci));
    }

    // ================================================================ 3
    [MenuItem(Menu + "3. Revertir", false, 332)]
    public static void Revertir()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) { Debug.LogError("[M4c] Sal del Play primero."); return; }
        string copia = Path.Combine(Respaldo, "Switch_1U.fbx");
        if (!File.Exists(copia)) { Debug.LogError("[M4c] No hay respaldo en " + Respaldo); return; }
        File.Copy(copia, Abs(FbxAcceso), true);
        if (File.Exists(copia + ".meta")) File.Copy(copia + ".meta", Abs(FbxAcceso + ".meta"), true);
        AssetDatabase.Refresh();
        AssetDatabase.ImportAsset(FbxAcceso);

        var modelo = AssetDatabase.LoadAssetAtPath<GameObject>(FbxAcceso);
        var body = modelo != null ? modelo.transform.Find(Cuerpo) : null;
        if (body == null) { Debug.LogError("[M4c] El FBX restaurado no tiene " + Cuerpo); return; }
        CambiarMls(body.GetComponent<MeshFilter>().sharedMesh, body.GetComponent<MeshRenderer>().sharedMaterials);
        Debug.Log("[M4c] Revertido. Switch_L3_1U.fbx, los materiales y texturas EqSw2 quedan sin uso.");
    }
}
#endif
