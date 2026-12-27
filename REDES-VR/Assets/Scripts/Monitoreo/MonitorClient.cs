// =============================================================================
// MonitorClient.cs  -  REDES-VR (sala NOC)
// Consulta GET /status de bridge_api.py cada 2 s. Todo async (nada en Update).
// Un solo cliente por escena: MonitorPanel y LedTrafico escuchan sus eventos.
// Si el backend no responde: evento SinConexion y reintento con espera creciente
// (2, 4, 8, 16, 30 s).
//
// INSPECTOR: en el objeto DC_Monitoreo (lo crea REDES-VR > DC > Montar monitoreo).
//   Bridge = el LabBridge de la escena (de él se toma baseUrl).
// =============================================================================
using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

[Serializable] public class MonIface
{
    public string iface, port, operstate, stp;
    public bool up, admin;
    public long rxBytes, txBytes, rxPackets, txPackets, rxErrors, txErrors, rxBps, txBps;
}
[Serializable] public class MonNode
{
    public string node;
    public bool running;
    public long uptime, mem;      // -1 = sin dato
    public float cpu;             // % de un núcleo, -1 = sin dato
    public bool reserva;          // equipo del almacén (solo con ?todos=1)
    public string power;          // "on" | "off" | "booting"
    public MonIface[] ifaces;
}
[Serializable] public class MonEnd { public string node, iface, port, stp; public bool up; }
[Serializable] public class MonLink
{
    public string cableId;
    public MonEnd a, b;
    public bool up;
    public long txBps, rxBps;
}
[Serializable] public class MonEvent { public int seq; public string time, node, iface, text; }
[Serializable] public class MonSnapshot
{
    public bool ok;
    public string boot, lab, error;
    public MonNode[] nodes;
    public MonLink[] links;
    public MonEvent[] events;
}

public class MonitorClient : MonoBehaviour
{
    public LabBridge bridge;
    [Tooltip("Solo si no hay LabBridge.")]
    public string baseUrl = "http://127.0.0.1:5000";
    [Min(0.5f)] public float intervalo = 2f;
    [Min(2f)] public float esperaMaxima = 30f;
    [Min(1f)] public float timeout = 4f;

    public event Action<MonSnapshot> Snapshot;
    /// <summary>(motivo, segundos hasta el próximo intento)</summary>
    public event Action<string, float> SinConexion;

    public bool Conectado { get; private set; }

    CancellationTokenSource cts;

    void OnEnable()
    {
        if (bridge == null) bridge = FindAnyObjectByType<LabBridge>();
        cts = new CancellationTokenSource();
        _ = LoopAsync(cts.Token);
    }

    void OnDisable()
    {
        Conectado = false;
        cts?.Cancel();
        cts?.Dispose();
        cts = null;
    }

    async Task LoopAsync(CancellationToken ct)
    {
        string url = bridge != null ? bridge.baseUrl : baseUrl;
        bool avisado = false;
        try
        {
            using var http = new HttpClient
            {
                BaseAddress = new Uri(url.TrimEnd('/') + "/"),
                Timeout = TimeSpan.FromSeconds(timeout)
            };
            float espera = intervalo;
            string ruta = "status?todos=1";      // un backend viejo que no la admita: "status"
            while (!ct.IsCancellationRequested)
            {
                MonSnapshot s = null;
                string fallo = null;
                try
                {
                    var resp0 = await http.GetAsync(ruta, ct);
                    if ((int)resp0.StatusCode == 404 && ruta != "status") { resp0.Dispose(); ruta = "status"; resp0 = await http.GetAsync(ruta, ct); }
                    using var resp = resp0;
                    string body = await resp.Content.ReadAsStringAsync();
                    if (!resp.IsSuccessStatusCode) fallo = "HTTP " + (int)resp.StatusCode;
                    else
                    {
                        s = JsonUtility.FromJson<MonSnapshot>(body);
                        if (s == null || !s.ok) fallo = s?.error ?? "respuesta no válida";
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
                catch (Exception e) { fallo = e.Message; }

                if (ct.IsCancellationRequested) return;
                Conectado = fallo == null;
                espera = Conectado ? intervalo : Mathf.Min(esperaMaxima, avisado ? espera * 2f : intervalo);
                try
                {
                    if (Conectado) Snapshot?.Invoke(s);
                    else
                    {
                        if (!avisado) Debug.LogWarning($"[Monitor] sin /status en {url}: {fallo}");
                        SinConexion?.Invoke(fallo, espera);
                    }
                }
                catch (Exception e) { Debug.LogException(e); }
                avisado = !Conectado;

                await Task.Delay(TimeSpan.FromSeconds(espera), ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Debug.LogException(e); }
    }
}
