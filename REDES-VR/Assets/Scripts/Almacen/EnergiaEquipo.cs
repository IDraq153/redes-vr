// =============================================================================
// EnergiaEquipo.cs  -  REDES-VR (hito 3): corriente, interruptor y LED de un equipo del almacen.
// Sin Update(): reacciona a montar, tomas, cables y pulsaciones; el parpadeo es una corrutina.
// Puertos, toma e interruptor solo estan activos con el equipo montado (en el estante no cuestan
// nada), y un LED solo se dibuja si el equipo tiene corriente y le toca encenderse.
// INSPECTOR: lo rellena REDES-VR > Almacen > 4. Actualizar equipos y racks.
// =============================================================================
using System;
using System.Collections;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Filtering;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

[RequireComponent(typeof(EquipoMontable))]
public sealed class EnergiaEquipo : MonoBehaviour
{
    public enum Estado { SinCorriente, Apagado, Encendiendo, Encendido, Error }

    public TomaCorriente toma;
    public XRSimpleInteractable boton;
    public Transform palanca;                 // ME_Interruptor
    public Renderer ledModulo;                // LED_PWR_ME
    public Renderer ledSys, ledPwr;
    public PortSocket[] puertos = Array.Empty<PortSocket>();
    [Tooltip("Puertos, toma e interruptor: activos solo con el equipo montado.")]
    public GameObject[] alMontar = Array.Empty<GameObject>();
    public Material ledOn, ledOff;

    public event Action<EnergiaEquipo> AlCambiar;

    /// <summary>Palanca puesta (se guarda). Sola no enciende nada: hace falta corriente.</summary>
    public bool Interruptor { get; private set; }
    public Estado Actual => nodo != null ? (Estado)(int)nodo.Estado : Estado.SinCorriente;

    /// <summary>Cable enchufado aqui y por el otro extremo a la PDU.</summary>
    public bool TieneCorriente
    {
        get
        {
            if (simulada.HasValue) return simulada.Value;
            var c = toma != null ? toma.Conector : null;
            var t = c != null ? TomaCorriente.De(c.OtroExtremo) : null;
            return t != null && t.EsPdu;
        }
    }
    bool? simulada;
    /// <summary>Solo para la autoprueba cuando no hay cable de corriente en la escena (null = real).</summary>
    public void SimularCorriente(bool? v) { simulada = v; Aplicar(); }

    EquipoMontable equipo;
    EnergiaRest rest;
    EnergiaNodo nodo;
    Coroutine parpadeo;
    Estado pintado = (Estado)(-1);
    Quaternion palancaRot;
    Vector3 palancaPos, palancaCentro;
    float ultimaPulsacion = -10f;
    static bool sinLabAvisado, filtrosPuestos;
    static readonly WaitForSeconds medio = new WaitForSeconds(0.25f);

    void Awake()
    {
        equipo = GetComponent<EquipoMontable>();
        if (palanca != null)
        {
            palancaPos = palanca.localPosition; palancaRot = palanca.localRotation;
            var mf = palanca.GetComponent<MeshFilter>();
            palancaCentro = mf != null && mf.sharedMesh != null ? mf.sharedMesh.bounds.center : Vector3.zero;
        }
    }

    void OnEnable()
    {
        EquipoMontable.AlMontar += Montaje;
        EquipoMontable.AlDesmontar += Montaje;
        TomaCorriente.AlCambiar += Toma;
        PortSocket.OnCableConnected += Cable;
        PortSocket.OnCableDisconnected += Cable;
        if (boton != null) boton.selectEntered.AddListener(Pulsado);
    }

    void OnDisable()
    {
        EquipoMontable.AlMontar -= Montaje;
        EquipoMontable.AlDesmontar -= Montaje;
        TomaCorriente.AlCambiar -= Toma;
        PortSocket.OnCableConnected -= Cable;
        PortSocket.OnCableDisconnected -= Cable;
        if (boton != null) boton.selectEntered.RemoveListener(Pulsado);
        parpadeo = null;
    }

