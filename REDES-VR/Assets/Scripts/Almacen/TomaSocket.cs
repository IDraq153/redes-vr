// =============================================================================
// TomaSocket.cs  -  REDES-VR (hito 3): XRSocketInteractor de una TomaCorriente. Solo engancha
// conectores de corriente de su lado, y solo la toma mas cercana (en la PDU estan a 4 cm).
// =============================================================================
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

public sealed class TomaSocket : XRSocketInteractor
{
    TomaCorriente toma;

    public override bool CanHover(IXRHoverInteractable i) => base.CanHover(i) && !ColisionConectores.SinEnchufe(i.transform) && Vale(i);
    public override bool CanSelect(IXRSelectInteractable i) => base.CanSelect(i) && !ColisionConectores.SinEnchufe(i.transform) && Vale(i);

    bool Vale(IXRInteractable i)
    {
        if (toma == null) toma = GetComponent<TomaCorriente>();
        if (toma == null || i == null || !i.transform.TryGetComponent<ConectorCorriente>(out var c) || c.EsLadoPdu != toma.EsPdu) return false;
        var punta = i.GetAttachTransform(this);
        if (punta == null) return true;
        Vector3 p = punta.position;
        float mia = (p - Ancla(this)).sqrMagnitude;
        var todas = TomaCorriente.Todas;
        for (int k = 0; k < todas.Count; k++)
        {
            var o = todas[k];
            if (o != toma && o.EsPdu == toma.EsPdu && (p - Ancla(o.Socket)).sqrMagnitude < mia - 1e-9f) return false;
        }
        return true;
    }

    static Vector3 Ancla(XRSocketInteractor s) => s.attachTransform != null ? s.attachTransform.position : s.transform.position;
}
