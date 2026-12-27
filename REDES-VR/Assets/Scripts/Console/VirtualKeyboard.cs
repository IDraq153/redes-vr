using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.UI;

/// <summary>
/// Teclado virtual World-Space para VR (Fase 3, hito 3.6). Va en un Canvas World-Space de 1000 x 345
/// unidades (a escala 0,0005 = 0,50 x 0,17 m). Genera las teclas por codigo en Awake (distribucion
/// US de 5 filas con flechas), se pulsan con el rayo del control (TrackedDeviceGraphicRaycaster +
/// XRUIInputModule) y envian los caracteres con TerminalPanel.Send(). No toca la red ni usa Update().
/// Shift y Ctrl son "de un toque": se pulsan, afectan a la siguiente tecla y se sueltan solos.
/// </summary>
[RequireComponent(typeof(Canvas))]
public class VirtualKeyboard : MonoBehaviour
{
    [Tooltip("TerminalPanel al que se envian las teclas")]
    public TerminalPanel panel;
    public Color keyColor = new Color(0.16f, 0.19f, 0.25f, 1f);
    public Color specialColor = new Color(0.10f, 0.28f, 0.42f, 1f);
    public Color activeColor = new Color(0.85f, 0.55f, 0.10f, 1f);

    const float Unit = 1000f / 15f;     // ancho de una tecla "1" en unidades de canvas
    const float Gap = 3f;

    enum Kind { Char, Shift, Ctrl, Send, Scroll }

    class Key
    {
        public Kind kind;
        public string label, shiftLabel;        // texto visible (normal / con Shift)
        public string send, shiftSend;          // lo que se envia (normal / con Shift)
        public TMP_Text text;
        public Image image;
        public Color baseColor;
        public float width = 1f;
        public bool spacer;
        public int scrollLines;
    }

    readonly List<Key> _keys = new List<Key>();
    bool _shift, _ctrl;

    void Awake()
    {
        if (panel == null) panel = GetComponentInParent<TerminalPanel>();
        if (panel == null) panel = FindAnyObjectByType<TerminalPanel>();

        var canvas = GetComponent<Canvas>();
        if (GetComponent<TrackedDeviceGraphicRaycaster>() == null) gameObject.AddComponent<TrackedDeviceGraphicRaycaster>();
        BuildLayout();
    }

    void Start()
    {
        var canvas = GetComponent<Canvas>();
        if (canvas.worldCamera == null) canvas.worldCamera = Camera.main;
    }

    // ------------------------------------------------------------ distribucion
    void BuildLayout()
    {
        const string ESC = "\u001b";
        float y = 0f;

        // Fila 0
        Row(ref y, new[]
        {
            C("`", "~"), C("1", "!"), C("2", "@"), C("3", "#"), C("4", "$"), C("5", "%"), C("6", "^"),
            C("7", "&"), C("8", "*"), C("9", "("), C("0", ")"), C("-", "_"), C("=", "+"),
            S("Bksp", "\u007f", 2f)
        });
        // Fila 1
        Row(ref y, new[]
        {
            S("Tab", "\t", 1.5f), C("q","Q"), C("w","W"), C("e","E"), C("r","R"), C("t","T"), C("y","Y"),
            C("u","U"), C("i","I"), C("o","O"), C("p","P"), C("[","{"), C("]","}"), C("\\","|", 1.5f)
        });
        // Fila 2
        Row(ref y, new[]
        {
            M(Kind.Ctrl, "Ctrl", 1.75f), C("a","A"), C("s","S"), C("d","D"), C("f","F"), C("g","G"), C("h","H"),
            C("j","J"), C("k","K"), C("l","L"), C(";",":"), C("'","\""), S("Enter", "\r", 2.25f)
        });
        // Fila 3
        Row(ref y, new[]
        {
            M(Kind.Shift, "Shift", 2.25f), C("z","Z"), C("x","X"), C("c","C"), C("v","V"), C("b","B"), C("n","N"),
            C("m","M"), C(",","<"), C(".",">"), C("/","?"), Gapkey(0.75f), S("^", ESC + "[A", 1f)
        });
        // Fila 4
        Row(ref y, new[]
        {
            S("Esc", ESC, 1.25f), S("Space", " ", 7.25f),
            H("PgUp", +15, 1.25f), H("PgDn", -15, 1.25f),
            S("Del", ESC + "[3~", 1f),
            S("<", ESC + "[D", 1f), S("v", ESC + "[B", 1f), S(">", ESC + "[C", 1f)
        });

        RefreshLabels();
    }

