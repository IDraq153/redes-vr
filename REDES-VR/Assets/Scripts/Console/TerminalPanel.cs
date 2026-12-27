using System.Collections.Generic;
using System.Globalization;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Panel de terminal World-Space de REDES-VR (Fase 3, hito 3.4).
/// Une tres piezas: ConsoleClient (red async) -> TerminalScreen (emulador) -> TextMeshPro (pantalla),
/// y devuelve las teclas al equipo.
///
/// - La red NO se toca en Update(): solo se lee el teclado y se refresca el texto (maximo cada
///   'refreshInterval' segundos y solo si algo cambio; SetText(StringBuilder) no genera basura).
/// - Teclado de PC: la tecla 'focusKey' (F2) captura/suelta el teclado. Mientras esta capturado se
///   pausa el XR Interaction Simulator (si no, escribir 'w' te movera por la sala).
/// - Enter con la conexion cerrada = reconectar.
/// - El teclado virtual para VR usa Send() de esta clase.
/// - Hito 5.4 (varias terminales en la escena: data center + laptops del aula):
///   * se pide al servidor el tamano cols x rows (80 x 24 en las laptops, 100 x 30 en el data center);
///   * F2 lo atiende UNA sola terminal por fotograma: la que esta enfocada (para soltar) o, si no hay
///     ninguna, la primera con 'focusKeyEnters' (la del data center); asi F2 en el aula no te teletransporta;
///   * los eventos de ConsoleClient se enlazan en Awake: un panel reutilizado puede llamar a Open()
///     en el mismo fotograma en que se activa, antes de su Start().
/// - Hito 6.3 (laptop con cable de consola a SW2):
///   * 'title' = lo que muestra la barra en vez del nodo ("pc1 - Command Prompt" / "sw2 - consola");
///   * F3 ('toggleKey', solo la terminal enfocada) y el boton 'toggleButton' llaman a 'toggleKeyOverride'
///     (LaptopTerminalManager alterna pc1 <-> consola del switch). SetToggle() muestra/oculta el boton;
///   * Open(nodo, aviso) escribe un aviso en la pantalla antes de conectar ("Cable de consola desconectado").
/// </summary>
public class TerminalPanel : MonoBehaviour
{
    [Header("Conexion")]
    public ConsoleClient client;
    [Tooltip("Nodo del laboratorio: r1 (vtysh) o sw1 (sh)")]
    public string node = "r1";
    public bool connectOnStart = true;
    [Tooltip("Texto de la barra en vez del nodo (vacio = nodo). Lo fija LaptopTerminalManager.")]
    public string title;

    [Header("Pantalla")]
    public TMP_Text screenText;
    public TMP_Text statusText;
    [Tooltip("Deben coincidir con COLS/ROWS de console_server.py (100 x 30)")]
    public int cols = 100;
    public int rows = 30;
    [Tooltip("Ancho de cada celda como fraccion del tamano de fuente (monoespaciado)")]
    public float charWidthEm = 0.6f;
    [Min(0.02f)] public float refreshInterval = 0.05f;

    [Header("Teclado (PC / simulador)")]
    public Key focusKey = Key.F2;
    public bool focusOnStart = true;
    [Tooltip("Si no hay ninguna terminal enfocada, F2 enfoca esta (true en el data center, false en las laptops)")]
    public bool focusKeyEnters = true;
    [Tooltip("Texto de la barra cuando no se esta escribiendo")]
    public string unfocusedHint = "(apunta y haz clic, o F2, para escribir)";
    /// <summary>Si se asigna (TerminalFocusStation), F2 llama a esto en vez de alternar directamente.</summary>
    public System.Action focusKeyOverride;

    [Header("Alternar equipo (hito 6.3)")]
    [Tooltip("Con la terminal enfocada, alterna p. ej. Command Prompt (pc1) <-> consola de sw2")]
    public Key toggleKey = Key.F3;
    /// <summary>Lo asigna LaptopTerminalManager; null = F3 y el boton no hacen nada.</summary>
    public System.Action toggleKeyOverride;
    [Tooltip("Boton visible en la barra (opcional)")]
    public UnityEngine.UI.Button toggleButton;
    public TMP_Text toggleLabel;
    public bool IsFocused => _focused;

