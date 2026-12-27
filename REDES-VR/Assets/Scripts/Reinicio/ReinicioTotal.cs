// =============================================================================
// ReinicioTotal.cs  -  REDES-VR: deja todo como al arrancar (laboratorio y escena).
//
//   1. POST /reset en bridge_api.py (WSL) y se espera con GET /reset hasta "listo".
//   2. Se descarga la escena, se borra lo guardado (almacen_montaje.json) y se vuelve a cargar.
//      Recargar es lo mas fiable: cables, sillas, puertas, equipos, pizarra, laptops y consolas
//      nacen otra vez del archivo de la escena. Los enlaces que la escena enchufe al cargar los
//      crea LabBridge DESPUES del borrado.
//
// INSPECTOR: nada. Se instala solo (un objeto DontDestroyOnLoad "ReinicioTotal").
// Botones: BotonReinicio. Tecla en teclado: F9 (dos veces). Nada en Update().
// =============================================================================
using System;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

public class ReinicioTotal : MonoBehaviour
{
    public const string TextoConfirmar = "¿Seguro? Se borra toda la configuración. Pulsa otra vez";
    public const string TextoListo = "Listo";
    public const string TextoSinLab = "El laboratorio no responde. Pulsa otra vez para reiniciar solo la escena";
    public const string TextoLabViejo = "El laboratorio responde pero no tiene /reset: falta actualizar WSL. Pulsa otra vez para reiniciar solo la escena";

    const string UrlPorDefecto = "http://127.0.0.1:5000";
    const string ArchivoAlmacen = "almacen_montaje.json";
    const float EsperaMaxima = 180f;

    [Serializable] class Respuesta
    {
        public string estado, paso, error;
        public int progreso;
        public bool borrado;
        public string[] fallos;
    }

    enum Resultado { Bien, ConFallos, Ocupado, SinRespuesta, SinEndpoint }

    static ReinicioTotal actual;
    /// <summary>Lo que muestran los botones y el aviso del modo PC ("" = nada).</summary>
    public static string Mensaje { get; private set; } = "";
    public static event Action Cambio;

