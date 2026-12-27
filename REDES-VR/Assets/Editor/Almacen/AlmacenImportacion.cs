// =============================================================================
// AlmacenImportacion.cs  -  REDES-VR (Editor): importa los FBX y texturas de Assets/Models/Almacen.
//  - AlmacenModelPostprocessor: cada malla *_Colision queda como MeshCollider sin renderer.
//  - Preparar(): escala 1, normales del FBX, UV2 de Blender, texturas (normal / mascara sin sRGB / aniso 8)
//    y materiales compartidos por nombre en Assets/Models/Materials (como el resto del proyecto).
// Lo llama AlmacenBuilder; solo cambia assets, nunca la escena.
// =============================================================================
#if UNITY_EDITOR
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

public class AlmacenModelPostprocessor : AssetPostprocessor
{
    void OnPostprocessModel(GameObject root)
    {
        if (!assetPath.StartsWith(AlmacenImportacion.Carpeta)) return;
        // el conector llevara Rigidbody en el hito 2: su colision debe ser convexa
        bool convexo = Path.GetFileNameWithoutExtension(assetPath) == "Conector_Corriente";
        foreach (var t in root.GetComponentsInChildren<Transform>(true))
        {
            if (!t.name.EndsWith("_Colision")) continue;
            var mf = t.GetComponent<MeshFilter>();
            if (mf == null || mf.sharedMesh == null) continue;
            var malla = mf.sharedMesh;
            var mr = t.GetComponent<MeshRenderer>();
            if (mr != null) Object.DestroyImmediate(mr);
            Object.DestroyImmediate(mf);
            var mc = t.gameObject.AddComponent<MeshCollider>();
            mc.sharedMesh = malla;
            mc.convex = convexo;
        }
    }
}

public static class AlmacenImportacion
{
    public const string Carpeta = "Assets/Models/Almacen/";
    const string MatDir = "Assets/Models/Materials/";
    const string LedDir = "Assets/ConectorTest/Materials/";

