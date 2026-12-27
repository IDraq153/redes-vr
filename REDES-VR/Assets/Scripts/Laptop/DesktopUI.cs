// =============================================================================
// DesktopUI.cs  -  REDES-VR (Fase 6, hito 6.5)
// Paleta ("LabOS") y fabrica de elementos de UI para el
// escritorio de las laptops. Todo en pixeles de un canvas de 1000 x 565 con origen ARRIBA-IZQUIERDA
// (x hacia la derecha, y hacia abajo), como la maqueta.
//
// La usan LaptopDesktop / IpConfigWindow en tiempo de ejecucion y AulaTerminalBuilder (editor) para
// dibujar la imagen estatica del escritorio en las laptops en reposo (BuildIdleArt): mismo dibujo,
// sin botones ni scripts.
// Todas las fuentes son la TMP por defecto (LiberationSans SDF) con un solo material -> batching.
// =============================================================================
using TMPro;
using UnityEngine;
using UnityEngine.UI;

public static class DesktopUI
{
    public const float W = 1000f, H = 565f;

    public static readonly Color Bg = Hex("#0E1726");
    public static readonly Color Bg2 = Hex("#14233A");
    public static readonly Color Bar = Hex("#0A111C");
    public static readonly Color Panel = Hex("#1B2F4B");
    public static readonly Color PanelHover = Hex("#24406A");
    public static readonly Color Line = Hex("#2E4A72");
    public static readonly Color Text = Hex("#F2F6FA");
    public static readonly Color Muted = Hex("#A9B8CC");
    public static readonly Color Accent = Hex("#22C3A6");
    public static readonly Color AccentDark = Hex("#0F7F6C");
    public static readonly Color Ok = Hex("#4CD07D");
    public static readonly Color Warn = Hex("#F4B740");
    public static readonly Color Err = Hex("#FF6B5E");
    public static readonly Color Off = Hex("#5B6778");
    public static readonly Color OffText = Hex("#8A96A8");
    public static readonly Color TermFg = Hex("#D7F5E4");
    public static readonly Color ConsoleFg = Hex("#FFD58A");
    public static readonly Color FieldBg = Hex("#0B1420");

    public static Color Hex(string h) => ColorUtility.TryParseHtmlString(h, out var c) ? c : Color.magenta;
    public static string HexOf(Color c) => "#" + ColorUtility.ToHtmlStringRGB(c);

