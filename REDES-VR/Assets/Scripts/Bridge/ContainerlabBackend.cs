// =============================================================================
// ContainerlabBackend.cs  -  REDES-VR (Fase 2)
// Cliente HTTP del servicio bridge_api.py que corre en WSL (Hito 2.2).
// 100% asíncrono (HttpClient + async/await). No se llama nunca desde Update().
// Todas las continuaciones vuelven al hilo principal de Unity (no usamos
// ConfigureAwait(false)), así que es seguro usar JsonUtility aquí.
// =============================================================================
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

[Serializable] internal class CbEndpointDto { public string node; public string iface; public string ip; public string state; }
[Serializable] internal class CbLinkDto { public string cableId; public CbEndpointDto a; public CbEndpointDto b; public bool up; }
[Serializable] internal class CbLinksDto { public CbLinkDto[] links; }
[Serializable] internal class CbErrorDto { public string error; }
[Serializable] internal class CbHealthDto { public bool ok; }
[Serializable] internal class CbPcIpDto
{
    public string node, hostname, mode, ip, mask, gateway, dns, mac;
    public int prefix;
    public bool connected, exists;
}
[Serializable] internal class CbPcIpResultDto { public bool ok; public string message; public CbPcIpDto config; }
[Serializable] internal class CbHttpDto { public bool ok; public string url; public string body; public bool truncated; public string error; }

public sealed class ContainerlabBackend : ILabBackend, IDisposable
{
    readonly HttpClient http;

    public ContainerlabBackend(string baseUrl, float timeoutSeconds = 8f)
    {
        http = new HttpClient
        {
            BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/"),
            Timeout = TimeSpan.FromSeconds(timeoutSeconds)
        };
    }

    public void Dispose() => http.Dispose();

    // ---------- API pública ----------
    public async Task<bool> HealthAsync(CancellationToken ct)
    {
        string body = await SendAsync(HttpMethod.Get, "health", null, ct);
        return JsonUtility.FromJson<CbHealthDto>(body).ok;
    }

    public async Task<LinkStatus> CreateLinkAsync(string cableId, LabEndpoint a, LabEndpoint b, CancellationToken ct)
    {
        string json = "{\"cableId\":" + Q(cableId) + ",\"a\":" + EndpointJson(a) + ",\"b\":" + EndpointJson(b) + "}";
        string body = await SendAsync(HttpMethod.Post, "links", json, ct);
        return ToStatus(JsonUtility.FromJson<CbLinkDto>(body));
    }

    public async Task DeleteLinkAsync(string cableId, CancellationToken ct)
    {
        try { await SendAsync(HttpMethod.Delete, "links/" + Uri.EscapeDataString(cableId), null, ct); }
        catch (LabBackendException e) when (e.StatusCode == 404) { /* ya no existe: objetivo cumplido */ }
    }

    public async Task<LinkStatus> GetLinkStatusAsync(string cableId, CancellationToken ct)
    {
        string body = await SendAsync(HttpMethod.Get, "links/" + Uri.EscapeDataString(cableId), null, ct);
        return ToStatus(JsonUtility.FromJson<CbLinkDto>(body));
    }

    public async Task<List<string>> ListLinksAsync(CancellationToken ct)
    {
        string body = await SendAsync(HttpMethod.Get, "links", null, ct);
        var dto = JsonUtility.FromJson<CbLinksDto>(body);
        var ids = new List<string>();
        if (dto?.links != null) foreach (var l in dto.links) ids.Add(l.cableId);
        return ids;
    }

    // ---------- Hito 6.5: IP Configuration de las laptops ----------
    public async Task<PcIpConfig> GetPcIpConfigAsync(int pc, CancellationToken ct)
    {
        string body = await SendAsync(HttpMethod.Get, "pcs/" + pc + "/ipconfig", null, ct);
        return ToPc(JsonUtility.FromJson<CbPcIpDto>(body));
    }