    void Start()
    {
        var lb = FindAnyObjectByType<LabBridge>();
        string n = equipo.DeviceId.ToLowerInvariant();
        rest = new EnergiaRest(lb != null ? lb.baseUrl : "http://127.0.0.1:5000", 45f);
        nodo = new EnergiaNodo(n, rest);
        nodo.Cambio += Pintar;
        nodo.Fallo += Fallo;
        Montaje(equipo);
        Palanca();
        FiltrarPuertos();
        _ = nodo.Sincronizar();          // sin cable de corriente, lo encendido en el laboratorio se apaga
    }

    void OnDestroy() { nodo?.Dispose(); rest?.Dispose(); }

    // ------------------------------------------------------------------ eventos
    void Montaje(EquipoMontable e)
    {
        if (e != equipo) return;
        bool m = equipo.Montado;
        foreach (var g in alMontar) if (g != null && g.activeSelf != m) g.SetActive(m);
        Aplicar();
        Pintar(true);
    }

    void Toma(TomaCorriente t) => Aplicar();        // el otro extremo puede ser el que cambio

    void Cable(PortSocket p, CableConnector c)
    {
        if (p == null || p.deviceId != equipo.DeviceId) return;
        var caja = GetComponent<BoxCollider>();
        if (caja != null && c != null)
            foreach (var col in c.GetComponentsInChildren<Collider>())
                if (!col.isTrigger) Physics.IgnoreCollision(caja, col, true);   // cables creados despues de montar
        Pintar(true);
    }

    void Pulsado(SelectEnterEventArgs a)
    {
        if (Time.time - ultimaPulsacion < 0.4f) return;   // dos manos a la vez
        PulsarInterruptor();
    }

    // ------------------------------------------------------------------ contrato
    public void PulsarInterruptor()
    {
        ultimaPulsacion = Time.time;
        PonerInterruptor(Actual == Estado.Error || !Interruptor);    // en Error, pulsar reintenta
    }

    public void PonerInterruptor(bool puesto)
    {
        if (!equipo.Montado) puesto = false;
        if (Interruptor == puesto && Actual != Estado.Error) return;
        Interruptor = puesto;
        Palanca();
        AlmacenPersistencia.Guardar();
        Aplicar();
    }

    /// <summary>Apaga y suelta todos los cables (antes de devolver el equipo al estante).</summary>
    public void Desconectar()
    {
        Interruptor = false; simulada = null;
        Palanca();
        Aplicar();
        if (toma != null && toma.isActiveAndEnabled) toma.Soltar();
        foreach (var p in puertos)
        {
            if (p == null || !p.isActiveAndEnabled) continue;
            var s = p.GetComponent<XRSocketInteractor>();
            if (s == null || !s.hasSelection) continue;
            s.socketActive = false;
            s.interactionManager.SelectExit((IXRSelectInteractor)s, s.firstInteractableSelected);
            s.socketActive = true;
        }
    }

    int cuentaMotivo = -1; string motivoCables;

    public bool PuedeSacarse(out string motivo)
    {
        int cables = 0;
        for (int i = 0; i < puertos.Length; i++) if (puertos[i] != null && puertos[i].ConnectedPlug != null) cables++;
        bool encendido = Interruptor && TieneCorriente, ac = toma != null && toma.Ocupada;
        if (!encendido && !ac && cables > 0)
        {
            if (cables != cuentaMotivo) { cuentaMotivo = cables; motivoCables = EnergiaNodo.MotivoSacar(false, false, cables); }
            motivo = motivoCables;
        }
        else motivo = EnergiaNodo.MotivoSacar(encendido, ac, cables) ?? "";
        return motivo.Length == 0;
    }

    // ------------------------------------------------------------------ visual
    void Aplicar()
    {
        if (nodo == null) return;
        _ = nodo.Poner(equipo.Montado && TieneCorriente, Interruptor);
        Pintar();
    }

    void Palanca()
    {
        if (palanca == null) return;
        // gira sobre su propio centro (el pivote de la malla esta en el del modulo)
        Vector3 c = palancaRot * Vector3.Scale(palancaCentro, palanca.localScale);
        Vector3 cPadre = palancaPos + c;
        Vector3 eje = transform.right;
        var padre = palanca.parent;
        Quaternion q = Quaternion.AngleAxis(Interruptor ? -12f : 12f, padre != null ? padre.InverseTransformDirection(eje) : Vector3.right);
        palanca.localRotation = q * palancaRot;
        palanca.localPosition = cPadre - q * c;
    }

