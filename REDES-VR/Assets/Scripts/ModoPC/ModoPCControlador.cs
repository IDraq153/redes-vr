// =============================================================================
// ModoPCControlador.cs  -  REDES-VR (modo de escritorio)
// Lo crea ModoPCArranque al dar Play con el modo ON (no esta en la escena ni en prefabs).
//  - Camara y movimiento con WASD + raton sobre el XR Origin y su CharacterController.
//  - Punteria central (o puntero libre con una terminal enfocada) y clics por el camino real de XRI.
// El rig de VR se neutraliza solo en esta ejecucion (se deshabilita, no se destruye).
// Se ejecuta antes que XRInteractionManager y TerminalPanel.
// =============================================================================
using System.Collections.Generic;
using System.Reflection;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.Locomotion;

[DefaultExecutionOrder(-200)]
public partial class ModoPCControlador : MonoBehaviour
{
    enum Que { Nada, Agarrable, Simple, Puerto, Pizarra, BotonUI, Ranura, Equipo, Rollo, Tablero, Terminal }

    struct Blanco
    {
        public Que que;
        public IXRInteractable interactuable;
        public Component puerto;                        // PortSocket o TomaCorriente
        public DispensadorCable gancho;
        public TerminalFocusStation estacion;
        public EquipoMontable cuerpo;       // chasis bajo la mira (para nombrarlo aunque se lleve algo)
        public EquipoMontable equipo;
        public PizarraSuperficie pizarra;
        public Button boton;
        public IModoPCRanura ranura;
        public Vector3 punto;
        public float distancia;
    }

    // ---- ajustes
    const float Radio = 0.22f, Escalon = 0.2f, Piel = 0.03f;
    const float TamMueble = 0.4f;                       // m: desde este tamano se arrastra como mueble
    const float AlcanceAgarrar = 2.5f, AlcancePuerto = 2.5f, AlcancePuertoZoom = 3f, AlcanceUsar = 4f;
    const string PrefSens = "modopc.sensibilidad";

    // ---- rig
    XROrigin origen;
    Camera cam;
    CharacterController cc;
    XRInteractionManager gestor;
    ModoPCInteractor mano, puntero;
    float pitch, vy, ojos = ModoPCLogica.OjosDePie, sens = 0.08f, pitchGuardado;
    Vector3 posInicial;
    int repasos;

    // ---- estado
    bool pausado, dibujando, librePrevio, primeraVez = true, atrilPosible;
    TerminalPanel enfocadoPrevio, mirarA;
    float sinClicHasta;
    Blanco blanco;

    // ---- zoom
    bool zoom, imanActivo;
    float fovZoom = ModoPCLogica.FovZoom, fovFoco = ModoPCLogica.FovNormal, fov = ModoPCLogica.FovNormal, fovOriginal;
    float finEnganche, ratonQuieto;
    Component puertoZoom, enganche, claveZoom;
    bool claveZoomOcupado, claveZoomCable, claveZoomBien;
    Transform pantallaProyector;

    // ---- objeto en la mano
    bool mueble;
    Vector3 muebleRel;
    Quaternion muebleRot = Quaternion.identity;
    XRGrabInteractable enMano;
    CableConnector cableEnMano;
    Plumon plumonEnMano;
    ModoPCCargaGrande grandeEnMano;
    float distMano = 0.5f, proximoAtril;
    Quaternion giro = Quaternion.identity;
    Vector3 puntaPos;
    Quaternion puntaRot = Quaternion.identity;
    Collider[] collidersMano;
    XRGrabInteractable sinLanzar;
    int sinLanzarHasta;

    // ---- busquedas (sin basura por fotograma)
    static readonly RaycastHit[] hits = new RaycastHit[64];
    readonly List<Button> botones = new List<Button>(32);
    CableLineRenderer[] cables;
    ProyectorAtril[] atriles;
    FieldInfo campoEditando;
    MethodInfo desenfocarAtril;
    bool editandoAtril;
    float proximoBarrido;
    int barridos;

    // ---- pantalla
    ModoPCHud hud;
    Object claveTexto;
    Que claveQue;
    bool claveOcupada;
    int claveEstado;
    string textoPantalla;
    string avisoTexto;
    float avisoHasta;
    PointerEventData evento;

    // =================================================================== preparacion

    bool Preparar()
    {
        if (origen == null) origen = FindAnyObjectByType<XROrigin>();
        if (origen == null || origen.Camera == null) return false;
        cam = origen.Camera;
        cc = origen.GetComponent<CharacterController>();
        if (cc == null) cc = origen.GetComponentInChildren<CharacterController>(true);
        if (cc == null) cc = origen.gameObject.AddComponent<CharacterController>();

        gestor = FindAnyObjectByType<XRInteractionManager>();
        if (gestor == null) gestor = new GameObject("XR Interaction Manager").AddComponent<XRInteractionManager>();

        Neutralizar();

        cc.radius = Radio;
        cc.stepOffset = Escalon;
        cc.skinWidth = Piel;
        cc.minMoveDistance = 0f;
        AjustarCapsula();
        cc.enabled = true;
        ColisionConectores.Cambio();          // el jugador del Modo PC puede ser nuevo

        fovOriginal = cam.fieldOfView;
        cam.fieldOfView = fov;
        cam.nearClipPlane = 0.02f;
        posInicial = origen.transform.position;
        sens = PlayerPrefs.GetFloat(PrefSens, sens);

        mano = NuevoInteractor("Mano_PC");
        puntero = NuevoInteractor("Puntero_PC");
        hud = new ModoPCHud(transform);
        cables = FindObjectsByType<CableLineRenderer>(FindObjectsInactive.Include);
        atriles = FindObjectsByType<ProyectorAtril>(FindObjectsInactive.Include);
        var pantalla = FindAnyObjectByType<ProyectorPantallaInput>();
        if (pantalla != null) pantallaProyector = pantalla.transform;
        campoEditando = typeof(ProyectorAtril).GetField("_editando", BindingFlags.Instance | BindingFlags.NonPublic);
        desenfocarAtril = typeof(ProyectorAtril).GetMethod("Desenfocar", BindingFlags.Instance | BindingFlags.NonPublic);
        PrepararTerminales();
        Debug.Log("[Modo PC] Listo. F1 = ayuda.");
        return true;
    }

    ModoPCInteractor NuevoInteractor(string nombre)
    {
        var go = new GameObject(nombre);
        go.transform.SetParent(transform, false);
        var i = go.AddComponent<ModoPCInteractor>();
        i.Iniciar(gestor);
        return i;
    }

