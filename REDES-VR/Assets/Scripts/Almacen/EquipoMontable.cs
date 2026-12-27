// =============================================================================
// EquipoMontable.cs  -  REDES-VR (hito 2)
// Equipo que se agarra (una o dos manos / clic en modo PC), choca con la sala, se deja en mesas y baldas
// y se monta en un rack por U. El pivote es el centro de la cara frontal (+Z local), como SW1/R1.
// Sin Update(): corrutinas solo mientras se lleva o hasta que se duerme.
// INSPECTOR (lo pone REDES-VR > Almacen > 1. Montar o 4. Actualizar), en /Almacen/Equipos/<ID>:
//   Rigidbody, BoxCollider, XRGrabInteractable (Velocity Tracking, Multiple, sin lanzar),
//   y este componente. Nada static. En modo PC lo lleva ModoPCControlador (Instantaneous, sin fisica).
// =============================================================================
using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Filtering;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

[RequireComponent(typeof(Rigidbody), typeof(XRGrabInteractable))]
public sealed class EquipoMontable : MonoBehaviour, IXRSelectFilter
{
    [SerializeField] string id;                 // no es el deviceId de LabBridge (eso es del hito 3)
    [SerializeField] string nombre;
    [SerializeField] int alturaU = 1;
    [SerializeField] bool soloRackPractica;
    [Tooltip("Fondo (m) detras de la cara frontal.")] public float fondo = 0.28f;
    public Vector3 posCasa;
    public Quaternion rotCasa = Quaternion.identity;
    [Tooltip("Distancia maxima mano-equipo para agarrarlo con el visor.")] public float alcanceMano = 0.35f;
    [Tooltip("A esta distancia (m) de su sitio en el rack aparece la guia.")] public float distanciaIman = 0.3f;

    [Header("Hito 3 (aun sin funcion): donde iran PortSocket, consola, corriente y LED")]
    public Transform[] puntosPuerto = Array.Empty<Transform>();
    public Transform puntoConsola;
    public Transform puntoCorriente;
    public Renderer[] leds = Array.Empty<Renderer>();

    public string DeviceId => id;
    public string Nombre => nombre;
    public int AlturaU => alturaU;
    public bool SoloRackPractica => soloRackPractica;
    public RackMontaje Rack { get; private set; }
    public int U { get; private set; }
    public bool Montado => Rack != null;
    public bool EnMano => grab != null && grab.isSelected;
    public bool canProcess => isActiveAndEnabled;

    public static event Action<EquipoMontable> AlMontar, AlDesmontar;
    static readonly List<EquipoMontable> todos = new List<EquipoMontable>(8);
    public static IReadOnlyList<EquipoMontable> Todos => todos;

    static CableConnector[] conectores;
    static readonly Collider[] cercanos = new Collider[32];
    static readonly WaitForFixedUpdate paso = new WaitForFixedUpdate();
    static readonly WaitForSeconds pausa = new WaitForSeconds(0.25f);

    Rigidbody rb;
    EnergiaEquipo energia;
    XRGrabInteractable grab;
    BoxCollider caja;
    Coroutine llevar, vigilar;
    readonly List<Collider> sillas = new List<Collider>();
    bool visor;                    // lo lleva una mano del visor (el modo PC monta por su cuenta)
    bool preparado;

    /// <summary>Lo escribe el menu del editor.</summary>
    public void Configurar(string identificador, string rotulo, int altura, bool practica)
    {
        id = identificador; nombre = rotulo; alturaU = altura; soloRackPractica = practica;
    }

    void Preparar()
    {
        if (preparado) return;
        preparado = true;
        rb = GetComponent<Rigidbody>();
        grab = GetComponent<XRGrabInteractable>();
        caja = GetComponent<BoxCollider>();
        energia = GetComponent<EnergiaEquipo>();
        rb.maxDepenetrationVelocity = 1f;                 // nunca sale disparado
        rb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
    }