    readonly ReinicioLogica logica = new ReinicioLogica();
    InputAction tecla;
    GameObject aviso;
    TextMeshProUGUI avisoTexto;
    string detalle = "";
    bool borrado;          // el laboratorio llego a borrar algo en este intento
    int escenas;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void Preparar() { actual = null; Mensaje = ""; Cambio = null; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Instalar()
    {
        if (actual != null) return;
        if (SceneManager.GetActiveScene().name.StartsWith("InitTestScene", StringComparison.Ordinal)) return;
        var go = new GameObject("ReinicioTotal");
        DontDestroyOnLoad(go);
        actual = go.AddComponent<ReinicioTotal>();
    }

    /// <summary>Una pulsacion del boton o de la tecla (la primera pide confirmacion).</summary>
    public static void Pulsar() { if (actual != null) actual.Pulsacion(); }

    /// <summary>Sin confirmacion (menu del Editor).</summary>
    public static void Ahora()
    {
        if (actual == null || actual.logica.Actual == ReinicioLogica.Estado.Trabajando) return;
        actual.logica.Empezar();
        _ = actual.Ejecutar(false);
    }

    void Awake()
    {
        tecla = new InputAction("ReiniciarTodo", InputActionType.Button, "<Keyboard>/f9");
        tecla.performed += AlPulsarTecla;
        tecla.Enable();
    }

    void OnDestroy()
    {
        if (tecla == null) return;
        tecla.performed -= AlPulsarTecla;
        tecla.Disable();
        tecla.Dispose();
    }

    void AlPulsarTecla(InputAction.CallbackContext c) => Pulsacion();

    void Pulsacion()
    {
        switch (logica.Pulsar(Time.unscaledTime))
        {
            case ReinicioLogica.Accion.Pedir:
                Decir(TextoConfirmar);
                _ = Caducar(ReinicioLogica.Caducidad);
                break;
            case ReinicioLogica.Accion.Todo: _ = Ejecutar(false); break;
            case ReinicioLogica.Accion.SoloEscena: _ = Ejecutar(true); break;
        }
    }

    async Awaitable Caducar(float segundos)
    {
        int turno = logica.Turno;
        try
        {
            await Awaitable.WaitForSecondsAsync(segundos, destroyCancellationToken);
            if (logica.Turno != turno) return;
            if (logica.Actual != ReinicioLogica.Estado.Reposo) logica.Terminar();
            Decir("");
        }
        catch (OperationCanceledException) { }
    }

    async Awaitable Ejecutar(bool soloEscena)
    {
        var puentes = FindObjectsByType<LabBridge>(FindObjectsInactive.Exclude);
        string url = puentes.Length > 0 ? puentes[0].baseUrl : UrlPorDefecto;
        try
        {
            var resultado = Resultado.Bien;
            string aviso = null;   // fallos que se cuentan despues de recargar
            if (!soloEscena)
            {
                // sin puente: nada de crear ni borrar enlaces mientras se vacia el laboratorio
                Encender(puentes, false);
                Decir("Reiniciando…");
                resultado = await Laboratorio(url);
                if (resultado == Resultado.ConFallos)
                    aviso = "El laboratorio tuvo fallos: " + detalle + ". Pulsa para reintentar";
                // si ya borro algo, la escena no puede seguir mostrando lo de antes: se recarga igual
                if (resultado != Resultado.Bien && !(resultado == Resultado.ConFallos && borrado))
                {
                    Encender(puentes, true);
                    if (resultado == Resultado.ConFallos || resultado == Resultado.Ocupado)
                    {
                        logica.Terminar();
                        Decir(aviso ?? "No se puede reiniciar ahora: " + detalle);
                        _ = Caducar(20f);
                    }
                    else
                    {
                        logica.Ofrecer(Time.unscaledTime);
                        Decir(resultado == Resultado.SinEndpoint ? TextoLabViejo : TextoSinLab);
                        _ = Caducar(ReinicioLogica.CaducidadEscena);
                    }
                    return;
                }
            }

            Decir(soloEscena || aviso != null ? "Reiniciando la escena…" : "Reiniciando la escena… 99 %");
            await Recargar();
            logica.Terminar();
            Decir(aviso ?? (soloEscena ? "Listo (solo la escena: el laboratorio no se ha tocado)" : TextoListo));
            _ = Caducar(aviso != null ? 20f : 6f);
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            Debug.LogException(e);
            Encender(puentes, true);
            logica.Terminar();
            Decir("No se pudo reiniciar: " + e.Message);
            _ = Caducar(10f);
        }
    }

    static void Encender(LabBridge[] puentes, bool si)
    {
        foreach (var p in puentes) if (p != null) p.enabled = si;
    }

    // ------------------------------------------------------------------ laboratorio (WSL)
    async Awaitable<Resultado> Laboratorio(string url)
    {
        detalle = "";
        borrado = false;
        using var http = new HttpClient { BaseAddress = new Uri(url.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(10) };
        http.DefaultRequestHeaders.Add("X-RedesVR-Reset", "1");   // sin ella bridge_api responde 403
        CancellationToken ct = destroyCancellationToken;
        try
        {
            using var cuerpo = new StringContent("{}", System.Text.Encoding.UTF8, "application/json");
            using var r = await http.PostAsync("reset", cuerpo, ct);
            int codigo = (int)r.StatusCode;
            if (codigo == 404) return Resultado.SinEndpoint;
            // 409: o ya hay un reinicio en marcha (se sigue) o el laboratorio no deja (otra tarea del laboratorio)
            if (codigo == 409)
            {
                var motivo = JsonUtility.FromJson<Respuesta>(await r.Content.ReadAsStringAsync());
                using var g = await http.GetAsync("reset", ct);
                var ahora = g.IsSuccessStatusCode ? JsonUtility.FromJson<Respuesta>(await g.Content.ReadAsStringAsync()) : null;
                if (ahora == null || ahora.estado != "en_curso")
                {
                    detalle = motivo != null ? motivo.error : "respuesta 409";
                    return Resultado.Ocupado;
                }
            }
            else if (!r.IsSuccessStatusCode)
            {
                detalle = "respuesta " + codigo;
                return Resultado.ConFallos;
            }
        }
        catch (Exception e) when (e is HttpRequestException || e is OperationCanceledException && !ct.IsCancellationRequested)
        {
            Debug.LogWarning("[Reinicio] el laboratorio no responde en " + url + ": " + e.Message);
            return Resultado.SinRespuesta;
        }

        float limite = Time.unscaledTime + EsperaMaxima;
        int errores = 0;
        while (Time.unscaledTime < limite)
        {
            await Awaitable.WaitForSecondsAsync(0.5f, ct);
            Respuesta estado;
            try
            {
                using var r = await http.GetAsync("reset", ct);
                r.EnsureSuccessStatusCode();
                estado = JsonUtility.FromJson<Respuesta>(await r.Content.ReadAsStringAsync());
            }
            catch (Exception e) when (e is HttpRequestException || e is ArgumentException || e is OperationCanceledException && !ct.IsCancellationRequested)
            {
                if (++errores >= 10) return Resultado.SinRespuesta;
                continue;
            }
            errores = 0;
            if (estado == null) continue;
            borrado |= estado.borrado;
            if (estado.estado == "listo") return Resultado.Bien;
            if (estado.estado == "error" || estado.estado == "inactivo")
            {
                if (estado.fallos != null)
                    foreach (var f in estado.fallos) Debug.LogError("[Reinicio] " + f);
                detalle = estado.fallos != null && estado.fallos.Length > 0
                    ? estado.fallos[0] + (estado.fallos.Length > 1 ? " (+" + (estado.fallos.Length - 1) + " en la consola)" : "")
                    : "el laboratorio se reinició a mitad";
                return Resultado.ConFallos;
            }
            Decir("Reiniciando… " + estado.progreso + " %\n" + estado.paso);
        }
        detalle = "tardó más de " + EsperaMaxima + " s";
        return Resultado.ConFallos;
    }

    // ------------------------------------------------------------------ escena
    async Awaitable Recargar()
    {
        var escena = SceneManager.GetActiveScene();
        string ruta = escena.path;
        int indice = escena.buildIndex;
#if !UNITY_EDITOR
        if (indice < 0) throw new InvalidOperationException("la escena no está en Build Settings");
#endif
        // lo nuestro que sobrevive entre escenas (modo PC, presencia) se crea de nuevo al final
        foreach (var raiz in gameObject.scene.GetRootGameObjects())
            if (raiz != gameObject && EsNuestro(raiz)) Destroy(raiz);

        var vacia = SceneManager.CreateScene("Reiniciando_" + (++escenas));
        SceneManager.SetActiveScene(vacia);
        await Awaitable.FromAsyncOperation(SceneManager.UnloadSceneAsync(escena), destroyCancellationToken);

        // listas y eventos estaticos, como al pulsar Play (sin recarga de dominio no se vacian solos)
        foreach (var t in new[] { typeof(ObstaculosCables), typeof(EnergiaEquipo), typeof(EquipoMontable), typeof(RackMontaje),
                                  typeof(TomaCorriente), typeof(DispensadorCentral), typeof(AlmacenPersistencia),
                                  typeof(ColisionConectores) })
            Llamar(t, "Reiniciar");

        // al descargar, el almacen puede haber guardado: se espera a que termine y se borra
        await Awaitable.WaitForSecondsAsync(0.5f, destroyCancellationToken);
        Borrar(Path.Combine(Application.persistentDataPath, ArchivoAlmacen));
        Borrar(Path.Combine(Application.persistentDataPath, ArchivoAlmacen + ".tmp"));

        SceneManager.sceneLoaded += AlCargar;
        try
        {
            AsyncOperation carga;
#if UNITY_EDITOR
            if (indice < 0)
                carga = UnityEditor.SceneManagement.EditorSceneManager.LoadSceneAsyncInPlayMode(ruta, new LoadSceneParameters(LoadSceneMode.Single));
            else
#endif
                carga = SceneManager.LoadSceneAsync(indice, LoadSceneMode.Single);
            await Awaitable.FromAsyncOperation(carga, destroyCancellationToken);
        }
        finally { SceneManager.sceneLoaded -= AlCargar; }
    }

    // Los instaladores "AfterSceneLoad" solo corren solos en la primera escena.
    static void AlCargar(Scene escena, LoadSceneMode modo)
    {
        Llamar(typeof(CableTubular), "AutoInstalar");
        Llamar(typeof(ConectorVisual), "AlArrancar");
        Llamar(typeof(RetornoCables), "Instalar");
        Llamar(typeof(ModoPCArranque), "TrasLaEscena");
        Llamar(typeof(PresenciaArranque), "TrasLaEscena");
    }

    static void Llamar(Type tipo, string metodo)
    {
        var m = tipo.GetMethod(metodo, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
        if (m == null) { Debug.LogError("[Reinicio] no encuentro " + tipo.Name + "." + metodo); return; }
        try { m.Invoke(null, null); }
        catch (Exception e) { Debug.LogException(e); }
    }

    static bool EsNuestro(GameObject raiz)
    {
        // solo lo que crean ModoPCArranque y PresenciaArranque (el simulador XR no se toca)
        return raiz.GetComponentInChildren<ModoPCControlador>(true) != null
            || raiz.GetComponentInChildren<ManosPC>(true) != null
            || raiz.GetComponentInChildren<PasosPC>(true) != null;
    }

    static void Borrar(string ruta)
    {
        try { if (File.Exists(ruta)) File.Delete(ruta); }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            Debug.LogWarning("[Reinicio] no pude borrar " + ruta + ": " + e.Message);
        }
    }

    // ------------------------------------------------------------------ avisos
    void Decir(string mensaje)
    {
        Mensaje = mensaje;
        Cambio?.Invoke();
        if (!ModoPCArranque.Activo) return;
        if (aviso == null) CrearAviso();
        aviso.SetActive(mensaje.Length > 0);
        avisoTexto.text = mensaje;
    }

    // En el modo PC la tecla se puede usar lejos de los botones: el mismo mensaje en pantalla.
    void CrearAviso()
    {
        aviso = new GameObject("Aviso_Reinicio", typeof(Canvas), typeof(CanvasScaler));
        aviso.transform.SetParent(transform, false);
        var lienzo = aviso.GetComponent<Canvas>();
        lienzo.renderMode = RenderMode.ScreenSpaceOverlay;
        lienzo.sortingOrder = 600;
        var escala = aviso.GetComponent<CanvasScaler>();
        escala.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        escala.referenceResolution = new Vector2(1920f, 1080f);
        escala.matchWidthOrHeight = 1f;

        var fondo = new GameObject("Fondo", typeof(RectTransform), typeof(Image));
        fondo.transform.SetParent(aviso.transform, false);
        var rf = (RectTransform)fondo.transform;
        rf.sizeDelta = new Vector2(1200f, 110f);
        rf.anchoredPosition = new Vector2(0f, 420f);
        var imagen = fondo.GetComponent<Image>();
        imagen.color = new Color(0.35f, 0.04f, 0.03f, 0.92f);
        imagen.raycastTarget = false;

        var letras = new GameObject("Texto", typeof(RectTransform), typeof(TextMeshProUGUI));
        letras.transform.SetParent(fondo.transform, false);
        ((RectTransform)letras.transform).sizeDelta = new Vector2(1160f, 100f);
        avisoTexto = letras.GetComponent<TextMeshProUGUI>();
        avisoTexto.fontSize = 30f;
        avisoTexto.alignment = TextAlignmentOptions.Center;
        avisoTexto.color = Color.white;
        avisoTexto.raycastTarget = false;
    }
}
