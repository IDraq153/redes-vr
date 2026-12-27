// =============================================================================
// AulaBuilder.cs  -  REDES-VR (Editor, hito 5.3 - bloque 2)
// Menu: REDES-VR > Montar aula (escena abierta)
//   Pensado para DataCenter.unity. Idempotente: borra y recrea el objeto raíz "Aula_Lab"
//   (no toca el GameObject DataCenter ni lo duplica). Antes respalda la escena
//   (REDES-VR > Aula > 0, sin pisar un respaldo existente).
//
//   1) Pasillo: Pos_Puerta_DC alineado con la cara exterior del hueco de entrada del
//      DataCenter (se lee de Pared_Entrada_Dintel). Aula: su punto de puerta (4,65; -2,5; 0)
//      de Blender alineado con Pos_Puerta_Aula. Todo con los empties + la conversión de ejes
//      deducida de Aula.fbx (AulaImportSetup.DeduceAxisMap), no con números a mano.
//      NOTA: en Unity el forward de los empties apunta HACIA DENTRO (no "+Y Blender = forward"),
//      así que se usa la dirección documentada de cada empty, no su rotación.
//   2) Mesa (0; -0,8; 0) del aula, Cables_Aula en el origen, 10 laptops en Posicion_PC01..10,
//      10 sillas, 10 ratones. Rack: Patch_Panel, Organizador_1U, Switch_1U = SW2 y, debajo,
//      Router_1U = RA1 (hito 6.4, AulaRouterBuilder: RA1/P01..P04 + CON).
//      Puerta del rack con RackDoor (se abre con grip / clic).
//   3) Puertos: SphereCollider trigger r=0,03 + SmartSocketInteractor + PortSocket + hijo Attach
//      (+Z hacia dentro). TOMA/PCnn, PP/PPnn, PCn/P01 (LED_P01), SW2/P01..P24.
//      Socket_TomaPCnn sale mal convertido del FBX: se corrige y se valida con la malla de la toma.
//      Un PassiveLink por puesto (TOMA/PCnn = PP/PPnn). LabBridgeSetup.Ensure().
//   4) Cables con Conector_RJ45.fbx: 4 laptop<->toma (PC01..04, bota azul) y 5 en el rack
//      (bota naranja, sobre una repisa al costado del rack): 4 PP<->SW2 y 1 para la troncal
//      SW2/P24 <-> RA1/P01 (hito 6.4, router-on-a-stick). CableLineRenderer.
//   5b) (5.4) LaptopStation + pool de 2 terminales 80x24 + teclado virtual compartido (AulaTerminalBuilder).
//   5) Batching Static en lo que no se mueve, luces sin sombras, umbrales en las puertas.
//   6) Prueba de paso (cápsula r=0,2 m) DataCenter -> pasillo -> aula -> frente del rack, e
//      informe en REDES-VR/Logs/aula_montaje.txt (posiciones, triángulos, materiales).
//
// Menu: REDES-VR > Aula > 4. Medir rendimiento (en Play)
//   Con el Play activo y la vista Game visible: guarda batches, SetPass, tris, etc. en
//   Logs/aula_rendimiento.txt (añade una línea por medición).
// =============================================================================
#if UNITY_EDITOR
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

public static class AulaBuilder
{
    const string RootName = "Aula_Lab";
    const string M = "Assets/Models/";
    const string SharedMat = "Assets/Models/Materials/";
    const int LaptopCords = 4;      // PC01..PC04
    const int RackCords = 5;        // PP01..04 <-> SW2 P01..04 + troncal SW2 P24 <-> RA1 P01 (el usuario elige el puerto)

    static AulaImportSetup.AxisMap map;
    static Material ledOn, ledOff;
    static readonly StringBuilder log = new StringBuilder();

    // Dirección (ejes de Blender) -> Unity, en el espacio local de la raíz del FBX.
    internal static Vector3 B(float x, float y, float z) => map.Apply(new Vector3(x, y, z));   // internal: AulaConsoleBuilder (6.3)