    static Key C(string normal, string shifted, float w = 1f) =>
        new Key { kind = Kind.Char, label = normal, shiftLabel = shifted, send = normal, shiftSend = shifted, width = w };
    static Key S(string label, string send, float w) =>
        new Key { kind = Kind.Send, label = label, shiftLabel = label, send = send, shiftSend = send, width = w };
    static Key H(string label, int lines, float w) =>
        new Key { kind = Kind.Scroll, label = label, shiftLabel = label, scrollLines = lines, width = w };
    static Key M(Kind kind, string label, float w) =>
        new Key { kind = kind, label = label, shiftLabel = label, width = w };
    static Key Gapkey(float w) => new Key { kind = Kind.Send, width = w, spacer = true };

    void Row(ref float y, Key[] row)
    {
        float x = 0f;
        foreach (var k in row)
        {
            float w = k.width * Unit;
            if (!k.spacer) CreateButton(k, x, y, w);
            x += w;
        }
        y += Unit;
    }

    void CreateButton(Key k, float x, float y, float w)
    {
        var go = new GameObject("Tecla_" + k.label, typeof(RectTransform), typeof(Image), typeof(Button));
        go.transform.SetParent(transform, false);
        var rt = (RectTransform)go.transform;
        rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0f, 1f);
        rt.anchoredPosition = new Vector2(x + Gap * 0.5f, -(y + Gap * 0.5f));
        rt.sizeDelta = new Vector2(w - Gap, Unit - Gap);

        k.baseColor = (k.kind == Kind.Char) ? keyColor : specialColor;
        k.image = go.GetComponent<Image>();
        k.image.color = k.baseColor;

        var btn = go.GetComponent<Button>();
        btn.targetGraphic = k.image;
        var cb = btn.colors;
        cb.normalColor = Color.white;
        cb.highlightedColor = new Color(1.25f, 1.25f, 1.25f, 1f);
        cb.pressedColor = new Color(0.6f, 0.9f, 1.4f, 1f);
        cb.selectedColor = Color.white;
        btn.colors = cb;
        var key = k;
        btn.onClick.AddListener(() => Press(key));   // VR: gatillo del control (UI Press)

        // Simulador de PC: el clic del raton hace "Grip/Select", que no pulsa botones de UI.
        // Cada tecla es ademas un XRSimpleInteractable: seleccionarla con el rayo tambien la pulsa.
        var box = go.AddComponent<BoxCollider>();      // debe existir antes del interactable
        box.size = new Vector3(w - Gap, Unit - Gap, 10f);
        box.center = new Vector3((w - Gap) * 0.5f, -(Unit - Gap) * 0.5f, 0f);
        var inter = go.AddComponent<XRSimpleInteractable>();
        inter.selectEntered.AddListener(_ => Press(key));

        var tgo = new GameObject("Texto", typeof(RectTransform), typeof(TextMeshProUGUI));
        tgo.transform.SetParent(go.transform, false);
        var trt = (RectTransform)tgo.transform;
        trt.anchorMin = Vector2.zero; trt.anchorMax = Vector2.one;
        trt.offsetMin = trt.offsetMax = Vector2.zero;
        var t = tgo.GetComponent<TextMeshProUGUI>();
        t.alignment = TextAlignmentOptions.Center;
        t.fontSize = k.label != null && k.label.Length > 2 ? 22 : 30;
        t.color = Color.white;
        t.raycastTarget = false;
        t.textWrappingMode = TextWrappingModes.NoWrap;
        t.parseCtrlCharacters = false;
        k.text = t;

        _keys.Add(k);
    }

    // ------------------------------------------------------------ pulsaciones
    void Press(Key k)
    {
        if (k.kind == Kind.Shift) { _shift = !_shift; RefreshLabels(); return; }
        if (k.kind == Kind.Ctrl)  { _ctrl = !_ctrl;   RefreshLabels(); return; }
        if (panel == null) return;
        if (k.kind == Kind.Scroll) { panel.ScrollHistory(k.scrollLines); return; }   // historial: no envia nada al equipo

        string s = _shift ? k.shiftSend : k.send;
        if (_ctrl && k.kind == Kind.Char && s.Length == 1)
        {
            char c = char.ToLowerInvariant(s[0]);
            if (c >= 'a' && c <= 'z') s = ((char)(c - 'a' + 1)).ToString();     // Ctrl+A..Z -> 1..26
        }
        if (_ctrl && k.kind == Kind.Char && k.send == "6") s = "\u001e";   // Ctrl+Shift+6 (escape de IOS)
        panel.Send(s);

        if (_shift || _ctrl) { _shift = false; _ctrl = false; RefreshLabels(); }  // modificadores de un toque
    }

    void RefreshLabels()
    {
        foreach (var k in _keys)
        {
            if (k.text != null)
            {
                string label = _shift ? k.shiftLabel : k.label;
                // '<' en TextMeshPro abriria una etiqueta: se escapa
                k.text.text = label == "<" ? "<noparse><</noparse>" : label;
            }
            bool active = (k.kind == Kind.Shift && _shift) || (k.kind == Kind.Ctrl && _ctrl);
            if (k.image != null) k.image.color = active ? activeColor : k.baseColor;
        }
    }
}
