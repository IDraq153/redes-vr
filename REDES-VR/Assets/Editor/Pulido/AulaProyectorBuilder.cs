// =============================================================================
// AulaProyectorBuilder.cs  -  REDES-VR (pulido: "Proyector con YouTube", bloque 2)
// Menu: REDES-VR > Pulido > Montar proyector (escena abierta)   (idempotente)
// Requiere el objeto Aula_Lab (DataCenter.unity tras "Montar aula"). Borra y recrea Aula_Lab/Proyector_YouTube:
//   Imagen_Proyectada  quad 16:10 sobre Pantalla_Proyeccion (shader REDES-VR/Proyeccion, unlit)
//   Pantalla_UI        Canvas World-Space 1280x800 (TrackedDeviceGraphicRaycaster):
//                        Superficie (Image alfa 0 + BoxCollider + XRSimpleInteractable + ProyectorPantallaInput)
//                        Aviso (mensajes: cargando / errores), oculto
//   Haz_Proyector      cono de luz lente -> esquinas de la pantalla (malla generada, REDES-VR/HazProyector)
//   Luz_Pantalla       luz puntual suave delante de la pantalla (sin sombras)
//   Atril_Panel        Canvas World-Space 1000x810 a 0,0006 (0,60 x 0,49 m) sobre Atril_Docente, inclinado 40°
//   ProyectorAula      en la raiz: UWB (engine CEF, TCP, Input System), caja del aula, distancias.
// Direcciones: NO se usa la rotacion de ScreenAnchor_Proyeccion (su forward va HACIA DENTRO);
// la cara visible se deduce de la posicion del Proyector respecto de la pantalla.
// Setup(root, log) lo llamara tambien "Montar aula" (bloque 3). Informe: Logs/proyector_montaje.txt
// =============================================================================
#if UNITY_EDITOR
using System.IO;
using System.Text;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.UI;
using VoltstroStudios.UnityWebBrowser.Communication;
using VoltstroStudios.UnityWebBrowser.Core.Engines;
using VoltstroStudios.UnityWebBrowser.Input;

public static class AulaProyectorBuilder
{
    public const string RootName = "Proyector_YouTube";
    const string MatDir = "Assets/Models/Materials/Pulido";
    const string GenDir = "Assets/Models/Generados";
    const string EnginePath = "Packages/dev.voltstro.unitywebbrowser.engine.cef/Resources/Cef Engine Configuration.asset";
    const string TcpPath = "Packages/dev.voltstro.unitywebbrowser/Resources/TCP Communication Layer.asset";
    const string InputPath = "Packages/dev.voltstro.unitywebbrowser/Resources/Input System Handler.asset";
    const string BackupScene = "Assets/Scenes/Respaldo/DataCenter_pre-proyector.unity";
    const int PxW = 1280, PxH = 800;
    const float AtrilEscala = 0.0006f, AtrilTilt = 40f;

    [MenuItem("REDES-VR/Pulido/Montar proyector (escena abierta)", false, 310)]
    public static void Menu()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        { EditorUtility.DisplayDialog("Proyector", "Deten el Play primero.", "OK"); return; }
        var rootGo = GameObject.Find("Aula_Lab");
        if (rootGo == null)
        { EditorUtility.DisplayDialog("Proyector", "No hay Aula_Lab en la escena abierta.\nAbre DataCenter.unity (o usa Montar aula).", "OK"); return; }

        var scene = EditorSceneManager.GetActiveScene();
        if (scene.path.EndsWith("DataCenter.unity") && AssetDatabase.LoadAssetAtPath<SceneAsset>(BackupScene) == null)
            AssetDatabase.CopyAsset(scene.path, BackupScene);

        var log = new StringBuilder();
        log.AppendLine("Montar proyector  " + System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  escena " + scene.path);
        if (!Setup(rootGo.transform, log)) { Debug.LogError("[Proyector] Montaje fallido:\n" + log); return; }

        EditorSceneManager.MarkSceneDirty(scene);
        if (!string.IsNullOrEmpty(scene.path)) EditorSceneManager.SaveScene(scene);
        AssetDatabase.SaveAssets();
        string file = Path.GetFullPath(Path.Combine(Application.dataPath, "../Logs/proyector_montaje.txt"));
        File.WriteAllText(file, log.ToString());
        Debug.Log("[Proyector] Montaje listo. Informe: " + file + "\n" + log);
    }

