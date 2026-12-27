// =============================================================================
// DispensadorCentral.cs  -  REDES-VR (hito 3): crea y recoge los cables del tablero.
//  - Crear: copia las plantillas inactivas y monta CableLineRenderer + CableTubular.
//  - Recoger: soltar un extremo delante del tablero (si el otro no esta enchufado ni en la mano),
//    "Devolver todo", o quedarse tirado sin enchufar fuera de las salas.
//  - Sin Update(). La vigilancia es un await que solo dura mientras algo suelto se mueve.
// INSPECTOR (lo pone el menu Almacen en /Almacen/Cables): plantillas, materiales, ganchos, centro.
// Los cables sacados no se guardan entre sesiones.
// =============================================================================
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

public sealed class DispensadorCentral : MonoBehaviour
{
    [Serializable]
    public class Plantilla
    {
        public GameObject extremoA, extremoB;    // inactivos
        public Material material;                // del tubo
        public CableTubular.TipoCable aspecto;
        public float radio = 0.0029f;
        public bool etiquetas = true;
    }

    [Tooltip("En el orden de TipoDispensado.")]
    public Plantilla[] plantillas = new Plantilla[DispensadorLogica.Tipos];
    public DispensadorCable[] ganchos = new DispensadorCable[0];
    public Vector3 centroTablero;
    [Tooltip("Padre de los cables sacados en Play.")]
    public Transform activos;

    public sealed class Cable
    {
        public string id;
        public TipoDispensado tipo;
        public GameObject raiz;
        public XRGrabInteractable a, b;
        public float largo;
        public bool vigilado;
    }

    readonly List<Cable> cables = new List<Cable>(DispensadorLogica.MaxTotal);
    public IReadOnlyList<Cable> Cables => cables;
    public static DispensadorCentral Actual { get; private set; }

    /// <summary>Aviso para quien cachea cables (Modo PC).</summary>
    public static event Action AlCambiar;

    void Awake() => Actual = this;

    void Start()
    {
        foreach (var t in FindObjectsByType<TomaCorriente>(FindObjectsInactive.Include))
            if (t.GetComponent<DispensadorAviso>() == null) t.gameObject.AddComponent<DispensadorAviso>();
        Pintar();
    }

    void OnDestroy() { if (Actual == this) Actual = null; }

    int Cuantos(TipoDispensado t)
    {
        int n = 0;
        foreach (var c in cables) if (c.tipo == t) n++;
        return n;
    }

    public int Quedan(TipoDispensado t) => DispensadorLogica.Quedan(t, Cuantos(t), cables.Count);

    void Pintar()
    {
        foreach (var g in ganchos) if (g != null) g.Pintar(Quedan(g.tipo));
    }

    public static void Colocar(Transform t, Vector3 pos, Quaternion rot)
    {
        t.SetPositionAndRotation(pos, rot);
        if (t.TryGetComponent<Rigidbody>(out var rb))
        {
            rb.position = pos; rb.rotation = rot;
            if (!rb.isKinematic) { rb.linearVelocity = Vector3.zero; rb.angularVelocity = Vector3.zero; }
        }
    }

    // ------------------------------------------------------------------ crear
    public XRGrabInteractable Crear(TipoDispensado tipo, Vector3 gancho)
    {
        int i = (int)tipo;
        if (Quedan(tipo) <= 0 || activos == null || i >= plantillas.Length) return null;
        var p = plantillas[i];
        if (p == null || p.extremoA == null || p.extremoB == null) return null;

        string id = DispensadorLogica.NuevoId(tipo, Guid.NewGuid());
        float largo = DispensadorLogica.Largo(tipo);
        var raiz = new GameObject("Cable_" + id);
        raiz.SetActive(false);
        raiz.transform.SetParent(activos, false);

        var a = Extremo(p.extremoA, raiz.transform, id, "A", gancho + new Vector3(-0.03f, -0.09f, 0.08f));
        var b = Extremo(p.extremoB, raiz.transform, id, "B", gancho + new Vector3(0.03f, -0.09f, 0.08f));
        if (a.TryGetComponent<ConectorCorriente>(out var ca) && b.TryGetComponent<ConectorCorriente>(out var cb))
        {
            ca.OtroExtremo = cb; cb.OtroExtremo = ca;
        }

        var linea = new GameObject("Linea");
        linea.transform.SetParent(raiz.transform, false);
        var lr = linea.AddComponent<LineRenderer>();
        lr.sharedMaterial = p.material;
        lr.widthMultiplier = p.radio * 2f;
        var cl = linea.AddComponent<CableLineRenderer>();
        cl.anchorA = a.transform.Find("CableAnchor");
        cl.anchorB = b.transform.Find("CableAnchor");
        cl.cableLength = largo;
        cl.useFloor = true;
        cl.floorY = 0f;
        var tubo = linea.AddComponent<CableTubular>();
        tubo.tipo = p.aspecto;
        tubo.material = p.material;
        tubo.radio = p.radio;
        tubo.etiquetas = p.etiquetas;
        tubo.largoMaxSimulado = DispensadorLogica.LargoMaxSimulado(largo);
        tubo.holguraEnMano = DispensadorLogica.HolguraEnMano(largo);
        tubo.sinEspera = true;

        raiz.SetActive(true);

        // conectores de red y consola: aspecto y fisica de los demas (si la plantilla no los traia)
        var cat = ConectoresCatalogo.Cargar();
        foreach (var go in new[] { a, b })
            if (go.TryGetComponent<CableConnector>(out var cc))
            {
                if (cat != null && cat.activo) ConectorVisual.Instalar(cc, cat);
                if (go.GetComponent<ConectorFisica>() == null) go.AddComponent<ConectorFisica>();
            }

        var cable = new Cable
        {
            id = id, tipo = tipo, raiz = raiz, largo = largo,
            a = a.GetComponent<XRGrabInteractable>(), b = b.GetComponent<XRGrabInteractable>()
        };
        cables.Add(cable);
        cable.a.selectExited.AddListener(_ => Soltado(cable, cable.a));
        cable.b.selectExited.AddListener(_ => Soltado(cable, cable.b));
        Pintar();
        AlCambiar?.Invoke();
        _ = Vigilar(cable);
        return cable.a;
    }

