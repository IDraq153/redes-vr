// =============================================================================
// LaptopDesktop.cs  -  REDES-VR (Fase 6, hito 6.5)
// Escritorio tipo Packet Tracer ("Desktop") en la pantalla de las laptops del aula.
//
// Va en el MISMO objeto que cada TerminalPanel del pool (Terminal_Aula_1/2, canvas 1000 x 565):
// LaptopTerminalManager sigue moviendo/ampliando/enfocando ese objeto como en la 5.4, y aqui se decide
// que se ve en el:
//
//   Escritorio      barra de estado (host, LED de red + IP, LED de consola) y 5 apps:
//                   IP Configuration | Command Prompt | Terminal (solo con cable de consola) |
//                   Web Browser (servicios S1: WebBrowserWindow, POST /pcs/{n}/http) y Email (en gris)
//   IP Configuration  ventana IpConfigWindow (GET/POST /pcs/{n}/ipconfig)
//   Command Prompt  el TerminalPanel del par contra "pcN 80 24" (console_server -> pc_cmd.PCSession)
//   Terminal        el MISMO TerminalPanel contra el equipo al otro lado del cable de consola
//                   (LaptopConsoleLink del 6.3/6.4: sw2 o ra1), texto ambar. F3 alterna Cmd <-> Terminal.
//
// - Una sesion TCP por par: Cmd y Terminal comparten el TerminalPanel (cambiar de una a otra reconecta).
//   Volver al escritorio NO corta la sesion: sigue viva hasta que el gestor recicla el panel.
// - Teclado: en Escritorio / IP Configuration, TerminalPanel.keyRedirect = this (las teclas van al
//   campo activo); en Cmd / Terminal, null (van al equipo como siempre). Esc no navega: se vuelve
//   con el boton "< Escritorio".
// - La UI se construye por codigo la primera vez que se usa (como VirtualKeyboard): nada que montar
//   en el Inspector salvo este componente (lo anade AulaTerminalBuilder).
// - Rendimiento: sin Update(). El LED de red se lee con un GET async al asignar/enfocar la laptop, al
//   aplicar IP y, con retardo, cuando cambia algun cable (eventos PortSocket / PassiveLink).
//   Un solo canvas (el del TerminalPanel) con su TrackedDeviceGraphicRaycaster; desactivado en reposo.
// =============================================================================
using System;
using System.Threading;
using System.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

[RequireComponent(typeof(TerminalPanel))]
public class LaptopDesktop : MonoBehaviour, IKeyTarget
{
    public enum View { Desktop = 0, IpConfig = 1, Cmd = 2, Terminal = 3, Web = 4 }

    public TerminalPanel panel;

    [Header("Tiempos (s)")]
    [Tooltip("Espera tras un cambio de cable antes de releer el estado de red (LabBridge crea el enlace)")]
    [Min(0.2f)] public float netRefreshDelay = 1.5f;
    [Min(0.5f)] public float avisoSeconds = 2.2f;
    [Min(1f)] public float requestTimeout = 4f;
    [Tooltip("DHCP (udhcpc hasta ~8 s por el relay). Nunca mas que LabBridge.timeoutSeconds (HttpClient)")]
    [Min(2f)] public float dhcpTimeout = 20f;          // servicios S1: relay + ping de dnsmasq (udhcpc -t 4 -T 2)

    public LaptopStation Station => _st;
    public View Current => _view;
    /// <summary>Se cancela al liberar la laptop (o al destruir el objeto).</summary>
    public CancellationToken Token => _cts != null ? _cts.Token : destroyCancellationToken;
    public ILabBackend Backend
    {
        get
        {
            if (_bridge == null) _bridge = FindAnyObjectByType<LabBridge>();
            return _bridge != null ? _bridge.Backend : null;
        }
    }

    bool _built, _visible = true;
    RectTransform _ui;
    GameObject _desk, _termBar, _avisoGo;
    IpConfigWindow _ip;
    WebBrowserWindow _web;
    TextMeshProUGUI _host, _net, _ipText, _con, _aviso, _termTitle;
    Image _netLed, _conLed;
    readonly DesktopButton[] _tiles = new DesktopButton[5];
    readonly TextMeshProUGUI[] _badges = new TextMeshProUGUI[5];
    LaptopStation _st;
    View _view;
    CancellationTokenSource _cts, _netCts;
    LabBridge _bridge;
    int _avisoId;
    EnergiaRest _power;                  // solo lectura: GET /devices/{nodo}/power
    string _powerNode, _powerState;      // equipo al otro lado de la consola y su estado si no esta encendido

