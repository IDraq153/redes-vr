// =============================================================================
// ConectorCorriente.cs  -  REDES-VR (hito 3): cada extremo de un cable de corriente.
// EsLadoPdu = macho C14 (va a la PDU); si no, hembra C13 (va al equipo). No es un CableConnector:
// PortSocket y LabBridge no lo ven, y SmartSocketInteractor lo rechaza en los puertos.
// INSPECTOR (lo pone el menu Almacen): Rigidbody + BoxCollider + XRGrabInteractable + este
// componente + hijos AttachPoint (+Z hacia dentro) y CableAnchor (-Z, salida del cable).
// Sin Update().
// =============================================================================
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

[RequireComponent(typeof(XRGrabInteractable))]
public sealed class ConectorCorriente : MonoBehaviour
{
    public bool EsLadoPdu;
    public ConectorCorriente OtroExtremo;
    public string cableId = "";

    public TomaCorriente TomaActual => TomaCorriente.De(this);

    XRGrabInteractable grab;
    AudioSource audioSrc;
    float proximoAviso;
    BoxCollider caja;
    static readonly Collider[] cerca = new Collider[24];
    readonly List<Collider> ignorados = new List<Collider>();

    void Awake()
    {
        grab = GetComponent<XRGrabInteractable>();
        caja = GetComponent<BoxCollider>();
        audioSrc = gameObject.AddComponent<AudioSource>();
        audioSrc.playOnAwake = false;
        audioSrc.spatialBlend = 1f;
        audioSrc.minDistance = 0.2f;
        audioSrc.maxDistance = 6f;
        audioSrc.rolloffMode = AudioRolloffMode.Linear;
    }

    void OnEnable() { grab.selectEntered.AddListener(Entra); grab.selectExited.AddListener(Sale); }
    void OnDisable() { grab.selectEntered.RemoveListener(Entra); grab.selectExited.RemoveListener(Sale); Restaurar(); }

    void Entra(SelectEnterEventArgs a)
    {
        if (!(a.interactorObject is XRSocketInteractor)) return;
        audioSrc.PlayOneShot(CableConnector.ClipEncajar);
        Ignorar();
    }

    void Sale(SelectExitEventArgs a)
    {
        if (!(a.interactorObject is XRSocketInteractor)) return;
        if (!a.isCanceled) audioSrc.PlayOneShot(CableConnector.ClipSacar);
        Restaurar();
    }

    // Enchufado no choca con el equipo o la PDU que lo rodea (si no, tiembla).
    void Ignorar()
    {
        Restaurar();
        if (caja == null) return;
        int n = Physics.OverlapBoxNonAlloc(transform.TransformPoint(caja.center), caja.size * 0.5f + Vector3.one * 0.012f,
                                           cerca, transform.rotation, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++)
        {
            var otro = cerca[i];
            var rb = otro.attachedRigidbody;
            if (otro == caja || otro is CharacterController || (rb != null && !rb.isKinematic)) continue;
            Physics.IgnoreCollision(caja, otro, true);
            ignorados.Add(otro);
        }
    }

    void Restaurar()
    {
        foreach (var otro in ignorados)
            if (otro != null && otro.enabled && caja != null && caja.enabled) Physics.IgnoreCollision(caja, otro, false);
        ignorados.Clear();
    }

    /// <summary>Zumbido + vibracion: no va ahi. Como mucho una vez cada 1,2 s.</summary>
    public bool PlayReject()
    {
        if (Time.time < proximoAviso) return false;
        proximoAviso = Time.time + 1.2f;
        if (audioSrc != null) audioSrc.PlayOneShot(CableConnector.ClipRechazo);
        foreach (var i in grab.interactorsSelecting)
            if (i is XRBaseInputInteractor mano) mano.SendHapticImpulse(0.8f, 0.18f);
        return true;
    }

    public override string ToString() => cableId + (EsLadoPdu ? ".PDU" : ".Equipo");
}
