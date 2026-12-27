// =============================================================================
// LaptopTerminalManager.cs  -  REDES-VR (Fase 5, hito 5.4)
// Un solo objeto en el aula ("Terminales_Aula"). Reparte un POOL de terminales entre las 10 laptops:
//
//  - Hay 'panels.Length' TerminalPanel (2 por defecto) de 80 x 24. Ninguna laptop tiene su propio
//    panel: al enfocar una laptop se le asigna un panel libre (o el usado hace mas tiempo, que se
//    desconecta) y se abre la consola de su nodo (pcN). Maximo 'maxSessions' sesiones TCP abiertas.
//  - Enfocar = apuntar a la pantalla y hacer clic: el rig se acerca, el panel se amplia
//    ('focusScale') y se levanta un poco ('focusLift') mirando a los ojos para leer comodo en VR,
//    y aparece el teclado virtual (uno solo, compartido) sobre la mesa delante de la laptop.
//  - Soltar = F2 (teclado del PC) o alejarse mas de 'releaseDistance': el panel vuelve a la pantalla
//    de la laptop con la sesion viva y el teclado virtual se oculta.
//  - Alejarse mas de 'disconnectDistance' de una laptop con sesion = se desconecta y su pantalla
//    vuelve al letrero de reposo. Enfocar otra laptop con el pool lleno desconecta la mas antigua.
//  - Sin Update(): la comprobacion de distancia es un bucle async (Awaitable) que solo corre mientras
//    hay sesiones. La red la hace ConsoleClient (async). F2 lo lee TerminalPanel y llega aqui por
//    'focusKeyOverride'.
//
// Hito 6.3: si la laptop tiene cable de consola a un switch (LaptopStation.HasConsole), la pantalla
// alterna con F3 o con el boton de la barra entre "pc1 - Command Prompt" y "sw2 - consola" (la misma
// terminal del pool se reconecta al otro nodo). Si se saca el cable estando en sw2: aviso
// "Cable de consola desconectado" y vuelve a pc1.
//
// Hito 6.5: si el panel lleva LaptopDesktop (escritorio tipo Packet Tracer), el gestor solo coloca,
// enfoca y recicla; que se ve (escritorio, IP Configuration, Command Prompt, Terminal) y a que nodo se
// conecta lo decide LaptopDesktop (Bind/OnFocus/Unbind, F3 = ToggleTerminal). Sin LaptopDesktop, todo
// funciona como en 5.4/6.3.
//
// Inspector (lo rellena el builder "Montar aula"):
//   panels       -> Terminal_Aula_1, Terminal_Aula_2 (Canvas + ConsoleClient + TerminalPanel 80x24)
//   keyboardRoot -> Teclado_Aula (carcasa + canvas TecladoVirtual_Aula); keyboard -> su VirtualKeyboard
// =============================================================================
using System;
using System.Collections.Generic;
using Unity.XR.CoreUtils;
using UnityEngine;

public class LaptopTerminalManager : MonoBehaviour
{
    [Header("Pool de terminales")]
    public TerminalPanel[] panels;
    [Range(1, 4)] public int maxSessions = 2;

    [Header("Teclado virtual compartido")]
    public Transform keyboardRoot;
    public VirtualKeyboard keyboard;

    [Header("Enfoque")]
    [Tooltip("Distancia (m) entre los ojos y el panel ampliado")]
    public float eyeDistance = 0.55f;
    [Tooltip("Escala del panel al enfocar (1 = tamano de la pantalla, 0,31 m)")]
    public float focusScale = 1.6f;
    [Tooltip("Cuanto sube el panel (m) sobre la pantalla al enfocar")]
    public float focusLift = 0.22f;
    [Tooltip("Cuanto se adelanta el panel (m) hacia el usuario al enfocar")]
    public float focusForward = 0.04f;

    [Header("Salida")]
    [Tooltip("Alejarse mas que esto (m, en horizontal) de la laptop enfocada suelta el teclado")]
    public float releaseDistance = 1.3f;
    [Tooltip("Alejarse mas que esto (m) de una laptop con sesion la desconecta")]
    public float disconnectDistance = 3.0f;
    [Min(0.1f)] public float checkInterval = 0.5f;

