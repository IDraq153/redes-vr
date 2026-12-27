// =============================================================================
// AulaTerminalBuilder.cs  -  REDES-VR (Fase 5, hito 5.4)
// Lo llama AulaBuilder ("REDES-VR > Montar aula (escena abierta)"), que borra y recrea Aula_Lab:
// por eso es idempotente sin hacer nada especial.
//
// Crea dentro de Aula_Lab:
//   Terminales_Aula (LaptopTerminalManager)
//     Terminal_Aula_1, Terminal_Aula_2   Canvas World-Space 1000 x 565 a escala 0,00031 (= 0,31 x 0,175 m,
//                                        la pantalla de la laptop) + ConsoleClient + TerminalPanel 80 x 24
//     Teclado_Aula (inactivo)            Teclado_Carcasa.fbx + canvas TecladoVirtual_Aula (VirtualKeyboard)
//   y en cada Laptop_PCnn:
//     LaptopStation (node pcN)
//     Pantalla_Terminal                  centro de la pantalla (+Z hacia dentro, Y hacia arriba de la pantalla)
//       Pantalla_Reposo                  imagen ESTATICA del escritorio (hito 6.5; DesktopUI.BuildIdleArt)
//       Pantalla_Clic                    BoxCollider + XRSimpleInteractable (enfocar con el rayo)
//     Pos_Teclado                        donde aparece el teclado virtual (delante, al lado del raton,
//                                        sin tapar la toma de red del puesto)
//
// Hito 6.5: cada Terminal_Aula_N lleva ademas LaptopDesktop (escritorio tipo Packet Tracer: IP Configuration,
// Command Prompt, Terminal). Su UI se construye por codigo al arrancar (nada mas que montar aqui).
//
// Anclaje de la pantalla: se usa el empty ScreenAnchor (corregido en Laptop.fbx el 2026-11-29). Su
// forward apunta HACIA DENTRO de la pantalla (convencion real del FBX) y su "up" sale volteado, asi que
// solo se usa su posicion y su forward; si no cuadra con la malla Pantalla se calcula desde la malla.
// =============================================================================
#if UNITY_EDITOR
using System.Text;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.UI;

public static class AulaTerminalBuilder
{
    const string CarcasaPath = "Assets/Models/Teclado_Carcasa.fbx";
    const float ScreenW = 0.31f, ScreenH = 0.175f;      // zona visible de la pantalla de la laptop
    const float CanvasW = 1000f;
    const float CanvasH = CanvasW * ScreenH / ScreenW;  // 564,5
    const float KbCanvasW = 1000f, KbCanvasH = 345f;    // VirtualKeyboard (0,0005 -> 0,50 x 0,17 m)
    const float LidTiltDeg = 20f;                       // tapa abierta 110 grados

