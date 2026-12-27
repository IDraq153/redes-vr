// =============================================================================
// BotonReinicio.cs  -  REDES-VR: boton rojo "REINICIAR TODO" de la pared (mano, rayo o clic en modo PC).
// INSPECTOR (lo pone REDES-VR > Reinicio > 1. Montar botones): BoxCollider + XRSimpleInteractable
// en el mismo objeto; 'estado' (TextMeshPro bajo el boton) y 'tapa' (la tapa roja). Layer Default.
// =============================================================================
using System;
using System.Threading;
using TMPro;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

[RequireComponent(typeof(XRSimpleInteractable))]
public class BotonReinicio : MonoBehaviour
{
    public TextMeshPro estado;
    public Transform tapa;

    XRSimpleInteractable inter;
    CancellationTokenSource cts;
    Vector3 tapaCasa;

    void Awake()
    {
        inter = GetComponent<XRSimpleInteractable>();
        if (tapa != null) tapaCasa = tapa.localPosition;
    }

    void OnEnable()
    {
        inter.selectEntered.AddListener(Pulsar);
        ReinicioTotal.Cambio += Escribir;
        Escribir();
    }

    void OnDisable()
    {
        inter.selectEntered.RemoveListener(Pulsar);
        ReinicioTotal.Cambio -= Escribir;
        cts?.Cancel(); cts?.Dispose(); cts = null;
    }

    void Escribir() { if (estado != null) estado.text = ReinicioTotal.Mensaje; }

    void Pulsar(SelectEnterEventArgs a)
    {
        cts?.Cancel(); cts?.Dispose();
        cts = CancellationTokenSource.CreateLinkedTokenSource(destroyCancellationToken);
        _ = Hundir(cts.Token);
        ReinicioTotal.Pulsar();      // el filtro de dobles pulsaciones esta en ReinicioLogica
    }

    async Awaitable Hundir(CancellationToken ct)
    {
        if (tapa == null) return;
        try
        {
            tapa.localPosition = tapaCasa - new Vector3(0f, 0f, 0.008f);
            await Awaitable.WaitForSecondsAsync(0.15f, ct);
            tapa.localPosition = tapaCasa;
        }
        catch (OperationCanceledException) { if (tapa != null) tapa.localPosition = tapaCasa; }
    }
}
