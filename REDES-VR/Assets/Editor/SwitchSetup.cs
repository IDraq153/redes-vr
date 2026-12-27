// =============================================================================
// SwitchSetup.cs  -  REDES-VR (Editor)
// Utilidades compartidas por ConnectorTestBuilder y DataCenterSwitchPlacer:
//   - Instanciar Switch_1U.fbx y orientarlo (frente = donde están los puertos).
//   - Configurar los 28 puertos (collider trigger + XRSocketInteractor + PortSocket + LED).
//   - Colisión del cuerpo del switch (con el frente rebajado 12 mm para poder insertar).
//   - Crear conectores RJ45 agarrables y el cable visual.
// =============================================================================
#if UNITY_EDITOR
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

public static class SwitchSetup
{
    public const string SwitchFbx = "Assets/Models/Switch_1U.fbx";
    const string MatDir = "Assets/ConectorTest/Materials";
    const float InsertDepth = 0.012f;   // lo que puede entrar el plug (RJ45 ~12 mm)
    public const float SocketRadius = 0.030f;   // iman de 3 cm; SmartSocketInteractor elige solo el puerto mas cercano

    static readonly Dictionary<string, Material> mats = new Dictionary<string, Material>();

    // ------------------------------------------------------------ SWITCH
    public static GameObject Instantiate(Transform parent)
    {
        var fbx = AssetDatabase.LoadAssetAtPath<GameObject>(SwitchFbx);
        if (fbx == null) return null;
        var sw = (GameObject)PrefabUtility.InstantiatePrefab(fbx);
        sw.name = "Switch_1U";
        sw.transform.SetParent(parent, false);
        return sw;
    }

    /// <summary>
    /// Gira el switch para que el frente (lado de los puertos) mire hacia frontDir y la
    /// altura quede en +Y; luego lo centra de modo que el punto central de su frente
    /// quede en frontPoint (coordenadas de mundo).
    /// </summary>
    public static void OrientAndPlace(GameObject sw, Vector3 frontDir, Vector3 frontPoint)
    {
        frontDir.y = 0f;
        frontDir.Normalize();

        var sockets = GetSockets(sw);
        Bounds b = RenderBounds(sw);
        Vector3 s = b.size;

        int iW = 0, iH = 0;
        for (int i = 1; i < 3; i++) { if (s[i] > s[iW]) iW = i; if (s[i] < s[iH]) iH = i; }
        int iD = 3 - iW - iH;

        float sign = (Centroid(sockets)[iD] - b.center[iD]) >= 0 ? 1f : -1f;
        Vector3 front = Axis(iD) * sign;
        Vector3 up = Axis(iH);

        Quaternion cur = Quaternion.LookRotation(front, up);
        Quaternion want = Quaternion.LookRotation(frontDir, Vector3.up);
        sw.transform.rotation = want * Quaternion.Inverse(cur) * sw.transform.rotation;

        b = RenderBounds(sw);
        float half = Mathf.Abs(Vector3.Dot(b.extents, frontDir));
        Vector3 target = frontPoint - frontDir * half;
        target.y = frontPoint.y;
        sw.transform.position += target - b.center;

        // comprobación: los puertos deben estar del lado de frontDir
        b = RenderBounds(sw);
        if (Vector3.Dot(Centroid(sockets) - b.center, frontDir) < 0f)
            Debug.LogWarning("[SwitchSetup] Los puertos quedaron mirando hacia atrás: gira Switch_1U 180° en Y.");
    }

    /// <summary>Collider del cuerpo, alineado a ejes de mundo, sin los primeros 12 mm del frente.</summary>
    public static void AddBodyCollider(GameObject sw, Transform parent, Vector3 frontDir)
    {
        frontDir.y = 0f;
        frontDir.Normalize();
        Bounds b = RenderBounds(sw);

        int axis = Mathf.Abs(frontDir.x) > Mathf.Abs(frontDir.z) ? 0 : 2;
        Vector3 size = b.size;
        size[axis] -= InsertDepth;
        Vector3 center = b.center - frontDir * (InsertDepth / 2f);

        var old = parent.Find("Switch_Colision");
        if (old != null) Object.DestroyImmediate(old.gameObject);

        var go = new GameObject("Switch_Colision");
        go.transform.SetParent(parent, true);
        go.transform.SetPositionAndRotation(center, Quaternion.identity);
        var col = go.AddComponent<BoxCollider>();
        col.size = size;
    }