    // Apaga lo que pelea por la camara y oculta mandos y manos. Se repite unos fotogramas porque
    // algunos componentes del rig se activan tarde.
    void Neutralizar()
    {
        foreach (var mb in origen.GetComponentsInChildren<MonoBehaviour>(true))
        {
            if (mb == null || !mb.enabled) continue;
            string n = mb.GetType().Name;
            if (mb is LocomotionProvider || n == "XRBodyTransformer" || n == "LocomotionMediator" ||
                n == "CharacterControllerDriver" || n == "XRInputModalityManager" || n == "TrackedPoseDriver" ||
                n == "XRGazeAssistance")
                mb.enabled = false;
        }
        Transform padre = cam.transform.parent;
        if (padre != null)
            for (int i = 0; i < padre.childCount; i++)
            {
                var h = padre.GetChild(i);
                if (h != cam.transform && !cam.transform.IsChildOf(h) && h.gameObject.activeSelf) h.gameObject.SetActive(false);
            }
        // Por si el simulador se creo de todos modos.
        var sim = GameObject.Find("/XR Interaction Simulator(Clone)");
        if (sim == null) sim = GameObject.Find("/XR Interaction Simulator");
        if (sim != null) sim.SetActive(false);
    }

    // Al salir de Play o desactivar el modo, la camara queda como estaba.
    void OnDisable()
    {
        QuitarZoom();
        if (cam != null && fovOriginal > 0f) cam.fieldOfView = fovOriginal;
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
    }

    void OnApplicationFocus(bool conFoco)
    {
        // Con una pantalla enfocada no se toca nada: al volver esta igual (foco, texto y aumento).
        if (conFoco) sinClicHasta = Time.unscaledTime + 0.3f;
        else if (panelVisto == null) QuitarZoom();
        else { zoom = false; puertoZoom = enganche = null; imanActivo = false; }
    }

    // Quita el zoom de golpe (terminal enfocada, ventana sin foco, fin del modo).
    void QuitarZoom()
    {
        zoom = false;
        puertoZoom = enganche = null;
        imanActivo = false;
        fovFoco = fovBase;
        fov = ModoPCLogica.FovNormal;
        if (cam != null) cam.fieldOfView = fov;
        if (hud != null) hud.OcultarPuerto();
    }

    // =================================================================== bucle

    void Update()
    {
        if (mano == null && !Preparar()) return;
        if (repasos < 30) { repasos++; if (repasos % 10 == 0) Neutralizar(); }

        var kb = Keyboard.current;
        var mouse = Mouse.current;
        if (kb == null || mouse == null) return;

        if (sinLanzar != null && Time.frameCount > sinLanzarHasta) { sinLanzar.throwOnDetach = true; sinLanzar = null; }
        // lo tomo un puerto, tiro el cable o "Devolver todo" lo destruyo
        if (!ReferenceEquals(enMano, null) && (enMano == null || mano.Tomado == null)) OlvidarMano();
        RevisarReserva();

        pieAntes = origen.transform.position;
        rumboAntes = origen.transform.eulerAngles.y;
        TerminalPanel enfocado = TerminalPanel.Focused;
        bool antes = editandoAtril;                 // el atril puede haberse cerrado solo con este mismo Esc
        bool editando = EditandoAtril();
        if (kb.escapeKey.wasPressedThisFrame && enfocado == null && (editando || antes))
        {
            DesenfocarAtril();                      // Esc en un campo de texto: sale del campo, no libera el cursor
            editando = false;
        }
        else Teclas(kb, ref enfocado, editando);
        if (kb.gKey.wasPressedThisFrame && enMano != null && !editando && enfocado == null && !pausado)
        {
            if (equipo != null) SoltarEquipo();
            else SoltarTodo();
        }
        if (kb.xKey.wasPressedThisFrame && !editando && enfocado == null && !pausado) CambiarExtremo();

        bool libre = enfocado != null || pausado;
        Cursor.lockState = libre ? CursorLockMode.None : CursorLockMode.Locked;
        Cursor.visible = libre;
        // El fotograma en que se vuelve a capturar el raton trae un salto: se descarta.
        bool saltar = primeraVez || (librePrevio && !libre);
        librePrevio = libre;
        primeraVez = false;

        Vector2 delta = saltar ? Vector2.zero : mouse.delta.ReadValue();
        float rueda = mouse.scroll.ReadValue().y;
        bool girando = enMano != null && equipo == null && !editando && enfocado == null && kb.rKey.isPressed;

        // Zoom: empieza al pulsar el clic derecho (no con terminal enfocada: ahi el clic derecho mira).
        bool empieza = !libre && mouse.rightButton.wasPressedThisFrame;
        if (empieza) { zoom = true; fovZoom = ModoPCLogica.FovZoom; puertoZoom = null; }
        if (libre || !mouse.rightButton.isPressed) zoom = false;

        if (girando) Girar(delta, rueda);
        else
        {
            if (!pausado && (enfocado == null || mouse.rightButton.isPressed))
                Mirar(delta * ModoPCLogica.FactorSensibilidad(fov));
            if (equipo != null && destino == Destino.Rack)          // con o sin zoom, la rueda elige la U
            {
                if (rueda != 0f && !colocando) selector.Rueda(uApuntada, rueda > 0f ? 1 : -1);
            }
            else if (zoom) fovZoom = ModoPCLogica.RuedaFov(fovZoom, rueda, ModoPCLogica.FovMax);
            else if (enfocado != null) fovFoco = ModoPCLogica.RuedaFov(fovFoco, rueda, ModoPCLogica.FovNormal);
            else if (enMano != null && equipo == null && rueda != 0f) Distancia(Mathf.Sign(rueda));
        }
        float meta = zoom ? fovZoom : enfocado != null ? fovFoco : ModoPCLogica.FovNormal;
        fov = ModoPCLogica.SuavizarFov(fov, meta, Time.unscaledDeltaTime);
        cam.fieldOfView = fov;

        Mover(kb, enfocado == null && !editando && !pausado);
        ActualizarCarga(enfocado);
        ColocarCamara();
        if (zoom) EnfocarPuerto(empieza, delta);
        else { puertoZoom = enganche = null; imanActivo = false; }
        PoseMano();
        PoseReserva();

        Ray rayo = libre ? cam.ScreenPointToRay(mouse.position.ReadValue())
                         : new Ray(cam.transform.position, cam.transform.forward);
        puntero.transform.SetPositionAndRotation(rayo.origin, Quaternion.LookRotation(rayo.direction));
        blanco = Apuntar(rayo);
        if (puertoZoom != null) ApuntarAlElegido(rayo.origin);
        if (equipo != null && !colocando)
        {
            if (blanco.que == Que.Simple || blanco.que == Que.BotonUI || enfocado != null)
            {
                destino = Destino.Nada;
                if (rackGuia != null) { rackGuia.OcultarGuia(); rackGuia = null; }
            }
            else BuscarDestino(rayo, blanco.distancia);
        }
        bool usa = blanco.que == Que.Simple;
        // La rueda del zoom no debe desplazar a la vez la pagina del proyector.
        if (usa && zoom && !mouse.leftButton.isPressed && pantallaProyector != null &&
            (blanco.interactuable as Component).transform == pantallaProyector) usa = false;
        // mientras se mantiene el clic (arrastrar en el proyector) no cambia de objeto
        if (puntero.Tomado == null) puntero.Apuntar(usa ? blanco.interactuable : null, blanco.punto);
        else puntero.Apuntar((IXRInteractable)puntero.Tomado, blanco.punto);

        Clics(mouse, rayo, editando);
        ActualizarSacar(mouse);
        PintarPantalla(libre, editandoAtril);
    }