    /// <summary>Hito 6.5: si no es null, las teclas (PC y teclado virtual) van aqui en vez de al equipo
    /// (LaptopDesktop lo pone mientras se ve el escritorio o IP Configuration).</summary>
    public IKeyTarget keyRedirect;
    /// <summary>Terminal que tiene el teclado ahora mismo (null si ninguna).</summary>
    public static TerminalPanel Focused { get; private set; }
    static int s_focusKeyFrame = -1;           // fotograma en que alguien ya atendio F2

    TerminalScreen _screen;
    readonly StringBuilder _sb = new StringBuilder(8192);
    readonly Dictionary<Key, float> _nextRepeat = new Dictionary<Key, float>();
    readonly List<InputAction> _pausedActions = new List<InputAction>();   // acciones del simulador apagadas mientras escribes
    Keyboard _boundKeyboard;
    float _nextRefresh;
    bool _focused;
    bool _closed;
    bool _idle;                // sin cable de consola: Enter no reconecta
    int _focusAtFrame = -1;   // captura diferida al arrancar (ver Start/Update)

    bool _wired;

    void Awake()
    {
        _screen = new TerminalScreen(cols, rows);
        if (client == null) client = GetComponent<ConsoleClient>();
        if (client == null || screenText == null)
        {
            Debug.LogError("[Terminal] Falta asignar 'client' o 'screenText' en TerminalPanel.");
            return;
        }
        client.OnConnected += HandleConnected;
        client.OnText += HandleText;
        client.OnClosed += HandleClosed;
        _wired = true;
        if (toggleButton != null)
        {
            toggleButton.onClick.AddListener(() => toggleKeyOverride?.Invoke());
            toggleButton.gameObject.SetActive(false);
        }
    }

    async void Start()
    {
        if (!_wired) return;
        UpdateStatus();
        // No se captura el teclado en el primer fotograma: el XR Interaction Simulator necesita
        // ejecutar su primer Update para dar altura y seguimiento a la cabeza (HMD). Si se pausa
        // antes, la camara queda a 0 m, el CharacterController se entierra en el piso y caes.
        if (focusOnStart) _focusAtFrame = Time.frameCount + 30;
        if (connectOnStart) await client.ConnectAsync(node, cols, rows);
    }

    void OnDisable()
    {
        SetFocus(false);          // devuelve el control al simulador
        BindKeyboard(null);
    }

    void OnDestroy()
    {
        if (Focused == this) Focused = null;
        if (client == null || !_wired) return;
        client.OnConnected -= HandleConnected;
        client.OnText -= HandleText;
        client.OnClosed -= HandleClosed;
    }

    // ------------------------------------------------------------ API publica

    /// <summary>Abre la consola de otro nodo (limpia la pantalla y reconecta).</summary>
    public void Open(string newNode) => Open(newNode, null);

    /// <summary>Como Open(nodo), pero antes escribe 'notice' en la pantalla (hito 6.3).</summary>
    public async void Open(string newNode, string notice)
    {
        if (!_wired) return;
        node = newNode;
        _closed = false;
        _idle = false;
        _screen.Reset();
        if (!string.IsNullOrEmpty(notice)) _screen.Write("\r\n  *** " + notice + " ***\r\n");
        UpdateStatus();
        await client.ConnectAsync(node, cols, rows);
    }

    /// <summary>Anade un aviso a la pantalla sin cortar la sesion (p. ej. "SW2 esta apagado").</summary>
    public void Notice(string message)
    {
        if (_screen == null) return;
        _screen.Write("\r\n  *** " + message + " ***\r\n");
    }

    /// <summary>Muestra/oculta el boton de alternar y su texto (hito 6.3).</summary>
    public void SetToggle(bool visible, string label)
    {
        if (toggleLabel != null && label != null) toggleLabel.SetText(label);
        if (toggleButton != null && toggleButton.gameObject.activeSelf != visible) toggleButton.gameObject.SetActive(visible);
        UpdateStatus();
    }

    /// <summary>Envia teclas al equipo (la usara tambien el teclado virtual de VR).</summary>
    public void Send(string keys)
    {
        if (keyRedirect != null) { keyRedirect.SendKey(keys); return; }   // hito 6.5: campo de texto activo
        if (_screen != null) { _screen.ScrollToLive(); UpdateStatus(); }   // al escribir se vuelve a la pantalla en vivo
        if (client != null && client.IsConnected) client.Send(keys);
    }

