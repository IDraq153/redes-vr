// =============================================================================
// PassiveLink.cs  -  REDES-VR (Fase 5.2)
// "Cable virtual": dos puertos pasivos unidos de forma permanente, como el cableado
// horizontal entre la toma de la mesa (Toma_PCnn) y el patch panel (Puerto_PPnn).
// No tiene red ni Update(): solo registra el par. LabBridge lo atraviesa al seguir
// el camino laptop -> toma = patch panel -> switch.
//
// INSPECTOR: un GameObject por par (ej. "Par_PC01") con este componente.
//   Port A = PortSocket de la toma          (deviceId TOMA, portName PC01)
//   Port B = PortSocket del patch panel     (deviceId PP,   portName PP01)
// Cada puerto necesita SphereCollider (Is Trigger, radio 0,03) +
// SmartSocketInteractor + PortSocket (sin LED).
// =============================================================================
using System;
using System.Collections.Generic;
using UnityEngine;

public class PassiveLink : MonoBehaviour
{
    [Tooltip("Un extremo del cableado fijo (ej. la toma de la mesa).")]
    public PortSocket portA;
    [Tooltip("El otro extremo (ej. el puerto del patch panel).")]
    public PortSocket portB;

    static readonly List<PassiveLink> all = new List<PassiveLink>();

    /// <summary>Se lanza al activar o desactivar un par (LabBridge recalcula los enlaces).</summary>
    public static event Action Changed;

    /// <summary>Puerto emparejado con 'port', o null si 'port' no es pasivo.</summary>
    public static PortSocket PeerOf(PortSocket port)
    {
        if (port == null) return null;
        foreach (var l in all)
        {
            if (l.portA == port) return l.portB;
            if (l.portB == port) return l.portA;
        }
        return null;
    }

    void OnEnable()
    {
        if (portA == null || portB == null || portA == portB)
            Debug.LogWarning($"[PassiveLink] '{name}': asigna dos puertos distintos en Port A y Port B.", this);
        all.Add(this);
        Changed?.Invoke();
    }

    void OnDisable()
    {
        all.Remove(this);
        Changed?.Invoke();
    }
}
