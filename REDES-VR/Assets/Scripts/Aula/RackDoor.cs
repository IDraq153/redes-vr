// =============================================================================
// RackDoor.cs  -  REDES-VR (hito 5.3)
// Puerta del Gabinete_Rack del aula: se abre / cierra al seleccionarla
// (grip en VR, clic izquierdo en el simulador). Gira sobre su pivote (bisagra).
// Sin Update(): una corrutina corta solo mientras se mueve.
//
// INSPECTOR (lo pone el builder "Montar aula"):
//   Gabinete_Rack_Puerta: BoxCollider + XRSimpleInteractable + RackDoor.
//   NO marcar Batching Static (se mueve).
// =============================================================================
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

[RequireComponent(typeof(XRSimpleInteractable))]
public class RackDoor : MonoBehaviour
{
    [Tooltip("Ángulo de apertura en grados sobre el eje Y local (el signo decide hacia dónde abre).")]
    public float openAngle = -100f;
    [Tooltip("Velocidad de giro en grados por segundo.")]
    public float speed = 200f;
    public bool startOpen = false;

    XRSimpleInteractable interactable;
    Quaternion closedRot;
    bool isOpen;
    Coroutine anim;
    static readonly List<RackDoor> Todas = new List<RackDoor>(2);
    Bounds cerrada;          // volumen de la hoja cerrada (mundo), medido antes de girarla
    bool hayCaja;
    float ultimoBloqueo = -10f;
    string culpable = "";

    /// <summary>El ultimo intento de cerrar fallo porque habia un cable o conector en medio.</summary>
    public bool Bloqueada { get; private set; }

    /// <summary>Hay una puerta totalmente cerrada delante de x = p.x.</summary>
    public static bool CerradaEn(Vector3 p)
    {
        for (int i = 0; i < Todas.Count; i++)
        {
            var d = Todas[i];
            if (!d.isOpen && d.anim == null && d.hayCaja && Mathf.Abs(p.x - d.cerrada.center.x) <= d.cerrada.size.x * 0.5f) return true;
        }
        return false;
    }

    void Awake()
    {
        interactable = GetComponent<XRSimpleInteractable>();
        closedRot = transform.localRotation;
        isOpen = startOpen;
        var caja = GetComponent<BoxCollider>();
        hayCaja = caja != null;
        if (hayCaja) cerrada = caja.bounds;
        transform.localRotation = Target();
    }

    void OnEnable() { interactable.selectEntered.AddListener(OnSelect); if (!Todas.Contains(this)) Todas.Add(this); }
    void OnDisable() { interactable.selectEntered.RemoveListener(OnSelect); Todas.Remove(this); anim = null; }

    void OnSelect(SelectEnterEventArgs args)
    {
        Toggle();
        if (Bloqueada && args.interactorObject is XRBaseInputInteractor mano) mano.SendHapticImpulse(0.7f, 0.25f);
    }

    public void Toggle()
    {
        // un cable en medio la detiene una vez; un segundo intento en menos de 4 s la cierra igual
        bool insiste = Time.time - ultimoBloqueo < 4f;
        Bloqueada = isOpen && !insiste && Obstruida();
        if (Bloqueada) ultimoBloqueo = Time.time;
        else ultimoBloqueo = -10f;
        Debug.Log($"[RackDoor] {(Bloqueada ? "no cierra: la cruza " + culpable : isOpen ? "cerrando" : "abriendo")}");
        if (Bloqueada)
        {
            // no se cierra: rebote corto como aviso y se puede reintentar
            if (anim != null) StopCoroutine(anim);
            anim = StartCoroutine(Rebote());
            return;
        }
        isOpen = !isOpen;
        if (anim != null) StopCoroutine(anim);
        anim = StartCoroutine(Animate());
    }

    // Solo al intentar cerrar (sin Update).
    bool Obstruida()
    {
        if (!hayCaja) return false;
        foreach (var c in CableTubular.Todos) if (c != null && c.SinOrdenar) Debug.Log("[RackDoor] sin ordenar: " + c.Diagnostico());
        for (int i = 0; i < CableTubular.Todos.Count; i++)
            if (CableTubular.Todos[i].Cruza(cerrada)) { culpable = CableTubular.Todos[i].name + " (caja " + cerrada + ")"; return true; }
        return false;
    }

    IEnumerator Rebote()
    {
        Quaternion abierta = Target(), amago = closedRot * Quaternion.Euler(0f, openAngle * 0.85f, 0f);
        while (Quaternion.Angle(transform.localRotation, amago) > 0.1f)
        {
            transform.localRotation = Quaternion.RotateTowards(transform.localRotation, amago, speed * Time.deltaTime);
            yield return null;
        }
        while (Quaternion.Angle(transform.localRotation, abierta) > 0.1f)
        {
            transform.localRotation = Quaternion.RotateTowards(transform.localRotation, abierta, speed * Time.deltaTime);
            yield return null;
        }
        transform.localRotation = abierta;
        anim = null;
    }

    Quaternion Target() => closedRot * Quaternion.Euler(0f, isOpen ? openAngle : 0f, 0f);

    IEnumerator Animate()
    {
        Quaternion target = Target();
        while (Quaternion.Angle(transform.localRotation, target) > 0.1f)
        {
            transform.localRotation = Quaternion.RotateTowards(transform.localRotation, target, speed * Time.deltaTime);
            yield return null;
        }
        transform.localRotation = target;
        anim = null;
    }
}