    // Si TerminalFocusStation / LaptopTerminalManager movieron el rig, la camara se vuelve a asentar.
    void LateUpdate()
    {
        if (mano == null) return;
        var f = TerminalPanel.Focused;
        if (f != enfocadoPrevio)
        {
            if (f != null) { if (enfocadoPrevio == null) pitchGuardado = pitch; mirarA = f; }
            else pitch = pitchGuardado;
            enfocadoPrevio = f;
            VistaTerminal(f);
            QuitarZoom();
        }
        ColocarCamara();
        if (mirarA != null)
        {
            Vector3 d = mirarA.transform.position - cam.transform.position;
            Vector3 plano = new Vector3(d.x, 0f, d.z);
            if (plano.sqrMagnitude > 1e-4f)
            {
                origen.transform.rotation = Quaternion.LookRotation(plano, Vector3.up);
                pitch = Mathf.Clamp(-Mathf.Atan2(d.y, plano.magnitude) * Mathf.Rad2Deg, -85f, 85f);
                ColocarCamara();
            }
            mirarA = null;
        }
    }

    // =================================================================== teclado, camara, movimiento

    void Teclas(Keyboard kb, ref TerminalPanel enfocado, bool editando)
    {
        if (kb.f1Key.wasPressedThisFrame) hud.AlternarAyuda();
        if (kb.f5Key.wasPressedThisFrame) Sensibilidad(0.8f);
        if (kb.f6Key.wasPressedThisFrame) Sensibilidad(1.25f);

        if (!kb.escapeKey.wasPressedThisFrame) return;
        if (enfocado != null && kb.shiftKey.isPressed) return;  // Shift+Esc: el ESC llega al equipo
        bool sueltas = SoltarTerminales();                      // T1 / T2: siempre
        if (sueltas) enfocado = TerminalPanel.Focused;
        if (sueltas && enfocado == null) return;
        if (enfocado != null)
        {
            // Antes de que TerminalPanel lea la tecla: asi el ESC no se envia a la consola.
            if (enfocado.focusKeyOverride != null) enfocado.focusKeyOverride();
            else enfocado.SetFocus(false);
            enfocado = TerminalPanel.Focused;
        }
        else if (!editando)                                      // libera el cursor; clic para volver
        {
            pausado = true;
            Avisar("Clic para volver");
        }
    }

    void Sensibilidad(float factor)
    {
        sens = Mathf.Clamp(sens * factor, 0.02f, 0.4f);
        PlayerPrefs.SetFloat(PrefSens, sens);
        Avisar("Sensibilidad del raton: " + Mathf.RoundToInt(sens / 0.08f * 100f) + " %");
    }

    // La barra de direccion del proyector usa el teclado sin TerminalPanel: se consulta 5 veces por
    // segundo, y solo despues de haber hecho clic en el atril.
    bool EditandoAtril()
    {
        if (!atrilPosible || campoEditando == null) return false;
        if (Time.unscaledTime < proximoAtril) return editandoAtril;
        proximoAtril = Time.unscaledTime + 0.2f;
        editandoAtril = false;
        foreach (var a in atriles)
            if (a != null && (bool)campoEditando.GetValue(a)) editandoAtril = true;
        if (!editandoAtril) atrilPosible = false;
        return editandoAtril;
    }

    // Desenfocar() es privado en ProyectorAtril: se llama por reflexion para no tocar ese script.
    void DesenfocarAtril()
    {
        if (desenfocarAtril != null)
            foreach (var a in atriles)
                if (a != null) desenfocarAtril.Invoke(a, null);
        atrilPosible = false;
        editandoAtril = false;
    }

    bool ApuntaAlAtril()
    {
        var c = blanco.que == Que.BotonUI ? (Component)blanco.boton : blanco.interactuable as Component;
        return c != null && c.GetComponentInParent<ProyectorAtril>() != null;
    }

    void Mirar(Vector2 delta)
    {
        if (delta.x != 0f) origen.transform.Rotate(Vector3.up, delta.x * sens, Space.World);
        pitch = Mathf.Clamp(pitch - delta.y * sens, -85f, 85f);
    }

    // Rueda sin zoom: acerca o aleja lo que se lleva.
    void Distancia(float sentido)
    {
        if (mueble)
        {
            var plano = new Vector3(muebleRel.x, 0f, muebleRel.z);
            float d = plano.magnitude;
            if (d < 0.01f) return;
            float k = Mathf.Clamp(d + sentido * 0.1f, 0.6f, 2.5f) / d;
            muebleRel = new Vector3(muebleRel.x * k, muebleRel.y, muebleRel.z * k);
        }
        else distMano = Mathf.Clamp(distMano + sentido * 0.07f, 0.25f, grandeEnMano != null ? 2f : 1.3f);
    }

    // =================================================================== zoom sobre puertos

    // Al empezar el zoom centra la vista en el puerto de la mira; despues manda el raton, con un iman leve
    // solo cuando esta quieto. Con las manos vacias y lejos de un puerto es una lupa normal.
    void EnfocarPuerto(bool empieza, Vector2 delta)
    {
        if (enMano != null && !HayCable) { puertoZoom = enganche = null; return; }
        Vector3 ojo = cam.transform.position, mirada = cam.transform.forward;
        bool conCable = HayCable;
        if (empieza)
        {
            enganche = ElegirPuerto(ojo, mirada, conCable ? ModoPCLogica.ConoEnganche : ModoPCLogica.ConoEngancheMano);
            puertoZoom = enganche;
            imanActivo = !conCable && enganche != null;
            finEnganche = Time.unscaledTime + ModoPCLogica.TiempoEnganche;
            ratonQuieto = 0f;
        }
        else
            puertoZoom = ElegirPuerto(ojo, mirada, conCable ? ModoPCLogica.ConoElegir : ModoPCLogica.ConoEngancheMano);

        ratonQuieto = delta.sqrMagnitude > 0.25f ? 0f : ratonQuieto + Time.unscaledDeltaTime;
        if (delta.sqrMagnitude > ModoPCLogica.RatonCancela * ModoPCLogica.RatonCancela) enganche = null;
        if (enganche != null && Time.unscaledTime < finEnganche)
        {
            puertoZoom = enganche;
            Centrar(Ancla(enganche), 1f - Mathf.Exp(-ModoPCLogica.VelEnganche * Time.unscaledDeltaTime));
        }
        else
        {
            enganche = null;
            if ((conCable || imanActivo) && puertoZoom != null &&
                ModoPCLogica.Angulo(ojo, mirada, Ancla(puertoZoom)) <= ModoPCLogica.ConoIman)
                Centrar(Ancla(puertoZoom), ModoPCLogica.FactorIman(Time.unscaledDeltaTime, ratonQuieto));
        }
    }

