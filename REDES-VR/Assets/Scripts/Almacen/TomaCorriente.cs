// =============================================================================
// TomaCorriente.cs  -  REDES-VR (hito 3): toma de corriente de un equipo (Socket_AC) o de la
// PDU (Socket_PDU_01..08). INSPECTOR (lo pone el menu Almacen): SphereCollider trigger + TomaSocket
// + este componente + hijo Attach (+Z hacia dentro). Solo acepta ConectorCorriente de su lado:
// PDU -> EsLadoPdu; equipo -> !EsLadoPdu.
// =============================================================================
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

[RequireComponent(typeof(TomaSocket))]
public sealed class TomaCorriente : MonoBehaviour
{
    [SerializeField] bool esPdu;
    [SerializeField] int numero;              // 1..8 en la PDU
    [SerializeField] EquipoMontable equipo;   // null en la PDU

    public bool EsPdu => esPdu;
    public EquipoMontable Equipo => equipo;
    public string Nombre => esPdu ? "PDU / Toma " + numero : (equipo != null ? equipo.DeviceId : "?") + " / Corriente";
    public bool Ocupada => Conector != null;
    /// <summary>Conector enchufado aqui (null si esta libre).</summary>
    public ConectorCorriente Conector { get; private set; }
    public XRSocketInteractor Socket { get { if (socket == null) socket = GetComponent<XRSocketInteractor>(); return socket; } }

    public static event Action<TomaCorriente> AlCambiar;
    static readonly List<TomaCorriente> todas = new List<TomaCorriente>(16);
    public static IReadOnlyList<TomaCorriente> Todas => todas;

    XRSocketInteractor socket;

    public void Configurar(bool pdu, int n, EquipoMontable e) { esPdu = pdu; numero = n; equipo = e; }

    /// <summary>Toma activa donde esta enchufado ese conector (null = suelto).</summary>
    public static TomaCorriente De(ConectorCorriente c)
    {
        if (c == null) return null;
        for (int i = 0; i < todas.Count; i++) if (todas[i].Conector == c) return todas[i];
        return null;
    }

    void OnEnable()
    {
        if (!todas.Contains(this)) todas.Add(this);
        Socket.socketActive = true;
        Socket.selectEntered.AddListener(Entra);
        Socket.selectExited.AddListener(Sale);
    }

    void OnDisable()
    {
        todas.Remove(this);
        Socket.selectEntered.RemoveListener(Entra);
        Socket.selectExited.RemoveListener(Sale);
        Poner(null);
    }

    void Entra(SelectEnterEventArgs a) => Poner(a.interactableObject.transform.GetComponent<ConectorCorriente>());

    void Sale(SelectExitEventArgs a)
    {
        if (a.interactableObject.transform.GetComponent<ConectorCorriente>() == Conector) Poner(null);
    }

    void Poner(ConectorCorriente c)
    {
        if (ReferenceEquals(c, Conector)) return;
        Conector = c;
        AlCambiar?.Invoke(this);
    }

    /// <summary>Suelta el conector (Devolver todo).</summary>
    public void Soltar()
    {
        var s = Socket;
        s.socketActive = false;
        if (s.hasSelection) s.interactionManager.SelectExit((IXRSelectInteractor)s, s.firstInteractableSelected);
        Poner(null);
        s.socketActive = true;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void Reiniciar() { todas.Clear(); AlCambiar = null; }
}
