// =============================================================================
// LabBridge.cs  -  REDES-VR (Fase 2)
// Une el mundo VR con la red real (Containerlab en WSL).
//
// Qué hace:
//  - Escucha PortSocket.OnCableConnected / OnCableDisconnected.
//  - Un cable tiene dos extremos (CableConnector A y B, mismo cableId; cada cable
//    necesita un cableId distinto).
//  - El enlace real existe solo si hay un camino completo entre dos puertos ACTIVOS:
//    directo (un cable) o a través de pares pasivos (cable -> PassiveLink -> cable).
//    Se borra al sacar cualquier conector del camino.
//  - Traduce deviceId + portName -> nodo + interfaz del laboratorio (tabla del Inspector).
//  - Enciende el LED de los dos puertos activos SOLO con el camino completo y cuando el
//    backend confirma que el enlace sube.
//
// Rendimiento VR: nada de red en Update(). Todo es async/await sobre HttpClient; las
// continuaciones corren en el hilo principal pero esperan I/O sin bloquearlo.
// Las órdenes se serializan comparando "enlaces deseados vs. enlaces aplicados", así
// que enchufar/desenchufar rápido nunca deja el laboratorio inconsistente.
//
// INSPECTOR: añadir este componente a un GameObject vacío "LabBridge" de la escena.
// =============================================================================
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

public class LabBridge : MonoBehaviour
{
    // ---------- Configuración (Inspector) ----------
    [Serializable] public class DeviceMap { public string deviceId; public string node; }
    [Serializable] public class PortOverride
    {
        public string deviceId; public string portName;
        public string node; public string iface;
        [Tooltip("Opcional, formato 10.0.0.1/24")] public string ip;
    }

    [Header("Backend (bridge_api.py en WSL)")]
    public string baseUrl = "http://127.0.0.1:5000";
    [Tooltip("Timeout de cada peticion HTTP. >= dhcpTimeout de las laptops (DHCP por relay: hasta ~8 s)")]
    public float timeoutSeconds = 25f;
    [Tooltip("Intentos ante fallos de red/timeout (backoff 0,5 s, 1 s, 2 s...).")]
    public int maxRetries = 3;
    [Tooltip("Al arrancar, borra los cables que hayan quedado en el backend de una sesión anterior.")]
    public bool cleanBackendOnStart = true;

    [Header("Mapeo deviceId -> nodo del laboratorio")]
    public List<DeviceMap> devices = DefaultDevices();

    [Header("Excepciones puerto -> nodo/interfaz (tienen prioridad)")]
    [Tooltip("Regla por defecto: P01..P24 -> eth1..eth24 y SFP1..4 -> eth25..28 del nodo del deviceId. " +
             "Las laptops usan PCn/P01 -> pcn:nic1 sin IP (la IP se pone a mano en eth1).")]
    public List<PortOverride> overrides = DefaultOverrides();

    /// <summary>Número de laptops del aula (PC1..PCn).</summary>
    public const int PcCount = 10;

    static List<DeviceMap> DefaultDevices()
    {
        var list = new List<DeviceMap>
        {
            new DeviceMap { deviceId = "SW1", node = "sw1" },
            new DeviceMap { deviceId = "R1",  node = "r1"  },
            new DeviceMap { deviceId = "R2",  node = "r2"  },   // router del rack A3
            new DeviceMap { deviceId = "SW2", node = "sw2" },
            new DeviceMap { deviceId = "RA1", node = "ra1" },   // hito 6.4: router del rack del aula
            new DeviceMap { deviceId = "MLS1", node = "mls1" }, // switch capa 3 (3560-24) bajo RA1
            new DeviceMap { deviceId = "SRV1", node = "srv1" }, // servicios S1: DHCP/DNS/Web (Rack A2; P01 -> srv1:eth1, sin IP)
        };
        for (int n = 1; n <= PcCount; n++) list.Add(new DeviceMap { deviceId = "PC" + n, node = "pc" + n });
        return list;
    }