    class Session
    {
        public TerminalPanel panel;
        public LaptopDesktop desktop;      // hito 6.5 (null = panel de terminal simple)
        public LaptopStation station;
        public float lastUse;
    }

    readonly List<Session> _sessions = new List<Session>();
    readonly Dictionary<TerminalPanel, Vector3> _baseScale = new Dictionary<TerminalPanel, Vector3>();
    LaptopStation _focused;
    XROrigin _origin;
    bool _watching;

    /// <summary>Laptop que tiene el teclado ahora mismo (null si ninguna).</summary>
    public LaptopStation FocusedStation => _focused;
    public int ActiveSessions => _sessions.Count;

    void Awake()
    {
        if (panels == null) panels = new TerminalPanel[0];
        foreach (var p in panels)
        {
            if (p == null) continue;
            p.connectOnStart = false;
            p.focusOnStart = false;
            p.focusKeyEnters = false;          // F2 en el aula no "entra" en ninguna laptop (solo suelta)
            p.unfocusedHint = "(apunta a la pantalla y haz clic para escribir)";
            p.focusKeyOverride = ReleaseFocused;
            var panel = p;
            p.toggleKeyOverride = () => ToggleFor(panel);      // F3 y boton (hito 6.3)
            _baseScale[p] = p.transform.localScale;
            Park(p);
        }
        if (keyboard == null && keyboardRoot != null) keyboard = keyboardRoot.GetComponentInChildren<VirtualKeyboard>(true);
        if (keyboardRoot != null) keyboardRoot.gameObject.SetActive(false);
    }

    void OnDisable()
    {
        // Al salir del Play / destruir: solo se cierran las conexiones (no se re-emparenta nada).
        foreach (var s in _sessions)
            if (s.panel != null && s.panel.client != null) s.panel.client.Disconnect();
        _sessions.Clear();
        _focused = null;
    }

    // ------------------------------------------------------------ API publica

    /// <summary>Enfoca una laptop: le asigna terminal (conecta si hace falta), acerca el rig y muestra el teclado.</summary>
    public void Focus(LaptopStation st)
    {
        if (st == null) return;
        var s = Find(st);
        if (_focused == st && s != null && s.panel.IsFocused) return;
        if (_focused != null && _focused != st) ReleaseFocused();

        if (s == null) s = Acquire(st);
        if (s == null) { Debug.LogWarning("[Aula] No hay terminales en el pool (LaptopTerminalManager.panels)."); return; }
        s.lastUse = Time.time;
        _focused = st;

        if (s.desktop != null) s.desktop.OnFocus();                                     // hito 6.5
        else if (s.panel.client != null && !s.panel.client.IsBusy) Reopen(s, null);     // sesion cerrada: reabre

        PoseFocus(s.panel, st);
        s.panel.SetFocus(true);
        ShowKeyboard(st, s.panel);
        Debug.Log($"[Aula] {st.label} enfocada ({st.node}). Sesiones activas: {_sessions.Count}/{MaxSessions}");
        WatchAsync();
    }

    /// <summary>Suelta el teclado (F2 o alejarse): el panel vuelve a la pantalla con la sesion viva.</summary>
    public void ReleaseFocused()
    {
        if (_focused == null) return;
        var s = Find(_focused);
        _focused = null;
        HideKeyboard();
        if (s == null) return;
        s.panel.SetFocus(false);
        s.lastUse = Time.time;
        PoseScreen(s.panel, s.station);
    }

    /// <summary>F3 / boton: alterna la pantalla de la laptop entre su PC y la consola del switch (hito 6.3).</summary>
    public void ToggleFor(TerminalPanel panel)
    {
        Session s = null;
        foreach (var x in _sessions) if (x.panel == panel) { s = x; break; }
        if (s == null || s.station == null) return;
        if (s.desktop != null) { s.lastUse = Time.time; s.desktop.ToggleTerminal(); return; }   // hito 6.5
        if (!s.station.HasConsole)
        {
            Debug.Log("[Aula] " + s.station.label + ": no hay cable de consola conectado (F3 sin efecto).");
            return;
        }
        s.station.UseConsole = !s.station.UseConsole;
        s.lastUse = Time.time;
        Reopen(s, null);
        Debug.Log("[Aula] " + s.station.label + " -> " + s.station.TargetTitle);
    }