    // ------------------------------------------------------------------ ciclo de vida
    void Awake() => EnsureBuilt();

    void OnEnable()
    {
        PortSocket.OnCableConnected += OnCableEvent;
        PortSocket.OnCableDisconnected += OnCableEvent;
        PassiveLink.Changed += OnTopologyChanged;
    }

    void OnDisable()
    {
        PortSocket.OnCableConnected -= OnCableEvent;
        PortSocket.OnCableDisconnected -= OnCableEvent;
        PassiveLink.Changed -= OnTopologyChanged;
    }

    void OnDestroy()
    {
        _power?.Dispose();
        _cts?.Cancel(); _cts?.Dispose();
        _netCts?.Cancel(); _netCts?.Dispose();
    }

    // ------------------------------------------------------------------ API (LaptopTerminalManager)
    /// <summary>El gestor asigno este panel a una laptop: escritorio de esa PC, en su ultima ventana.</summary>
    public void Bind(LaptopStation st)
    {
        EnsureBuilt();
        if (st == null) return;
        ResetToken();
        _st = st;
        _host.SetText(st.label);
        UpdateNet(null);
        UpdateConsole();
        var v = (View)st.LastWindow;
        if (v == View.Terminal && !st.HasConsole) v = View.Desktop;
        ShowView(v);
        _ = RefreshNetAsync(0f);
    }

    /// <summary>El gestor recicla el panel: corta la sesion y olvida la laptop.</summary>
    public void Unbind()
    {
        _cts?.Cancel();
        _netCts?.Cancel();
        if (panel != null)
        {
            if (panel.client != null) panel.client.Disconnect();
            panel.keyRedirect = null;
        }
        _st = null;
        if (_built) ShowPages(View.Desktop);
    }

    /// <summary>La laptop recibe el foco (clic): reabre la sesion si se cerro y relee el LED de red.</summary>
    public void OnFocus()
    {
        EnsureBuilt();
        if (_st == null) return;
        bool term = _view == View.Cmd || _view == View.Terminal;
        if (term && panel.client != null && !panel.client.IsBusy) OpenTerminal(_view);
        if (!term) panel.keyRedirect = this;
        UpdateConsole();                                   // relee tambien si el equipo esta apagado
        _ = RefreshNetAsync(0f);
    }

    public void SetVisible(bool on)
    {
        _visible = on;
        if (_built && _ui.gameObject.activeSelf != on) _ui.gameObject.SetActive(on);
    }

    /// <summary>F3: alterna Command Prompt <-> Terminal (si hay cable de consola).</summary>
    public void ToggleTerminal()
    {
        if (_st == null) return;
        if (_view == View.Terminal) ShowView(View.Cmd);
        else if (_st.HasConsole) ShowView(View.Terminal);
        else { ShowView(View.Desktop); Aviso(NoCableText(), 5f); }
    }

    /// <summary>LaptopStation conecto o quito el cable de consola.</summary>
    public void OnConsoleChanged()
    {
        if (!_built || _st == null) return;
        UpdateConsole();
        if (_view != View.Terminal)
        {
            // La consola que quedo abierta detras de otra ventana tambien se cierra al sacar el cable.
            if (!_st.HasConsole && panel.client != null && panel.node != _st.node) panel.client.Disconnect();
            return;
        }
        if (!_st.HasConsole)
            panel.ShowMessage("Cable de consola desconectado.\n" + NoCableText() + "\nPara volver al escritorio: boton \"< Escritorio\".");
        else if (_visible) OpenTerminal(View.Terminal);    // enchufado otra vez (o en otro equipo)
    }

    /// <summary>Aviso corto en la pantalla (lo usa el gestor de terminales).</summary>
    public void Warn(string text)
    {
        if (_st == null) return;
        if (_view == View.Cmd || _view == View.Terminal) { panel.Notice(text); return; }
        if (_view != View.Desktop) ShowView(View.Desktop);
        Aviso(text, 6f);
    }

    // Que falta para tener consola; si algun CON ya esta ocupado por otra laptop, se dice cual.
    string NoCableText()
    {
        const string text = "Conecta el cable de consola al puerto CON del equipo";
        var mine = _st != null ? _st.consolePort : null;
        if (mine != null && mine.ConnectedPlug != null) return text + " (falta el otro extremo)";
        string used = "";
        foreach (var dev in PortSocket.All)
        {
            if (dev.portName != "CON" || dev.ConnectedPlug == null || ConectorVisual.EsPuertoUsb(dev)) continue;
            foreach (var p in PortSocket.All)
                if (p != dev && p.portName == "CON" && p.ConnectedPlug != null && ConectorVisual.EsPuertoUsb(p) &&
                    p.ConnectedPlug.cableId == dev.ConnectedPlug.cableId)
                    used += (used.Length > 0 ? ", " : "") + dev.deviceId + " (" + p.deviceId + ")";
        }
        return used.Length > 0 ? text + "\nEn uso: " + used
                               : text + "\nEl otro extremo va en el puerto USB, a la derecha de la laptop";
    }

