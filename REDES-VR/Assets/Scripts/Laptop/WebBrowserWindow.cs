// =============================================================================
// WebBrowserWindow.cs  -  REDES-VR (servicios S1: DHCP + DNS + Web)
// Ventana "Web Browser" del escritorio de la laptop (como la de Packet Tracer): barra de URL, boton Ir y
// la pagina en texto enriquecido (TMP). No es un navegador real: el HTML se convierte a texto con
// formato (titulos, parrafos, listas, tablas simples); sin imagenes, CSS ni JavaScript.
//
// - La crea LaptopDesktop por codigo (WebBrowserWindow.Build). Sin Update(): todo por eventos y async.
// - Backend: LabBridge.Backend (ILabBackend) -> POST /pcs/{n}/http -> bridge_api.py ejecuta
//   `wget` DENTRO de la PC: usa su IP, su gateway y su DNS reales (si la PC no tiene DNS,
//   "web.lab" da "Host Name Unresolved"; con la IP, http://192.168.30.10, funciona igual que en PT).
// - Teclado: las teclas que LaptopDesktop le pasa (TerminalPanel.keyRedirect) van a la barra de URL:
//   letras, cifras, . : / - _ ? = & %, Backspace, Enter = Ir. Boton "web.lab" para VR sin teclado.
// - Errores con los textos de PT: "Host Name Unresolved", "Request Timeout", "404 Not Found"...
// =============================================================================
using System;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

public class WebBrowserWindow : MonoBehaviour
{
    const int MaxUrl = 120;
    const string DefaultUrl = "http://";
    const string HomeUrl = "http://web.lab";

    LaptopDesktop _owner;
    TextMeshProUGUI _url, _page, _status;
    Image _urlFrame;
    DesktopButton _go;
    string _value = DefaultUrl;
    bool _busy;

    [Tooltip("Timeout de una pagina (s). bridge_api usa wget -T 5")]
    public float pageTimeout = 12f;

    // ------------------------------------------------------------------ construccion
    public static WebBrowserWindow Build(Transform parent, LaptopDesktop owner)
    {
        var root = DesktopUI.Fill("Ventana_WebBrowser", parent);
        var bg = root.gameObject.AddComponent<Image>();
        bg.color = DesktopUI.Bg;
        bg.raycastTarget = false;
        var w = root.gameObject.AddComponent<WebBrowserWindow>();
        w._owner = owner;
        w.BuildUI(root);
        root.gameObject.SetActive(false);
        return w;
    }

    void BuildUI(Transform root)
    {
        // Barra de titulo (64 px)
        var bar = DesktopUI.Box("BarraTitulo", root, 0f, 0f, DesktopUI.W, 64f, DesktopUI.Bar);
        DesktopUI.Button("BtnVolver", bar.transform, 10f, 8f, 190f, 48f, "<noparse><</noparse> Escritorio", 22f,
                         DesktopUI.Panel, DesktopUI.Text, () => _owner.ShowView(LaptopDesktop.View.Desktop));
        DesktopUI.Label("Titulo", bar.transform, 220f, 0f, 400f, 64f, "Web Browser", 26f, DesktopUI.Text,
                        TextAlignmentOptions.MidlineLeft, true);
        _status = DesktopUI.Label("Estado", bar.transform, 560f, 0f, 425f, 64f, "", 20f, DesktopUI.Muted,
                                  TextAlignmentOptions.MidlineRight);

        // Barra de URL
        DesktopUI.Label("LblUrl", root, 16f, 76f, 64f, 52f, "URL", 22f, DesktopUI.Muted);
        _urlFrame = DesktopUI.Box("CampoUrl", root, 76f, 76f, 594f, 52f, DesktopUI.Accent);
        var field = DesktopUI.Box("Entrada", _urlFrame.transform, 2f, 2f, 590f, 48f, DesktopUI.FieldBg);
        _url = DesktopUI.LabelFill("Valor", field.transform, "", 24f, DesktopUI.Text, TextAlignmentOptions.MidlineLeft);
        _url.margin = new Vector4(12f, 0f, 10f, 0f);
        _go = DesktopUI.Button("BtnIr", root, 680f, 76f, 120f, 52f, "Ir", 24f, DesktopUI.Accent, DesktopUI.Bg,
                               () => _ = GoAsync());
        DesktopUI.Button("BtnInicio", root, 810f, 76f, 174f, 52f, "web.lab", 22f, DesktopUI.Panel, DesktopUI.Text,
                         () => { _value = HomeUrl; Repaint(); _ = GoAsync(); });

        // Pagina
        var frame = DesktopUI.Framed("Pagina", root, 16f, 140f, DesktopUI.W - 32f, 413f,
                                     DesktopUI.Hex("#F4F6F9"), DesktopUI.Line, 2f, out _);
        _page = DesktopUI.LabelFill("Contenido", frame.transform, "", 22f, DesktopUI.Hex("#1D2B36"),
                                    TextAlignmentOptions.TopLeft, false, 0f);
        _page.margin = new Vector4(20f, 14f, 20f, 10f);
        _page.textWrappingMode = TextWrappingModes.Normal;
        _page.overflowMode = TextOverflowModes.Truncate;
        Repaint();
        ShowBlank();
    }

