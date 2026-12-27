// =============================================================================
// ProyectorAtril.cs  -  REDES-VR (pulido: "Proyector con YouTube", bloque 2)
// Panel de controles del proyector sobre el Atril_Docente (Canvas World-Space 1000 x 810 px).
// Se construye por codigo al arrancar (como LaptopDesktop/VirtualKeyboard) con DesktopUI/DesktopButton:
//   atras, adelante, recargar, play/pausa, volumen -/+, barra de URL + Ir, YouTube, "Buscar CCNA",
//   subir/bajar pagina, encender/apagar y un teclado propio (la barra tambien acepta el teclado del PC).
// Texto en la barra: con punto y sin espacios = direccion; si no, busqueda en YouTube.
// Sin Update(): todo por eventos (botones, Keyboard.onTextInput, ProyectorAula.Cambio).
// =============================================================================
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

[RequireComponent(typeof(Canvas))]
public class ProyectorAtril : MonoBehaviour
{
    public ProyectorAula proyector;
    public const float W = 1000f, H = 810f;

    TextMeshProUGUI _estado, _url, _vol;
    Image _urlBorde;
    DesktopButton _btnEncender;
    readonly StringBuilder _buf = new StringBuilder();
    bool _editando, _selTodo, _tecladoPc;
    bool _construido;

    void Awake()
    {
        if (proyector == null) proyector = FindAnyObjectByType<ProyectorAula>();
        Construir();
    }

    void OnEnable()
    {
        if (proyector != null) proyector.Cambio += Refrescar;
        Refrescar();
    }

    void OnDisable()
    {
        if (proyector != null) proyector.Cambio -= Refrescar;
        Desenfocar();
    }

    // ------------------------------------------------------------------ UI
    void Construir()
    {
        if (_construido) return;
        _construido = true;
        var t = transform;
        var vieja = t.Find("UI");                       // el builder deja un fondo de referencia: se reemplaza
        if (vieja != null) Destroy(vieja.gameObject);
        var ui = DesktopUI.Fill("UI", t).transform;

        DesktopUI.Box("Fondo", ui, 0, 0, W, H, DesktopUI.Bg);
        DesktopUI.Label("Titulo", ui, 24, 14, 300, 52, "PROYECTOR", 34, DesktopUI.Accent, TextAlignmentOptions.MidlineLeft, true);
        _estado = DesktopUI.Label("Estado", ui, 330, 14, 646, 52, "", 24, DesktopUI.Muted, TextAlignmentOptions.MidlineRight);

        Color P = DesktopUI.Panel, T = DesktopUI.Text, A = DesktopUI.Accent, Bg = DesktopUI.Bg;
        float y = 80f, h = 90f;
        B(ui, "Atras", 20, y, 110, h, "<noparse><</noparse>", 46, P, T, () => proyector.Atras());
        B(ui, "Adelante", 140, y, 110, h, ">", 46, P, T, () => proyector.Adelante());
        B(ui, "Recargar", 260, y, 170, h, "Recargar", 28, P, T, () => proyector.Recargar());
        B(ui, "PlayPausa", 440, y, 200, h, "Play / Pausa", 28, A, Bg, () => proyector.PlayPausa());
        B(ui, "VolMenos", 650, y, 100, h, "Vol -", 28, P, T, () => proyector.CambiarVolumen(-0.1f));
        _vol = DesktopUI.Label("Volumen", ui, 752, y, 116, h, "70%", 30, T, TextAlignmentOptions.Center, true);
        B(ui, "VolMas", 870, y, 110, h, "Vol +", 28, P, T, () => proyector.CambiarVolumen(0.1f));

        y = 190f;
        var relleno = DesktopUI.Framed("URL", ui, 20, y, 800, 80, DesktopUI.FieldBg, DesktopUI.Line, 3f, out _urlBorde);
        relleno.gameObject.AddComponent<RectMask2D>();
        _url = DesktopUI.LabelFill("Texto", relleno.transform, "", 26, T, TextAlignmentOptions.MidlineLeft, false, 14f);
        var campo = DesktopUI.Button("Campo_URL", ui, 20, y, 800, 80, null, 0, new Color(1f, 1f, 1f, 0f), T, Enfocar);
        campo.Image.color = new Color(1f, 1f, 1f, 0f);
        B(ui, "Ir", 830, y, 150, 80, "Ir", 32, A, Bg, Enviar);

        y = 290f;
        B(ui, "YouTube", 20, y, 220, 80, "YouTube", 28, P, T, () => { Desenfocar(); proyector.Ir("https://www.youtube.com"); });
        B(ui, "CCNA", 250, y, 250, 80, "Buscar CCNA", 28, P, T, () => { Desenfocar(); proyector.Ir("https://www.youtube.com/results?search_query=CCNA"); });
        B(ui, "Subir", 510, y, 150, 80, "Subir", 28, P, T, () => proyector.Desplazar(-1));
        B(ui, "Bajar", 670, y, 150, 80, "Bajar", 28, P, T, () => proyector.Desplazar(1));
        _btnEncender = B(ui, "Encender", 830, y, 150, 80, "Apagar", 28, P, T, () => proyector.AlternarEncendido());

        // Teclado propio (minusculas, cifras y simbolos de URL).
        string[] filas = { "1234567890-_", "qwertyuiop/:", "asdfghjkl.?=", "zxcvbnm,&%#@" };
        const float ky = 390f, ku = 80f;
        for (int r = 0; r < filas.Length; r++)
            for (int i = 0; i < filas[r].Length; i++)
            {
                char ch = filas[r][i];
                B(ui, "Tecla_" + (int)ch, 20 + i * ku, ky + r * ku, ku - 6, ku - 6, ch.ToString(), 30, P, T, () => Tecla(ch));
            }
        float y5 = ky + 4 * ku;
        B(ui, "Borrar", 20, y5, 200, ku - 6, "Borrar", 26, DesktopUI.Line, T, Borrar);
        B(ui, "Espacio", 226, y5, 394, ku - 6, "Espacio", 26, P, T, () => Tecla(' '));
        B(ui, "PuntoCom", 626, y5, 154, ku - 6, ".com", 26, P, T, () => Texto(".com"));
        B(ui, "Enter", 786, y5, 194, ku - 6, "Enter", 26, A, Bg, Enviar);
    }

