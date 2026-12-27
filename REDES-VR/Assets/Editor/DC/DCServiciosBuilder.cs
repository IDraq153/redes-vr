// =============================================================================
// DCServiciosBuilder.cs - REDES-VR (rediseno del DC, paso 3 / servicios S1)
// Menu: REDES-VR > DC > Montar servicios (T2, SRV1, par 21)      (tambien lo llama "Montar DC" al final)
//
// Idempotente: destruye y recrea solo DC_Rediseno/DC_Servicios (y reajusta componentes ya existentes).
//  1. LabBridge: SRV1 -> srv1 (sin overrides de IP; bridge_api traduce srv1:eth1 -> nic1) y
//     timeoutSeconds >= 20; laptops: dhcpTimeout >= 15 (DHCP por relay).
//  2. SRV1/CON: el Servidor_2U no trae Socket_CON; su Socket_P02 pasa a ser el puerto de consola
//     (PortSocket "CON": solo acepta el cable celeste; LabBridge lo ignora).
//  3. T2 funcional: TerminalPanel_T2 (clon del panel de T1, nodo srv1, F2 no la enfoca desde lejos),
//     ConsoleLink (TERM2/CON), TerminalFocusStation, teclado fisico/virtual propio y cable de consola
//     celeste "Consola_T2" (4 m) sobre el escritorio de T2. Quita el canvas provisional Pantalla_T2.
//  4. Par 21 con patch cords naranjas (el camino completo crea un unico enlace L_ra1-eth2_sw1-eth2):
//       aula:  Aula_RK06 en la repisa del rack del aula (2.a fila)  -> RA1/P02 <-> PP21
//       DC:    DC_PPD21 (PPD/PP21 <-> SW1/P02) y DC_SRV1 (SRV1/P01 <-> SW1/P10) sobre el Carrito
//  5. Carrito de la Fase 1 (con su Cable_1) fuera del pasillo frio: junto al escritorio T1.
// Despues: Pulido > Iluminacion > 1. Preparar y 2. Hornear.
// Informe: Logs/dc_servicios.txt
// =============================================================================
#if UNITY_EDITOR
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class DCServiciosBuilder
{
    const string RootName = "DC_Rediseno";
    const string GroupName = "DC_Servicios";
    const string SharedMat = "Assets/Models/Materials/";
    const string LogPath = "Logs/dc_servicios.txt";
    static readonly Vector3 CarritoPos = new Vector3(-2.6f, 0f, -3.4f);   // y = la que ya tiene

    [MenuItem("REDES-VR/DC/Montar servicios (T2, SRV1, par 21)", false, 120)]
    public static void Menu()
    {
        var log = new StringBuilder();
        if (!Montar(log)) { Escribir(log); EditorUtility.DisplayDialog("Montar servicios", "No se pudo: revisa " + LogPath, "OK"); return; }
        var scene = EditorSceneManager.GetActiveScene();
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        Escribir(log);
        EditorUtility.DisplayDialog("Montar servicios", "Listo. Revisa " + LogPath +
            ".\nDespues: Pulido > Iluminacion > 1. Preparar y 2. Hornear.", "OK");
    }

    /// <summary>Lo llama tambien DCRedisenoBuilder.Montar (despues del Batching Static: nada de esto es estatico).</summary>
    public static bool Montar(StringBuilder log)
    {
        log.AppendLine("Montar servicios  " + System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        var rootGo = GameObject.Find(RootName);
        if (rootGo == null) { log.AppendLine("ERROR: no existe " + RootName + " (ejecuta antes REDES-VR > Montar DC)"); return false; }
        var root = rootGo.transform;
        var old = root.Find(GroupName);
        if (old != null) Object.DestroyImmediate(old.gameObject);
        var g = new GameObject(GroupName).transform;
        g.SetParent(root, false);

        // ---------------------------------------------------------------- 1. LabBridge y tiempos
        var lb = LabBridgeSetup.Ensure();
        log.AppendLine("LabBridge: " + string.Join(", ", lb.devices.Select(d => d.deviceId + "->" + d.node)));
        log.AppendLine("  overrides: " + string.Join(", ", lb.overrides.Select(o => o.deviceId + "/" + o.portName + "->" + o.node + ":" + o.iface + (string.IsNullOrEmpty(o.ip) ? "" : " " + o.ip))));
        log.AppendLine("  timeoutSeconds = " + lb.timeoutSeconds);
        int nd = 0;
        foreach (var ld in Object.FindObjectsByType<LaptopDesktop>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (ld.dhcpTimeout < 15f) { ld.dhcpTimeout = 15f; EditorUtility.SetDirty(ld); }
            nd++;
        }
        log.AppendLine($"LaptopDesktop: {nd} (dhcpTimeout >= 15 s)");

        // ---------------------------------------------------------------- 2. SRV1/CON
        var dc = GameObject.Find("/DataCenter");
        var rackA2 = dc != null ? dc.transform.Find("Racks/Rack_A2") : null;
        var srv = root.Find("Rack_A2_Servidores/SRV1_srv1");
        if (srv != null && rackA2 != null)
        {
            var prev = srv.Find("Port_SRV1_CON");
            if (prev != null) Object.DestroyImmediate(prev.gameObject);
            var s2 = AulaImportSetup.Find(srv, "Socket_P02");
            if (s2 != null)
            {
                AulaBuilder.MakePort("Port_SRV1_CON", srv, s2.position, rackA2.forward, Vector3.up, "SRV1", "CON", null);
                log.AppendLine($"SRV1/CON: en Socket_P02 del Servidor_2U ({s2.position})");
            }
            else log.AppendLine("AVISO: SRV1_srv1 sin Socket_P02: sin puerto de consola");
            var p01 = srv.GetComponentsInChildren<PortSocket>(true).FirstOrDefault(p => p.portName == "P01");
            log.AppendLine("SRV1/P01: " + (p01 != null ? "OK (" + p01.deviceId + ")" : "FALTA"));
        }
        else log.AppendLine("AVISO: no encuentro SRV1_srv1 o Rack_A2");

        // ---------------------------------------------------------------- 3. T2 funcional
        T2(root, g, log);

        // ---------------------------------------------------------------- 4/5. carrito y patch cords
        var boot = AssetDatabase.LoadAssetAtPath<Material>(SharedMat + "Bota_Naranja.mat");
        var cableMat = AssetDatabase.LoadAssetAtPath<Material>(SharedMat + "Cable_UTP.mat");
        if (boot == null || cableMat == null) log.AppendLine("AVISO: faltan Bota_Naranja.mat o Cable_UTP.mat");

        // Aula: RA1/P02 <-> PP21, en la repisa del rack del aula (segunda fila, detras de Aula_RK05)
        var rk5a = GameObject.Find("Aula_RK05_A");
        var rk5b = GameObject.Find("Aula_RK05_B");
        if (rk5a != null && rk5b != null)
        {
            Vector3 back = -rk5a.transform.forward; back.y = 0f; back.Normalize();     // alejandose del rack
            var a = AulaBuilder.MakePlug("Aula_RK06_A", g, rk5a.transform.position + back * 0.09f, rk5a.transform.rotation, "Aula_RK06", "A", boot);
            var b = AulaBuilder.MakePlug("Aula_RK06_B", g, rk5b.transform.position + back * 0.09f, rk5b.transform.rotation, "Aula_RK06", "B", boot);
            Cable("Aula_RK06", g, a, b, cableMat, 1.2f);
            log.AppendLine("Aula_RK06 (RA1/P02 <-> PP21): en la repisa del rack del aula, detras de Aula_RK05");
        }
        else log.AppendLine("AVISO: no encuentro Aula_RK05_A/B (Montar aula): sin Aula_RK06");

        // DC: mover el carrito y poner los patch cords encima
        var cart = FindByName("Carrito");
        if (cart != null)
        {
            var plugs = cart.parent != null
                ? new[] { cart.parent.Find("Conector_A"), cart.parent.Find("Conector_B") }.Where(t => t != null).ToArray()
                : new Transform[0];
            var localP = plugs.Select(p => cart.InverseTransformPoint(p.position)).ToArray();
            var localR = plugs.Select(p => Quaternion.Inverse(cart.rotation) * p.rotation).ToArray();
            Vector3 from = cart.position;
            cart.position = new Vector3(CarritoPos.x, cart.position.y, CarritoPos.z);
            for (int i = 0; i < plugs.Length; i++)
                plugs[i].SetPositionAndRotation(cart.TransformPoint(localP[i]), cart.rotation * localR[i]);
            log.AppendLine($"Carrito: {from} -> {cart.position} (con {plugs.Length} conectores de Cable_1)");

            float topY = cart.position.y + cart.lossyScale.y * 0.5f + 0.03f;
            Vector3 right = cart.right, fwd = cart.forward;            // +x = ancho 0,6 m; +z = fondo 0,3 m
            Quaternion toRack = Quaternion.LookRotation(-fwd, Vector3.up);
            Vector3 c0 = new Vector3(cart.position.x, topY, cart.position.z);
            var pa = AulaBuilder.MakePlug("DC_PPD21_A", g, c0 + fwd * 0.09f - right * 0.18f, toRack, "DC_PPD21", "A", boot);
            var pb = AulaBuilder.MakePlug("DC_PPD21_B", g, c0 + fwd * 0.09f + right * 0.18f, toRack, "DC_PPD21", "B", boot);
            Cable("DC_PPD21", g, pa, pb, cableMat, 2.0f);
            var sa = AulaBuilder.MakePlug("DC_SRV1_A", g, c0 - fwd * 0.09f - right * 0.18f, toRack, "DC_SRV1", "A", boot);
            var sb = AulaBuilder.MakePlug("DC_SRV1_B", g, c0 - fwd * 0.09f + right * 0.18f, toRack, "DC_SRV1", "B", boot);
            Cable("DC_SRV1", g, sa, sb, cableMat, 2.0f);
            log.AppendLine("DC_PPD21 (PPD/PP21 <-> SW1/P02) y DC_SRV1 (SRV1/P01 <-> SW1/P10): sobre el Carrito");

            // ¿Choca el carrito con algo en su nuevo sitio?
            Physics.SyncTransforms();
            var col = cart.GetComponent<Collider>();
            if (col != null)
            {
                var b = col.bounds;
                var hits = Physics.OverlapBox(b.center, b.extents * 0.98f, Quaternion.identity, ~0, QueryTriggerInteraction.Ignore)
                    .Where(h => h != col && h.GetComponentInParent<CableConnector>() == null && !h.name.StartsWith("Piso") && !h.name.StartsWith("Suelo"))
                    .Select(h => h.name).Distinct().ToList();
                log.AppendLine("Carrito en su sitio nuevo: " + (hits.Count == 0 ? "LIBRE" : "CHOCA con " + string.Join(", ", hits)));
            }
        }
        else log.AppendLine("AVISO: no encuentro el Carrito: los patch cords del DC quedan en el escritorio T1");

        // Pasillo frio libre ahora?
        Physics.SyncTransforms();
        foreach (float x in new[] { -0.3f, 0f, 0.3f })
        {
            var hits = Physics.OverlapCapsule(new Vector3(x, 0.25f, -2.4f), new Vector3(x, 1.6f, 2.4f), 0.2f, ~0, QueryTriggerInteraction.Ignore)
                .Where(h => h.attachedRigidbody == null && !h.name.StartsWith("Piso") && !h.name.StartsWith("Suelo"))
                .Select(h => h.name).Distinct().ToList();
            log.AppendLine($"Pasillo frio x = {x:+0.0;-0.0;0.0}: " + (hits.Count == 0 ? "LIBRE" : "choca con " + string.Join(", ", hits)));
        }
        return true;
    }

    // ------------------------------------------------------------------ T2
    static void T2(Transform root, Transform g, StringBuilder log)
    {
        var t2 = root.Find("T2_Operador");
        var term = t2 != null ? t2.Find("Terminal_Consola_T2") : null;
        var t1 = GameObject.Find("Terminal_Consola");
        if (term == null || t1 == null) { log.AppendLine("AVISO T2: falta Terminal_Consola_T2 o Terminal_Consola (T1)"); return; }
        var link1 = t1.GetComponent<ConsoleLink>();
        TerminalPanel p1 = link1 != null && link1.panel != null ? link1.panel : null;
        if (p1 == null) { var go1 = GameObject.Find("TerminalPanel"); p1 = go1 != null ? go1.GetComponent<TerminalPanel>() : null; }
        if (p1 == null) { log.AppendLine("AVISO T2: no encuentro el TerminalPanel de T1"); return; }
        Vector3 d = term.position - t1.transform.position;
        Quaternion dr = term.rotation * Quaternion.Inverse(t1.transform.rotation);

        var provisional = t2.Find("Pantalla_T2");
        if (provisional != null) Object.DestroyImmediate(provisional.gameObject);
        foreach (var tp0 in term.GetComponentsInChildren<TerminalPanel>(true)) Object.DestroyImmediate(tp0.gameObject);

        // Panel: clon del de T1 en la misma pose relativa
        var clone = Object.Instantiate(p1.gameObject);
        clone.name = "TerminalPanel_T2";
        Transform parent = term;
        if (p1.transform.IsChildOf(t1.transform) && p1.transform.parent != t1.transform)
        {
            var same = AulaImportSetup.Find(term, p1.transform.parent.name);
            if (same != null) parent = same;
        }
        clone.transform.SetParent(parent, true);
        clone.transform.SetPositionAndRotation(t1.transform.position + d + dr * (p1.transform.position - t1.transform.position),
                                               dr * p1.transform.rotation);
        SetLossyScale(clone.transform, p1.transform.lossyScale);
        var tp = clone.GetComponent<TerminalPanel>();
        tp.node = "srv1";
        tp.title = "";
        tp.connectOnStart = false;      // se abre al enchufar el cable de consola
        tp.focusOnStart = false;
        tp.focusKeyEnters = false;      // F2 desde lejos sigue llevando a T1
        tp.keyRedirect = null;
        EditorUtility.SetDirty(tp);

        // ConsoleLink + enfoque
        var port = term.GetComponentsInChildren<PortSocket>(true).FirstOrDefault(p => p.portName == "CON");
        if (port == null) { log.AppendLine("AVISO T2: Terminal_Consola_T2 sin puerto CON"); }
        else if (port.deviceId != "TERM2") { port.deviceId = "TERM2"; EditorUtility.SetDirty(port); }
        var link = term.GetComponent<ConsoleLink>() ?? term.gameObject.AddComponent<ConsoleLink>();
        link.panel = tp; link.terminalPort = port;
        EditorUtility.SetDirty(link);
        var focus = term.GetComponent<TerminalFocusStation>() ?? term.gameObject.AddComponent<TerminalFocusStation>();
        focus.panel = tp;
        EditorUtility.SetDirty(focus);
        log.AppendLine($"T2: TerminalPanel_T2 (clon de {p1.name}, padre {parent.name}, {tp.cols}x{tp.rows}), ConsoleLink TERM2/CON, TerminalFocusStation");

        // Teclado fisico + virtual propio
        var kb1 = GameObject.Find("Teclado_Fisico");
        if (kb1 != null)
        {
            var kb2 = Object.Instantiate(kb1);
            kb2.name = "Teclado_Fisico_T2";
            kb2.transform.SetParent(g, true);
            kb2.transform.SetPositionAndRotation(t1.transform.position + d + dr * (kb1.transform.position - t1.transform.position),
                                                 dr * kb1.transform.rotation);
            SetLossyScale(kb2.transform, kb1.transform.lossyScale);
            int k = 0;
            foreach (var vk in kb2.GetComponentsInChildren<VirtualKeyboard>(true))
            {
                vk.panel = tp; vk.gameObject.name = "TecladoVirtual_T2"; EditorUtility.SetDirty(vk); k++;
            }
            log.AppendLine($"T2: Teclado_Fisico_T2 ({k} VirtualKeyboard -> TerminalPanel_T2)");
        }
        else log.AppendLine("AVISO T2: no encuentro Teclado_Fisico (T1): T2 sin teclado virtual (el del PC funciona)");

        // Cable de consola celeste sobre el escritorio de T2
        var desk = t2.Find("Escritorio_Terminal_T2");
        Vector3 basePos = desk != null
            ? new Vector3(desk.position.x - 0.35f, desk.position.y + desk.lossyScale.y * 0.5f + 0.03f, desk.position.z)
            : term.position + new Vector3(-0.35f, 0.03f, 0f);
        var mat = SwitchSetup.Mat("Plug_Consola_Celeste", new Color(0.00f, 0.72f, 0.92f), 0f, 0.5f);
        var holder = new GameObject("CableConsola_T2").transform;
        holder.SetParent(g, false);
        var a = SwitchSetup.CreatePlug("Consola_T2_A", holder, basePos, Quaternion.identity, "Consola_T2", "A", mat);
        var b = SwitchSetup.CreatePlug("Consola_T2_B", holder, basePos + new Vector3(0.06f, 0f, 0f), Quaternion.identity, "Consola_T2", "B", mat);
        var cable = SwitchSetup.CreateCable("Cable_Consola_T2", holder, a, b, mat);
        cable.GetComponent<CableLineRenderer>().cableLength = 4.0f;      // T2 -> Rack A2 (~3 m)
        log.AppendLine($"T2: cable de consola Consola_T2 (4 m) en {basePos}");
    }

    // ------------------------------------------------------------------ utilidades
    static void Cable(string name, Transform parent, Transform a, Transform b, Material m, float length)
    {
        var go = new GameObject("Cable_" + name);
        go.transform.SetParent(parent, false);
        var lr = go.AddComponent<LineRenderer>();
        lr.widthMultiplier = 0.006f;
        lr.sharedMaterial = m;
        lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        lr.receiveShadows = false;
        var cl = go.AddComponent<CableLineRenderer>();
        cl.anchorA = AulaImportSetup.Find(a, "Cable_Salida");
        cl.anchorB = AulaImportSetup.Find(b, "Cable_Salida");
        cl.cableLength = length;
    }

    static void SetLossyScale(Transform t, Vector3 target)
    {
        var p = t.parent != null ? t.parent.lossyScale : Vector3.one;
        t.localScale = new Vector3(target.x / Mathf.Max(1e-6f, p.x), target.y / Mathf.Max(1e-6f, p.y), target.z / Mathf.Max(1e-6f, p.z));
    }

    static Transform FindByName(string n)
    {
        foreach (var t in Object.FindObjectsByType<Transform>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            if (t.name == n) return t;
        return null;
    }

    static void Escribir(StringBuilder log)
    {
        try { Directory.CreateDirectory("Logs"); File.WriteAllText(LogPath, log.ToString()); } catch { }
        Debug.Log("[DC] Montar servicios:\n" + log);
    }
}
#endif
