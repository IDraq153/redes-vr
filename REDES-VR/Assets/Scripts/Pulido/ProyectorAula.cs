// =============================================================================
// ProyectorAula.cs  -  REDES-VR (pulido: "Proyector con YouTube", bloque 2)
// Navegador UWB (CEF) proyectado sobre Pantalla_Proyeccion del aula.
//
// - UN SOLO navegador vivo (Instancia). Con 'mantenerEncendido' (por defecto) solo el boton lo apaga:
//   salir del aula no lo pausa ni lo descarga. Al dar Play (y tras el reinicio total) empieza SIEMPRE apagado,
//   sin navegador: solo lo enciende un boton. Apagado libera ~1,2 GB.
//   Con 'mantenerEncendido' = false: como antes (pausa al salir, descarga a 'distanciaDescarga' m).
// - Comprobacion de distancia: bucle async (Awaitable) cada 'intervalo' s. Nada en Update()
//   (el paquete UWB si usa su propio Update para copiar la textura; lejos del aula se frena).
// - Audio: sale del proceso CEF directo a Windows (no es un AudioSource). "Pseudo-espacial":
//   el volumen del <video> baja con la distancia (JS, en rampa): tenue por la puerta y el pasillo,
//   mudo en el data center y el almacen.
// - Botones: BotonProyector (pared) y ProyectorAtril. Decisiones: ProyectorLogica.
// - Solo el reproductor oficial de YouTube en el navegador (no se extraen streams).
// - Mensajes claros si el engine no arranca, la pagina no carga o YouTube da error de video.
// Lo monta REDES-VR > Pulido > Montar proyector (AulaProyectorBuilder). Usado por ProyectorAtril
// (panel de controles) y ProyectorPantallaInput (rayo/raton sobre la pantalla).
// =============================================================================
using System;
using System.Globalization;
using System.Reflection;
using System.Threading;
using TMPro;
using Unity.XR.CoreUtils;
using UnityEngine;
using VoltstroStudios.UnityWebBrowser;
using VoltstroStudios.UnityWebBrowser.Communication;
using VoltstroStudios.UnityWebBrowser.Core;
using VoltstroStudios.UnityWebBrowser.Core.Engines;
using VoltstroStudios.UnityWebBrowser.Input;
using VoltstroStudios.UnityWebBrowser.Shared;
using VoltstroStudios.UnityWebBrowser.Shared.Events;

public class ProyectorAula : MonoBehaviour
{
    public static ProyectorAula Instancia { get; private set; }
    public enum Estado { Apagado, Encendiendo, Activo, Pausado, Error }

    [Header("Escena (lo asigna el builder)")]
    public Renderer pantalla;            // quad con REDES-VR/Proyeccion
    public Renderer haz;                 // cono de luz (REDES-VR/HazProyector)
    public Light luzPantalla;            // resplandor suave delante de la pantalla
    public GameObject avisoRaiz;         // fondo + texto de avisos sobre la pantalla
    public TextMeshProUGUI avisoTexto;
    public Vector3 aulaCentro, aulaTam;  // caja del aula (mundo)

    [Header("UWB")]
    public Engine engine;
    public CommunicationLayer comunicacion;
    public WebBrowserInputHandler entrada;
    public int ancho = 1280, alto = 800;
    public string urlInicio = "https://www.youtube.com";

    [Header("Comportamiento")]
    [Tooltip("Solo el boton apaga el proyector: salir del aula no lo pausa ni lo descarga.")]
    public bool mantenerEncendido = true;
    public float intervalo = 0.5f;
    [Tooltip("Metros fuera del aula a partir de los cuales se descarga el navegador.")]
    public float distanciaDescarga = 6f;
    [Range(0f, 1f)] public float volumen = 0.7f;
    public float distVolCompleto = 3f, distVolMinimo = 9f;
    [Range(0f, 1f)] public float volMinimoDentro = 0.25f;
    [Tooltip("X del centro del pasillo (la puerta del aula) y metros que se oye desde la pared de la puerta.")]
    public float pasilloX = 0f, alcancePasillo = 5.2f;
    public float timeoutArranque = 20f, timeoutCarga = 25f;

