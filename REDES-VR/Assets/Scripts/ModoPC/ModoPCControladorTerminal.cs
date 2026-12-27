// =============================================================================
// ModoPCControladorTerminal.cs  -  REDES-VR (modo de escritorio)
// Terminales del data center (T1 / T2, con TerminalFocusStation):
//  - Al enfocar, la camara se pone a la altura de la pantalla, de frente, con un aumento que la llena
//    (de pie, a 0,55 m y con 65 grados la pantalla salia pequena y muy inclinada).
//  - Clic en el monitor o en el teclado (sin terminal enfocada) la enfoca. Esc o F2 salen.
//  - Linea de estado abajo: a que equipo esta conectada, "Pulsa Enter para empezar", sin cable de
//    consola, falta el otro extremo, equipo apagado o sin respuesta del laboratorio.
// Laptops del aula: la pantalla se queda en su sitio (sin el acercar / inclinar del visor) y la camara
// se pone de frente; un solo enfoque desde el clic hasta Esc / F2. Nada que configurar en el Inspector.
// =============================================================================
using UnityEngine;
using UnityEngine.UI;

public partial class ModoPCControlador
{
    TerminalFocusStation[] estaciones;
    VirtualKeyboard[] tecladosDe;                   // teclado de cada estacion (puede ser null)
    TerminalFocusStation vista;                     // estacion que se esta mirando de frente
    Vector3 ojoTerminal;
    float fovBase = ModoPCLogica.FovNormal;
    float proximoEstado;
    string estadoTerminal, claveEstadoEquipo, textoEquipo;
    // Por estacion: si el servidor ya contesto, si ya se ve el prompt y desde cuando se le espera.
    bool[] respondio, conPrompt;
    float[] esperandoDesde;
    const float EsperaRespuesta = 5f;
    // Laptops
    LaptopTerminalManager aula;
    TerminalPanel panelVisto;                       // pantalla (terminal o laptop) que la camara mira de frente
    LaptopStation laptopVista;
    Quaternion rumboPrevio;                         // hacia donde miraba el jugador antes de enfocar la laptop
    readonly System.Collections.Generic.List<Button> botonesPanel = new System.Collections.Generic.List<Button>(64);
    const float DistanciaLaptop = 0.34f, LlenadoLaptop = 0.80f;   // margen abajo para las manos y el aviso
    bool barraCambiada;                             // la barra del panel dice "apagado" en vez de "conectado"

    void PrepararTerminales()
    {
        estaciones = FindObjectsByType<TerminalFocusStation>(FindObjectsInactive.Include);
        var teclados = FindObjectsByType<VirtualKeyboard>(FindObjectsInactive.Include);
        tecladosDe = new VirtualKeyboard[estaciones.Length];
        for (int i = 0; i < estaciones.Length; i++)
            foreach (var k in teclados)
                if (estaciones[i].panel != null && k.panel == estaciones[i].panel) tecladosDe[i] = k;

        respondio = new bool[estaciones.Length];
        conPrompt = new bool[estaciones.Length];
        esperandoDesde = new float[estaciones.Length];
        for (int i = 0; i < estaciones.Length; i++) Escuchar(i);

        aula = FindAnyObjectByType<LaptopTerminalManager>();
        // Al soltar, la camara vuelve donde estaba: quien enfoco desde lejos no debe perder la sesion.
        if (aula != null) aula.disconnectDistance = Mathf.Max(aula.disconnectDistance, AlcanceUsar + 1f);
    }

    // Solo mira lo que llega (no lo guarda): el aviso se quita cuando el equipo muestra su prompt.
    void Escuchar(int i)
    {
        var panel = estaciones[i].panel;
        var c = panel != null ? panel.client : null;
        if (c == null) return;
        respondio[i] = c.IsConnected;
        c.OnConnected += () => { respondio[i] = false; conPrompt[i] = false; esperandoDesde[i] = Time.unscaledTime; };
        c.OnText += t =>
        {
            respondio[i] = true;
            if (t.IndexOf("Press RETURN", System.StringComparison.Ordinal) >= 0) { conPrompt[i] = false; return; }
            int n = t.Length;
            while (n > 0 && char.IsWhiteSpace(t[n - 1])) n--;
            if (n > 0 && (t[n - 1] == '#' || t[n - 1] == '>')) conPrompt[i] = true;
        };
    }