    public static bool Setup(Transform root, StringBuilder log)
    {
        var old = root.Find(RootName);
        if (old != null) Object.DestroyImmediate(old.gameObject);

        Transform aula = root.Find("Aula") ?? AulaImportSetup.Find(root, "Aula");
        if (aula == null) { log.AppendLine("ERROR: no encontre Aula bajo " + root.name); return false; }
        var pR = R(AulaImportSetup.Find(aula, "Pantalla_Proyeccion"));
        var prR = R(AulaImportSetup.Find(aula, "Proyector"));
        var atR = R(AulaImportSetup.Find(aula, "Atril_Docente"));
        if (pR == null || prR == null) { log.AppendLine("ERROR: faltan las mallas Pantalla_Proyeccion o Proyector en Aula"); return false; }

        var engine = AssetDatabase.LoadAssetAtPath<Engine>(EnginePath);
        var tcp = AssetDatabase.LoadAssetAtPath<CommunicationLayer>(TcpPath);
        var input = AssetDatabase.LoadAssetAtPath<WebBrowserInputHandler>(InputPath);
        if (engine == null || tcp == null || input == null) { log.AppendLine("ERROR: faltan assets de UWB (engine/TCP/input)"); return false; }

        // --------------------------------------------------------------- geometria de la pantalla
        Bounds bp = pR.bounds, bpr = prR.bounds;
        Vector3 c = bp.center;
        Vector3 facing = bpr.center - c; facing.y = 0f; facing.Normalize();          // cara visible -> hacia el aula
        Vector3 right = Vector3.Cross(Vector3.up, -facing).normalized;               // derecha del espectador
        float w = Mathf.Abs(bp.size.x * right.x) + Mathf.Abs(bp.size.z * right.z);
        float h = bp.size.y;
        float mw = w - 0.04f, mh = h - 0.04f, aspect = (float)PxW / PxH;
        if (mw / mh > aspect) mw = mh * aspect; else mh = mw / aspect;
        Quaternion rot = Quaternion.LookRotation(-facing, Vector3.up);
        log.AppendLine($"Pantalla_Proyeccion: centro {V(c)}, {w:0.00} x {h:0.00} m; cara visible hacia {V(facing)}; imagen {mw:0.00} x {mh:0.00} m ({PxW}x{PxH})");

        var go = new GameObject(RootName);
        go.transform.SetParent(root, false);
        Undo.RegisterCreatedObjectUndo(go, "Montar proyector");

        // --------------------------------------------------------------- 1) imagen proyectada
        var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
        quad.name = "Imagen_Proyectada";
        Object.DestroyImmediate(quad.GetComponent<Collider>());
        quad.transform.SetParent(go.transform, false);
        quad.transform.SetPositionAndRotation(c + facing * 0.006f, rot);
        quad.transform.localScale = new Vector3(mw, mh, 1f);
        var qr = quad.GetComponent<MeshRenderer>();
        qr.sharedMaterial = Mat("Proyeccion", "REDES-VR/Proyeccion");
        SinSombras(qr);

        // --------------------------------------------------------------- 2) UI sobre la pantalla
        var cv = new GameObject("Pantalla_UI", typeof(RectTransform), typeof(Canvas));
        cv.transform.SetParent(go.transform, false);
        cv.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
        var crt = (RectTransform)cv.transform;
        crt.sizeDelta = new Vector2(PxW, PxH);
        crt.SetPositionAndRotation(c + facing * 0.012f, rot);
        crt.localScale = new Vector3(mw / PxW, mh / PxH, mw / PxW);
        cv.AddComponent<TrackedDeviceGraphicRaycaster>();

        var sup = new GameObject("Superficie", typeof(RectTransform), typeof(Image));
        sup.transform.SetParent(cv.transform, false);
        Stretch((RectTransform)sup.transform, 0f);
        var si = sup.GetComponent<Image>();
        si.color = new Color(1f, 1f, 1f, 0f);
        si.raycastTarget = true;
        var box = sup.AddComponent<BoxCollider>();                                    // antes que el interactable
        box.size = new Vector3(PxW, PxH, 10f);
        sup.AddComponent<XRSimpleInteractable>();
        var pin = sup.AddComponent<ProyectorPantallaInput>();

        var av = new GameObject("Aviso", typeof(RectTransform), typeof(Image));
        av.transform.SetParent(cv.transform, false);
        var art = (RectTransform)av.transform;
        art.anchorMin = new Vector2(0.08f, 0.05f); art.anchorMax = new Vector2(0.92f, 0.24f);
        art.offsetMin = art.offsetMax = Vector2.zero;
        var ai = av.GetComponent<Image>();
        ai.color = new Color(0.02f, 0.04f, 0.08f, 0.82f);
        ai.raycastTarget = false;
        var at = new GameObject("Texto", typeof(RectTransform), typeof(TextMeshProUGUI));
        at.transform.SetParent(av.transform, false);
        Stretch((RectTransform)at.transform, 18f);
        var tmp = at.GetComponent<TextMeshProUGUI>();
        tmp.fontSize = 36; tmp.alignment = TextAlignmentOptions.Center;
        tmp.textWrappingMode = TextWrappingModes.Normal; tmp.raycastTarget = false;
        tmp.text = "Encendiendo el proyector...";
        av.SetActive(false);

        // --------------------------------------------------------------- 3) haz de luz
        Vector3 dir = (c - bpr.center).normalized;
        Vector3 lente = bpr.ClosestPoint(bpr.center + dir * 10f) + dir * 0.005f;
        Vector3 lr = Vector3.Cross(Vector3.up, dir).normalized, lu = Vector3.Cross(dir, lr).normalized;
        const float la = 0.035f, lb = 0.022f;
        Vector3[] L = { lente - lr * la - lu * lb, lente + lr * la - lu * lb, lente + lr * la + lu * lb, lente - lr * la + lu * lb };
        Vector3 sc = c + facing * 0.01f; float hw = mw * 0.5f, hh = mh * 0.5f;
        Vector3[] S = { sc - right * hw - Vector3.up * hh, sc + right * hw - Vector3.up * hh, sc + right * hw + Vector3.up * hh, sc - right * hw + Vector3.up * hh };
        var haz = new GameObject("Haz_Proyector", typeof(MeshFilter), typeof(MeshRenderer));
        haz.transform.SetParent(go.transform, false);
        haz.transform.SetPositionAndRotation(lente, Quaternion.identity);
        haz.GetComponent<MeshFilter>().sharedMesh = MallaHaz(L, S, lente);
        var hr = haz.GetComponent<MeshRenderer>();
        hr.sharedMaterial = Mat("HazProyector", "REDES-VR/HazProyector");
        SinSombras(hr);
        log.AppendLine($"Lente del proyector {V(lente)}; distancia a la pantalla {Vector3.Distance(lente, c):0.00} m");

        // --------------------------------------------------------------- 4) luz suave
        var lg = new GameObject("Luz_Pantalla");
        lg.transform.SetParent(go.transform, false);
        lg.transform.position = c + facing * 0.7f;
        var luz = lg.AddComponent<Light>();
        luz.type = LightType.Point; luz.range = 2.6f; luz.intensity = 0.35f;
        luz.color = new Color(0.85f, 0.9f, 1f); luz.shadows = LightShadows.None;
        luz.lightmapBakeType = LightmapBakeType.Realtime;

        // --------------------------------------------------------------- 5) panel del atril
        Vector3 pos;
        if (atR != null)
        {
            Bounds ba = atR.bounds;
            float ext = Mathf.Abs(ba.extents.x * facing.x) + Mathf.Abs(ba.extents.z * facing.z);
            pos = new Vector3(ba.center.x, ba.max.y + 0.13f, ba.center.z) + facing * (ext + 0.04f);
            log.AppendLine($"Atril_Docente: centro {V(ba.center)}, alto {ba.max.y:0.00} m");
        }
        else
        {
            pos = c + facing * 1.2f - right * 1.6f; pos.y = 1.15f;
            log.AppendLine("AVISO: no encontre Atril_Docente; panel junto a la pantalla.");
        }
        var panel = new GameObject("Atril_Panel", typeof(RectTransform), typeof(Canvas));
        panel.transform.SetParent(go.transform, false);
        panel.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
        var prt = (RectTransform)panel.transform;
        prt.sizeDelta = new Vector2(ProyectorAtril.W, ProyectorAtril.H);
        prt.SetPositionAndRotation(pos, Quaternion.LookRotation(-facing, Vector3.up) * Quaternion.Euler(AtrilTilt, 0f, 0f));
        prt.localScale = Vector3.one * AtrilEscala;
        panel.AddComponent<TrackedDeviceGraphicRaycaster>();
        var refUi = new GameObject("UI", typeof(RectTransform), typeof(Image));           // solo para verlo en el editor
        refUi.transform.SetParent(panel.transform, false);
        Stretch((RectTransform)refUi.transform, 0f);
        refUi.GetComponent<Image>().color = DesktopUI.Bg;
        refUi.GetComponent<Image>().raycastTarget = false;
        var atril = panel.AddComponent<ProyectorAtril>();
        log.AppendLine($"Atril_Panel: {V(pos)}, {ProyectorAtril.W * AtrilEscala:0.00} x {ProyectorAtril.H * AtrilEscala:0.00} m, inclinado {AtrilTilt}°");

        // --------------------------------------------------------------- 6) controlador
        Bounds ab = new Bounds(aula.position, Vector3.zero); bool first = true;
        foreach (var r in aula.GetComponentsInChildren<MeshRenderer>(true))
        {
            if (first) { ab = r.bounds; first = false; } else ab.Encapsulate(r.bounds);
        }
        Vector3 size = ab.size; size.x -= 0.6f; size.z -= 0.6f; size.y = Mathf.Max(size.y, 3.5f) + 1f;
        var pa = go.AddComponent<ProyectorAula>();
        pa.pantalla = qr; pa.haz = hr; pa.luzPantalla = luz;
        pa.avisoRaiz = av; pa.avisoTexto = tmp;
        pa.aulaCentro = ab.center; pa.aulaTam = size;
        pa.engine = engine; pa.comunicacion = tcp; pa.entrada = input;
        pa.ancho = PxW; pa.alto = PxH;
        pin.proyector = pa;
        atril.proyector = pa;
        ProyectorBotonMenu.Construir(go.transform, pa, log);      // boton ENCENDER/APAGAR de la pared
        log.AppendLine($"Caja del aula: centro {V(ab.center)}, tamano {V(size)}; descarga a {pa.distanciaDescarga} m fuera");
        return true;
    }