    void Centrar(Vector3 punto, float k)
    {
        if (k <= 0f) return;
        ModoPCLogica.Orientacion(cam.transform.position, punto, out float guinada, out float cabeceo);
        origen.transform.Rotate(Vector3.up, ModoPCLogica.Giro(origen.transform.eulerAngles.y, guinada) * k, Space.World);
        pitch = Mathf.Clamp(pitch + (cabeceo - pitch) * k, -85f, 85f);
        ColocarCamara();
    }

    Component ElegirPuerto(Vector3 o, Vector3 d, float cono)
    {
        Component mejor = null;
        float menor = float.MaxValue;
        for (int i = 0, total = NumEnchufes; i < total; i++)
        {
            var p = Enchufe(i);
            Vector3 ancla = Ancla(p);
            Vector3 v = ancla - o;
            if (v.sqrMagnitude > AlcancePuertoZoom * AlcancePuertoZoom) continue;
            float nota = ModoPCLogica.Puntuar(ModoPCLogica.Angulo(o, d, ancla), cono, p == puertoZoom);
            if (nota >= menor) continue;
            float largo = v.magnitude;
            if (largo < 0.02f || Vector3.Dot(v, Adentro(p)) < ModoPCLogica.MinFrente * largo) continue;
            if (!SeVe(o, v * (1f / largo), largo - ModoPCLogica.HolguraTapado)) continue;
            menor = nota; mejor = p;
        }
        return mejor;
    }

    bool SeVe(Vector3 o, Vector3 d, float largo)
    {
        int n = Physics.RaycastNonAlloc(o, d, hits, largo, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++)
            if (!Propio(hits[i].collider)) return false;
        return true;
    }

    // Con zoom, el clic actua sobre el puerto resaltado: enchufa, o agarra el conector que tiene puesto.
    void ApuntarAlElegido(Vector3 ojo)
    {
        if (blanco.que == Que.BotonUI) return;
        if (!HayCable)
        {
            // Manos vacias: no se quita el clic a un boton ni a un conector suelto que se apunta de lleno.
            if (blanco.que == Que.Simple || blanco.que == Que.Rollo) return;
            if (blanco.que == Que.Agarrable && blanco.puerto == null)
            {
                var suelto = (blanco.interactuable as Component).GetComponent<CableConnector>();
                var ac = (blanco.interactuable as Component).GetComponent<ConectorCorriente>();
                if ((suelto == null || !suelto.IsConnected) && (ac == null || ac.TomaActual == null)) return;
            }
        }
        var g = !HayCable ? Puesto(puertoZoom) : null;
        blanco.puerto = puertoZoom;
        blanco.punto = Ancla(puertoZoom);
        blanco.distancia = Vector3.Distance(ojo, blanco.punto);
        blanco.interactuable = g;
        blanco.que = g != null ? Que.Agarrable : Que.Puerto;
    }

    void Girar(Vector2 delta, float rueda)
    {
        if (mueble)                                             // un mueble solo gira sobre el piso
        {
            giro = Quaternion.AngleAxis(-delta.x * 0.4f + (rueda != 0f ? Mathf.Sign(rueda) * 15f : 0f), Vector3.up) * giro;
            return;
        }
        giro = Quaternion.AngleAxis(-delta.x * 0.4f, Vector3.up) * Quaternion.AngleAxis(delta.y * 0.4f, Vector3.right) * giro;
        if (rueda != 0f) giro = Quaternion.AngleAxis(Mathf.Sign(rueda) * 15f, Vector3.forward) * giro;
    }

    void Mover(Keyboard kb, bool activo)
    {
        float x = 0f, z = 0f;
        bool correr = false, agachar = false;
        if (activo)
        {
            x = (kb.dKey.isPressed ? 1f : 0f) - (kb.aKey.isPressed ? 1f : 0f);
            z = (kb.wKey.isPressed ? 1f : 0f) - (kb.sKey.isPressed ? 1f : 0f);
            correr = kb.shiftKey.isPressed;
            agachar = kb.ctrlKey.isPressed || kb.cKey.isPressed;
        }

        float meta = agachar ? ModoPCLogica.OjosAgachado : ModoPCLogica.OjosDePie;
        // no ponerse de pie debajo de algo
        if (meta > ojos + 0.01f && Physics.CheckSphere(origen.transform.position + Vector3.up * ModoPCLogica.OjosDePie,
                                                       0.12f, ~0, QueryTriggerInteraction.Ignore))
            meta = ojos;
        ojos = Mathf.MoveTowards(ojos, meta, 2.5f * Time.deltaTime);
        AjustarCapsula();

        if (!cc.enabled) return;
        bool agachado = ojos < ModoPCLogica.OjosDePie - 0.1f;
        Vector3 v = ModoPCLogica.Velocidad(x, z, origen.transform.eulerAngles.y, correr, agachado);
        if (equipo != null && !agachado) v = v * (correr ? ModoPCCargaLogica.FactorCorriendo : ModoPCCargaLogica.FactorAndando);
        vy = cc.isGrounded ? -1f : vy - 9.81f * Time.deltaTime;
        v.y = vy;
        cc.Move(v * Mathf.Min(Time.deltaTime, 0.05f));

        if (origen.transform.position.y < posInicial.y - 5f)         // se salio del mundo
        {
            cc.enabled = false;
            origen.transform.position = posInicial;
            cc.enabled = true;
            ColisionConectores.JugadorReactivado();
            vy = 0f;
        }
    }

    void AjustarCapsula()
    {
        float alto = ojos + 0.1f;
        cc.height = alto;
        cc.center = new Vector3(0f, alto * 0.5f + Piel, 0f);
    }

    void ColocarCamara()
    {
        var t = cam.transform;
        // Ante una terminal o una laptop enfocada la camara va a la altura de la pantalla (el rig no se mueve).
        t.position = panelVisto != null && TerminalPanel.Focused == panelVisto ? ojoTerminal
                   : origen.transform.position + Vector3.up * ojos;
        t.rotation = origen.transform.rotation * Quaternion.Euler(pitch, 0f, 0f);
    }

    // =================================================================== punteria

