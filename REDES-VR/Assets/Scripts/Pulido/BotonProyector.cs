// =============================================================================
// BotonProyector.cs  -  REDES-VR: boton ENCENDER/APAGAR PROYECTOR de la pared (mano, rayo o clic en modo PC).
// Luz: verde encendido, ambar encendiendo, gris apagado, rojo error. Sigue a ProyectorAula.Cambio,
// igual que el panel del atril (quedan sincronizados).
// INSPECTOR (lo pone REDES-VR > Pulido > Boton del proyector > 1. Montar): BoxCollider + XRSimpleInteractable
// en el mismo objeto; proyector, accion (TextMeshPro), tapa, luz y los 4 materiales. Layer Default.
// =============================================================================
using System;
using System.Threading;
using TMPro;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

[RequireComponent(typeof(XRSimpleInteractable))]
public class BotonProyector : MonoBehaviour
{
    public ProyectorAula proyector;
    public TextMeshPro accion;
    public Transform tapa;
    public Renderer luz;
    public Material verde, ambar, gris, rojo;

    XRSimpleInteractable _inter;
    CancellationTokenSource _cts;
    Vector3 _tapaCasa;

    void Awake()
    {
        _inter = GetComponent<XRSimpleInteractable>();
        if (proyector == null) proyector = FindAnyObjectByType<ProyectorAula>();
        if (tapa != null) _tapaCasa = tapa.localPosition;
    }

    void OnEnable()
    {
        _inter.selectEntered.AddListener(Pulsar);
        if (proyector != null) proyector.Cambio += Refrescar;
        Refrescar();
    }

    void Start() => Refrescar();

    void OnDisable()
    {
        _inter.selectEntered.RemoveListener(Pulsar);
        if (proyector != null) proyector.Cambio -= Refrescar;
        _cts?.Cancel(); _cts?.Dispose(); _cts = null;
    }

    void Pulsar(SelectEnterEventArgs a)
    {
        _cts?.Cancel(); _cts?.Dispose();
        _cts = CancellationTokenSource.CreateLinkedTokenSource(destroyCancellationToken);
        _ = Hundir(_cts.Token);
        if (proyector != null) proyector.AlternarEncendido();     // el antirrebote esta en ProyectorLogica
    }

    void Refrescar()
    {
        if (proyector == null) return;
        Material m = gris;
        string t = "ENCENDER";
        switch (proyector.EstadoActual)
        {
            case ProyectorAula.Estado.Encendiendo: m = ambar; t = "ENCENDIENDO..."; break;
            case ProyectorAula.Estado.Activo:
            case ProyectorAula.Estado.Pausado: m = verde; t = "APAGAR"; break;
            case ProyectorAula.Estado.Error: m = rojo; t = "ERROR: PULSA PARA REINTENTAR"; break;
        }
        if (luz != null && m != null) luz.sharedMaterial = m;
        if (accion != null) accion.text = t;
    }

    async Awaitable Hundir(CancellationToken ct)
    {
        if (tapa == null) return;
        try
        {
            tapa.localPosition = _tapaCasa - new Vector3(0f, 0f, 0.008f);
            await Awaitable.WaitForSecondsAsync(0.15f, ct);
            tapa.localPosition = _tapaCasa;
        }
        catch (OperationCanceledException) { if (tapa != null) tapa.localPosition = _tapaCasa; }
    }
}