    public static void SetupPorts(GameObject sw, string deviceId)
    {
        var ledOn = Emissive("LED_On", new Color(0.1f, 1f, 0.2f), 3f);
        var ledOff = Mat("LED_Off", new Color(0.05f, 0.06f, 0.05f), 0f, 0.2f);

        var leds = new Dictionary<string, Renderer>();
        foreach (var r in sw.GetComponentsInChildren<Renderer>(true))
            if (r.name.StartsWith("LED_")) leds[r.name] = r;

        foreach (var kv in leds)
            kv.Value.sharedMaterial = (kv.Key == "LED_PWR" || kv.Key == "LED_SYS") ? ledOn : ledOff;

        foreach (var sock in GetSockets(sw))
        {
            var go = sock.gameObject;

            var col = go.GetComponent<SphereCollider>();
            if (col == null) col = go.AddComponent<SphereCollider>();
            col.isTrigger = true;
            col.radius = SocketRadius;

            // Punto de anclaje: +Z mira hacia DENTRO del switch (el plug entra apuntando a +Z de su atajo)
            var attach = sock.Find("Attach");
            if (attach == null)
            {
                var a = new GameObject("Attach");
                attach = a.transform;
                attach.SetParent(sock, false);
            }
            Vector3 inward = -FrontOf(sw);
            attach.position = sock.position;
            attach.rotation = Quaternion.LookRotation(inward, Vector3.up);

            var xs = EnsureSmartSocket(go);
            xs.attachTransform = attach;
            xs.showInteractableHoverMeshes = false;

            var ps = go.GetComponent<PortSocket>();
            if (ps == null) ps = go.AddComponent<PortSocket>();
            ps.portName = sock.name.Replace("Socket_", "");
            ps.deviceId = deviceId;
            ps.ledOn = ledOn;
            ps.ledOff = ledOff;
            leds.TryGetValue("LED_" + ps.portName, out ps.led);
            EditorUtility.SetDirty(go);
        }
    }

    /// <summary>
    /// Deja en el puerto un SmartSocketInteractor (solo engancha el puerto mas cercano a la punta del conector).
    /// Si habia un XRSocketInteractor normal lo sustituye (quita antes el PortSocket, que lo requiere;
    /// quien llama lo vuelve a anadir).
    /// </summary>
    public static XRSocketInteractor EnsureSmartSocket(GameObject go)
    {
        var plain = go.GetComponent<XRSocketInteractor>();
        if (plain != null && !(plain is SmartSocketInteractor))
        {
            var oldPort = go.GetComponent<PortSocket>();
            if (oldPort != null) Object.DestroyImmediate(oldPort);
            Object.DestroyImmediate(plain);
            plain = null;
        }
        return plain != null ? plain : go.AddComponent<SmartSocketInteractor>();
    }

    // Dirección de mundo del frente del switch ya orientado (centro del switch -> centroide de puertos).
    public static Vector3 FrontOf(GameObject sw)
    {
        Bounds b = RenderBounds(sw);
        var sockets = GetSockets(sw);
        Vector3 d = Centroid(sockets) - b.center;
        d.y = 0f;
        // Los puertos forman una fila: el frente es perpendicular a ella. (Con los puertos agrupados a un lado,
        // como en Router_1U, el eje dominante del centroide daba el costado del equipo.)
        if (sockets.Count > 1)
        {
            Vector3 min = sockets[0].position, max = min;
            foreach (var t in sockets) { min = Vector3.Min(min, t.position); max = Vector3.Max(max, t.position); }
            Vector3 fila = max - min;
            if (fila.x > fila.z + 0.01f) return new Vector3(0, 0, Mathf.Sign(d.z));
            if (fila.z > fila.x + 0.01f) return new Vector3(Mathf.Sign(d.x), 0, 0);
        }
        // eje dominante
        if (Mathf.Abs(d.x) > Mathf.Abs(d.z)) return new Vector3(Mathf.Sign(d.x), 0, 0);
        return new Vector3(0, 0, Mathf.Sign(d.z));
    }

    public static List<Transform> GetSockets(GameObject sw)
    {
        var list = new List<Transform>();
        foreach (var t in sw.GetComponentsInChildren<Transform>(true))
            if (t.name.StartsWith("Socket_")) list.Add(t);
        return list;
    }