    public static void Preparar(IEnumerable<string> modelos, StringBuilder log)
    {
        Texturas(log);
        var compartidos = new Dictionary<string, Material>();
        foreach (var g in AssetDatabase.FindAssets("t:Material", new[] { MatDir.TrimEnd('/') }))
        {
            var m = AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(g));
            if (m != null && !compartidos.ContainsKey(m.name)) compartidos[m.name] = m;
        }
        foreach (var nombre in modelos)
        {
            string ruta = Carpeta + nombre + ".fbx";
            var mi = (ModelImporter)AssetImporter.GetAtPath(ruta);
            mi.globalScale = 1f; mi.useFileScale = true;
            mi.importCameras = false; mi.importLights = false; mi.importAnimation = false;
            mi.importNormals = ModelImporterNormals.Import;
            mi.importTangents = ModelImporterTangents.CalculateMikk;
            mi.materialImportMode = ModelImporterMaterialImportMode.ImportViaMaterialDescription;
            mi.SaveAndReimport();

            bool cambio = false;
            var mapa = mi.GetExternalObjectMap();
            foreach (var src in AssetDatabase.LoadAllAssetRepresentationsAtPath(ruta).OfType<Material>())
            {
                Material destino = null;
                if (src.name == "LED_On" || src.name == "LED_Off") destino = AssetDatabase.LoadAssetAtPath<Material>(LedDir + src.name + ".mat");
                if (destino == null && !compartidos.TryGetValue(src.name, out destino))
                {
                    destino = Crear(src, log);
                    compartidos[src.name] = destino;
                }
                var id = new AssetImporter.SourceAssetIdentifier(typeof(Material), src.name);
                if (!mapa.TryGetValue(id, out var actual) || actual != destino) { mi.AddRemap(id, destino); cambio = true; }
            }
            // UV2: se respeta la de Blender (LED e interruptor no la llevan a proposito; si al hornear faltara, la genera Preparar)
            if (cambio) mi.SaveAndReimport();
            log.AppendLine($"  OK importado {nombre}");
        }
        Atlas(compartidos, log);
        AssetDatabase.SaveAssets();
    }

    // Almacen_Atlas: color, normal y mascara URP (R metalico, A suavidad).
    static void Atlas(Dictionary<string, Material> compartidos, StringBuilder log)
    {
        if (!compartidos.TryGetValue("Almacen_Atlas", out var m)) { log.AppendLine("  AVISO ningun FBX trae el material Almacen_Atlas"); return; }
        Texture2D T(string n)
        {
            var t = AssetDatabase.LoadAssetAtPath<Texture2D>(Carpeta + n + ".png");
            if (t == null) log.AppendLine("  AVISO falta la textura " + Carpeta + n + ".png");
            return t;
        }
        Texture2D color = T("T_Almacen_Atlas_1K"), normal = T("T_Almacen_N_1K"), mascara = T("T_Almacen_Mask_1K");
        if (color != null) { m.SetTexture("_BaseMap", color); m.SetColor("_BaseColor", Color.white); }
        if (normal != null) { m.SetTexture("_BumpMap", normal); m.EnableKeyword("_NORMALMAP"); }
        if (mascara != null) { m.SetTexture("_MetallicGlossMap", mascara); m.EnableKeyword("_METALLICSPECGLOSSMAP"); m.SetFloat("_Smoothness", 1f); }
        EditorUtility.SetDirty(m);
    }

    // _N / Normal -> Normal map; mascaras (_M, _MS, _Mask, Mascara) sin sRGB; aniso 8 en todas.
    static void Texturas(StringBuilder log)
    {
        int n = 0;
        foreach (var guid in AssetDatabase.FindAssets("t:Texture2D", new[] { Carpeta.TrimEnd('/') }))
        {
            string p = AssetDatabase.GUIDToAssetPath(guid);
            var ti = AssetImporter.GetAtPath(p) as TextureImporter;
            if (ti == null) continue;
            string s = Path.GetFileNameWithoutExtension(p);
            if (EsNormal(s)) ti.textureType = TextureImporterType.NormalMap;
            else { ti.textureType = TextureImporterType.Default; ti.sRGBTexture = !EsMascara(s); }
            ti.anisoLevel = 8;
            ti.mipmapEnabled = true;
            ti.SaveAndReimport();
            n++;
        }
        log.AppendLine($"  OK {n} texturas de Almacen configuradas");
    }

    static bool Tiene(string nombre, params string[] sufijos)
    {
        var partes = nombre.ToLowerInvariant().Split('_');
        return partes.Any(x => sufijos.Contains(x));
    }
    static bool EsNormal(string s) => Tiene(s, "n", "normal");
    static bool EsMascara(string s) => Tiene(s, "m", "ms", "mask", "mascara", "orm");

    static Material Crear(Material src, StringBuilder log)
    {
        var m = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = src.name };
        Color c = src.HasProperty("_BaseColor") ? src.GetColor("_BaseColor") : src.HasProperty("_Color") ? src.GetColor("_Color") : Color.gray;
        m.SetColor("_BaseColor", c);
        m.SetFloat("_Metallic", src.HasProperty("_Metallic") ? src.GetFloat("_Metallic") : 0f);
        m.SetFloat("_Smoothness", src.HasProperty("_Smoothness") ? src.GetFloat("_Smoothness") : 0.35f);

        // texturas que traiga el material del FBX (el atlas del almacen se asigna aparte)
        if (src.HasProperty("_BaseMap") && src.GetTexture("_BaseMap") != null) { m.SetTexture("_BaseMap", src.GetTexture("_BaseMap")); m.SetColor("_BaseColor", Color.white); }
        if (src.HasProperty("_BumpMap") && src.GetTexture("_BumpMap") != null) { m.SetTexture("_BumpMap", src.GetTexture("_BumpMap")); m.EnableKeyword("_NORMALMAP"); }
        AssetDatabase.CreateAsset(m, MatDir + src.name + ".mat");
        log.AppendLine("  material nuevo " + src.name);
        return m;
    }
}
#endif
