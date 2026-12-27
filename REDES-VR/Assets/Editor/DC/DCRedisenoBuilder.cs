// =============================================================================
// DCRedisenoBuilder.cs  -  REDES-VR (rediseno funcional del Data Center, paso 2)
// Menus (DataCenter.unity abierta, sin Play):
//   REDES-VR > Montar DC      idempotente: destruye y recrea SOLO la raiz "DC_Rediseno"
//   REDES-VR > Desmontar DC   vuelve al DC anterior (borra DC_Rediseno y reactiva lo desactivado)
// Respaldo previo (una vez): Assets/Scenes/Respaldo/DataCenter_pre-DC.unity
//
// NO mueve SW1 ni R1 (Rack_A1 U24/U26: mismos deviceId y puertos). Las filas de racks quedan donde estaban
// (A x=-1,1 frente +X; B x=+1,1 frente -X; z=-2,1..+2,1, paso 0,6) -> pasillo frio de 1,2 m.
//   A1 Nucleo  (rack abierto existente): PPD (Patch_Panel, deviceId "PPD", AULA-01..24) U29, organizadores U28/U25,
//              R1 U26 y SW1 U24 (sin tocar), paneles ciegos en el resto.
//   A2 Servid. (rack abierto existente): srv1 Servidor_2U U20-21 (PLANEADO, puerto SRV1/P01, LEDs apagados),
//              SRV2 Servidor_1U U18 (reservado, apagado), paneles ciegos.
//   A3 Lab     (rack abierto existente): R2 Router_1U U24 (activo, lo completa R2Builder), paneles ciegos.
//   A4..A8, B1..B8: el rack viejo se DESACTIVA (no se borra) y se pone Rack_Cerrado con etiqueta "RACK xn".
//   En A1..A3 se desactiva el relleno falso (Equipo_*, Switch_1U_*, LED); el marco y los rieles se quedan.
//   Riser aula<->DC: 4 PassiveLink PP/PP21..24 == PPD/PP21..24 (los PP viven en Aula_Lab: "Montar aula" llama a
//   RelinkRiser al final para volver a enlazarlos).
//   T2 (x=+1,5; z=-3,4): escritorio + Terminal_Consola + puerto TERM2/CON; el paso 3 (DCServiciosBuilder,
//   llamado al final) la hace funcional, anade SRV1/CON, los patch cords del par 21 y mueve el Carrito.
//   Pantalla_Monitoreo en la pared de entrada (1,5; 1,8; -5) con texto provisional (cliente en el paso 4).
// Validacion: prueba de paso (capsula r 0,2) y recuento de renderers/triangulos. Informe: Logs/dc_montaje.txt
// Despues: REDES-VR > Pulido > Iluminacion > 1. Preparar y 2. Hornear.
// =============================================================================
#if UNITY_EDITOR
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.UI;

public static class DCRedisenoBuilder
{
    public const string RootName = "DC_Rediseno";
    const string BackupScene = "Assets/Scenes/Respaldo/DataCenter_pre-DC.unity";
    const string M = "Assets/Models/";
    const string SharedMat = "Assets/Models/Materials/";
    const string GenDir = "Assets/Models/Generados";
    const float U = 0.04445f, FrontZ = 0.426f;
    const int UMin = 2, UMax = 39;                       // huecos utiles del rack (como el relleno original)
    static readonly Vector3 T2Desk = new Vector3(1.5f, 0.375f, -3.4f);
    static readonly Vector3 DeskScale = new Vector3(0.9f, 0.75f, 0.9f);
    static readonly Vector3 MonitorPos = new Vector3(1.5f, 1.8f, -5.0f);

    static StringBuilder log;
    static Material ledOn, ledOff;

    // ==================================================================== menus
    [MenuItem("REDES-VR/Montar DC", false, 101)]
    public static void Montar()
    {
        if (!Comprobar(out var scene)) return;
        log = new StringBuilder();
        log.AppendLine("Montar DC  " + System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + scene.path);

        // Respaldo (una sola vez, del archivo en disco)
        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(BackupScene) == null)
        {
            EditorSceneManager.SaveScene(scene);
            AssetDatabase.CopyAsset(scene.path, BackupScene);
            log.AppendLine("Respaldo: " + BackupScene);
        }
        else log.AppendLine("Respaldo ya existia (no se pisa): " + BackupScene);

