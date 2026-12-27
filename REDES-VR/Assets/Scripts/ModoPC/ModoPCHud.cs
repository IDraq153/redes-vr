// =============================================================================
// ModoPCHud.cs  -  REDES-VR (modo de escritorio)
// Lo unico en pantalla: punto de mira, una linea de texto, marca del puerto apuntado y la ayuda (F1).
// Todo creado por codigo.
// =============================================================================
using TMPro;
using UnityEngine;
using UnityEngine.UI;

public class ModoPCHud
{
    const string Ayuda =
        "<b>MODO PC</b>\n\n" +
        "W A S D   moverse\n" +
        "Raton   mirar\n" +
        "Shift   correr\n" +
        "C o Ctrl   agacharse\n" +
        "Clic izquierdo   agarrar, soltar, enchufar, sacar, usar\n" +
        "G   soltar lo que llevas (con un cable, el clic cerca de un puerto no lo suelta)\n" +
        "Clic mantenido (con plumon)   escribir en la pizarra\n" +
        "   (para soltar el plumon, clic fuera de la pizarra)\n" +
        "Clic derecho mantenido   zoom; rueda: mas o menos aumento\n" +
        "   con un cable, centra el puerto o toma de la mira y lo nombra\n" +
        "<b>Cables del tablero</b>: clic en un rollo; el otro extremo va contigo\n" +
        "   al enchufar uno pasa el otro a la mano   |   X: cambiar de extremo\n" +
        "   clic en el tablero: devolverlo\n" +
        "Interruptor del equipo: clic (antes, corriente desde la PDU)\n" +
        "Rueda   acercar o alejar lo que llevas\n" +
        "<b>Equipos</b>: clic lo carga; en un rack la rueda elige la U y el clic lo monta\n" +
        "   clic en mesa, balda, suelo o su hueco: dejarlo   |   G: soltarlo debajo\n" +
        "   montado: mantener el clic en el chasis para sacarlo\n" +
        "R + raton o rueda   girarlo\n" +
        "Terminal: clic en el monitor o el teclado. Laptop: clic en la pantalla\n" +
        "   Esc o F2   salir   |   Shift+Esc   enviar ESC\n" +
        "   Rueda: zoom   |   Clic derecho mantenido: mirar\n" +
        "F3   PC / consola del switch\n" +
        "F5 / F6   sensibilidad del raton\n" +
        "Campo de texto del atril: Esc o clic fuera para salir\n" +
        "Esc   liberar el cursor\n" +
        "F9 (dos veces)   reiniciar todo\n" +
        "F10 (dos veces) o Alt+F4   cerrar el juego\n" +
        "Apagar el laboratorio: icono de REDES-VR junto al reloj > Apagar laboratorio\n" +
        "F1   mostrar u ocultar esta ayuda";

    readonly RectTransform mira;
    readonly Image miraImagen;
    readonly TextMeshProUGUI linea;
    readonly GameObject ayuda;
    readonly Transform marca;
    readonly Renderer marcaRender;
    readonly Material verde, rojo;
    readonly RectTransform marco, nombre;
    readonly Image[] bordes = new Image[4];
    readonly TextMeshProUGUI nombrePuerto;
    bool miraUtil, miraVisible = true;

    public ModoPCHud(Transform raiz)
    {
        var go = new GameObject("HUD_PC", typeof(Canvas), typeof(CanvasScaler));
        go.transform.SetParent(raiz, false);
        var canvas = go.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 500;
        var escala = go.GetComponent<CanvasScaler>();
        escala.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        escala.referenceResolution = new Vector2(1920f, 1080f);
        escala.matchWidthOrHeight = 1f;

        miraImagen = Caja(go.transform, "Mira", new Vector2(5f, 5f), Vector2.zero, new Color(1f, 1f, 1f, 0.8f));
        mira = (RectTransform)miraImagen.transform;
        linea = Letras(go.transform, "Texto", new Vector2(1400f, 40f), new Vector2(0f, -50f), 24f, TextAlignmentOptions.Center);

        var recuadro = new GameObject("Puerto_Zoom", typeof(RectTransform));
        recuadro.transform.SetParent(go.transform, false);
        marco = (RectTransform)recuadro.transform;
        for (int i = 0; i < 4; i++) bordes[i] = Caja(marco, "Borde", Vector2.one, Vector2.zero, Color.white);
        var placa = Caja(go.transform, "Placa_Puerto", new Vector2(760f, 64f), Vector2.zero, new Color(0.03f, 0.05f, 0.08f, 0.9f));
        nombre = (RectTransform)placa.transform;
        nombrePuerto = Letras(nombre, "Nombre", new Vector2(740f, 60f), Vector2.zero, 40f, TextAlignmentOptions.Center);
        recuadro.SetActive(false);
        placa.gameObject.SetActive(false);

        var fondo = Caja(go.transform, "Ayuda", new Vector2(960f, 1060f), Vector2.zero, new Color(0.05f, 0.07f, 0.1f, 0.92f));
        ayuda = fondo.gameObject;
        var t = Letras(ayuda.transform, "Lista", new Vector2(900f, 1030f), Vector2.zero, 25f, TextAlignmentOptions.TopLeft);
        t.text = Ayuda;
        ayuda.SetActive(false);

        var esfera = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        esfera.name = "Marca_Puerto";
        esfera.layer = 2;                                       // Ignore Raycast
        Object.Destroy(esfera.GetComponent<Collider>());
        marca = esfera.transform;
        marca.SetParent(raiz, false);
        marca.localScale = Vector3.one * 0.006f;
        var sh = Shader.Find("Universal Render Pipeline/Unlit");
        if (sh == null) sh = Shader.Find("Sprites/Default");
        verde = Pintura(sh, new Color(0.1f, 1f, 0.35f, 1f));
        rojo = Pintura(sh, new Color(1f, 0.35f, 0.1f, 1f));
        marcaRender = esfera.GetComponent<Renderer>();
        marcaRender.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        esfera.SetActive(false);
    }

