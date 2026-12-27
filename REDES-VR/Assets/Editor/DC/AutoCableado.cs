// =============================================================================
// AutoCableado.cs - REDES-VR (servicios S1)
// Menu (solo en Play): REDES-VR > Cables > Conectar todo (Lab 6 + servicios)
//                      REDES-VR > Cables > Desconectar todo
//
// Enchufa los cables QUE YA EXISTEN en la escena en sus puertos, como si lo hiciera el jugador:
// coloca la punta del conector en el puerto y llama a XRInteractionManager.SelectEnter. Asi salen los
// mismos eventos de PortSocket: LabBridge crea los enlaces reales (async) y se encienden los LEDs.
// Solo cables: SW2 y RA1 quedan con la config que tengan (de fabrica = la configuras tu).
//
// Topologia (puertos):
//   Aula_PC01..04   PCn/P01      <-> TOMA/PC0n     laptop -> toma de la mesa
//   Aula_RK01..04   PP/PP0n      <-> SW2/P0n       patch panel -> SW2 Fa0/n
//   Aula_RK05       SW2/P24      <-> RA1/P01       troncal -> RA1 Gi0/0
//   Aula_RK06       RA1/P02      <-> PP/PP21       RA1 Gi0/1 -> riser al DC
//   DC_PPD21        PPD/PP21     <-> SW1/P02       riser -> SW1
//   DC_SRV1         SRV1/P01     <-> SW1/P10       servidor -> SW1
//   Consola_PC01    PC1/CON      <-> SW2/CON       consola del aula (F3 en la laptop 1)
//   Consola_T2      TERM2/CON    <-> SRV1/CON      consola de srv1 en la terminal T2
// Si un cable ya esta en su puerto se deja; si esta en otro, se saca y se mueve.
// =============================================================================
#if UNITY_EDITOR
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

public static class AutoCableado
{
    static readonly string[][] Plan =
    {
        new[] { "Aula_PC01", "PC1/P01", "TOMA/PC01" },
        new[] { "Aula_PC02", "PC2/P01", "TOMA/PC02" },
        new[] { "Aula_PC03", "PC3/P01", "TOMA/PC03" },
        new[] { "Aula_PC04", "PC4/P01", "TOMA/PC04" },
        new[] { "Aula_RK01", "PP/PP01", "SW2/P01" },
        new[] { "Aula_RK02", "PP/PP02", "SW2/P02" },
        new[] { "Aula_RK03", "PP/PP03", "SW2/P03" },
        new[] { "Aula_RK04", "PP/PP04", "SW2/P04" },
        new[] { "Aula_RK05", "SW2/P24", "RA1/P01" },
        new[] { "Aula_RK06", "RA1/P02", "PP/PP21" },
        new[] { "DC_PPD21", "PPD/PP21", "SW1/P02" },
        new[] { "DC_SRV1", "SRV1/P01", "SW1/P10" },
        new[] { "Consola_PC01", "PC1/CON", "SW2/CON" },
        new[] { "Consola_T2", "TERM2/CON", "SRV1/CON" },
    };

    [MenuItem("REDES-VR/Cables/Conectar todo (Lab 6 + servicios)", false, 130)]
    static void ConectarTodo()
    {
        var mgr = Manager();
        if (mgr == null) return;
        var plugs = Object.FindObjectsByType<CableConnector>(FindObjectsInactive.Exclude);
        var ports = PortSocket.All.ToList();
        int ok = 0, ya = 0;
        var faltan = new List<string>();
        foreach (var row in Plan)
        {
            var a = plugs.FirstOrDefault(p => p.cableId == row[0] && p.endpoint == "A");
            var b = plugs.FirstOrDefault(p => p.cableId == row[0] && p.endpoint == "B");
            var pa = Port(ports, row[1]);
            var pb = Port(ports, row[2]);
            if (a == null || b == null || pa == null || pb == null)
            {
                faltan.Add($"{row[0]} ({(a == null || b == null ? "sin conectores" : "")}{(pa == null ? " falta " + row[1] : "")}{(pb == null ? " falta " + row[2] : "")})");
                continue;
            }
            int r1 = Plug(mgr, a, pa), r2 = Plug(mgr, b, pb);
            if (r1 < 0 || r2 < 0) faltan.Add($"{row[0]} (puerto ocupado por otro cable)");
            else if (r1 == 0 && r2 == 0) ya++;
            else ok++;
        }
        Debug.Log($"[AutoCableado] Conectados {ok}, ya estaban {ya}" +
                  (faltan.Count > 0 ? "; NO: " + string.Join("; ", faltan) : "") +
                  ". LabBridge crea los enlaces en unos segundos (LEDs verdes).");
    }

