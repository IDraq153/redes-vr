// =============================================================================
// ModoPCInteractor.cs  -  REDES-VR (modo de escritorio)
// Interactor XRI propio: hace SelectEnter / SelectExit de verdad con XRInteractionManager, asi que
// PortSocket, CableConnector, LabBridge, los filtros de consola y los botones reaccionan como con el visor.
// Nunca selecciona solo por apuntar: unicamente cuando el controlador lo pide (Tomar).
// Hay dos: la "mano" (objetos agarrables) y el "puntero" (puertas, botones, pantallas).
// =============================================================================
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

public class ModoPCInteractor : XRBaseInteractor, IXRRayProvider
{
    IXRInteractable apuntado;
    IXRSelectInteractable pedido;
    XRBaseInteractable.MovementType? tipoMovimiento;
    Transform finRayo;
    Vector3 puntoRayo;

    public override bool isSelectActive => pedido != null;
    public override XRBaseInteractable.MovementType? selectedInteractableMovementTypeOverride => tipoMovimiento;

    /// <summary>Lo que se esta seleccionando ahora (null = nada).</summary>
    public IXRSelectInteractable Tomado => hasSelection ? interactablesSelected[0] : null;

    /// <summary>Crea el hijo de agarre. Llamar justo despues de AddComponent.</summary>
    public void Iniciar(XRInteractionManager gestor)
    {
        var a = new GameObject("Agarre").transform;
        a.SetParent(transform, false);
        attachTransform = a;
        finRayo = new GameObject("FinRayo").transform;
        finRayo.SetParent(transform, false);
        interactionManager = gestor;
    }

    public void Apuntar(IXRInteractable objetivo, Vector3 punto)
    {
        apuntado = objetivo;
        puntoRayo = punto;
        if (finRayo != null) finRayo.position = punto;
    }

    public bool Tomar(IXRSelectInteractable objeto, XRBaseInteractable.MovementType? tipo = null)
    {
        if (objeto == null || interactionManager == null) return false;
        pedido = objeto;
        tipoMovimiento = tipo;
        interactionManager.SelectEnter((IXRSelectInteractor)this, objeto);
        bool ok = IsSelecting(objeto);
        if (!ok) pedido = null;
        return ok;
    }

    public void Soltar()
    {
        var t = Tomado;
        pedido = null;
        if (t != null && interactionManager != null) interactionManager.SelectExit((IXRSelectInteractor)this, t);
    }

    public override bool CanHover(IXRHoverInteractable i) => ReferenceEquals(i, apuntado) || ReferenceEquals(i, pedido);
    public override bool CanSelect(IXRSelectInteractable i) => ReferenceEquals(i, pedido);

    public override void GetValidTargets(List<IXRInteractable> targets)
    {
        targets.Clear();
        if (hasSelection) targets.Add(interactablesSelected[0]);
        if (apuntado is Object o && o != null && !targets.Contains(apuntado)) targets.Add(apuntado);
    }

    // Si otro lo suelta (un puerto lo toma, el cable tira demasiado), no se vuelve a agarrar solo.
    protected override void OnSelectExited(SelectExitEventArgs args)
    {
        base.OnSelectExited(args);
        if (ReferenceEquals(args.interactableObject, pedido)) pedido = null;
    }

    // ---- IXRRayProvider (lo usa la pantalla del proyector para saber donde apuntas)
    public Transform GetOrCreateRayOrigin() => transform;
    public Transform GetOrCreateAttachTransform() => attachTransform;
    public void SetRayOrigin(Transform nuevo) { }
    public void SetAttachTransform(Transform nuevo) => attachTransform = nuevo;
    public Vector3 rayEndPoint => puntoRayo;
    public Transform rayEndTransform => finRayo;
}