    void Awake() => Preparar();

    void OnEnable()
    {
        Preparar();
        if (!todos.Contains(this)) todos.Add(this);
        grab.selectFilters.Add(this);
        grab.selectEntered.AddListener(AlAgarrar);
        grab.selectExited.AddListener(AlSoltar);
        DispensadorCentral.AlCambiar += Ignorar;          // cables sacados del tablero
    }

    void OnDisable()
    {
        todos.Remove(this);
        grab.selectFilters.Remove(this);
        grab.selectEntered.RemoveListener(AlAgarrar);
        grab.selectExited.RemoveListener(AlSoltar);
        DispensadorCentral.AlCambiar -= Ignorar;
        llevar = vigilar = null;
    }

    void Start()
    {
        conectores = null;
        Ignorar();
        if (!Montado) rb.Sleep();
    }

    // ------------------------------------------------------------------ contrato
    public bool PuedeSacarse(out string motivo)
    {
        Preparar();
        motivo = "";
        return energia == null || !Montado || energia.PuedeSacarse(out motivo);
    }

    public bool Montar(RackMontaje rack, int u)
    {
        Preparar();
        if (rack == null || !rack.Evaluar(this, u, out Pose pose, out _)) return false;
        bool movido = Montado && (Rack != rack || U != u);
        bool igual = Rack == rack && U == u;
        if (movido) { if (energia != null) energia.Desconectar(); Rack = null; U = 0; AlDesmontar?.Invoke(this); }
        Rack = rack; U = u;
        if (EnMano) Soltarlo();
        Fijar(pose);
        Ignorar();
        rack.OcultarGuia();
        if (!igual)
        {
            if (!AlmacenPersistencia.Cargando) Clic(pose.position);
            AlmacenPersistencia.Guardar();
            AlMontar?.Invoke(this);
        }
        return true;
    }

    public void Desmontar()
    {
        Preparar();
        if (!Montado) return;
        if (energia != null) energia.Desconectar();
        Rack = null; U = 0;
        if (!EnMano)
        {
            rb.isKinematic = false;
            rb.useGravity = true;
            rb.WakeUp();
            Vigilar();
        }
        AlmacenPersistencia.Guardar();
        AlDesmontar?.Invoke(this);
    }

    public void DevolverAlEstante()
    {
        Preparar();
        if (energia != null) energia.Desconectar();      // apaga y suelta cables antes de moverlo
        if (EnMano) Soltarlo();
        bool estaba = Montado;
        Rack = null; U = 0;
        rb.detectCollisions = true;
        rb.isKinematic = false;
        rb.useGravity = true;
        Vector3 p = posCasa;
        // si otro equipo esta en su sitio, se deja encima
        for (int k = 0; k < todos.Count; k++)
        {
            var o = todos[k];
            if (o != this && !o.Montado && !o.EnMano && (o.transform.position - p).sqrMagnitude < 0.01f) p.y = o.transform.position.y + 0.047f;
        }
        transform.SetPositionAndRotation(p, rotCasa);
        rb.position = p;
        rb.rotation = rotCasa;
        rb.linearVelocity = Vector3.zero;
        rb.angularVelocity = Vector3.zero;
        rb.Sleep();
        AlmacenPersistencia.Guardar();
        if (estaba) AlDesmontar?.Invoke(this);
    }

    // ------------------------------------------------------------------ agarre
    public bool Process(IXRSelectInteractor interactor, IXRSelectInteractable interactable)
    {
        if (interactor is XRSocketInteractor) return false;
        if (interactor.IsSelecting(interactable)) return true;
        var c = interactor as Component;
        if (Montado && !PuedeSacarse(out string porque))
        {
            if (c != null && !EsModoPC(c)) LetreroMotivo.Intento(this, interactor, porque);   // en el visor
            return false;
        }
        if (c == null || EsModoPC(c)) return true;           // el modo PC ya limita la distancia
        Vector3 p = c.transform.position;
        return caja == null || (caja.ClosestPoint(p) - p).sqrMagnitude <= alcanceMano * alcanceMano;
    }

