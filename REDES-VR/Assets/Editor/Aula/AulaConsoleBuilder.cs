// =============================================================================
// AulaConsoleBuilder.cs  -  REDES-VR (Fase 6, hito 6.3; consola en las 10 laptops)
// Menu: REDES-VR > Aula > Consola en laptops > 1. Montar / 2. Quitar   (DataCenter.unity, sin Play)
// "Montar aula" (AulaBuilder) tambien llama a Montar() despues de montar el rack.
// Idempotente: solo anade lo que falta. No vuelve a montar el aula ni exige hornear.
//
// Como en Packet Tracer (PC -> cable de consola -> equipo), en cada Laptop_PCnn:
//   Port_PCn_CON        puerto USB de consola en el lateral DERECHO (espejo de Socket_P01, que esta
//                       en el izquierdo con el cable de red). Sin LED. deviceId PCn.
//   Puerto_CON_PCnn     marca (ConectorVisual la oculta y pone el receptaculo USB M1_PuertoUSB).
//   LaptopConsoleLink   avisa a LaptopStation al unir PCn/CON con el CON de un equipo, y tiende el
//                       cable por detras de su laptop (Ruta_Consola_PCnn/W1..W4).
// Cables (conector USB en la laptop, RJ45 en el equipo; kind Console):
//   Consola_PC01        enrollado en la repisa del rack (el de siempre).
//   Consola_Aula2       enrollado en Bandeja_Consola, sobre la mesa, en la cabecera mas cercana
//                       a la puerta.
// Informe: Logs/consola_aula.txt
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

public static class AulaConsoleBuilder
{
    const string SharedMat = "Assets/Models/Materials/";
    const string CableRepisa = "Consola_PC01";
    const string CableMesa = "Consola_Aula2";
    const string Bandeja = "Bandeja_Consola";
    const string BackupScene = "Assets/Scenes/Respaldo/DataCenter_pre-consola.unity";
    const string LogPath = "Logs/consola_aula.txt";
    const float PlugReach = 0.095f;        // punta (dentro del puerto) -> bota -> salida del cable -> W1
    const float PlugReachMin = 0.055f;     // el USB mide 4 cm: menos de esto el cable doblaria dentro
    const float MinGap = 0.02f;            // PC01: separacion con el raton (como en el 6.3)
    const float KbHalfW = 0.27f, KbHalfD = 0.095f;   // huella del teclado virtual (0,52 x 0,19 m)

    static int fallos;

    // ================================================================= menu
    [MenuItem("REDES-VR/Aula/Consola en laptops/1. Montar", false, 210)]
    public static void MenuMontar() => Menu(true);

    [MenuItem("REDES-VR/Aula/Consola en laptops/2. Quitar", false, 211)]
    public static void MenuQuitar() => Menu(false);

    static void Menu(bool montar)
    {
        const string titulo = "Consola en laptops";
        if (EditorApplication.isPlayingOrWillChangePlaymode) { EditorUtility.DisplayDialog(titulo, "Deten el Play primero.", "OK"); return; }
        var scene = EditorSceneManager.GetActiveScene();
        if (!scene.path.EndsWith("DataCenter.unity")) { EditorUtility.DisplayDialog(titulo, "Abre Assets/Scenes/DataCenter.unity.", "OK"); return; }

        var log = new StringBuilder(titulo + (montar ? " - Montar  " : " - Quitar  ") +
                                    System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + scene.path + "\n");
        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(BackupScene) == null)
        {
            SwitchSetup.EnsureFolder("Assets/Scenes/Respaldo");
            EditorSceneManager.SaveScene(scene);
            if (AssetDatabase.CopyAsset(scene.path, BackupScene)) log.AppendLine("OK    Respaldo: " + BackupScene);
            else
            {
                log.AppendLine("FALLO No pude crear el respaldo " + BackupScene + ": no se toca nada.");
                Escribir(log);
                EditorUtility.DisplayDialog(titulo, "No pude crear el respaldo. Revisa " + LogPath, "OK");
                return;
            }
        }
        else log.AppendLine("OK    Respaldo ya existia (no se pisa): " + BackupScene);

