// =============================================================================
// LaptopConsoleLink.cs  -  REDES-VR (Fase 6, hito 6.3)
// Va en cada laptop del aula (Laptop_PC01..PC10). Como ConsoleLink del data center,
// pero para una LaptopStation: cuando un cable de consola une 'station.consolePort' (PC01/CON)
// con el puerto CON de un equipo (SW2/CON), avisa a la laptop con el nodo del equipo (sw2);
// al sacar cualquiera de los dos extremos, avisa con null.
//
// - Solo reacciona a puertos llamados CON (LabBridge los ignora: no crean enlaces de red).
// - Sin red ni Update(): solo escucha los eventos estaticos de PortSocket.
// - Al enchufar un cable largo en esta laptop, lo tiende por detras de ella hasta el canto de la mesa.
// - El otro extremo tiene que ser el CON de un equipo (no el de otra laptop o terminal).
// Inspector (lo rellena AulaConsoleBuilder): station -> LaptopStation de esta laptop;
// rutaMesa -> Ruta_Consola_PCnn/W1..W4.
// =============================================================================
using System.Collections.Generic;
using UnityEngine;

public class LaptopConsoleLink : MonoBehaviour
{
    public LaptopStation station;
    [Tooltip("Puntos de paso del cable sobre la mesa cuando esta enchufado en esta laptop")]
    public Transform[] rutaMesa;

    readonly Dictionary<string, PortSocket[]> _cables = new Dictionary<string, PortSocket[]>();   // [0]=A, [1]=B
    string _activeCable;

    void Awake()
    {
        if (station == null) station = GetComponent<LaptopStation>();
    }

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

    static bool IsConsole(PortSocket p) => p != null && string.Equals(p.portName, "CON", System.StringComparison.OrdinalIgnoreCase);

    static int Index(CableConnector plug) => string.Equals(plug.endpoint, "B", System.StringComparison.OrdinalIgnoreCase) ? 1 : 0;

    PortSocket[] Ends(string id)
    {
        if (!_cables.TryGetValue(id, out var e)) _cables[id] = e = new PortSocket[2];
        return e;
    }

    void HandleConnected(PortSocket port, CableConnector plug)
    {
        if (!IsConsole(port) || plug == null) return;
        Ends(plug.cableId)[Index(plug)] = port;
        if (station != null && port == station.consolePort) Tender(plug);
        Evaluate(plug.cableId);
    }

    void HandleDisconnected(PortSocket port, CableConnector plug)
    {
        if (!IsConsole(port) || plug == null) return;
        var e = Ends(plug.cableId);
        if (e[Index(plug)] == port) e[Index(plug)] = null;
        Evaluate(plug.cableId);
    }

    void Evaluate(string id)
    {
        if (station == null || station.consolePort == null) return;
        var e = Ends(id);
        bool mine = false;
        PortSocket device = null;
        foreach (var p in e)
        {
            if (p == null) continue;
            if (p == station.consolePort) mine = true;
            else if (!ConectorVisual.EsPuertoUsb(p)) device = p;
        }

        if (mine && device != null)
        {
            _activeCable = id;
            station.SetConsoleNode(NodeOf(device.deviceId));
        }
        else if (_activeCable == id)
        {
            _activeCable = null;
            station.SetConsoleNode(null);
        }
    }

    // CableLineRenderer solo admite puntos de paso junto a su extremo A: si aqui entro el B, se
    // intercambian las anclas (y CableTubular se reinicia para releerlas).
    void Tender(CableConnector plug)
    {
        if (rutaMesa == null || rutaMesa.Length == 0) return;
        foreach (var c in FindObjectsByType<CableLineRenderer>(FindObjectsInactive.Exclude))
        {
            if (c.anchorA == null || c.anchorB == null) continue;
            bool enA = c.anchorA.IsChildOf(plug.transform), enB = c.anchorB.IsChildOf(plug.transform);
            if (!enA && !enB) continue;
            if (!c.useFloor) return;                            // patch cord corto: no lleva recorrido
            var tubo = c.GetComponent<CableTubular>();
            bool reiniciar = enB && tubo != null && tubo.enabled;
            if (reiniciar) tubo.enabled = false;
            if (enB) (c.anchorA, c.anchorB) = (c.anchorB, c.anchorA);
            c.viaNearA = rutaMesa;
            if (reiniciar) { tubo.sinEspera = true; tubo.enabled = true; }
            return;
        }
    }

    // deviceId (SW2) -> nodo del laboratorio (sw2): tabla de LabBridge; si no esta, el id en minusculas.
    static string NodeOf(string deviceId)
    {
        var lb = FindAnyObjectByType<LabBridge>();
        if (lb != null)
            foreach (var d in lb.devices)
                if (string.Equals(d.deviceId, deviceId, System.StringComparison.OrdinalIgnoreCase)) return d.node;
        return deviceId.ToLowerInvariant();
    }
}
