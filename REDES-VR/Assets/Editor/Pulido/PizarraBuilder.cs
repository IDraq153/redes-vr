// =============================================================================
// PizarraBuilder.cs  -  REDES-VR (Pulido P2: pizarra usable)
// Menu: REDES-VR > Pulido > Pizarra >
//   1. Montar pizarra usable (escena abierta)   (idempotente: borra y recrea la raiz "Pulido_Pizarra")
//   2. Quitar pizarra usable
// Que hace (sobre las pizarras existentes del aula, Pizarra_Izq y Pizarra_Der de Aula.fbx):
//  - Respaldo (solo la 1.a vez): Scenes/Respaldo/DataCenter_pre-pizarra.unity
//  - Raiz "Pulido_Pizarra" FUERA de Aula_Lab (sobrevive a "Montar aula") con PizarraAula
//    (RT 2048x1024: mitad izquierda = pizarra de la izquierda vista desde el aula, mitad derecha = la otra).
//  - Por pizarra: "Superficie" (PizarraSuperficie + BoxCollider, 2 mm delante de la cara blanca, borde 1 cm),
//    bandeja de aluminio debajo (ESTATICA: Contribute GI -> re-hornear), 2 plumones (negro+azul / rojo+verde),
//    1 borrador y botones LIMPIAR / GUARDAR (XRSimpleInteractable).
//  - Materiales en Assets/Models/Materials/: Pizarra_Tinta (URP Lit transparente), Pizarra_Pincel,
//    Pizarra_Borrador (shader REDES-VR/PizarraPincel), Plumon_*, Borrador_*, Boton_*.
// Informe: Logs/pizarra_montaje.txt. Despues: Pulido > Iluminacion > 1. Preparar y 2. Hornear (antes wsl --shutdown).
// =============================================================================
#if UNITY_EDITOR
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

public static class PizarraBuilder
{
    const string Raiz = "Pulido_Pizarra";
    const string MatDir = "Assets/Models/Materials/";
    const string BackupScene = "Assets/Scenes/Respaldo/DataCenter_pre-pizarra.unity";
    const float Borde = 0.01f;

    static StringBuilder log;

    struct Tablero { public Transform t; public Vector3 centro, normal, up, right; public float w, h; }