    /// <summary>Lo llama LaptopStation al conectar/desconectar su cable de consola.</summary>
    public void OnConsoleChanged(LaptopStation st, bool lostWhileOnConsole)
    {
        var s = Find(st);
        if (s == null) return;                     // sin sesion: se vera al enfocarla
        if (s.desktop != null) { s.desktop.OnConsoleChanged(); return; }        // hito 6.5
        if (lostWhileOnConsole) Reopen(s, "Cable de consola desconectado");
        else UpdateToggle(s);
    }

    void Reopen(Session s, string notice)
    {
        if (s.desktop != null) return;              // hito 6.5: lo decide LaptopDesktop
        s.panel.title = s.station.TargetTitle;
        s.panel.Open(s.station.TargetNode, notice);
        UpdateToggle(s);
    }

    static void UpdateToggle(Session s)
    {
        if (s.desktop != null) return;              // hito 6.5: el escritorio tiene su propia tile Terminal
        var st = s.station;
        s.panel.title = st.TargetTitle;
        string label = st.UseConsole ? "F3: Command Prompt (" + st.node + ")"
                                     : "F3: Terminal > consola " + st.ConsoleNode;
        s.panel.SetToggle(st.HasConsole, label);
    }

    // ------------------------------------------------------------ sesiones

    int MaxSessions => Mathf.Clamp(maxSessions, 1, Mathf.Max(1, panels.Length));

    Session Find(LaptopStation st)
    {
        foreach (var s in _sessions) if (s.station == st) return s;
        return null;
    }

    Session Acquire(LaptopStation st)
    {
        TerminalPanel free = null;
        string closed = null;          // aviso si se cierra una consola para dar sitio
        if (_sessions.Count < MaxSessions)
            foreach (var p in panels)
            {
                if (p == null) continue;
                bool used = false;
                foreach (var s in _sessions) if (s.panel == p) { used = true; break; }
                if (!used) { free = p; break; }
            }

        if (free == null)
        {
            // Pool lleno: se desconecta la sesion usada hace mas tiempo (nunca la enfocada), y antes
            // una sin cable de consola que una con consola.
            Session oldest = null;
            foreach (var s in _sessions)
            {
                if (s.station == _focused) continue;
                if (oldest == null || (!s.station.HasConsole && oldest.station.HasConsole) ||
                    (s.station.HasConsole == oldest.station.HasConsole && s.lastUse < oldest.lastUse)) oldest = s;
            }
            if (oldest == null) return null;
            if (oldest.station.HasConsole)
                closed = "Se cerro la consola de " + oldest.station.label + ": solo hay " + MaxSessions + " pantallas activas a la vez";
            free = oldest.panel;
            End(oldest);
        }

        var ns = new Session { panel = free, desktop = free.GetComponent<LaptopDesktop>(), station = st, lastUse = Time.time };
        _sessions.Add(ns);
        PoseScreen(free, st);
        SetVisible(free, true);
        st.ShowIdle(false);
        if (ns.desktop != null) ns.desktop.Bind(st);   // hito 6.5: escritorio (conecta al abrir Command Prompt)
        else Reopen(ns, null);                  // async: ConsoleClient manda "pcN 80 24" (o "sw2 80 24")
        if (closed != null)
        {
            Debug.Log("[Aula] " + closed);
            if (ns.desktop != null) ns.desktop.Warn(closed);
        }
        return ns;
    }

    void End(Session s)
    {
        if (s == null) return;
        if (_focused == s.station) { _focused = null; HideKeyboard(); }
        s.panel.SetFocus(false);
        if (s.desktop != null) s.desktop.Unbind();          // hito 6.5: cancela peticiones y corta la sesion
        if (s.panel.client != null) s.panel.client.Disconnect();
        s.panel.SetToggle(false, null);
        Park(s.panel);
        if (s.station != null) s.station.ShowIdle(true);
        _sessions.Remove(s);
        Debug.Log($"[Aula] Sesion de {(s.station != null ? s.station.label : "?")} cerrada. Sesiones activas: {_sessions.Count}");
    }

    // ------------------------------------------------------------ colocacion

    void Park(TerminalPanel p)
    {
        SetVisible(p, false);
        p.transform.SetParent(transform, false);
        p.transform.localPosition = Vector3.zero;
        p.transform.localRotation = Quaternion.identity;
    }

