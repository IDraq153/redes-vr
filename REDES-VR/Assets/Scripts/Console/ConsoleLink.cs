using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Cable de consola (Fase 3, hito 3.5b-2). Va en la raiz de Terminal_Consola.
/// Cuando un cable de consola une el puerto CON de la terminal con el puerto CON de un equipo,
/// abre la consola de ese equipo en la pantalla (TerminalPanel.Open). Al sacar cualquier extremo,
/// la pantalla vuelve a "sin cable". Solo reacciona a puertos llamados CON; LabBridge los ignora.
/// Sin red ni Update(): solo escucha los eventos estaticos de PortSocket.
/// </summary>
public class ConsoleLink : MonoBehaviour
{
    [Tooltip("TerminalPanel de esta terminal")]
    public TerminalPanel panel;
    [Tooltip("Puerto CON de la terminal (Socket_CON del modelo Terminal_Consola)")]
    public PortSocket terminalPort;

    const string IdleMessage = "Terminal de consola\n\nConecta el cable de consola (celeste)\nentre este terminal y el puerto CONSOLE\nde un equipo.";

    readonly Dictionary<string, PortSocket[]> _cables = new Dictionary<string, PortSocket[]>();   // [0]=A, [1]=B
    string _activeCable;

    void OnEnable()
    {
        PortSocket.OnCableConnected += HandleConnected;
        PortSocket.OnCableDisconnected += HandleDisconnected;
    }

    void OnDisable()
    {
        PortSocket.OnCableConnected -= HandleConnected;
        PortSocket.OnCableDisconnected -= HandleDisconnected;
    }

    void Start()
    {
        if (panel == null) panel = GetComponentInChildren<TerminalPanel>(true);
        if (panel != null) panel.ShowMessage(IdleMessage);
    }

    static bool IsConsole(PortSocket p) => p != null && string.Equals(p.portName, "CON", System.StringComparison.OrdinalIgnoreCase);

    PortSocket[] Ends(string id)
    {
        if (!_cables.TryGetValue(id, out var e)) _cables[id] = e = new PortSocket[2];
        return e;
    }

    static int Index(CableConnector plug) => string.Equals(plug.endpoint, "B", System.StringComparison.OrdinalIgnoreCase) ? 1 : 0;

    void HandleConnected(PortSocket port, CableConnector plug)
    {
        if (!IsConsole(port)) return;
        Ends(plug.cableId)[Index(plug)] = port;
        Evaluate(plug.cableId);
    }

    void HandleDisconnected(PortSocket port, CableConnector plug)
    {
        if (!IsConsole(port)) return;
        var e = Ends(plug.cableId);
        if (e[Index(plug)] == port) e[Index(plug)] = null;
        Evaluate(plug.cableId);
    }

    void Evaluate(string id)
    {
        if (panel == null) return;
        var e = Ends(id);
        bool hasTerminal = false;
        PortSocket device = null;
        foreach (var p in e)
        {
            if (p == null) continue;
            if (p == terminalPort) hasTerminal = true; else device = p;
        }

        if (hasTerminal && device != null)
        {
            _activeCable = id;
            panel.Open(NodeOf(device.deviceId));
        }
        else if (_activeCable == id)
        {
            _activeCable = null;
            panel.ShowMessage(IdleMessage);
        }
    }

    // deviceId (SW1) -> nodo del laboratorio (sw1): tabla de LabBridge; si no esta, el id en minusculas.
    static string NodeOf(string deviceId)
    {
        var lb = FindAnyObjectByType<LabBridge>();
        if (lb != null)
            foreach (var d in lb.devices)
                if (string.Equals(d.deviceId, deviceId, System.StringComparison.OrdinalIgnoreCase)) return d.node;
        return deviceId.ToLowerInvariant();
    }
}