    // ------------------------------------------------------------------ utilidades
    static Renderer R(Transform t) => t != null ? t.GetComponent<Renderer>() : null;

    static void SinSombras(MeshRenderer r)
    {
        r.shadowCastingMode = ShadowCastingMode.Off;
        r.receiveShadows = false;
        r.lightProbeUsage = LightProbeUsage.Off;
        r.reflectionProbeUsage = ReflectionProbeUsage.Off;
    }

    static void Stretch(RectTransform rt, float margin)
    {
        rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
        rt.offsetMin = new Vector2(margin, margin); rt.offsetMax = new Vector2(-margin, -margin);
    }

    static void Carpeta(string path)
    {
        if (AssetDatabase.IsValidFolder(path)) return;
        string parent = Path.GetDirectoryName(path).Replace('\\', '/');
        Carpeta(parent);
        AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
    }

    static Material Mat(string name, string shaderName)
    {
        Carpeta(MatDir);
        string path = MatDir + "/" + name + ".mat";
        var sh = Shader.Find(shaderName);
        if (sh == null) Debug.LogError("[Proyector] No encuentro el shader " + shaderName + " (revisa errores de compilacion del shader)");
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m == null) { m = new Material(sh); AssetDatabase.CreateAsset(m, path); }
        else if (sh != null && m.shader != sh) m.shader = sh;
        return m;
    }

    // 4 caras (abajo, derecha, arriba, izquierda) del tronco de piramide lente -> pantalla.
    // uv.x a lo ancho de la cara, uv.y = 0 en el lente y 1 en la pantalla. Se guarda como asset (no infla la escena).
    static Mesh MallaHaz(Vector3[] L, Vector3[] S, Vector3 origen)
    {
        var v = new Vector3[16]; var uv = new Vector2[16]; var tri = new int[24];
        for (int f = 0; f < 4; f++)
        {
            int a = f, b = (f + 1) % 4, k = f * 4;
            v[k] = L[a] - origen; v[k + 1] = L[b] - origen; v[k + 2] = S[b] - origen; v[k + 3] = S[a] - origen;
            uv[k] = new Vector2(0, 0); uv[k + 1] = new Vector2(1, 0); uv[k + 2] = new Vector2(1, 1); uv[k + 3] = new Vector2(0, 1);
            int t = f * 6;
            tri[t] = k; tri[t + 1] = k + 1; tri[t + 2] = k + 2; tri[t + 3] = k; tri[t + 4] = k + 2; tri[t + 5] = k + 3;
        }
        Carpeta(GenDir);
        string path = GenDir + "/HazProyector.asset";
        var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(path);
        bool nueva = mesh == null;
        if (nueva) mesh = new Mesh { name = "HazProyector" };
        mesh.Clear();
        mesh.vertices = v; mesh.uv = uv; mesh.triangles = tri;
        mesh.RecalculateNormals(); mesh.RecalculateBounds();
        if (nueva) AssetDatabase.CreateAsset(mesh, path); else EditorUtility.SetDirty(mesh);
        return mesh;
    }

    static string V(Vector3 v) => $"({v.x:0.000}; {v.y:0.000}; {v.z:0.000})";
}
#endif