    public async Task<PcIpResult> SetPcStaticAsync(int pc, string ip, string mask, string gateway, string dns, CancellationToken ct)
    {
        string json = "{\"mode\":\"static\",\"ip\":" + Q(ip ?? "") + ",\"mask\":" + Q(mask ?? "") +
                      ",\"gateway\":" + Q(gateway ?? "") + ",\"dns\":" + Q(dns ?? "") + "}";
        string body = await SendAsync(HttpMethod.Post, "pcs/" + pc + "/ipconfig", json, ct);
        return ToResult(JsonUtility.FromJson<CbPcIpResultDto>(body));
    }

    public async Task<PcIpResult> SetPcDhcpAsync(int pc, CancellationToken ct)
    {
        string body = await SendAsync(HttpMethod.Post, "pcs/" + pc + "/ipconfig", "{\"mode\":\"dhcp\"}", ct);
        return ToResult(JsonUtility.FromJson<CbPcIpResultDto>(body));
    }

    // ---------- Servicios S1: Web Browser ----------
    public async Task<PcHttpResult> PcHttpGetAsync(int pc, string url, CancellationToken ct)
    {
        string body = await SendAsync(HttpMethod.Post, "pcs/" + pc + "/http", "{\"url\":" + Q(url ?? "") + "}", ct);
        var d = JsonUtility.FromJson<CbHttpDto>(body);
        return new PcHttpResult
        {
            Ok = d != null && d.ok, Url = d?.url, Body = d?.body, Truncated = d != null && d.truncated, Error = N(d?.error)
        };
    }

    static string N(string s) => string.IsNullOrEmpty(s) ? null : s;   // JsonUtility deja "" en los null

    static PcIpConfig ToPc(CbPcIpDto d) => d == null ? null : new PcIpConfig
    {
        Node = d.node, Hostname = d.hostname, Mode = d.mode, Ip = N(d.ip), Mask = N(d.mask),
        Gateway = N(d.gateway), Dns = N(d.dns), Mac = N(d.mac), Prefix = d.prefix, Connected = d.connected
    };

    static PcIpResult ToResult(CbPcIpResultDto d) => new PcIpResult
    {
        Ok = d != null && d.ok, Message = d?.message, Config = ToPc(d?.config)
    };

    // ---------- internos ----------
    async Task<string> SendAsync(HttpMethod method, string path, string json, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(method, path);
            if (json != null) req.Content = new StringContent(json, Encoding.UTF8, "application/json");

            using var resp = await http.SendAsync(req, ct);
            string body = await resp.Content.ReadAsStringAsync();
            if (resp.IsSuccessStatusCode) return body;

            int code = (int)resp.StatusCode;
            string msg = null;
            try { msg = JsonUtility.FromJson<CbErrorDto>(body)?.error; } catch { /* cuerpo no JSON */ }
            bool retry = code == 502 || code == 503 || code == 504;   // transitorios
            throw new LabBackendException($"HTTP {code}: {msg ?? resp.ReasonPhrase}", code, retry) { Detail = msg };
        }
        catch (HttpRequestException e)
        {
            throw new LabBackendException(
                $"sin conexión con el backend ({e.Message}). ¿Está corriendo bridge_api.py en WSL?", 0, true);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new LabBackendException("el backend no respondió a tiempo (timeout)", 0, true);
        }
    }

    static LinkStatus ToStatus(CbLinkDto d) => new LinkStatus
    {
        Up = d.up,
        StateA = d.a?.state,
        StateB = d.b?.state
    };

    static string EndpointJson(LabEndpoint e) =>
        "{\"node\":" + Q(e.Node) + ",\"iface\":" + Q(e.Iface) + ",\"ip\":" + Q(e.Ip) + "}";

    // Cadena JSON escapada; null -> null (el servicio acepta "ip": null)
    static string Q(string s) =>
        s == null ? "null" : "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
}