        var dc = GameObject.Find("/DataCenter");
        var racks = dc != null ? dc.transform.Find("Racks") : null;
        if (racks == null) { Debug.LogError("[DC] No encuentro DataCenter/Racks"); return; }
        var r1 = dc.transform.Find("Router_R1");
        var sw1 = dc.transform.Find("Switch_Real_SW1_Grupo");
        if (r1 == null || sw1 == null) { Debug.LogError("[DC] No encuentro Router_R1 o Switch_Real_SW1_Grupo (no se toca nada)."); return; }
        Vector3 r1Pos = r1.position, sw1Pos = sw1.position;

        var old = GameObject.Find(RootName);
        if (old != null) Object.DestroyImmediate(old);
        var root = new GameObject(RootName).transform;
        Undo.RegisterCreatedObjectUndo(root.gameObject, "Montar DC");

        ledOn = SwitchSetup.Emissive("LED_On", new Color(0.1f, 1f, 0.2f), 3f);
        ledOff = SwitchSetup.Mat("LED_Off", new Color(0.05f, 0.06f, 0.05f), 0f, 0.2f);
        int rendAntes = ContarRenderers(dc.transform, out int trisAntes);

        // ---------------------------------------------------- racks A1..A3 (abiertos) y cerrados
        var rackA = new Transform[9]; var rackB = new Transform[9];
        for (int i = 1; i <= 8; i++) { rackA[i] = racks.Find("Rack_A" + i); rackB[i] = racks.Find("Rack_B" + i); }
        if (rackA.Skip(1).Any(r => r == null) || rackB.Skip(1).Any(r => r == null)) { Debug.LogError("[DC] Faltan racks Rack_A1..8 / Rack_B1..8"); return; }

        for (int i = 1; i <= 3; i++) QuitarRelleno(rackA[i]);
        var colA1 = rackA[1].GetComponent<BoxCollider>();
        for (int i = 2; i <= 3; i++)
        {
            var c = rackA[i].GetComponent<BoxCollider>();
            if (c != null && colA1 != null) { c.center = colA1.center; c.size = colA1.size; }   // deja libre el frente (puertos)
        }
        int cerrados = 0;
        for (int i = 1; i <= 8; i++)
        {
            if (i > 3) { Cerrado(root, rackA[i], "A" + i, i); cerrados++; }
            Cerrado(root, rackB[i], "B" + i, 8 + i); cerrados++;
        }
        log.AppendLine($"Racks: A1..A3 abiertos (relleno desactivado), {cerrados} Rack_Cerrado (racks viejos desactivados)");

        // ---------------------------------------------------- A1 nucleo
        var a1 = Grupo(root, "Rack_A1_Nucleo");
        var ocupado = new HashSet<int> { 24, 26 };                       // SW1, R1 (sin tocar)
        var ppd = Equipo(a1, "Patch_Panel", "PPD_Patch_Panel", rackA[1], 29, 1, ocupado);
        Equipo(a1, "Organizador_1U", "Organizador_U28", rackA[1], 28, 1, ocupado);
        Equipo(a1, "Organizador_1U", "Organizador_U25", rackA[1], 25, 1, ocupado);
        PuertosPPD(ppd, rackA[1]);
        Ciegos(a1, rackA[1], ocupado);

        // ---------------------------------------------------- A2 servidores
        var a2 = Grupo(root, "Rack_A2_Servidores");
        var oc2 = new HashSet<int>();
        var srv1 = Equipo(a2, "Servidor_2U", "SRV1_srv1", rackA[2], 20, 2, oc2);
        var srv2 = Equipo(a2, "Servidor_1U", "SRV2_reservado", rackA[2], 18, 1, oc2);
        Etiqueta(srv1, "Srv_Etiqueta", new Vector2(0.25f, -0.125f), "SRV1");
        Etiqueta(srv2, "Srv_Etiqueta", new Vector2(0.50f, -0.125f), "SRV2");
        LedsApagados(srv1); LedsApagados(srv2);
        PuertoServidor(srv1, rackA[2], "SRV1", "P01");
        Ciegos(a2, rackA[2], oc2);