    [MenuItem("REDES-VR/Montar aula (escena abierta)", false, 100)]
    public static void Build()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) { Debug.LogError("[Aula] Sal del Play primero."); return; }
        var scene = EditorSceneManager.GetActiveScene();
        if (!scene.path.EndsWith("DataCenter.unity") &&
            !EditorUtility.DisplayDialog("REDES-VR", "La escena abierta no es DataCenter.unity (" + scene.path + ").\n¿Montar el aula aquí igualmente?", "Sí", "Cancelar"))
            return;
        if (scene.path.EndsWith("DataCenter.unity")) AulaImportSetup.Backup();

        log.Clear();
        log.AppendLine("REDES-VR - Montaje del aula - " + System.DateTime.Now + " - escena " + scene.path);

        // ---------------------------------------------------------------- raíz
        var old = GameObject.Find(RootName);
        if (old != null) { Undo.DestroyObjectImmediate(old); log.AppendLine("Aula_Lab anterior borrado (se recrea)."); }
        var root = new GameObject(RootName).transform;
        Undo.RegisterCreatedObjectUndo(root.gameObject, "Montar aula");

        ledOn = SwitchSetup.Emissive("LED_On", new Color(0.1f, 1f, 0.2f), 3f);
        ledOff = SwitchSetup.Mat("LED_Off", new Color(0.05f, 0.06f, 0.05f), 0f, 0.2f);

        // ------------------------------------------------------- 1) alineación
        var aula = Spawn("Aula", root);
        var pasillo = Spawn("Pasillo", root);
        if (aula == null || pasillo == null) { Debug.LogError("[Aula] Faltan Aula.fbx o Pasillo.fbx"); return; }
        map = AulaImportSetup.DeduceAxisMap(aula);
        log.AppendLine("Conversión de ejes: " + map);
        if (map.axis == null || map.residual > 0.02f) { Debug.LogError("[Aula] No pude deducir la conversión de ejes (" + map + ")."); return; }

        // Hueco de entrada del DataCenter: centro de la cara exterior, a ras del piso.
        Vector3 dcDoor = new Vector3(0f, 0f, -5.2f);
        var dintel = GameObject.Find("Pared_Entrada_Dintel");
        if (dintel != null && dintel.GetComponent<Renderer>() != null)
        {
            var bd = dintel.GetComponent<Renderer>().bounds;
            dcDoor = new Vector3(bd.center.x, 0f, bd.min.z);
        }
        else log.AppendLine("AVISO: no encontré Pared_Entrada_Dintel; uso (0; 0; -5,2).");
        Vector3 intoDC = new Vector3(0f, 0f, -Mathf.Sign(dcDoor.z));

        var posDC = Find(pasillo, "Pos_Puerta_DC");
        var posAulaP = Find(pasillo, "Pos_Puerta_Aula");
        PlaceByAnchor(pasillo, pasillo.InverseTransformPoint(posDC.position), B(0, -1, 0), dcDoor, intoDC);
        Vector3 aulaDoorW = posAulaP.position;
        Vector3 intoAula = pasillo.TransformDirection(B(0, 1, 0));

        Vector3 aulaDoorLocal = B(4.65f, -2.5f, 0f);
        PlaceByAnchor(aula, aulaDoorLocal, B(-1, 0, 0), aulaDoorW, intoAula);

        var puertaDC = Find(aula, "Puerta_DataCenter");
        if (puertaDC != null && puertaDC.GetComponent<Renderer>() != null)
        {
            Vector3 c = aula.InverseTransformPoint(puertaDC.GetComponent<Renderer>().bounds.center);
            float off = Vector2.Distance(new Vector2(c.z, 0), new Vector2(aulaDoorLocal.z, 0));
            log.AppendLine($"Control: centro de Puerta_DataCenter vs punto de alineación (a lo largo de la pared): {off * 1000f:0} mm");
        }
        log.AppendLine($"Pasillo: pos {V(pasillo.position)} rotY {pasillo.eulerAngles.y:0.#}   Aula: pos {V(aula.position)} rotY {aula.eulerAngles.y:0.#}");
        log.AppendLine($"Puerta DataCenter (cara exterior) {V(dcDoor)}; puerta aula {V(aulaDoorW)}");

        // Contenido del aula: mismo sistema de coordenadas que Aula.fbx
        var content = new GameObject("Aula_Contenido").transform;
        content.SetParent(root, false);
        content.SetPositionAndRotation(aula.position, aula.rotation);

        // ------------------------------------------------- 2) mesa y puestos
        var mesa = Spawn("Mesa_Aula", content);
        mesa.localPosition = B(0f, -0.8f, 0f);
        mesa.localRotation = Quaternion.identity;
        var cables = Spawn("Cables_Aula", content);
        cables.localPosition = Vector3.zero; cables.localRotation = Quaternion.identity;
        log.AppendLine($"Mesa_Aula: pos mundo {V(mesa.position)}");

        var puestos = new GameObject("Puestos").transform; puestos.SetParent(content, false);
        var laptopPorts = new PortSocket[11];
        var tomaPorts = new PortSocket[11];
        var userDirs = new Vector3[11];
        var laptops = new Transform[11];
        for (int n = 1; n <= 10; n++)
        {
            string nn = n.ToString("00");
            var posPc = Find(mesa, "Posicion_PC" + nn);
            if (posPc == null) { log.AppendLine("FALTA Posicion_PC" + nn); continue; }
            Vector3 pl = mesa.InverseTransformPoint(posPc.position);
            Vector3 userDir = mesa.TransformDirection(new Vector3(0, 0, Mathf.Sign(pl.z)));   // hacia el borde de la mesa (usuario)
            userDirs[n] = userDir;
            Vector3 facing = -userDir;
            Vector3 right = Vector3.Cross(Vector3.up, facing);

            var lap = Spawn("Laptop", puestos); lap.name = "Laptop_PC" + nn;
            laptops[n] = lap;
            PlaceByAnchor(lap, Vector3.zero, B(0, -1, 0), posPc.position, userDir);

            var silla = Spawn("Silla_Aula", puestos); silla.name = "Silla_PC" + nn;
            Vector3 sp = posPc.position + userDir * 0.60f; sp.y = mesa.position.y;
            PlaceByAnchor(silla, Vector3.zero, B(0, 1, 0), sp, userDir);   // respaldo hacia fuera de la mesa

            var raton = Spawn("Raton", puestos); raton.name = "Raton_PC" + nn;
            PlaceByAnchor(raton, Vector3.zero, B(0, -1, 0), posPc.position + right * 0.27f + userDir * 0.03f, userDir);

            // Puerto de la laptop (Socket_P01, lateral izquierdo, sale por -X Blender)
            var sock = Find(lap, "Socket_P01");
            var led = Find(lap, "LED_P01");
            laptopPorts[n] = MakePort("Port_PC" + n + "_P01", lap, sock.position, lap.TransformDirection(B(-1, 0, 0)), Vector3.down,
                                      "PC" + n, "P01", led != null ? led.GetComponent<Renderer>() : null);

            // Toma de la mesa (el empty sale mal convertido: se corrige y se valida con la malla)
            var toma = Find(mesa, "Toma_PC" + nn);
            var stEmpty = Find(mesa, "Socket_TomaPC" + nn);
            Vector3 tp = TomaPoint(mesa, toma, stEmpty, nn);
            tomaPorts[n] = MakePort("Port_TOMA_PC" + nn, mesa, tp, mesa.up, userDir, "TOMA", "PC" + nn, null);
        }

        // -------------------------------------------------------------- 3) rack
        var rack = Find(aula, "Gabinete_Rack");
        Vector3 rackFront = content.TransformDirection(B(-1, 0, 0));
        var rackGroup = new GameObject("Rack_Aula").transform; rackGroup.SetParent(content, false);

        var pp = Spawn("Patch_Panel", rackGroup);
        PlaceByAnchor(pp, Vector3.zero, B(0, -1, 0), Find(aula, "Pos_PatchPanel").position, rackFront);
        var org = Spawn("Organizador_1U", rackGroup);
        PlaceByAnchor(org, Vector3.zero, B(0, -1, 0), Find(aula, "Pos_Organizador_Aula").position, rackFront);

        var sw = SwitchSetup.Instantiate(rackGroup);
        sw.name = "Switch_SW2";
        SwitchSetup.OrientAndPlace(sw, rackFront, Find(aula, "Pos_Switch_Aula").position);
        SwitchSetup.SetupPorts(sw, "SW2");
        SwitchSetup.AddBodyCollider(sw, rackGroup, rackFront);
        // 3b) router RA1 justo debajo de SW2 (hito 6.4)
        AulaRouterBuilder.Setup(rackGroup, sw, rackFront, Find(aula, "Pos_Switch_Aula").position, log);
        log.AppendLine($"Rack: patch panel {V(pp.position)}, organizador {V(org.position)}, SW2 frente {V(Find(aula, "Pos_Switch_Aula").position)}; frente del rack hacia {V(rackFront)}");

        var ppPorts = new PortSocket[25];
        for (int k = 1; k <= 24; k++)
        {
            string kk = k.ToString("00");
            var t = Find(pp, "Puerto_PP" + kk);
            if (t == null) { log.AppendLine("FALTA Puerto_PP" + kk); continue; }
            ppPorts[k] = MakePort("Port_PP_PP" + kk, pp, t.position, rackFront, Vector3.down, "PP", "PP" + kk, null);
        }

        // Colisión del cuerpo del rack (solo la parte trasera: deja libre el frente de los equipos)
        RackBodyCollider(rack, content);
        // Puerta del rack
        SetupRackDoor(Find(aula, "Gabinete_Rack_Puerta"), content.TransformDirection(B(-1, 0, 0)));

        // Repisa al costado del rack para los patch cords del rack (lado opuesto a la bisagra)
        var metal = AssetDatabase.LoadAssetAtPath<Material>(SharedMat + "Metal_Negro.mat");
        var repisa = SwitchSetup.Box("Repisa_Cables", rackGroup, Vector3.zero, new Vector3(0.5f, 0.02f, 0.28f), metal, true);
        repisa.transform.localPosition = B(3.75f, 2.45f, 1.0f);   // Blender (x 3,75; y 2,45; z 1,0) = costado -Y del rack
        repisa.transform.localRotation = Quaternion.identity;

        // ------------------------------------------------ 4) cableado virtual
        var pares = new GameObject("Cableado_Virtual").transform; pares.SetParent(content, false);
        for (int n = 1; n <= 10; n++)
        {
            if (tomaPorts[n] == null || ppPorts[n] == null) continue;
            var go = new GameObject("Par_PC" + n.ToString("00"));
            go.SetActive(false);
            go.transform.SetParent(pares, false);
            var pl = go.AddComponent<PassiveLink>();
            pl.portA = tomaPorts[n];
            pl.portB = ppPorts[n];
            go.SetActive(true);
        }
        LabBridgeSetup.Ensure();

        // ---------------------------------------------------------- 5) cables
        var bAzul = AssetDatabase.LoadAssetAtPath<Material>(SharedMat + "Bota_Azul.mat");
        var bNaranja = AssetDatabase.LoadAssetAtPath<Material>(SharedMat + "Bota_Naranja.mat");
        var cableMat = AssetDatabase.LoadAssetAtPath<Material>(SharedMat + "Cable_UTP.mat");
        var cablesG = new GameObject("Patch_Cords").transform; cablesG.SetParent(content, false);
        float top = mesa.position.y + 0.75f + 0.0075f;
        for (int n = 1; n <= LaptopCords; n++)
        {
            if (laptopPorts[n] == null || tomaPorts[n] == null) continue;
            string id = "Aula_PC" + n.ToString("00");
            Vector3 o = laptopPorts[n].transform.forward;   // sale del puerto de la laptop
            Vector3 a = laptopPorts[n].transform.position + o * 0.07f; a.y = top;
            Vector3 b = tomaPorts[n].transform.position + userDirs[n] * 0.07f + o * 0.05f; b.y = top;
            var pa = MakePlug(id + "_A", cablesG, a, Quaternion.LookRotation(-Flat(o), Vector3.up), id, "A", bAzul);
            var pb = MakePlug(id + "_B", cablesG, b, Quaternion.LookRotation(-Flat(userDirs[n]), Vector3.up), id, "B", bAzul);
            MakeCable(id, cablesG, pa, pb, cableMat, Vector3.Distance(a, b) + 0.35f);
        }
        for (int n = 1; n <= RackCords; n++)
        {
            string id = "Aula_RK" + n.ToString("00");
            // sobre la repisa, apuntando hacia el rack
            Vector3 la = B(3.95f - (n - 1) * 0.10f, 2.45f, 1.0f + 0.0175f);
            // RK05_B 2 cm hacia dentro (z mundial -12,33): en 3,50 quedaba en el filo de la repisa
            Vector3 lb = B(n == 5 ? 3.52f : 3.90f - (n - 1) * 0.10f, 2.45f, 1.0f + 0.0175f);
            Vector3 toRack = content.TransformDirection(B(0, -1, 0));   // la repisa está en +Y Blender del rack
            var pa = MakePlug(id + "_A", cablesG, content.TransformPoint(la), Quaternion.LookRotation(toRack, Vector3.up), id, "A", bNaranja);
            var pb = MakePlug(id + "_B", cablesG, content.TransformPoint(lb), Quaternion.LookRotation(toRack, Vector3.up), id, "B", bNaranja);
            MakeCable(id, cablesG, pa, pb, cableMat, 1.2f);
        }

        // ---------------------------- 5b) terminal en cada laptop (hito 5.4)
        AulaTerminalBuilder.Setup(root, mesa, laptops, userDirs, tomaPorts, laptopPorts, log);

        // ------------------------------------------- 6) umbrales, luces, static
        var alu = AssetDatabase.LoadAssetAtPath<Material>(SharedMat + "Aluminio.mat");
        Threshold("Umbral_DC", root, dcDoor, intoDC, 1.0f, alu);
        Threshold("Umbral_Aula", root, aulaDoorW, intoAula, 0.9f, alu);
        Lights(root, content, pasillo);

        int st = 0;
        foreach (var r in root.GetComponentsInChildren<MeshRenderer>(true))
        {
            var t = r.transform;
            if (t.name.StartsWith("LED_") || t.GetComponentInParent<CableConnector>() != null ||
                t.GetComponentInParent<RackDoor>() != null ||
                t.GetComponentInParent<LaptopTerminalManager>(true) != null) continue;   // el teclado del aula se mueve
            GameObjectUtility.SetStaticEditorFlags(t.gameObject, StaticEditorFlags.BatchingStatic);
            st++;
        }
        log.AppendLine($"Batching Static: {st} objetos (excluidos LEDs, conectores, puerta del rack y teclado del aula).");

        // ------------- 6b) proyector con YouTube (pulido). Despues del Batching Static: no queda estatico.
        if (!AulaProyectorBuilder.Setup(root, log)) log.AppendLine("AVISO: no se pudo montar el proyector (ver lineas anteriores).");
        // ------------- 6c) rediseno DC: si existe DC_Rediseno, re-enlaza el riser PP/PP21..24 == PPD/PP21..24
        DCRedisenoBuilder.RelinkRiser(log);

        // ------------- 6d) switch capa 3 MLS1 (raiz propia Aula_MLS, bajo RA1)
        AulaMlsBuilder.Montar(log);

        // ------------- 6e) consola en las 10 laptops + 2 cables (despues del rack completo; no queda estatico)
        AulaConsoleBuilder.Montar(log);

        // ------------------------------------------------- 7) prueba de paso
        WalkCheck(dcDoor, intoDC, aulaDoorW, intoAula, content);
        Stats(root);

        EditorSceneManager.MarkSceneDirty(scene);
        if (!string.IsNullOrEmpty(scene.path)) EditorSceneManager.SaveScene(scene);
        AssetDatabase.SaveAssets();

        string file = Path.GetFullPath(Path.Combine(Application.dataPath, "../Logs/aula_montaje.txt"));
        File.WriteAllText(file, log.ToString());
        Debug.Log("[Aula] Montaje listo. Informe: " + file + "\n" + log);
    }

    // ======================================================================
    static Transform Spawn(string fbx, Transform parent)
    {
        var asset = AssetDatabase.LoadAssetAtPath<GameObject>(M + fbx + ".fbx");
        if (asset == null) { log.AppendLine("FALTA " + fbx + ".fbx"); return null; }
        var go = (GameObject)PrefabUtility.InstantiatePrefab(asset, parent);
        go.name = fbx;
        return go.transform;
    }

    internal static Transform Find(Transform root, string name) => AulaImportSetup.Find(root, name);

    static Vector3 Flat(Vector3 v) { v.y = 0f; return v.sqrMagnitude < 1e-8f ? Vector3.forward : v.normalized; }

    /// <summary>Gira obj en Y para que su dirección local dirLocal apunte a targetDir y mueve su punto anchorLocal a targetPos.</summary>
    static void PlaceByAnchor(Transform obj, Vector3 anchorLocal, Vector3 dirLocal, Vector3 targetPos, Vector3 targetDir)
    {
        float yaw = Vector3.SignedAngle(Flat(dirLocal), Flat(targetDir), Vector3.up);
        obj.rotation = Quaternion.Euler(0f, yaw, 0f);
        obj.position = targetPos - obj.rotation * anchorLocal;
    }

    // Punto de la toma: el empty, o su versión corregida (-90° en X), validado con la malla Toma_PCnn.
    static Vector3 TomaPoint(Transform mesa, Transform toma, Transform sock, string nn)
    {
        var r = toma != null ? toma.GetComponent<Renderer>() : null;
        if (r == null) { log.AppendLine("FALTA malla Toma_PC" + nn); return sock != null ? sock.position : mesa.position; }
        Vector3 c = mesa.InverseTransformPoint(r.bounds.center);
        float topY = mesa.InverseTransformPoint(r.bounds.max).y;
        if (sock != null)
        {
            Vector3 raw = mesa.InverseTransformPoint(sock.position);
            Vector3 fix = new Vector3(raw.x, raw.z, -raw.y);
            foreach (var cand in new[] { raw, fix })
                if (Mathf.Abs(cand.y - topY) < 0.02f && new Vector2(cand.x - c.x, cand.z - c.z).magnitude < 0.05f)
                {
                    if (cand == fix && nn == "01") log.AppendLine("Socket_TomaPCnn: se usó la posición corregida (el FBX los trae girados -90° en X).");
                    return mesa.TransformPoint(cand);
                }
        }
        log.AppendLine("AVISO Toma_PC" + nn + ": uso el centro superior de la malla.");
        return mesa.TransformPoint(new Vector3(c.x, topY, c.z));
    }

    /// <summary>Puerto lógico según la convención 5.2. El objeto mira hacia fuera; Attach (+Z) hacia dentro.</summary>
    internal static PortSocket MakePort(string name, Transform parent, Vector3 pos, Vector3 outward, Vector3 tabUp,
                               string deviceId, string portName, Renderer led)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, true);
        go.transform.SetPositionAndRotation(pos, Quaternion.LookRotation(outward, Mathf.Abs(Vector3.Dot(outward, Vector3.up)) > 0.9f ? tabUp : Vector3.up));

        var col = go.AddComponent<SphereCollider>();
        col.isTrigger = true;
        col.radius = SwitchSetup.SocketRadius;

        var attach = new GameObject("Attach").transform;
        attach.SetParent(go.transform, false);
        attach.SetPositionAndRotation(pos, Quaternion.LookRotation(-outward, tabUp));

        var socket = SwitchSetup.EnsureSmartSocket(go);
        socket.attachTransform = attach;
        socket.showInteractableHoverMeshes = false;

        var ps = go.AddComponent<PortSocket>();
        ps.deviceId = deviceId;
        ps.portName = portName;
        ps.led = led;
        ps.ledOn = ledOn;
        ps.ledOff = ledOff;
        if (led != null) led.sharedMaterial = ledOff;
        return ps;
    }

    // Conector con el modelo Conector_RJ45.fbx: raíz = Attach_Punta, +Z = punta (entra al puerto), +Y = pestaña.
    internal static Transform MakePlug(string name, Transform parent, Vector3 pos, Quaternion rot, string cableId, string end, Material boot)
    {
        var plug = Spawn("Conector_RJ45", parent);
        plug.name = name;
        plug.SetPositionAndRotation(pos, rot);

        var bota = Find(plug, "Bota");
        if (bota != null && boot != null) bota.GetComponent<Renderer>().sharedMaterial = boot;

        var rb = plug.gameObject.AddComponent<Rigidbody>();
        rb.mass = 0.05f;
        rb.interpolation = RigidbodyInterpolation.Interpolate;
        rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;

        // Caja algo mayor que el modelo para que sea fácil de agarrar (como el conector anterior).
        var box = plug.gameObject.AddComponent<BoxCollider>();
        box.center = new Vector3(0f, 0.001f, -0.024f);
        box.size = new Vector3(0.018f, 0.016f, 0.048f);

        var grab = plug.gameObject.AddComponent<XRGrabInteractable>();
        grab.attachTransform = Find(plug, "Attach_Punta");
        grab.useDynamicAttach = false;
        grab.movementType = XRBaseInteractable.MovementType.VelocityTracking;
        grab.throwOnDetach = false;

        var cc = plug.gameObject.AddComponent<CableConnector>();
        cc.cableId = cableId;
        cc.endpoint = end;
        return plug;
    }

    static void MakeCable(string name, Transform parent, Transform a, Transform b, Material m, float length)
    {
        var go = new GameObject("Cable_" + name);
        go.transform.SetParent(parent, false);
        var lr = go.AddComponent<LineRenderer>();
        lr.widthMultiplier = 0.006f;
        lr.sharedMaterial = m;
        lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        lr.receiveShadows = false;
        var cl = go.AddComponent<CableLineRenderer>();
        cl.anchorA = Find(a, "Cable_Salida");
        cl.anchorB = Find(b, "Cable_Salida");
        cl.cableLength = length;
    }

    static void RackBodyCollider(Transform rack, Transform content)
    {
        if (rack == null) return;
        var r = rack.GetComponent<Renderer>();
        if (r == null) return;
        // En coordenadas del aula: el frente del rack mira a +X local; dejamos 0,34 m libres detrás del frente.
        Bounds b = new Bounds(content.InverseTransformPoint(r.bounds.center), Vector3.zero);
        foreach (var p in Corners(r.bounds)) b.Encapsulate(content.InverseTransformPoint(p));
        float front = b.max.x - 0.34f;
        var go = new GameObject("Rack_Colision");
        go.transform.SetParent(rack, false);
        go.transform.SetPositionAndRotation(content.position, content.rotation);
        var bc = go.AddComponent<BoxCollider>();
        bc.center = new Vector3((b.min.x + front) / 2f, b.center.y, b.center.z);
        bc.size = new Vector3(front - b.min.x, b.size.y, b.size.z);
    }

    static IEnumerable<Vector3> Corners(Bounds b)
    {
        for (int i = 0; i < 8; i++)
            yield return new Vector3((i & 1) == 0 ? b.min.x : b.max.x, (i & 2) == 0 ? b.min.y : b.max.y, (i & 4) == 0 ? b.min.z : b.max.z);
    }

    static void SetupRackDoor(Transform door, Vector3 outward)
    {
        if (door == null) { log.AppendLine("FALTA Gabinete_Rack_Puerta"); return; }
        var r = door.GetComponent<Renderer>();
        if (door.GetComponent<BoxCollider>() == null) door.gameObject.AddComponent<BoxCollider>();   // se ajusta a la malla
        if (door.GetComponent<XRSimpleInteractable>() == null) door.gameObject.AddComponent<XRSimpleInteractable>();
        var rd = door.GetComponent<RackDoor>();
        if (rd == null) rd = door.gameObject.AddComponent<RackDoor>();
        // Signo del giro: que la hoja abierta quede hacia fuera del rack.
        float sign = -1f;
        if (r != null)
        {
            Vector3 v = Flat(r.bounds.center - door.position);
            Vector3 vNeg = Quaternion.AngleAxis(-100f, door.up) * v;
            sign = Vector3.Dot(vNeg, outward) > 0f ? -1f : 1f;
        }
        rd.openAngle = 100f * sign;
        log.AppendLine($"Puerta del rack: pivote {V(door.position)}, abre {rd.openAngle:0}° (grip / clic sobre la puerta).");
    }

    static void Threshold(string name, Transform parent, Vector3 doorPoint, Vector3 dir, float width, Material m)
    {
        var go = SwitchSetup.Box(name, parent, Vector3.zero, new Vector3(width, 0.02f, 0.40f), m, true);
        go.transform.SetPositionAndRotation(doorPoint + Vector3.down * 0.0085f, Quaternion.LookRotation(Flat(dir), Vector3.up));
    }

    static void Lights(Transform root, Transform content, Transform pasillo)
    {
        float intensity = 1.2f, range = 6f;
        Color color = new Color(1f, 0.97f, 0.92f);
        foreach (var l in Object.FindObjectsByType<Light>(FindObjectsInactive.Exclude))
            if (l.type == LightType.Point && !l.transform.IsChildOf(root)) { intensity = l.intensity; range = Mathf.Max(range, l.range); color = l.color; break; }

        void Add(string n, Vector3 p, float rg)
        {
            var go = new GameObject(n);
            go.transform.SetParent(root, false);
            go.transform.position = p;
            var l = go.AddComponent<Light>();
            l.type = LightType.Point; l.range = rg; l.intensity = intensity; l.color = color;
            l.shadows = LightShadows.None;
        }
        Add("Luz_Aula_1", content.TransformPoint(B(-2f, -0.8f, 2.7f)), range);
        Add("Luz_Aula_2", content.TransformPoint(B(2f, -0.8f, 2.7f)), range);
        Add("Luz_Pasillo", pasillo.position + Vector3.up * 2.5f, 5f);
    }

    static void WalkCheck(Vector3 dcDoor, Vector3 intoDC, Vector3 aulaDoor, Vector3 intoAula, Transform content)
    {
        Physics.SyncTransforms();
        var pts = new List<Vector3> { dcDoor + intoDC * 0.6f };
        int steps = Mathf.CeilToInt(Vector3.Distance(dcDoor, aulaDoor) / 0.25f);
        for (int i = 0; i <= steps; i++) pts.Add(Vector3.Lerp(dcDoor, aulaDoor, i / (float)steps));
        // dentro del aula: junto a la pared de la puerta hasta el frente del rack (coordenadas Blender del aula)
        var way = new[] { B(3.85f, -2.5f, 0), B(3.85f, 0f, 0), B(3.85f, 1.0f, 0), B(2.9f, 2.0f, 0) };
        Vector3 prev = aulaDoor;
        foreach (var w in way)
        {
            Vector3 wp = content.TransformPoint(w);
            int s = Mathf.CeilToInt(Vector3.Distance(prev, wp) / 0.25f);
            for (int i = 1; i <= s; i++) pts.Add(Vector3.Lerp(prev, wp, i / (float)s));
            prev = wp;
        }
        var hits = new HashSet<string>();
        foreach (var p in pts)
            foreach (var c in Physics.OverlapCapsule(p + Vector3.up * 0.3f, p + Vector3.up * 1.6f, 0.2f, ~0, QueryTriggerInteraction.Ignore))
                hits.Add($"{c.name} (cerca de {V(p)})");
        log.AppendLine($"Prueba de paso (cápsula r=0,2 m, {pts.Count} puntos DataCenter -> pasillo -> aula -> frente del rack): " +
                       (hits.Count == 0 ? "LIBRE, sin choques." : "CHOCA con: " + string.Join("; ", hits.Take(12))));
    }

    static void Stats(Transform root)
    {
        long tris = 0; int rends = 0;
        var mats = new HashSet<Material>();
        foreach (var r in root.GetComponentsInChildren<MeshRenderer>(true))
        {
            var mf = r.GetComponent<MeshFilter>();
            if (mf == null || mf.sharedMesh == null) continue;
            rends++;
            for (int s = 0; s < mf.sharedMesh.subMeshCount; s++) tris += mf.sharedMesh.GetIndexCount(s) / 3;
            foreach (var m in r.sharedMaterials) if (m != null) mats.Add(m);
        }
        log.AppendLine($"Aula_Lab: {rends} MeshRenderers, {tris:N0} triángulos, {mats.Count} materiales distintos: " +
                       string.Join(", ", mats.Select(m => m.name).OrderBy(n => n)));
    }

    static string V(Vector3 v) => $"({v.x:0.000}; {v.y:0.000}; {v.z:0.000})";

    // ======================================================== RENDIMIENTO
    [MenuItem("REDES-VR/Aula/4. Medir rendimiento (en Play)", false, 204)]
    public static void Measure()
    {
        if (!EditorApplication.isPlaying) { Debug.LogError("[Aula] Dale Play, coloca la vista y vuelve a usar este menú."); return; }
        var cam = Camera.main;
        string where = cam != null ? V(cam.transform.position) + $" mirando {V(cam.transform.forward)}" : "(sin Camera.main)";
        string line = $"{System.DateTime.Now:HH:mm:ss}  cámara {where}  draw calls {UnityStats.drawCalls}  SetPass {UnityStats.setPassCalls}  " +
                      $"tris {UnityStats.triangles:N0}  verts {UnityStats.vertices:N0}  " +
                      $"frame aprox {Time.smoothDeltaTime * 1000f:0.0} ms ({1f / Mathf.Max(Time.smoothDeltaTime, 1e-4f):0} FPS en el Editor)";
        string file = Path.GetFullPath(Path.Combine(Application.dataPath, "../Logs/aula_rendimiento.txt"));
        File.AppendAllText(file, line + System.Environment.NewLine);
        Debug.Log("[Aula] " + line);
    }
}
#endif