    static GameObject Extremo(GameObject plantilla, Transform padre, string id, string extremo, Vector3 pos)
    {
        var go = Instantiate(plantilla, pos, Quaternion.Euler(0f, 180f, 0f), padre);
        go.name = id + "_" + extremo;
        go.SetActive(true);                        // el padre sigue apagado: Awake corre al final
        if (go.TryGetComponent<CableConnector>(out var cc))
        {
            cc.cableId = id;
            cc.endpoint = extremo;
            cc.fallDistance = 1000f;               // no vuelve al gancho al dejarlo en un sitio bajo
        }
        if (go.TryGetComponent<ConectorCorriente>(out var c)) c.cableId = id;
        return go;
    }

    // ------------------------------------------------------------------ recoger
    static bool Enchufado(XRGrabInteractable g)
    {
        foreach (var i in g.interactorsSelecting) if (i is XRSocketInteractor) return true;
        return false;
    }

    static bool Libre(XRGrabInteractable g) => g != null && !g.isSelected;

    bool EnTablero(Vector3 p)
    {
        Vector3 d = p - centroTablero;
        return DispensadorLogica.EnTablero(d.x, d.y, d.z);
    }

    void Soltado(Cable c, XRGrabInteractable g)
    {
        if (cables.Contains(c)) _ = TrasSoltar(c, g);
    }

    async Awaitable TrasSoltar(Cable c, XRGrabInteractable g)
    {
        try
        {
            // dos frames: que un puerto o la otra mano puedan tomarlo (enchufar en Modo PC suelta antes)
            await Awaitable.NextFrameAsync(destroyCancellationToken);
            await Awaitable.NextFrameAsync(destroyCancellationToken);
        }
        catch (OperationCanceledException) { return; }
        if (!cables.Contains(c) || g == null || g.isSelected) return;
        var otro = g == c.a ? c.b : c.a;
        if (EnTablero(g.transform.position) && Libre(otro)) { Devolver(c); return; }
        _ = Vigilar(c);
    }

    // Mira cada segundo mientras algun extremo suelto siga moviendose.
    async Awaitable Vigilar(Cable c)
    {
        if (c.vigilado) return;
        c.vigilado = true;
        try
        {
            for (bool sigue = true; sigue; )
            {
                await Awaitable.WaitForSecondsAsync(1f, destroyCancellationToken);
                if (!cables.Contains(c)) return;
                if (c.a == null || c.b == null) { Devolver(c); return; }
                if (Enchufado(c.a) || Enchufado(c.b) || c.a.isSelected || c.b.isSelected) return;
                sigue = false;
                foreach (var g in new[] { c.a, c.b })
                {
                    Vector3 p = g.transform.position;
                    if (!DispensadorLogica.EnSalas(p.x, p.y, p.z)) { Devolver(c); return; }
                    if (g.TryGetComponent<Rigidbody>(out var rb) && !rb.IsSleeping()) sigue = true;
                }
            }
        }
        catch (OperationCanceledException) { }
        finally { c.vigilado = false; }
    }

    /// <summary>Saca los dos extremos de donde esten (puertos, tomas, manos) y destruye el cable.</summary>
    public void Devolver(Cable c)
    {
        if (c == null || !cables.Remove(c)) return;
        foreach (var g in new[] { c.a, c.b })
        {
            if (g == null) continue;
            // PortSocket / TomaCorriente reciben selectExited: LED, LabBridge y energia se enteran
            if (g.isSelected && g.interactionManager != null)
                g.interactionManager.CancelInteractableSelection((IXRSelectInteractable)g);
            g.enabled = false;                     // fuera de XRI antes de destruir
        }
        if (c.raiz != null) { c.raiz.SetActive(false); Destroy(c.raiz); }
        Pintar();
        AlCambiar?.Invoke();
    }

    /// <summary>El cable de este conector (null si no salio del tablero).</summary>
    public Cable De(Component conector)
    {
        if (conector == null) return null;
        foreach (var c in cables)
            if ((c.a != null && c.a.gameObject == conector.gameObject) || (c.b != null && c.b.gameObject == conector.gameObject)) return c;
        return null;
    }

    public static void DevolverTodos()
    {
        var d = Actual;
        if (d == null) return;
        while (d.cables.Count > 0) d.Devolver(d.cables[d.cables.Count - 1]);
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void Reiniciar() { Actual = null; AlCambiar = null; }
}
