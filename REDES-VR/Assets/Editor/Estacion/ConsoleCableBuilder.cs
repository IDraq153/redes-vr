// =============================================================================
// ConsoleCableBuilder.cs - REDES-VR (Fase 3, hito 3.5b-2)
// Menu: REDES-VR > Configurar cable de consola (escena abierta)
//  1. Configura todos los Socket_CON de la escena como puertos enchufables (PortSocket "CON").
//     Switch: usa SwitchSetup.SetupPorts. Terminal: deduce la cara del puerto y su direccion.
//  2. Rebaja 12 mm el collider de la terminal por el lado del puerto (para poder insertar).
//  3. Crea el cable de consola (2 conectores celestes sobre el escritorio + cable visual).
//  4. Anade ConsoleLink a Terminal_Consola. Idempotente.
// =============================================================================
#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

public static class ConsoleCableBuilder
{
    public static void Build()
    {
        // Si la escena no tiene la terminal (ni su panel y enfoque), se coloca primero.
        if (GameObject.Find("Terminal_Consola") == null)
        {
            Debug.Log("[REDES-VR] La escena no tiene Terminal_Consola: la coloco antes de configurar el cable.");
            TerminalStationBuilder.Place();
            TerminalFocusBuilder.Build();
        }

        var scene = EditorSceneManager.GetActiveScene();
        Transform terminalRoot = null;
        Transform firstSwitch = null;
        PortSocket terminalPort = null;
        int configured = 0;

        foreach (var t in Object.FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (t.name != "Socket_CON") continue;
            var sw = FindAncestor(t, "Switch_1U");
            var term = FindAncestor(t, "Terminal_Consola");

            if (term != null)
            {
                terminalRoot = term;
                terminalPort = ConfigureTerminalPort(t, term);
                configured++;
            }
            else if (sw != null)
            {
                string dev = "SW1";
                var p01 = FindDeep(sw, "Socket_P01");
                if (p01 != null && p01.GetComponent<PortSocket>() != null) dev = p01.GetComponent<PortSocket>().deviceId;
                SwitchSetup.SetupPorts(sw.gameObject, dev);
                if (firstSwitch == null) firstSwitch = sw;
                configured++;
                Debug.Log("[REDES-VR] Puerto CON del switch '" + sw.name + "' configurado (deviceId " + dev + ").");
            }
        }

        if (configured == 0)
        {
            EditorUtility.DisplayDialog("REDES-VR", "No encuentro ningun 'Socket_CON' en la escena abierta.\nAbre PruebaConector y comprueba que los FBX nuevos se importaron.", "OK");
            return;
        }

        if (terminalRoot != null) AddLink(terminalRoot, terminalPort);
        if (terminalRoot == null)
            Debug.LogWarning("[REDES-VR] En esta escena ('" + scene.name + "') no hay Terminal_Consola: solo se configuro el puerto del switch. Para el flujo completo abre PruebaConector.");
        CreateConsoleCable(terminalRoot, firstSwitch);

        EditorSceneManager.MarkSceneDirty(scene);
        if (!string.IsNullOrEmpty(scene.path)) EditorSceneManager.SaveScene(scene);
        Debug.Log("[REDES-VR] Cable de consola listo. Puertos CON configurados: " + configured);
    }

    // ---------------------------------------------------------------- terminal
    static PortSocket ConfigureTerminalPort(Transform sock, Transform root)
    {
        // Cara del cuerpo donde esta el puerto (la mas cercana de las 4 verticales).
        Bounds b = BodyBounds(root);
        Vector3 p = sock.position;
        float dxp = Mathf.Abs(p.x - b.max.x), dxn = Mathf.Abs(p.x - b.min.x);
        float dzp = Mathf.Abs(p.z - b.max.z), dzn = Mathf.Abs(p.z - b.min.z);
        float m = Mathf.Min(Mathf.Min(dxp, dxn), Mathf.Min(dzp, dzn));
        Vector3 outward = m == dxp ? Vector3.right : m == dxn ? Vector3.left : m == dzp ? Vector3.forward : Vector3.back;
        Vector3 inward = -outward;

        var go = sock.gameObject;
        var col = go.GetComponent<SphereCollider>();
        if (col == null) col = go.AddComponent<SphereCollider>();
        col.isTrigger = true;
        col.radius = SwitchSetup.SocketRadius;

        var attach = sock.Find("Attach");
        if (attach == null)
        {
            attach = new GameObject("Attach").transform;
            attach.SetParent(sock, false);
        }
        attach.position = sock.position;
        attach.rotation = Quaternion.LookRotation(inward, Vector3.up);

        var xs = SwitchSetup.EnsureSmartSocket(go);
        xs.attachTransform = attach;
        xs.showInteractableHoverMeshes = false;

        var ps = go.GetComponent<PortSocket>();
        if (ps == null) ps = go.AddComponent<PortSocket>();
        ps.portName = "CON";
        ps.deviceId = "TERM1";
        EditorUtility.SetDirty(go);

        ShrinkCollision(root, outward);
        Debug.Log("[REDES-VR] Puerto CON de la terminal: cara " + outward + " (el conector entra hacia " + inward + ").");
        return ps;
    }