    public Estado EstadoActual { get; private set; } = Estado.Apagado;
    public string UrlActual { get; private set; } = "";
    public string Titulo { get; private set; } = "";
    public bool Encendido => EstadoActual == Estado.Encendiendo || EstadoActual == Estado.Activo || EstadoActual == Estado.Pausado;
    /// <summary>Lo que hara la pulsacion: apagar, o encender (apagado) o reintentar (error).</summary>
    public bool PulsarApaga => EstadoActual != Estado.Apagado && EstadoActual != Estado.Error;
    public event Action Cambio;

    WebBrowserUIBasic _web;
    XROrigin _origin;
    Bounds _aula;
    SynchronizationContext _main;
    CancellationTokenSource _cts;
    MaterialPropertyBlock _mpb;
    float _factorDist = 1f, _volAplicado = -1f, _inicioCarga;
    bool _cargando, _mudo, _lejos;
    int _cargaId, _avisoId, _sinRespuesta, _ticks;
    readonly ProyectorLogica _logica = new ProyectorLogica();

    const float PausaEntreNavegadores = 1.5f;       // el engine anterior libera puertos y cache
    static float _ultimoCierre = -100f;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void PrepararEstaticos() { Instancia = null; _ultimoCierre = -100f; }
    string _urlPendiente, _ultimoError = "";
    static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");

    // ------------------------------------------------------------------ ciclo de vida
    void Awake()
    {
        if (Instancia != null && Instancia != this)
        {
            Debug.LogWarning("[Proyector] Ya hay un proyector activo: este se desactiva (un solo navegador).");
            enabled = false;
            return;
        }
        Instancia = this;
        _main = SynchronizationContext.Current;
        _aula = new Bounds(aulaCentro, aulaTam);
        _mpb = new MaterialPropertyBlock();
        MostrarImagen(false);
        AvisoApagado();
    }

    void OnEnable()
    {
        if (Instancia != this) return;
        _cts = new CancellationTokenSource();
        _ = Bucle(_cts.Token);
    }

    void OnDisable()
    {
        _cts?.Cancel(); _cts?.Dispose(); _cts = null;
        if (Instancia != this) return;
        Descargar();
    }

    void OnDestroy() { if (Instancia == this) Instancia = null; }

