// =============================================================================
// CablesTubulares.cs  -  REDES-VR (M2: cables v3)
// Menu REDES-VR > Modelos > M2 Cables >
//   1. Aplicar   : respaldo Scenes/Respaldo/<escena>_pre-M2.unity (solo la 1.a vez), importa el atlas y
//                  la normal, actualiza Cable_Tubular.mat (mismo asset: AulaMlsBuilder sigue valiendo),
//                  pone CableTubular en todos los CableLineRenderer y guarda. Idempotente.
//                  Antes aplica las correcciones de la revision (Cable_1 y conectores de la repisa).
//   2. Informe   : Logs/cables_tubular.txt (largo, tipo, y en Play radio minimo y triangulos).
//   3. Revertir  : devuelve material y ajustes v2 y, si existe CableTubular_v2.cs.txt, el script v2.
// Los cables son dinamicos: no llevan Contribute GI. No hace falta hornear.
// =============================================================================
#if UNITY_EDITOR
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class CablesTubulares
{
    const string Dir = "Assets/Models/Materials/";
    const string MatPath = Dir + "Cable_Tubular.mat";
    const string BasePath = Dir + "Cable_PVC_BaseColor.png";
    const string NormalPath = Dir + "Cable_PVC_Normal.png";
    const string ColoresV2 = Dir + "Cable_Tubular_Colores.png";
    const string ScriptPath = "Assets/Scripts/Cables/CableTubular.cs";
    const string ScriptV2 = "Assets/Editor/Pulido/CableTubular_v2.cs.txt";
    const string BackupDir = "Assets/Scenes/Respaldo";
    static string LogPath => Path.GetFullPath(Path.Combine(Application.dataPath, "../Logs/cables_tubular.txt"));

    [MenuItem("REDES-VR/Modelos/M2 Cables/1. Aplicar", false, 400)]
    public static void Aplicar()
    {
        if (!Comprobar(out var scene)) return;
        if (AssetDatabase.LoadAssetAtPath<Texture2D>(BasePath) == null || AssetDatabase.LoadAssetAtPath<Texture2D>(NormalPath) == null)
        { EditorUtility.DisplayDialog("M2 Cables", "Faltan " + BasePath + " o " + NormalPath, "OK"); return; }
        var log = new StringBuilder("M2 Cables v3  " + System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + scene.path + "\n");

        string bk = BackupDir + "/" + scene.name + "_pre-M2.unity";
        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(bk) == null)
        {
            if (!AssetDatabase.IsValidFolder(BackupDir)) AssetDatabase.CreateFolder("Assets/Scenes", "Respaldo");
            EditorSceneManager.SaveScene(scene);
            if (!AssetDatabase.CopyAsset(scene.path, bk)) { log.AppendLine("ERROR: no se pudo crear el respaldo; no se cambia nada."); Escribir(log); return; }
            log.AppendLine("Respaldo: " + bk);
        }
        else log.AppendLine("Respaldo ya existia (no se pisa): " + bk);

        Importar(BasePath, false);
        Importar(NormalPath, true);
        var m = AssetDatabase.LoadAssetAtPath<Material>(MatPath);
        if (m == null)
        {
            m = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = "Cable_Tubular" };
            AssetDatabase.CreateAsset(m, MatPath);
        }
        m.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>(BasePath));
        m.SetTexture("_BumpMap", AssetDatabase.LoadAssetAtPath<Texture2D>(NormalPath));
        m.SetFloat("_BumpScale", 0.6f);
        m.EnableKeyword("_NORMALMAP");
        m.SetColor("_BaseColor", Color.white);
        m.SetFloat("_Metallic", 0f);
        m.SetFloat("_Smoothness", 0.45f);
        m.enableInstancing = true;
        EditorUtility.SetDirty(m);

        Correcciones(scene, log);
        int total = Configurar(m, 10, 0.0029f, 0.5f, log);
        log.AppendLine($"Total {total} cables.");
        AssetDatabase.SaveAssets();
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        Escribir(log);
    }

    // ------------------------------------------------------------ correcciones de la revision
    // Idempotente: fija valores absolutos y solo toca lo que difiere. Busca por cableId + endpoint.
    static void Correcciones(UnityEngine.SceneManagement.Scene scene, StringBuilder log)
    {
        log.AppendLine("Correcciones de la revision:");
        bool ok = true, respaldado = false;
        var plugs = Object.FindObjectsByType<CableConnector>(FindObjectsInactive.Include);
        CableConnector Plug(string id, string extremo)
        {
            CableConnector r = null; int n = 0;
            foreach (var p in plugs) if (p.cableId == id && p.endpoint == extremo) { r = p; n++; }
            if (n == 1) return r;
            log.AppendLine($"  FALLO: {id}.{extremo}: {n} conectores (se esperaba 1)");
            ok = false;
            return null;
        }
        void Antes()                                 // respaldo propio, solo la 1.a vez que hay algo que cambiar
        {
            if (respaldado) return;
            respaldado = true;
            string bk = BackupDir + "/" + scene.name + "_pre-correcciones.unity";
            if (AssetDatabase.LoadAssetAtPath<SceneAsset>(bk) != null) return;
            EditorSceneManager.SaveScene(scene);
            if (AssetDatabase.CopyAsset(scene.path, bk)) log.AppendLine("  Respaldo: " + bk);
            else { log.AppendLine("  FALLO: no se pudo crear " + bk); ok = false; }
        }
        void Guardar(Object o)
        {
            EditorUtility.SetDirty(o);
            PrefabUtility.RecordPrefabInstancePropertyModifications(o);
        }
        void Mover(string id, string extremo, float x, float z)     // x o z = NaN: no se cambia
        {
            var p = Plug(id, extremo);
            if (p == null) return;
            var t = p.transform;
            Vector3 a = t.position, d = new Vector3(float.IsNaN(x) ? a.x : x, a.y, float.IsNaN(z) ? a.z : z);
            if ((d - a).sqrMagnitude > 1e-8f) { Antes(); t.position = d; Guardar(t); }
            var f = t.position;
            bool bien = (f - d).sqrMagnitude <= 1e-8f;
            ok &= bien;
            log.AppendLine($"  {id}.{extremo} posicion: antes ({a.x:0.000}; {a.y:0.000}; {a.z:0.000}) despues ({f.x:0.000}; {f.y:0.000}; {f.z:0.000}){(bien ? "" : "  FALLO")}");
        }

        Mover("Aula_RK05", "B", float.NaN, -12.33f);
        Mover("Aula_RK06", "B", float.NaN, -12.33f);
        Mover("Consola_PC01", "B", float.NaN, -12.315f);     // 5 mm: si no, solapa con RK06_B en -12,33
        Mover("DC_R2_03", "A", -5.04f, -12.24f);
        Mover("DC_R2_03", "B", -5.04f, -12.15f);

        // Cable_1: largo
        Transform ca = Plug("Cable_1", "A")?.transform, cb = Plug("Cable_1", "B")?.transform;
        CableLineRenderer cable = null;
        foreach (var c in Object.FindObjectsByType<CableLineRenderer>(FindObjectsInactive.Include))
            if (c.anchorA != null && ca != null && c.anchorA.IsChildOf(ca)) cable = c;
        if (cable == null) { log.AppendLine("  FALLO: no encuentro el cable de Cable_1"); ok = false; }
        else
        {
            float a = cable.cableLength;
            if (Mathf.Abs(a - 1.2f) > 1e-4f) { Antes(); cable.cableLength = 1.2f; Guardar(cable); }
            log.AppendLine($"  Cable_1 cableLength: antes {a:0.00} m despues {cable.cableLength:0.00} m");
        }

        // Cable_1: las dos botas azules (la visible y los cubos ocultos que devuelve "Revertir" de M1)
        var cat = ConectoresCatalogo.Cargar();
        foreach (var (t, extremo) in new[] { (ca, "A"), (cb, "B") })
        {
            if (t == null) continue;
            var h = t.Find(ConectorVisual.NombreRj45 + "/M1_Bota");
            var r = h != null ? h.GetComponent<Renderer>() : null;
            if (cat == null || cat.botaAzul == null || r == null) { log.AppendLine($"  FALLO: Cable_1.{extremo}: falta M1_Bota o el catalogo de M1"); ok = false; continue; }
            string a = r.sharedMaterial != null ? r.sharedMaterial.name : "(ninguno)";
            if (r.sharedMaterial != cat.botaAzul) { Antes(); r.sharedMaterial = cat.botaAzul; Guardar(r); }
            log.AppendLine($"  Cable_1.{extremo} bota: antes {a} despues {r.sharedMaterial.name}");
        }
        if (ca != null && cb != null)
            foreach (var nombre in new[] { "Punta", "Bota" })
            {
                var ha = ca.Find(nombre); var hb = cb.Find(nombre);
                var ra = ha != null ? ha.GetComponent<Renderer>() : null;
                var rb = hb != null ? hb.GetComponent<Renderer>() : null;
                if (ra == null || rb == null || rb.sharedMaterial == ra.sharedMaterial) continue;
                Antes();
                log.AppendLine($"  Cable_1.B cubo {nombre}: antes {rb.sharedMaterial.name} despues {ra.sharedMaterial.name}");
                rb.sharedMaterial = ra.sharedMaterial;
                Guardar(rb);
            }
        log.AppendLine(ok ? "CORRECCIONES: OK" : "CORRECCIONES: FALLO");
    }

    static int Configurar(Material m, int lados, float radio, float reposo, StringBuilder log)
    {
        int n = 0;
        foreach (var c in Object.FindObjectsByType<CableLineRenderer>(FindObjectsInactive.Include))
        {
            var t = c.GetComponent<CableTubular>();
            if (t == null) t = Undo.AddComponent<CableTubular>(c.gameObject);
            t.material = m;
            t.lados = lados;
            t.radio = radio;
            t.reposoSegundos = reposo;
            EditorUtility.SetDirty(t);
            n++;
            log.AppendLine($"  {Ruta(c.transform),-62} {t.TipoEfectivo(),-9} {c.cableLength:0.00} m");
        }
        return n;
    }

    static void Importar(string path, bool normal)
    {
        AssetDatabase.ImportAsset(path);
        var ti = (TextureImporter)AssetImporter.GetAtPath(path);
        ti.textureType = normal ? TextureImporterType.NormalMap : TextureImporterType.Default;
        ti.wrapModeU = TextureWrapMode.Repeat;
        ti.wrapModeV = TextureWrapMode.Clamp;
        ti.filterMode = FilterMode.Trilinear;
        ti.anisoLevel = 4;
        ti.mipmapEnabled = true;
        ti.maxTextureSize = 1024;
        ti.sRGBTexture = !normal;
        ti.textureCompression = TextureImporterCompression.CompressedHQ;
        ti.SaveAndReimport();
    }

    [MenuItem("REDES-VR/Modelos/M2 Cables/2. Informe", false, 401)]
    public static void Informe()
    {
        var log = new StringBuilder("Informe de cables  " + System.DateTime.Now.ToString("HH:mm:ss") + "\n");
        int n = 0, tris = 0;
        foreach (var c in Object.FindObjectsByType<CableLineRenderer>(FindObjectsInactive.Include))
        {
            var t = c.GetComponent<CableTubular>();
            if (t == null) { log.AppendLine("  SIN tubular: " + Ruta(c.transform)); continue; }
            n++;
            string extra = "";
            var mf = c.GetComponentInChildren<MeshFilter>(true);
            if (EditorApplication.isPlaying && mf != null && mf.sharedMesh != null)
            {
                var mesh = mf.sharedMesh;
                int tr = (int)mesh.GetIndexCount(0) / 3;
                tris += tr;
                extra = $" {tr} tris  radio min {RadioMinimo(mesh, t.lados):0.0} mm  {(t.Simulando ? "SIMULANDO" : "reposo")}";
            }
            log.AppendLine($"  {Ruta(c.transform),-62} {t.TipoEfectivo(),-9} {c.cableLength:0.00} m{extra}");
        }
        log.AppendLine($"{n} cables" + (EditorApplication.isPlaying ? $", {tris} triangulos, simulando {CableTubular.Activos}." : ". (En Play salen triangulos y radio.)"));
        Escribir(log);
    }

    // Radio de curvatura minimo medido sobre los centros de los anillos de la malla (tramos de ~1 cm).
    static float RadioMinimo(Mesh mesh, int lados)
    {
        var v = mesh.vertices;
        var uv = mesh.uv;
        var centros = new System.Collections.Generic.List<Vector3>();
        int L1 = lados + 1;
        for (int i = 0; i + L1 <= v.Length; i += L1)
        {
            if (Mathf.Abs(uv[i].x - uv[i + lados].x) > 1e-5f || uv[i + lados].y - uv[i].y < 0.1f) break;   // empiezan las etiquetas
            Vector3 c = Vector3.zero;
            for (int k = 0; k < lados; k++) c += v[i + k];
            centros.Add(c / lados);
        }
        float min = 9999f;
        int a = 0;
        for (int b = 1; b < centros.Count - 1; b++)
        {
            if (Vector3.Distance(centros[a], centros[b]) < 0.008f) continue;
            int d = b + 1;
            while (d < centros.Count - 1 && Vector3.Distance(centros[b], centros[d]) < 0.008f) d++;
            Vector3 x = centros[b] - centros[a], y = centros[d] - centros[b];
            float ang = Vector3.Angle(x, y) * Mathf.Deg2Rad;
            if (ang > 0.01f) min = Mathf.Min(min, 0.5f * (x.magnitude + y.magnitude) / ang);
            a = b;
        }
        return min * 1000f;
    }

    [MenuItem("REDES-VR/Modelos/M2 Cables/3. Revertir a v2", false, 402)]
    public static void Revertir()
    {
        if (!Comprobar(out var scene)) return;
        if (!EditorUtility.DisplayDialog("M2 Cables", "Volver al material y ajustes de los cables v2?", "Revertir", "Cancelar")) return;
        var log = new StringBuilder("M2 Cables: revertir a v2  " + System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\n");
        var m = AssetDatabase.LoadAssetAtPath<Material>(MatPath);
        if (m != null)
        {
            m.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>(ColoresV2));
            m.SetTexture("_BumpMap", null);
            m.DisableKeyword("_NORMALMAP");
            m.SetFloat("_Smoothness", 0.35f);
            EditorUtility.SetDirty(m);
        }
        Configurar(m, 8, 0.003f, 1.0f, log);
        AssetDatabase.SaveAssets();
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        if (File.Exists(ScriptV2))
        {
            if (!File.Exists(ScriptV2.Replace("_v2", "_v3")))            // repetir Revertir no pisa la copia v3
                File.Copy(ScriptPath, ScriptV2.Replace("_v2", "_v3"));
            File.Copy(ScriptV2, ScriptPath, true);
            log.AppendLine("Script v2 restaurado (copia del v3 en " + ScriptV2.Replace("_v2", "_v3") + ").");
        }
        else log.AppendLine("AVISO: no esta " + ScriptV2 + "; el codigo sigue siendo v3 con texturas v2 (colores mal). Restaura CableTubular.cs del respaldo.");
        Escribir(log);
        AssetDatabase.Refresh();
    }

    static bool Comprobar(out UnityEngine.SceneManagement.Scene scene)
    {
        scene = EditorSceneManager.GetActiveScene();
        if (EditorApplication.isPlayingOrWillChangePlaymode) { EditorUtility.DisplayDialog("Cables", "Deten el Play primero.", "OK"); return false; }
        return true;
    }

    static string Ruta(Transform t) { var s = t.name; for (var p = t.parent; p != null; p = p.parent) s = p.name + "/" + s; return s; }

    static void Escribir(StringBuilder log)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(LogPath));
        File.AppendAllText(LogPath, log.ToString() + "\n");
        Debug.Log("[Cables] " + log);
    }
}
#endif