    /// <summary>Cambia de ventana (lo usan las tiles y los botones de volver).</summary>
    public void ShowView(View v)
    {
        EnsureBuilt();
        if (_st == null) { ShowPages(View.Desktop); return; }
        if (v == View.Terminal && !_st.HasConsole)
        {
            Aviso(NoCableText(), 5f);
            return;
        }
        _st.LastWindow = (int)v;
        ShowPages(v);
        if (v == View.IpConfig) _ip.Open();
        else if (v == View.Web) _web.Open();
        else if (v == View.Cmd || v == View.Terminal) OpenTerminal(v);
        else UpdateConsole();
    }

    /// <summary>IKeyTarget: teclas mientras se ve el escritorio o IP Configuration.</summary>
    public void SendKey(string keys)
    {
        if (_view == View.IpConfig && _ip != null) _ip.HandleKeys(keys);
        else if (_view == View.Web && _web != null) _web.HandleKeys(keys);
    }

    /// <summary>Actualiza la barra de estado con una configuracion leida (null = desconocida).</summary>
    public void UpdateNet(PcIpConfig c)
    {
        if (!_built) return;
        if (c == null)
        {
            _netLed.color = DesktopUI.Off;
            _net.SetText("Red: ...");
            _net.color = DesktopUI.Muted;
            _ipText.SetText("");
            return;
        }
        _netLed.color = c.Connected ? DesktopUI.Ok : DesktopUI.Err;
        _net.SetText(c.Connected ? "Red conectada" : "Sin cable de red");
        _net.color = c.Connected ? DesktopUI.Text : DesktopUI.Err;
        _ipText.SetText(c.Ip != null ? c.Ip + "/" + c.Prefix + (c.Dhcp ? "  (DHCP)" : "")
                                     : (c.Dhcp ? "DHCP: sin IP" : "sin IP"));
        if (_ip != null) _ip.SetCable(c.Connected);
    }

    // ------------------------------------------------------------------ vistas
    void ShowPages(View v)
    {
        _view = v;
        bool term = v == View.Cmd || v == View.Terminal;
        _desk.SetActive(v == View.Desktop);
        _ip.gameObject.SetActive(v == View.IpConfig);
        _web.gameObject.SetActive(v == View.Web);
        _termBar.SetActive(term);
        if (panel.screenText != null) panel.screenText.gameObject.SetActive(term);
        panel.keyRedirect = term ? null : this;
        if (!term) _avisoGo.SetActive(false);
    }

    void OpenTerminal(View v)
    {
        string node = v == View.Cmd ? _st.node : _st.ConsoleNode;
        if (string.IsNullOrEmpty(node)) return;
        panel.title = v == View.Cmd ? _st.label + " - Command Prompt (" + node + ")"
                                    : "Terminal - " + node.ToUpperInvariant() + " (consola 9600 8N1)";
        if (panel.screenText != null) panel.screenText.color = v == View.Cmd ? DesktopUI.TermFg : DesktopUI.ConsoleFg;
        bool alive = panel.client != null && panel.client.IsBusy && panel.node == node;
        if (alive) panel.SetToggle(false, null);           // solo refresca la barra
        else panel.Open(node);                              // async: ConsoleClient manda "pcN 80 24"
        if (v == View.Terminal) UpdateConsole();           // si esta apagado, se dice en la pantalla
    }

    void UpdateConsole()
    {
        if (!_built) return;
        PaintConsole();
        if (_st != null && _st.HasConsole) _ = RefreshPowerAsync(_st.ConsoleNode);
    }

    void PaintConsole()
    {
        bool has = _st != null && _st.HasConsole;
        string state = has && _powerNode == _st.ConsoleNode ? _powerState : null;
        _conLed.color = !has ? DesktopUI.Off : state != null ? DesktopUI.Warn : DesktopUI.Ok;
        _con.SetText(has ? "Consola: " + _st.ConsoleNode.ToUpperInvariant() + (state != null ? " (" + state + ")" : "")
                         : (_st != null && _st.consolePort != null ? "Consola: sin cable" : "Consola: sin puerto"));
        _con.color = has ? DesktopUI.Text : DesktopUI.Muted;
        SetTile(2, has, has ? "> " + _st.ConsoleNode.ToUpperInvariant() + (state != null ? " " + state : "") : "sin cable");
    }