    // ------------------------------------------------------------------ fabrica
    /// <summary>RectTransform con pivote y ancla arriba-izquierda en (x, y) px, tamano w x h.</summary>
    public static RectTransform Rect(string name, Transform parent, float x, float y, float w, float h)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        var rt = (RectTransform)go.transform;
        rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0f, 1f);
        rt.anchoredPosition = new Vector2(x, -y);
        rt.sizeDelta = new Vector2(w, h);
        return rt;
    }

    /// <summary>Hijo que ocupa todo el padre (con margenes).</summary>
    public static RectTransform Fill(string name, Transform parent, float margin = 0f)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        var rt = (RectTransform)go.transform;
        rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
        rt.offsetMin = new Vector2(margin, margin); rt.offsetMax = new Vector2(-margin, -margin);
        return rt;
    }

    public static Image Box(string name, Transform parent, float x, float y, float w, float h, Color color)
    {
        var img = Rect(name, parent, x, y, w, h).gameObject.AddComponent<Image>();
        img.color = color;
        img.raycastTarget = false;
        return img;
    }

    /// <summary>Caja con borde de 'border' px (dos Image: borde detras, relleno delante).</summary>
    public static Image Framed(string name, Transform parent, float x, float y, float w, float h,
                               Color fill, Color border, float borderPx, out Image frame)
    {
        frame = Box(name, parent, x, y, w, h, border);
        var inner = Fill("Relleno", frame.transform, borderPx).gameObject.AddComponent<Image>();
        inner.color = fill;
        inner.raycastTarget = false;
        return inner;
    }

    public static TextMeshProUGUI Label(string name, Transform parent, float x, float y, float w, float h,
                                        string text, float size, Color color,
                                        TextAlignmentOptions align = TextAlignmentOptions.MidlineLeft, bool bold = false)
    {
        var t = Rect(name, parent, x, y, w, h).gameObject.AddComponent<TextMeshProUGUI>();
        Style(t, text, size, color, align, bold);
        return t;
    }

    public static TextMeshProUGUI LabelFill(string name, Transform parent, string text, float size, Color color,
                                            TextAlignmentOptions align, bool bold = false, float margin = 0f)
    {
        var t = Fill(name, parent, margin).gameObject.AddComponent<TextMeshProUGUI>();
        Style(t, text, size, color, align, bold);
        return t;
    }

    static void Style(TextMeshProUGUI t, string text, float size, Color color, TextAlignmentOptions align, bool bold)
    {
        t.text = text;
        t.fontSize = size;
        t.color = color;
        t.alignment = align;
        t.fontStyle = bold ? FontStyles.Bold : FontStyles.Normal;
        t.textWrappingMode = TextWrappingModes.NoWrap;
        t.overflowMode = TextOverflowModes.Ellipsis;
        t.richText = true;
        t.raycastTarget = false;
    }

    /// <summary>Boton grande para el rayo XR y para el clic del simulador (ver DesktopButton).</summary>
    public static DesktopButton Button(string name, Transform parent, float x, float y, float w, float h,
                                       string text, float size, Color fill, Color textColor, System.Action onClick)
    {
        var rt = Rect(name, parent, x, y, w, h);
        var b = rt.gameObject.AddComponent<DesktopButton>();
        b.Init(fill, textColor, text, size, onClick);
        return b;
    }

    // ------------------------------------------------------------------ escritorio
    // Rejilla de apps: 5 columnas, celda 168 x 200, separacion 26, arriba 96.
    public const float TileW = 168f, TileH = 200f, TileGap = 26f, TileTop = 96f;
    public static float TileX(int i) => (W - (5f * TileW + 4f * TileGap)) * 0.5f + i * (TileW + TileGap);

    public static readonly string[] AppGlyph = { "IP", ">_", "CON", "www", "@" };
    public static readonly string[] AppName = { "IP Configuration", "Command Prompt", "Terminal (consola)", "Web Browser", "Email" };

    /// <summary>Contenido de una tile (icono + nombre + badge) dentro de 'tile' (168 x 200).</summary>
    public static TextMeshProUGUI TileContent(Transform tile, int app, bool enabled, string badge)
    {
        Color main = enabled ? Accent : OffText;
        Color txt = enabled ? Text : OffText;
        var icon = Framed("Icono", tile, 48f, 26f, 72f, 72f, enabled ? Bg2 : Off, main, 3f, out _);
        var g = LabelFill("Glifo", icon.transform, AppGlyph[app], app == 2 || app == 3 ? 22f : 30f, main,
                          TextAlignmentOptions.Center, true);
        g.overflowMode = TextOverflowModes.Overflow;
        var n = Label("Nombre", tile, 6f, 110f, TileW - 12f, 56f, AppName[app], 22f, txt, TextAlignmentOptions.Center, true);
        n.textWrappingMode = TextWrappingModes.Normal;
        n.overflowMode = TextOverflowModes.Overflow;
        return Label("Badge", tile, 6f, 166f, TileW - 12f, 26f, badge ?? "", 18f, enabled ? Muted : OffText,
                     TextAlignmentOptions.Center);
    }

    /// <summary>Barra de estado superior (56 px). Devuelve los textos que se actualizan.</summary>
    public static void StatusBar(Transform root, string host, out TextMeshProUGUI hostText, out Image netLed,
                                 out TextMeshProUGUI netText, out TextMeshProUGUI ipText,
                                 out Image conLed, out TextMeshProUGUI conText)
    {
        var bar = Box("BarraEstado", root, 0f, 0f, W, 56f, Bar);
        hostText = Label("Host", bar.transform, 18f, 0f, 110f, 56f, host, 24f, Text, TextAlignmentOptions.MidlineLeft, true);
        netLed = Box("LedRed", bar.transform, 136f, 20f, 16f, 16f, Off);
        netText = Label("Red", bar.transform, 160f, 0f, 250f, 56f, "Red: ...", 22f, Muted);
        ipText = Label("IpActual", bar.transform, 412f, 0f, 250f, 56f, "", 22f, Text);
        conLed = Box("LedConsola", bar.transform, 676f, 20f, 16f, 16f, Off);
        conText = Label("Consola", bar.transform, 700f, 0f, 290f, 56f, "Consola: sin cable", 22f, Muted);
    }

    /// <summary>Imagen ESTATICA del escritorio para las laptops en reposo (sin botones ni scripts).
    /// La llama AulaTerminalBuilder dentro del canvas "Pantalla_Reposo".</summary>
    public static void BuildIdleArt(Transform canvasRoot, string host)
    {
        var bg = Fill("Fondo", canvasRoot).gameObject.AddComponent<Image>();
        bg.color = Bg;
        bg.raycastTarget = false;
        StatusBar(canvasRoot, host, out _, out _, out var net, out _, out _, out _);
        net.text = "Red: -";
        for (int i = 0; i < 5; i++)
        {
            bool on = i < 4;                                   // servicios S1: Web Browser activo
            var tile = Framed("App_" + i, canvasRoot, TileX(i), TileTop, TileW, TileH, on ? Panel : Bg2, on ? Line : Off, 3f, out _);
            TileContent(tile.transform, i, on, i >= 4 ? "mas adelante" : "");
        }
        Label("Ayuda", canvasRoot, 0f, 330f, W, 120f,
              "<size=40><b>" + host + "</b></size>\nApunta a la pantalla y pulsa el gatillo (clic) para usarla",
              24f, Muted, TextAlignmentOptions.Center).textWrappingMode = TextWrappingModes.Normal;
    }
}
