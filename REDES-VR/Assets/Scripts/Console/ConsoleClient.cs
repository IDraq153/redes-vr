using System;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;

/// <summary>
/// Cliente de consola de REDES-VR (Fase 3). Se conecta a console_server.py por TCP,
/// elige el nodo (r1, sw1...) y reenvia texto en ambos sentidos.
///
/// - Todo es async/await: NADA de red en Update().
/// - Los eventos se disparan en el hilo principal de Unity (seguro para tocar UI),
///   porque cada await se inicia desde el hilo principal.
/// - OnText entrega el texto TAL CUAL llega, con secuencias ANSI (ESC [...);
///   interpretarlas es trabajo del terminal (hito 3.4).
/// - Hito 5.4: la primera linea puede llevar el tamano del terminal ("pc1 80 24"); sin tamano
///   console_server.py usa 100 x 30 (compatible con la terminal del data center).
/// </summary>
public class ConsoleClient : MonoBehaviour
{
    [Header("Servidor de consola (console_server.py)")]
    [Tooltip("Usa 127.0.0.1 (no 'localhost'): evita probar primero IPv6.")]
    public string host = "127.0.0.1";
    public int port = 5001;
    [Min(500)] public int connectTimeoutMs = 3000;

    /// <summary>Conexion establecida y nodo elegido.</summary>
    public event Action OnConnected;
    /// <summary>Texto recibido del equipo (incluye secuencias ANSI).</summary>
    public event Action<string> OnText;
    /// <summary>La conexion se cerro (motivo en el texto). No se dispara si cierras tu con Disconnect().</summary>
    public event Action<string> OnClosed;

    public bool IsConnected => _stream != null;
    /// <summary>Conectando o conectado (para no abrir dos veces la misma sesion).</summary>
    public bool IsBusy => _client != null;

    TcpClient _client;
    NetworkStream _stream;
    Task _sendTail = Task.CompletedTask;   // cola de envio: mantiene el orden de las teclas
    int _session;                          // id de sesion: invalida lecturas/envios viejos
    // Registro de diagnostico (Editor.log): solo nodo y sucesos, nunca lo tecleado.
    string _nodo = "";
    bool _anotarEnvio;

    /// <summary>Conecta con la consola del nodo. cols/rows &gt; 0 = pide ese tamano de PTY al servidor.
    /// Devuelve false si falla (y avisa por OnClosed).</summary>
    public async Task<bool> ConnectAsync(string node, int cols = 0, int rows = 0)
    {
        Disconnect();
        int session = ++_session;
        _nodo = node;
        _anotarEnvio = false;
        var client = new TcpClient { NoDelay = true };   // sin retardo: cada tecla sale al instante
        _client = client;
        try
        {
            Task connect = client.ConnectAsync(host, port);
            // Si vence el tiempo, el error tardio de 'connect' se observa para que no quede huerfano.
            _ = connect.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
            if (await Task.WhenAny(connect, Task.Delay(connectTimeoutMs)) != connect)
                throw new TimeoutException("sin respuesta del servidor de consola");
            await connect;                                // propaga errores (conexion rechazada...)
            if (session != _session) { Close(client); return false; }   // cancelado mientras esperabamos

            _stream = client.GetStream();
            // Primera linea del protocolo: el nodo y, si se pide, el tamano ("pc1 80 24").
            Send(cols > 0 && rows > 0 ? node + " " + cols + " " + rows + "\n" : node + "\n");
            _anotarEnvio = true;
            Debug.Log("[Consola] " + node + ": conectado");
        }
        catch (Exception e)
        {
            Close(client);
            if (session == _session) Debug.LogWarning("[Consola] " + node + ": error al conectar: " + e.Message);
            if (session == _session) OnClosed?.Invoke("No se pudo conectar: " + e.Message);
            return false;
        }

        OnConnected?.Invoke();
        _ = ReadLoopAsync(client, _stream, session);
        return true;
    }

    /// <summary>Envia texto al equipo (teclas). Usa "\r" como Enter, igual que un terminal real.</summary>
    public void Send(string text)
    {
        if (!IsConnected || string.IsNullOrEmpty(text)) return;
        if (_anotarEnvio) { _anotarEnvio = false; Debug.Log("[Consola] " + _nodo + ": primera tecla enviada"); }
        byte[] data = Encoding.UTF8.GetBytes(text);
        _sendTail = SendAfterAsync(_sendTail, _stream, data, _session);
    }

    /// <summary>Cierra la conexion por decision propia (no dispara OnClosed).</summary>
    public void Disconnect()
    {
        _session++;
        if (_client != null) Debug.Log("[Consola] " + _nodo + ": cerrada por el simulador");
        Close(_client);
    }

    void OnDestroy() => Disconnect();

    // ---------------------------------------------------------------- internos

    async Task SendAfterAsync(Task previous, NetworkStream stream, byte[] data, int session)
    {
        try { await previous; } catch { }          // un fallo anterior ya se informo
        if (session != _session) return;
        try
        {
            await stream.WriteAsync(data, 0, data.Length);
        }
        catch (Exception e)
        {
            if (session != _session) return;
            Close(_client);
            Debug.LogWarning("[Consola] " + _nodo + ": error al enviar: " + e.Message);
            OnClosed?.Invoke("Error al enviar: " + e.Message);
        }
    }

    async Task ReadLoopAsync(TcpClient client, NetworkStream stream, int session)
    {
        var buffer = new byte[4096];
        var chars = new char[buffer.Length + 4];
        var decoder = Encoding.UTF8.GetDecoder();    // con estado: no parte caracteres multibyte
        string reason = "conexion cerrada por el servidor";
        bool primera = true;
        try
        {
            while (session == _session)
            {
                int n = await stream.ReadAsync(buffer, 0, buffer.Length);
                if (n <= 0) break;                    // el servidor cerro (p. ej. escribiste 'exit')
                if (session != _session) return;
                if (primera) { primera = false; Debug.Log("[Consola] " + _nodo + ": primera respuesta (" + n + " bytes)"); }
                int c = decoder.GetChars(buffer, 0, n, chars, 0);
                if (c > 0) OnText?.Invoke(new string(chars, 0, c));
            }
        }
        catch (Exception e) when (e is IOException || e is SocketException ||
                                  e is ObjectDisposedException || e is InvalidOperationException)
        {
            if (session != _session) return;          // lo cerramos nosotros
            reason = e.Message;
        }

        if (session != _session) return;
        Close(client);
        Debug.Log("[Consola] " + _nodo + ": conexion cerrada: " + reason);
        OnClosed?.Invoke(reason);
    }

    void Close(TcpClient client)
    {
        try { client?.Close(); } catch { }
        if (ReferenceEquals(client, _client)) { _client = null; _stream = null; }
    }
}