    async Awaitable Bucle(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Awaitable.WaitForSecondsAsync(intervalo, ct); }
            catch (OperationCanceledException) { return; }
            try { Tick(); }
            catch (Exception e) { Debug.LogWarning("[Proyector] " + e.Message); }
        }
    }

    void Tick()
    {
        if (_origin == null) _origin = FindAnyObjectByType<XROrigin>();
        Transform cam = _origin != null && _origin.Camera != null ? _origin.Camera.transform
                      : (Camera.main != null ? Camera.main.transform : null);
        if (cam == null) return;
        Vector3 cab = cam.position;
        bool dentro = _aula.Contains(cab);
        float fuera = dentro ? 0f : Mathf.Sqrt(_aula.SqrDistance(cab));

        float d = pantalla != null ? Vector3.Distance(cab, pantalla.bounds.center) : 0f;
        float t = Mathf.Clamp01((d - distVolCompleto) / Mathf.Max(0.1f, distVolMinimo - distVolCompleto));
        float ganancia = ProyectorLogica.Ganancia(cab.x - _aula.center.x, cab.z - _aula.center.z,
            _aula.extents.x, _aula.extents.z, cab.x - pasilloX, alcancePasillo);
        _factorDist = Mathf.Lerp(1f, volMinimoDentro, t) * ganancia;
        _lejos = fuera > 1.5f;
        _ticks++;

        var accion = ProyectorLogica.Decidir(Situacion(), dentro, fuera > distanciaDescarga, mantenerEncendido);
        switch (accion)
        {
            case ProyectorLogica.Accion.Pausar: Pausar(); break;
            case ProyectorLogica.Accion.Reanudar: Reanudar(); break;
            case ProyectorLogica.Accion.Descargar: EstadoActual = Estado.Apagado; Descargar(); break;
        }
        if (EstadoActual == Estado.Activo) Vigilar();
    }

    ProyectorLogica.Situacion Situacion()
    {
        switch (EstadoActual)
        {
            case Estado.Apagado: return ProyectorLogica.Situacion.Apagado;
            case Estado.Activo: return ProyectorLogica.Situacion.Activo;
            case Estado.Pausado: return ProyectorLogica.Situacion.Pausado;
            case Estado.Error: return ProyectorLogica.Situacion.Error;
            default: return ProyectorLogica.Situacion.Encendiendo;
        }
    }

    void Vigilar()
    {
        if (!_logica.Latido(Listo)) { Fallo("El navegador dejo de responder. Pulsa el boton para reintentar."); return; }
        AplicarVolumen(_ticks % 4 == 0);     // YouTube puede restablecer su volumen en un video nuevo
        if (_cargando && Time.unscaledTime - _inicioCarga > timeoutCarga)
        {
            _cargando = false;
            Aviso("La pagina no termino de cargar. Revisa la conexion a internet y pulsa Recargar.", 10f, true);
        }
        // Lejos del aula la textura se copia solo una vez por tick (el video y el audio siguen en CEF).
        if (_web == null) return;
        _web.enabled = true;
        if (_lejos) _ = FrenarDibujo(_web);
    }

    async Awaitable FrenarDibujo(WebBrowserUIBasic web)
    {
        try
        {
            await Awaitable.NextFrameAsync(destroyCancellationToken);
            await Awaitable.NextFrameAsync(destroyCancellationToken);
        }
        catch (OperationCanceledException) { return; }
        if (web != null && web == _web && _lejos && EstadoActual == Estado.Activo) web.enabled = false;
    }

    // ------------------------------------------------------------------ encender / apagar
    /// <summary>Solo lo llaman los botones de encendido y los reintentos tras un error.</summary>
    public void Encender()
    {
        if (_web != null || EstadoActual == Estado.Encendiendo) return;
        EstadoActual = Estado.Encendiendo;
        Titulo = ""; _ultimoError = "";
        _logica.Latido(true);
        Aviso("Encendiendo el proyector...", 0f, false);
        Notificar();
        _ = CrearNavegador(++_cargaId);
    }

    async Awaitable CrearNavegador(int id)
    {
        while (Time.realtimeSinceStartup - _ultimoCierre < PausaEntreNavegadores)
        {
            try { await Awaitable.WaitForSecondsAsync(0.1f, destroyCancellationToken); }
            catch (OperationCanceledException) { return; }
            if (id != _cargaId) return;
        }
        if (id != _cargaId || _web != null || !isActiveAndEnabled) return;
        try
        {
            var go = new GameObject("UWB_Navegador");
            go.SetActive(false);                                   // configurar antes de Start()
            go.transform.SetParent(transform, false);
            _web = go.AddComponent<WebBrowserUIBasic>();            // agrega RawImage (no se muestra)
            _web.inputHandler = entrada;
            _web.disableMouseInputs = true;                         // la entrada la manda ProyectorPantallaInput
            _web.disableKeyboardInputs = true;
            var c = _web.browserClient;
            c.engine = engine;
            c.communicationLayer = comunicacion;
            c.initialUrl = string.IsNullOrEmpty(_urlPendiente) ? urlInicio : _urlPendiente;
            _urlPendiente = null;
            c.windowlessFrameRate = 30;
            c.backgroundColor = new Color32(0, 0, 0, 255);
            c.jsMethodManager.jsMethodsEnable = true;
            FijarResolucion(c, ancho, alto);
            try { c.RegisterJsMethod<string>("RedesVrVideoError", t => Main(() => ErrorDeVideo(t))); }
            catch (Exception e) { Debug.LogWarning("[Proyector] Sin aviso de errores de video: " + e.Message); }
            c.OnLoadStart += u => Main(() => { _cargando = true; _inicioCarga = Time.unscaledTime; });
            c.OnLoadFinish += u => Main(() => AlTerminarCarga(u));
            c.OnUrlChanged += u => Main(() => AlCambiarUrl(u));
            c.OnTitleChange += t => Main(() => { Titulo = t ?? ""; Notificar(); });
            go.SetActive(true);
            _ = EsperarArranque(id);
        }
        catch (Exception e) { Fallo("No se pudo iniciar el navegador: " + e.Message); }
        Notificar();
    }

    async Awaitable EsperarArranque(int id)
    {
        float t0 = Time.unscaledTime;
        while (Time.unscaledTime - t0 < timeoutArranque)
        {
            try { await Awaitable.WaitForSecondsAsync(0.1f, destroyCancellationToken); }
            catch (OperationCanceledException) { return; }
            if (id != _cargaId || _web == null) return;
            var c = _web.browserClient;
            if (c.HasDisposed) break;
            if (c.ReadySignalReceived && c.IsConnected && c.BrowserTexture != null)
            {
                pantalla.GetPropertyBlock(_mpb);
                _mpb.SetTexture(BaseMapId, c.BrowserTexture);
                pantalla.SetPropertyBlock(_mpb);
                MostrarImagen(true);
                EstadoActual = Estado.Activo;
                OcultarAviso();
                AplicarVolumen(true);
                Notificar();
                return;
            }
        }
        if (id == _cargaId) Fallo("El navegador (CEF) no arranco. Revisa la Console; pulsa Encender para reintentar.");
    }

    /// <summary>Apagado pedido por el usuario: libera el navegador.</summary>
    public void Apagar()
    {
        EstadoActual = Estado.Apagado;
        Descargar();
    }

    /// <summary>Una pulsacion de cualquiera de los botones (con antirrebote).</summary>
    public void AlternarEncendido()
    {
        if (!_logica.Pulsar(Time.unscaledTime)) return;
        if (PulsarApaga) Apagar();
        else
        {
            if (EstadoActual == Estado.Error) EstadoActual = Estado.Apagado;
            Encender();
        }
    }

    void Pausar()
    {
        Js("document.querySelectorAll('video,audio').forEach(function(e){e.pause();});");
        Mudo(true);
        EstadoActual = Estado.Pausado;
        Notificar();
    }

    void Reanudar()
    {
        Mudo(false); _mudo = false;
        EstadoActual = Estado.Activo;
        AplicarVolumen(true);
        Notificar();
    }

    void Descargar()
    {
        _cargaId++;
        _cargando = false;
        if (_web != null)
        {
            var go = _web.gameObject;
            _web = null;
            _ultimoCierre = Time.realtimeSinceStartup;
            if (go != null) Destroy(go);                           // OnDestroy de UWB cierra el engine
        }
        if (pantalla != null) { _mpb?.Clear(); pantalla.SetPropertyBlock(_mpb); }
        MostrarImagen(false);
        _volAplicado = -1f;
        _mudo = false;
        if (EstadoActual != Estado.Error) { EstadoActual = Estado.Apagado; AvisoApagado(); }
        Notificar();
    }

    void Fallo(string msg)
    {
        Debug.LogWarning("[Proyector] " + msg);
        _ultimoError = msg;
        _cargaId++;
        _cargando = false;
        if (_web != null) { var go = _web.gameObject; _web = null; _ultimoCierre = Time.realtimeSinceStartup; if (go != null) Destroy(go); }
        if (pantalla != null) { _mpb?.Clear(); pantalla.SetPropertyBlock(_mpb); }
        MostrarImagen(false);
        _volAplicado = -1f; _mudo = false;
        EstadoActual = Estado.Error;
        Aviso(msg, 0f, true);
        Notificar();
    }

    // ------------------------------------------------------------------ navegacion
    public bool Listo
    {
        get
        {
            if (_web == null) return false;
            var c = _web.browserClient;
            return c.ReadySignalReceived && c.IsConnected && !c.HasDisposed;
        }
    }

    public void Ir(string entradaUsuario)
    {
        string url = NormalizarUrl(entradaUsuario);
        if (url == null) return;
        if (!Listo)
        {
            _urlPendiente = url;
            // apagado: la direccion queda guardada para cuando se encienda
            if (EstadoActual == Estado.Error) { EstadoActual = Estado.Apagado; Encender(); }
            return;
        }
        try { _web.NavigateUrl(url); } catch (Exception e) { Debug.LogWarning("[Proyector] " + e.Message); }
    }

    public static string NormalizarUrl(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim();
        bool pareceUrl = !s.Contains(" ") && (s.Contains(".") || s.StartsWith("localhost") || s.Contains("://"));
        if (pareceUrl) return s.Contains("://") ? s : "https://" + s;
        return "https://www.youtube.com/results?search_query=" + Uri.EscapeDataString(s);   // texto = busqueda en YouTube
    }

    public void Atras() { if (Listo) Seguro(() => _web.GoBack()); }
    public void Adelante() { if (Listo) Seguro(() => _web.GoForward()); }
    public void Recargar()
    {
        if (EstadoActual == Estado.Encendiendo || EstadoActual == Estado.Apagado) return;
        if (EstadoActual == Estado.Error || _web == null) { EstadoActual = Estado.Apagado; Encender(); return; }
        if (Listo) Seguro(() => _web.Refresh());
    }

    public void PlayPausa()
    {
        Js("(function(){var v=document.querySelector('video');if(!v)return;if(v.paused)v.play();else v.pause();})();");
    }

    public void CambiarVolumen(float delta)
    {
        volumen = Mathf.Clamp01(Mathf.Round((volumen + delta) * 10f) / 10f);
        AplicarVolumen(true);
        Notificar();
    }

    /// <summary>dir = +1 baja la pagina, -1 la sube.</summary>
    public void Desplazar(int dir) => EnviarScroll(new Vector2(0.5f, 0.5f), -dir * 360);

    // ------------------------------------------------------------------ raton (uv: 0..1, origen abajo-izquierda)
    public void EnviarMovimiento(Vector2 uv) { if (Pixel(uv, out var p)) Seguro(() => _web.browserClient.SendMouseMove(p)); }
    public void EnviarClic(Vector2 uv, bool abajo)
    {
        if (Pixel(uv, out var p))
            Seguro(() => _web.browserClient.SendMouseClick(p, 1, MouseClickType.Left, abajo ? MouseEventType.Down : MouseEventType.Up));
    }
    public void EnviarScroll(Vector2 uv, int delta) { if (delta != 0 && Pixel(uv, out var p)) Seguro(() => _web.browserClient.SendMouseScroll(p, delta)); }

    bool Pixel(Vector2 uv, out Vector2 p)
    {
        p = default;
        if (!Listo || EstadoActual != Estado.Activo) return false;
        var tex = _web.browserClient.BrowserTexture;
        float w = tex != null ? tex.width : ancho, h = tex != null ? tex.height : alto;
        p = new Vector2(Mathf.Clamp01(uv.x) * w, (1f - Mathf.Clamp01(uv.y)) * h);
        return true;
    }

    // ------------------------------------------------------------------ eventos del navegador
    const string JsVigia =
        "(function(){if(window.__redesvr)return;window.__redesvr=1;var u='';setInterval(function(){" +
        "var e=document.querySelector('.ytp-error');var t='';" +
        "if(e&&e.offsetParent!==null){t=(e.innerText||'Error de video').replace(/\\s+/g,' ').trim().substring(0,140);}" +
        "if(t!==u){u=t;if(t&&window.uwb&&uwb.ExecuteJsMethod)uwb.ExecuteJsMethod('RedesVrVideoError',t);}},1500);})();";

    void AlTerminarCarga(string url)
    {
        _cargando = false;
        if (EstadoActual == Estado.Error) return;
        if (!string.IsNullOrEmpty(url) && url.Contains("youtube.com")) Js(JsVigia);
        _ = VolumenDiferido();
    }

    void AlCambiarUrl(string url)
    {
        UrlActual = url ?? "";
        if (UrlActual.StartsWith("chrome-error://") || UrlActual.StartsWith("data:text/html,chromewebdata"))
            Aviso("No se pudo abrir la pagina. Revisa la conexion a internet o la direccion.", 10f, true);
        _ = VolumenDiferido();
        Notificar();
    }

    void ErrorDeVideo(string texto)
    {
        Aviso("YouTube no pudo reproducir este video: " + texto + "  Prueba otro video.", 12f, true);
    }

    async Awaitable VolumenDiferido()
    {
        // YouTube fija su volumen al cargar el reproductor: se reaplica un poco despues.
        try { await Awaitable.WaitForSecondsAsync(1.5f, destroyCancellationToken); }
        catch (OperationCanceledException) { return; }
        if (EstadoActual == Estado.Activo) AplicarVolumen(true);
    }

    void AplicarVolumen(bool forzar)
    {
        float v = Mathf.Clamp01(volumen * _factorDist);
        if (v < 0.01f) v = 0f;
        // mudo real solo cuando la rampa hasta cero ya termino (o el navegador acaba de nacer)
        bool mudo = v == 0f && (forzar || _volAplicado == 0f);
        if (mudo != _mudo && (mudo || v > 0f)) { _mudo = mudo; Mudo(mudo); }
        if (!forzar && Mathf.Abs(v - _volAplicado) < 0.01f) return;
        _volAplicado = v;
        Js("(function(v){document.querySelectorAll('video,audio').forEach(function(e){clearInterval(e.__rv);" +
           "var a=e.volume,i=0;e.__rv=setInterval(function(){i++;e.volume=Math.max(0,Math.min(1,a+(v-a)*i/10));" +
           "if(i>=10)clearInterval(e.__rv);},50);});})(" + v.ToString("0.00", CultureInfo.InvariantCulture) + ");");
    }

    // ------------------------------------------------------------------ utilidades
    void Js(string js) { if (Listo) Seguro(() => _web.ExecuteJs(js)); }
    void Mudo(bool m) { if (Listo) Seguro(() => _web.browserClient.AudioMute(m)); }

    static void Seguro(Action a)
    {
        try { a(); }
        catch (Exception e) { Debug.LogWarning("[Proyector] " + e.GetType().Name + ": " + e.Message); }
    }

    void Main(Action a)
    {
        if (_main == null || SynchronizationContext.Current == _main) { a(); return; }
        _main.Post(_ => { if (this != null) a(); }, null);
    }

    void MostrarImagen(bool on)
    {
        if (pantalla != null) pantalla.enabled = on;
        if (haz != null) haz.enabled = on;
        if (luzPantalla != null) luzPantalla.enabled = on;
    }

    public string TextoEstado
    {
        get
        {
            switch (EstadoActual)
            {
                case Estado.Apagado: return "Apagado";
                case Estado.Encendiendo: return "Encendiendo...";
                case Estado.Pausado: return "En pausa (fuera del aula)";
                case Estado.Error: return "Error";
                default: return string.IsNullOrEmpty(Titulo) ? "Listo" : Titulo;
            }
        }
    }

    void Aviso(string texto, float segundos, bool error)
    {
        if (error) Debug.Log("[Proyector] " + texto);
        if (avisoRaiz == null || avisoTexto == null) return;
        int id = ++_avisoId;
        avisoTexto.text = "<noparse>" + texto + "</noparse>";
        avisoTexto.color = error ? new Color(1f, 0.55f, 0.5f) : new Color(0.95f, 0.97f, 1f);
        avisoRaiz.SetActive(true);
        if (segundos > 0f) _ = OcultarLuego(id, segundos);
    }

    async Awaitable OcultarLuego(int id, float s)
    {
        try { await Awaitable.WaitForSecondsAsync(s, destroyCancellationToken); }
        catch (OperationCanceledException) { return; }
        if (id == _avisoId) OcultarAviso();
    }

    void AvisoApagado() => Aviso("Proyector apagado", 0f, false);

    void OcultarAviso() { _avisoId++; if (avisoRaiz != null) avisoRaiz.SetActive(false); }

    void Notificar() { try { Cambio?.Invoke(); } catch (Exception e) { Debug.LogException(e); } }

    // La resolucion es un campo privado serializado de WebBrowserClient: se fija antes de Init().
    static void FijarResolucion(WebBrowserClient c, int w, int h)
    {
        var f = typeof(WebBrowserClient).GetField("resolution", BindingFlags.NonPublic | BindingFlags.Instance);
        if (f == null) { Debug.LogWarning("[Proyector] No encontre WebBrowserClient.resolution"); return; }
        object r = f.GetValue(c);
        var t = r.GetType();
        foreach (var (n, v) in new[] { ("Width", w), ("Height", h) })
        {
            var fi = t.GetField(n);
            if (fi != null) { fi.SetValue(r, Convert.ChangeType(v, fi.FieldType)); continue; }
            var pi = t.GetProperty(n);
            if (pi != null && pi.CanWrite) pi.SetValue(r, Convert.ChangeType(v, pi.PropertyType));
        }
        f.SetValue(c, r);
    }
}