    Blanco Apuntar(Ray r)
    {
        var res = new Blanco { que = Que.Nada, distancia = AlcanceUsar, punto = r.origin + r.direction * AlcanceUsar };

        if (ApuntarLaptop(r, ref res)) return res;

        // 1) lo primero que corta el rayo (sin contar al jugador, lo que lleva ni los triggers sueltos)
        int n = Physics.RaycastNonAlloc(r.origin, r.direction, hits, AlcanceUsar, ~0, QueryTriggerInteraction.Collide);
        Collider primero = null;
        IXRInteractable primeroInter = null;
        float obstaculo = AlcanceUsar;
        Vector3 punto = res.punto;
        for (int i = 0; i < n; i++)
        {
            var c = hits[i].collider;
            if (hits[i].distance >= obstaculo || Propio(c)) continue;
            bool es = gestor.TryGetInteractableForCollider(c, out var inter);
            if (c.isTrigger && !es) continue;               // esferas de los puertos, zonas, etc.
            primero = c;
            primeroInter = es ? inter : null;
            obstaculo = hits[i].distance;
            punto = hits[i].point;
        }
        res.punto = punto;
        res.distancia = obstaculo;

        // 2) puertos: con un cable en la mano manda el puerto mas centrado en la mira
        if (HayCable)
        {
            var p = PuertoBajoMira(r, obstaculo);
            if (p != null) { res.que = Que.Puerto; res.puerto = p; res.punto = Ancla(p); return res; }
        }

        // Teclado de una terminal sin enfocar: la enfoca (enfocada, sus teclas escriben).
        if (grandeEnMano == null && TecladoApuntado(r, obstaculo, ref res)) return res;

        // 3) botones de UI sin collider (p. ej. "F3" de la terminal)
        Barrer();
        for (int i = 0; i < botones.Count; i++)
        {
            var b = botones[i];
            if (b == null || !b.isActiveAndEnabled || !b.interactable) continue;
            if (!CortaBoton(b, r, out float d) || d > obstaculo + 0.02f) continue;
            res.que = Que.BotonUI; res.boton = b; res.distancia = d; res.punto = r.GetPoint(d);
            return res;
        }

        if (primero != null)
        {
            // Tablero de cables: con uno de sus cables en la mano se devuelve; si no, el rollo da uno.
            if (CableDelTablero(enMano) != null && EnTablero(res.punto)) { res.que = Que.Tablero; return res; }
            var gancho = primero.GetComponentInParent<DispensadorCable>();
            if (gancho != null) { res.que = Que.Rollo; res.gancho = gancho; res.interactuable = primeroInter; return res; }
            if (grandeEnMano != null)
            {
                var ranura = primero.GetComponentInParent<IModoPCRanura>();
                if (ranura != null && ranura.Acepta(enMano)) { res.que = Que.Ranura; res.ranura = ranura; return res; }
            }
            if (plumonEnMano != null)
            {
                var piz = primero.GetComponent<PizarraSuperficie>();
                if (piz != null && obstaculo <= AlcanceAgarrar) { res.que = Que.Pizarra; res.pizarra = piz; return res; }
            }
            // Chasis de un equipo: un puerto, conector o mando sobre el siempre gana.
            var eq = primero.GetComponentInParent<EquipoMontable>();
            var parte = primeroInter as Component;
            if (eq != null && (parte == null || parte.GetComponent<EquipoMontable>() != null))
            {
                res.cuerpo = eq;
                if (enMano != null) return res;
                if (PuertoLibreOEnchufado(r, obstaculo, ref res)) return res;
                if (PiezaPequena(r, obstaculo, ref res)) return res;
                if (obstaculo <= AlcanceAgarrar) { res.que = Que.Equipo; res.equipo = eq; }
                return res;
            }
            if (primeroInter is XRGrabInteractable)
            {
                if (enMano == null && obstaculo <= AlcanceAgarrar) { res.que = Que.Agarrable; res.interactuable = primeroInter; }
                return res;
            }
            if (primeroInter is XRBaseInteractable) { res.que = Que.Simple; res.interactuable = primeroInter; return res; }
        }
        if (enMano != null) return res;

        // 4) mano vacia: conector enchufado junto a la mira, o puerto libre (solo informa)
        if (PuertoLibreOEnchufado(r, obstaculo, ref res)) return res;

        // 5) piezas pequenas sueltas
        PiezaPequena(r, obstaculo, ref res);
        return res;
    }

    bool PuertoLibreOEnchufado(Ray r, float obstaculo, ref Blanco res)
    {
        var puerto = PuertoBajoMira(r, obstaculo);
        if (puerto == null) return false;
        var g = Puesto(puerto);
        res.punto = Ancla(puerto);
        res.puerto = puerto;
        res.distancia = Vector3.Distance(r.origin, res.punto);
        if (g != null) { res.que = Que.Agarrable; res.interactuable = g; }
        else res.que = Que.Puerto;
        return true;
    }

    // Un poco de margen alrededor del rayo.
    bool PiezaPequena(Ray r, float obstaculo, ref Blanco res)
    {
        int n = Physics.SphereCastNonAlloc(r, 0.012f, hits, Mathf.Min(AlcanceAgarrar, obstaculo + 0.02f), ~0, QueryTriggerInteraction.Ignore);
        float mejor = float.MaxValue;
        for (int i = 0; i < n; i++)
        {
            if (hits[i].distance >= mejor || Propio(hits[i].collider)) continue;
            if (!gestor.TryGetInteractableForCollider(hits[i].collider, out var inter) || !(inter is XRGrabInteractable)) continue;
            if (((Component)inter).GetComponent<EquipoMontable>() != null) continue;
            mejor = hits[i].distance;
            res.que = Que.Agarrable; res.interactuable = inter; res.distancia = mejor;
        }
        return mejor < float.MaxValue;
    }

    bool Propio(Collider c)
    {
        if (c == cc) return true;
        if (reserva != null && c.transform.IsChildOf(reserva.transform)) return true;
        return enMano != null && c.transform.IsChildOf(enMano.transform);
    }

    Component PuertoBajoMira(Ray r, float obstaculo)
    {
        Component mejor = null;
        float menor = float.MaxValue;
        for (int i = 0, total = NumEnchufes; i < total; i++)
        {
            var p = Enchufe(i);
            Vector3 ancla = Ancla(p);
            if ((ancla - r.origin).sqrMagnitude > (AlcancePuerto + 0.1f) * (AlcancePuerto + 0.1f)) continue;
            float radio = p is TomaCorriente ? ModoPCLogica.RadioToma : ModoPCLogica.RadioPuerto;
            if (!ModoPCLogica.PuertoApuntado(r.origin, r.direction, ancla, Adentro(p), AlcancePuerto, obstaculo, out float e, radio)) continue;
            if (e < menor) { menor = e; mejor = p; }
        }
        return mejor;
    }