    static Bounds BodyBounds(Transform root)
    {
        var body = FindDeep(root, "Terminal_Cuerpo");
        var r = body != null ? body.GetComponent<Renderer>() : null;
        return r != null ? r.bounds : SwitchSetup.RenderBounds(root.gameObject);
    }

    // El collider de la terminal no debe tapar la boca del puerto: se rebaja 12 mm por ese lado.
    static void ShrinkCollision(Transform root, Vector3 outward)
    {
        var colT = FindDeep(root, "Terminal_Colision");
        if (colT == null) return;
        if (colT.Find("_ConsolaAjustada") != null) return;   // ya hecho
        var box = colT.GetComponent<BoxCollider>();
        if (box == null) return;

        Vector3 l = colT.InverseTransformDirection(outward);
        int i = Mathf.Abs(l.x) > Mathf.Abs(l.y) ? (Mathf.Abs(l.x) > Mathf.Abs(l.z) ? 0 : 2) : (Mathf.Abs(l.y) > Mathf.Abs(l.z) ? 1 : 2);
        float sign = Mathf.Sign(l[i]);
        float delta = 0.012f / Mathf.Max(0.0001f, Mathf.Abs(colT.lossyScale[i]));
        Vector3 size = box.size, center = box.center;
        size[i] -= delta;
        center[i] -= sign * delta * 0.5f;
        box.size = size;
        box.center = center;

        var mark = new GameObject("_ConsolaAjustada").transform;   // marca para no repetir
        mark.SetParent(colT, false);
        EditorUtility.SetDirty(box);
    }

    // ---------------------------------------------------------------- enlace + cable
    static void AddLink(Transform root, PortSocket terminalPort)
    {
        var link = root.GetComponent<ConsoleLink>();
        if (link == null) link = Undo.AddComponent<ConsoleLink>(root.gameObject);
        var panel = Object.FindAnyObjectByType<TerminalPanel>();
        link.panel = panel;
        link.terminalPort = terminalPort;
        if (panel != null)
        {
            panel.connectOnStart = false;      // ahora la consola se abre al enchufar el cable
            EditorUtility.SetDirty(panel);
        }
        EditorUtility.SetDirty(link);
    }

    static void CreateConsoleCable(Transform terminalRoot, Transform firstSwitch)
    {
        if (GameObject.Find("CableConsola") != null) return;

        // Donde dejar los conectores: sobre el escritorio; si no hay, junto a la terminal; si no, junto al switch.
        float x, y, z = 0f;
        var desk = GameObject.Find("Escritorio_Terminal");
        if (desk != null)
        {
            y = desk.transform.position.y + desk.transform.localScale.y * 0.5f + 0.03f;
            x = desk.transform.position.x - 0.35f;
            z = desk.transform.position.z;
        }
        else if (terminalRoot != null)
        {
            var p = terminalRoot.position;
            x = p.x - 0.35f; y = p.y + 0.03f; z = p.z;
        }
        else if (firstSwitch != null)
        {
            var p = firstSwitch.position;
            x = p.x; y = p.y + 0.05f; z = p.z - 0.3f;
        }
        else return;

        var mat = SwitchSetup.Mat("Plug_Consola_Celeste", new Color(0.00f, 0.72f, 0.92f), 0f, 0.5f);
        var holder = new GameObject("CableConsola");
        var a = SwitchSetup.CreatePlug("Consola_A", holder.transform, new Vector3(x, y, z), Quaternion.identity, "Consola_1", "A", mat);
        var b = SwitchSetup.CreatePlug("Consola_B", holder.transform, new Vector3(x + 0.06f, y, z), Quaternion.identity, "Consola_1", "B", mat);
        var cable = SwitchSetup.CreateCable("Cable_Consola", holder.transform, a, b, mat);
        cable.GetComponent<CableLineRenderer>().cableLength = 2.5f;   // holgura para llegar del switch a la terminal
    }

    // ---------------------------------------------------------------- utilidades
    static Transform FindAncestor(Transform t, string prefix)
    {
        for (var c = t; c != null; c = c.parent)
            if (c.name.StartsWith(prefix)) return c;
        return null;
    }

    static Transform FindDeep(Transform root, string name)
    {
        foreach (var t in root.GetComponentsInChildren<Transform>(true))
            if (t.name == name) return t;
        return null;
    }
}
#endif