    /// <param name="laptops">indice 1..10 (Laptop_PCnn)</param>
    /// <param name="userDirs">indice 1..10: direccion hacia el usuario (borde de la mesa)</param>
    /// <param name="tomas">indice 1..10: puerto de la toma de la mesa (para no taparla con el teclado)</param>
    /// <param name="laptopPorts">indice 1..10: puerto de la laptop (el teclado va al lado contrario)</param>
    public static void Setup(Transform root, Transform mesa, Transform[] laptops, Vector3[] userDirs,
                             PortSocket[] tomas, PortSocket[] laptopPorts, StringBuilder log)
    {
        EnsureEventSystem(log);

        var mgrGo = new GameObject("Terminales_Aula");
        mgrGo.transform.SetParent(root, false);
        var mgr = mgrGo.AddComponent<LaptopTerminalManager>();

        // ---------------------------------------------- pool de 2 terminales
        mgr.panels = new TerminalPanel[2];
        for (int i = 0; i < mgr.panels.Length; i++) mgr.panels[i] = BuildPanel("Terminal_Aula_" + (i + 1), mgrGo.transform);
        mgr.maxSessions = 2;

        // ---------------------------------------------- teclado compartido
        float kbDepth;
        mgr.keyboardRoot = BuildKeyboard(mgrGo.transform, out mgr.keyboard, out kbDepth, log);
        float kbHalfW = 0.27f;

        // ---------------------------------------------- tablero (para no salir del borde)
        Bounds? table = null;
        var tablero = AulaImportSetup.Find(mesa, "Mesa_Tablero");
        if (tablero != null && tablero.GetComponent<Renderer>() != null) table = tablero.GetComponent<Renderer>().bounds;

        // ---------------------------------------------- estaciones
        int ok = 0;
        for (int n = 1; n < laptops.Length && n <= 10; n++)
        {
            var lap = laptops[n];
            if (lap == null) continue;
            string nn = n.ToString("00");
            Vector3 user = Flat(userDirs[n]);

            // 1) Pantalla
            Vector3 c, normal;
            ScreenPose(lap, user, nn, log, out c, out normal);
            var scr = new GameObject("Pantalla_Terminal").transform;
            scr.SetParent(lap, false);
            Vector3 up = Vector3.ProjectOnPlane(Vector3.up, normal).normalized;
            scr.SetPositionAndRotation(c + normal * 0.003f, Quaternion.LookRotation(-normal, up));

            var idle = BuildIdle(scr, "PC" + nn, "pc" + n);

            var click = new GameObject("Pantalla_Clic");
            click.transform.SetParent(scr, false);
            var box = click.AddComponent<BoxCollider>();
            box.size = new Vector3(ScreenW, ScreenH, 0.01f);
            box.center = new Vector3(0f, 0f, 0.002f);
            click.AddComponent<XRSimpleInteractable>();

            // 2) Teclado: delante de la laptop, desplazado al lado contrario del puerto (lado del raton),
            //    para no tapar la toma de red que esta justo delante del centro de la laptop.
            var lapBase = AulaImportSetup.Find(lap, "Laptop_Base");
            float front = 0.115f;
            if (lapBase != null && lapBase.GetComponent<Renderer>() != null)
                front = MaxAlong(lapBase.GetComponent<Renderer>().bounds, lap.position, user);
            float along = front + 0.012f + kbDepth * 0.5f;
            if (table.HasValue)
            {
                float edge = MaxAlong(table.Value, lap.position, user);
                if (along + kbDepth * 0.5f > edge - 0.005f) along = edge - 0.005f - kbDepth * 0.5f;
            }
            Vector3 side = Vector3.Cross(Vector3.up, -user);                    // derecha del usuario
            if (laptopPorts[n] != null && Vector3.Dot(laptopPorts[n].transform.forward, side) > 0f) side = -side;
            float lateral = kbHalfW + 0.02f;                                     // por defecto
            if (tomas[n] != null)
            {
                Vector3 tl = tomas[n].transform.position - lap.position;
                lateral = Vector3.Dot(tl, side) + 0.045f + kbHalfW;              // borde de la toma + 7 mm
            }
            Vector3 kbPos = lap.position + user * along + side * lateral;
            kbPos.y = table.HasValue ? table.Value.max.y : lap.position.y;
            var kbA = new GameObject("Pos_Teclado").transform;
            kbA.SetParent(lap, false);
            kbA.SetPositionAndRotation(kbPos, Quaternion.LookRotation(user, Vector3.up));

            // 3) Componente
            var st = lap.gameObject.AddComponent<LaptopStation>();
            st.label = "PC" + nn;
            st.node = "pc" + n;
            st.screenAnchor = scr;
            st.keyboardAnchor = kbA;
            st.idleScreen = idle;
            var body = AulaImportSetup.Find(lap, "Laptop_Colision");
            var bodyCol = body != null ? body.GetComponent<Collider>() : null;
            if (bodyCol != null && bodyCol.GetComponent<XRSimpleInteractable>() == null) bodyCol.gameObject.AddComponent<XRSimpleInteractable>();
            st.clickColliders = bodyCol != null ? new Collider[] { box, bodyCol } : new Collider[] { box };
            st.manager = mgr;
            ok++;
            if (n == 1) log.AppendLine($"PC01: pantalla {V(c)} normal {V(normal)}; teclado {V(kbPos)} ({along:0.000} m hacia el usuario, {lateral:0.000} m al lado)");
        }
        log.AppendLine($"Terminales de laptop: {ok} estaciones, pool de {mgr.panels.Length} terminales 80x24 con escritorio (LaptopDesktop), maximo {mgr.maxSessions} sesiones.");
    }

