// =============================================================================
// BotonDevolver.cs  -  REDES-VR: boton "Devolver todo al almacen" (mano, rayo o clic en modo PC).
// Se confirma con una segunda pulsacion en 4 s. INSPECTOR (lo pone el menu): BoxCollider +
// XRSimpleInteractable; 'texto' y 'tapa'.
// =============================================================================
using System;
using System.Threading;
using TMPro;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

[RequireComponent(typeof(XRSimpleInteractable))]
public class BotonDevolver : MonoBehaviour
{
    public const string Normal = "Devolver todo\nal almacén";
    public const string Confirmar = "Pulsa otra vez\npara confirmar";
    public TextMeshPro texto;
    public Transform tapa;

    XRSimpleInteractable inter;
    CancellationTokenSource cts;
    float ultima = -10f, armadoHasta = -10f;
    Vector3 tapaCasa;

    void Awake()
    {
        inter = GetComponent<XRSimpleInteractable>();
        if (tapa != null) tapaCasa = tapa.localPosition;
    }

    void OnEnable() => inter.selectEntered.AddListener(Pulsar);
    void OnDisable()
    {
        inter.selectEntered.RemoveListener(Pulsar);
        cts?.Cancel(); cts?.Dispose(); cts = null;
    }

    void Pulsar(SelectEnterEventArgs a)
    {
        if (Time.time - ultima < 0.4f) return;          // dos manos a la vez no confirman
        ultima = Time.time;
        cts?.Cancel(); cts?.Dispose();
        cts = CancellationTokenSource.CreateLinkedTokenSource(destroyCancellationToken);
        if (Time.time < armadoHasta)
        {
            armadoHasta = -10f;
            DispensadorCentral.DevolverTodos();     // antes los cables: asi los equipos quedan libres
            RetornoCables.DevolverSueltos();         // los de siempre que esten tirados, a su sitio
            AlmacenPersistencia.DevolverTodo();
            _ = Mostrar("Devuelto", 1.5f, cts.Token);
        }
        else
        {
            armadoHasta = Time.time + 4f;
            _ = Mostrar(Confirmar, 4f, cts.Token);
        }
    }

    async Awaitable Mostrar(string mensaje, float segundos, CancellationToken ct)
    {
        try
        {
            if (texto != null) texto.text = mensaje;
            if (tapa != null) tapa.localPosition = tapaCasa - new Vector3(0f, 0f, 0.008f);
            await Awaitable.WaitForSecondsAsync(0.15f, ct);
            if (tapa != null) tapa.localPosition = tapaCasa;
            await Awaitable.WaitForSecondsAsync(segundos, ct);
            if (texto != null) texto.text = Normal;
        }
        catch (OperationCanceledException) { if (tapa != null) tapa.localPosition = tapaCasa; }
    }
}
