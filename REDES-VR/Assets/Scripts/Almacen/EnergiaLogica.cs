// =============================================================================
// EnergiaLogica.cs  -  REDES-VR (hito 3): encendido sin UnityEngine (se prueba fuera del editor).
// Manda Unity: el equipo esta encendido en el laboratorio solo si aqui tiene corriente Y el
// interruptor puesto. EnergiaNodo lleva el laboratorio hasta ese estado, de una orden en una
// (las pulsaciones rapidas no se pisan: al volver cada respuesta se mira lo ultimo pedido).
// =============================================================================
using System;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

public enum EstadoEnergia { SinCorriente, Apagado, Encendiendo, Encendido, Error }

public struct PowerInfo
{
    public bool On;
    public string Power;        // "on" | "off" | "booting"
}

public sealed class EnergiaError : Exception
{
    public readonly int Codigo;          // 0 = sin respuesta HTTP
    public readonly bool SinLaboratorio; // apagado, viejo (404) o sin desplegar (409)
    public EnergiaError(string msg, int codigo, bool sinLab) : base(msg) { Codigo = codigo; SinLaboratorio = sinLab; }
}

public interface IEnergiaRest
{
    Task<PowerInfo> Leer(string nodo, CancellationToken ct);
    Task<PowerInfo> Poner(string nodo, bool on, CancellationToken ct);
}

/// <summary>GET/POST /devices/{nodo}/power de bridge_api.py.</summary>
public sealed class EnergiaRest : IEnergiaRest, IDisposable
{
    readonly HttpClient http;

    public EnergiaRest(string baseUrl, float segundos = 45f)
        => http = new HttpClient { BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(segundos) };

    public void Dispose() => http.Dispose();

    public Task<PowerInfo> Leer(string nodo, CancellationToken ct) => Pedir(HttpMethod.Get, nodo, null, ct);
    public Task<PowerInfo> Poner(string nodo, bool on, CancellationToken ct) => Pedir(HttpMethod.Post, nodo, on ? "{\"on\":true}" : "{\"on\":false}", ct);

    static readonly Regex RxOn = new Regex("\"on\"\\s*:\\s*(true|false)");
    static readonly Regex RxPower = new Regex("\"power\"\\s*:\\s*\"(\\w+)\"");
    static readonly Regex RxError = new Regex("\"error\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");

    public static bool Interpretar(string json, out PowerInfo info)
    {
        info = default;
        var on = RxOn.Match(json ?? "");
        if (!on.Success) return false;
        info.On = on.Groups[1].Value == "true";
        var p = RxPower.Match(json);
        info.Power = p.Success ? p.Groups[1].Value : info.On ? "on" : "off";
        return true;
    }

    async Task<PowerInfo> Pedir(HttpMethod metodo, string nodo, string json, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(metodo, "devices/" + Uri.EscapeDataString(nodo) + "/power");
            if (json != null) req.Content = new StringContent(json, Encoding.UTF8, "application/json");
            using var resp = await http.SendAsync(req, ct);
            string cuerpo = await resp.Content.ReadAsStringAsync();
            int codigo = (int)resp.StatusCode;
            if (!resp.IsSuccessStatusCode)
            {
                var e = RxError.Match(cuerpo);
                throw new EnergiaError("HTTP " + codigo + (e.Success ? ": " + e.Groups[1].Value : ""), codigo, codigo == 404 || codigo == 409);
            }
            if (!Interpretar(cuerpo, out var info)) throw new EnergiaError("respuesta no valida", codigo, false);
            return info;
        }
        catch (HttpRequestException e) { throw new EnergiaError("sin conexion (" + e.Message + ")", 0, true); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new EnergiaError("sin respuesta a tiempo", 0, false); }
    }
}

public sealed class EnergiaNodo : IDisposable
{
    public readonly string Nodo;
    readonly IEnergiaRest rest;
    readonly Func<int, CancellationToken, Task> espera;
    readonly CancellationTokenSource cts = new CancellationTokenSource();

    bool corriente, interruptor, arrancado, error, trabajando;
    bool? lab;                  // null = no se sabe
    int version;
    Task tarea = Task.CompletedTask;
    int reintentoVersion = -1;
    const int EsperaMin = 2000, EsperaMax = 60000;   // ms entre reintentos de apagado

