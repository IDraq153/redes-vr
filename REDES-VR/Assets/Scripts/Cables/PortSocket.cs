// =============================================================================
// PortSocket.cs  -  REDES-VR (Fase 1)
// Va en cada puerto del switch (Socket_P01..P24, Socket_SFP1..4).
// Requiere en el mismo GameObject: SphereCollider (Is Trigger) + XRSocketInteractor.
//
// Qué hace:
//  - Detecta cuando un CableConnector encaja / sale del puerto (XR Socket Interactor).
//  - Enciende / apaga el LED del puerto (cambia material LED_On / LED_Off).
//  - Pide al conector el clic + vibración.
//  - Lanza eventos estáticos OnCableConnected / OnCableDisconnected, que en la Fase 2
//    escuchará Gns3ApiBridge.cs (sin bloquear el hilo de render: aquí NO hay red).
// =============================================================================
using System;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

[RequireComponent(typeof(XRSocketInteractor))]
public class PortSocket : MonoBehaviour
{
    [Header("Identificación")]
    [Tooltip("Nombre del puerto, ej. P01, SFP1. Si está vacío se deduce del nombre del objeto.")]
    public string portName;

    [Tooltip("Identificador del equipo (ej. SW1). La Fase 2 lo mapeará al nodo de GNS3.")]
    public string deviceId = "SW1";

    [Header("LED")]
    public Renderer led;
    public Material ledOn;
    public Material ledOff;

    /// <summary>Conector encajado actualmente (null si está libre).</summary>
    public CableConnector ConnectedPlug { get; private set; }

    // Eventos para el bridge de la Fase 2 (GNS3 / Containerlab).
    public static event Action<PortSocket, CableConnector> OnCableConnected;
    public static event Action<PortSocket, CableConnector> OnCableDisconnected;

    /// <summary>
    /// Fase 2: si es true, el LED NO se enciende al encajar el conector; lo enciende LabBridge
    /// con SetLinkLed(true) cuando el backend confirma que el enlace real está arriba.
    /// </summary>
    public static bool LedFollowsLink = false;

    /// <summary>Último estado de enlace pedido por LabBridge.</summary>
    public bool LinkLed { get; private set; }

    /// <summary>true mientras LedTrafico (monitoreo) gobierna el LED.</summary>
    public bool LedByMonitor { get; private set; }

    /// <summary>Enciende/apaga el LED del puerto desde fuera (lo usa LabBridge).
    /// Si el monitoreo gobierna el LED, solo se anota el estado.</summary>
    public void SetLinkLed(bool on)
    {
        LinkLed = on;
        if (!LedByMonitor) SetLed(on);
    }

    /// <summary>LedTrafico: fija el material del LED (solo lo cambia si es distinto).</summary>
    public void SetMonitorLed(Material m)
    {
        LedByMonitor = true;
        if (led != null && m != null && led.sharedMaterial != m) led.sharedMaterial = m;
    }

    /// <summary>LedTrafico: devuelve el LED a LabBridge (p. ej. si cae el monitoreo).</summary>
    public void ReleaseMonitorLed()
    {
        if (!LedByMonitor) return;
        LedByMonitor = false;
        SetLed(LedFollowsLink ? LinkLed : ConnectedPlug != null);
    }

    /// <summary>Todos los puertos activos (lo usa SmartSocketInteractor para elegir el más cercano).</summary>
    public static readonly System.Collections.Generic.List<PortSocket> All = new System.Collections.Generic.List<PortSocket>();

    /// <summary>Posición de mundo donde debe quedar la punta del conector.</summary>
    public Vector3 AnchorPosition
        => (socket != null && socket.attachTransform != null) ? socket.attachTransform.position : transform.position;

    XRSocketInteractor socket;

    void Awake()
    {
        socket = GetComponent<XRSocketInteractor>();
        if (string.IsNullOrEmpty(portName)) portName = name.Replace("Socket_", "");
        SetLed(false);
    }

    void OnEnable()
    {
        All.Add(this);
        socket.selectEntered.AddListener(HandleEntered);
        socket.selectExited.AddListener(HandleExited);
    }

    void OnDisable()
    {
        All.Remove(this);
        socket.selectEntered.RemoveListener(HandleEntered);
        socket.selectExited.RemoveListener(HandleExited);
    }

    void HandleEntered(SelectEnterEventArgs args)
    {
        var plug = args.interactableObject.transform.GetComponent<CableConnector>();
        if (plug == null) return;

        ConnectedPlug = plug;
        plug.ConnectedPort = this;
        if (!LedFollowsLink) SetLed(true);
        plug.PlayFeedback(true);
        Debug.Log($"[PortSocket] {plug} conectado a {deviceId}/{portName}");
        OnCableConnected?.Invoke(this, plug);
    }

    void HandleExited(SelectExitEventArgs args)
    {
        var plug = args.interactableObject.transform.GetComponent<CableConnector>();
        if (plug == null) return;

        ConnectedPlug = null;
        LinkLed = false;
        if (plug.ConnectedPort == this) plug.ConnectedPort = null;
        SetLed(false);
        plug.PlayFeedback(false);
        Debug.Log($"[PortSocket] {plug} desconectado de {deviceId}/{portName}");
        OnCableDisconnected?.Invoke(this, plug);
    }

    void SetLed(bool on)
    {
        if (led == null || ledOn == null || ledOff == null) return;
        led.sharedMaterial = on ? ledOn : ledOff;
    }
}