    [MenuItem("REDES-VR/Pulido/Pizarra/1. Montar pizarra usable (escena abierta)", false, 350)]
    public static void Montar()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) { EditorUtility.DisplayDialog("Pizarra", "Deten el Play primero.", "OK"); return; }
        var scene = EditorSceneManager.GetActiveScene();
        log = new StringBuilder("Pizarra usable  " + System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + scene.path + "\n");

        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(BackupScene) == null && scene.path.EndsWith("DataCenter.unity"))
        {
            EditorSceneManager.SaveScene(scene);
            AssetDatabase.CopyAsset(scene.path, BackupScene);
            log.AppendLine("Respaldo: " + BackupScene);
        }
        else log.AppendLine("Respaldo ya existia o escena distinta (no se pisa).");

        // 1) pizarras del FBX
        var todos = Object.FindObjectsByType<Transform>(FindObjectsInactive.Exclude);
        var mesa = todos.FirstOrDefault(t => t.name.StartsWith("Mesa_Aula") && t.GetComponentInParent<Transform>().root.name == "Aula_Lab");
        if (mesa == null) mesa = todos.FirstOrDefault(t => t.name.StartsWith("Mesa_Aula"));
        var tabs = new List<Tablero>();
        foreach (var t in todos)
        {
            if (t.name != "Pizarra_Izq" && t.name != "Pizarra_Der") continue;
            if (t.root.name != "Aula_Lab") continue;
            if (Medir(t, mesa, out var tb)) tabs.Add(tb);
        }
        if (tabs.Count == 0) { EditorUtility.DisplayDialog("Pizarra", "No encontre Pizarra_Izq / Pizarra_Der bajo Aula_Lab. Ejecuta antes 'Montar aula'.", "OK"); return; }
        Vector3 R = tabs[0].right;
        tabs = tabs.OrderBy(tb => Vector3.Dot(tb.centro, R)).ToList();

        // 2) materiales
        var mats = Materiales();

        // 3) raiz
        var vieja = GameObject.Find(Raiz);
        if (vieja != null) { Object.DestroyImmediate(vieja); log.AppendLine("Raiz anterior borrada."); }
        var root = new GameObject(Raiz);
        var piz = root.AddComponent<PizarraAula>();
        piz.materialTinta = mats["tinta"]; piz.pincel = mats["pincel"]; piz.borrador = mats["borrador"];

        var colores = new[] { ("Negro", new Color(0.05f, 0.05f, 0.06f)), ("Azul", new Color(0.05f, 0.22f, 0.85f)),
                              ("Rojo", new Color(0.85f, 0.08f, 0.08f)), ("Verde", new Color(0.05f, 0.58f, 0.20f)) };
        for (int i = 0; i < tabs.Count; i++)
        {
            var tb = tabs[i];
            string lado = i == 0 ? "Izquierda" : "Derecha";
            var g = new GameObject("Pizarra_" + lado).transform;
            g.SetParent(root.transform, false);
            var rot = Quaternion.LookRotation(-tb.normal, tb.up);

            // superficie
            var sGo = new GameObject("Superficie");
            sGo.transform.SetParent(g, false);
            sGo.transform.SetPositionAndRotation(tb.centro + tb.normal * 0.002f, rot);
            var bc = sGo.AddComponent<BoxCollider>();
            bc.center = new Vector3(0f, 0f, 0.01f);
            bc.size = new Vector3(tb.w, tb.h, 0.02f);
            var sup = sGo.AddComponent<PizarraSuperficie>();
            sup.tamano = new Vector2(tb.w, tb.h);
            sup.uvRect = tabs.Count == 1 ? new Rect(0, 0, 1, 1) : new Rect(i * 0.5f, 0f, 0.5f, 1f);

            // bandeja (origen = borde inferior de la superficie, en su plano; +Z hacia la pared)
            var band = new GameObject("Bandeja").transform;
            band.SetParent(g, false);
            band.SetPositionAndRotation(tb.centro - tb.up * (tb.h * 0.5f + Borde + 0.025f), rot);
            float bw = tb.w + 2f * Borde;
            Estatico(Caja("Base", band, new Vector3(0f, 0f, -0.03f), new Vector3(bw, 0.012f, 0.06f), mats["aluminio"], true));
            Estatico(Caja("Labio", band, new Vector3(0f, 0.012f, -0.057f), new Vector3(bw, 0.014f, 0.006f), mats["aluminio"], true));
            const float top = 0.006f;

            // plumones, borrador, botones
            for (int k = 0; k < 2; k++)
            {
                var (nom, col) = colores[(i * 2 + k) % 4];
                Plumon(band, nom, col, new Vector3(-bw * 0.5f + 0.12f + k * 0.16f, top + 0.0095f, -0.03f), mats);
            }
            Borrador(band, new Vector3(-bw * 0.5f + 0.47f, top + 0.0255f, -0.03f), mats);
            Boton(band, "LIMPIAR", PizarraBoton.Accion.Limpiar, new Vector3(bw * 0.5f - 0.24f, top + 0.01f, -0.03f), mats["botonL"], piz, sup);
            Boton(band, "GUARDAR", PizarraBoton.Accion.Guardar, new Vector3(bw * 0.5f - 0.11f, top + 0.01f, -0.03f), mats["botonG"], piz, sup);

            log.AppendLine($"{lado}: {tb.t.name}  centro {V(tb.centro)}  normal {V(tb.normal)}  {tb.w:0.000} x {tb.h:0.000} m  uv {sup.uvRect}  " +
                           $"{sup.uvRect.width * piz.ancho / tb.w:0} px/m; plumones {colores[(i * 2) % 4].Item1}+{colores[(i * 2 + 1) % 4].Item1}");
        }
        log.AppendLine($"RT {piz.ancho}x{piz.alto} ARGB32 sRGB = {piz.ancho * piz.alto * 4 / 1048576f:0.0} MB. PNG -> <repositorio>\\EVIDENCIA\\");
        log.AppendLine("Bandejas = estaticas (Contribute GI): repetir Pulido > Iluminacion > 1. Preparar y 2. Hornear.");

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        string f = Path.GetFullPath(Path.Combine(Application.dataPath, "../Logs/pizarra_montaje.txt"));
        File.AppendAllText(f, log + "\n");
        Debug.Log("[Pizarra] " + log);
        Selection.activeGameObject = root;
    }

    [MenuItem("REDES-VR/Pulido/Pizarra/2. Quitar pizarra usable", false, 351)]
    public static void Quitar()
    {
        var r = GameObject.Find(Raiz);
        if (r == null) { Debug.Log("[Pizarra] No hay " + Raiz); return; }
        Undo.DestroyObjectImmediate(r);
        EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
        Debug.Log("[Pizarra] Quitada (guarda la escena). Re-hornear si ya estaba horneada con las bandejas.");
    }

    // ------------------------------------------------------------------ medir pizarra
    static bool Medir(Transform t, Transform mesa, out Tablero tb)
    {
        tb = default;
        var mf = t.GetComponent<MeshFilter>(); var mr = t.GetComponent<MeshRenderer>();
        if (mf == null || mf.sharedMesh == null || mr == null) { log.AppendLine("Sin malla: " + t.name); return false; }
        var mesh = mf.sharedMesh;
        Bounds lb = mesh.bounds; int sub = -1;
        var ms = mr.sharedMaterials;
        for (int i = 0; i < ms.Length && i < mesh.subMeshCount; i++)
            if (ms[i] != null && ms[i].name.Contains("Pizarra_Blanca")) { sub = i; break; }
        if (sub >= 0) lb = mesh.GetSubMesh(sub).bounds;
        log.AppendLine($"{t.name}: submalla blanca {(sub >= 0 ? sub.ToString() : "NO (uso toda la malla)")}, bounds local {lb.center} {lb.size}");

        Vector3 e = lb.extents;
        int thin = e.x < e.y ? (e.x < e.z ? 0 : 2) : (e.y < e.z ? 1 : 2);
        Vector3 ax = thin == 0 ? Vector3.right : thin == 1 ? Vector3.up : Vector3.forward;
        Vector3 c = t.TransformPoint(lb.center);
        Vector3 n = t.TransformDirection(ax).normalized;
        Vector3 refp = mesa != null ? mesa.position : c + Vector3.forward;
        if (Vector3.Dot(n, refp - c) < 0f) n = -n;
        Vector3 up = (Vector3.up - Vector3.Dot(Vector3.up, n) * n).normalized;
        Vector3 right = Vector3.Cross(up, -n);
        float halfT = t.TransformVector(ax * e[thin]).magnitude;

        float r0 = float.MaxValue, r1 = float.MinValue, u0 = float.MaxValue, u1 = float.MinValue;
        for (int i = 0; i < 8; i++)
        {
            var q = new Vector3((i & 1) == 0 ? lb.min.x : lb.max.x, (i & 2) == 0 ? lb.min.y : lb.max.y, (i & 4) == 0 ? lb.min.z : lb.max.z);
            Vector3 d = t.TransformPoint(q) - c;
            float r = Vector3.Dot(d, right), u = Vector3.Dot(d, up);
            r0 = Mathf.Min(r0, r); r1 = Mathf.Max(r1, r); u0 = Mathf.Min(u0, u); u1 = Mathf.Max(u1, u);
        }
        tb.t = t; tb.normal = n; tb.up = up; tb.right = right;
        tb.centro = c + right * ((r0 + r1) * 0.5f) + up * ((u0 + u1) * 0.5f) + n * halfT;
        tb.w = (r1 - r0) - 2f * Borde;
        tb.h = (u1 - u0) - 2f * Borde;
        return tb.w > 0.2f && tb.h > 0.2f;
    }

    // ------------------------------------------------------------------ piezas
    static void Plumon(Transform band, string nom, Color col, Vector3 localPos, Dictionary<string, Material> mats)
    {
        var go = new GameObject("Plumon_" + nom);
        go.transform.SetParent(band, false);
        go.transform.localPosition = localPos;
        go.transform.localRotation = Quaternion.LookRotation(Vector3.right, Vector3.up);   // punta hacia la derecha

        var tapa = Mat("Plumon_Tapa_" + nom, col, 0f, 0.55f);
        Cil("Cuerpo", go.transform, new Vector3(0, 0, -0.010f), new Vector3(0.018f, 0.055f, 0.018f), mats["plumon"]);
        Cil("Tapa", go.transform, new Vector3(0, 0, 0.060f), new Vector3(0.019f, 0.015f, 0.019f), tapa);
        Cil("Punta_Visual", go.transform, new Vector3(0, 0, 0.0775f), new Vector3(0.007f, 0.0025f, 0.007f), tapa);
        var punta = Vacio("Punta", go.transform, new Vector3(0, 0, 0.080f));
        var agarre = Vacio("Agarre", go.transform, new Vector3(0, 0, -0.020f));

        var cap = go.AddComponent<CapsuleCollider>();
        cap.direction = 2; cap.radius = 0.0095f; cap.height = 0.15f; cap.center = new Vector3(0, 0, 0.0075f);
        Cuerpo(go, 0.02f, agarre);
        var p = go.AddComponent<Plumon>();
        p.modo = global::Plumon.Modo.Escribir; p.color = col; p.punta = punta; p.radioMm = 3f;
    }

    static void Borrador(Transform band, Vector3 localPos, Dictionary<string, Material> mats)
    {
        var go = new GameObject("Borrador");
        go.transform.SetParent(band, false);
        go.transform.localPosition = localPos;
        go.transform.localRotation = Quaternion.LookRotation(Vector3.down, Vector3.forward);   // fieltro hacia abajo
        Caja("Cuerpo", go.transform, new Vector3(0, 0, -0.005f), new Vector3(0.11f, 0.035f, 0.040f), mats["borrador_cuerpo"], false);
        Caja("Fieltro", go.transform, new Vector3(0, 0, 0.020f), new Vector3(0.11f, 0.035f, 0.010f), mats["fieltro"], false);
        var punta = Vacio("Punta", go.transform, new Vector3(0, 0, 0.025f));
        var agarre = Vacio("Agarre", go.transform, new Vector3(0, 0, -0.020f));
        var bc = go.AddComponent<BoxCollider>();
        bc.size = new Vector3(0.11f, 0.035f, 0.05f);
        Cuerpo(go, 0.05f, agarre);
        var p = go.AddComponent<Plumon>();
        p.modo = global::Plumon.Modo.Borrar; p.color = Color.white; p.punta = punta; p.radioMm = 25f; p.contacto = 0.015f;
    }

    static void Cuerpo(GameObject go, float masa, Transform agarre)
    {
        var rb = go.AddComponent<Rigidbody>();
        rb.mass = masa;
        rb.interpolation = RigidbodyInterpolation.Interpolate;
        rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        rb.linearDamping = 0.4f; rb.angularDamping = 4f;
        var grab = go.AddComponent<XRGrabInteractable>();
        grab.attachTransform = agarre;
        grab.useDynamicAttach = false;
        grab.movementType = XRBaseInteractable.MovementType.VelocityTracking;   // choca con la pizarra
        grab.throwOnDetach = false;
    }

    static void Boton(Transform band, string texto, PizarraBoton.Accion acc, Vector3 localPos, Material m, PizarraAula piz, PizarraSuperficie sup)
    {
        var b = Caja("Boton_" + texto, band, localPos, new Vector3(0.10f, 0.02f, 0.045f), m, true);
        b.AddComponent<XRSimpleInteractable>();
        var lab = new GameObject("Etiqueta_" + texto);
        lab.transform.SetParent(band, false);
        lab.transform.localPosition = localPos + new Vector3(0f, 0f, -0.0235f);    // cara frontal (hacia el aula)
        var tmp = lab.AddComponent<TextMeshPro>();
        tmp.text = texto;
        tmp.rectTransform.sizeDelta = new Vector2(0.092f, 0.016f);
        tmp.enableAutoSizing = true; tmp.fontSizeMin = 0.01f; tmp.fontSizeMax = 0.2f;
        tmp.alignment = TextAlignmentOptions.Center;
        tmp.fontStyle = FontStyles.Bold;
        tmp.color = Color.white;
        var pb = b.AddComponent<PizarraBoton>();
        pb.accion = acc; pb.pizarra = piz; pb.superficie = sup; pb.etiqueta = tmp;
    }

    // ------------------------------------------------------------------ helpers
    static GameObject Caja(string name, Transform parent, Vector3 pos, Vector3 scale, Material m, bool collider)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.name = name;
        go.transform.SetParent(parent, false);
        go.transform.localPosition = pos;
        go.transform.localScale = scale;
        var r = go.GetComponent<MeshRenderer>();
        r.sharedMaterial = m;
        r.shadowCastingMode = ShadowCastingMode.Off;
        if (!collider) Object.DestroyImmediate(go.GetComponent<Collider>());
        return go;
    }

    static void Cil(string name, Transform parent, Vector3 pos, Vector3 scale, Material m)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        go.name = name;
        go.transform.SetParent(parent, false);
        go.transform.localPosition = pos;
        go.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);   // eje del cilindro (Y) -> Z
        go.transform.localScale = scale;
        var r = go.GetComponent<MeshRenderer>();
        r.sharedMaterial = m;
        r.shadowCastingMode = ShadowCastingMode.Off;
        Object.DestroyImmediate(go.GetComponent<Collider>());
    }

    static Transform Vacio(string name, Transform parent, Vector3 pos)
    {
        var t = new GameObject(name).transform;
        t.SetParent(parent, false);
        t.localPosition = pos;
        return t;
    }

    static void Estatico(GameObject go) =>
        GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.BatchingStatic | StaticEditorFlags.ContributeGI | StaticEditorFlags.ReflectionProbeStatic);

    static Dictionary<string, Material> Materiales()
    {
        var d = new Dictionary<string, Material>();
        var sh = Shader.Find("REDES-VR/PizarraPincel");
        if (sh == null) log.AppendLine("AVISO: falta el shader REDES-VR/PizarraPincel (Assets/Shaders/Pulido).");
        d["pincel"] = MatPincel("Pizarra_Pincel", sh, BlendMode.One);
        d["borrador"] = MatPincel("Pizarra_Borrador", sh, BlendMode.Zero);

        var t = Mat("Pizarra_Tinta", Color.white, 0f, 0.6f);
        t.SetFloat("_Surface", 1f); t.SetFloat("_Blend", 0f);
        t.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha); t.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
        t.SetFloat("_SrcBlendAlpha", (float)BlendMode.One); t.SetFloat("_DstBlendAlpha", (float)BlendMode.OneMinusSrcAlpha);
        t.SetFloat("_ZWrite", 0f); t.SetFloat("_AlphaClip", 0f);
        t.EnableKeyword("_SURFACE_TYPE_TRANSPARENT"); t.DisableKeyword("_ALPHAPREMULTIPLY_ON"); t.DisableKeyword("_ALPHATEST_ON");
        t.SetOverrideTag("RenderType", "Transparent");
        t.renderQueue = (int)RenderQueue.Transparent;
        t.SetShaderPassEnabled("DepthOnly", false);
        t.SetShaderPassEnabled("ShadowCaster", false);
        EditorUtility.SetDirty(t);
        d["tinta"] = t;

        var alu = AssetDatabase.LoadAssetAtPath<Material>(MatDir + "Aluminio.mat");
        d["aluminio"] = alu != null ? alu : Mat("Pizarra_Bandeja", new Color(0.75f, 0.76f, 0.78f), 0.8f, 0.5f);
        d["plumon"] = Mat("Plumon_Cuerpo", new Color(0.92f, 0.92f, 0.90f), 0f, 0.5f);
        d["borrador_cuerpo"] = Mat("Borrador_Cuerpo", new Color(0.12f, 0.25f, 0.55f), 0f, 0.4f);
        d["fieltro"] = Mat("Borrador_Fieltro", new Color(0.30f, 0.30f, 0.32f), 0f, 0.05f);
        d["botonL"] = Mat("Boton_Limpiar", new Color(0.30f, 0.33f, 0.38f), 0.2f, 0.5f);
        d["botonG"] = Mat("Boton_Guardar", new Color(0.10f, 0.42f, 0.22f), 0.2f, 0.5f);
        AssetDatabase.SaveAssets();
        return d;
    }

    static Material MatPincel(string name, Shader sh, BlendMode srcA)
    {
        string path = MatDir + name + ".mat";
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m == null) { m = new Material(sh != null ? sh : Shader.Find("Hidden/InternalErrorShader")) { name = name }; AssetDatabase.CreateAsset(m, path); }
        if (sh != null) m.shader = sh;
        m.SetFloat("_SrcBlendA", (float)srcA);
        m.SetFloat("_DstBlendA", (float)BlendMode.OneMinusSrcAlpha);
        EditorUtility.SetDirty(m);
        return m;
    }

    static Material Mat(string name, Color c, float metallic, float smooth)
    {
        string path = MatDir + name + ".mat";
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m == null)
        {
            m = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = name };
            AssetDatabase.CreateAsset(m, path);
        }
        m.SetColor("_BaseColor", c);
        m.SetFloat("_Metallic", metallic);
        m.SetFloat("_Smoothness", smooth);
        m.enableInstancing = true;
        EditorUtility.SetDirty(m);
        return m;
    }

    static string V(Vector3 v) => $"({v.x:0.000}; {v.y:0.000}; {v.z:0.000})";
}
#endif