    static bool EsModoPC(object o) => o != null && o.GetType().Name == "ModoPCInteractor";

    void AlAgarrar(SelectEnterEventArgs a)
    {
        visor = !EsModoPC(a.interactorObject);
        if (Montado) Desmontar();
        Ignorar();
        IgnorarSillas(true);
        // en modo PC las colisiones y la guia las lleva ModoPCControlador
        if (visor && llevar == null && isActiveAndEnabled) llevar = StartCoroutine(Llevar());
    }

    void AlSoltar(SelectExitEventArgs a)
    {
        if (grab.isSelected || !isActiveAndEnabled) return;      // queda la otra mano
        if (llevar != null) { StopCoroutine(llevar); llevar = null; }
        // con el visor, se monta si al soltar la guia esta verde
        RackMontaje rack = null;
        int u = 0;
        if (!a.isCanceled && visor && !Montado &&
            RackMontaje.BuscarPorPose(new Pose(transform.position, transform.rotation), distanciaIman, this, out var r, out int ur, out _, out bool valida, out _) && valida)
        { rack = r; u = ur; }
        RackMontaje.OcultarTodas();
        StartCoroutine(TrasSoltar(rack, u));
    }

    // XRGrabInteractable repone el Rigidbody al soltar: se decide el estado un paso de fisica despues.
    IEnumerator TrasSoltar(RackMontaje rack, int u)
    {
        yield return paso;
        if (EnMano) yield break;
        rb.detectCollisions = true;
        if (rack != null && !Montado) Montar(rack, u);
        if (Montado)
        {
            if (Rack.Evaluar(this, U, out Pose pose, out _)) Fijar(pose);
        }
        else
        {
            rb.isKinematic = false;
            rb.useGravity = true;
            SacarDelRack();
            rb.linearVelocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
            rb.WakeUp();
            Vigilar();
        }
        Ignorar();
    }

    // Mientras se lleva: dentro del hueco de un rack no choca (para poder meterlo) y se ensena la guia.
    IEnumerator Llevar()
    {
        RackMontaje conGuia = null;
        while (grab.isSelected)
        {
            yield return paso;
            bool dentro = RackMontaje.HuecoEn(transform.position, fondo) != null;
            if (rb.detectCollisions == dentro) rb.detectCollisions = !dentro;
            if (RackMontaje.BuscarPorPose(new Pose(transform.position, transform.rotation), distanciaIman, this,
                                          out var r, out int u, out _, out bool valida, out _))
            {
                r.MostrarGuia(u, alturaU, valida);
                conGuia = r;
            }
            else if (conGuia != null) { conGuia.OcultarGuia(); conGuia = null; }
        }
        llevar = null;
    }

    // Sin montar no se queda incrustado: se saca por delante de la cara del rack.
    void SacarDelRack()
    {
        var r = RackMontaje.HuecoEn(transform.position, fondo);
        if (r == null) return;
        Vector3 local = r.transform.InverseTransformPoint(transform.position);
        local.z = fondo + 0.03f;
        Vector3 p = r.transform.TransformPoint(local);
        transform.SetPositionAndRotation(p, r.transform.rotation);
        rb.position = p;
        rb.rotation = r.transform.rotation;
    }

    void Soltarlo()
    {
        if (llevar != null) { StopCoroutine(llevar); llevar = null; }
        grab.interactionManager.CancelInteractableSelection((IXRSelectInteractable)grab);
    }

    void Fijar(Pose pose)
    {
        rb.detectCollisions = true;
        if (!rb.isKinematic) { rb.linearVelocity = Vector3.zero; rb.angularVelocity = Vector3.zero; }
        rb.isKinematic = true;
        rb.useGravity = true;
        transform.SetPositionAndRotation(pose.position, pose.rotation);
        rb.position = pose.position;
        rb.rotation = pose.rotation;
        IgnorarSillas(false);
    }

