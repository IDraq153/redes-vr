// =============================================================================
// PuertaCorredera.cs  -  REDES-VR
// Hoja corredera del cerramiento del pasillo frio: se abre / cierra al seleccionarla (grip o
// gatillo con rayo en VR, clic en el simulador). Mismo patron que RackDoor, pero desliza.
// Sin Update(): un Awaitable solo mientras se mueve.
// INSPECTOR (lo pone PuertasBuilder): Puerta_Hoja con BoxCollider + XRSimpleInteractable +
// PuertaCorredera. NO marcar Static.
// =============================================================================
using System;
using System.Threading;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

[RequireComponent(typeof(XRSimpleInteractable))]
public class PuertaCorredera : MonoBehaviour
{
    [Tooltip("Posicion local cerrada.")] public Vector3 cerrada;
    [Tooltip("Posicion local abierta.")] public Vector3 abierta;
    [Tooltip("Velocidad en m/s.")] public float velocidad = 0.9f;
    public bool empiezaAbierta = true;

    public bool Abierta { get; private set; }
    public bool Moviendose { get; private set; }

    XRSimpleInteractable inter;
    CancellationTokenSource cts;

    void Awake()
    {
        inter = GetComponent<XRSimpleInteractable>();
        Abierta = empiezaAbierta;
        transform.localPosition = Abierta ? abierta : cerrada;
    }

    void OnEnable() => inter.selectEntered.AddListener(OnSelect);

    void OnDisable()
    {
        inter.selectEntered.RemoveListener(OnSelect);
        Parar();
    }

    void OnSelect(SelectEnterEventArgs a) => Alternar();

    public void Alternar()
    {
        Abierta = !Abierta;
        Parar();
        cts = CancellationTokenSource.CreateLinkedTokenSource(destroyCancellationToken);
        _ = Mover(Abierta ? abierta : cerrada, cts.Token);
    }

    void Parar()
    {
        cts?.Cancel();
        cts?.Dispose();
        cts = null;
        Moviendose = false;
    }

    async Awaitable Mover(Vector3 destino, CancellationToken ct)
    {
        Moviendose = true;
        try
        {
            while ((transform.localPosition - destino).sqrMagnitude > 1e-6f)
            {
                transform.localPosition = Vector3.MoveTowards(transform.localPosition, destino, velocidad * Time.deltaTime);
                await Awaitable.NextFrameAsync(ct);
            }
            transform.localPosition = destino;
            Moviendose = false;
        }
        catch (OperationCanceledException) { }
    }
}
