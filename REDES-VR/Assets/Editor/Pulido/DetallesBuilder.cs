// =============================================================================
// DetallesBuilder.cs  -  REDES-VR (Pulido P3: detalles modelados en Blender)
// Menu: REDES-VR > Pulido > Detalles >
//   1. Importar modelos de detalles   (idempotente: importador + materiales compartidos por nombre)
//   2. Colocar detalles (escena abierta)  (idempotente: borra y recrea la raiz "Pulido_Detalles")
//   3. Quitar detalles
// Modelos: Zocalo, Letrero_DataCenter / AulaRedes / PasilloFrio /
// Salida / ProhibidoComer / Extintor, Placa_DataCenter / Aula, Poster_Topologia, Extintor, Reloj_Pared.
// Frente = +Z local; origen en la cara trasera (letreros/placas/poster: centro inferior; reloj: centro;
// zocalo: extremo, crece 1 m hacia -X local, aqui se escala a lo largo de cada pared).
// Posiciones en coordenadas locales de cada sala (DC = "Sala" de DataCenterBuilder; aula y pasillo = sus FBX)
// y luego apoyadas contra la pared VISIBLE (triangulo a triangulo sobre las mallas renderizadas "*Pared*", no contra
// los colisionadores). OJO: en letreros/placas/poster/zocalo la malla va de z = -grosor a 0 (el origen es la cara
// DELANTERA), asi que la posicion se corrige con los limites reales de cada modelo. Todo estatico (Contribute GI) salvo las agujas del reloj.
// Respaldo (1.a vez): Scenes/Respaldo/DataCenter_pre-detalles.unity. Informe: Logs/detalles_montaje.txt
// Despues: Pulido > Iluminacion > 1. Preparar y 2. Hornear (antes wsl --shutdown).
// =============================================================================
#if UNITY_EDITOR
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class DetallesBuilder
{
    const string Raiz = "Pulido_Detalles";
    const string ModelDir = "Assets/Models/";
    const string MatDir = "Assets/Models/Materials/";
    const string BackupScene = "Assets/Scenes/Respaldo/DataCenter_pre-detalles.unity";
    static readonly string[] Modelos =
    {
        "Zocalo", "Letrero_DataCenter", "Letrero_AulaRedes", "Letrero_PasilloFrio", "Letrero_Salida",
        "Letrero_ProhibidoComer", "Letrero_Extintor", "Placa_DataCenter", "Placa_Aula",
        "Poster_Topologia", "Extintor", "Reloj_Pared"
    };
    static StringBuilder log;
    static int fallos;

    const float Holgura = 0.003f;          // cara trasera -> pared (letreros, placas, poster, reloj)
    const float HolguraExtintor = 0.015f;  // libra el zocalo (12 mm)
    const float HolguraZocalo = 0.001f;

    // ------------------------------------------------------------------ 1. importar
    [MenuItem("REDES-VR/Pulido/Detalles/1. Importar modelos de detalles", false, 360)]
    public static void Importar()
    {
        log = new StringBuilder("Importar detalles  " + System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\n");
        ImportarInterno();
        Escribir();
    }

    static void ImportarInterno()
    {
        var shared = new Dictionary<string, Material>();
        foreach (var g in AssetDatabase.FindAssets("t:Material", new[] { MatDir.TrimEnd('/') }))
        {
            var m = AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(g));
            if (m != null && !shared.ContainsKey(m.name)) shared[m.name] = m;
        }
        // materiales nuevos de los modelos de Blender
        Asegurar(shared, "Letreros_Atlas", Color.white, 0f, 0.30f, ModelDir + "T_Letreros_Atlas_1K.png");
        Asegurar(shared, "Poster_CCNA", Color.white, 0f, 0.45f, ModelDir + "T_Poster_CCNA_1K.png");
        Asegurar(shared, "PVC_Gris", new Color(0.55f, 0.56f, 0.58f), 0f, 0.35f, null);
        Asegurar(shared, "Extintor_Rojo", new Color(0.72f, 0.05f, 0.04f), 0.3f, 0.65f, null);
        Asegurar(shared, "Metal_Negro", new Color(0.08f, 0.08f, 0.09f), 0.6f, 0.45f, null);

        foreach (var n in Modelos)
        {
            string p = ModelDir + n + ".fbx";
            var mi = AssetImporter.GetAtPath(p) as ModelImporter;
            if (mi == null) { log.AppendLine("FALTA " + p); continue; }
            mi.globalScale = 1f; mi.useFileScale = true;
            mi.importCameras = false; mi.importLights = false; mi.importAnimation = false;
            mi.materialImportMode = ModelImporterMaterialImportMode.ImportViaMaterialDescription;
            mi.generateSecondaryUV = false;              // traen UV2 de Blender
            mi.SaveAndReimport();

            var map = mi.GetExternalObjectMap();
            bool changed = false;
            foreach (var src in AssetDatabase.LoadAllAssetRepresentationsAtPath(p).OfType<Material>())
            {
                if (!shared.TryGetValue(src.name, out var target))
                {
                    var c = src.HasProperty("_BaseColor") ? src.GetColor("_BaseColor") : src.HasProperty("_Color") ? src.color : Color.gray;
                    target = Asegurar(shared, src.name, c, 0f, 0.4f, null);
                }
                var id = new AssetImporter.SourceAssetIdentifier(typeof(Material), src.name);
                if (!map.TryGetValue(id, out var cur) || cur != target) { mi.AddRemap(id, target); changed = true; }
            }
            if (changed) mi.SaveAndReimport();
            log.AppendLine($"{n}: importado{(changed ? " + remap" : "")}");
        }
        AssetDatabase.SaveAssets();
    }

    static Material Asegurar(Dictionary<string, Material> shared, string name, Color c, float metal, float smooth, string tex)
    {
        if (shared.TryGetValue(name, out var m)) return m;
        m = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = name };
        m.SetColor("_BaseColor", c);
        m.SetFloat("_Metallic", metal);
        m.SetFloat("_Smoothness", smooth);
        if (tex != null)
        {
            var t = AssetDatabase.LoadAssetAtPath<Texture2D>(tex);
            if (t != null) m.SetTexture("_BaseMap", t); else log.AppendLine("AVISO: falta textura " + tex);
        }
        m.enableInstancing = true;
        AssetDatabase.CreateAsset(m, MatDir + name + ".mat");
        shared[name] = m;
        log.AppendLine("Material creado: " + name);
        return m;
    }

    // ------------------------------------------------------------------ 2. colocar
    [MenuItem("REDES-VR/Pulido/Detalles/2. Colocar detalles (escena abierta)", false, 361)]
    public static void Colocar() => Recolocar();

    /// <summary>Borra y recrea "Pulido_Detalles". Devuelve false si algun objeto queda con FALLO. Guarda la escena.</summary>
    public static bool Recolocar()
    {
        fallos = 0;
        if (EditorApplication.isPlayingOrWillChangePlaymode) { EditorUtility.DisplayDialog("Detalles", "Deten el Play primero.", "OK"); return false; }
        var scene = EditorSceneManager.GetActiveScene();
        log = new StringBuilder("Colocar detalles  " + System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + scene.path + "\n");
        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(BackupScene) == null && scene.path.EndsWith("DataCenter.unity"))
        {
            EditorSceneManager.SaveScene(scene);
            AssetDatabase.CopyAsset(scene.path, BackupScene);
            log.AppendLine("Respaldo: " + BackupScene);
        }
        if (Modelos.Any(n => AssetDatabase.LoadAssetAtPath<GameObject>(ModelDir + n + ".fbx") == null)) { log.AppendLine("FALLO: faltan FBX"); Escribir(); return false; }
        ImportarInterno();

        var activos = Object.FindObjectsByType<Transform>(FindObjectsInactive.Exclude);
        Transform dc = activos.FirstOrDefault(t => t.name == "Pared_Fondo")?.parent;
        Transform pas = activos.FirstOrDefault(t => t.name == "Pasillo_Paredes")?.parent;
        Transform aula = activos.FirstOrDefault(t => t.name == "Aula_Paredes")?.parent;
        log.AppendLine($"Marcos: DC {(dc ? Ruta(dc) : "NO")}, pasillo {(pas ? Ruta(pas) : "NO")}, aula {(aula ? Ruta(aula) : "NO")}");

        var vieja = GameObject.Find("/" + Raiz);
        if (vieja != null) Object.DestroyImmediate(vieja);
        var root = new GameObject(Raiz).transform;
        puestos.Clear();
        LeerMallas();     // despues de borrar la raiz vieja: los detalles no cuentan como pared ni obstaculo

        // ---------------- Data center (interior x +-4, z +-5, puerta en z = -5, x +-0,5, alto 2,1)
        if (dc != null)
        {
            var g = Grupo("Det_DataCenter", root);
            Pegar(g, dc, "Letrero_Salida", new Vector3(0f, 2.25f, -5f), Vector3.forward);
            Pegar(g, dc, "Letrero_DataCenter", new Vector3(0f, 2.45f, 5f), Vector3.back);
            Pegar(g, dc, "Extintor", new Vector3(-1.05f, 0f, -5f), Vector3.forward, true);
            Pegar(g, dc, "Letrero_Extintor", new Vector3(-1.05f, 1.30f, -5f), Vector3.forward);
            Pegar(g, dc, "Letrero_ProhibidoComer", new Vector3(-4f, 1.40f, -4.3f), Vector3.right);
            Pegar(g, dc, "Reloj_Pared", new Vector3(4f, 2.25f, -1.0f), Vector3.left);
            Colgar(g, dc, "Letrero_PasilloFrio", new Vector3(0f, 2.45f, -2.8f), Vector3.back, 3.2f);
            Zocalo(g, dc, new Vector3(-4f, 0, -5f), new Vector3(-0.5f, 0, -5f), Vector3.forward);
            Zocalo(g, dc, new Vector3(0.5f, 0, -5f), new Vector3(4f, 0, -5f), Vector3.forward);
            Zocalo(g, dc, new Vector3(-4f, 0, 5f), new Vector3(4f, 0, 5f), Vector3.back);
            Zocalo(g, dc, new Vector3(-4f, 0, -5f), new Vector3(-4f, 0, 5f), Vector3.right);
            Zocalo(g, dc, new Vector3(4f, 0, -5f), new Vector3(4f, 0, 5f), Vector3.left);
        }
        // ---------------- Pasillo (interior x +-1, z +-3; z = +3 puerta del DC, z = -3 puerta del aula); ya tiene zocalo
        if (pas != null)
        {
            var g = Grupo("Det_Pasillo", root);
            Pegar(g, pas, "Placa_DataCenter", new Vector3(0.78f, 1.45f, 3f), Vector3.back);
            Pegar(g, pas, "Placa_Aula", new Vector3(0.76f, 1.45f, -3f), Vector3.forward);
            Pegar(g, pas, "Extintor", new Vector3(1f, 0f, 0f), Vector3.left, true);
            Pegar(g, pas, "Letrero_Extintor", new Vector3(1f, 1.30f, 0f), Vector3.left);
        }
        // ---------------- Aula (interior x +-4,5, z +-4; puerta en x = -4,5, z 1,99..3,01; ventanal en x = +4,5;
        //                  pizarras/proyector en z = -4; columna x 3,7..4,2, z -4..-3,5)
        if (aula != null)
        {
            var g = Grupo("Det_Aula", root);
            Pegar(g, aula, "Letrero_Salida", new Vector3(-4.5f, 2.25f, 2.5f), Vector3.right);
            Pegar(g, aula, "Letrero_AulaRedes", new Vector3(-4.5f, 2.45f, 0f), Vector3.right);
            Pegar(g, aula, "Letrero_ProhibidoComer", new Vector3(-4.5f, 1.40f, 1.40f), Vector3.right);
            Pegar(g, aula, "Extintor", new Vector3(-4.5f, 0f, 3.50f), Vector3.right, true);
            Pegar(g, aula, "Letrero_Extintor", new Vector3(-4.5f, 1.30f, 3.50f), Vector3.right);
            Pegar(g, aula, "Poster_Topologia", new Vector3(-1.5f, 1.30f, 4f), Vector3.back);
            Pegar(g, aula, "Reloj_Pared", new Vector3(1.5f, 2.40f, 4f), Vector3.back);
            Zocalo(g, aula, new Vector3(-4.5f, 0, -4f), new Vector3(-4.5f, 0, 1.99f), Vector3.right);
            Zocalo(g, aula, new Vector3(-4.5f, 0, 3.01f), new Vector3(-4.5f, 0, 4f), Vector3.right);
            Zocalo(g, aula, new Vector3(-4.5f, 0, -4f), new Vector3(3.7f, 0, -4f), Vector3.forward);
            Zocalo(g, aula, new Vector3(-4.5f, 0, 4f), new Vector3(4.5f, 0, 4f), Vector3.back);
        }

        RevisarSolapes(root);
        log.AppendLine(fallos == 0 ? "RESULTADO: OK (ningun objeto hundido, flotando ni tapado)" : $"RESULTADO: {fallos} FALLO(S), revisa las lineas marcadas");
        mallas = null;
        int rend = root.GetComponentsInChildren<MeshRenderer>().Length;
        log.AppendLine($"Total: {rend} renderers (estaticos salvo 2 agujas por reloj). Repetir Pulido > Iluminacion > 1. Preparar y 2. Hornear.");
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        Selection.activeTransform = root;
        Escribir();
        return fallos == 0;
    }

    [MenuItem("REDES-VR/Pulido/Detalles/3. Quitar detalles", false, 362)]
    public static void Quitar()
    {
        var r = GameObject.Find("/" + Raiz);
        if (r != null) Undo.DestroyObjectImmediate(r);
        EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
        Debug.Log("[Detalles] Quitados (guarda la escena y re-hornea).");
    }

    // ------------------------------------------------------------------ piezas
    static Transform Grupo(string n, Transform p) { var t = new GameObject(n).transform; t.SetParent(p, false); return t; }

    static GameObject Instanciar(string modelo, Transform parent, Vector3 pos, Quaternion rot)
    {
        var fbx = AssetDatabase.LoadAssetAtPath<GameObject>(ModelDir + modelo + ".fbx");
        var go = (GameObject)PrefabUtility.InstantiatePrefab(fbx, parent);
        go.transform.SetPositionAndRotation(pos, rot);
        foreach (var t in go.GetComponentsInChildren<Transform>(true))
        {
            bool aguja = t.name.StartsWith("Aguja_");
            GameObjectUtility.SetStaticEditorFlags(t.gameObject, aguja ? (StaticEditorFlags)0 :
                StaticEditorFlags.BatchingStatic | StaticEditorFlags.ContributeGI | StaticEditorFlags.ReflectionProbeStatic | StaticEditorFlags.OccludeeStatic);
            var r = t.GetComponent<MeshRenderer>();
            if (r != null && aguja) r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }
        if (modelo == "Reloj_Pared")
        {
            var rp = go.AddComponent<RelojPared>();
            rp.agujaHora = go.transform.Find("Aguja_Hora");
            rp.agujaMin = go.transform.Find("Aguja_Min");
            if (rp.agujaHora == null || rp.agujaMin == null) log.AppendLine("  AVISO: no encontre Aguja_Hora/Aguja_Min en Reloj_Pared");
        }
        return go;
    }

    /// <summary>Coloca un modelo de pared: pLocal = punto de la cara de la pared (marco de la sala), nLocal = normal hacia dentro.
    /// Si en ese punto queda tapado, sobre un hueco o encima de otro detalle, lo desplaza por la pared (hasta 60 cm).</summary>
    static GameObject Pegar(Transform g, Transform marco, string modelo, Vector3 pLocal, Vector3 nLocal, bool collider = false)
    {
        Vector3 n = marco.TransformDirection(nLocal).normalized;
        Vector3 p0 = marco.TransformPoint(pLocal);
        var rot = Quaternion.LookRotation(n, Vector3.up);
        var go = Instanciar(modelo, g, p0, rot);
        Bounds b = LimitesLocales(go);
        float hol = modelo == "Extintor" ? HolguraExtintor : Holgura;
        Vector3 lado = Vector3.Cross(Vector3.up, n);

        Vector3 mejor = p0; string problema = null; float movido = 0f; bool ok = false;
        for (int i = 0; i <= 12 && !ok; i++)
        {
            float d = (i + 1) / 2 * 0.1f * (i % 2 == 0 ? -1f : 1f);
            Vector3 p = p0 + lado * d;
            string err = Probar(p, rot, n, b, hol, out Vector3 pos);
            if (i == 0) { mejor = pos; problema = err; }
            if (err == null) { mejor = pos; movido = d; ok = true; }
        }
        go.transform.position = mejor;
        puestos.Add(new KeyValuePair<string, Bounds>(modelo, CajaMundo(mejor, rot, b)));
        if (collider)
        {
            var mf = go.GetComponent<MeshFilter>();
            var bc = go.AddComponent<BoxCollider>();
            if (mf != null && mf.sharedMesh != null) { bc.center = mf.sharedMesh.bounds.center; bc.size = mf.sharedMesh.bounds.size; }
        }
        // medicion final sobre la posicion puesta
        bool hay = Pared(mejor, rot, n, b, out float min, out float max, out int sinPared, out string pared);
        float holMin = min + b.min.z, holMax = max + b.min.z;
        string estado = !hay ? "FALLO sin pared visible detras" :
                        holMin < 0f ? "FALLO hundido" :
                        holMin > 0.02f ? "FALLO flotando" :
                        !ok ? "FALLO " + problema : "OK";
        if (estado != "OK") fallos++;
        string extra = ok && movido != 0f ? $"  desplazado {movido * 100f:+0;-0} cm ({problema})" : "";
        log.AppendLine($"  {g.name}/{modelo,-22} {V(mejor)}  mira {V(n)}  holgura {holMin * 1000f:0.0}..{holMax * 1000f:0.0} mm ({pared}){extra}  {estado}");
        return go;
    }

    /// <summary>Letrero colgado del techo con 2 varillas (sin pared detras).</summary>
    static void Colgar(Transform g, Transform marco, string modelo, Vector3 pLocal, Vector3 nLocal, float techoY)
    {
        Vector3 n = marco.TransformDirection(nLocal).normalized;
        Vector3 p = marco.TransformPoint(pLocal);
        var go = Instanciar(modelo, g, p, Quaternion.LookRotation(n, Vector3.up));
        var mr = go.GetComponent<MeshRenderer>();
        float top = mr != null ? mr.bounds.max.y : p.y + 0.25f;
        float ceil = marco.TransformPoint(new Vector3(0f, techoY, 0f)).y;
        var mat = AssetDatabase.LoadAssetAtPath<Material>(MatDir + "Metal_Negro.mat");
        Vector3 right = Vector3.Cross(Vector3.up, n);
        for (int s = -1; s <= 1; s += 2)
        {
            var v = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            v.name = "Varilla";
            Object.DestroyImmediate(v.GetComponent<Collider>());
            v.transform.SetParent(go.transform, true);
            float len = Mathf.Max(0.05f, ceil - top);
            v.transform.position = p + right * (0.40f * s) + Vector3.up * (top - p.y + len * 0.5f) + n * 0.01f;
            v.transform.rotation = Quaternion.identity;
            v.transform.localScale = new Vector3(0.008f, len * 0.5f, 0.008f);
            v.GetComponent<MeshRenderer>().sharedMaterial = mat;
            GameObjectUtility.SetStaticEditorFlags(v, StaticEditorFlags.BatchingStatic | StaticEditorFlags.ReflectionProbeStatic);
        }
        log.AppendLine($"  {g.name}/{modelo,-22} {V(p)}  mira {V(n)}  colgado (varillas hasta y {ceil:0.00})");
    }

    /// <summary>Zocalo continuo entre a y b (marco local, y = 0), con la cara hacia nLocal. Un solo tramo escalado.</summary>
    static void Zocalo(Transform g, Transform marco, Vector3 aL, Vector3 bL, Vector3 nLocal)
    {
        Vector3 n = marco.TransformDirection(nLocal).normalized;
        Vector3 a = marco.TransformPoint(aL), b = marco.TransformPoint(bL);
        float L = Vector3.Distance(a, b);
        if (L < 0.05f) return;
        Vector3 d = -Vector3.Cross(Vector3.up, n);             // el modelo crece hacia su -X local
        Vector3 s = Vector3.Dot(a, d) < Vector3.Dot(b, d) ? a : b;
        var rot = Quaternion.LookRotation(n, Vector3.up);
        var go = Instanciar("Zocalo", g, s, rot);
        Bounds m = LimitesLocales(go);                        // x -1..0, z -grosor..0
        go.transform.localScale = new Vector3(L, 1f, 1f);
        var esc = new Bounds(Vector3.Scale(m.center, new Vector3(L, 1f, 1f)), Vector3.Scale(m.size, new Vector3(L, 1f, 1f)));
        bool hay = Pared(s, rot, n, esc, out float min, out float max, out int sinPared, out string pared);
        if (hay) go.transform.position = s + n * (HolguraZocalo - esc.min.z - min);
        go.name = $"Zocalo_{L:0.00}m";
        float holMin = hay ? Vector3.Dot(go.transform.position - s, n) + min + esc.min.z : 0f;
        string estado = !hay ? "FALLO sin pared visible detras" : holMin < 0f ? "FALLO hundido" : sinPared > 0 ? "FALLO sobresale sobre un hueco" : "OK";
        if (estado != "OK") fallos++;
        log.AppendLine($"  {g.name}/Zocalo {L:0.00} m desde {V(go.transform.position)}  mira {V(n)}  holgura {holMin * 1000f:0.0} mm ({pared})  {estado}");
    }

    // ------------------------------------------------------------------ pared visible y obstaculos
    class Malla { public string nombre; public bool pared; public Bounds caja; public Vector3[] v; public int[] t; }
    static List<Malla> mallas;

    /// <summary>Triangulos en mundo de todo lo que se ve (MeshRenderer activo). "Pared" = su nombre contiene "Pared".</summary>
    static void LeerMallas()
    {
        mallas = new List<Malla>();
        foreach (var mr in Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Exclude))
        {
            var mf = mr.GetComponent<MeshFilter>();
            if (!mr.enabled || mf == null || mf.sharedMesh == null) continue;
            var M = mr.transform.localToWorldMatrix;
            var v = mf.sharedMesh.vertices;
            for (int i = 0; i < v.Length; i++) v[i] = M.MultiplyPoint3x4(v[i]);
            mallas.Add(new Malla { nombre = mr.name, pared = mr.name.Contains("Pared"), caja = mr.bounds, v = v, t = mf.sharedMesh.triangles });
        }
    }

    /// <summary>Primer triangulo (cualquier cara) en o + d*s, con 0 &lt;= s &lt;= maxDist.</summary>
    static bool Rayo(Vector3 o, Vector3 d, float maxDist, bool paredes, out float dist, out string quien)
    {
        dist = maxDist; quien = null;
        var ray = new Ray(o, d);
        foreach (var m in mallas)
        {
            if (m.pared != paredes || !m.caja.IntersectRay(ray, out float entrada) || entrada > dist) continue;
            for (int i = 0; i + 2 < m.t.Length; i += 3)
            {
                Vector3 a = m.v[m.t[i]], e1 = m.v[m.t[i + 1]] - a, e2 = m.v[m.t[i + 2]] - a;
                Vector3 h = Vector3.Cross(d, e2);
                float det = Vector3.Dot(e1, h);
                if (det > -1e-9f && det < 1e-9f) continue;
                Vector3 s = o - a, q = Vector3.Cross(s, e1);
                float u = Vector3.Dot(s, h) / det, w = Vector3.Dot(d, q) / det, k = Vector3.Dot(e2, q) / det;
                if (u < -1e-4f || w < -1e-4f || u + w > 1.0001f || k < 0f || k >= dist) continue;
                dist = k; quien = m.nombre;
            }
        }
        return quien != null;
    }

    /// <summary>Puntos del contorno y del interior del objeto (5 x 3), en el plano z = 0 local, algo metidos del borde.</summary>
    static IEnumerable<Vector3> Muestras(Vector3 p, Quaternion rot, Bounds b)
    {
        for (int i = 0; i <= 4; i++)
            for (int j = 0; j <= 2; j++)
                yield return p + rot * new Vector3(Mathf.Lerp(b.min.x + 0.004f, b.max.x - 0.004f, i / 4f),
                                                   Mathf.Lerp(b.min.y + 0.004f, b.max.y - 0.004f, j / 2f), 0f);
    }

    /// <summary>Distancia con signo (a lo largo de n) del origen a la pared visible. min = punto mas hundido respecto a la
    /// pared mas saliente; max = donde la pared queda mas atras. false si ningun punto tiene pared.</summary>
    static bool Pared(Vector3 p, Quaternion rot, Vector3 n, Bounds b, out float min, out float max, out int sinPared, out string quien)
    {
        const float Delante = 0.15f, Alcance = 0.45f;
        min = float.MaxValue; max = float.MinValue; sinPared = 0; quien = "-";
        foreach (var q in Muestras(p, rot, b))
        {
            if (!Rayo(q + n * Delante, -n, Alcance, true, out float d, out string nombre)) { sinPared++; continue; }
            float s = d - Delante;                           // + = la pared esta por detras del origen
            if (s < min) { min = s; quien = nombre; }
            max = Mathf.Max(max, s);
        }
        return min != float.MaxValue;
    }

    /// <summary>null si en p cabe bien; si no, el motivo. pos = posicion ya apoyada en la pared mas saliente.</summary>
    static string Probar(Vector3 p, Quaternion rot, Vector3 n, Bounds b, float hol, out Vector3 pos)
    {
        pos = p;
        if (!Pared(p, rot, n, b, out float min, out _, out int sinPared, out _)) return "sin pared";
        pos = p + n * (hol - b.min.z - min);
        if (sinPared > 0) return "sobresale sobre un hueco o borde";
        foreach (var q in Muestras(pos, rot, b))
        {
            // desde 30 cm por delante hasta la cara trasera: cualquier cosa que no sea pared lo tapa o lo atraviesa
            float frente = b.max.z + 0.30f;
            if (Rayo(q + n * frente, -n, frente - b.min.z, false, out _, out string quien)) return "tapado por " + quien;
        }
        var caja = CajaMundo(pos, rot, b);
        foreach (var o in puestos) if (caja.Intersects(o.Value)) return "solapa con " + o.Key;
        return null;
    }

    static Bounds CajaMundo(Vector3 p, Quaternion rot, Bounds b)
    {
        var r = new Bounds(p + rot * b.center, Vector3.zero);
        for (int i = 0; i < 8; i++)
            r.Encapsulate(p + rot * (b.center + Vector3.Scale(b.extents, new Vector3((i & 1) * 2 - 1, (i & 2) - 1, (i & 4) / 2 - 1))));
        return r;
    }

    static Bounds LimitesLocales(GameObject go)
    {
        var r = new Bounds(); bool primero = true;
        foreach (var mf in go.GetComponentsInChildren<MeshFilter>(true))
        {
            if (mf.sharedMesh == null) continue;
            var mb = mf.sharedMesh.bounds;
            for (int i = 0; i < 8; i++)
            {
                var c = mb.center + Vector3.Scale(mb.extents, new Vector3((i & 1) * 2 - 1, (i & 2) - 1, (i & 4) / 2 - 1));
                var q = go.transform.InverseTransformPoint(mf.transform.TransformPoint(c));
                if (primero) { r = new Bounds(q, Vector3.zero); primero = false; } else r.Encapsulate(q);
            }
        }
        return r;
    }

    static readonly List<KeyValuePair<string, Bounds>> puestos = new List<KeyValuePair<string, Bounds>>();

    /// <summary>Pasada final: detalles (sin zocalos ni varillas) que se pisan entre si.</summary>
    static void RevisarSolapes(Transform root)
    {
        var l = new List<KeyValuePair<string, Bounds>>();
        foreach (Transform g in root)
            foreach (Transform t in g)
            {
                var mr = t.GetComponent<MeshRenderer>();
                if (mr != null && !t.name.StartsWith("Zocalo")) l.Add(new KeyValuePair<string, Bounds>(g.name + "/" + t.name, mr.bounds));
            }
        for (int i = 0; i < l.Count; i++)
            for (int j = i + 1; j < l.Count; j++)
                if (l[i].Value.Intersects(l[j].Value)) { fallos++; log.AppendLine($"  FALLO solape: {l[i].Key} con {l[j].Key}"); }
    }

    static string V(Vector3 v) => $"({v.x:0.00}; {v.y:0.00}; {v.z:0.00})";
    static string Ruta(Transform t) { var s = t.name; for (var p = t.parent; p != null; p = p.parent) s = p.name + "/" + s; return s; }

    static void Escribir()
    {
        string f = Path.GetFullPath(Path.Combine(Application.dataPath, "../Logs/detalles_montaje.txt"));
        File.AppendAllText(f, log + "\n");
        Debug.Log("[Detalles] " + log);
    }
}
#endif