    TerminalFocusStation EstacionDe(TerminalPanel p)
    {
        if (p == null || estaciones == null) return null;
        foreach (var e in estaciones)
            if (e != null && e.panel == p) return e;
        return null;
    }

    // Lo llama LateUpdate cuando cambia la terminal enfocada.
    void VistaTerminal(TerminalPanel f)
    {
        if (laptopVista != null)                    // se deja la laptop: el jugador mira como antes
        {
            origen.transform.rotation = rumboPrevio;
            laptopVista = null;
        }
        vista = EstacionDe(f);
        panelVisto = vista != null ? f : null;
        fovBase = ModoPCLogica.FovNormal;
        proximoEstado = 0f;
        estadoTerminal = null;
        hud.TextoAbajo(vista != null);
        claveQue = (Que)(-1);
        if (vista == null) { VistaLaptop(f); return; }
        var rt = (RectTransform)f.transform;
        Vector3 centro = rt.TransformPoint(rt.rect.center);
        Vector3 escala = rt.lossyScale;
        float medioAncho = rt.rect.width * 0.5f * Mathf.Abs(escala.x);
        float medioAlto = rt.rect.height * 0.5f * Mathf.Abs(escala.y);
        ojoTerminal = centro - rt.forward * ModoPCLogica.DistanciaTerminal;     // el canvas se lee mirando hacia +Z
        fovBase = ModoPCLogica.FovTerminal(medioAncho, medioAlto, ModoPCLogica.DistanciaTerminal, cam.aspect);
    }

    // La laptop enfocada: la camara va a su pantalla y el jugador no se mueve.
    void VistaLaptop(TerminalPanel f)
    {
        if (f == null || aula == null) return;
        var st = aula.FocusedStation;
        if (st == null || System.Array.IndexOf(aula.panels, f) < 0) return;
        laptopVista = st;
        panelVisto = f;
        hud.TextoAbajo(true);
        // El gestor acaba de levantar / agrandar el panel y de acercar al jugador (pensado para el visor):
        // en el mismo fotograma se devuelve el panel a la pantalla y el jugador a su sitio.
        var t = f.transform;
        t.localPosition = Vector3.zero;
        t.localRotation = Quaternion.identity;
        if (aula.focusScale > 0.01f) t.localScale = t.localScale / aula.focusScale;
        rumboPrevio = Quaternion.Euler(0f, rumboAntes, 0f);
        bool conCc = cc != null && cc.enabled;
        if (conCc) cc.enabled = false;
        origen.transform.SetPositionAndRotation(pieAntes, rumboPrevio);
        if (conCc) { cc.enabled = true; ColisionConectores.JugadorReactivado(); }

        var rt = (RectTransform)t;
        Vector3 centro = rt.TransformPoint(rt.rect.center);
        Vector3 escala = rt.lossyScale;
        ojoTerminal = centro - rt.forward * DistanciaLaptop;
        fovBase = ModoPCLogica.FovTerminal(rt.rect.width * 0.5f * Mathf.Abs(escala.x) * ModoPCLogica.LlenadoTerminal / LlenadoLaptop,
                                           rt.rect.height * 0.5f * Mathf.Abs(escala.y) * ModoPCLogica.LlenadoTerminal / LlenadoLaptop,
                                           DistanciaLaptop, cam.aspect);
    }

    // Un boton de la pantalla de una laptop sin enfocar: primero se enfoca (no pulsa nada).
    bool EnfocarLaptop(Component c)
    {
        if (aula == null || c == null || TerminalPanel.Focused != null) return false;
        if (c.GetComponentInParent<TerminalPanel>() == null) return false;
        var st = c.GetComponentInParent<LaptopStation>();
        if (st == null) return false;
        aula.Focus(st);
        return true;
    }