    [MenuItem("REDES-VR/Cables/Desconectar todo", false, 131)]
    static void DesconectarTodo()
    {
        var mgr = Manager();
        if (mgr == null) return;
        int n = 0;
        foreach (var port in PortSocket.All.ToList())
        {
            var plug = port.ConnectedPlug;
            if (plug == null) continue;
            var sock = port.GetComponent<XRSocketInteractor>();
            var grab = plug.GetComponent<XRGrabInteractable>();
            if (sock != null && grab != null && grab.isSelected) { mgr.SelectExit((IXRSelectInteractor)sock, (IXRSelectInteractable)grab); n++; }
        }
        Debug.Log($"[AutoCableado] Desconectados {n} conectores (quedan donde estaban).");
    }

    [MenuItem("REDES-VR/Cables/Conectar todo (Lab 6 + servicios)", true)]
    [MenuItem("REDES-VR/Cables/Desconectar todo", true)]
    static bool SoloEnPlay() => Application.isPlaying;

    // ------------------------------------------------------------------ internos
    static XRInteractionManager Manager()
    {
        if (!Application.isPlaying) { Debug.LogWarning("[AutoCableado] Solo funciona en Play."); return null; }
        var m = Object.FindAnyObjectByType<XRInteractionManager>();
        if (m == null) Debug.LogError("[AutoCableado] No hay XRInteractionManager en la escena.");
        return m;
    }

    static PortSocket Port(List<PortSocket> ports, string id)
    {
        var s = id.Split('/');
        return ports.FirstOrDefault(p => p.deviceId == s[0] && p.portName == s[1]);
    }

    /// <summary>1 = enchufado ahora, 0 = ya estaba, -1 = puerto ocupado por otro.</summary>
    static int Plug(XRInteractionManager mgr, CableConnector plug, PortSocket port)
    {
        if (port.ConnectedPlug == plug) return 0;
        if (port.ConnectedPlug != null) return -1;
        var grab = plug.GetComponent<XRGrabInteractable>();
        var sock = port.GetComponent<XRSocketInteractor>();
        if (grab == null || sock == null) return -1;

        // Si esta en otro puerto (o en la mano), soltarlo primero
        if (grab.isSelected)
            foreach (var i in grab.interactorsSelecting.ToList())
                mgr.SelectExit(i, (IXRSelectInteractable)grab);

        // Punta del conector sobre el punto de enganche del puerto
        Transform tip = grab.attachTransform != null ? grab.attachTransform : plug.transform;
        Transform target = sock.attachTransform != null ? sock.attachTransform : port.transform;
        Quaternion localRot = Quaternion.Inverse(plug.transform.rotation) * tip.rotation;
        Vector3 localPos = plug.transform.InverseTransformPoint(tip.position);
        Quaternion rot = target.rotation * Quaternion.Inverse(localRot);
        Vector3 pos = target.position - rot * Vector3.Scale(localPos, plug.transform.lossyScale);
        var rb = plug.GetComponent<Rigidbody>();
        if (rb != null)
        {
            rb.position = pos; rb.rotation = rot;
            if (!rb.isKinematic) { rb.linearVelocity = Vector3.zero; rb.angularVelocity = Vector3.zero; }
        }
        plug.transform.SetPositionAndRotation(pos, rot);
        Physics.SyncTransforms();

        mgr.SelectEnter((IXRSelectInteractor)sock, (IXRSelectInteractable)grab);
        return 1;
    }
}
#endif