    // Pregunta al laboratorio (async) si el equipo de la consola tiene corriente. La sesion se abre igual:
    // console_server la deja muda y muestra el arranque al encenderlo.
    async Task RefreshPowerAsync(string node)
    {
        var token = Token;
        var st = _st;
        try
        {
            string state = null;
            var local = LocalPower(node);
            if (local != null)
                state = local.Actual == EnergiaEquipo.Estado.Encendido ? null
                      : local.Actual == EnergiaEquipo.Estado.Encendiendo ? "arrancando" : "apagado";
            else
            {
                if (_bridge == null) _bridge = FindAnyObjectByType<LabBridge>();
                if (_bridge == null) return;
                _power ??= new EnergiaRest(_bridge.baseUrl, requestTimeout);
                var info = await _power.Leer(node, token);
                state = info.Power == "off" ? "apagado" : info.Power == "booting" ? "arrancando" : null;
            }
            if (this == null || token.IsCancellationRequested || st != _st || st.ConsoleNode != node) return;
            bool changed = _powerNode != node || _powerState != state;
            _powerNode = node;
            _powerState = state;
            PaintConsole();
            if (state != null && _view == View.Terminal && (changed || panel.node == node))
                panel.Notice(node.ToUpperInvariant() + (state == "apagado" ? " esta apagado: enciendelo para usar la consola" : " esta arrancando"));
        }
        catch (OperationCanceledException) { }
        catch (EnergiaError) { }                            // sin laboratorio: lo dira la propia consola
    }

    static EnergiaEquipo LocalPower(string node)
    {
        foreach (var e in EquipoMontable.Todos)
            if (string.Equals(e.DeviceId, node, StringComparison.OrdinalIgnoreCase)) return e.GetComponent<EnergiaEquipo>();
        return null;
    }

    void SetTile(int i, bool on, string badge)
    {
        var t = _tiles[i];
        t.SetEnabled(on);
        _badges[i].SetText(badge ?? "");
        _badges[i].color = on ? DesktopUI.Muted : DesktopUI.OffText;
        var icon = t.transform.Find("Icono");
        if (icon != null)
        {
            icon.GetComponent<Image>().color = on ? DesktopUI.Accent : DesktopUI.OffText;
            var fill = icon.Find("Relleno");
            if (fill != null)
            {
                fill.GetComponent<Image>().color = on ? DesktopUI.Bg2 : DesktopUI.Off;
                var g = fill.Find("Glifo");
                if (g != null) g.GetComponent<TextMeshProUGUI>().color = on ? DesktopUI.Accent : DesktopUI.OffText;
            }
        }
        var n = t.transform.Find("Nombre");
        if (n != null) n.GetComponent<TextMeshProUGUI>().color = on ? DesktopUI.Text : DesktopUI.OffText;
    }

    async void Aviso(string text, float seconds = 0f)
    {
        if (!_built) return;
        int id = ++_avisoId;
        _aviso.SetText(text);
        _avisoGo.SetActive(_view == View.Desktop);
        try { await Awaitable.WaitForSecondsAsync(seconds > 0f ? seconds : avisoSeconds, destroyCancellationToken); }
        catch (OperationCanceledException) { return; }
        if (this != null && id == _avisoId) _avisoGo.SetActive(false);
    }

    // ------------------------------------------------------------------ estado de red (async)
    void OnCableEvent(PortSocket port, CableConnector plug) => OnTopologyChanged();

    void OnTopologyChanged()
    {
        if (_st != null && _built) _ = RefreshNetAsync(netRefreshDelay);
    }