    /// <summary>Corta la consola y muestra un mensaje (p.ej. 'conecta el cable de consola').</summary>
    public void ShowMessage(string message)
    {
        if (client != null) client.Disconnect();
        _closed = false;
        _idle = true;
        _screen.Reset();
        _screen.Write("\r\n  " + message.Replace("\n", "\r\n  ") + "\r\n");
        UpdateStatus();
    }

    /// <summary>Mueve la vista por el historial: lines &gt; 0 = hacia atras (arriba), &lt; 0 = hacia adelante.</summary>
    public void ScrollHistory(int lines)
    {
        if (_screen == null) return;
        _screen.Scroll(lines);
        UpdateStatus();
    }

    public void SetFocus(bool focused)
    {
        if (focused == _focused) return;
        _focused = focused;
        if (focused) Focused = this; else if (Focused == this) Focused = null;
        SetSimulatorsPaused(focused);
        UpdateStatus();
        if (_screen != null) _screen.Touch();
    }

    // ------------------------------------------------------------ eventos de red

    void HandleConnected()
    {
        _closed = false;
        UpdateStatus();
        _screen.Touch();
    }

    void HandleText(string text) => _screen.Write(text);

    void HandleClosed(string why)
    {
        _closed = true;
        _screen.Write("\r\n[conexion cerrada: " + why + "]\r\n[pulsa Enter para reconectar]\r\n");
        UpdateStatus();
    }

    // ------------------------------------------------------------ teclado y pantalla

    void Update()
    {
        if (_screen == null) return;

        if (_focusAtFrame >= 0 && Time.frameCount >= _focusAtFrame)
        {
            _focusAtFrame = -1;
            SetFocus(true);
        }

        var kb = Keyboard.current;
        BindKeyboard(kb);
        if (kb != null)
        {
            if (kb[focusKey].wasPressedThisFrame && s_focusKeyFrame != Time.frameCount)
            {
                // Solo una terminal atiende F2: la enfocada (suelta) o, si no hay ninguna, la que "entra".
                bool mine = _focused || (Focused == null && focusKeyEnters);
                if (mine)
                {
                    s_focusKeyFrame = Time.frameCount;
                    if (focusKeyOverride != null) focusKeyOverride(); else SetFocus(!_focused);
                }
            }
            // F3: solo la terminal enfocada, y solo si alguien lo atiende (laptop con cable de consola).
            // F3 no esta asignada en el XR Interaction Simulator (sus .inputactions no usan teclas F).
            if (_focused && toggleKeyOverride != null && kb[toggleKey].wasPressedThisFrame) toggleKeyOverride();
            if (_focused) HandleSpecialKeys(kb);
        }

        if (screenText != null && _screen.Dirty && Time.unscaledTime >= _nextRefresh) Refresh();
    }

    void BindKeyboard(Keyboard kb)
    {
        if (ReferenceEquals(kb, _boundKeyboard)) return;
        if (_boundKeyboard != null) _boundKeyboard.onTextInput -= OnTextInput;
        _boundKeyboard = kb;
        if (_boundKeyboard != null) _boundKeyboard.onTextInput += OnTextInput;
    }

    // Caracteres imprimibles (respeta distribucion de teclado, mayusculas, acentos...).
    void OnTextInput(char c)
    {
        if (!_focused) return;
        if (c < ' ' || c == '\u007f') return;          // controles: se manejan en HandleSpecialKeys
        Send(c.ToString());
    }

