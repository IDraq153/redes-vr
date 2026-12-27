// =============================================================================
// ConectorVisual.cs  -  REDES-VR (M1)
// Solo cambia lo VISIBLE de un conector; no toca CableConnector, PortSocket ni los sockets.
//  - Conectores hechos con cubos (Punta/Bota): oculta los cubos y pone el RJ45 modelado con la
//    punta en el mismo AttachPoint; CableAnchor pasa a la salida de la bota nueva.
//  - Conectores de consola: dos aspectos, USB-A (PCn/CON y TERMn/CON) y RJ45 celeste (equipos).
//    Se elige segun el puerto donde esta enchufado (eventos estaticos de PortSocket, sin Update).
//    Suelto: extremo A = USB, extremo B = RJ45.
//  - Troncales (catalogo): bota morada.
// Instalar() lo usan el menu del Editor (queda guardado en la escena) y el arranque en Play
// (cubre conectores recreados por los "Montar ..."). Es idempotente.
// =============================================================================
using System;
using UnityEngine;
using UnityEngine.Rendering;

[DisallowMultipleComponent]
public class ConectorVisual : MonoBehaviour
{
    public const string NombreRj45 = "M1_RJ45", NombreUsb = "M1_USB", NombrePuerto = "M1_PuertoUSB";
    public const float LargoTrasero = 0.040f;   // Attach_Punta -> Cable_Salida

    public GameObject visualRj45;
    public GameObject visualUsb;            // solo consola

    // para "Revertir"
    public Renderer[] ocultos = new Renderer[0];
    public Transform anclaMovida;
    public Vector3 anclaOriginal;
    public Renderer botaCambiada;
    public Material botaOriginal;

    CableConnector cc;

    void OnEnable()
    {
        cc = GetComponent<CableConnector>();
        PortSocket.OnCableConnected += AlConectar;
        PortSocket.OnCableDisconnected += AlDesconectar;
        Mostrar(cc != null ? cc.ConnectedPort : null);
    }

    void OnDisable()
    {
        PortSocket.OnCableConnected -= AlConectar;
        PortSocket.OnCableDisconnected -= AlDesconectar;
    }

    void AlConectar(PortSocket p, CableConnector plug) { if (plug == cc) Mostrar(p); }
    void AlDesconectar(PortSocket p, CableConnector plug) { if (plug == cc) Mostrar(null); }

    /// <summary>true para los puertos de consola de un ordenador (laptop o terminal).</summary>
    public static bool EsPuertoUsb(PortSocket p) =>
        p != null && string.Equals(p.portName, "CON", StringComparison.OrdinalIgnoreCase) && p.deviceId != null &&
        (p.deviceId.StartsWith("PC", StringComparison.OrdinalIgnoreCase) || p.deviceId.StartsWith("TERM", StringComparison.OrdinalIgnoreCase));

    void Mostrar(PortSocket p)
    {
        if (visualUsb == null || visualRj45 == null) return;
        bool usb = p != null ? EsPuertoUsb(p) : cc != null && !string.Equals(cc.endpoint, "B", StringComparison.OrdinalIgnoreCase);
        visualUsb.SetActive(usb);
        visualRj45.SetActive(!usb);
    }