    void Pintar() => Pintar(false);

    void Pintar(bool forzar)
    {
        if (this == null) return;
        var e = Actual;
        bool cambio = e != pintado;
        if (!cambio && !forzar) return;
        pintado = e;
        if (cambio && parpadeo != null) { StopCoroutine(parpadeo); parpadeo = null; }
        bool conCorriente = e != Estado.SinCorriente, on = e == Estado.Encendido, arranca = e == Estado.Encendiendo;

        Led(ledModulo, equipo.Montado, on);
        Led(ledPwr, on || arranca, true);
        Led(ledSys, on || arranca, on);
        for (int i = 0; i < puertos.Length; i++)
        {
            var p = puertos[i];
            if (p != null && p.led != null) p.led.enabled = on && p.ConnectedPlug != null;
        }
        if (parpadeo == null && conCorriente && isActiveAndEnabled && (arranca || e == Estado.Error))
            parpadeo = StartCoroutine(Parpadeo(e == Estado.Error ? 4 : int.MaxValue));
        if (cambio) AlCambiar?.Invoke(this);
    }

    void Led(Renderer r, bool visible, bool verde)
    {
        if (r == null) return;
        r.enabled = visible;
        var m = verde ? ledOn : ledOff;
        var ms = r.sharedMaterials;                 // LED_PWR del router tiene dos ranuras
        bool distinto = false;
        for (int i = 0; i < ms.Length; i++) if (ms[i] != m) { ms[i] = m; distinto = true; }
        if (distinto) r.sharedMaterials = ms;
    }

    // Arranque: el LED del modulo (y SYS) parpadea hasta que el laboratorio dice "on". Error: 4 veces.
    IEnumerator Parpadeo(int veces)
    {
        for (int i = 0; i < veces; i++)
        {
            Led(ledModulo, true, true); if (veces == int.MaxValue) Led(ledSys, true, true);
            yield return medio;
            Led(ledModulo, true, false); if (veces == int.MaxValue) Led(ledSys, true, false);
            yield return medio;
        }
        parpadeo = null;
    }

    void Fallo(EnergiaError e)
    {
        if (e.SinLaboratorio)
        {
            if (!sinLabAvisado) Debug.LogWarning($"[Energia] sin laboratorio para encender o apagar ({nodo.Nodo}: {e.Message}). No se avisa mas.");
            sinLabAvisado = true;
        }
        else if (nodo.Quiere) Debug.LogWarning($"[Energia] {nodo.Nodo}: {e.Message}. Vuelve a pulsar el interruptor.");
    }

    // ------------------------------------------------------------------ puertos: solo cables
    sealed class SoloCables : IXRSelectFilter, IXRHoverFilter
    {
        public static readonly SoloCables Uno = new SoloCables();
        public bool canProcess => true;
        public bool Process(IXRSelectInteractor a, IXRSelectInteractable b) => b.transform.GetComponent<CableConnector>() != null;
        public bool Process(IXRHoverInteractor a, IXRHoverInteractable b) => b.transform.GetComponent<CableConnector>() != null;
    }

    // SmartSocketInteractor deja pasar lo que no es un cable; un enchufe de corriente no va en un RJ45.
    void FiltrarPuertos()
    {
        foreach (var p in puertos) Filtrar(p);
        if (filtrosPuestos) return;
        filtrosPuestos = true;
        var todos = PortSocket.All;
        for (int i = 0; i < todos.Count; i++) Filtrar(todos[i]);
    }

    static void Filtrar(PortSocket p)
    {
        var s = p != null ? p.GetComponent<XRSocketInteractor>() : null;
        if (s == null) return;
        s.selectFilters.Remove(SoloCables.Uno); s.selectFilters.Add(SoloCables.Uno);
        s.hoverFilters.Remove(SoloCables.Uno); s.hoverFilters.Add(SoloCables.Uno);
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void Reiniciar() { sinLabAvisado = filtrosPuestos = false; }
}