    // ------------------------------------------------------------------ API para LaptopDesktop
    public void Open()
    {
        Repaint();
    }

    /// <summary>Teclas del teclado del PC / teclado virtual: van a la barra de URL.</summary>
    public void HandleKeys(string keys)
    {
        if (string.IsNullOrEmpty(keys) || keys[0] == '\u001b') return;      // flechas, Esc: nada
        if (keys == "\r" || keys == "\n") { _ = GoAsync(); return; }
        if (_busy) return;
        foreach (char c in keys)
        {
            if (c == '\u007f' || c == '\b') { if (_value.Length > 0) _value = _value.Substring(0, _value.Length - 1); }
            else if (c == '\u0015') _value = "";                               // Ctrl+U: borrar la URL
            else if (IsUrlChar(c) && _value.Length < MaxUrl) _value += char.ToLowerInvariant(c);
        }
        Repaint();
    }

    static bool IsUrlChar(char c) =>
        (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || "./:-_?=&%~+".IndexOf(c) >= 0;

    void Repaint()
    {
        if (_url == null) return;
        string caret = _busy ? "" : "<color=" + DesktopUI.HexOf(DesktopUI.Accent) + ">|</color>";
        _url.SetText("<noparse>" + _value + "</noparse>" + caret);
        _go.SetEnabled(!_busy);
        _go.SetText(_busy ? "..." : "Ir");
    }

    void SetStatus(string text, Color color)
    {
        _status.SetText(text ?? "");
        _status.color = color;
    }

    void ShowBlank()
    {
        _page.SetText("<size=120%><b>Web Browser</b></size>\n\nEscribe una URL (p. ej. <b>http://web.lab</b> o " +
                      "<b>http://192.168.30.10</b>) y pulsa <b>Ir</b> o Enter.\n\nLa pagina se pide desde esta PC: " +
                      "necesita IP, gateway y DNS (IP Configuration).");
    }

    // ------------------------------------------------------------------ backend (async)
    bool Gone => this == null || _owner == null || _owner.Token.IsCancellationRequested;

    async Task GoAsync()
    {
        if (_busy) return;
        string url = _value.Trim();
        if (url.Length == 0 || url == "http://") { SetStatus("Escribe una URL.", DesktopUI.Warn); return; }
        if (!url.Contains("://")) url = "http://" + url;
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            SetStatus("Solo http://", DesktopUI.Err);
            return;
        }
        var api = _owner.Backend;
        if (api == null) { SetStatus("No hay LabBridge en la escena.", DesktopUI.Err); return; }
        if (_owner.Station == null || _owner.Station.PcNumber <= 0) return;

        _busy = true;
        _value = url;
        SetStatus("Cargando...", DesktopUI.Warn);
        Repaint();
        try
        {
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(_owner.Token))
            {
                cts.CancelAfter(TimeSpan.FromSeconds(pageTimeout));
                var r = await api.PcHttpGetAsync(_owner.Station.PcNumber, url, cts.Token);
                if (Gone) return;
                if (r.Ok)
                {
                    string title;
                    _page.SetText(HtmlToRich(r.Body ?? "", out title));
                    SetStatus(string.IsNullOrEmpty(title) ? "Listo" : title, DesktopUI.Ok);
                }
                else
                {
                    string e = r.Error ?? "Request Timeout";
                    _page.SetText("<size=130%><b>" + Esc(e) + "</b></size>\n\n<noparse>" + url + "</noparse>");
                    SetStatus(e, DesktopUI.Err);
                }
            }
        }
        catch (Exception e)
        {
            if (Gone) return;
            string t = e is LabBackendException le && le.StatusCode == 0
                ? (le.Message.Contains("timeout") ? "Request Timeout" : "Sin conexion con el laboratorio (bridge_api).")
                : e is OperationCanceledException ? "Request Timeout"
                : e is LabBackendException le2 && !string.IsNullOrEmpty(le2.Detail) ? le2.Detail : e.Message;
            _page.SetText("<size=130%><b>" + Esc(t) + "</b></size>");
            SetStatus(t, DesktopUI.Err);
        }
        finally
        {
            if (!Gone) { _busy = false; Repaint(); }
        }
    }

    // ------------------------------------------------------------------ HTML -> texto TMP
    static readonly Regex Drop = new Regex(@"<(script|style|head)\b[^>]*>.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
    static readonly Regex Title = new Regex(@"<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
    static readonly Regex Tag = new Regex(@"<(/?)([a-zA-Z0-9]+)[^>]*>|<!--.*?-->|<![^>]*>", RegexOptions.Singleline);
    static readonly Regex Spaces = new Regex(@"[ \t\r\n]+");

    /// <summary>Convierte HTML sencillo a texto enriquecido de TMP. Publico para pruebas.</summary>
    public static string HtmlToRich(string html, out string title)
    {
        var tm = Title.Match(html);
        title = tm.Success ? Decode(Spaces.Replace(tm.Groups[1].Value, " ").Trim()) : null;
        html = Drop.Replace(html, "");
        var sb = new StringBuilder(html.Length);
        int pos = 0;
        foreach (Match m in Tag.Matches(html))
        {
            AppendText(sb, html.Substring(pos, m.Index - pos));
            pos = m.Index + m.Length;
            if (!m.Groups[2].Success || m.Groups[2].Value.Length == 0) continue;     // comentario / doctype
            bool close = m.Groups[1].Value == "/";
            switch (m.Groups[2].Value.ToLowerInvariant())
            {
                case "h1": sb.Append(close ? "</b></size>\n" : "\n<size=150%><b>"); break;
                case "h2": sb.Append(close ? "</b></size>\n" : "\n<size=130%><b>"); break;
                case "h3": case "h4": sb.Append(close ? "</b></size>\n" : "\n<size=115%><b>"); break;
                case "b": case "strong": sb.Append(close ? "</b>" : "<b>"); break;
                case "i": case "em": sb.Append(close ? "</i>" : "<i>"); break;
                case "br": sb.Append('\n'); break;
                case "p": case "div": case "ul": case "ol": case "table": case "tr": sb.Append('\n'); break;
                case "li": if (!close) sb.Append("\n  • "); break;
                case "td": case "th": if (close) sb.Append("    "); break;
                case "hr": sb.Append("\n<color=#9AA8B8>----------------------------------------</color>\n"); break;
            }
        }
        AppendText(sb, html.Substring(pos));
        // Lineas: sin espacios al borde y como mucho una linea en blanco seguida
        var lines = sb.ToString().Split('\n');
        var outSb = new StringBuilder(sb.Length);
        int blank = 0;
        foreach (var raw in lines)
        {
            string l = raw.Trim(' ');
            if (l.Length == 0 || l == "<b></b>") { if (outSb.Length > 0 && ++blank == 1) outSb.Append('\n'); continue; }
            blank = 0;
            outSb.Append(l).Append('\n');
        }
        return outSb.ToString().Trim('\n');
    }

    static void AppendText(StringBuilder sb, string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        string t = Spaces.Replace(text, " ");
        if (t == " ") { if (sb.Length > 0 && sb[sb.Length - 1] != '\n' && sb[sb.Length - 1] != ' ') sb.Append(' '); return; }
        sb.Append(Esc(Decode(t)));
    }

    static string Decode(string s) => System.Net.WebUtility.HtmlDecode(s);

    /// <summary>Evita que un '<' del texto se lea como etiqueta de TMP (espacio de ancho cero).</summary>
    static string Esc(string s) => s.Replace("<", "<​");
}