    static List<PortOverride> DefaultOverrides()
    {
        // Hito 6.4: sin IP fija para SW1 ni R1. Las IPs las pone el emulador IOS (ios_sim /
        // ios_router), unica fuente de verdad; SW1/P01 y R1/P01 usan la regla P0n -> ethN.
        var list = new List<PortOverride>();
        for (int n = 1; n <= PcCount; n++)
            list.Add(new PortOverride { deviceId = "PC" + n, portName = "P01", node = "pc" + n, iface = "nic1" });
        return list;
    }

    [Header("LED de enlace")]
    [Tooltip("Si está activo, el LED del puerto solo se enciende cuando el enlace real está arriba.")]
    public bool ledFollowsLink = true;
    [Tooltip("Cada cuántos segundos se consulta el estado de los enlaces activos (0 = no consultar).")]
    public float statusPollSeconds = 3f;

    // ---------- Estado interno ----------
    sealed class Link
    {
        public string Id;                  // id del enlace en el backend (según sus extremos)
        public LabEndpoint A, B;
        public PortSocket PortA, PortB;    // puertos ACTIVOS de los extremos del camino
        public bool Up;                    // último estado confirmado por el backend
        public bool Same(Link o) => A.Same(o.A) && B.Same(o.B);
    }

    sealed class Cable
    {
        public PortSocket PortA, PortB;    // puerto donde está cada extremo (null = libre)
    }

    readonly Dictionary<string, Cable> cables = new Dictionary<string, Cable>();   // por cableId
    readonly Dictionary<string, Link> applied = new Dictionary<string, Link>();    // lo que existe en el backend
    readonly HashSet<string> warned = new HashSet<string>();
    bool dirty;

    ILabBackend backend;
    /// <summary>Backend HTTP compartido (hito 6.5: lo usa la ventana IP Configuration de las laptops).</summary>
    public ILabBackend Backend => backend;
    CancellationTokenSource cts;
    Task startupTask;
    bool workerRunning;

    // ---------- Ciclo de vida ----------
    void Awake()
    {
        cts = new CancellationTokenSource();
        AnadirReservas();
        backend = new ContainerlabBackend(baseUrl, timeoutSeconds);   // intercambiable por otro ILabBackend
    }

    /// <summary>Equipos de reserva del almacen (hito 3): nodo apagado de fabrica en el laboratorio.</summary>
    public static readonly string[] Reservas = { "SW3", "SW4", "MLS2", "R3", "R4", "SRV2" };

    public static bool EsReserva(string node)
    {
        foreach (var r in Reservas) if (Eq(r, node)) return true;
        return false;
    }

    // Se anaden en ejecucion (sin tocar la lista guardada en la escena) si el almacen tiene energia.
    void AnadirReservas()
    {
        if (FindAnyObjectByType<EnergiaEquipo>(FindObjectsInactive.Include) == null) return;
        foreach (var id in Reservas)
            if (!devices.Exists(d => Eq(d.deviceId, id))) devices.Add(new DeviceMap { deviceId = id, node = id.ToLowerInvariant() });
    }

    void OnEnable()
    {
        PortSocket.LedFollowsLink = ledFollowsLink;
        PortSocket.OnCableConnected += HandleConnected;
        PortSocket.OnCableDisconnected += HandleDisconnected;
        PassiveLink.Changed += TopologyChanged;
        if (startupTask == null)
        {
            startupTask = StartupAsync();
            if (statusPollSeconds > 0f) _ = StatusLoopAsync();
        }
    }

    void OnDisable()
    {
        PortSocket.OnCableConnected -= HandleConnected;
        PortSocket.OnCableDisconnected -= HandleDisconnected;
        PassiveLink.Changed -= TopologyChanged;
        PortSocket.LedFollowsLink = false;   // static: no dejarlo activo si el bridge no está
    }

    void OnDestroy()
    {
        cts?.Cancel();
        (backend as IDisposable)?.Dispose();
        cts?.Dispose();
    }

    // ---------- Eventos de Unity (síncronos, sin red) ----------
    void HandleConnected(PortSocket port, CableConnector plug)
    {
        if (IsConsolePort(port)) return;   // los cables de consola no son enlaces de red (los usa ConsoleLink)
        var c = GetCable(plug.cableId);
        if (IsEndpointB(plug)) c.PortB = port; else c.PortA = port;
        TopologyChanged();
    }