    void HandleSpecialKeys(Keyboard kb)
    {
        if (Pressed(kb, Key.Enter, false) || Pressed(kb, Key.NumpadEnter, false))
        {
            if (keyRedirect != null) Send("\r");                 // hito 6.5: Enter = Aplicar
            else if (_idle) { /* sin cable: nada que enviar */ }
            else if (_closed) Open(node);
            else Send("\r");
        }
        if (Pressed(kb, Key.Backspace, true)) Send("\u007f");
        if (Pressed(kb, Key.Tab, false)) Send("\t");
        if (Pressed(kb, Key.Escape, false)) Send("\u001b");
        if (Pressed(kb, Key.UpArrow, true)) Send("\u001b[A");
        if (Pressed(kb, Key.DownArrow, true)) Send("\u001b[B");
        if (Pressed(kb, Key.RightArrow, true)) Send("\u001b[C");
        if (Pressed(kb, Key.LeftArrow, true)) Send("\u001b[D");
        if (Pressed(kb, Key.Home, false)) Send("\u001b[H");
        if (Pressed(kb, Key.End, false)) Send("\u001b[F");
        if (Pressed(kb, Key.Delete, true)) Send("\u001b[3~");
        if (Pressed(kb, Key.PageUp, true)) ScrollHistory(rows / 2);        // historial hacia arriba
        if (Pressed(kb, Key.PageDown, true)) ScrollHistory(-rows / 2);     // y hacia abajo

        // Ctrl+A..Z -> codigos de control 1..26 (Ctrl+C = cancelar, Ctrl+D = salir, Ctrl+Z...).
        if (kb.ctrlKey.isPressed)
        {
            for (int i = 0; i < 26; i++)
                if (kb[Key.A + i].wasPressedThisFrame) Send(((char)(i + 1)).ToString());
            // Ctrl+Shift+6 = secuencia de escape de IOS (0x1E): aborta ping / traceroute.
            if (kb.shiftKey.isPressed && kb[Key.Digit6].wasPressedThisFrame) Send("\u001e");
        }
    }

    // Pulsacion con repeticion opcional al mantener la tecla (0,4 s de espera y luego cada 0,04 s).
    bool Pressed(Keyboard kb, Key k, bool repeat)
    {
        var key = kb[k];
        if (key.wasPressedThisFrame)
        {
            _nextRepeat[k] = Time.unscaledTime + 0.4f;
            return true;
        }
        if (repeat && key.isPressed && _nextRepeat.TryGetValue(k, out float next) && Time.unscaledTime >= next)
        {
            _nextRepeat[k] = Time.unscaledTime + 0.04f;
            return true;
        }
        return false;
    }

    void Refresh()
    {
        _nextRefresh = Time.unscaledTime + refreshInterval;
        _sb.Clear();
        // <mspace>: fuerza ancho fijo por caracter, para que la rejilla del terminal quede alineada.
        float w = screenText.fontSize * charWidthEm;
        _sb.Append("<mspace=").Append(w.ToString("0.###", CultureInfo.InvariantCulture)).Append('>');
        _screen.Render(_sb, _focused);
        screenText.SetText(_sb);
        _screen.ClearDirty();
    }

    void UpdateStatus()
    {
        if (statusText == null) return;
        string conn = (client != null && client.IsConnected) ? "conectado" : "desconectado";
        string kb = _focused ? "TECLADO CAPTURADO  (" + focusKey + " para soltar)"
                             : unfocusedHint;
        string hist = (_screen != null && _screen.IsScrolled) ? "   [historial: -" + _screen.ScrollOffset + " lineas]" : "";
        string who = string.IsNullOrEmpty(title) ? node : title;
        statusText.SetText((_idle ? "sin cable de consola" : who + "  -  " + conn) + hist + "      " + kb);
    }

    // Mientras escribes se APAGAN LAS ACCIONES de teclado/raton del XR Interaction Simulator
    // (assets "XR Interaction ... Controls"), pero el componente sigue activo: si se desactiva el
    // componente, deja de enviar la pose de la cabeza (HMD) y el XR Origin se cae al vacio.
    void SetSimulatorsPaused(bool pause)
    {
        if (pause)
        {
            _pausedActions.Clear();
            int kept = 0;
            var enabled = new List<InputAction>();
            InputSystem.ListEnabledActions(enabled);
            foreach (var action in enabled)
            {
                var asset = action.actionMap != null ? action.actionMap.asset : null;
                string assetName = asset != null ? asset.name : "";
                if (assetName.Contains("XR Interaction") && assetName.Contains("Controls"))
                {
                    // Las acciones con alguna asignacion de RATON se dejan activas: asi se puede seguir
                    // apuntando y pulsando el teclado virtual con el rayo mientras escribes con el teclado.
                    bool usesMouse = false;
                    foreach (var b in action.bindings)
                        if (b.path != null && b.path.Contains("<Mouse>")) { usesMouse = true; break; }
                    if (usesMouse) { kept++; continue; }
                    action.Disable();
                    _pausedActions.Add(action);
                }
            }
            Debug.Log("[Terminal] Teclado capturado. Acciones del simulador apagadas: " + _pausedActions.Count + " (con raton, activas: " + kept + ")");
        }
        else
        {
            foreach (var action in _pausedActions) action?.Enable();
            _pausedActions.Clear();
        }
    }
}