    // ======================================================================
    // Centro y normal (hacia el usuario) de la pantalla: ScreenAnchor validado contra la malla Pantalla.
    static void ScreenPose(Transform lap, Vector3 user, string nn, StringBuilder log, out Vector3 c, out Vector3 normal)
    {
        var mesh = AulaImportSetup.Find(lap, "Pantalla");
        var anchor = AulaImportSetup.Find(lap, "ScreenAnchor");
        Vector3 fallbackN = (user * Mathf.Cos(LidTiltDeg * Mathf.Deg2Rad) + Vector3.up * Mathf.Sin(LidTiltDeg * Mathf.Deg2Rad)).normalized;
        Bounds? b = null;
        if (mesh != null && mesh.GetComponent<Renderer>() != null) b = mesh.GetComponent<Renderer>().bounds;

        c = b.HasValue ? b.Value.center : lap.position + Vector3.up * 0.13f - user * 0.145f;
        normal = fallbackN;
        bool used = false;
        if (anchor != null)
        {
            Vector3 n = -anchor.forward;                         // el forward del empty apunta hacia dentro
            bool dirOk = Vector3.Dot(n, fallbackN) > 0.9f;
            bool posOk = !b.HasValue || Vector3.Distance(anchor.position, b.Value.center) < 0.02f;
            if (dirOk && posOk) { c = anchor.position; normal = n; used = true; }
        }
        if (!used && nn == "01")
            log.AppendLine("AVISO: ScreenAnchor de Laptop.fbx no cuadra con la malla Pantalla: uso el centro de la malla y la tapa a 110 grados.");
        else if (nn == "01") log.AppendLine("ScreenAnchor de Laptop.fbx correcto (posicion y direccion validadas contra la malla Pantalla).");
    }

    static float MaxAlong(Bounds b, Vector3 origin, Vector3 dir)
    {
        float m = float.MinValue;
        Vector3 e = b.extents;
        for (int i = 0; i < 8; i++)
        {
            Vector3 p = b.center + new Vector3((i & 1) == 0 ? -e.x : e.x, (i & 2) == 0 ? -e.y : e.y, (i & 4) == 0 ? -e.z : e.z);
            m = Mathf.Max(m, Vector3.Dot(p - origin, dir));
        }
        return m;
    }

    // ---------------------------------------------------------------- panel 80 x 24
    static TerminalPanel BuildPanel(string name, Transform parent)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        var canvas = go.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        var rt = (RectTransform)go.transform;
        rt.sizeDelta = new Vector2(CanvasW, CanvasH);
        rt.localScale = Vector3.one * (ScreenW / CanvasW);

        var bg = Child("Fondo", go.transform);
        var bgi = bg.gameObject.AddComponent<Image>();
        bgi.color = new Color(0.02f, 0.03f, 0.04f, 1f);
        bgi.raycastTarget = false;
        Stretch(bg, Vector2.zero, Vector2.zero);

        var bar = Child("Barra", go.transform);
        var bari = bar.gameObject.AddComponent<Image>();
        bari.color = new Color(0.10f, 0.14f, 0.20f, 1f);
        bari.raycastTarget = false;
        bar.anchorMin = new Vector2(0f, 1f); bar.anchorMax = new Vector2(1f, 1f); bar.pivot = new Vector2(0.5f, 1f);
        bar.sizeDelta = new Vector2(0f, 34f); bar.anchoredPosition = Vector2.zero;