    // Con una laptop enfocada solo se pulsan los botones de su pantalla (o las teclas de su teclado
    // flotante). Un clic en cualquier otro sitio no hace nada: nunca suelta ni vuelve a enfocar.
    bool ApuntarLaptop(Ray r, ref Blanco res)
    {
        if (laptopVista == null || panelVisto == null || TerminalPanel.Focused != panelVisto) return false;
        panelVisto.GetComponentsInChildren(false, botonesPanel);
        for (int i = botonesPanel.Count - 1; i >= 0; i--)        // el ultimo es el que se dibuja encima
        {
            var b = botonesPanel[i];
            if (b == null || !b.isActiveAndEnabled || !b.interactable || !CortaBoton(b, r, out float d)) continue;
            res.que = Que.BotonUI; res.boton = b; res.distancia = d; res.punto = r.GetPoint(d);
            return true;
        }
        if (aula.keyboardRoot != null && Physics.Raycast(r, out RaycastHit hit, AlcanceUsar, ~0, QueryTriggerInteraction.Collide) &&
            hit.collider.transform.IsChildOf(aula.keyboardRoot) && gestor.TryGetInteractableForCollider(hit.collider, out var inter))
        {
            res.que = Que.Simple; res.interactuable = inter; res.distancia = hit.distance; res.punto = hit.point;
        }
        return true;
    }

    // Teclado fisico de una terminal bajo la mira (solo si esa terminal no esta enfocada).
    bool TecladoApuntado(Ray r, float obstaculo, ref Blanco res)
    {
        if (estaciones == null) return false;
        for (int i = 0; i < estaciones.Length; i++)
        {
            var e = estaciones[i];
            var k = tecladosDe[i];
            if (e == null || k == null || !k.isActiveAndEnabled || e.panel == TerminalPanel.Focused) continue;
            var padre = k.transform.parent;
            var losa = padre != null ? padre.Find("Base") : null;
            var malla = losa != null ? losa.GetComponent<Renderer>() : null;
            float d;
            if (malla != null) { if (!malla.bounds.IntersectRay(r, out d)) continue; }
            else
            {
                var rt = (RectTransform)k.transform;
                if (!new Plane(rt.forward, rt.position).Raycast(r, out d)) continue;
                if (!rt.rect.Contains((Vector2)rt.InverseTransformPoint(r.GetPoint(d)))) continue;
            }
            if (d > AlcanceUsar || d > obstaculo + 0.03f) continue;
            res.que = Que.Terminal; res.estacion = e; res.distancia = d; res.punto = r.GetPoint(d);
            return true;
        }
        return false;
    }

    // Antes de un clic que enfoca otra pantalla, se suelta la que se tenia (si no, se quedan las dos).
    void SoltarTerminalAnterior()
    {
        var actual = TerminalPanel.Focused;
        if (actual == null) return;
        TerminalFocusStation destinoEstacion = blanco.que == Que.Terminal ? blanco.estacion : null;
        bool laptop = false;
        if (blanco.que == Que.Simple && blanco.interactuable is Component c)
        {
            destinoEstacion = c.GetComponentInParent<TerminalFocusStation>();
            laptop = c.GetComponentInParent<LaptopStation>() != null;
        }
        if (!laptop && (destinoEstacion == null || destinoEstacion.panel == actual)) return;
        if (actual.focusKeyOverride != null) actual.focusKeyOverride();
        else actual.SetFocus(false);
        vista = null;
        panelVisto = null;
        ColocarCamara();
    }

    // =================================================================== estado de la consola

    // Puerto del equipo que esta al otro lado del cable de consola de esta terminal (null si no hay).
    static PortSocket OtroExtremo(TerminalFocusStation e, out bool cableEnTerminal)
    {
        cableEnTerminal = false;
        var link = e.GetComponent<ConsoleLink>();
        var mio = link != null ? link.terminalPort : null;
        var plug = mio != null ? mio.ConnectedPlug : null;
        if (plug == null) return null;
        cableEnTerminal = true;
        var todos = PortSocket.All;
        for (int i = 0; i < todos.Count; i++)
        {
            var p = todos[i];
            if (p != mio && p.ConnectedPlug != null && p.ConnectedPlug.cableId == plug.cableId) return p;
        }
        return null;
    }

    static EnergiaEquipo EnergiaDe(string id)
    {
        var equipos = EquipoMontable.Todos;
        for (int i = 0; i < equipos.Count; i++)
            if (equipos[i].DeviceId == id) return equipos[i].GetComponent<EnergiaEquipo>();
        return null;
    }

    // Esc suelta SIEMPRE todas las terminales, responda o no el equipo (tambien una que se quedara
    // con el teclado sin ser la TerminalPanel.Focused).
    bool SoltarTerminales()
    {
        bool habia = false;
        if (estaciones != null)
            foreach (var e in estaciones)
                if (e != null && e.panel != null && e.panel.IsFocused) { e.Release(); habia = true; }
        return habia;
    }