    void HandleDisconnected(PortSocket port, CableConnector plug)
    {
        if (IsConsolePort(port)) return;
        var c = GetCable(plug.cableId);
        // Solo liberar si ese extremo seguía en ESTE puerto (al mover un conector de un puerto
        // a otro llega primero la salida y luego la entrada).
        if (c.PortA == port) c.PortA = null;
        if (c.PortB == port) c.PortB = null;
        TopologyChanged();
    }

    static bool IsConsolePort(PortSocket p) => p != null && string.Equals(p.portName, "CON", StringComparison.OrdinalIgnoreCase);

    static bool IsEndpointB(CableConnector plug) =>
        string.Equals(plug.endpoint, "B", StringComparison.OrdinalIgnoreCase);

    Cable GetCable(string id)
    {
        if (!cables.TryGetValue(id, out var c)) cables[id] = c = new Cable();
        return c;
    }

    // ---------- Mapeo puerto -> nodo/interfaz ----------
    static readonly Regex RjRx = new Regex(@"^P(\d+)$", RegexOptions.IgnoreCase);
    static readonly Regex SfpRx = new Regex(@"^SFP(\d+)$", RegexOptions.IgnoreCase);

    bool TryResolve(PortSocket p, out LabEndpoint ep)
    {
        ep = default;
        foreach (var o in overrides)
        {
            if (Eq(o.deviceId, p.deviceId) && Eq(o.portName, p.portName))
            {
                ep = new LabEndpoint(o.node, o.iface, o.ip);
                return true;
            }
        }

        string node = null;
        foreach (var d in devices) if (Eq(d.deviceId, p.deviceId)) { node = d.node; break; }
        if (string.IsNullOrEmpty(node))
        {
            WarnOnce($"[LabBridge] El equipo '{p.deviceId}' no está en la tabla 'devices'.");
            return false;
        }

        Match m;
        if ((m = RjRx.Match(p.portName)).Success)       ep = new LabEndpoint(node, "eth" + int.Parse(m.Groups[1].Value));
        else if ((m = SfpRx.Match(p.portName)).Success) ep = new LabEndpoint(node, "eth" + (24 + int.Parse(m.Groups[1].Value)));
        else
        {
            WarnOnce($"[LabBridge] Puerto '{p.portName}' sin regla de mapeo (añade una excepción).");
            return false;
        }
        return true;
    }

    /// <summary>Nodo + interfaz del laboratorio de un puerto (lo usa el monitoreo).</summary>
    public bool TryGetEndpoint(PortSocket p, out LabEndpoint ep) => TryResolve(p, out ep);

