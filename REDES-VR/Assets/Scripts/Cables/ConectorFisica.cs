// =============================================================================
// ConectorFisica.cs  -  REDES-VR (M1)
// Fisica mas creible del conector, sin tocar CableConnector ni los sockets:
//  - masa 12 g, centro de masa hacia la bota, inercia con suelo minimo (estable en PhysX)
//  - collider de caja mas cercano a la forma (flota como mucho 1,4 mm sobre la mesa)
//  - rozamiento alto y sin rebote; despenetracion lenta (no sale disparado)
//  - al soltarlo de la mano se limita la velocidad lineal y angular
//  - enchufado: ignora el choque con el equipo estatico que lo rodea (sin temblores)
// Sin Update(). La tension del cable NO se calcula aqui (la hace CableTubular).
// Inspector: se anade solo en Play y desde el menu M1; requiere Rigidbody + XRGrabInteractable.
// =============================================================================
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

[DisallowMultipleComponent]
[RequireComponent(typeof(Rigidbody), typeof(XRGrabInteractable))]
public class ConectorFisica : MonoBehaviour
{
    public float masa = 0.012f;
    public float velocidadMax = 2.0f;       // m/s al soltar
    public float giroMax = 8f;              // rad/s al soltar
    public float rozamiento = 0.8f;

    static PhysicsMaterial material;
    static readonly Collider[] buffer = new Collider[24];

    Rigidbody rb;
    XRGrabInteractable grab;
    BoxCollider caja;
    readonly List<Collider> ignorados = new List<Collider>();

    void Awake()
    {
        rb = GetComponent<Rigidbody>();
        grab = GetComponent<XRGrabInteractable>();
        caja = GetComponent<BoxCollider>();
    }

    void OnEnable()
    {
        grab.selectEntered.AddListener(AlSeleccionar);
        grab.selectExited.AddListener(AlSoltar);
    }

    void OnDisable()
    {
        grab.selectEntered.RemoveListener(AlSeleccionar);
        grab.selectExited.RemoveListener(AlSoltar);
        Restaurar();
    }

    // Start: despues del Awake de CableConnector (que fija damping).
    void Start()
    {
        Transform at = transform.Find("AttachPoint");              // conectores de cubos
        Vector3 punta = at != null ? at.localPosition : Vector3.zero;

        // Caja intermedia entre la forma (12,5 x 9,2) y la anterior (18 x 16), con el mismo largo que la
        // anterior (del Attach 48 mm hacia atras): no cambia la distancia de enganche del socket y el
        // agarre queda parecido. La punta de cristal que va por delante del Attach no lleva collider.
        if (caja != null)
        {
            caja.center = punta + new Vector3(0f, 0f, -0.024f);
            caja.size = new Vector3(0.014f, 0.012f, 0.048f);      // 14 mm: el paso entre puertos es de 15 mm
        }

        if (material == null)
            material = new PhysicsMaterial("M1_Conector")
            {
                staticFriction = rozamiento, dynamicFriction = rozamiento * 0.85f, bounciness = 0f,
                frictionCombine = PhysicsMaterialCombine.Maximum, bounceCombine = PhysicsMaterialCombine.Minimum
            };
        foreach (var c in GetComponentsInChildren<Collider>(true))
            if (!c.isTrigger) c.sharedMaterial = material;

        rb.mass = masa;
        rb.centerOfMass = punta + new Vector3(0f, 0f, -0.022f);
        rb.inertiaTensor = new Vector3(3e-6f, 3e-6f, 1.2e-6f);
        rb.inertiaTensorRotation = Quaternion.identity;
        rb.linearDamping = 0.6f;
        rb.angularDamping = 6f;
        rb.maxDepenetrationVelocity = 0.4f;
        rb.maxAngularVelocity = 20f;
        rb.solverIterations = 12;
        rb.solverVelocityIterations = 4;

        if (grab.isSelected && EnSocket()) IgnorarAlrededor();
    }

    bool EnSocket()
    {
        foreach (var i in grab.interactorsSelecting) if (i is XRSocketInteractor) return true;
        return false;
    }

    void AlSeleccionar(SelectEnterEventArgs a)
    {
        if (a.interactorObject is XRSocketInteractor) _ = TrasFisica(true);
    }

    void AlSoltar(SelectExitEventArgs a)
    {
        if (a.interactorObject is XRSocketInteractor) Restaurar();
        else _ = TrasFisica(false);
    }

    async Awaitable TrasFisica(bool enchufado)
    {
        try
        {
            await Awaitable.FixedUpdateAsync(destroyCancellationToken);
            await Awaitable.FixedUpdateAsync(destroyCancellationToken);
        }
        catch (System.OperationCanceledException) { return; }

        if (enchufado) { if (EnSocket()) IgnorarAlrededor(); return; }
        if (rb == null || rb.isKinematic || grab.isSelected) return;
        rb.linearVelocity = Vector3.ClampMagnitude(rb.linearVelocity, velocidadMax);
        rb.angularVelocity = Vector3.ClampMagnitude(rb.angularVelocity, giroMax);
    }

    void IgnorarAlrededor()
    {
        Restaurar();
        if (caja == null) return;
        Vector3 centro = transform.TransformPoint(caja.center);
        int n = Physics.OverlapBoxNonAlloc(centro, caja.size * 0.5f + Vector3.one * 0.012f, buffer, transform.rotation,
                                           ~0, QueryTriggerInteraction.Ignore);
        var mios = GetComponentsInChildren<Collider>();
        for (int i = 0; i < n; i++)
        {
            var otro = buffer[i];
            if (otro.attachedRigidbody != null || otro is CharacterController) continue;
            foreach (var m in mios) if (!m.isTrigger) Physics.IgnoreCollision(m, otro, true);
            ignorados.Add(otro);
        }
    }

    void Restaurar()
    {
        if (ignorados.Count == 0) return;
        foreach (var m in GetComponentsInChildren<Collider>())
            foreach (var otro in ignorados)
                if (otro != null && !m.isTrigger && m.enabled && otro.enabled) Physics.IgnoreCollision(m, otro, false);
        ignorados.Clear();
    }
}
