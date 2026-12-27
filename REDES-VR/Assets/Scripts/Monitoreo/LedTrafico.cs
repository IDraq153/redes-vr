// =============================================================================
// LedTrafico.cs  -  REDES-VR (sala NOC)
// Gestor ÚNICO de los LED de puerto de los equipos reales (PortSocket con LED y
// mapeado en LabBridge). Un solo bucle async a 10 Hz; sin Update.
//   apagado        sin cable, sin camino completo o interfaz caída / shutdown
//   verde fijo     enlace arriba sin tráfico
//   verde parpadeo tráfico real (más rápido cuanto más tráfico)
//   ámbar          STP listening / learning / blocking (dato del kernel)
// Si el monitoreo pierde la conexión, devuelve los LED a LabBridge.
// Los LED decorativos no tienen PortSocket, así que no se tocan.
//
// INSPECTOR: en DC_Monitoreo. Client, Bridge y Led Ambar los asigna el builder.
// =============================================================================
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

public class LedTrafico : MonoBehaviour
{
    public MonitorClient client;
    public LabBridge bridge;
    public Material ledAmbar;
    [Tooltip("Por debajo de esta tasa (bits/s) el LED queda fijo (BPDU y ruido de fondo).")]
    public float umbralBps = 500f;

    const int PasoMs = 100;   // 10 Hz

    readonly Dictionary<string, MonIface> ifaces = new Dictionary<string, MonIface>();
    readonly Dictionary<PortSocket, string> claves = new Dictionary<PortSocket, string>();
    CancellationTokenSource cts;
    bool gobernando;
    int tick;
    // Momento en que cada puerto paso a "enlazado" y momento de la ultima muestra de /status
    readonly Dictionary<PortSocket, float> desde = new Dictionary<PortSocket, float>();
    float muestraT;

    void OnEnable()
    {
        if (client == null) client = FindAnyObjectByType<MonitorClient>();
        if (bridge == null) bridge = FindAnyObjectByType<LabBridge>();
        if (client == null || bridge == null)
        {
            Debug.LogWarning("[LedTrafico] falta MonitorClient o LabBridge en la escena.", this);
            return;
        }
        client.Snapshot += Recibir;
        cts = new CancellationTokenSource();
        _ = LoopAsync(cts.Token);
    }

    void OnDisable()
    {
        if (client != null) client.Snapshot -= Recibir;
        cts?.Cancel();
        cts?.Dispose();
        cts = null;
        Soltar();
    }

    void Recibir(MonSnapshot s)
    {
        ifaces.Clear();
        muestraT = Time.unscaledTime;
        if (s.nodes == null) return;
        foreach (var n in s.nodes)
        {
            if (n.ifaces == null) continue;
            foreach (var i in n.ifaces)
            {
                ifaces[n.node + "/" + i.iface] = i;   // nombre real (nicN)
                ifaces[n.node + "/" + i.port] = i;    // nombre que usa Unity (ethN)
            }
        }
    }

    async Task LoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(PasoMs, ct);
                tick = (tick + 1) % 100000;
                if (!client.Conectado) { Soltar(); continue; }

                var puertos = PortSocket.All;
                for (int k = 0; k < puertos.Count; k++)
                {
                    var p = puertos[k];
                    if (p == null || p.led == null) continue;
                    string clave = Clave(p);
                    if (clave == null) continue;
                    p.SetMonitorLed(Elegir(p, clave, k));
                    gobernando = true;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Debug.LogException(e); }
    }

    string Clave(PortSocket p)
    {
        if (!claves.TryGetValue(p, out var c))
        {
            bool consola = string.Equals(p.portName, "CON", StringComparison.OrdinalIgnoreCase);
            c = !consola && bridge.TryGetEndpoint(p, out var ep) ? ep.Node + "/" + ep.Iface : null;
            claves[p] = c;
        }
        return c;
    }

    Material Elegir(PortSocket p, string clave, int fase)
    {
        if (p.ConnectedPlug == null) { desde.Remove(p); return p.ledOff; }
        // Sin camino completo (LabBridge) no hay enlace, aunque la muestra sea de hace 2 s
        if (PortSocket.LedFollowsLink && !p.LinkLed) { desde.Remove(p); return p.ledOff; }
        if (!desde.TryGetValue(p, out float t0)) desde[p] = t0 = Time.unscaledTime;
        bool esSwitch = clave.StartsWith("sw", StringComparison.Ordinal) || clave.StartsWith("mls", StringComparison.Ordinal);
        // Enlace más nuevo que la última muestra: un switch real arranca en ámbar (STP), no en verde
        if (!ifaces.TryGetValue(clave, out var i) || (esSwitch && muestraT <= t0))
        {
            if (!PortSocket.LedFollowsLink) return p.ledOff;
            return esSwitch && ledAmbar != null ? ledAmbar : p.ledOn;
        }
        if (!i.up) return p.ledOff;
        if (i.stp == "listening" || i.stp == "learning" || i.stp == "blocking")
            return ledAmbar != null ? ledAmbar : p.ledOff;

        long bps = i.rxBps + i.txBps;
        if (bps < umbralBps) return p.ledOn;
        int medio = bps > 1000000 ? 1 : bps > 100000 ? 2 : bps > 10000 ? 3 : 5;   // pasos de 100 ms
        return ((tick + fase * 3) / medio & 1) == 0 ? p.ledOn : p.ledOff;
    }

    void Soltar()
    {
        if (!gobernando) return;
        gobernando = false;
        var puertos = PortSocket.All;
        for (int k = 0; k < puertos.Count; k++)
            if (puertos[k] != null) puertos[k].ReleaseMonitorLed();
    }
}