        // ---------------------------------------------------- A3 laboratorio (R2)
        var a3 = Grupo(root, "Rack_A3_Lab");
        var oc3 = new HashSet<int> { 24 };
        R2(a3, r1, rackA[1], rackA[3]);
        Ciegos(a3, rackA[3], oc3);

        // ---------------------------------------------------- riser aula <-> DC
        RelinkRiser(log);

        // ---------------------------------------------------- T2 y monitoreo
        T2(root);
        Monitor(root);

        // ---------------------------------------------------- static, validacion
        int st = 0;
        foreach (var r in root.GetComponentsInChildren<MeshRenderer>(true))
        {
            if (!r.enabled || r.GetComponentInParent<Canvas>() != null || r.GetComponentInParent<PortSocket>() != null || r.name.StartsWith("LED")) continue;
            GameObjectUtility.SetStaticEditorFlags(r.gameObject, GameObjectUtility.GetStaticEditorFlags(r.gameObject) | StaticEditorFlags.BatchingStatic);
            st++;
        }
        log.AppendLine($"Batching Static en DC_Rediseno: {st} renderers");

        // ---------------------------------------------------- paso 3: servicios (T2, SRV1, par 21), no estatico
        DCServiciosBuilder.Montar(log);
        R2Builder.Activar(log);      // R2 real: puertos, LEDs, patch cords y consolas