    // ------------------------------------------------------------- PLUG
    // Local: +Z = punta del RJ45 (entra al puerto), -Z = bota y cable.
    public static Transform CreatePlug(string name, Transform parent, Vector3 pos, Quaternion rot,
                                       string cableId, string end, Material m)
    {
        var plug = new GameObject(name);
        plug.transform.SetParent(parent, false);
        plug.transform.SetPositionAndRotation(pos, rot);

        Part("Punta", plug.transform, new Vector3(0, 0, 0f), new Vector3(0.0117f, 0.0085f, 0.018f), m);
        Part("Bota", plug.transform, new Vector3(0, 0, -0.034f), new Vector3(0.022f, 0.018f, 0.050f), m);

        var anchor = new GameObject("CableAnchor").transform;
        anchor.SetParent(plug.transform, false);
        anchor.localPosition = new Vector3(0, 0, -0.06f);

        var attach = new GameObject("AttachPoint").transform;
        attach.SetParent(plug.transform, false);
        attach.localPosition = new Vector3(0, 0, 0.009f);   // la punta

        var rb = plug.AddComponent<Rigidbody>();
        rb.mass = 0.05f;
        rb.interpolation = RigidbodyInterpolation.Interpolate;
        rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;

        var box = plug.AddComponent<BoxCollider>();
        box.center = new Vector3(0, 0, -0.025f);
        box.size = new Vector3(0.022f, 0.018f, 0.07f);

        var grab = plug.AddComponent<XRGrabInteractable>();
        grab.attachTransform = attach;
        grab.useDynamicAttach = false;
        grab.movementType = XRBaseInteractable.MovementType.VelocityTracking;
        grab.throwOnDetach = false;

        var cc = plug.AddComponent<CableConnector>();
        cc.cableId = cableId;
        cc.endpoint = end;
        return plug.transform;
    }

    public static GameObject CreateCable(string name, Transform parent, Transform plugA, Transform plugB, Material m)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        var lr = go.AddComponent<LineRenderer>();
        lr.widthMultiplier = 0.006f;
        lr.sharedMaterial = m;
        lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        lr.receiveShadows = false;
        var cl = go.AddComponent<CableLineRenderer>();
        cl.anchorA = plugA.Find("CableAnchor");
        cl.anchorB = plugB.Find("CableAnchor");
        cl.cableLength = 1.2f;
        return go;
    }

    // ----------------------------------------------------------- HELPERS
    public static Vector3 Axis(int i) => i == 0 ? Vector3.right : (i == 1 ? Vector3.up : Vector3.forward);

    static Vector3 Centroid(List<Transform> ts)
    {
        Vector3 c = Vector3.zero;
        foreach (var t in ts) c += t.position;
        return ts.Count > 0 ? c / ts.Count : c;
    }

    public static Bounds RenderBounds(GameObject go)
    {
        var rs = go.GetComponentsInChildren<Renderer>(true);
        Bounds b = rs[0].bounds;
        for (int i = 1; i < rs.Length; i++) b.Encapsulate(rs[i].bounds);
        return b;
    }

    public static GameObject Box(string name, Transform parent, Vector3 pos, Vector3 scale, Material m, bool collider)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.name = name;
        go.transform.SetParent(parent, false);
        go.transform.localPosition = pos;
        go.transform.localScale = scale;
        go.GetComponent<Renderer>().sharedMaterial = m;
        if (!collider) Object.DestroyImmediate(go.GetComponent<Collider>());
        return go;
    }

    static void Part(string name, Transform parent, Vector3 localPos, Vector3 scale, Material m)
        => Box(name, parent, localPos, scale, m, false);

    public static void EnsureFolder(string path)
    {
        if (AssetDatabase.IsValidFolder(path)) return;
        string parent = System.IO.Path.GetDirectoryName(path).Replace('\\', '/');
        EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, System.IO.Path.GetFileName(path));
    }

    public static Material Mat(string name, Color c, float metallic, float smooth)
    {
        EnsureFolder(MatDir);
        if (mats.TryGetValue(name, out var cached) && cached != null) return cached;
        string path = MatDir + "/" + name + ".mat";
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m == null)
        {
            var sh = Shader.Find("Universal Render Pipeline/Lit");
            if (sh == null) sh = Shader.Find("Standard");
            m = new Material(sh) { name = name };
            AssetDatabase.CreateAsset(m, path);
        }
        m.SetColor("_BaseColor", c);
        m.SetColor("_Color", c);
        m.SetFloat("_Metallic", metallic);
        m.SetFloat("_Smoothness", smooth);
        EditorUtility.SetDirty(m);
        mats[name] = m;
        return m;
    }

    public static Material Emissive(string name, Color c, float intensity)
    {
        var m = Mat(name, c * 0.2f, 0f, 0.3f);
        m.EnableKeyword("_EMISSION");
        m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.BakedEmissive;
        m.SetColor("_EmissionColor", c * intensity);
        EditorUtility.SetDirty(m);
        return m;
    }
}
#endif
