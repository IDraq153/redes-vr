// =============================================================================
// DispensadorCable.cs  -  REDES-VR (hito 3): un gancho del tablero. Se ve un cable enrollado;
// al usarlo se crea un cable nuevo con sus dos extremos agarrables.
//  - Mano / rayo (XRI): el extremo A pasa a la mano que agarro el rollo.
//  - Otro interactor: el cable queda delante del gancho, para cogerlo.
//  - Modo PC: llamar a Sacar() y agarrar lo que devuelve.
// INSPECTOR (lo pone el menu Almacen): BoxCollider + XRSimpleInteractable + este componente.
// =============================================================================
using System;
using TMPro;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

[RequireComponent(typeof(XRSimpleInteractable))]
public sealed class DispensadorCable : MonoBehaviour
{
    public TipoDispensado tipo;
    public DispensadorCentral central;
    public TextMeshPro rotulo;
    public Renderer rollo;

    XRSimpleInteractable inter;
    float ultima = -10f;

    void Awake() => inter = GetComponent<XRSimpleInteractable>();
    void OnEnable() => inter.selectEntered.AddListener(Usar);
    void OnDisable() => inter.selectEntered.RemoveListener(Usar);

    public void Pintar(int quedan)
    {
        if (rotulo != null) rotulo.text = DispensadorLogica.Rotulo(quedan);
        if (rollo != null) rollo.enabled = quedan > 0;
    }

    /// <summary>Crea un cable completo delante del gancho y devuelve su extremo A (null si no quedan).</summary>
    public XRGrabInteractable Sacar()
    {
        if (central == null || Time.unscaledTime - ultima < 0.5f) return null;      // dos manos a la vez: uno solo
        ultima = Time.unscaledTime;
        return central.Crear(tipo, transform.position);
    }

    void Usar(SelectEnterEventArgs a)
    {
        var g = Sacar();
        if (g != null && a.interactorObject is XRBaseInputInteractor mano) _ = Pasar(mano, g);
    }

    // Un frame despues (no dentro del evento de XRI): se suelta el rollo y la mano toma el conector.
    async Awaitable Pasar(XRBaseInputInteractor mano, XRGrabInteractable g)
    {
        try
        {
            await Awaitable.NextFrameAsync(destroyCancellationToken);
            var gestor = inter.interactionManager;
            if (g == null || gestor == null || mano == null || !mano.isSelectActive || g.isSelected) return;
            if (mano.IsSelecting(inter)) gestor.SelectExit((IXRSelectInteractor)mano, (IXRSelectInteractable)inter);
            if (mano.hasSelection) return;
            var punto = mano.GetAttachTransform(g);
            if (punto != null) DispensadorCentral.Colocar(g.transform, punto.position, g.transform.rotation);
            gestor.SelectEnter((IXRSelectInteractor)mano, (IXRSelectInteractable)g);
        }
        catch (OperationCanceledException) { }
    }
}