        bool sinMover = (r1.position - r1Pos).sqrMagnitude < 1e-10f && (sw1.position - sw1Pos).sqrMagnitude < 1e-10f;
        log.AppendLine("SW1 y R1 sin mover: " + (sinMover ? "SI" : "NO (!)"));
        PruebaPaso();
        int rendDc = ContarRenderers(dc.transform, out int trisDc), rendNew = ContarRenderers(root, out int trisNew);
        log.AppendLine($"Renderers activos: antes {rendAntes} ({trisAntes:N0} tris) -> ahora DataCenter {rendDc} + DC_Rediseno {rendNew} = {rendDc + rendNew} ({trisDc + trisNew:N0} tris)");

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        AssetDatabase.SaveAssets();
        Escribir();
        EditorUtility.DisplayDialog("Montar DC", "Listo. Revisa Logs/dc_montaje.txt.\nDespues: Pulido > Iluminacion > 1. Preparar y 2. Hornear.", "OK");
    }

    [MenuItem("REDES-VR/Desmontar DC", false, 102)]
    public static void Desmontar()
    {
        if (!Comprobar(out var scene)) return;
        if (!EditorUtility.DisplayDialog("Desmontar DC", "Borra DC_Rediseno y reactiva los racks y el relleno originales.", "Desmontar", "Cancelar")) return;
        var old = GameObject.Find(RootName);
        if (old != null) Object.DestroyImmediate(old);
        var racks = GameObject.Find("/DataCenter")?.transform.Find("Racks");
        if (racks != null)
            foreach (Transform r in racks)
            {
                r.gameObject.SetActive(true);
                foreach (Transform c in r) if (EsRelleno(c.name)) c.gameObject.SetActive(true);
            }
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        Debug.Log("[DC] Desmontado: DC original restaurado (colliders de A2/A3 quedan reducidos; no estorban).");
    }

    /// <summary>Crea/repara los 4 PassiveLink PP/PP21..24 == PPD/PP21..24 (lo llama tambien "Montar aula").</summary>
    public static void RelinkRiser(StringBuilder lg)
    {
        var root = GameObject.Find(RootName);
        if (root == null) return;
        var g = root.transform.Find("Riser_Aula_DC");
        if (g != null) Object.DestroyImmediate(g.gameObject);
        g = new GameObject("Riser_Aula_DC").transform;
        g.SetParent(root.transform, false);
        var puertos = Object.FindObjectsByType<PortSocket>(FindObjectsInactive.Include);
        int ok = 0;
        for (int n = 21; n <= 24; n++)
        {
            var pp = puertos.FirstOrDefault(p => p.deviceId == "PP" && p.portName == "PP" + n);
            var pd = puertos.FirstOrDefault(p => p.deviceId == "PPD" && p.portName == "PP" + n);
            if (pp == null || pd == null) { lg?.AppendLine($"AVISO riser: falta PP/PP{n} o PPD/PP{n}"); continue; }
            var pl = new GameObject($"Riser_PP{n}").AddComponent<PassiveLink>();
            pl.transform.SetParent(g, false);
            pl.portA = pp; pl.portB = pd;
            ok++;
        }
        lg?.AppendLine($"Riser aula<->DC: {ok}/4 PassiveLink (PP/PP21..24 == PPD/PP21..24)");
    }

    // ==================================================================== piezas
    static bool Comprobar(out UnityEngine.SceneManagement.Scene scene)
    {
        scene = EditorSceneManager.GetActiveScene();
        if (EditorApplication.isPlayingOrWillChangePlaymode) { EditorUtility.DisplayDialog("DC", "Deten el Play primero.", "OK"); return false; }
        if (!scene.path.EndsWith("DataCenter.unity")) { EditorUtility.DisplayDialog("DC", "Abre Assets/Scenes/DataCenter.unity.", "OK"); return false; }
        return true;
    }

    static bool EsRelleno(string n) => n.StartsWith("Equipo_") || n.StartsWith("Switch_1U_") || n == "LED";

    static void QuitarRelleno(Transform rack)
    {
        int k = 0;
        foreach (Transform c in rack) if (EsRelleno(c.name) && c.gameObject.activeSelf) { c.gameObject.SetActive(false); k++; }
        if (k > 0) log.AppendLine($"  {rack.name}: {k} piezas de relleno desactivadas");
    }

    static Transform Grupo(Transform parent, string n)
    {
        var t = new GameObject(n).transform; t.SetParent(parent, false); return t;
    }

    static GameObject Instanciar(string fbx, Transform parent)
    {
        var asset = AssetDatabase.LoadAssetAtPath<GameObject>(M + fbx + ".fbx");
        if (asset == null) { log.AppendLine("FALTA " + fbx + ".fbx"); return null; }
        return (GameObject)PrefabUtility.InstantiatePrefab(asset, parent);
    }

    static float Yc(int slot, int h) => 0.1f + (slot + h * 0.5f) * U;

    // Equipo de rack: origen = centro de la cara frontal, frente = +Z local (Blender -Y), como el rack.
    static Transform Equipo(Transform parent, string fbx, string nombre, Transform rack, int slot, int h, HashSet<int> ocupado)
    {
        var go = Instanciar(fbx, parent);
        if (go == null) return null;
        go.name = nombre;
        go.transform.SetPositionAndRotation(rack.TransformPoint(new Vector3(0f, Yc(slot, h), FrontZ)), rack.rotation);
        for (int u = slot; u < slot + h; u++) ocupado.Add(u);
        log.AppendLine($"  {rack.name} U{slot}{(h > 1 ? "-" + (slot + h - 1) : "")}: {nombre} ({fbx})");
        return go.transform;
    }

    static void Ciegos(Transform parent, Transform rack, HashSet<int> ocupado)
    {
        var g = Grupo(parent, "Paneles_Ciegos");
        int n = 0;
        for (int u = UMin; u <= UMax;)
        {
            if (ocupado.Contains(u)) { u++; continue; }
            bool dos = u + 1 <= UMax && !ocupado.Contains(u + 1);
            Equipo(g, dos ? "Panel_Ciego_2U" : "Panel_Ciego_1U", $"Ciego_U{u}", rack, u, dos ? 2 : 1, ocupado);
            u += dos ? 2 : 1; n++;
        }
        log.AppendLine($"  {rack.name}: {n} paneles ciegos");
    }

    static void Cerrado(Transform root, Transform viejo, string id, int celda)
    {
        var go = Instanciar("Rack_Cerrado", root);
        if (go == null) return;
        go.name = "Rack_" + id + "_Cerrado";
        go.transform.SetPositionAndRotation(viejo.position, viejo.rotation);   // frente: +Z local en ambos
        viejo.gameObject.SetActive(false);
        Etiqueta(go.transform, "Rack_Etiqueta", new Vector2(((celda - 1) % 4) * 0.25f, -((celda - 1) / 4) * 0.0625f), "RACK_" + id);
    }

    // Copia de la malla de una etiqueta con la UV desplazada (mantiene el material compartido y el batching).
    static void Etiqueta(Transform root, string hijo, Vector2 offset, string clave)
    {
        if (root == null) return;
        var t = AulaImportSetup.Find(root, hijo);
        var mf = t != null ? t.GetComponent<MeshFilter>() : null;
        if (mf == null || mf.sharedMesh == null) { log.AppendLine($"AVISO: sin {hijo} en {root.name}"); return; }
        if (offset == Vector2.zero) return;
        var src = mf.sharedMesh;
        var mesh = new Mesh { name = $"{src.name}_{clave}" };
        using (var arr = Mesh.AcquireReadOnlyMeshData(src))
        {
            var d = arr[0];
            var v = new Unity.Collections.NativeArray<Vector3>(d.vertexCount, Unity.Collections.Allocator.Temp); d.GetVertices(v);
            var nr = new Unity.Collections.NativeArray<Vector3>(d.vertexCount, Unity.Collections.Allocator.Temp); d.GetNormals(nr);
            var uv = new Unity.Collections.NativeArray<Vector2>(d.vertexCount, Unity.Collections.Allocator.Temp); d.GetUVs(0, uv);
            var ia = new Unity.Collections.NativeArray<int>(d.GetSubMesh(0).indexCount, Unity.Collections.Allocator.Temp); d.GetIndices(ia, 0);
            mesh.SetVertices(v); mesh.SetNormals(nr);
            mesh.SetUVs(0, uv.Select(x => x + offset).ToArray());
            mesh.SetTriangles(ia.ToArray(), 0);
            v.Dispose(); nr.Dispose(); uv.Dispose(); ia.Dispose();
        }
        mesh.RecalculateBounds();
        if (!AssetDatabase.IsValidFolder(GenDir)) AssetDatabase.CreateFolder("Assets/Models", "Generados");
        string path = $"{GenDir}/Etiqueta_{clave}.asset";
        var ex = AssetDatabase.LoadAssetAtPath<Mesh>(path);
        if (ex != null) { ex.Clear(); EditorUtility.CopySerialized(mesh, ex); mesh = ex; EditorUtility.SetDirty(ex); }
        else AssetDatabase.CreateAsset(mesh, path);
        mf.sharedMesh = mesh;
    }

    static void LedsApagados(Transform root)
    {
        if (root == null) return;
        foreach (var r in root.GetComponentsInChildren<MeshRenderer>(true))
            if (r.name.StartsWith("LED")) r.sharedMaterial = ledOff;
    }

    static void PuertosPPD(Transform ppd, Transform rack)
    {
        if (ppd == null) return;
        // Etiquetas AULA-01..24: copia de Etiqueta_PC con el atlas nuevo
        var srcMat = AssetDatabase.LoadAssetAtPath<Material>(SharedMat + "Etiqueta_PC.mat");
        var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(M + "T_Etiquetas_AULA_1K.png");
        string mp = SharedMat + "Etiqueta_PPD.mat";
        var mat = AssetDatabase.LoadAssetAtPath<Material>(mp);
        if (mat == null && srcMat != null) { mat = new Material(srcMat) { name = "Etiqueta_PPD" }; AssetDatabase.CreateAsset(mat, mp); }
        if (mat != null && tex != null) { mat.SetTexture("_BaseMap", tex); if (mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", tex); EditorUtility.SetDirty(mat); }
        int cambiados = 0;
        foreach (var r in ppd.GetComponentsInChildren<MeshRenderer>(true))
        {
            var ms = r.sharedMaterials; bool c = false;
            for (int i = 0; i < ms.Length; i++) if (ms[i] != null && ms[i].name == "Etiqueta_PC") { ms[i] = mat; c = true; }
            if (c) { r.sharedMaterials = ms; cambiados++; }
        }
        log.AppendLine($"  PPD: etiquetas AULA-01..24 ({(mat != null && tex != null ? "Etiqueta_PPD" : "AVISO: falta material o textura")}, {cambiados} renderers)");

        var g = Grupo(ppd, "Puertos");
        int n = 0;
        for (int k = 1; k <= 24; k++)
        {
            string kk = k.ToString("00");
            var t = AulaImportSetup.Find(ppd, "Puerto_PP" + kk);
            if (t == null) { log.AppendLine("  FALTA Puerto_PP" + kk + " en el PPD"); continue; }
            AulaBuilder.MakePort("Port_PPD_PP" + kk, g, t.position, rack.forward, Vector3.down, "PPD", "PP" + kk, null);
            n++;
        }
        log.AppendLine($"  PPD: {n} puertos PPD/PP01..24 (pestana hacia abajo, como el PP del aula)");
    }

    static void PuertoServidor(Transform srv, Transform rack, string dev, string port)
    {
        if (srv == null) return;
        var s = AulaImportSetup.Find(srv, "Socket_" + port);
        if (s == null) { log.AppendLine($"  AVISO: {srv.name} sin Socket_{port}"); return; }
        var ledT = AulaImportSetup.Find(srv, "LED_" + port);
        var ps = AulaBuilder.MakePort($"Port_{dev}_{port}", srv, s.position, rack.forward, Vector3.up, dev, port, ledT != null ? ledT.GetComponent<Renderer>() : null);
        ps.ledOn = ledOn; ps.ledOff = ledOff;
        if (ps.led != null) ps.led.sharedMaterial = ledOff;
        log.AppendLine($"  {dev}/{port}: puerto listo (sin mapeo en LabBridge hasta el paso 3)");
    }

    // R2: mismo Router_1U que R1, con la misma pose relativa al rack, en A3 U24 (R1 esta en A1 U26).
    static void R2(Transform parent, Transform r1Group, Transform a1, Transform a3)
    {
        var r1 = AulaImportSetup.Find(r1Group, "Router_1U") ?? r1Group;
        var go = Instanciar("Router_1U", parent);
        if (go == null) return;
        go.name = "R2";
        Vector3 local = a1.InverseTransformPoint(r1.position) + new Vector3(0f, (24 - 26) * U, 0f);
        go.transform.SetPositionAndRotation(a3.TransformPoint(local), a3.rotation * (Quaternion.Inverse(a1.rotation) * r1.rotation));
        LedsApagados(go.transform);
        foreach (var c in go.GetComponentsInChildren<Collider>(true)) if (!c.isTrigger) c.enabled = true;
        // Rotulo honesto
        var lab = new GameObject("Rotulo_R2", typeof(TextMeshPro));
        lab.transform.SetParent(go.transform, false);
        var front = a3.forward;
        var b = SwitchSetup.RenderBounds(go);
        lab.transform.position = new Vector3(b.center.x, b.max.y + 0.018f, b.center.z) + front * (Vector3.Dot(b.extents, new Vector3(Mathf.Abs(front.x), Mathf.Abs(front.y), Mathf.Abs(front.z))) + 0.002f);
        lab.transform.rotation = Quaternion.LookRotation(-front, Vector3.up);
        var t = lab.GetComponent<TextMeshPro>();
        t.text = "R2"; t.fontSize = 0.25f; t.alignment = TextAlignmentOptions.Center;
        t.color = Color.white; t.rectTransform.sizeDelta = new Vector2(0.45f, 0.03f);
        log.AppendLine($"  {a3.name} U24: R2 (Router_1U)");
    }

    static void T2(Transform root)
    {
        var g = Grupo(root, "T2_Operador");
        var deskMat = SwitchSetup.Mat("Escritorio_Operador", new Color(0.22f, 0.23f, 0.26f), 0.3f, 0.4f);
        SwitchSetup.Box("Escritorio_Terminal_T2", g, T2Desk, DeskScale, deskMat, true);
        var t1 = GameObject.Find("Terminal_Consola");
        var t1Desk = GameObject.Find("Escritorio_Terminal");
        var term = Instanciar("Terminal_Consola", g);
        if (term == null || t1 == null || t1Desk == null) { log.AppendLine("AVISO T2: falta Terminal_Consola o Escritorio_Terminal (T1) como referencia"); return; }
        term.name = "Terminal_Consola_T2";
        Vector3 d = T2Desk - t1Desk.transform.position;
        term.transform.SetPositionAndRotation(t1.transform.position + d, t1.transform.rotation);
        term.transform.localScale = t1.transform.lossyScale;

        // Colisionador como en T1 (TerminalStationBuilder): malla auxiliar oculta + caja ajustada
        var colT = AulaImportSetup.Find(term.transform, "Terminal_Colision");
        if (colT != null)
        {
            var cr = colT.GetComponent<Renderer>(); if (cr != null) cr.enabled = false;
            var cmf = colT.GetComponent<MeshFilter>();
            if (cmf != null && cmf.sharedMesh != null && colT.GetComponent<Collider>() == null)
            { var box = colT.gameObject.AddComponent<BoxCollider>(); box.center = cmf.sharedMesh.bounds.center; box.size = cmf.sharedMesh.bounds.size; }
        }

        // Puerto TERM2/CON (mismo metodo que TERM1, por reflexion)
        var sock = AulaImportSetup.Find(term.transform, "Socket_CON");
        var cfg = typeof(ConsoleCableBuilder).GetMethod("ConfigureTerminalPort", BindingFlags.NonPublic | BindingFlags.Static);
        if (sock != null && cfg != null)
        {
            var ps = (PortSocket)cfg.Invoke(null, new object[] { sock, term.transform });
            ps.deviceId = "TERM2";
            log.AppendLine("  T2: puerto TERM2/CON listo");
        }
        else log.AppendLine("  AVISO T2: no pude configurar Socket_CON");

        // Pantalla provisional: misma pose relativa que el TerminalPanel de T1
        var p1 = GameObject.Find("TerminalPanel");
        if (p1 != null)
        {
            var cv = new GameObject("Pantalla_T2", typeof(RectTransform), typeof(Canvas));
            cv.transform.SetParent(g, false);
            cv.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
            var rt = (RectTransform)cv.transform;
            rt.sizeDelta = ((RectTransform)p1.transform).sizeDelta;
            rt.SetPositionAndRotation(p1.transform.position + d, p1.transform.rotation);
            rt.localScale = p1.transform.lossyScale;
            Texto(cv.transform, "T2 - consola srv1 / R2\n<size=60%>se activa en el paso 3 (servicios)</size>", 48, new Color(0.02f, 0.03f, 0.04f, 1f));
        }
        log.AppendLine($"  T2: escritorio en {T2Desk}, terminal desplazada {d} respecto de T1");
    }

    static void Monitor(Transform root)
    {
        var go = Instanciar("Pantalla_Monitoreo", root);
        if (go == null) return;
        go.name = "Pantalla_Monitoreo";
        go.transform.SetPositionAndRotation(MonitorPos, Quaternion.identity);   // frente +Z: mira a la sala
        var anchor = AulaImportSetup.Find(go.transform, "ScreenAnchor");
        Vector3 c = anchor != null ? anchor.position : MonitorPos + new Vector3(0, 0, 0.036f);
        var cv = new GameObject("Monitor_UI", typeof(RectTransform), typeof(Canvas));
        cv.transform.SetParent(go.transform, false);
        cv.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
        var rt = (RectTransform)cv.transform;
        rt.sizeDelta = new Vector2(1220, 686);
        rt.SetPositionAndRotation(c + Vector3.forward * 0.004f, Quaternion.LookRotation(Vector3.back, Vector3.up));
        rt.localScale = Vector3.one * 0.001f;
        cv.AddComponent<TrackedDeviceGraphicRaycaster>();
        Texto(cv.transform, "MONITOREO DE LA RED\n<size=55%>nodos, enlaces y avisos - se activa en el paso 4</size>", 64, new Color(0.04f, 0.07f, 0.12f, 1f));
        log.AppendLine($"Pantalla_Monitoreo en {MonitorPos} (ScreenAnchor {(anchor != null ? "OK" : "no encontrado")})");
    }

    static void Texto(Transform canvas, string s, float size, Color fondo)
    {
        var bg = new GameObject("Fondo", typeof(RectTransform), typeof(UnityEngine.UI.Image));
        bg.transform.SetParent(canvas, false);
        var brt = (RectTransform)bg.transform; brt.anchorMin = Vector2.zero; brt.anchorMax = Vector2.one; brt.offsetMin = brt.offsetMax = Vector2.zero;
        var img = bg.GetComponent<UnityEngine.UI.Image>(); img.color = fondo; img.raycastTarget = false;
        var tx = new GameObject("Texto", typeof(RectTransform), typeof(TextMeshProUGUI));
        tx.transform.SetParent(canvas, false);
        var trt = (RectTransform)tx.transform; trt.anchorMin = Vector2.zero; trt.anchorMax = Vector2.one; trt.offsetMin = new Vector2(30, 30); trt.offsetMax = new Vector2(-30, -30);
        var t = tx.GetComponent<TextMeshProUGUI>();
        t.text = s; t.fontSize = size; t.alignment = TextAlignmentOptions.Center; t.color = new Color(0.75f, 0.95f, 0.85f); t.raycastTarget = false;
    }

    // ==================================================================== validacion
    // Prueba de paso: capsula r 0,2 m (como la del aula). Ignora lo que se puede mover (Rigidbody: conectores)
    // y el piso. El pasillo frio se prueba en 3 carriles (x = -0,3 / 0 / +0,3): basta con uno libre.
    static void PruebaPaso()
    {
        Physics.SyncTransforms();
        HashSet<string> Choques(IEnumerable<Vector3> ruta)
        {
            var ch = new HashSet<string>();
            foreach (var p in ruta)
                foreach (var c in Physics.OverlapCapsule(p + Vector3.up * 0.25f, p + Vector3.up * 1.55f, 0.2f, ~0, QueryTriggerInteraction.Ignore))
                    if (c.attachedRigidbody == null && c.GetComponentInParent<Unity.XR.CoreUtils.XROrigin>() == null &&
                        !c.name.StartsWith("Piso") && !c.name.StartsWith("Umbral")) ch.Add(c.name);
            return ch;
        }
        IEnumerable<Vector3> Linea(Vector3 a, Vector3 b) { int n = Mathf.CeilToInt(Vector3.Distance(a, b) / 0.1f); for (int i = 0; i <= n; i++) yield return Vector3.Lerp(a, b, i / (float)n); }

        var entrada = Choques(Linea(new Vector3(0, 0, -4.7f), new Vector3(0, 0, -2.9f)));
        log.AppendLine("Prueba de paso entrada -> inicio del pasillo frio (x=0, z -4,7..-2,9): " + (entrada.Count == 0 ? "LIBRE" : "CHOCA con " + string.Join(", ", entrada)));
        var entreT = Choques(Linea(new Vector3(-0.75f, 0, -3.3f), new Vector3(0.75f, 0, -3.3f)));
        log.AppendLine("Prueba de paso entre T1 y T2 (z=-3,3, x -0,75..+0,75): " + (entreT.Count == 0 ? "LIBRE" : "CHOCA con " + string.Join(", ", entreT)));
        bool alguno = false;
        foreach (float x in new[] { 0f, -0.3f, 0.3f })
        {
            var ch = Choques(Linea(new Vector3(x, 0, -2.9f), new Vector3(x, 0, 2.6f)));
            log.AppendLine($"Prueba de paso pasillo frio x={x:+0.0;-0.0;0} (z -2,9..+2,6): " + (ch.Count == 0 ? "LIBRE" : "CHOCA con " + string.Join(", ", ch)));
            alguno |= ch.Count == 0;
        }
        log.AppendLine("Pasillo frio transitable: " + (alguno ? "SI" : "NO (!)"));
    }

    static int ContarRenderers(Transform t, out int tris)
    {
        tris = 0; int n = 0;
        foreach (var r in t.GetComponentsInChildren<MeshRenderer>(false))
        {
            if (!r.enabled) continue;
            n++;
            var mf = r.GetComponent<MeshFilter>();
            if (mf != null && mf.sharedMesh != null) for (int s = 0; s < mf.sharedMesh.subMeshCount; s++) tris += (int)mf.sharedMesh.GetIndexCount(s) / 3;
        }
        return n;
    }

    static void Escribir()
    {
        string f = Path.GetFullPath(Path.Combine(Application.dataPath, "../Logs/dc_montaje.txt"));
        File.WriteAllText(f, log.ToString());
        Debug.Log("[DC] Montaje listo. Informe: " + f + "\n" + log);
    }
}
#endif