    bool PuertoCerca(Ray r)
    {
        for (int i = 0, total = NumEnchufes; i < total; i++)
            if (ModoPCLogica.PuertoCerca(r.origin, r.direction, Ancla(Enchufe(i)), AlcanceUsar, blanco.distancia))
                return true;
        return false;
    }

    // Botones de UI en World Space que no tienen interactable XR (el resto ya entra por XRI).
    // Se busca dos veces al principio (no en cada fotograma): los botones de ese tipo ya estan en la escena.
    void Barrer()
    {
        if (barridos >= 2 || Time.unscaledTime < proximoBarrido) return;
        barridos++;
        proximoBarrido = Time.unscaledTime + 3f;
        botones.Clear();
        foreach (var b in FindObjectsByType<Button>(FindObjectsInactive.Include))
        {
            if (b.GetComponent<XRBaseInteractable>() != null) continue;
            var canvas = b.GetComponentInParent<Canvas>(true);
            if (canvas != null && canvas.renderMode == RenderMode.WorldSpace) botones.Add(b);
        }
    }

    static bool CortaBoton(Button b, Ray r, out float d)
    {
        d = 0f;
        var rt = (RectTransform)b.transform;
        var canvas = b.GetComponentInParent<Canvas>();
        if (canvas == null || !canvas.enabled) return false;
        if (!new Plane(rt.forward, rt.position).Raycast(r, out d) || d > AlcanceUsar) return false;
        Vector3 local = rt.InverseTransformPoint(r.GetPoint(d));
        return rt.rect.Contains(new Vector2(local.x, local.y));
    }

    // =================================================================== clics

    void Clics(Mouse mouse, Ray rayo, bool editando)
    {
        if (mouse.leftButton.wasReleasedThisFrame)
        {
            puntero.Soltar();
            dibujando = false;
        }
        if (!mouse.leftButton.wasPressedThisFrame) return;
        if (pausado) { pausado = false; return; }           // el primer clic solo recupera el raton
        // El clic con el que se vuelve desde otro programa de Windows no pulsa nada.
        if (Time.unscaledTime < sinClicHasta) return;
        if (laptopVista != null && blanco.que != Que.BotonUI && blanco.que != Que.Simple) return;
        if (editando && !ApuntaAlAtril()) { DesenfocarAtril(); return; }   // clic fuera: solo sale del campo

        if (equipo != null && blanco.que != Que.Simple && blanco.que != Que.BotonUI) { ClicCargando(); return; }

        SoltarTerminalAnterior();

        switch (blanco.que)
        {
            case Que.Terminal:
                blanco.estacion.Enter();
                break;
            case Que.Equipo:
                if (blanco.equipo.Montado) EmpezarASacar(blanco.equipo);
                else TomarEquipo(blanco.equipo);
                break;
            case Que.Puerto:
                if (HayCable) Enchufar(blanco.puerto);
                break;
            case Que.Rollo:
                TomarDelTablero(blanco.gancho);
                break;
            case Que.Tablero:
                DevolverAlTablero();
                break;
            case Que.Simple:
                var comp = blanco.interactuable as Component;
                if (comp != null && comp.GetComponentInParent<ProyectorAtril>() != null) { atrilPosible = true; proximoAtril = 0f; }
                if (EnfocarLaptop(comp)) break;
                puntero.Tomar(blanco.interactuable as IXRSelectInteractable);
                break;
            case Que.BotonUI:
                if (EventSystem.current != null)
                {
                    evento = new PointerEventData(EventSystem.current) { button = PointerEventData.InputButton.Left };
                    ExecuteEvents.Execute(blanco.boton.gameObject, evento, ExecuteEvents.pointerClickHandler);
                }
                break;
            case Que.Agarrable:
                Agarrar(blanco.interactuable as XRGrabInteractable, blanco.distancia);
                break;
            case Que.Pizarra:
                dibujando = true;
                break;
            case Que.Ranura:
                var equipo = enMano;
                var ranura = blanco.ranura;
                Soltar();
                ranura.Colocar(equipo);
                break;
            default:
                if (enMano == null) break;
                // Con un cable, fallar el puerto por poco no lo suelta.
                if (HayCable && PuertoCerca(rayo)) Avisar("Apunta al centro del puerto (G: soltar)");
                else SoltarTodo();
                break;
        }
    }

    // =================================================================== la mano

    void PoseMano()
    {
        if (mano.attachTransform == null) return;
        var c = cam.transform;
        if (equipo != null)
        {
            mano.attachTransform.SetPositionAndRotation(cargaPos + cargaRot * asaPos, cargaRot * asaRot);
            return;
        }
        if (mueble)
        {
            // Se mueve con el jugador (sin cabeceo), conservando como se tomo: sin saltos.
            Quaternion rumbo = Quaternion.Euler(0f, origen.transform.eulerAngles.y, 0f);
            mano.attachTransform.SetPositionAndRotation(origen.transform.position + rumbo * muebleRel, rumbo * giro * muebleRot);
            return;
        }
        if (dibujando && blanco.que == Que.Pizarra && plumonEnMano != null)
        {
            // La punta se apoya en la pizarra: se calcula donde debe quedar el agarre.
            Transform s = blanco.pizarra.transform;              // +Z hacia la pared
            Quaternion rPunta = Quaternion.LookRotation(s.forward, s.up);
            Quaternion rAgarre = rPunta * Quaternion.Inverse(puntaRot);
            Vector3 pPunta = blanco.punto - s.forward * 0.004f;
            mano.attachTransform.SetPositionAndRotation(pPunta - rAgarre * puntaPos, rAgarre);
            return;
        }
        Vector3 local = grandeEnMano != null ? new Vector3(0f, -grandeEnMano.bajada, distMano)
                                             : new Vector3(0.07f, -0.07f, distMano);
        // ante una terminal, lo que se lleva no tapa la pantalla
        if (panelVisto != null && grandeEnMano == null) local = new Vector3(0.45f, -0.3f, 0.5f);
        // Con zoom, lo que se lleva se aparta para no tapar el puerto.
        float k = Mathf.Clamp01((ModoPCLogica.FovNormal - fov) / (ModoPCLogica.FovNormal - ModoPCLogica.FovZoom));
        if (grandeEnMano == null && k > 0f)
        {
            float sinZoom = local.magnitude;
            local = SinChocar(Vector3.Lerp(local, ModoPCLogica.PosApartada(distMano, fov, cam.aspect), k), sinZoom);
        }
        mano.attachTransform.SetPositionAndRotation(c.TransformPoint(local), c.rotation * giro);
    }

