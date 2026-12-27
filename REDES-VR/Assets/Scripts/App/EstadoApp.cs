// =============================================================================
// EstadoApp.cs  -  REDES-VR
// Se crea solo (no esta en la escena). Hace dos cosas:
//  - Indicador discreto del laboratorio: Encendiendo / Encendido / Sin conexion.
//    Modo PC: esquina de la pantalla. Visor: texto pequeno delante, se oculta si todo va bien.
//  - F10 dos veces: cerrar el juego (ademas de Alt+F4).
// La comprobacion es asincrona (async/await), cada 3 s; no hay nada en Update().
// El archivo estado.json lo escribe el icono de REDES-VR junto al reloj.
// INSPECTOR: nada.
// =============================================================================
using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

public class EstadoApp : MonoBehaviour
{
    const string Salud = "http://127.0.0.1:5000/health";
    const float Cada = 3f, VisibleEnVisor = 8f;

    InputAction salir;
    GameObject panel;
    TextMeshProUGUI texto;
    bool panelEnVisor;
    float pedidoSalir = -10f, ocultarEn;
    string mostrado;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Crear()
    {
        if (Application.isEditor) return;       // solo en la app instalada
        if (UnityEngine.SceneManagement.SceneManager.GetActiveScene().name.StartsWith("InitTestScene", StringComparison.Ordinal)) return;
        var go = new GameObject("EstadoApp");
        DontDestroyOnLoad(go);
        go.AddComponent<EstadoApp>();
    }

    void OnEnable()
    {
        salir = new InputAction("Salir", InputActionType.Button, "<Keyboard>/f10");
        salir.performed += AlPulsarSalir;
        salir.Enable();
        _ = Vigilar(destroyCancellationToken);
    }

    void OnDisable()
    {
        salir.performed -= AlPulsarSalir;
        salir.Dispose();
    }

    void AlPulsarSalir(InputAction.CallbackContext _)
    {
        if (Time.unscaledTime - pedidoSalir < 4f)
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
            return;
        }
        pedidoSalir = Time.unscaledTime;
        Mostrar("Pulsa F10 otra vez para cerrar REDES-VR", Color.white, 4f);
        mostrado = null;                        // la siguiente comprobacion vuelve a pintar el estado
    }

    async Awaitable Vigilar(CancellationToken ct)
    {
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(2) };
        try
        {
            while (!ct.IsCancellationRequested)
            {
                bool vivo;
                try
                {
                    string r = await http.GetStringAsync(Salud);
                    vivo = r.Contains("redes-vr");
                }
                catch (Exception e) when (e is HttpRequestException || e is OperationCanceledException) { vivo = false; }
                if (ct.IsCancellationRequested) return;
                Pintar(vivo, vivo ? false : await Encendiendo());
                await Awaitable.WaitForSecondsAsync(Cada, ct);
            }
        }
        catch (OperationCanceledException) { }
    }

    static async Awaitable<bool> Encendiendo()
    {
        string ruta = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "REDES-VR", "estado.json");
        await Awaitable.BackgroundThreadAsync();
        bool si = false;
        try { si = File.ReadAllText(ruta).Contains("\"encendiendo\""); }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
        await Awaitable.MainThreadAsync();
        return si;
    }

    void Pintar(bool vivo, bool encendiendo)
    {
        if (Time.unscaledTime - pedidoSalir < 4f) return;
        string s;
        Color c;
        if (vivo) { s = "Laboratorio: Encendido"; c = new Color(0.3f, 1f, 0.45f, 0.85f); }
        else if (encendiendo) { s = "Laboratorio: Encendiendo\u2026 puede tardar unos segundos"; c = new Color(1f, 0.85f, 0.3f); }
        else
        {
            s = "Laboratorio: Sin conexi\u00f3n. Icono de REDES-VR junto al reloj > Encender laboratorio";
            c = new Color(1f, 0.55f, 0.35f);
        }
        bool enVisor = !ModoPCArranque.Activo;
        if (s == mostrado && panel != null)
        {
            if (enVisor && vivo && Time.unscaledTime > ocultarEn) panel.SetActive(false);
            return;
        }
        bool avisoVisor = mostrado == null && ModoPCArranque.PorFaltaDeVisor;
        mostrado = s;
        if (avisoVisor) s += "\nNo se detect\u00f3 visor: modo teclado y mouse (F1 = ayuda)";
        Mostrar(s, c, VisibleEnVisor);
    }

    void Mostrar(string s, Color color, float segundos)
    {
        bool enVisor = !ModoPCArranque.Activo;
        var cam = Camera.main;
        if (enVisor && cam == null) return;
        if (panel == null || panelEnVisor != enVisor) CrearPanel(enVisor, cam);
        panel.SetActive(true);
        texto.text = s;
        texto.color = color;
        ocultarEn = Time.unscaledTime + segundos;
    }

    void CrearPanel(bool enVisor, Camera cam)
    {
        if (panel != null) Destroy(panel);
        panelEnVisor = enVisor;
        panel = new GameObject("Estado_Laboratorio", typeof(Canvas));
        var canvas = panel.GetComponent<Canvas>();
        var rt = (RectTransform)panel.transform;
        var letras = new GameObject("Texto", typeof(RectTransform), typeof(TextMeshProUGUI));
        letras.transform.SetParent(panel.transform, false);
        texto = letras.GetComponent<TextMeshProUGUI>();
        texto.raycastTarget = false;
        var t = (RectTransform)letras.transform;
        if (enVisor)
        {
            // hijo de la camara: si la escena se recarga se destruye y se vuelve a crear
            canvas.renderMode = RenderMode.WorldSpace;
            panel.transform.SetParent(cam.transform, false);
            panel.transform.localPosition = new Vector3(0f, -0.28f, 1f);
            panel.transform.localScale = Vector3.one * 0.001f;
            rt.sizeDelta = t.sizeDelta = new Vector2(760f, 80f);
            texto.fontSize = 22f;
            texto.alignment = TextAlignmentOptions.Center;
        }
        else
        {
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 400;
            var escala = panel.AddComponent<CanvasScaler>();
            escala.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            escala.referenceResolution = new Vector2(1920f, 1080f);
            escala.matchWidthOrHeight = 1f;
            panel.transform.SetParent(transform, false);
            t.anchorMin = t.anchorMax = t.pivot = new Vector2(0f, 1f);
            t.anchoredPosition = new Vector2(16f, -12f);
            t.sizeDelta = new Vector2(1100f, 70f);
            texto.fontSize = 20f;
            texto.alignment = TextAlignmentOptions.TopLeft;
        }
    }
}