    void Clic(Vector3 punto)
    {
        if (conectores == null) conectores = FindObjectsByType<CableConnector>(FindObjectsInactive.Exclude);
        foreach (var c in conectores)
            if (c != null && c.connectClip != null) { AudioSource.PlayClipAtPoint(c.connectClip, punto, 0.8f); return; }
    }

    // ------------------------------------------------------------------ colisiones que se apagan
    // No empuja al jugador ni arrastra cables.
    void Ignorar()
    {
        if (caja == null || !caja.enabled) return;
        conectores = FindObjectsByType<CableConnector>(FindObjectsInactive.Exclude);   // los del almacen se crean en Play
        foreach (var cc in FindObjectsByType<ConectorCorriente>(FindObjectsInactive.Exclude))
            foreach (var c in cc.GetComponentsInChildren<Collider>())
                if (!c.isTrigger && c.enabled) Physics.IgnoreCollision(caja, c, true);
        foreach (var cn in conectores)
        {
            if (cn == null) continue;
            foreach (var c in cn.GetComponentsInChildren<Collider>())
                if (!c.isTrigger && c.enabled) Physics.IgnoreCollision(caja, c, true);
        }
        foreach (var cc in FindObjectsByType<CharacterController>(FindObjectsInactive.Exclude))
            if (cc.enabled) Physics.IgnoreCollision(caja, cc, true);
    }

    // Sillas y equipos no se lanzan entre si: mientras se lleva y hasta que se asienta, no chocan.
    void IgnorarSillas(bool ignorar)
    {
        if (caja == null || !caja.enabled) return;
        if (ignorar)
        {
            sillas.Clear();
            var lista = SillaMovil.Todas;
            for (int i = 0; i < lista.Count; i++)
                foreach (var c in lista[i].GetComponents<Collider>())
                    if (c.enabled && !c.isTrigger) sillas.Add(c);
        }
        foreach (var c in sillas)
            if (c != null && c.enabled) Physics.IgnoreCollision(caja, c, ignorar);
        if (!ignorar) sillas.Clear();
    }

    void OnCollisionEnter(Collision golpe)
    {
        if (golpe.collider is CharacterController) { Physics.IgnoreCollision(caja, golpe.collider, true); return; }
        if (!EnMano && !Montado) Vigilar();
    }

    // ------------------------------------------------------------------ vuelta al estante
    void Vigilar()
    {
        if (vigilar == null && isActiveAndEnabled) vigilar = StartCoroutine(HastaDormir());
    }

    IEnumerator HastaDormir()
    {
        float fin = Time.time + 6f;
        do
        {
            yield return pausa;
            if (rb.position.y < -0.15f) break;                   // atraveso el piso
        }
        while (!rb.IsSleeping() && Time.time < fin);
        vigilar = null;
        if (EnMano || Montado) yield break;
        if (Imposible()) DevolverAlEstante();
        else IgnorarSillas(false);
    }

    bool Imposible()
    {
        Vector3 p = transform.TransformPoint(caja != null ? caja.center : Vector3.zero);
        if (RackLogica.Inalcanzable(p.x, p.y, p.z)) return true;
        if (caja == null) return false;
        int n = Physics.OverlapBoxNonAlloc(p, caja.size * 0.5f, cercanos, transform.rotation, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++)
        {
            var o = cercanos[i];
            if (o == caja || o.attachedRigidbody != null || o is CharacterController) continue;
            if (o is MeshCollider mc && !mc.convex) continue;    // contra mallas no convexas no se puede medir
            if (Physics.ComputePenetration(caja, caja.transform.position, caja.transform.rotation,
                                           o, o.transform.position, o.transform.rotation, out _, out float d) && d > 0.04f)
                return true;
        }
        return false;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void Reiniciar() { todos.Clear(); conectores = null; AlMontar = null; AlDesmontar = null; }
}