    // Acerca a la camara (en la misma direccion de vista) lo que quedaria pegado a un puerto o a una cara.
    Vector3 SinChocar(Vector3 local, float sinZoom)
    {
        float largo = local.magnitude;
        Vector3 ojo = cam.transform.position;
        Vector3 d = (cam.transform.TransformPoint(local) - ojo) * (1f / largo);
        float libre = Mathf.Min(largo, sinZoom);
        int n = Physics.SphereCastNonAlloc(new Ray(ojo, d), ModoPCLogica.MargenMano, hits, libre, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++)
            if (!Propio(hits[i].collider) && hits[i].distance < libre) libre = hits[i].distance;
        for (int i = 0, total = NumEnchufes; i < total; i++)
            libre = ModoPCLogica.AntesDeEsfera(ojo, d, libre, Ancla(Enchufe(i)), ModoPCLogica.MargenMano);
        return local * (ModoPCLogica.ProfundidadZoom(largo, sinZoom, libre) / largo);
    }

    void Agarrar(XRGrabInteractable g, float distancia)
    {
        if (g == null) return;
        if (enMano != null) Soltar();
        var plug = g.GetComponent<CableConnector>();
        var corriente = g.GetComponent<ConectorCorriente>();
        var plumon = g.GetComponent<Plumon>();
        var grande = g.GetComponent<ModoPCCargaGrande>();
        giro = Quaternion.identity;
        distMano = grande != null ? grande.distancia : Mathf.Clamp(distancia, 0.35f, 0.6f);
        grandeEnMano = grande;
        plumonEnMano = plumon;
        mueble = plug == null && corriente == null && plumon == null && grande == null && EsMueble(g);
        if (mueble)
        {
            Transform at = g.GetAttachTransform(mano);
            Quaternion inv = Quaternion.Inverse(Quaternion.Euler(0f, origen.transform.eulerAngles.y, 0f));
            muebleRel = inv * (at.position - origen.transform.position);
            muebleRot = inv * at.rotation;
        }
        PoseMano();

        XRBaseInteractable.MovementType? tipo = null;
        if (grande != null) tipo = XRBaseInteractable.MovementType.VelocityTracking;    // choca al llevarlo
        else if (plumon != null) tipo = XRBaseInteractable.MovementType.Instantaneous;  // trazo preciso
        if (!mano.Tomar(g, tipo)) { grandeEnMano = null; plumonEnMano = null; mueble = false; return; }

        enMano = g;
        cableEnMano = plug;
        corrienteEnMano = corriente;
        if (plumon != null && plumon.punta != null)
        {
            Transform at = g.GetAttachTransform(mano);
            puntaPos = Quaternion.Inverse(at.rotation) * (plumon.punta.position - at.position);
            puntaRot = Quaternion.Inverse(at.rotation) * plumon.punta.rotation;
        }
        collidersMano = g.GetComponentsInChildren<Collider>();
        IgnorarJugador(true);
    }

    static bool EsMueble(XRGrabInteractable g)
    {
        Vector3 min = default, max = default;
        bool hay = false;
        foreach (var c in g.GetComponentsInChildren<Collider>())
        {
            if (c.isTrigger || !c.enabled) continue;
            var b = c.bounds;
            min = hay ? Vector3.Min(min, b.min) : b.min;
            max = hay ? Vector3.Max(max, b.max) : b.max;
            hay = true;
        }
        Vector3 t = max - min;
        return hay && Mathf.Max(t.x, Mathf.Max(t.y, t.z)) > TamMueble;
    }

    void Soltar()
    {
        var g = enMano;
        if (g == null) return;
        if (sinLanzar != null && sinLanzar != g) { sinLanzar.throwOnDetach = true; sinLanzar = null; }
        if (g.throwOnDetach) { g.throwOnDetach = false; sinLanzar = g; sinLanzarHasta = Time.frameCount + 3; }
        mano.Soltar();
        var rb = g.GetComponent<Rigidbody>();
        if (rb != null && !rb.isKinematic) { rb.linearVelocity = Vector3.zero; rb.angularVelocity = Vector3.zero; }
        OlvidarMano();
    }

    void OlvidarMano()
    {
        mano.Soltar();
        // Un equipo nunca vuelve a chocar con el jugador (EquipoMontable lo apaga; no se reactiva aqui).
        // Un conector tampoco: ColisionConectores lo mantiene sin choque con el jugador.
        if (equipo == null && cableEnMano == null && corrienteEnMano == null) IgnorarJugador(false);
        enMano = null; cableEnMano = null; corrienteEnMano = null; plumonEnMano = null; grandeEnMano = null; collidersMano = null;
        mueble = false;
        dibujando = false;
        LimpiarCarga();
    }

    void IgnorarJugador(bool ignorar) => Ignorar(collidersMano, ignorar);

    void Ignorar(Collider[] lista, bool ignorar)
    {
        if (lista == null || cc == null || !cc.enabled) return;
        foreach (var c in lista)
            if (c != null && !c.isTrigger && c.enabled && c.gameObject.activeInHierarchy) Physics.IgnoreCollision(c, cc, ignorar);
    }

    // =================================================================== pantalla

    void Avisar(string texto)
    {
        avisoTexto = texto;
        avisoHasta = Time.unscaledTime + 2.5f;
    }

    void PintarPantalla(bool libre, bool editando)
    {
        bool util = blanco.que != Que.Nada || (equipo != null && destino != Destino.Nada);
        hud.Mira(!libre, util);
        bool grandeYClaro = puertoZoom != null && blanco.puerto == puertoZoom;
        hud.Marcar(!grandeYClaro && blanco.puerto != null && blanco.que == Que.Puerto, blanco.punto, Compatible(blanco.puerto));
        if (grandeYClaro) PintarPuerto();
        else { hud.OcultarPuerto(); claveZoom = null; }

        if (avisoTexto != null)
        {
            if (Time.unscaledTime < avisoHasta) { hud.Texto(avisoTexto); claveTexto = null; claveQue = (Que)(-1); return; }
            avisoTexto = null;
            claveQue = (Que)(-1);
        }

        if (editando)
        {
            if (claveQue != (Que)(-2)) { claveQue = (Que)(-2); hud.Texto("Escribiendo \u2014 Esc para salir"); }
            return;
        }

        if (laptopVista != null)
        {
            if (claveQue != (Que)(-6)) { claveQue = (Que)(-6); hud.Texto("Esc o F2: salir   \u00b7   rueda: zoom"); }
            return;
        }

        if (vista != null && (blanco.que == Que.Nada || blanco.que == Que.Simple || blanco.que == Que.BotonUI))
        {
            string estado = EstadoTerminal();
            if (claveQue != (Que)(-5) || !ReferenceEquals(estado, textoPantalla)) { claveQue = (Que)(-5); textoPantalla = estado; hud.Texto(estado); }
            return;
        }

        if (grandeYClaro)                                   // el nombre ya sale grande junto al puerto
        {
            if (claveQue != (Que)(-3)) { claveQue = (Que)(-3); hud.Texto(""); }
            return;
        }

        if (TextoDeCarga()) return;

        // El texto solo se reconstruye cuando cambia lo apuntado.
        Object clave = blanco.estacion != null ? blanco.estacion
                     : blanco.puerto != null ? (Object)blanco.puerto
                     : blanco.boton != null ? blanco.boton
                     : blanco.interactuable as Object;
        if (clave == null) clave = enMano;
        bool ocupada = enMano != null;
        if (clave == null) clave = blanco.gancho;
        if (blanco.que == Que.Nada && blanco.cuerpo != null) clave = blanco.cuerpo;
        int estadoTexto = EstadoDelTexto();
        if (clave == claveTexto && blanco.que == claveQue && ocupada == claveOcupada && estadoTexto == claveEstado) return;
        claveTexto = clave; claveQue = blanco.que; claveOcupada = ocupada; claveEstado = estadoTexto;
        hud.Texto(Describir());
    }