    static bool Eq(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    void WarnOnce(string msg) { if (warned.Add(msg)) Debug.LogWarning(msg); }

    // ---------- Topología (síncrono, sin red) ----------
    // Extremo opuesto del cable que está enchufado en 'p' (null si no hay cable o está suelto).
    PortSocket OtherEnd(PortSocket p)
    {
        foreach (var c in cables.Values)
        {
            if (c.PortA == p) return c.PortB;
            if (c.PortB == p) return c.PortA;
        }
        return null;
    }

    // Sigue el camino desde un puerto activo, atravesando pares pasivos, hasta otro puerto activo.
    PortSocket Trace(PortSocket start)
    {
        var seen = new HashSet<PortSocket> { start };    // protege contra bucles
        var current = start;
        while (true)
        {
            var other = OtherEnd(current);
            if (other == null || !seen.Add(other)) return null;     // camino incompleto
            var peer = PassiveLink.PeerOf(other);
            if (peer == null) return other;                         // llegó a un equipo
            if (!seen.Add(peer)) return null;
            current = peer;                                         // salta el cableado fijo
        }
    }

    Dictionary<string, Link> ComputeWanted()
    {
        var wanted = new Dictionary<string, Link>();
        var used = new HashSet<string>();
        foreach (var c in cables.Values)
        {
            AddPath(c.PortA, wanted, used);
            AddPath(c.PortB, wanted, used);
        }
        return wanted;
    }

    void AddPath(PortSocket start, Dictionary<string, Link> wanted, HashSet<string> used)
    {
        if (start == null || PassiveLink.PeerOf(start) != null) return;
        var end = Trace(start);
        if (end == null || !TryResolve(start, out var a) || !TryResolve(end, out var b)) return;

        // Orden fijo para que el camino tenga el mismo id se recorra desde donde se recorra
        if (string.CompareOrdinal(a.ToString(), b.ToString()) > 0)
        {
            (a, b) = (b, a);
            (start, end) = (end, start);
        }
        string ka = a.ToString(), kb = b.ToString();
        if (ka == kb) return;
        string id = MakeId(a, b);
        if (wanted.ContainsKey(id)) return;
        if (used.Contains(ka) || used.Contains(kb))
        {
            WarnOnce($"[LabBridge] Dos puertos apuntan a la misma interfaz ({ka} / {kb}). Revisa 'overrides'.");
            return;
        }
        used.Add(ka); used.Add(kb);
        wanted[id] = new Link { Id = id, A = a, B = b, PortA = start, PortB = end };
    }

    // Válido para bridge_api.py: [A-Za-z0-9_.-], máximo 40 caracteres.
    static string MakeId(LabEndpoint a, LabEndpoint b)
    {
        string id = $"L_{a.Node}-{a.Iface}_{b.Node}-{b.Iface}";
        if (id.Length <= 40) return id;
        uint h = 2166136261;                       // FNV-1a: estable entre sesiones
        foreach (char ch in id) h = unchecked((h ^ ch) * 16777619);
        return $"L_{h:x8}";
    }

    void TopologyChanged()
    {
        SyncLeds();          // los LED se apagan en el acto al romperse el camino
        MarkDirty();
    }

    // ---------- Cola de trabajo (enlaces deseados vs. aplicados) ----------
    void MarkDirty()
    {
        dirty = true;
        if (!workerRunning) _ = WorkerAsync();
    }

    async Task WorkerAsync()
    {
        workerRunning = true;
        try
        {
            if (startupTask != null) await startupTask;   // no tocar el backend hasta la limpieza inicial

            while (dirty && !cts.IsCancellationRequested)
            {
                dirty = false;
                await ReconcileAsync();
            }
        }
        catch (Exception e) { if (!(e is OperationCanceledException)) Debug.LogException(e); }
        finally { workerRunning = false; }
    }

    async Task ReconcileAsync()
    {
        var failed = new HashSet<string>();   // se reintentan con el próximo evento
        // El estado deseado puede cambiar mientras esperamos al backend: se recalcula en cada vuelta.
        while (!cts.IsCancellationRequested)
        {
            var wanted = ComputeWanted();

            // 1) Primero borrar lo que sobra (libera interfaces)
            Link stale = null;
            foreach (var l in applied.Values)
                if (!failed.Contains(l.Id) && (!wanted.TryGetValue(l.Id, out var w) || !l.Same(w))) { stale = l; break; }
            if (stale != null)
            {
                bool ok = await TryAsync(t => backend.DeleteLinkAsync(stale.Id, t),
                                         $"borrar enlace {stale.A} <-> {stale.B}", stale);
                if (!ok) { failed.Add(stale.Id); continue; }
                SetLeds(stale, false);
                applied.Remove(stale.Id);
                Debug.Log($"[LabBridge] Enlace eliminado ({stale.A} <-> {stale.B})");
                continue;
            }

            // 2) Crear lo que falta
            Link add = null;
            foreach (var l in wanted.Values)
                if (!failed.Contains(l.Id) && !applied.ContainsKey(l.Id)) { add = l; break; }
            if (add == null) break;   // deseado == aplicado

            LinkStatus st = null;
            bool created = await TryAsync(async t => st = await backend.CreateLinkAsync(add.Id, add.A, add.B, t),
                                          $"crear enlace {add.A} <-> {add.B}", add);
            if (!created) { failed.Add(add.Id); continue; }
            add.Up = st.Up;
            applied[add.Id] = add;
            Debug.Log($"[LabBridge] Enlace creado ({add.A} <-> {add.B}) up={st.Up}");
            SyncLeds();
        }
        SyncLeds();
    }

    // Ejecuta una operación con reintentos solo ante fallos transitorios (red/timeout/5xx de paso).
    async Task<bool> TryAsync(Func<CancellationToken, Task> op, string what, Link link = null)
    {
        // Con un laboratorio viejo o apagado, los enlaces de las reservas avisan una sola vez
        bool reserva = link != null && (EsReserva(link.A.Node) || EsReserva(link.B.Node));
        try
        {
            for (int attempt = 1; attempt <= Mathf.Max(1, maxRetries); attempt++)
            {
                try { await op(cts.Token); return true; }
                catch (LabBackendException e)
                {
                    if (!e.Retryable || attempt >= maxRetries)
                    {
                        if (reserva) WarnOnce("[LabBridge] El laboratorio no admite los equipos de reserva o no responde: " + e.Message);
                        else Debug.LogError($"[LabBridge] No se pudo {what}: {e.Message}");
                        return false;
                    }
                    if (!reserva) Debug.LogWarning($"[LabBridge] {what}: {e.Message} (reintento {attempt}/{maxRetries - 1})");
                }
                await Task.Delay(TimeSpan.FromSeconds(0.5 * Math.Pow(2, attempt - 1)), cts.Token);
            }
        }
        catch (OperationCanceledException) { }
        return false;
    }

    // ---------- LED ----------
    // Encendido = enlace aplicado + camino todavía completo + backend 'up'.
    void SyncLeds()
    {
        if (applied.Count == 0) return;
        var wanted = ComputeWanted();
        var on = new List<Link>();
        foreach (var l in applied.Values)
        {
            if (l.Up && wanted.TryGetValue(l.Id, out var w) && l.Same(w))
            {
                l.PortA = w.PortA; l.PortB = w.PortB;
                on.Add(l);
            }
            else SetLeds(l, false);
        }
        foreach (var l in on) SetLeds(l, true);   // encender al final: gana a un enlace viejo
    }

    static void SetLeds(Link l, bool on)
    {
        // Solo se enciende un puerto si su conector sigue encajado
        if (l.PortA != null) l.PortA.SetLinkLed(on && l.PortA.ConnectedPlug != null);
        if (l.PortB != null) l.PortB.SetLinkLed(on && l.PortB.ConnectedPlug != null);
    }

    // Consulta periódica del estado real (por si el enlace cae o sube por otra causa)
    async Task StatusLoopAsync()
    {
        try
        {
            while (!cts.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(statusPollSeconds), cts.Token);
                if (workerRunning) continue;

                var snapshot = new List<Link>(applied.Values);   // copia: puede cambiar mientras esperamos
                foreach (var l in snapshot)
                {
                    if (workerRunning || !applied.ContainsKey(l.Id)) continue;
                    try
                    {
                        var st = await backend.GetLinkStatusAsync(l.Id, cts.Token);
                        l.Up = st.Up;
                        SyncLeds();
                    }
                    catch (LabBackendException) { /* se verá en el siguiente ciclo */ }
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Debug.LogException(e); }
    }

    // ---------- Arranque ----------
    async Task StartupAsync()
    {
        try
        {
            await backend.HealthAsync(cts.Token);
            Debug.Log($"[LabBridge] Backend OK en {baseUrl}");

            if (cleanBackendOnStart)
            {
                var ids = await backend.ListLinksAsync(cts.Token);
                foreach (var id in ids)
                {
                    await backend.DeleteLinkAsync(id, cts.Token);
                    Debug.Log($"[LabBridge] Limpieza: cable residual {id} eliminado del backend");
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (LabBackendException e)
        {
            Debug.LogWarning($"[LabBridge] Backend no disponible en {baseUrl}: {e.Message}. " +
                             "Arranca bridge_api.py en WSL; los cables se reintentarán al enchufarlos.");
        }
    }
}