    async Task RefreshNetAsync(float delay)
    {
        _netCts?.Cancel();
        _netCts?.Dispose();
        _netCts = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var token = _netCts.Token;
        var st = _st;
        try
        {
            // Dos lecturas tras un cambio de cable: LabBridge puede tardar en crear el veth.
            for (int pass = 0; pass < (delay > 0f ? 2 : 1); pass++)
            {
                if (delay > 0f) await Task.Delay(TimeSpan.FromSeconds(pass == 0 ? delay : 2.5f), token);
                var api = Backend;
                if (api == null || st == null || st.PcNumber <= 0) return;
                using (var t = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    t.CancelAfter(TimeSpan.FromSeconds(requestTimeout));
                    var c = await api.GetPcIpConfigAsync(st.PcNumber, t.Token);
                    if (this == null || token.IsCancellationRequested || st != _st) return;
                    UpdateNet(c);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (LabBackendException e)
        {
            if (this == null || token.IsCancellationRequested || st != _st) return;
            _netLed.color = DesktopUI.Off;
            _net.SetText(e.StatusCode == 0 ? "Red: sin laboratorio" : "Red: error " + e.StatusCode);
            _net.color = DesktopUI.Warn;
        }
    }

    void ResetToken()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = CancellationTokenSource.CreateLinkedTokenSource(destroyCancellationToken);
    }

    // ------------------------------------------------------------------ construccion
    void EnsureBuilt()
    {
        if (_built) return;
        if (panel == null) panel = GetComponent<TerminalPanel>();
        if (panel == null) return;

        // La barra propia del TerminalPanel (5.4/6.3) se sustituye por la de la ventana Cmd/Terminal.
        var oldBar = transform.Find("Barra");
        if (oldBar != null) oldBar.gameObject.SetActive(false);
        if (panel.screenText != null)
        {
            var srt = panel.screenText.rectTransform;          // 24 filas x ~20,8 = 500 px bajo una barra de 52
            srt.offsetMin = new Vector2(14f, 4f);
            srt.offsetMax = new Vector2(-14f, -58f);
        }

        _ui = DesktopUI.Fill("Escritorio_UI", transform);
        _ui.SetAsLastSibling();

        // --- escritorio
        var desk = DesktopUI.Fill("Escritorio", _ui);
        _desk = desk.gameObject;
        var bg = _desk.AddComponent<Image>();
        bg.color = DesktopUI.Bg;
        bg.raycastTarget = false;
        DesktopUI.StatusBar(desk, "PC", out _host, out _netLed, out _net, out _ipText, out _conLed, out _con);
        for (int i = 0; i < 5; i++)
        {
            int app = i;
            var tile = DesktopUI.Button("App_" + DesktopUI.AppName[i].Replace(" ", ""), desk, DesktopUI.TileX(i),
                                        DesktopUI.TileTop, DesktopUI.TileW, DesktopUI.TileH, null, 0f,
                                        DesktopUI.Panel, DesktopUI.Text, () => OnApp(app));
            _badges[i] = DesktopUI.TileContent(tile.transform, i, true, "");
            _tiles[i] = tile;
        }
        _tiles[2].onDisabledClick = () => Aviso(NoCableText(), 5f);
        // Servicios S1: Web Browser activo; Email sigue en gris
        _tiles[4].onDisabledClick = () => Aviso("Email: disponible mas adelante (servicios fase 2).");
        SetTile(4, false, "mas adelante");
        var aviso = DesktopUI.Box("Aviso", desk, 120f, 316f, 760f, 70f, DesktopUI.Err);
        _avisoGo = aviso.gameObject;
        _aviso = DesktopUI.LabelFill("Texto", aviso.transform, "", 22f, DesktopUI.Text, TextAlignmentOptions.Center, true, 8f);
        _aviso.textWrappingMode = TextWrappingModes.Normal;
        _avisoGo.SetActive(false);
        DesktopUI.Label("Ayuda", desk, 0f, 505f, DesktopUI.W, 50f,
                        "Apunta con el rayo y pulsa el gatillo  -  F2 suelta la laptop  -  F3 Cmd / Terminal",
                        22f, DesktopUI.Muted, TextAlignmentOptions.Center);

        // --- IP Configuration
        _ip = IpConfigWindow.Build(_ui, this);
        // --- Web Browser (servicios S1)
        _web = WebBrowserWindow.Build(_ui, this);

        // --- barra de Command Prompt / Terminal (la pantalla es la del TerminalPanel, debajo)
        var tb = DesktopUI.Box("BarraTerminal", _ui, 0f, 0f, DesktopUI.W, 52f, DesktopUI.Bar);
        _termBar = tb.gameObject;
        DesktopUI.Button("BtnVolver", tb.transform, 6f, 4f, 180f, 44f, "<noparse><</noparse> Escritorio", 20f,
                         DesktopUI.Panel, DesktopUI.Text, () => ShowView(View.Desktop));
        _termTitle = DesktopUI.Label("Estado", tb.transform, 198f, 0f, 792f, 52f, "", 20f, DesktopUI.Muted);
        panel.statusText = _termTitle;                         // TerminalPanel escribe aqui su estado
        panel.SetToggle(false, null);

        _built = true;
        ShowPages(View.Desktop);
        _ui.gameObject.SetActive(_visible);
    }

    void OnApp(int app)
    {
        switch (app)
        {
            case 0: ShowView(View.IpConfig); break;
            case 1: ShowView(View.Cmd); break;
            case 2: ShowView(View.Terminal); break;
            case 3: ShowView(View.Web); break;
        }
    }
}