    static void SetVisible(TerminalPanel p, bool on)
    {
        var c = p.GetComponent<Canvas>();
        if (c != null) c.enabled = on;
        var d = p.GetComponent<LaptopDesktop>();            // hito 6.5: sin colliders de botones en reposo
        if (d != null) d.SetVisible(on);
    }

    void PoseScreen(TerminalPanel p, LaptopStation st)
    {
        var t = p.transform;
        t.SetParent(st.screenAnchor != null ? st.screenAnchor : st.transform, false);
        t.localPosition = Vector3.zero;
        t.localRotation = Quaternion.identity;
        t.localScale = BaseScale(p);
    }

    void PoseFocus(TerminalPanel p, LaptopStation st)
    {
        Transform anchor = st.screenAnchor != null ? st.screenAnchor : st.transform;
        Vector3 n = Vector3.ProjectOnPlane(st.ScreenNormal, Vector3.up);
        if (n.sqrMagnitude < 1e-4f) n = -st.transform.forward;
        n.Normalize();

        Vector3 pos = anchor.position + Vector3.up * focusLift + n * focusForward;
        Approach(pos, n);

        var t = p.transform;
        t.localScale = BaseScale(p) * focusScale;
        Vector3 eye = (_origin != null && _origin.Camera != null) ? _origin.Camera.transform.position
                                                                  : pos + n * eyeDistance + Vector3.up * 0.4f;
        Vector3 look = pos - eye;                                 // el canvas se lee mirando hacia su +Z
        if (look.sqrMagnitude < 1e-4f) look = -n;
        t.SetPositionAndRotation(pos, Quaternion.LookRotation(look.normalized, Vector3.up));
    }

    Vector3 BaseScale(TerminalPanel p) => _baseScale.TryGetValue(p, out var s) ? s : p.transform.localScale;

    // Mueve el XR Origin solo en horizontal para dejar los ojos a 'eyeDistance' del panel, mirandolo.
    void Approach(Vector3 panelPos, Vector3 n)
    {
        if (_origin == null) _origin = FindAnyObjectByType<XROrigin>();
        if (_origin == null || _origin.Camera == null) return;
        var t = _origin.transform;
        Transform cam = _origin.Camera.transform;
        Vector3 target = panelPos + n * eyeDistance;

        var cc = _origin.GetComponentInChildren<CharacterController>();
        if (cc != null) cc.enabled = false;
        _origin.MatchOriginUpCameraForward(Vector3.up, -n);
        Vector3 d = target - cam.position; d.y = 0f;
        t.position += d;
        if (cc != null) { cc.enabled = true; ColisionConectores.JugadorReactivado(); }
    }

    void ShowKeyboard(LaptopStation st, TerminalPanel p)
    {
        if (keyboardRoot == null) return;
        if (keyboard != null) keyboard.panel = p;
        Transform a = st.keyboardAnchor != null ? st.keyboardAnchor : st.transform;
        keyboardRoot.SetPositionAndRotation(a.position, a.rotation);
        keyboardRoot.gameObject.SetActive(true);
    }

    void HideKeyboard()
    {
        if (keyboardRoot != null) keyboardRoot.gameObject.SetActive(false);
    }

    // ------------------------------------------------------------ vigilancia (async, sin Update)

    async void WatchAsync()
    {
        if (_watching) return;
        _watching = true;
        try
        {
            while (_sessions.Count > 0)
            {
                await Awaitable.WaitForSecondsAsync(checkInterval, destroyCancellationToken);
                if (_origin == null) _origin = FindAnyObjectByType<XROrigin>();
                if (_origin == null || _origin.Camera == null) continue;
                Vector3 eye = _origin.Camera.transform.position;

                if (_focused != null && Flat(eye - _focused.transform.position) > releaseDistance)
                {
                    Debug.Log("[Aula] Te alejaste de " + _focused.label + ": teclado liberado.");
                    ReleaseFocused();
                }
                for (int i = _sessions.Count - 1; i >= 0; i--)
                {
                    var s = _sessions[i];
                    if (s.station != _focused && Flat(eye - s.station.transform.position) > disconnectDistance) End(s);
                }
            }
        }
        catch (OperationCanceledException) { }
        finally { _watching = false; }
    }

    static float Flat(Vector3 v) { v.y = 0f; return v.magnitude; }
}