    // ------------------------------------------------------------------ instalacion
    /// <summary>Devuelve el componente si hizo falta cambiar algo; null si el conector ya es correcto.</summary>
    public static ConectorVisual Instalar(CableConnector plug, ConectoresCatalogo cat)
    {
        if (plug == null || cat == null) return null;
        var ya = plug.GetComponent<ConectorVisual>();
        if (ya != null) return ya;

        var t = plug.transform;
        Transform punta = t.Find("Punta"), attachCubo = t.Find("AttachPoint");
        bool cubos = punta != null && attachCubo != null && t.Find("Plug") == null;
        bool consola = plug.IsConsole;
        bool troncal = cat.troncales != null && Array.IndexOf(cat.troncales, plug.cableId) >= 0;
        if (!cubos && !consola && !troncal) return null;

        var v = plug.gameObject.AddComponent<ConectorVisual>();

        if (!cubos && !consola)          // red FBX troncal: solo el color
        {
            var bota = t.Find("Bota");
            var r = bota != null ? bota.GetComponent<Renderer>() : null;
            if (r != null && cat.botaMorada != null)
            {
                v.botaCambiada = r; v.botaOriginal = r.sharedMaterial;
                r.sharedMaterial = cat.botaMorada;
            }
            return v;
        }

        // ocultar la parte visual anterior (solo los hijos directos conocidos)
        var lista = new System.Collections.Generic.List<Renderer>();
        foreach (var n in new[] { "Punta", "Bota", "Plug", "Pestana" })
        {
            var h = t.Find(n);
            var r = h != null ? h.GetComponent<Renderer>() : null;
            if (r != null && r.enabled) { r.enabled = false; lista.Add(r); }
        }
        v.ocultos = lista.ToArray();

        Vector3 tip = cubos ? attachCubo.localPosition : Vector3.zero;
        // un solo color por cable: red = azul en los dos extremos, troncal = morado (no depende del cubo "Bota")
        var botaRed = troncal ? cat.botaMorada : cat.botaAzul;

        v.visualRj45 = Grupo(t, NombreRj45, tip);
        Parte(v.visualRj45.transform, "M1_Plug", consola ? cat.consolaPlug : cat.rj45Plug, cat.cristal);
        Parte(v.visualRj45.transform, "M1_Bota", consola ? cat.consolaBota : cat.rj45Bota, consola ? cat.botaCeleste : botaRed);
        if (consola)
        {
            v.visualUsb = Grupo(t, NombreUsb, tip);
            Parte(v.visualUsb.transform, "M1_Usb", cat.usbBota, cat.botaCeleste);
        }

        if (cubos)
        {
            var ancla = t.Find("CableAnchor");
            if (ancla != null)
            {
                v.anclaMovida = ancla; v.anclaOriginal = ancla.localPosition;
                ancla.localPosition = tip + new Vector3(0f, 0f, -LargoTrasero);
            }
        }
        v.cc = plug;
        v.Mostrar(plug.ConnectedPort);
        return v;
    }

    static GameObject Grupo(Transform padre, string nombre, Vector3 pos)
    {
        var g = new GameObject(nombre);
        g.layer = padre.gameObject.layer;
        g.transform.SetParent(padre, false);
        g.transform.localPosition = pos;
        return g;
    }

    static void Parte(Transform padre, string nombre, Mesh malla, Material mat)
    {
        var g = Grupo(padre, nombre, Vector3.zero);
        g.AddComponent<MeshFilter>().sharedMesh = malla;
        var mr = g.AddComponent<MeshRenderer>();
        mr.sharedMaterial = mat;
        mr.shadowCastingMode = ShadowCastingMode.Off;
    }

    /// <summary>Pone el hueco USB-A en los puertos CON de laptops y terminales (no mueve el Attach).</summary>
    public static int InstalarPuertos(ConectoresCatalogo cat)
    {
        int n = 0;
        foreach (var p in FindObjectsByType<PortSocket>(FindObjectsInactive.Include))
        {
            if (!EsPuertoUsb(p)) continue;
            // la marca cubica RJ45 de la laptop se oculta
            var equipo = p.transform.parent;
            if (equipo != null)
                foreach (Transform h in equipo)
                    if (h.name.StartsWith("Puerto_CON_") && h.TryGetComponent<Renderer>(out var mr)) mr.enabled = false;
            if (p.transform.Find(NombrePuerto) != null) continue;

            var sock = p.GetComponent<UnityEngine.XR.Interaction.Toolkit.Interactors.XRSocketInteractor>();
            Transform a = sock != null && sock.attachTransform != null ? sock.attachTransform : p.transform.Find("Attach");
            if (a == null) continue;
            bool terminal = p.deviceId.StartsWith("TERM", StringComparison.OrdinalIgnoreCase);
            var g = new GameObject(NombrePuerto);
            g.layer = p.gameObject.layer;
            g.transform.SetPositionAndRotation(a.position, a.rotation);
            g.transform.SetParent(p.transform, true);
            Vector3 s = p.transform.lossyScale;
            g.transform.localScale = new Vector3(1f / Mathf.Abs(s.x), 1f / Mathf.Abs(s.y), 1f / Mathf.Abs(s.z));
            g.AddComponent<MeshFilter>().sharedMesh = terminal ? cat.puertoTerminal : cat.puertoLaptop;
            var r = g.AddComponent<MeshRenderer>();
            r.sharedMaterial = cat.botaCeleste;
            r.shadowCastingMode = ShadowCastingMode.Off;
            n++;
        }
        return n;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void AlArrancar()
    {
        var cat = ConectoresCatalogo.Cargar();
        if (cat == null || !cat.activo) return;
        foreach (var plug in FindObjectsByType<CableConnector>(FindObjectsInactive.Include))
        {
            Instalar(plug, cat);
            if (plug.GetComponent<ConectorFisica>() == null) plug.gameObject.AddComponent<ConectorFisica>();
        }
        InstalarPuertos(cat);
    }
}