    static Material Pintura(Shader sh, Color c)
    {
        var m = new Material(sh);
        m.color = c;
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
        return m;
    }

    static Image Caja(Transform padre, string nombre, Vector2 tam, Vector2 pos, Color color)
    {
        var go = new GameObject(nombre, typeof(RectTransform), typeof(Image));
        go.transform.SetParent(padre, false);
        var rt = (RectTransform)go.transform;
        rt.sizeDelta = tam;
        rt.anchoredPosition = pos;
        var img = go.GetComponent<Image>();
        img.color = color;
        img.raycastTarget = false;
        return img;
    }

    static TextMeshProUGUI Letras(Transform padre, string nombre, Vector2 tam, Vector2 pos, float cuerpo, TextAlignmentOptions a)
    {
        var go = new GameObject(nombre, typeof(RectTransform), typeof(TextMeshProUGUI));
        go.transform.SetParent(padre, false);
        var rt = (RectTransform)go.transform;
        rt.sizeDelta = tam;
        rt.anchoredPosition = pos;
        var t = go.GetComponent<TextMeshProUGUI>();
        t.fontSize = cuerpo;
        t.alignment = a;
        t.color = Color.white;
        t.raycastTarget = false;
        t.text = "";
        return t;
    }

    public void Texto(string s) => linea.text = s;

    /// <summary>Ante una terminal la linea va abajo, para no tapar la pantalla.</summary>
    public void TextoAbajo(bool abajo) => linea.rectTransform.anchoredPosition = new Vector2(0f, abajo ? -500f : -50f);

    public void TextoPuerto(string s) => nombrePuerto.text = s;

    /// <summary>Recuadro en 'pantalla' (pixeles) de 'ancho' pixeles, con el nombre encima.</summary>
    public void Puerto(Vector3 pantalla, float ancho, bool bien)
    {
        if (!marco.gameObject.activeSelf) { marco.gameObject.SetActive(true); nombre.gameObject.SetActive(true); }
        float escala = Screen.height / 1080f;
        float lado = Mathf.Max(ancho / escala, 22f) + 8f;
        marco.position = new Vector3(pantalla.x, pantalla.y, 0f);
        nombre.position = new Vector3(pantalla.x, pantalla.y + (lado * 0.5f + 50f) * escala, 0f);
        var color = bien ? new Color(0.1f, 1f, 0.35f, 1f) : new Color(1f, 0.45f, 0.1f, 1f);
        for (int i = 0; i < 4; i++)
        {
            var rt = (RectTransform)bordes[i].transform;
            bool horizontal = i < 2;
            float s = i % 2 == 0 ? 0.5f : -0.5f;
            rt.sizeDelta = horizontal ? new Vector2(lado + 4f, 4f) : new Vector2(4f, lado + 4f);
            rt.anchoredPosition = horizontal ? new Vector2(0f, s * lado) : new Vector2(s * lado, 0f);
            bordes[i].color = color;
        }
    }

    public void OcultarPuerto()
    {
        if (marco == null || !marco.gameObject.activeSelf) return;
        marco.gameObject.SetActive(false);
        nombre.gameObject.SetActive(false);
    }

    public void AlternarAyuda() => ayuda.SetActive(!ayuda.activeSelf);

    public void Mira(bool visible, bool util)
    {
        if (visible != miraVisible) { miraVisible = visible; miraImagen.enabled = visible; }
        if (util == miraUtil) return;
        miraUtil = util;
        mira.sizeDelta = util ? new Vector2(10f, 10f) : new Vector2(5f, 5f);
        miraImagen.color = util ? new Color(0.2f, 1f, 0.7f, 1f) : new Color(1f, 1f, 1f, 0.8f);
    }

    public void Marcar(bool ver, Vector3 punto, bool libreYCompatible)
    {
        if (marca.gameObject.activeSelf != ver) marca.gameObject.SetActive(ver);
        if (!ver) return;
        marca.position = punto;
        marcaRender.sharedMaterial = libreYCompatible ? verde : rojo;
    }
}