    DesktopButton B(Transform p, string n, float x, float y, float w, float h, string txt, float size, Color fill, Color tc, System.Action a)
        => DesktopUI.Button(n, p, x, y, w, h, txt, size, fill, tc, a);

    void Refrescar()
    {
        if (_estado == null || proyector == null) return;
        _estado.text = "<noparse>" + proyector.TextoEstado + "</noparse>";
        _vol.text = Mathf.RoundToInt(proyector.volumen * 100f) + "%";
        if (_editando)
        {
            _url.alignment = TextAlignmentOptions.MidlineRight;
            _url.overflowMode = TextOverflowModes.Overflow;
            _url.text = "<noparse>" + _buf + "</noparse><color=#22C3A6>|</color>";
        }
        else
        {
            _url.alignment = TextAlignmentOptions.MidlineLeft;
            _url.overflowMode = TextOverflowModes.Ellipsis;
            string u = proyector.UrlActual;
            _url.text = string.IsNullOrEmpty(u) ? "<color=#A9B8CC>Escribe una direccion o una busqueda...</color>" : "<noparse>" + u + "</noparse>";
        }
        _urlBorde.color = _editando ? DesktopUI.Accent : DesktopUI.Line;
        _btnEncender.SetText(proyector.PulsarApaga ? "Apagar" : "Encender");
    }

    // ------------------------------------------------------------------ barra de URL
    void Enfocar()
    {
        if (!_editando)
        {
            _editando = true;
            _selTodo = true;                            // el primer caracter reemplaza todo
            _buf.Clear();
            _buf.Append(proyector != null ? proyector.UrlActual : "");
        }
        if (!_tecladoPc && Keyboard.current != null) { Keyboard.current.onTextInput += TeclaPc; _tecladoPc = true; }
        Refrescar();
    }

    void Desenfocar()
    {
        if (_tecladoPc && Keyboard.current != null) Keyboard.current.onTextInput -= TeclaPc;
        _tecladoPc = false;
        if (!_editando) return;
        _editando = false;
        Refrescar();
    }

    void TeclaPc(char c)
    {
        if (c == '\b') Borrar();
        else if (c == '\r' || c == '\n') Enviar();
        else if (c == (char)27) Desenfocar();
        else if (!char.IsControl(c)) Tecla(c);
    }

    void Tecla(char c) => Texto(c.ToString());

    void Texto(string s)
    {
        if (!_editando) Enfocar();
        if (_selTodo) { _buf.Clear(); _selTodo = false; }
        if (_buf.Length < 300) _buf.Append(s);
        Refrescar();
    }

    void Borrar()
    {
        if (!_editando) Enfocar();
        if (_selTodo) { _buf.Clear(); _selTodo = false; }
        else if (_buf.Length > 0) _buf.Length--;
        Refrescar();
    }

    void Enviar()
    {
        string s = _buf.ToString();
        bool habia = _editando && !string.IsNullOrWhiteSpace(s);
        Desenfocar();
        if (habia) proyector.Ir(s);
    }
}