    // Texto al apuntar a una terminal sin enfocarla: "Terminal T2 - consola de MLS2".
    static string TextoApuntandoTerminal(TerminalFocusStation e)
    {
        var link = e.GetComponent<ConsoleLink>();
        var mio = link != null ? link.terminalPort : null;
        string nombre = mio != null ? "Terminal " + mio.deviceId.Replace("TERM", "T") : "Terminal de consola";
        var otro = OtroExtremo(e, out bool cable);
        var energia = otro != null ? EnergiaDe(otro.deviceId) : null;
        bool apagado = energia != null && energia.Actual != EnergiaEquipo.Estado.Encendido;
        return nombre + (otro != null ? "  \u2014  consola de " + otro.deviceId + (apagado ? " (no encendido)" : "")
                       : cable ? "  \u2014  falta el otro extremo del cable" : "  \u2014  sin cable de consola") +
               "  -  clic: escribir";
    }

    // Texto de la linea inferior mientras se mira una terminal (se revisa 4 veces por segundo).
    string EstadoTerminal()
    {
        if (Time.unscaledTime < proximoEstado && estadoTerminal != null) return estadoTerminal;
        proximoEstado = Time.unscaledTime + 0.25f;
        const string Salir = "Esc o F2: salir   \u00b7   rueda: zoom";
        var otro = OtroExtremo(vista, out bool cable);
        if (!cable)
            return estadoTerminal = "Conecta el cable de consola (celeste) entre este terminal y el puerto CONSOLE de un equipo   \u00b7   Esc: salir";
        if (otro == null)
            return estadoTerminal = "Conecta el cable de consola: falta el otro extremo en el puerto CONSOLE de un equipo   \u00b7   Esc: salir";

        int n = System.Array.IndexOf(estaciones, vista);
        var en = EnergiaDe(otro.deviceId);
        var barra = vista.panel.statusText;
        if (en != null && en.Actual != EnergiaEquipo.Estado.Encendido)
        {
            // Apagado: no se espera respuesta; al encender empieza la cuenta.
            if (n >= 0) { respondio[n] = false; conPrompt[n] = false; esperandoDesde[n] = Time.unscaledTime; }
            string apagado = Cache(otro.deviceId + (int)en.Actual, otro.deviceId,
                (en.Actual == EnergiaEquipo.Estado.Encendiendo ? " est\u00e1 arrancando\u2026"
              : en.Actual == EnergiaEquipo.Estado.Error ? " tiene un error de encendido: pulsa su interruptor para reintentar"
              : " est\u00e1 apagado: con\u00e9ctale la corriente y pulsa su interruptor") + "   \u00b7   Esc: salir");
            // La barra del monitor tampoco debe decir "conectado".
            if (barra != null) { barra.SetText(apagado); barraCambiada = true; }
            return estadoTerminal = apagado;
        }
        if (barraCambiada) { barraCambiada = false; vista.panel.SetToggle(false, null); }   // repone la barra

        var c = vista.panel.client;
        if (n < 0 || c == null) return estadoTerminal = Cache("s" + otro.deviceId, "Consola de " + otro.deviceId, "   \u00b7   " + Salir);
        string fase, texto;
        if (!c.IsBusy) { fase = "x"; texto = "   \u00b7   sin respuesta del laboratorio: pulsa Enter para reconectar"; }
        else if (!respondio[n])
        {
            bool tarde = Time.unscaledTime - esperandoDesde[n] > EsperaRespuesta;
            fase = tarde ? "t" : "c";
            texto = tarde ? "   \u00b7   sin respuesta del laboratorio" : "   \u00b7   conectando\u2026";
        }
        else if (!conPrompt[n]) { fase = "e"; texto = "   \u00b7   Pulsa Enter para empezar"; }
        else { fase = "p"; texto = ""; }
        return estadoTerminal = Cache(fase + otro.deviceId, "Consola de " + otro.deviceId, texto + "   \u00b7   " + Salir);
    }

    // Reutiliza la cadena mientras no cambie la situacion (la pantalla compara por referencia).
    string Cache(string clave, string a, string b)
    {
        if (clave != claveEstadoEquipo) { claveEstadoEquipo = clave; textoEquipo = a + b; }
        return textoEquipo;
    }
}