    // Recuadro sobre el puerto y su nombre en grande (en pantalla: lo que se lleva no lo tapa).
    void PintarPuerto()
    {
        Vector3 ancla = Ancla(puertoZoom);
        Vector3 lado = cam.transform.right * (puertoZoom is TomaCorriente ? 0.014f : 0.007f);
        Vector3 en = cam.WorldToScreenPoint(ancla);
        float ancho = Vector3.Distance(cam.WorldToScreenPoint(ancla - lado), cam.WorldToScreenPoint(ancla + lado));
        bool ocupado = Ocupado(puertoZoom), cable = HayCable, bien = Compatible(puertoZoom);
        if (puertoZoom != claveZoom || ocupado != claveZoomOcupado || cable != claveZoomCable || bien != claveZoomBien)
        {
            claveZoom = puertoZoom; claveZoomOcupado = ocupado; claveZoomCable = cable; claveZoomBien = bien;
            hud.TextoPuerto(Nombre(puertoZoom) + (ocupado ? cable ? "  -  ocupado" : "  -  clic: sacar"
                                                          : cable ? bien ? "  -  clic: enchufar" : "  -  ahi no va" : "  -  libre"));
        }
        hud.Puerto(en, ancho, cable ? bien : !ocupado);
    }

    string Describir()
    {
        switch (blanco.que)
        {
            case Que.Terminal:
                return TextoApuntandoTerminal(blanco.estacion);
            case Que.Puerto:
                string estado = Ocupado(blanco.puerto) ? "ocupado" : HayCable ? "ahi no va" : "libre";
                return Compatible(blanco.puerto)
                    ? Nombre(blanco.puerto) + "  -  clic: enchufar"
                    : Nombre(blanco.puerto) + "  (" + estado + ")";
            case Que.Agarrable:
                var comp = blanco.interactuable as Component;
                var plug = comp != null ? comp.GetComponent<CableConnector>() : null;
                if (plug != null)
                    return plug.IsConnected ? Nombre(plug.ConnectedPort) + "  -  " + plug + "  -  clic: sacar"
                                            : plug + (plug.IsConsole ? " (consola)" : "") + "  -  clic: agarrar";
                var ac = comp != null ? comp.GetComponent<ConectorCorriente>() : null;
                if (ac != null)
                    return ac.TomaActual != null ? ac.TomaActual.Nombre + "  -  clic: sacar" : NombreExtremo(ac) + "  -  clic: agarrar";
                return (comp != null ? comp.name.Replace('_', ' ') : "Objeto") + "  -  clic: agarrar";
            case Que.Rollo:
                int quedan = blanco.gancho.central != null ? blanco.gancho.central.Quedan(blanco.gancho.tipo) : 0;
                return NombreTipo(blanco.gancho.tipo) + " (" + DispensadorLogica.Largo(blanco.gancho.tipo) + " m)  -  " +
                       (enMano != null ? "suelta lo que llevas" : quedan > 0 ? "clic: tomar (" + DispensadorLogica.Rotulo(quedan) + ")" : "no quedan");
            case Que.Tablero:
                return "Tablero  -  clic: devolver el cable";
            case Que.Simple:
                var interruptor = Interruptor(blanco.interactuable as Component);
                if (interruptor != null) return TextoInterruptor(interruptor);
                var mirado = blanco.interactuable as Component;
                var terminal = mirado != null && mirado.GetComponentInParent<Canvas>() == null
                    ? mirado.GetComponentInParent<TerminalFocusStation>() : null;
                if (terminal != null) return TextoApuntandoTerminal(terminal);
                return Etiqueta(mirado) + "  -  clic";
            case Que.BotonUI:
                return "Boton  -  clic";
            case Que.Pizarra:
                return plumonEnMano != null && plumonEnMano.modo == Plumon.Modo.Borrar ? "Manten el clic: borrar" : "Manten el clic: escribir";
            case Que.Ranura:
                return blanco.ranura.Nombre + "  -  clic: montar";
            default:
                if (enMano == null) return "";
                return (blanco.cuerpo != null ? blanco.cuerpo.DeviceId + "   \u00b7   " : "") + (cableEnMano != null ? cableEnMano.ToString() : corrienteEnMano != null ? NombreExtremo(corrienteEnMano)
                                                                     : enMano.name.Replace('_', ' ')) +
                       "  -  " + (HayCable ? "clic derecho: zoom   G" : "clic o G") + ": soltar   rueda: distancia   R: girar" +
                       (reserva != null ? "   X: otro extremo" : "");
        }
    }

    static string Etiqueta(Component c)
    {
        if (c == null) return "Usar";
        if (c.GetComponentInParent<RackDoor>() != null) return "Puerta del rack";
        if (c.GetComponentInParent<PuertaCorredera>() != null) return "Puerta corredera";
        if (c.GetComponentInParent<LectorAcceso>() != null) return "Lector de tarjeta";
        if (c.GetComponentInParent<PizarraBoton>() is PizarraBoton b)
            return b.accion == PizarraBoton.Accion.Limpiar ? "Limpiar pizarra" : "Guardar pizarra";
        if (c.GetComponentInParent<ProyectorPantallaInput>() != null) return "Pantalla del proyector";
        var laptop = c.GetComponentInParent<LaptopStation>();
        if (laptop != null) return "Laptop " + laptop.label;
        if (c.GetComponentInParent<TerminalFocusStation>() != null && c.GetComponentInParent<Canvas>() == null)
            return "Terminal de consola";
        var texto = c.GetComponentInChildren<TMPro.TMP_Text>();
        return texto != null && texto.text.Length > 0 && texto.text.Length < 30 && texto.text[0] != '<'
            ? texto.text : c.name.Replace("Tecla_", "Tecla ").Replace('_', ' ');
    }
}
