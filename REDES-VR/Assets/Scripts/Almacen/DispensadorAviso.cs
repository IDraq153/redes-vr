// =============================================================================
// DispensadorAviso.cs  -  REDES-VR (hito 3): zumbido al acercar a una toma de corriente algo que
// no va ahi (cable de red o el extremo equivocado). DispensadorCentral lo anade en Play a cada
// TomaCorriente (usa su SphereCollider trigger). La toma ya los rechaza sola: esto solo avisa.
// =============================================================================
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

public sealed class DispensadorAviso : MonoBehaviour
{
    void OnTriggerEnter(Collider otro)
    {
        var rb = otro.attachedRigidbody;
        if (rb == null || !rb.TryGetComponent<XRGrabInteractable>(out var g) || !g.isSelected) return;
        if (!TryGetComponent<TomaCorriente>(out var toma) || toma.Ocupada) return;
        if (rb.TryGetComponent<CableConnector>(out var red)) red.PlayReject();
        else if (rb.TryGetComponent<ConectorCorriente>(out var c) && c.EsLadoPdu != toma.EsPdu) c.PlayReject();
    }
}