        bool ok = montar ? Montar(log) : Quitar(log);
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        AssetDatabase.SaveAssets();
        Escribir(log);
        EditorUtility.DisplayDialog(titulo, (ok ? "Listo, sin fallos. " : "Hay FALLOS. ") + "Revisa " + LogPath, "OK");
    }

    static void Escribir(StringBuilder log)
    {
        try { Directory.CreateDirectory("Logs"); File.WriteAllText(LogPath, log.ToString()); } catch (IOException) { }
        Debug.Log("[Consola aula]\n" + log);
    }

    static bool Check(StringBuilder log, bool ok, string texto)
    {
        if (!ok) fallos++;
        log.AppendLine((ok ? "OK    " : "FALLO ") + texto);
        return ok;
    }

    // Coordenadas Blender del aula / de un FBX -> locales de Unity (como AulaMlsBuilder).
    static Vector3 Bl(float x, float y, float z) => new Vector3(-x, z, -y);

    class Puesto
    {
        public int n;
        public string nn;
        public Transform lap;
        public LaptopStation st;
        public PortSocket net;
        public Vector3 user;       // hacia el usuario
    }

    static List<Puesto> Puestos(Transform content, StringBuilder log)
    {
        var lista = new List<Puesto>();
        var puestos = content.Find("Puestos");
        for (int n = 1; n <= 10; n++)
        {
            string nn = n.ToString("00");
            var lap = puestos != null ? puestos.Find("Laptop_PC" + nn) : null;
            var st = lap != null ? lap.GetComponent<LaptopStation>() : null;
            var net = lap != null ? lap.Find("Port_PC" + n + "_P01") : null;
            if (st == null || net == null || st.keyboardAnchor == null)
            {
                Check(log, false, "PC" + nn + ": falta Laptop_PC" + nn + " con LaptopStation, Pos_Teclado y puerto P01.");
                continue;
            }
            lista.Add(new Puesto { n = n, nn = nn, lap = lap, st = st, net = net.GetComponent<PortSocket>(),
                                   user = Flat(st.keyboardAnchor.forward) });
        }
        return lista;
    }

    // ================================================================= montar
    /// <summary>Anade a la escena abierta lo que falte (sin guardar ni dialogos). False = algun FALLO.</summary>
    public static bool Montar(StringBuilder log)
    {
        fallos = 0;
        log.AppendLine("--- Consola en las laptops del aula ---");
        var go = GameObject.Find("/Aula_Lab/Aula_Contenido");
        var content = go != null ? go.transform : null;
        var mesa = content != null ? content.Find("Mesa_Aula") : null;
        var rack = content != null ? content.Find("Rack_Aula") : null;
        var repisa = rack != null ? rack.Find("Repisa_Cables") : null;
        var tablero = mesa != null ? Rend(AulaImportSetup.Find(mesa, "Mesa_Tablero")) : null;
        if (!Check(log, content != null && mesa != null && repisa != null && tablero != null,
                   "Aula_Lab con mesa, rack y repisa (si falta, ejecuta antes REDES-VR > Montar aula)")) return false;
        Bounds table = tablero.bounds;

        var puestos = Puestos(content, log);
        foreach (var p in puestos) MontarPuesto(content, table, p, log);

        var equipos = EquiposCon(log);
        var cables = content.Find("Patch_Cords");
        if (cables == null) { cables = new GameObject("Patch_Cords").transform; cables.SetParent(content, false); }

        float largo = LargoNecesario(content, mesa, table, puestos, equipos, log);
        MontarCableRepisa(content, mesa, repisa, cables, largo, log);
        MontarCableMesa(content, mesa, table, cables, largo, log);

        var cat = ConectoresCatalogo.Cargar();
        if (cat != null && cat.activo) ConectorVisual.InstalarPuertos(cat);
        else log.AppendLine("      Catalogo M1 sin activar: los puertos quedan con la marca celeste.");
        Rotular(content, "Terminal (consola)");

        Comprobar(content, table, puestos, log);
        log.AppendLine(fallos == 0 ? "RESULTADO: OK" : "RESULTADO: " + fallos + " FALLO(S)");
        return fallos == 0;
    }

    // ---------------------------------------------------------------- una laptop
    static void MontarPuesto(Transform content, Bounds table, Puesto p, StringBuilder log)
    {
        var lap = p.lap;
        var sock = AulaImportSetup.Find(lap, "Socket_P01");
        var baseR = Rend(AulaImportSetup.Find(lap, "Laptop_Base"));
        Bounds lapB = baseR != null ? baseR.bounds : RendererBounds(lap);
        Vector3 latL = Bl(1f, 0f, 0f);                                              // lateral derecho, local
        Vector3 sL = lap.InverseTransformPoint(sock != null ? sock.position : p.net.transform.position);
        Vector3 cL = lap.InverseTransformPoint(lapB.center);
        Vector3 mL = sL - 2f * Vector3.Dot(sL - cL, latL) * latL;                   // espejo respecto al centro
        Vector3 conPos = lap.TransformPoint(mL);
        Vector3 outward = lap.TransformDirection(latL).normalized;
        Vector3 side = Flat(outward);

        var t = lap.Find("Port_PC" + p.n + "_CON");
        PortSocket con = t != null ? t.GetComponent<PortSocket>() : null;
        if (con == null)
        {
            con = AulaBuilder.MakePort("Port_PC" + p.n + "_CON", lap, conPos, outward, Vector3.down, "PC" + p.n, "CON", null);
            var mark = GameObject.CreatePrimitive(PrimitiveType.Cube);               // la malla no tiene hueco en ese lado
            mark.name = "Puerto_CON_PC" + p.nn;
            Object.DestroyImmediate(mark.GetComponent<Collider>());
            mark.transform.SetParent(lap, true);
            mark.transform.SetPositionAndRotation(conPos - outward * 0.0012f, Quaternion.LookRotation(outward, Vector3.up));
            mark.transform.localScale = Vector3.one;
            mark.transform.localScale = Div(new Vector3(0.0145f, 0.0115f, 0.003f), mark.transform.lossyScale);
            var portMat = AssetDatabase.LoadAssetAtPath<Material>(SharedMat + "Port_Console.mat");
            mark.GetComponent<Renderer>().sharedMaterial = portMat != null ? portMat : SwitchSetup.Mat("Plug_Consola_Celeste", new Color(0f, 0.72f, 0.92f), 0f, 0.5f);
            mark.GetComponent<Renderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }
        p.st.consolePort = con;
        EditorUtility.SetDirty(p.st);
        var link = lap.GetComponent<LaptopConsoleLink>();
        if (link == null) link = lap.gameObject.AddComponent<LaptopConsoleLink>();
        link.station = p.st;

        // ------------------------------- recorrido sobre la mesa: detras de la laptop y al canto mas cercano
        string rutaNombre = "Ruta_Consola_PC" + p.nn;
        var ruta = content.Find(rutaNombre);
        if (ruta == null)
        {
            Transform raton = content.Find("Puestos/Raton_PC" + p.nn);
            float reach = PlugReach;
            // El cable dobla antes de llegar al raton (no se mueve). PC01 recien montado conserva lo del 6.3.
            if (raton != null && p.n != 1)
            {
                Bounds mb = RendererBounds(raton);
                float cerca = -MaxAlong(mb, conPos, -side);                          // canto del raton, desde el puerto
                if (cerca > 0f) reach = Mathf.Clamp(cerca - 0.009f, PlugReachMin, PlugReach);
            }
            ruta = new GameObject(rutaNombre).transform;
            ruta.SetParent(content, true);
            float top = table.max.y + 0.004f;
            Vector3 user = p.user;
            Vector3 w1 = conPos + side * reach; w1.y = top;
            float back = MaxAlong(lapB, lap.position, -user);
            float w1Back = Vector3.Dot(w1 - lap.position, -user);
            Vector3 w2 = w1 - user * (back - w1Back + 0.04f); w2.y = top;
            float room = MaxAlong(table, w2, -user);
            if (room < 0.02f) w2 += user * (0.02f - room);
            float dPlus = MaxAlong(table, w2, side), dMinus = MaxAlong(table, w2, -side);
            Vector3 edgeDir = dPlus <= dMinus ? side : -side;
            float d = Mathf.Min(dPlus, dMinus);
            Vector3 w3 = w2 + edgeDir * (d - 0.01f); w3.y = top;
            Vector3 w4 = w2 + edgeDir * (d + 0.035f); w4.y = top - 0.03f;
            Empty("W1", ruta, w1); Empty("W2", ruta, w2); Empty("W3", ruta, w3); Empty("W4", ruta, w4);

            if (raton != null && p.n == 1)
            {
                var puntos = new List<Vector3> { conPos, conPos + side * PlugReach, w1, w2, w3 };
                float gap = MinDistance(puntos, RendererBounds(raton));
                if (gap < MinGap) raton.position += side * (MinGap - gap + 0.01f);
            }
        }
        var vias = new List<Transform>();
        for (int i = 1; i <= 4; i++) { var w = ruta.Find("W" + i); if (w != null) vias.Add(w); }
        link.rutaMesa = vias.ToArray();
        EditorUtility.SetDirty(link);
    }

    // ---------------------------------------------------------------- puertos CON de los equipos del aula
    static List<PortSocket> EquiposCon(StringBuilder log)
    {
        var lista = new List<PortSocket>();
        var todos = Object.FindObjectsByType<PortSocket>(FindObjectsInactive.Include);
        foreach (var id in new[] { "SW2", "MLS1", "RA1" })
        {
            var p = todos.FirstOrDefault(x => x.deviceId == id && x.portName == "CON");
            if (Check(log, p != null, id + "/CON en el rack del aula")) lista.Add(p);
        }
        return lista;
    }

    // Camino real (el que dibuja CableLineRenderer): laptop -> mesa -> canto -> piso -> equipo.
    static float LargoNecesario(Transform content, Transform mesa, Bounds table, List<Puesto> puestos,
                                List<PortSocket> equipos, StringBuilder log)
    {
        Vector3 rackFront = content.TransformDirection(Bl(-1f, 0f, 0f)).normalized;
        float floorY = mesa.position.y, peor = 0f;
        foreach (var p in puestos)
        {
            var link = p.lap.GetComponent<LaptopConsoleLink>();
            if (link == null || link.rutaMesa == null || link.rutaMesa.Length != 4 || p.st.consolePort == null) continue;
            Vector3 conPos = p.st.consolePort.transform.position;
            Vector3 salida = conPos + p.st.consolePort.transform.forward * 0.045f;
            var w = link.rutaMesa;
            var linea = new StringBuilder("      PC" + p.nn + " ->");
            foreach (var e in equipos)
            {
                Vector3 bOut = e.transform.position + rackFront * 0.045f;
                Vector3 dir = Flat(bOut - w[3].position);
                Vector3 fA = w[3].position; fA.y = floorY;
                Vector3 fB = bOut - dir * 0.15f; fB.y = floorY;
                float need = Vector3.Distance(salida, w[0].position) + Vector3.Distance(w[0].position, w[1].position) +
                             Vector3.Distance(w[1].position, w[2].position) + Vector3.Distance(w[2].position, w[3].position) +
                             Vector3.Distance(w[3].position, fA) + Vector3.Distance(fA, fB) + Vector3.Distance(fB, bOut);
                peor = Mathf.Max(peor, need);
                linea.Append($"  {e.deviceId} {need:0.00} m");
            }
            log.AppendLine(linea.ToString());
        }
        float largo = Mathf.Max(6.5f, Mathf.Ceil((peor + 0.8f) * 2f) / 2f);
        log.AppendLine($"      Camino mas largo: {peor:0.00} m -> los cables de consola del aula deben medir al menos {largo:0.0} m.");
        return largo;
    }

    // ---------------------------------------------------------------- cables
    static void MontarCableRepisa(Transform content, Transform mesa, Transform repisa, Transform cables, float largo, StringBuilder log)
    {
        // Repisa: Blender x 3,50..4,00, y 2,31..2,59 (tapa z 1,01). Los naranjas ocupan y 2,45..2,50.
        var rot = Quaternion.LookRotation(content.TransformDirection(Bl(0f, -1f, 0f)), Vector3.up);
        var coilPos = content.TransformPoint(Bl(3.765f, 2.548f, 1.011f));
        MontarCable(CableRepisa, mesa, cables, repisa,
                    content.TransformPoint(Bl(3.585f, 2.50f, 1.0175f)), content.TransformPoint(Bl(3.535f, 2.50f, 1.0175f)),
                    rot, coilPos, largo, log);
    }

    // Bandeja en el centro de la mesa, en la cabecera del lado de la puerta del aula (z mundial mayor).
    static void MontarCableMesa(Transform content, Transform mesa, Bounds table, Transform cables, float largo, StringBuilder log)
    {
        Vector3 largoMesa = table.size.x > table.size.z ? Vector3.right : Vector3.forward;   // eje largo de la mesa
        var puerta = GameObject.Find("/Aula_Lab/Umbral_Aula");
        if (puerta != null && Vector3.Dot(puerta.transform.position - table.center, largoMesa) < 0f) largoMesa = -largoMesa;
        float medio = table.size.x > table.size.z ? table.extents.x : table.extents.z;
        Vector3 centro = table.center + largoMesa * (medio - 0.30f);
        centro.y = table.max.y;

        var tray = content.Find(Bandeja);
        if (tray == null)
        {
            tray = new GameObject(Bandeja).transform;
            tray.SetParent(content, true);
            tray.SetPositionAndRotation(centro, Quaternion.LookRotation(largoMesa, Vector3.up));   // +Z = hacia la cabecera
            var metal = AssetDatabase.LoadAssetAtPath<Material>(SharedMat + "Metal_Negro.mat");
            var baseT = SwitchSetup.Box("Base", tray, Vector3.zero, new Vector3(0.24f, 0.008f, 0.20f), metal, true);
            baseT.transform.localPosition = new Vector3(0f, 0.004f, 0f);
            baseT.transform.localRotation = Quaternion.identity;

            var rotulo = new GameObject("Rotulo", typeof(TextMeshPro));
            rotulo.transform.SetParent(tray, false);
            rotulo.transform.localPosition = new Vector3(0f, 0.035f, 0.095f);
            rotulo.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);        // se lee desde la cabecera
            var txt = rotulo.GetComponent<TextMeshPro>();
            txt.text = "CABLE DE CONSOLA\n<size=75%>USB: laptop  /  RJ45: CON</size>";
            txt.fontSize = 0.17f;
            txt.alignment = TextAlignmentOptions.Center;
            txt.color = new Color(0.20f, 0.85f, 1f);
            txt.rectTransform.sizeDelta = new Vector2(0.24f, 0.05f);
        }
        float yPlug = table.max.y + 0.008f + 0.0075f;
        Vector3 derecha = Vector3.Cross(Vector3.up, tray.forward);
        // Puntas hacia el centro de la mesa; el rollo queda detras de los conectores, por donde sale el cable.
        Vector3 a = tray.position + derecha * 0.03f - tray.forward * 0.03f; a.y = yPlug;
        Vector3 b = tray.position - derecha * 0.02f - tray.forward * 0.03f; b.y = yPlug;
        var coil = tray.position + tray.forward * 0.05f; coil.y = table.max.y + 0.011f;
        MontarCable(CableMesa, mesa, cables, tray, a, b, Quaternion.LookRotation(-tray.forward, Vector3.up), coil, largo, log);
    }

    static void MontarCable(string id, Transform mesa, Transform cables, Transform coilParent, Vector3 posA, Vector3 posB,
                            Quaternion rot, Vector3 coilPos, float largo, StringBuilder log)
    {
        var existente = cables.Find("Cable_" + id);
        if (existente != null)
        {
            var ya = existente.GetComponent<CableLineRenderer>();
            if (ya != null && ya.cableLength < largo - 0.01f)
            {
                log.AppendLine($"      {id}: media {ya.cableLength:0.0} m, ahora {largo:0.0} m.");
                ya.cableLength = largo;
                EditorUtility.SetDirty(ya);
            }
            Check(log, ya != null && cables.Find(id + "_A") != null && cables.Find(id + "_B") != null,
                  $"Cable {id} presente ({(ya != null ? ya.cableLength : 0f):0.0} m)");
            return;
        }
        var bota = AssetDatabase.LoadAssetAtPath<Material>(SharedMat + "Bota_Celeste.mat");
        var pa = AulaBuilder.MakePlug(id + "_A", cables, posA, rot, id, "A", bota);
        var pb = AulaBuilder.MakePlug(id + "_B", cables, posB, rot, id, "B", bota);
        if (!Check(log, pa != null && pb != null, id + ": conectores Conector_RJ45")) return;
        var cat = ConectoresCatalogo.Cargar();
        foreach (var plug in new[] { pa, pb })
        {
            var cc = plug.GetComponent<CableConnector>();
            cc.kind = CableConnector.PlugKind.Console;
            if (cat != null && cat.activo) ConectorVisual.Instalar(cc, cat);
        }
        var coil = coilParent.Find("Rollo_" + id);
        if (coil == null) coil = Empty("Rollo_" + id, coilParent, coilPos);

        var go = new GameObject("Cable_" + id);
        go.transform.SetParent(cables, false);
        var lr = go.AddComponent<LineRenderer>();
        lr.widthMultiplier = 0.005f;
        lr.sharedMaterial = SwitchSetup.Mat("Plug_Consola_Celeste", new Color(0.00f, 0.72f, 0.92f), 0f, 0.5f);
        lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        lr.receiveShadows = false;
        lr.numCornerVertices = 2;
        var cl = go.AddComponent<CableLineRenderer>();
        cl.anchorA = AulaImportSetup.Find(pa, "Cable_Salida");
        cl.anchorB = AulaImportSetup.Find(pb, "Cable_Salida");
        cl.cableLength = largo;
        cl.useFloor = true;
        cl.floorY = mesa.position.y;
        cl.floorRouteDistance = 1.0f;
        cl.viaRadius = 0.25f;
        cl.coilDistance = 0.30f;
        cl.coilCenter = coil;
        cl.coilRadius = 0.038f;
        cl.coilTurns = 6;
        var tubo = AssetDatabase.LoadAssetAtPath<Material>(SharedMat + "Cable_Tubular.mat");
        if (tubo != null) go.AddComponent<CableTubular>().material = tubo;   // si no, se auto-instala en Play
        Check(log, true, $"Cable {id}: {largo:0.0} m, enrollado en {coilParent.name} {V(coil.position)}");
    }

    // La imagen de las laptops en reposo lleva el nombre de la app.
    static void Rotular(Transform content, string nombre)
    {
        foreach (var t in content.GetComponentsInChildren<TextMeshProUGUI>(true))
            if (t.name == "Nombre" && t.transform.parent != null && t.transform.parent.name == "App_2" && t.text != nombre)
            {
                t.text = nombre;
                t.textWrappingMode = TextWrappingModes.Normal;
                EditorUtility.SetDirty(t);
            }
    }

    // ---------------------------------------------------------------- comprobaciones
    static void Comprobar(Transform content, Bounds table, List<Puesto> puestos, StringBuilder log)
    {
        Physics.SyncTransforms();
        foreach (var p in puestos)
        {
            var con = p.st.consolePort;
            var link = p.lap.GetComponent<LaptopConsoleLink>();
            if (!Check(log, con != null && con.deviceId == "PC" + p.n && con.portName == "CON" && link != null &&
                       link.rutaMesa != null && link.rutaMesa.Length == 4, "PC" + p.nn + ": puerto CON, LaptopConsoleLink y ruta")) continue;
            Vector3 c = con.transform.position, side = Flat(con.transform.forward);
            float red = Vector3.Distance(c, p.net.transform.position);
            var toma = Object.FindObjectsByType<PortSocket>(FindObjectsInactive.Include)
                             .FirstOrDefault(x => x.deviceId == "TOMA" && x.portName == "PC" + p.nn);
            float aToma = toma != null ? Vector3.Distance(c, toma.transform.position) : 9f;
            var raton = content.Find("Puestos/Raton_PC" + p.nn);
            var ruta = new List<Vector3> { c };
            foreach (var w in link.rutaMesa) ruta.Add(w.position);
            float aRaton = raton != null ? MinDistance(ruta.GetRange(0, 4), RendererBounds(raton)) : 9f;
            float aTeclado = float.MaxValue;
            foreach (var q in new[] { c, c + side * 0.045f, ruta[1] })
                aTeclado = Mathf.Min(aTeclado, RectDistance(q, p.st.keyboardAnchor.position, p.user, KbHalfW, KbHalfD));
            Check(log, red > 0.2f && aToma > 0.1f && aRaton > 0.004f && aTeclado > 0.02f,
                  $"PC{p.nn}: puerto de red a {red * 100f:0} cm, toma a {aToma * 100f:0} cm, raton a {aRaton * 100f:0.0} cm, teclado virtual a {aTeclado * 100f:0.0} cm");
        }
        var dup = Object.FindObjectsByType<PortSocket>(FindObjectsInactive.Include)
                        .Where(x => x.portName == "CON").GroupBy(x => x.deviceId).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        Check(log, dup.Count == 0, "Puertos CON sin duplicados" + (dup.Count > 0 ? ": " + string.Join(", ", dup) : ""));
        var consolas = Object.FindObjectsByType<CableConnector>(FindObjectsInactive.Include)
                             .Where(x => x.IsConsole && x.transform.IsChildOf(content)).Select(x => x.cableId).Distinct().OrderBy(x => x).ToList();
        Check(log, consolas.Count >= 2, $"Cables de consola en el aula: {consolas.Count} ({string.Join(", ", consolas)}): repisa del rack y bandeja de la mesa");
        bool estatico = content.GetComponentsInChildren<Transform>(true)
                               .Any(t => (t.name.StartsWith("Port_PC") && t.name.EndsWith("_CON") || t.name == Bandeja || t.name.StartsWith(CableMesa) || t.name == "Cable_" + CableMesa) &&
                                         t.GetComponentsInChildren<Transform>(true).Any(h => GameObjectUtility.GetStaticEditorFlags(h.gameObject) != 0));
        Check(log, !estatico, "Nada de lo nuevo es estatico");
    }

    // ================================================================= quitar
    /// <summary>Deja el aula como antes: consola solo en PC01 y un cable.</summary>
    public static bool Quitar(StringBuilder log)
    {
        fallos = 0;
        var go = GameObject.Find("/Aula_Lab/Aula_Contenido");
        if (!Check(log, go != null, "Aula_Lab presente")) return false;
        var content = go.transform;
        foreach (var p in Puestos(content, log))
        {
            var link = p.lap.GetComponent<LaptopConsoleLink>();
            if (p.n == 1)
            {
                if (link != null) { link.rutaMesa = new Transform[0]; EditorUtility.SetDirty(link); }
                continue;
            }
            if (link != null) Object.DestroyImmediate(link);
            p.st.consolePort = null;
            EditorUtility.SetDirty(p.st);
            Borrar(p.lap.Find("Port_PC" + p.n + "_CON"));
            Borrar(p.lap.Find("Puerto_CON_PC" + p.nn));
            Borrar(content.Find("Ruta_Consola_PC" + p.nn));
            Check(log, true, "PC" + p.nn + ": puerto de consola quitado");
        }
        Borrar(content.Find("Patch_Cords/" + CableMesa + "_A"));
        Borrar(content.Find("Patch_Cords/" + CableMesa + "_B"));
        Borrar(content.Find("Patch_Cords/Cable_" + CableMesa));
        Borrar(content.Find(Bandeja));
        Rotular(content, "Terminal");
        log.AppendLine("      Se conserva el puerto de PC01 y su cable Consola_PC01.");
        log.AppendLine(fallos == 0 ? "RESULTADO: OK" : "RESULTADO: " + fallos + " FALLO(S)");
        return fallos == 0;
    }

    static void Borrar(Transform t) { if (t != null) Object.DestroyImmediate(t.gameObject); }

    // ======================================================================
    static Renderer Rend(Transform t) => t != null ? t.GetComponent<Renderer>() : null;

    static Bounds RendererBounds(Transform t)
    {
        var rs = t.GetComponentsInChildren<Renderer>(true);
        if (rs.Length == 0) return new Bounds(t.position, Vector3.zero);
        var b = rs[0].bounds;
        foreach (var r in rs) b.Encapsulate(r.bounds);
        return b;
    }

    static Transform Empty(string name, Transform parent, Vector3 pos)
    {
        var t = new GameObject(name).transform;
        t.SetParent(parent, true);
        t.position = pos;
        return t;
    }

    // Distancia maxima de las esquinas de 'b' a lo largo de 'dir' desde 'origin' (= hasta el borde en esa direccion).
    static float MaxAlong(Bounds b, Vector3 origin, Vector3 dir)
    {
        float m = float.MinValue;
        Vector3 mn = b.min, mx = b.max;
        for (int i = 0; i < 8; i++)
        {
            var c = new Vector3((i & 1) == 0 ? mn.x : mx.x, (i & 2) == 0 ? mn.y : mx.y, (i & 4) == 0 ? mn.z : mx.z);
            m = Mathf.Max(m, Vector3.Dot(c - origin, dir));
        }
        return m;
    }

    // Distancia minima (en planta) de una polilinea a una caja.
    static float MinDistance(List<Vector3> poly, Bounds b)
    {
        float best = float.MaxValue;
        var flat = new Bounds(new Vector3(b.center.x, 0f, b.center.z), new Vector3(b.size.x, 1f, b.size.z));
        for (int i = 0; i < poly.Count - 1; i++)
            for (int k = 0; k <= 20; k++)
            {
                Vector3 p = Vector3.Lerp(poly[i], poly[i + 1], k / 20f); p.y = 0f;
                best = Mathf.Min(best, Mathf.Sqrt(flat.SqrDistance(p)));
            }
        return best;
    }

    // Distancia (en planta) de un punto a un rectangulo centrado en 'c' con ejes (side, user).
    static float RectDistance(Vector3 p, Vector3 c, Vector3 user, float halfW, float halfD)
    {
        Vector3 side = Vector3.Cross(Vector3.up, user);
        Vector3 d = p - c; d.y = 0f;
        float dx = Mathf.Max(0f, Mathf.Abs(Vector3.Dot(d, side)) - halfW);
        float dy = Mathf.Max(0f, Mathf.Abs(Vector3.Dot(d, user)) - halfD);
        return Mathf.Sqrt(dx * dx + dy * dy);
    }

    static Vector3 Div(Vector3 a, Vector3 b) => new Vector3(a.x / b.x, a.y / b.y, a.z / b.z);
    static Vector3 Flat(Vector3 v) { v.y = 0f; return v.sqrMagnitude < 1e-8f ? Vector3.forward : v.normalized; }
    static string V(Vector3 v) => $"({v.x:0.000}; {v.y:0.000}; {v.z:0.000})";
}
#endif