    public event Action Cambio;
    public event Action<EnergiaError> Fallo;

    public EnergiaNodo(string nodo, IEnergiaRest rest, Func<int, CancellationToken, Task> espera = null)
    {
        Nodo = nodo; this.rest = rest;
        this.espera = espera ?? ((ms, ct) => Task.Delay(ms, ct));
    }

    public bool Quiere => corriente && interruptor;
    public bool? Laboratorio => lab;

    public EstadoEnergia Estado =>
        !corriente ? EstadoEnergia.SinCorriente :
        !interruptor ? EstadoEnergia.Apagado :
        error ? EstadoEnergia.Error :
        lab == true && arrancado ? EstadoEnergia.Encendido : EstadoEnergia.Encendiendo;

    public Task Poner(bool conCorriente, bool encendido)
    {
        if (conCorriente == corriente && encendido == interruptor && !error) return tarea;
        bool antes = Quiere, fallaba = error;
        corriente = conCorriente; interruptor = encendido; error = false;
        version++;
        if (antes == Quiere && !fallaba) { Cambio?.Invoke(); return tarea; }
        if (!trabajando) lab = null;            // se pregunta antes de mandar
        Cambio?.Invoke();
        return Trabajar();
    }

    /// <summary>Al arrancar: lee el laboratorio y lo deja como se ve aqui.</summary>
    public Task Sincronizar()
    {
        version++; error = false;
        if (!trabajando) lab = null;
        return Trabajar();
    }

    Task Trabajar()
    {
        if (!trabajando) tarea = Bucle();
        return tarea;
    }

    async Task Bucle()
    {
        trabajando = true;
        var ct = cts.Token;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                int v = version;
                try
                {
                    if (lab == null) Anotar(await rest.Leer(Nodo, ct));
                    if (v == version && lab != Quiere) Anotar(await rest.Poner(Nodo, Quiere, ct));
                    for (int i = 0; v == version && Quiere && lab == true && !arrancado && i < 20; i++)
                    {
                        await espera(1000, ct);
                        if (v == version) Anotar(await rest.Leer(Nodo, ct));
                    }
                    if (v == version && (lab != Quiere || (Quiere && !arrancado)))
                        throw new EnergiaError("el equipo no llego a " + (Quiere ? "encender" : "apagarse"), 200, false);
                }
                catch (EnergiaError e)
                {
                    lab = null; arrancado = false;
                    if (v == version)
                    {
                        error = true; Fallo?.Invoke(e);
                        if (!Quiere && reintentoVersion != v) { reintentoVersion = v; _ = Reintentar(v); }
                    }
                }
                Cambio?.Invoke();
                if (v == version) break;
            }
        }
        catch (OperationCanceledException) { }
        finally { trabajando = false; }
    }

    // Apagado fallido: se reintenta a 2, 4, 8... hasta cada 60 s, y al volver el laboratorio se
    // lee su estado y se reconcilia. Cualquier orden nueva (version distinta) lo deja sin efecto.
    async Task Reintentar(int v)
    {
        var ct = cts.Token;
        try
        {
            for (int ms = EsperaMin; v == version; ms = Math.Min(ms * 2, EsperaMax))
            {
                await espera(ms, ct);
                if (v != version) break;
                error = false; lab = null;
                await Trabajar();
                if (lab == false) break;
            }
        }
        catch (OperationCanceledException) { }
    }

    void Anotar(PowerInfo p)
    {
        lab = p.On;
        arrancado = p.On && p.Power != "booting";
        Cambio?.Invoke();
    }

    public void Dispose() { cts.Cancel(); Cambio = null; Fallo = null; }

    /// <summary>Por que no se puede sacar del rack (null = se puede).</summary>
    public static string MotivoSacar(bool encendido, bool cableCorriente, int cables) =>
        encendido ? "Apágalo primero" :
        cableCorriente ? "Quita el cable de corriente" :
        cables == 1 ? "Quita el cable (1)" :
        cables > 1 ? "Quita los cables (" + cables + ")" : null;
}