        var status = Text("Estado", bar, 17f, TextAlignmentOptions.MidlineLeft);
        Stretch(status.rectTransform, new Vector2(12f, 0f), new Vector2(-292f, 0f));   // deja sitio al boton
        status.overflowMode = TextOverflowModes.Ellipsis;
        status.text = "REDES-VR - laptop";

        // Hito 6.3: boton "F3: Terminal > consola sw2" (solo visible con cable de consola conectado).
        // El canvas recibe el rayo XR (TrackedDeviceGraphicRaycaster); el fondo y el texto no bloquean.
        go.AddComponent<TrackedDeviceGraphicRaycaster>();
        var btnRt = Child("Boton_Alternar", bar);
        btnRt.anchorMin = new Vector2(1f, 0.5f); btnRt.anchorMax = new Vector2(1f, 0.5f); btnRt.pivot = new Vector2(1f, 0.5f);
        btnRt.sizeDelta = new Vector2(272f, 28f); btnRt.anchoredPosition = new Vector2(-6f, 0f);
        var btnImg = btnRt.gameObject.AddComponent<Image>();
        btnImg.color = new Color(0.00f, 0.72f, 0.92f, 1f);                  // celeste, como el cable de consola
        var btn = btnRt.gameObject.AddComponent<Button>();
        btn.targetGraphic = btnImg;
        btn.navigation = new Navigation { mode = Navigation.Mode.None };
        var cb = btn.colors; cb.highlightedColor = new Color(0.6f, 0.95f, 1f); cb.pressedColor = new Color(0.0f, 0.45f, 0.6f); btn.colors = cb;
        var btnTxt = Text("Texto", btnRt, 15f, TextAlignmentOptions.Center);
        Stretch(btnTxt.rectTransform, new Vector2(4f, 0f), new Vector2(-4f, 0f));
        btnTxt.color = new Color(0.02f, 0.05f, 0.08f, 1f);
        btnTxt.text = "F3: Terminal > consola";
        btnRt.gameObject.SetActive(false);

        // 24 filas x 17,5 unidades x ~1,19 de interlineado = 500 (hay 565 - 34 - 2x10 = 511)
        var screen = Text("Pantalla", go.transform, 17.5f, TextAlignmentOptions.TopLeft);
        Stretch(screen.rectTransform, new Vector2(14f, 10f), new Vector2(-14f, -42f));

