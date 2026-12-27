// =============================================================================
// ILabBackend.cs  -  REDES-VR (Fase 2; IP Configuration de las PCs: hito 6.5)
// Contrato del backend de red. LabBridge solo conoce esta interfaz, así que
// pasar de Containerlab a GNS3 es escribir otra clase que la implemente.
// =============================================================================
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

/// <summary>Un extremo de cable en el laboratorio: nodo + interfaz (+ IP opcional).</summary>
public readonly struct LabEndpoint
{
    public readonly string Node;
    public readonly string Iface;
    public readonly string Ip;   // null si no hay que configurar IP

    public LabEndpoint(string node, string iface, string ip = null)
    {
        Node = node; Iface = iface; Ip = string.IsNullOrWhiteSpace(ip) ? null : ip;
    }

    public bool Same(LabEndpoint o) => Node == o.Node && Iface == o.Iface && Ip == o.Ip;
    public override string ToString() => $"{Node}:{Iface}";
}

/// <summary>Estado real del enlace en el backend.</summary>
public sealed class LinkStatus
{
    public bool Up;          // true solo si AMBOS extremos están arriba
    public string StateA;    // operstate del extremo A ("up", "down"...) o null si no existe
    public string StateB;
}

/// <summary>Configuración IP de una laptop (GET /pcs/{n}/ipconfig, hito 6.5). Strings null = sin valor.</summary>
public sealed class PcIpConfig
{
    public string Node, Hostname, Mode, Ip, Mask, Gateway, Dns, Mac;
    public int Prefix;
    public bool Connected;       // carrier de eth1 = hay camino de cable completo
    public bool Dhcp => Mode == "dhcp";
}

/// <summary>Respuesta de POST /pcs/{n}/ipconfig.</summary>
public sealed class PcIpResult
{
    public bool Ok;              // false = DHCP sin lease
    public string Message;       // "Configuration applied.", "DHCP request successful."...
    public PcIpConfig Config;
}

/// <summary>Respuesta de POST /pcs/{n}/http (Web Browser de la laptop, servicios S1).</summary>
public sealed class PcHttpResult
{
    public bool Ok;              // true = página recibida
    public string Url;           // URL final pedida ("http://web.lab")
    public string Body;          // HTML (<= 64 KB) si Ok
    public bool Truncated;
    public string Error;         // "Host Name Unresolved", "Request Timeout", "404 Not Found"... si !Ok
}

public sealed class LabBackendException : Exception
{
    public int StatusCode;       // 0 = sin respuesta HTTP (red caída, timeout)
    public bool Retryable;       // true si tiene sentido reintentar
    /// <summary>Texto "error" del servidor tal cual (p. ej. "Invalid IP Address."), o null.</summary>
    public string Detail;
    public LabBackendException(string msg, int status, bool retryable) : base(msg)
    {
        StatusCode = status; Retryable = retryable;
    }
}

public interface ILabBackend
{
    Task<bool> HealthAsync(CancellationToken ct);
    Task<LinkStatus> CreateLinkAsync(string cableId, LabEndpoint a, LabEndpoint b, CancellationToken ct);
    /// <summary>Idempotente: si el cable ya no existe no lanza error.</summary>
    Task DeleteLinkAsync(string cableId, CancellationToken ct);
    Task<LinkStatus> GetLinkStatusAsync(string cableId, CancellationToken ct);
    Task<List<string>> ListLinksAsync(CancellationToken ct);

    // ---- Hito 6.5: ventana IP Configuration de las laptops (pc = 1..10) ----
    Task<PcIpConfig> GetPcIpConfigAsync(int pc, CancellationToken ct);
    /// <summary>gateway/dns pueden ser "" (sin valor). 400 -> LabBackendException con Detail = texto de PT.</summary>
    Task<PcIpResult> SetPcStaticAsync(int pc, string ip, string mask, string gateway, string dns, CancellationToken ct);
    Task<PcIpResult> SetPcDhcpAsync(int pc, CancellationToken ct);

    // ---- Servicios S1: Web Browser de las laptops (wget dentro de la PC: su IP, gateway y DNS) ----
    Task<PcHttpResult> PcHttpGetAsync(int pc, string url, CancellationToken ct);
}
