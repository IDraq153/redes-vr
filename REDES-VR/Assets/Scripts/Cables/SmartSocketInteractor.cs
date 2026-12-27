// =============================================================================
// SmartSocketInteractor.cs  -  REDES-VR (Fase 1, filtro por tipo en el hito 5.4)
// XRSocketInteractor con "imán inteligente":
//  1) Aunque varios puertos del equipo estén dentro del radio, SOLO el puerto más cercano a la
//     punta del conector puede engancharlo (radio grande = fácil de encajar, sin saltar al vecino).
//     Si el puerto más cercano ya está ocupado, el conector no se engancha en ninguno.
//  2) (5.4) Filtro por tipo: los puertos CON (consola) solo aceptan conectores de consola
//     (CableConnector.IsConsole, cable celeste) y los demás puertos (RJ45 de red, tomas, patch panel,
//     SFP) rechazan los de consola. Al rechazar: zumbido + vibración (CableConnector.PlayReject)
//     y un destello rojo de 0,6 s en el puerto.
// Sin Update(): el destello es un await (Awaitable) y la esfera roja se crea solo la primera vez.
// Inspector: igual que antes (SphereCollider trigger r = 0,03 + este componente + PortSocket + Attach).
// =============================================================================
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

public class SmartSocketInteractor : XRSocketInteractor
{
    [Header("Filtro por tipo de conector (5.4)")]
    [Tooltip("Rechazar conectores de otro tipo (consola en puertos de red o red en puertos CON)")]
    public bool filterByKind = true;

    PortSocket port;
    GameObject flash;
    int flashToken;
    static Material s_flashMat;

    public override bool CanHover(IXRHoverInteractable interactable)
        => base.CanHover(interactable) && !ColisionConectores.SinEnchufe(interactable.transform) &&
           KindMatches(interactable, true) && IsNearestPort(interactable);

    public override bool CanSelect(IXRSelectInteractable interactable)
        => base.CanSelect(interactable) && !ColisionConectores.SinEnchufe(interactable.transform) &&
           KindMatches(interactable, false) && IsNearestPort(interactable);

    /// <summary>true si el puerto de este socket es de consola (portName CON).</summary>
    public bool IsConsolePort
    {
        get
        {
            if (port == null) port = GetComponent<PortSocket>();
            return port != null && string.Equals(port.portName, "CON", System.StringComparison.OrdinalIgnoreCase);
        }
    }

    bool KindMatches(IXRInteractable interactable, bool warn)
    {
        if (interactable == null) return true;
        // corriente: nunca entra en un puerto (no es un enlace), con el mismo aviso
        if (interactable.transform.TryGetComponent<ConectorCorriente>(out var ac))
        {
            if (warn && ac.TomaActual == null && IsNearestPort(interactable) && ac.PlayReject())
            {
                Flash();
                Debug.Log($"[PortSocket] Rechazado: {ac} (corriente) no va en " +
                          $"{(port != null ? port.deviceId + "/" + port.portName : name)}");
            }
            return false;
        }
        if (!filterByKind) return true;
        var plug = interactable.transform.GetComponent<CableConnector>();
        if (plug == null) return true;                       // no es un cable: sin filtro
        if (plug.IsConsole == IsConsolePort) return true;

        // Solo avisa si la punta está realmente cerca de ESTE puerto (no del vecino) y no está ya enchufado.
        if (warn && !plug.IsConnected && IsNearestPort(interactable) && plug.PlayReject())
        {
            Flash();
            Debug.Log($"[PortSocket] Rechazado: {plug} ({(plug.IsConsole ? "consola" : "red")}) no va en " +
                      $"{(port != null ? port.deviceId + "/" + port.portName : name)} ({(IsConsolePort ? "consola" : "red")})");
        }
        return false;
    }

    bool IsNearestPort(IXRInteractable interactable)
    {
        if (port == null) port = GetComponent<PortSocket>();
        if (port == null) return true;

        Transform tip = interactable.GetAttachTransform(this);
        if (tip == null) return true;

        Vector3 p = tip.position;
        float mine = (p - port.AnchorPosition).sqrMagnitude;

        foreach (var other in PortSocket.All)
        {
            if (other == port || other.deviceId != port.deviceId) continue;
            if ((p - other.AnchorPosition).sqrMagnitude < mine - 1e-9f) return false;
        }
        return true;
    }

    // Destello rojo en el puerto (esfera de 8 mm sin colisión, material compartido).
    async void Flash()
    {
        if (flash == null)
        {
            flash = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            flash.name = "Aviso_Rechazo";
            Destroy(flash.GetComponent<Collider>());
            flash.transform.SetParent(transform, false);
            flash.transform.localScale = Vector3.one * 0.008f;
            if (port != null) flash.transform.position = port.AnchorPosition;
            if (s_flashMat == null)
            {
                var sh = Shader.Find("Universal Render Pipeline/Unlit");
                if (sh == null) sh = Shader.Find("Sprites/Default");
                s_flashMat = new Material(sh) { name = "Aviso_Rechazo_Rojo" };
                s_flashMat.color = new Color(1f, 0.08f, 0.05f, 1f);
                if (s_flashMat.HasProperty("_BaseColor")) s_flashMat.SetColor("_BaseColor", new Color(1f, 0.08f, 0.05f, 1f));
            }
            var r = flash.GetComponent<Renderer>();
            r.sharedMaterial = s_flashMat;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }
        int token = ++flashToken;
        flash.SetActive(true);
        try { await Awaitable.WaitForSecondsAsync(0.6f, destroyCancellationToken); }
        catch (System.OperationCanceledException) { return; }
        if (token == flashToken && flash != null) flash.SetActive(false);
    }
}