        var client = go.AddComponent<ConsoleClient>();
        var panel = go.AddComponent<TerminalPanel>();
        panel.client = client;
        panel.screenText = screen;
        panel.statusText = status;
        panel.toggleButton = btn;
        panel.toggleLabel = btnTxt;
        panel.node = "pc1";
        panel.cols = 80;
        panel.rows = 24;
        panel.connectOnStart = false;
        panel.focusOnStart = false;
        panel.focusKeyEnters = false;
        panel.unfocusedHint = "(apunta a la pantalla y haz clic para escribir)";
        go.AddComponent<LaptopDesktop>().panel = panel;        // hito 6.5: escritorio tipo Packet Tracer
        canvas.enabled = false;                                // el gestor lo muestra al asignarlo
        return panel;
    }

    // ---------------------------------------------------------------- letrero de reposo
    static GameObject BuildIdle(Transform scr, string label, string node)
    {
        var go = new GameObject("Pantalla_Reposo", typeof(RectTransform));
        go.transform.SetParent(scr, false);
        var canvas = go.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        var rt = (RectTransform)go.transform;
        rt.sizeDelta = new Vector2(CanvasW, CanvasH);
        rt.localScale = Vector3.one * (ScreenW / CanvasW);

        // Hito 6.5: el mismo dibujo que el escritorio real, pero estatico (sin botones ni scripts).
        DesktopUI.BuildIdleArt(go.transform, label);
        return go;
    }

    // ---------------------------------------------------------------- teclado compartido
    static Transform BuildKeyboard(Transform parent, out VirtualKeyboard kb, out float depth, StringBuilder log)
    {
        // Marco local: origen sobre la mesa en el centro del teclado, +Z hacia el usuario, +Y arriba.
        var holder = new GameObject("Teclado_Aula").transform;
        holder.SetParent(parent, false);

        Vector3 keyCenter = new Vector3(0f, 0.022f, 0f);
        Vector3 normal = Vector3.up;
        depth = 0.20f;
        float canvasScale = 0.0005f;

        var asset = AssetDatabase.LoadAssetAtPath<GameObject>(CarcasaPath);
        if (asset != null)
        {
            var car = ((GameObject)PrefabUtility.InstantiatePrefab(asset, holder)).transform;
            car.name = "Teclado_Carcasa";
            car.localPosition = Vector3.zero; car.localRotation = Quaternion.identity;
            var anchor = AulaImportSetup.Find(car, "Anchor_Teclas");

            // Normal de la zona de teclas (forward del empty = hacia dentro). Si no es creible: arriba.
            Vector3 n = anchor != null ? -anchor.forward : Vector3.up;
            if (Vector3.Dot(n, Vector3.up) < 0.9f) { log.AppendLine("AVISO Teclado_Carcasa: Anchor_Teclas con normal rara " + V(n) + "; uso +Y."); n = Vector3.up; }
            // La pendiente baja hacia el frente: el componente horizontal de la normal debe mirar al usuario (+Z).
            Vector3 h = Vector3.ProjectOnPlane(n, Vector3.up);
            if (h.sqrMagnitude > 1e-5f)
                car.localRotation = Quaternion.FromToRotation(h.normalized, Vector3.forward);
            Bounds bb = LocalBounds(car, holder);
            if (bb.size.x < bb.size.z)                       // el lado largo debe ir de izquierda a derecha
            {
                if (h.sqrMagnitude <= 1e-5f) { car.localRotation = Quaternion.Euler(0f, 90f, 0f) * car.localRotation; bb = LocalBounds(car, holder); }
                else log.AppendLine("AVISO Teclado_Carcasa: lado largo en Z tras orientar por la pendiente.");
            }
            car.localPosition = new Vector3(-bb.center.x, -bb.min.y, -bb.center.z);   // apoyada en la mesa, centrada
            bb = LocalBounds(car, holder);
            depth = bb.size.z;

            if (anchor != null) { keyCenter = holder.InverseTransformPoint(anchor.position); normal = holder.InverseTransformDirection(-anchor.forward); }
            else keyCenter = new Vector3(0f, bb.max.y, 0f);
            if (Vector3.Dot(normal, Vector3.up) < 0.9f) normal = Vector3.up;
            canvasScale = Mathf.Min(0.0005f, (bb.size.x - 0.02f) / KbCanvasW);

            foreach (var col in car.GetComponentsInChildren<Collider>(true)) Object.DestroyImmediate(col);   // solo visual: no estorba al rayo
            log.AppendLine($"Teclado_Carcasa: {bb.size.x:0.000} x {bb.size.z:0.000} m, alto {bb.size.y:0.000}; teclas en {V(keyCenter)} normal {V(normal)}; canvas a escala {canvasScale:0.00000}");
        }
        else
        {
            var b = GameObject.CreatePrimitive(PrimitiveType.Cube);
            b.name = "Base";
            b.transform.SetParent(holder, false);
            b.transform.localPosition = new Vector3(0f, 0.01f, 0f);
            b.transform.localScale = new Vector3(0.54f, 0.02f, 0.20f);
            b.GetComponent<Renderer>().sharedMaterial = SwitchSetup.Mat("Teclado_Base", new Color(0.10f, 0.11f, 0.13f), 0.3f, 0.4f);
            Object.DestroyImmediate(b.GetComponent<Collider>());
            keyCenter = new Vector3(0f, 0.02f, 0f);
            log.AppendLine("AVISO: no encontre " + CarcasaPath + "; teclado con base plana.");
        }

        var go = new GameObject("TecladoVirtual_Aula", typeof(RectTransform), typeof(Canvas));
        go.transform.SetParent(holder, false);
        go.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
        var rt = (RectTransform)go.transform;
        rt.sizeDelta = new Vector2(KbCanvasW, KbCanvasH);
        rt.localScale = Vector3.one * canvasScale;
        // Cara de las teclas hacia arriba; la fila de numeros hacia la laptop (-Z local).
        Vector3 topRow = Vector3.ProjectOnPlane(Vector3.back, normal).normalized;
        rt.localRotation = Quaternion.LookRotation(-normal, topRow);
        rt.localPosition = keyCenter + normal * 0.002f;

        var bg = Child("Fondo", go.transform);
        bg.gameObject.AddComponent<Image>().color = new Color(0.03f, 0.04f, 0.06f, 0.95f);   // tambien recibe el rayo
        Stretch(bg, Vector2.zero, Vector2.zero);
        go.AddComponent<TrackedDeviceGraphicRaycaster>();
        kb = go.AddComponent<VirtualKeyboard>();

        holder.gameObject.SetActive(false);                        // el gestor lo muestra al enfocar
        return holder;
    }

    static Bounds LocalBounds(Transform obj, Transform space)
    {
        bool any = false; var b = new Bounds();
        foreach (var r in obj.GetComponentsInChildren<MeshFilter>(true))
        {
            if (r.sharedMesh == null || r.GetComponent<MeshRenderer>() == null) continue;
            var mb = r.sharedMesh.bounds;
            for (int i = 0; i < 8; i++)
            {
                Vector3 p = mb.center + Vector3.Scale(mb.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                Vector3 q = space.InverseTransformPoint(r.transform.TransformPoint(p));
                if (!any) { b = new Bounds(q, Vector3.zero); any = true; } else b.Encapsulate(q);
            }
        }
        return b;
    }

    // ---------------------------------------------------------------- ayudas
    static void EnsureEventSystem(StringBuilder log)
    {
        var es = Object.FindAnyObjectByType<EventSystem>();
        if (es == null)
        {
            var g = new GameObject("EventSystem", typeof(EventSystem));
            g.AddComponent<XRUIInputModule>();
            log.AppendLine("EventSystem creado con XRUIInputModule.");
            return;
        }
        if (es.GetComponent<XRUIInputModule>() != null) return;
        foreach (var m in es.GetComponents<BaseInputModule>()) m.enabled = false;
        es.gameObject.AddComponent<XRUIInputModule>();
        log.AppendLine("XRUIInputModule anadido al EventSystem.");
    }

    static RectTransform Child(string name, Transform parent)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        return (RectTransform)go.transform;
    }

    static void Stretch(RectTransform r, Vector2 offMin, Vector2 offMax)
    {
        r.anchorMin = Vector2.zero; r.anchorMax = Vector2.one; r.offsetMin = offMin; r.offsetMax = offMax;
    }

    static TextMeshProUGUI Text(string name, Transform parent, float size, TextAlignmentOptions align)
    {
        var t = Child(name, parent).gameObject.AddComponent<TextMeshProUGUI>();
        t.fontSize = size;
        t.alignment = align;
        t.color = new Color(0.83f, 0.83f, 0.83f, 1f);
        t.textWrappingMode = TextWrappingModes.NoWrap;
        t.overflowMode = TextOverflowModes.Overflow;
        t.richText = true;
        t.parseCtrlCharacters = false;
        t.raycastTarget = false;
        return t;
    }

    static Vector3 Flat(Vector3 v) { v.y = 0f; return v.sqrMagnitude < 1e-8f ? Vector3.forward : v.normalized; }
    static string V(Vector3 v) => $"({v.x:0.000}; {v.y:0.000}; {v.z:0.000})";
}
#endif
