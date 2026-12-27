// =============================================================================
// CableTubular.cs  -  REDES-VR (cables v5)
// Tubo PVC (10 lados) + etiquetas en los dos extremos, con fisica propia (CableSimulador).
// Va en el mismo GameObject que CableLineRenderer + LineRenderer. CableConnector / PortSocket
// NO se tocan: se leen anchorA/anchorB, el conector y sus eventos de agarre.
//
//  - Salida tangente al conector (empieza 3 mm dentro de la bota) y radio minimo ~25 mm.
//  - REPOSO: sin Update/LateUpdate; un bucle Awaitable mira cada 'sondeoSegundos' si algo se movio.
//  - ACTIVO: fisica a paso fijo (240 Hz) y malla en el mismo frame; sin asignaciones por frame.
//  - Un solo comportamiento para todos los largos (CableSimulador): cuelga, se arrastra y queda donde cayo.
//  - Holgura recogida: solo cables de hasta 3 m con los dos extremos enchufados (o guardados sin usar).
//  - La ruta alrededor de muros y racks (RutaCables) ya no se dibuja: solo frena al tensar, avisa y guia.
//  - Tension: si el cable llega a su largo, el conector LIBRE es arrastrado con fuerza acotada.
//    El enchufado o agarrado nunca se toca.
// =============================================================================
using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

[DisallowMultipleComponent]
[RequireComponent(typeof(CableLineRenderer))]
public class CableTubular : MonoBehaviour
{
    public enum TipoCable { Auto, Red, PatchCord, Consola, Troncal }

    [Header("Tipo y color")]
    [Tooltip("Auto: consola / troncal (por cableId) / patch cord (bota naranja o _RK) / red.")]
    public TipoCable tipo = TipoCable.Auto;
    [Tooltip("Material compartido (Assets/Models/Materials/Cable_Tubular.mat).")]
    public Material material;

    [Header("Malla")]
    [Range(6, 12)] public int lados = 10;
    [Tooltip("Radio del tubo (m). 0,0029 = cable de 5,8 mm.")]
    public float radio = 0.0029f;
    [Range(1, 4)] public int suavizado = 2;
    public bool etiquetas = true;

    [Header("Fisica")]
    [Tooltip("Sin uso en v3 (se conserva para no perder datos de la escena).")]
    [Range(8, 40)] public int segmentos = 24;
    [Tooltip("Sin uso en v3.")]
    [Range(4, 40)] public int iteraciones = 14;
    [Tooltip("Amortiguacion (0,05 = normal).")]
    [Range(0f, 0.3f)] public float amortiguacion = 0.05f;
    // (0,05 equivale a 2,2 1/s de rozamiento con el aire)
    [Range(0f, 1f)] public float rozamiento = 0.6f;
    [Tooltip("Sin uso en v5 (todos los largos se simulan).")]
    public float largoMaxSimulado = 3f;
    public float reposoSegundos = 0.5f;
    public float sondeoSegundos = 0.25f;
    public LayerMask capasColision = ~0;
    [Tooltip("Sin uso en v3 (la colision usa 'radio').")]
    public float radioColision = 0.006f;
    [Tooltip("Radio de curvatura minimo que impone la fisica (m).")]
    public float radioCurvatura = 0.037f;
    [Range(0f, 0.6f)] public float rigidez = 0.3f;
    [Tooltip("Sobrante maximo (m) visible con los dos extremos enchufados. 0 = mostrar todo el largo.")]
    public float holguraRecogida = 0.08f;
    [Tooltip("El cable tenso frena el conector (mano o colgando) y arrastra el libre.")]
    public bool tirar = true;
    [Tooltip("Si la mano sigue mas de esto (m) con el cable tenso, el conector se le escapa. 0 = nunca.")]
    public float soltarA = 0.35f;

    // Cables del tablero (DispensadorCable). En 0 / false todo sigue como antes.
    [HideInInspector] public float holguraEnMano;     // > 0: se dibuja solo la distancia + esta holgura (cables largos)
    [HideInInspector] public bool sinEspera;          // creado en Play: se dibuja ya, sin el reparto de arranque

    public static bool autoInstalar = true;
    public static int Activos { get; private set; }
    public bool Simulando { get; private set; }
    public int Triangulos => malla != null ? malla.nt / 3 : 0;

    public static readonly Color ColorRed = new Color(0.12f, 0.34f, 0.80f);
    public static readonly Color ColorPatch = new Color(0.91f, 0.44f, 0.07f);
    public static readonly Color ColorConsola = new Color(0.08f, 0.69f, 0.84f);
    public static readonly Color ColorTroncal = new Color(0.48f, 0.23f, 0.71f);
    static int Banda(TipoCable t) => t == TipoCable.PatchCord ? 1 : t == TipoCable.Consola ? 2 : t == TipoCable.Troncal ? 3 : 0;
    // compatibilidad con el menu v2
    public static float UDe(TipoCable t) => t == TipoCable.PatchCord ? 0.375f : t == TipoCable.Consola ? 0.625f : 0.125f;
    public static Texture2D CrearTexturaColores()
    {
        var t = new Texture2D(4, 1, TextureFormat.RGBA32, false, false)
        { name = "Cable_Tubular_Colores", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
        t.SetPixels(new[] { ColorRed, ColorPatch, ColorConsola, new Color(0.5f, 0.5f, 0.5f) });
        t.Apply(false, false);
        return t;
    }

    // Troncales (bota y cable morados): salen del catalogo de conectores M1 (Resources/ConectoresM1,
    // campo 'troncales'); se lee por reflexion para que M2 compile aunque M1 no este instalado.
    static readonly string[] TroncalesRespaldo =
    { "Aula_RK05", "Aula_RK06", "Aula_RK07", "Aula_RK08", "Aula_RK09", "DC_PPD21", "DC_R2_01", "DC_R2_02", "DC_R2_03" };
    static string[] troncales;
    static string[] Troncales()
    {
        if (troncales != null) return troncales;
        var cat = Resources.Load<ScriptableObject>("ConectoresM1");
        var campo = cat != null ? cat.GetType().GetField("troncales") : null;
        var lista = campo != null ? campo.GetValue(cat) as string[] : null;
        return troncales = lista != null && lista.Length > 0 ? lista : TroncalesRespaldo;
    }

    CableLineRenderer clr;
    LineRenderer lr;

    struct Extremo
    {
        public Transform ancla, raiz;
        public CableConnector con;
        public XRGrabInteractable grab;
        public Rigidbody rb;
        public Vector3 ultima;
        public ConfigurableJoint tope;      // solo existe mientras el cable esta tenso
        public Vector3 Dir
        {
            get
            {
                if (raiz != null) { Vector3 d = ancla.position - raiz.position; if (d.sqrMagnitude > 1e-6f) return d.normalized; }
                return -ancla.forward;
            }
        }
        public bool Enchufado => (con != null && con.ConnectedPort != null) || EnSocket(grab);
        public bool Libre => rb != null && !rb.isKinematic && grab != null && !grab.isSelected && !Enchufado;
    }
    Extremo ea, eb;
    public static readonly System.Collections.Generic.List<CableTubular> Todos = new System.Collections.Generic.List<CableTubular>(64);
    Vector3[] dibujado;      // ultima linea dibujada (mundo)
    int dibujadoN;

    Transform tubo;
    Mesh mesh;
    MeshRenderer mr;
    CableSimulador sim;
    CableMalla malla;
    // dibujo: fundido al cambiar de origen y salida interior de un rack con puerta
    Vector3[] rutaInt, rutaAntes, rutaDibujo, armado, rollo;
    int antesN, ladoRack, nRollo;
    float fundido = 1f;
    bool enRollo;
    readonly List<Vector3> claves = new List<Vector3>(160), paso = new List<Vector3>(40);
    bool guardado = true, sinTiron = true, despertar;
    float recorte, pulso;
    bool arrastreA, arrastreB;          // extremo suelto que va detras del cable
    float azar, holgura;
    // M3: recorrido ordenado por el rack (CableRuta). peso: 0 = fisica, 1 = ruta.
    Vector3[] orden3, ordenN, mezcla;
    int nOrden;
    float peso, largoOrden, etqA = -1f, etqB = -1f;
    Vector3 ordenA, ordenB;
    bool intentado;
    const float TiempoMezcla = 0.5f;
    public bool Ordenado => nOrden > 0;
    // rodeo: si la recta entre extremos cruza un rack o un muro, se calcula el camino (freno, aviso y guia)
    const float AtascoEstira = 1.04f, AtascoSegundos = 0.5f, RodeoMinimo = 0.6f;
    int salaA = -1, salaB = -1;
    float tensoRodeo, atasco, proximoRescate, proximaRuta, libreDesde = -1f;
    bool enRodeo, calculando, hayRuta;
    Vector3 rodeoA, rodeoB;
    List<Vector3> esquinas = new List<Vector3>(32);
    public bool Rodeando => enRodeo;
    /// <summary>Metros que le faltan a la ruta actual (0 = llega).</summary>
    public float FaltaCable => enRodeo && hayRuta ? Mathf.Max(0f, tensoRodeo - (clr.cableLength + 0.02f)) : 0f;

    public XRGrabInteractable GrabA => ea.grab;
    public XRGrabInteractable GrabB => eb.grab;
    public Transform AnclaA => ea.ancla;
    public Transform AnclaB => eb.ancla;
    public bool EnchufadoA => ea.grab != null && ea.Enchufado;
    public bool EnchufadoB => eb.grab != null && eb.Enchufado;
    public Vector3 SalidaA => ea.Dir;
    public Vector3 SalidaB => eb.Dir;
    public float Largo => clr != null ? clr.cableLength : 0f;
    string textoA, textoB;
    CancellationTokenSource cts, esperaCts;

    static int orden;
    static Material sharedRuntime;

    void Awake()
    {
        clr = GetComponent<CableLineRenderer>();
        lr = GetComponent<LineRenderer>();
    }

    // presupuesto de CPU (CableTurnos) y arranque
    float coste = 0.3f;
    int espera;
    bool asentandose, avisado;

    void OnEnable()
    {
        if (clr == null || clr.anchorA == null || clr.anchorB == null) return;
        ea = Preparar(clr.anchorA); eb = Preparar(clr.anchorB);

        // desfase estable por cable: dos cables vecinos no quedan identicos ni fundidos
        uint h = 2166136261u;
        foreach (char c in name) h = (h ^ c) * 16777619u;
        azar = (h % 1000u) / 1000f;
        holgura = holguraRecogida * (0.75f + 0.6f * azar);

        CrearTubo();
        // en cada activacion: LaptopConsoleLink intercambia las anclas A/B y reactiva el componente
        textoA = TextoEtiqueta(false); textoB = TextoEtiqueta(true);
        tipoListo = false; arrastreA = arrastreB = false; fundido = 1f; ladoRack = 0; enRollo = false; nRollo = 0;
        ColisionConectores.Aplicar(ea.raiz); ColisionConectores.Aplicar(eb.raiz);
        clr.enabled = false;
        if (lr != null) lr.enabled = false;
        tubo.gameObject.SetActive(true);
        Suscribir(ea.grab, true);
        Suscribir(eb.grab, true);
        cts = new CancellationTokenSource();
        _ = Bucle(cts.Token);
    }

    static Extremo Preparar(Transform ancla)
    {
        var e = new Extremo { ancla = ancla };
        e.con = ancla.GetComponentInParent<CableConnector>();
        e.grab = ancla.GetComponentInParent<XRGrabInteractable>();
        e.raiz = e.con != null ? e.con.transform : ancla.parent;
        e.rb = e.raiz != null ? e.raiz.GetComponent<Rigidbody>() : null;
        return e;
    }

    void OnDisable()
    {
        Todos.Remove(this); dibujado = null; SinArrastre(); SinRodeo(); calculando = false; enRollo = false;
        CableRuta.Soltar(this); nOrden = 0; peso = 0f; etqA = etqB = -1f;
        // el hilo de fondo sigue con ese simulador: la proxima vez se usa otro
        if (asentandose && sim != null) { CableSimulador.Todos.Remove(sim); sim = null; asentandose = false; }
        cts?.Cancel(); cts?.Dispose(); cts = null;
        QuitarTope(ref ea); QuitarTope(ref eb);
        Suscribir(ea.grab, false);
        Suscribir(eb.grab, false);
        if (sim != null) CableSimulador.Todos.Remove(sim);
        if (tubo != null) tubo.gameObject.SetActive(false);
        if (clr != null) clr.enabled = true;
        if (lr != null) lr.enabled = true;
    }

    void OnDestroy()
    {
        if (mesh != null) Destroy(mesh);
        if (tubo != null) Destroy(tubo.gameObject);
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void AutoInstalar()
    {
        orden = 0;
        troncales = null;
        if (!autoInstalar) return;
        int k = 0;
        foreach (var c in FindObjectsByType<CableLineRenderer>(FindObjectsInactive.Include))
            if (c.GetComponent<CableTubular>() == null) { c.gameObject.AddComponent<CableTubular>(); k++; }
        if (k > 0) Debug.Log($"[CableTubular] auto-instalado en {k} cable(s) (REDES-VR > Modelos > M2 Cables > 1 los deja en la escena).");
    }

    // ------------------------------------------------------------------ tipo / material
    public TipoCable TipoEfectivo()
    {
        if (tipo != TipoCable.Auto) return tipo;
        var c = clr != null ? clr : GetComponent<CableLineRenderer>();
        var cc = c != null && c.anchorA != null ? c.anchorA.GetComponentInParent<CableConnector>() : null;
        if ((cc != null && cc.IsConsole) || name.IndexOf("Consol", StringComparison.OrdinalIgnoreCase) >= 0) return TipoCable.Consola;
        if (cc != null && cc.cableId != null)
        {
            if (Array.IndexOf(Troncales(), cc.cableId) >= 0) return TipoCable.Troncal;
            if (cc.cableId.IndexOf("_RK", StringComparison.OrdinalIgnoreCase) >= 0) return TipoCable.PatchCord;
            foreach (var r in cc.GetComponentsInChildren<Renderer>(true))
                if (r.sharedMaterial != null && r.sharedMaterial.name.IndexOf("Naranja", StringComparison.OrdinalIgnoreCase) >= 0)
                    return TipoCable.PatchCord;
        }
        return TipoCable.Red;
    }

    /// <summary>Texto de la etiqueta: "PC01-A", "RK05-B", "CON PC01-A"...</summary>
    public string TextoEtiqueta(bool extremoB)
    {
        var c = clr != null ? clr : GetComponent<CableLineRenderer>();
        var an = c == null ? null : extremoB ? c.anchorB : c.anchorA;
        var cc = an != null ? an.GetComponentInParent<CableConnector>() : null;
        string id = cc != null && !string.IsNullOrEmpty(cc.cableId) ? cc.cableId : name.Replace("Cable_", "");
        string fin = cc != null && !string.IsNullOrEmpty(cc.endpoint) ? cc.endpoint : extremoB ? "B" : "A";
        id = id.Replace("Aula_", "").Replace("DC_", "").Replace("Consola_", "CON ").Replace("Consola", "CON").Replace('_', '-').ToUpperInvariant();
        if (id.Length > 10) id = id.Substring(0, 10);
        return id + "-" + fin;
    }

    // Si no hay material asignado: bandas de color sin letras (no se dibujan etiquetas).
    static Material MaterialRuntime()
    {
        if (sharedRuntime != null) return sharedRuntime;
        var t = new Texture2D(1, 1024, TextureFormat.RGBA32, false) { name = "Cable_Runtime", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Point };
        Color[] cs = { ColorRed, ColorPatch, ColorConsola, ColorTroncal };
        var px = new Color[1024];
        for (int y = 0; y < 1024; y++) px[y] = y < 640 ? cs[y / 160] : new Color(0.92f, 0.92f, 0.92f);
        t.SetPixels(px);
        t.Apply(false, false);
        sharedRuntime = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = "Cable_Tubular (runtime)", enableInstancing = true };
        sharedRuntime.SetTexture("_BaseMap", t);
        sharedRuntime.SetColor("_BaseColor", Color.white);
        sharedRuntime.SetFloat("_Metallic", 0f);
        sharedRuntime.SetFloat("_Smoothness", 0.45f);
        return sharedRuntime;
    }

    static Material MaterialDeOtro()
    {
        foreach (var t in FindObjectsByType<CableTubular>(FindObjectsInactive.Include))
            if (t.material != null) return t.material;
        return null;
    }

    void CrearTubo()
    {
        if (tubo != null) return;
        var go = new GameObject("Tubo") { hideFlags = HideFlags.DontSave };
        tubo = go.transform;
        tubo.SetParent(transform, false);
        mesh = new Mesh { name = "Tubo_" + name };
        mesh.MarkDynamic();
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        mr = go.AddComponent<MeshRenderer>();
        var m = material != null ? material : MaterialDeOtro();
        if (m == null) { m = MaterialRuntime(); etiquetas = false; }
        mr.sharedMaterial = m;
        mr.shadowCastingMode = ShadowCastingMode.Off;
        mr.receiveShadows = true;
        mr.lightProbeUsage = LightProbeUsage.BlendProbes;
        mr.reflectionProbeUsage = ReflectionProbeUsage.BlendProbes;
        mr.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
    }

    // ------------------------------------------------------------------ eventos
    void Suscribir(XRGrabInteractable g, bool on)
    {
        if (g == null) return;
        if (on) { g.selectEntered.AddListener(OnSelect); g.selectExited.AddListener(OnDeselect); }
        else { g.selectEntered.RemoveListener(OnSelect); g.selectExited.RemoveListener(OnDeselect); }
    }
    void OnSelect(SelectEnterEventArgs a)
    {
        if (!(a.interactorObject is XRSocketInteractor))
        {
            guardado = false; sinTiron = false;
            ColisionConectores.PermitirEnchufe(a.interactableObject.transform);     // en la mano se puede enchufar
        }
        QuitarTope(ref ea); QuitarTope(ref eb);        // se vuelven a crear si hacen falta
        recorte = 0f;                                   // lo acumulado colgando no vale para la mano
        SinArrastre();
        ColisionConectores.Aplicar(ea.raiz); ColisionConectores.Aplicar(eb.raiz);
        Despertar();
    }
    void OnDeselect(SelectExitEventArgs a)
    {
        QuitarTope(ref ea); QuitarTope(ref eb);
        SinArrastre();
        ColisionConectores.Aplicar(ea.raiz); ColisionConectores.Aplicar(eb.raiz);
        Despertar();
    }

    void Despertar()
    {
        despertar = true;
        esperaCts?.Cancel();
    }

    static bool EnMano(XRGrabInteractable g)
    {
        if (g == null || !g.isSelected) return false;
        foreach (var i in g.interactorsSelecting) if (!(i is XRSocketInteractor)) return true;
        return false;
    }
    static bool EnSocket(XRGrabInteractable g)
    {
        if (g == null || !g.isSelected) return false;
        foreach (var i in g.interactorsSelecting) if (i is XRSocketInteractor) return true;
        return false;
    }

    bool SeMovieron(float umbral)
    {
        float u2 = umbral * umbral;
        return (ea.ancla.position - ea.ultima).sqrMagnitude > u2 || (eb.ancla.position - eb.ultima).sqrMagnitude > u2;
    }
    void GuardarExtremos() { ea.ultima = ea.ancla.position; eb.ultima = eb.ancla.position; }

    // Largo que se dibuja/simula ahora: el real. Solo los cables cortos recogen el sobrante cuando
    // estan enchufados por los dos lados o guardados sin usar (nunca cambia por caminar).
    float LargoVisible()
    {
        float L = clr.cableLength;
        if (L > 4.05f || holguraRecogida <= 0f || EnMano(ea.grab) || EnMano(eb.grab)) return L;
        bool a = ea.Enchufado, b = eb.Enchufado;
        if (!((a && b) || (guardado && !a && !b))) return L;
        // cuerda + las dos vueltas para salir del conector y mirar al otro extremo + sobrante visible
        Vector3 d = eb.ancla.position - ea.ancla.position;
        float giros = (Vector3.Angle(ea.Dir, d) + Vector3.Angle(eb.Dir, -d)) * Mathf.Deg2Rad;
        return Mathf.Min(L, d.magnitude + giros * radioCurvatura + Mathf.Max(0.05f, holgura));
    }

    // ------------------------------------------------------------------ bucle async
    async Awaitable Bucle(CancellationToken ct)
    {
        while (true)
        {
            try { await Vida(ct); return; }
            catch (OperationCanceledException) { return; }
            catch (Exception e)
            {
                // un error no congela el cable: se anota una vez y ese cable empieza de nuevo
                if (!avisado) { avisado = true; Debug.LogException(e); }
                try
                {
                    await Awaitable.MainThreadAsync();
                    await Awaitable.WaitForSecondsAsync(1f, ct);
                    Rehacer();
                }
                catch (OperationCanceledException) { return; }
                catch (Exception) { }
            }
        }
    }

    void Rehacer()
    {
        QuitarTope(ref ea); QuitarTope(ref eb); SinArrastre(); SinRodeo();
        calculando = false; enRollo = false; asentandose = false;
        CableRuta.Soltar(this); nOrden = 0; peso = 0f; etqA = etqB = -1f; fundido = 1f; ladoRack = 0;
        if (sim != null) { CableSimulador.Todos.Remove(sim); sim = null; }
    }

    async Awaitable Vida(CancellationToken ct)
    {
        bool primera = sim == null && !sinEspera;
        if (sinEspera) await Awaitable.NextFrameAsync(ct);
        else if (!primera) await Awaitable.WaitForSecondsAsync(0.1f + 0.08f * (orden++ % 40), ct);
        else
        {
            // los puertos toman sus conectores y los sueltos terminan de apoyarse; el cable aun no se ve
            await Awaitable.WaitForSecondsAsync(0.25f + 0.01f * (orden++ % 40), ct);
            GuardarExtremos();
            for (int k = 0; k < 15; k++)
            {
                await Awaitable.WaitForSecondsAsync(0.1f, ct);
                bool quietos = !SeMovieron(0.002f);
                GuardarExtremos();
                if (quietos) break;
            }
            ColisionConectores.TrasElArranque();
            ColisionConectores.Aplicar(ea.raiz); ColisionConectores.Aplicar(eb.raiz);
        }
        despertar = false;
        GuardarExtremos();
        if (Inicializar(primera)) await Asentar(ct);
        if (!primera) await Activo(ct, true);
        while (true)
        {
            if (!despertar && !SeMovieron(0.001f) && !FaltaOrden()) { await EsperarSondeo(ct); continue; }
            despertar = false;
            await Activo(ct, false);
        }
    }

    // El asiento inicial se calcula en otro hilo (el simulador es matematica pura) y se muestra ya quieto.
    async Awaitable Asentar(CancellationToken ct)
    {
        var s = sim;
        float largo = Entradas(out Vector3 a, out Vector3 da, out Vector3 b, out Vector3 db, out _, out _, out _);
        s.solidos = new List<CableSimulador.Solido>(ObstaculosCables.Solidos());
        s.Iniciar(a, da, b, db, largo, Paso(a, b));
        asentandose = true;
        Exception fallo = null;
        await Awaitable.BackgroundThreadAsync();
        try { s.Asentar(); }
        catch (Exception e) { fallo = e; }
        await Awaitable.MainThreadAsync();
        ct.ThrowIfCancellationRequested();
        asentandose = false;
        // si el asiento falla, se muestra la forma inicial en vez de quedarse sin cable
        if (fallo != null) { Debug.LogException(fallo); s.Iniciar(a, da, b, db, largo, null); }
        s.solidos = ObstaculosCables.Solidos();
        if (!CableSimulador.Todos.Contains(s)) CableSimulador.Todos.Add(s);
        Dibujar(0f, 0);
    }

    async Awaitable EsperarSondeo(CancellationToken ct)
    {
        esperaCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try { await Awaitable.WaitForSecondsAsync(sondeoSegundos, esperaCts.Token); }
        catch (OperationCanceledException) { if (ct.IsCancellationRequested) throw; }
        finally { esperaCts.Dispose(); esperaCts = null; }
    }

    // true si falta calcular el asiento (Asentar).
    bool Inicializar(bool asentar)
    {
        malla ??= new CableMalla();
        armado ??= new Vector3[800]; rutaAntes ??= new Vector3[800]; rutaDibujo ??= new Vector3[800];
        if (sim == null) sim = new CableSimulador();
        sim.radio = radio; sim.radioMin = radioCurvatura; sim.rigidez = rigidez; sim.rozamiento = rozamiento;
        sim.amortiguacion = 44f * amortiguacion; sim.fase = azar;
        sim.usarPiso = true; sim.pisoY = clr.useFloor ? clr.floorY : 0f;
        sim.gravedad = Physics.gravity;
        Acotar();
        Reiniciar();
        if (Ordenar()) { peso = 1f; DibujarOrden(); Registrar(); return false; }
        // rollo guardado (consola): se dibuja como siempre hasta que alguien lo toca
        if (Guardado())
        {
            clr.BuildPath(claves);
            rollo ??= new Vector3[800];
            nRollo = Mathf.Min(claves.Count, 800);
            claves.CopyTo(0, rollo, 0, nRollo);
            enRollo = true;
            ConstruirMalla(rollo, nRollo, 1);
        }
        else if (asentar) return true;
        else Dibujar(0f, 0);
        Registrar();
        return false;
    }

    void Registrar() { if (!CableSimulador.Todos.Contains(sim)) CableSimulador.Todos.Add(sim); }

    bool Guardado() => guardado && clr.coilDistance > 0f && !ea.Enchufado && !eb.Enchufado && !EnMano(ea.grab) && !EnMano(eb.grab) &&
                       Vector3.Distance(ea.ancla.position, eb.ancla.position) < clr.coilDistance;

    // ------------------------------------------------------------------ paredes, puertas y rodeos
    void Acotar()
    {
        Vector3 a = ea.ancla.position, b = eb.ancla.position;
        salaA = Recintos.SalaDe(a); salaB = Recintos.SalaDe(b);
        sim.acotar = salaA >= 0 && salaB >= 0;
        sim.solidos = ObstaculosCables.Solidos();
    }

    // Puntos por los que debe pasar la forma inicial: borde de la mesa (laptop) o las puertas / esquinas.
    List<Vector3> Paso(Vector3 a, Vector3 b)
    {
        paso.Clear();
        var vias = clr.viaNearA;
        if (vias != null && vias.Length > 0 && vias[0] != null && Vector3.Distance(a, vias[0].position) < clr.viaRadius)
        { foreach (var v in vias) if (v != null) paso.Add(v.position); }
        else if (salaA >= 0 && salaB >= 0 && salaA != salaB)
        {
            var camino = new List<Vector3>(48); var esq = new List<Vector3>(32);
            var cajas = ObstaculosCables.Cajas();
            float piso = clr.useFloor ? clr.floorY : 0f;
            if (RutaCables.Calcular(cajas, a, ea.Dir, b, eb.Dir, clr.cableLength, piso, camino, esq) >= 0f)
                foreach (var q in esq) paso.Add(new Vector3(q.x, piso + radio, q.z));
        }
        return paso;
    }

    void Reiniciar()
    {
        Vector3 a = ea.ancla.position, b = eb.ancla.position;
        sim.Iniciar(a, ea.Dir, b, eb.Dir, LargoVisible(), Paso(a, b));
    }

    // Hace falta rodear? Salas distintas, o la recta entre los dos extremos (ya asomados) atraviesa algo.
    bool NecesitaRodeo()
    {
        if (salaA < 0 || salaB < 0) return false;
        if (salaA != salaB) return true;
        if (EnRack) return false;
        Vector3 a = ea.ancla.position, b = eb.ancla.position;
        if ((a - b).sqrMagnitude < RodeoMinimo * RodeoMinimo || clr.cableLength < RodeoMinimo * 2f) return false;
        var cajas = ObstaculosCables.Cajas();
        Vector3 pa = ea.Enchufado ? RutaCables.Asomar(cajas, a, ea.Dir) : a, pb = eb.Enchufado ? RutaCables.Asomar(cajas, b, eb.Dir) : b;
        return RutaCables.Cruza(cajas, pa, pb, enRodeo ? -0.02f : 0.02f);
    }

    void SinRodeo() { enRodeo = false; hayRuta = false; libreDesde = -1f; }

    // El camino se calcula en un hilo de fondo, solo cuando un extremo cambia de sitio.
    async Awaitable CalcularRodeo(CancellationToken ct)
    {
        calculando = true;
        try
        {
            Vector3 a = ea.ancla.position, b = eb.ancla.position, da = ea.Dir, db = eb.Dir;
            float largo = clr.cableLength, piso = clr.useFloor ? clr.floorY : 0f;
            var cajas = new List<Bounds>(ObstaculosCables.Cajas());
            var camino = new List<Vector3>(48); var esq = new List<Vector3>(32);
            await Awaitable.BackgroundThreadAsync();
            float tenso = RutaCables.Calcular(cajas, a, da, b, db, largo, piso, camino, esq);
            await Awaitable.MainThreadAsync();
            ct.ThrowIfCancellationRequested();
            proximaRuta = Time.time + 0.2f;
            rodeoA = a; rodeoB = b;
            if (!enRodeo || tenso < 0f) return;
            hayRuta = true; tensoRodeo = tenso; esquinas = esq;
            if (ea.Enchufado && eb.Enchufado && FaltaCable > 0f) AvisarCorto(FaltaCable);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { await Awaitable.MainThreadAsync(); Debug.LogException(e); }
        finally { calculando = false; }
    }

    // Aviso flotante: la ruta real no cabe en este cable.
    float proximoAviso;
    void AvisarCorto(float falta)
    {
        if (Time.time < proximoAviso) return;
        proximoAviso = Time.time + 20f;
        Debug.LogWarning($"[Cables] {name}: rodeando los muebles faltan {falta:0.0} m de cable.");
        var go = new GameObject("Aviso_CableCorto");
        var texto = go.AddComponent<TMPro.TextMeshPro>();
        texto.text = $"Cable corto: faltan {falta:0.0} m\nUsa uno mas largo o acerca los equipos";
        texto.fontSize = 0.35f; texto.alignment = TMPro.TextAlignmentOptions.Center;
        texto.color = new Color(1f, 0.55f, 0.1f);
        texto.rectTransform.sizeDelta = new Vector2(0.8f, 0.2f);
        var cam = Camera.main;
        Vector3 p = (cam != null && (eb.ancla.position - cam.transform.position).sqrMagnitude < (ea.ancla.position - cam.transform.position).sqrMagnitude
                        ? eb.ancla.position + eb.Dir * 0.15f : ea.ancla.position + ea.Dir * 0.15f) + Vector3.up * 0.18f;
        go.transform.position = p;
        if (cam != null) go.transform.rotation = Quaternion.LookRotation(p - cam.transform.position);
        AudioSource.PlayClipAtPoint(CableConnector.ClipRechazo, p, 0.7f);
        Destroy(go, 7f);
    }

    // Cable tenso alrededor de una esquina con el otro extremo enchufado: el de la mano topa contra ella.
    // Los extremos libres se arrastran siguiendo al propio cable (que ya dobla por donde paso).
    bool TensionRodeo()
    {
        if (sinTiron || esquinas.Count == 0 || !hayRuta) return false;
        bool ha = EnMano(ea.grab), hb = EnMano(eb.grab);
        if (ha && eb.Enchufado) { QuitarTope(ref eb); TopeEsquina(ref ea, rodeoA, false); return true; }
        if (hb && ea.Enchufado) { QuitarTope(ref ea); TopeEsquina(ref eb, rodeoB, true); return true; }
        return false;
    }

    void TopeEsquina(ref Extremo e, Vector3 origen, bool desdeB)
    {
        // la primera esquina que no sea el propio extremo
        int n = esquinas.Count;
        Vector3 pivote = esquinas[desdeB ? 0 : n - 1];
        for (int k = 0; k < n; k++)
        {
            Vector3 q = esquinas[desdeB ? n - 1 - k : k];
            if ((q.x - origen.x) * (q.x - origen.x) + (q.z - origen.z) * (q.z - origen.z) > 0.04f) { pivote = q; break; }
        }
        float resto = tensoRodeo - Vector3.Distance(origen, pivote);
        Tope(ref e, pivote, default, 0.99f * clr.cableLength - resto);
        Sentir(ref e);
    }

    // Enganchado detras de un rack o una esquina: el cable se estira de mas. Se guia suavemente a una forma libre.
    void RevisarAtasco(float largo, float dt)
    {
        float cuerda = Vector3.Distance(ea.ancla.position, eb.ancla.position);
        if (!sim.Guiando && cuerda < 0.9f * largo && sim.Longitud() > AtascoEstira * largo + 0.03f && FaltaCable <= 0f) atasco += dt;
        else atasco = 0f;
        if (atasco < AtascoSegundos || Time.time < proximoRescate) return;
        atasco = 0f; proximoRescate = Time.time + 3f;
        sim.Guiar(Paso(ea.ancla.position, eb.ancla.position));
    }

    // ------------------------------------------------------------------ M3: orden en el rack
    // true si los dos extremos estan enchufados en el mismo rack y el cable alcanza.
    bool Ordenar()
    {
        if (!ea.Enchufado || !eb.Enchufado || EnMano(ea.grab) || EnMano(eb.grab)) return false;
        Vector3 a = ea.ancla.position, b = eb.ancla.position, da = ea.Dir, db = eb.Dir;
        intentado = true; ordenA = a; ordenB = b;
        var rack = CableRuta.Buscar(a, da, b, db);
        if (rack == null) return OrdenarCostado(a, da, b, db);
        orden3 ??= new Vector3[800];
        if (!rack.Trazar(this, a, da, b, db, CableSimulador.Dentro, clr.cableLength, orden3, out int n, out float l, out float dA, out float dB)) return false;
        nOrden = n; largoOrden = l; etqA = dA; etqB = dB;
        return true;
    }

    // Cable largo entre puertos de racks sin organizador comun: sale, corre al costado del rack, baja
    // pegado a el y el sobrante queda en el piso por delante. No tapa los puertos de debajo.
    bool OrdenarCostado(Vector3 a, Vector3 da, Vector3 b, Vector3 db)
    {
        // rack con puerta: nada por fuera de el (la puerta tiene que cerrar)
        if (CableRuta.ConPuerta(a, da) != null || CableRuta.ConPuerta(b, db) != null) return false;
        float L = clr.cableLength;
        if (L <= 3.05f || Mathf.Abs(da.y) > 0.35f || Mathf.Abs(db.y) > 0.35f) return false;
        claves.Clear();
        if (!Costado(a, da, claves)) return false;
        int na = claves.Count;
        paso.Clear();
        if (!Costado(b, db, paso)) return false;
        // en el piso, el sobrante va por delante de los dos racks
        Vector3 medio = (claves[na - 1] + paso[paso.Count - 1]) * 0.5f, frente = da + db;
        frente.y = 0f;
        if (frente.sqrMagnitude < 0.1f) frente = da;
        medio += frente.normalized * 0.28f;
        claves.Add(medio);
        for (int i = paso.Count - 1; i >= 0; i--) claves.Add(paso[i]);
        float recorrido = 0f;
        for (int i = 1; i < claves.Count; i++) recorrido += Vector3.Distance(claves[i - 1], claves[i]);
        if (recorrido > L - 0.05f) return false;
        orden3 ??= new Vector3[800];
        sim.solidos = ObstaculosCables.Solidos();
        nOrden = sim.Trazar(claves, na - 1, L, orden3);
        largoOrden = L; etqA = etqB = -1f;
        return true;
    }

    bool Costado(Vector3 p, Vector3 d, List<Vector3> claves)
    {
        d.y = 0f; d.Normalize();
        Vector3 dentro = p - d * 0.04f;
        var cajas = ObstaculosCables.Cajas();
        for (int i = 0; i < cajas.Count; i++)
        {
            var c = cajas[i];
            if (c.size.y < 1.2f || c.size.x > 1.4f || c.size.z > 1.4f || !c.Contains(dentro)) continue;
            Vector3 lat = Vector3.Cross(Vector3.up, d), r = p - c.center, e = c.extents;
            float medioAncho = Mathf.Abs(lat.x) * e.x + Mathf.Abs(lat.z) * e.z, fondo = Mathf.Abs(d.x) * e.x + Mathf.Abs(d.z) * e.z;
            float x = Vector3.Dot(r, lat);
            float lado = x >= 0f ? 1f : -1f;
            float sale = Mathf.Max(0.03f, fondo - Vector3.Dot(r, d) + 0.015f);
            Vector3 q = p + d * sale;
            Vector3 bajo = q - Vector3.up * 0.018f;
            Vector3 borde = bajo + lat * (lado * Mathf.Max(0f, medioAncho - lado * x));
            Vector3 piso = borde + d * 0.01f;
            piso.y = sim.pisoY + radio;
            claves.Add(p - d * CableSimulador.Dentro);
            claves.Add(p + d * 0.025f);
            claves.Add(q); claves.Add(bajo); claves.Add(borde);
            claves.Add(piso + Vector3.up * 0.06f);
            claves.Add(piso + d * 0.07f);
            return true;
        }
        return false;
    }

    // Deja las particulas sobre la ruta: los demas cables chocan con lo que se ve.
    void SembrarOrden() => sim.Sembrar(orden3, nOrden, largoOrden, ea.ancla.position, ea.Dir, eb.ancla.position, eb.Dir);

    // Dormido con los dos extremos enchufados en un rack y sin terminar de ordenar: se reintenta una vez por posicion.
    bool FaltaOrden()
    {
        if (!ea.Enchufado || !eb.Enchufado) return false;
        if (nOrden > 0) return peso < 1f;
        Vector3 a = ea.ancla.position, b = eb.ancla.position;
        if (intentado && (a - ordenA).sqrMagnitude <= 1e-6f && (b - ordenB).sqrMagnitude <= 1e-6f) return false;
        return CableRuta.Buscar(a, ea.Dir, b, eb.Dir) != null;
    }

    /// <summary>Los dos extremos enchufados en el mismo rack: no estorba a la puerta aunque no se haya ordenado.</summary>
    public bool EnRack
    {
        get
        {
            if (ea.ancla == null || eb.ancla == null || !ea.Enchufado || !eb.Enchufado) return false;
            foreach (var r in CableRuta.Todas) if (r.Contiene(ea.ancla.position) && r.Contiene(eb.ancla.position)) return true;
            return false;
        }
    }

    /// <summary>Enchufado en un rack pero sin ordenar (para el registro).</summary>
    public bool SinOrdenar => EnRack && !(nOrden > 0 && peso >= 1f);

    public string Diagnostico() =>
        $"{name}: nOrden={nOrden} peso={peso:0.00} intentado={intentado} activo={Simulando} despertar={despertar} " +
        $"A={ea.ancla.position.ToString("F4")} dirA={ea.Dir.ToString("F3")} B={eb.ancla.position.ToString("F4")} dirB={eb.Dir.ToString("F3")} " +
        $"ordenA={ordenA.ToString("F4")} ordenB={ordenB.ToString("F4")} largo={(clr != null ? clr.cableLength : 0f):0.00} " +
        $"rack={(CableRuta.Buscar(ea.ancla.position, ea.Dir, eb.ancla.position, eb.Dir) != null)}";

    void DibujarOrden() { SembrarOrden(); ConstruirMalla(orden3, nOrden, 1); }

    void Desordenar()
    {
        if (nOrden == 0) return;
        CableRuta.Soltar(this); nOrden = 0; etqA = etqB = -1f;
    }

    // Mezcla visual ruta <-> fisica: sin salto al enchufar ni al agarrar.
    void ConstruirMezcla()
    {
        ordenN ??= new Vector3[CableSimulador.MaxParticulas];
        mezcla ??= new Vector3[CableSimulador.MaxParticulas];
        int n = sim.N;
        sim.Repartir(orden3, nOrden, ordenN);
        Vector3 da = ea.ancla.position - ordenA, db = eb.ancla.position - ordenB;
        float k = peso * peso * (3f - 2f * peso);
        for (int i = 0; i < n; i++) mezcla[i] = Vector3.Lerp(sim.x[i], ordenN[i] + Vector3.Lerp(da, db, i / (float)(n - 1)), k);
        ConstruirMalla(mezcla, n);
    }

    async Awaitable Activo(CancellationToken ct, bool arranque)
    {
        Simulando = true; Activos++;
        espera = 0;
        if (sim != null) { sim.Activo = true; sim.Despertar(); }
        try
        {
            float quieto = 0f;
            bool primero = !arranque;
            while (true)
            {
                await Awaitable.NextFrameAsync(ct);
                bool mano = EnMano(ea.grab) || EnMano(eb.grab);
                bool mov = SeMovieron(0.0005f);
                // presupuesto por fotograma: la mano primero; los demas por turnos
                int prioridad = mano || arrastreA || arrastreB ? 0 : mov || despertar ? 1 : 2;
                if (!CableTurnos.Turno(prioridad, coste, ref espera)) continue;
                long inicio = System.Diagnostics.Stopwatch.GetTimestamp();
                // salto brusco (Respawn, Autoprueba): no se tira de nadie
                bool teletransporte = SeMovieron(primero ? 1.2f : 0.6f);
                primero = false;
                GuardarExtremos();
                float dt = Time.deltaTime;

                if (enRollo)
                {
                    if (!mano && !teletransporte && Guardado())
                    {
                        if (mov) { claves.Clear(); clr.BuildPath(claves); nRollo = Mathf.Min(claves.Count, 800); claves.CopyTo(0, rollo, 0, nRollo); ConstruirMalla(rollo, nRollo, 1); }
                        break;
                    }
                    enRollo = false; Reiniciar(); Fundir();
                }

                // M3: al agarrar (o soltar del puerto) se vuelve a la fisica; con los dos enchufados, a la ruta
                bool puedeOrden = ea.Enchufado && eb.Enchufado && !mano;
                if (!puedeOrden) intentado = false;
                if (puedeOrden && (!intentado || (ea.ancla.position - ordenA).sqrMagnitude > 1e-6f || (eb.ancla.position - ordenB).sqrMagnitude > 1e-6f))
                    if (!Ordenar()) Desordenar();
                if (!puedeOrden && teletransporte) { Desordenar(); peso = 0f; }
                if (nOrden > 0)
                    peso = Mathf.MoveTowards(peso, puedeOrden ? 1f : 0f, dt / TiempoMezcla);

                if (nOrden == 0 || !puedeOrden)
                {
                    Acotar();
                    if (NecesitaRodeo()) { enRodeo = true; libreDesde = -1f; }
                    else if (enRodeo)
                    {
                        // un instante libre antes de dejar el rodeo (la mano puede rozar una esquina)
                        if (libreDesde < 0f) libreDesde = Time.time;
                        if (!mano || Time.time - libreDesde > 0.3f) { SinRodeo(); QuitarTope(ref ea); QuitarTope(ref eb); }
                    }
                }
                else if (enRodeo) SinRodeo();

                if (enRodeo)
                {
                    Vector3 a = ea.ancla.position, b = eb.ancla.position;
                    if (!calculando && Time.time >= proximaRuta && (!hayRuta || (a - rodeoA).sqrMagnitude > 0.0025f || (b - rodeoB).sqrMagnitude > 0.0025f))
                        _ = CalcularRodeo(ct);
                }

                if (puedeOrden && nOrden > 0 && peso >= 1f)
                {
                    QuitarTope(ref ea); QuitarTope(ref eb);
                    DibujarOrden();
                }
                else
                {
                    if (teletransporte) { QuitarTope(ref ea); QuitarTope(ref eb); if (!mano) sinTiron = true; }
                    if (mov || mano) sim.Despertar();
                    // si este cable solo ya se come medio presupuesto, menos barridos mientras se mueve
                    bool caro = coste > (sim.ligero ? 0.2f : 0.5f) * CableTurnos.PresupuestoMs;
                    sim.ligero = caro && (mano || mov || sim.VelMax > 0.1f);
                    RevisarArrastre();
                    float largo = Dibujar(dt, mov || mano ? 1 : 0);
                    if (arrastreA) Seguir(ref ea, 0, 1);
                    if (arrastreB) Seguir(ref eb, sim.N - 1, -1);
                    if (arrastreA || arrastreB) GuardarExtremos();
                    if (tirar && !teletransporte)
                    {
                        if (!(enRodeo && tensoRodeo > 0.99f * clr.cableLength && TensionRodeo())) Tension();
                    }
                    // solo en reposo y sin conectores sueltos (un suelto se arrastra; no hay nada enganchado que rescatar)
                    if (nOrden == 0 && !mov && !ea.Libre && !eb.Libre) RevisarAtasco(largo, dt);
                    else atasco = 0f;
                }

                if (mano || mov || despertar) { quieto = 0f; despertar = false; }
                else quieto += dt;
                float ms = (System.Diagnostics.Stopwatch.GetTimestamp() - inicio) * 1000f / System.Diagnostics.Stopwatch.Frequency;
                coste = Mathf.Max(ms, coste * 0.8f + ms * 0.2f);
                CableTurnos.Gastar(prioridad, ms);
                bool asentado = fundido >= 1f && (nOrden > 0 ? peso >= 1f : sim.Dormido);
                if (!mano && quieto >= reposoSegundos && asentado && !calculando) break;
                // tope de seguridad: con los dos enchufados se queda quieto en poco tiempo
                if (!mano && quieto >= (ea.Enchufado && eb.Enchufado ? 2.5f : 5f) && !calculando) break;
            }
        }
        finally { Simulando = false; Activos--; if (sim != null) sim.Activo = false; }
    }

    // ------------------------------------------------------------------ tension
    // Extremo en la mano o colgando contra un extremo fijo: un tope (ConfigurableJoint) limita la distancia;
    // nunca se pone en el conector enchufado ni le transmite fuerza. Extremo libre contra la mano: se arrastra.
    void Tension()
    {
        if (sinTiron) { QuitarTope(ref ea); QuitarTope(ref eb); return; }
        float L = clr.cableLength;
        bool ha = EnMano(ea.grab), hb = EnMano(eb.grab);

        // realimentacion: si lo dibujado supera el largo (vueltas, bordes), el tope se acorta
        if (ea.tope != null || eb.tope != null || Vector3.Distance(ea.ancla.position, eb.ancla.position) > 0.7f * L)
        {
            float sobra = sim.Longitud() - 1.01f * L;
            recorte = Mathf.Clamp(recorte + sobra * (sobra > 0f ? 60f : 4f) * Time.deltaTime, 0f, 0.25f * L);
        }
        else recorte = 0f;
        float giro = Giro(ea.Dir, eb.ancla.position - ea.ancla.position) + Giro(eb.Dir, ea.ancla.position - eb.ancla.position);
        float maximo = 0.99f * L - radioCurvatura * giro - recorte;

        if (ha && hb) { QuitarTope(ref eb); Tope(ref ea, eb.ancla.position, eb, maximo); Sentir(ref ea); Sentir(ref eb); return; }
        if (ha && eb.Enchufado) { QuitarTope(ref eb); Tope(ref ea, eb.ancla.position, default, maximo); Sentir(ref ea); return; }
        if (hb && ea.Enchufado) { QuitarTope(ref ea); Tope(ref eb, ea.ancla.position, default, maximo); Sentir(ref eb); return; }
        if (ha) { QuitarTope(ref ea); QuitarTope(ref eb); Sentir(ref ea); return; }     // el suelto: RevisarArrastre
        if (hb) { QuitarTope(ref ea); QuitarTope(ref eb); Sentir(ref eb); return; }
        if (ea.Libre && eb.Enchufado) { Colgar(ref ea, false, eb, L); return; }
        if (eb.Libre && ea.Enchufado) { Colgar(ref eb, true, ea, L); return; }
        QuitarTope(ref ea); QuitarTope(ref eb);
        Arrastrar(ref ea, false); Arrastrar(ref eb, true);
    }

    // Un extremo en la mano y el otro suelto: cuando el cable se tensa, el suelto deja de estar clavado,
    // va detras de la cuerda (sin estirarla ni engancharse en los marcos) y el conector lo sigue.
    void RevisarArrastre()
    {
        bool ha = EnMano(ea.grab), hb = EnMano(eb.grab);
        if (arrastreA && (!hb || !ea.Libre)) Parar(ref ea, ref arrastreA);
        if (arrastreB && (!ha || !eb.Libre)) Parar(ref eb, ref arrastreB);
        if (!arrastreA && !arrastreB && sim.N > 1 && (ha && eb.Libre || hb && ea.Libre))
        {
            float L = clr.cableLength;
            if (Vector3.Distance(ea.ancla.position, eb.ancla.position) > 0.95f * L ||
                sim.LargoActual >= 0.99f * L && sim.Longitud() > 1.012f * L)
            {
                if (ha) arrastreB = true; else arrastreA = true;
                // lo lleva el cable: ningun puerto lo toma al pasar
                ColisionConectores.SoloMano(ha ? eb.raiz : ea.raiz);
            }
        }
        sim.sueltoA = arrastreA; sim.sueltoB = arrastreB;
    }

    static void Parar(ref Extremo e, ref bool arrastre)
    {
        arrastre = false;
        if (e.rb != null && !e.rb.isKinematic) { e.rb.linearVelocity = Vector3.zero; e.rb.angularVelocity = Vector3.zero; }
    }

    void SinArrastre()
    {
        if (arrastreA) Parar(ref ea, ref arrastreA);
        if (arrastreB) Parar(ref eb, ref arrastreB);
        if (sim != null) sim.sueltoA = sim.sueltoB = false;
    }

    // Pone el conector en la punta del cable, con la bota mirando hacia el.
    void Seguir(ref Extremo e, int i, int paso)
    {
        Vector3 punta = sim.x[i], hacia = sim.x[i + 3 * paso] - punta;
        var t = e.raiz;
        Quaternion rot = t.rotation;
        if (hacia.sqrMagnitude > 1e-6f) rot = Quaternion.Slerp(rot, Quaternion.FromToRotation(e.Dir, hacia.normalized) * rot, 0.25f);
        Vector3 desfase = rot * (Quaternion.Inverse(t.rotation) * (e.ancla.position - t.position));
        Vector3 pos = punta - desfase;
        pos.y = Mathf.Max(pos.y, sim.pisoY + 0.008f);
        t.SetPositionAndRotation(pos, rot);
        e.rb.position = pos; e.rb.rotation = rot;
        e.rb.linearVelocity = Vector3.zero; e.rb.angularVelocity = Vector3.zero;
    }

    // Cuanto cable gasta girar desde la salida del conector hacia el otro extremo (en radios).
    static float Giro(Vector3 dir, Vector3 hacia)
    {
        float t = Vector3.Angle(dir, hacia) * Mathf.Deg2Rad;
        return t - Mathf.Sin(t);
    }

    // Extremo libre con el otro enchufado: cuelga del apoyo mas cercano (borde de mesa) o del puerto.
    void Colgar(ref Extremo e, bool esB, in Extremo fijo, float L)
    {
        if (!e.Libre) { QuitarTope(ref e); return; }
        bool apoyo = sim.Pivote(esB, out var pivote, out float tramoLibre);
        float limite = apoyo ? tramoLibre : 0.99f * L - recorte;
        if (!apoyo) pivote = fijo.ancla.position;
        // se crea en cuanto queda por debajo del apoyo (un tope es una desigualdad: no tira si hay holgura)
        bool sinApoyo = e.ancla.position.y < pivote.y - 0.03f;
        // el cable apoyado aguanta por rozamiento: el tramo colgante no se alarga de golpe
        // y con histeresis: los apoyos parpadean de una particula a otra y eso daria sacudidas
        if (e.tope != null)
        {
            if ((pivote - e.tope.connectedAnchor).sqrMagnitude < 0.04f * 0.04f) { pivote = e.tope.connectedAnchor; limite = e.tope.linearLimit.limit; }
            else limite = Mathf.Min(limite, e.tope.linearLimit.limit + 0.05f * Time.deltaTime);
        }
        Tope(ref e, pivote, default, limite, sinApoyo);
        if (e.tope == null) return;
        // balanceo que se apaga en ~1 s y conector orientado por el cable (par acotado)
        float dt = Mathf.Min(Time.deltaTime, 0.03f);
        e.rb.AddForce(e.rb.linearVelocity * (-2.5f * dt), ForceMode.VelocityChange);
        Vector3 cable = sim.DireccionTiron(esB, e.ancla.position);
        Vector3 par = Vector3.ClampMagnitude(Vector3.Cross(e.Dir, cable) * 60f - e.rb.angularVelocity * 8f, 60f);
        e.rb.AddTorque(par * dt, ForceMode.VelocityChange);
    }

    // Crea / mueve / quita el tope segun la tension. 'otro' con rb = el otro extremo tambien esta en una mano.
    void Tope(ref Extremo e, Vector3 pivote, in Extremo otro, float limite, bool colgando = false)
    {
        limite = Mathf.Max(0.05f, limite);
        if (e.rb == null || e.rb.isKinematic) { QuitarTope(ref e); return; }
        float d = Vector3.Distance(e.ancla.position, pivote);
        if (e.tope == null && d < limite - 0.025f && !colgando) return;
        // colgando: nunca se exige corregir mas de 1,5 cm de golpe (el apoyo cambia y PhysX daria un latigazo)
        if (!EnMano(e.grab)) limite = Mathf.Max(limite, d - 0.015f);
        if (e.tope == null)
        {
            if (d > limite + 0.25f)
            {
                if (!EnMano(e.grab) || d > clr.cableLength + 0.6f) { sinTiron = true; return; }   // salto real
                limite = d;            // en la mano: tope a la distancia actual (haptica y soltar siguen activos)
            }
            var j = e.raiz.gameObject.AddComponent<ConfigurableJoint>();
            j.autoConfigureConnectedAnchor = false;
            j.anchor = e.raiz.InverseTransformPoint(e.ancla.position);
            j.xMotion = j.yMotion = j.zMotion = ConfigurableJointMotion.Limited;
            j.angularXMotion = j.angularYMotion = j.angularZMotion = ConfigurableJointMotion.Free;
            j.breakForce = EnMano(e.grab) ? Mathf.Infinity : 4f;     // colgando: un teletransporte lo rompe
            e.tope = j;
        }
        else if (d < limite - 0.06f && !colgando) { QuitarTope(ref e); return; }
        if (e.tope.connectedBody != otro.rb) e.tope.connectedBody = otro.rb;
        Vector3 fijo = otro.rb != null ? otro.raiz.InverseTransformPoint(otro.ancla.position) : pivote;
        if ((e.tope.connectedAnchor - fijo).sqrMagnitude > 1e-6f) e.tope.connectedAnchor = fijo;
        var lim = e.tope.linearLimit;
        if (Mathf.Abs(lim.limit - limite) > 0.001f) { lim.limit = limite; lim.bounciness = 0f; lim.contactDistance = 0.005f; e.tope.linearLimit = lim; }
        e.rb.WakeUp();
    }

    static void QuitarTope(ref Extremo e)
    {
        if (e.tope != null) Destroy(e.tope);
        e.tope = null;
    }

    // Haptica creciente con la tension; si la mano se va muy lejos, el conector se le escapa.
    void Sentir(ref Extremo e)
    {
        if (!e.grab.isSelected) return;
        IXRSelectInteractor mano = null;
        foreach (var i in e.grab.interactorsSelecting) if (!(i is XRSocketInteractor)) { mano = i; break; }
        if (mano == null) return;
        var am = mano.GetAttachTransform(e.grab);
        var ac = e.grab.attachTransform != null ? e.grab.attachTransform : e.raiz;
        if (e.tope == null) return;
        float fuera = am != null ? Vector3.Distance(am.position, ac.position) : 0f;
        pulso -= Time.deltaTime;
        if (pulso <= 0f && mano is XRBaseInputInteractor h)
        {
            pulso = 0.09f;
            h.SendHapticImpulse(Mathf.Clamp(0.08f + fuera * 2f, 0.08f, 0.7f), 0.1f);
        }
        if (soltarA > 0f && fuera > soltarA && e.grab.interactionManager != null)
        {
            e.grab.interactionManager.SelectExit(mano, (IXRSelectInteractable)e.grab);
            if (mano is XRBaseInputInteractor m2) m2.SendHapticImpulse(0.9f, 0.15f);
        }
    }

    // Extremo libre cuando el otro esta en la mano (o ambos libres): tiron suave y acotado.
    void Arrastrar(ref Extremo e, bool esB)
    {
        if (!e.Libre) return;
        float exceso = sim.Exceso(ea.ancla.position, eb.ancla.position, clr.cableLength);
        if (exceso <= 0.001f) return;
        exceso = Mathf.Min(exceso, 1f);
        if (ea.Libre && eb.Libre) exceso *= 0.5f;
        Vector3 dir = sim.DireccionTiron(esB, e.ancla.position);
        Vector3 dv = CableSimulador.Tiron(dir, exceso, e.rb.linearVelocity, Time.deltaTime);
        if (dv.sqrMagnitude > 1e-10f) e.rb.AddForce(dv * e.rb.mass, ForceMode.Impulse);
    }

    // ------------------------------------------------------------------ malla
    // Puertos vecinos (paso ~19 mm) llevan la etiqueta a distinta distancia para que no choquen.
    static float Escalon(Vector3 p)
    {
        int k = Mathf.FloorToInt((p.x + p.z + p.y * 0.5f) / 0.019f);
        return 0.040f + 0.036f * (((k % 3) + 3) % 3);
    }

    // 1 = extremo A enchufado en un rack con puerta y B fuera; 2 = al reves; 0 = ninguno.
    int LadoRack(out CableRuta rack)
    {
        Vector3 a = ea.ancla.position, b = eb.ancla.position;
        var rA = ea.Enchufado && !EnMano(ea.grab) ? CableRuta.ConPuerta(a, ea.Dir) : null;
        if (rA != null && !rA.Contiene(b)) { rack = rA; return 1; }   // los dos en el mismo rack: como antes
        var rB = eb.Enchufado && !EnMano(eb.grab) ? CableRuta.ConPuerta(b, eb.Dir) : null;
        if (rB != null && !rB.Contiene(a)) { rack = rB; return 2; }
        rack = null; return 0;
    }

    // Guarda lo que se ve para pasar a lo nuevo sin salto.
    void Fundir()
    {
        if (dibujado == null || dibujadoN < 2) return;
        antesN = Mathf.Min(dibujadoN, 800);
        System.Array.Copy(dibujado, rutaAntes, antesN);
        fundido = 0f;
    }

    // Extremos y largo que ve la fisica (con un extremo en un rack con puerta, empieza donde sale).
    float Entradas(out Vector3 a, out Vector3 da, out Vector3 b, out Vector3 db, out int lado, out CableRuta rack, out int ni)
    {
        float largo = LargoVisible();
        lado = LadoRack(out rack);
        a = ea.ancla.position; b = eb.ancla.position; da = ea.Dir; db = eb.Dir;
        ni = 0;
        if (lado != 0)
        {
            rutaInt ??= new Vector3[260];
            ni = rack.SalidaPorPuerta(lado == 1 ? a : b, lado == 1 ? da : db, CableSimulador.Dentro, sim.pisoY, rutaInt, out Vector3 p0);
            float dentro = 0f;
            for (int i = 1; i < ni; i++) dentro += Vector3.Distance(rutaInt[i - 1], rutaInt[i]);
            largo = Mathf.Max(0.3f, clr.cableLength - dentro);
            if (lado == 1) { a = p0; da = rack.frente; } else { b = p0; db = rack.frente; }
        }
        return largo;
    }

    // Avanza la fisica y genera la malla. Con un extremo en un rack con puerta, el primer tramo va por dentro
    // (M3: sale por la base y la puerta puede cerrar) y la fisica empieza donde sale.
    float Dibujar(float dt, int movido)
    {
        float largo = Entradas(out Vector3 a, out Vector3 da, out Vector3 b, out Vector3 db, out int lado, out var rack, out int ni);
        if (lado != ladoRack) { Fundir(); ladoRack = lado; }

        sim.carril = ea.Enchufado && eb.Enchufado && Vector3.Dot(ea.Dir, eb.Dir) > 0.9f;
        if (movido > 0 || Mathf.Abs(largo - sim.LargoActual) > 0.002f) sim.Despertar();
        if (dt > 0f) sim.Avanzar(dt, a, da, b, db, largo);
        if (sim.Rehecho) fundido = 1f;

        Vector3[] p = sim.x; int n = sim.N, sub = 0;
        if (lado != 0)
        {
            int m = 0;
            if (lado == 1) { for (int i = 0; i < ni; i++) armado[m++] = rutaInt[i]; for (int i = 1; i < sim.N; i++) armado[m++] = sim.x[i]; }
            else { for (int i = 0; i < sim.N - 1; i++) armado[m++] = sim.x[i]; for (int i = ni - 1; i >= 0; i--) armado[m++] = rutaInt[i]; }
            p = armado; n = m;
        }
        if (nOrden > 0 && peso > 0f) { ConstruirMezcla(); return largo; }
        if (nOrden > 0 && !(ea.Enchufado && eb.Enchufado)) Desordenar();

        if (fundido < 1f)
        {
            fundido = Mathf.MoveTowards(fundido, 1f, dt / TiempoMezcla);
            CableRuta.Remuestrear(rutaAntes, antesN, rutaDibujo, 0.016f, n);
            float t = fundido * fundido * (3f - 2f * fundido);
            bool tapada = lado != 0 && RackDoor.CerradaEn(lado == 1 ? ea.ancla.position : eb.ancla.position);
            for (int i = 0; i < n; i++)
            {
                rutaDibujo[i] = Vector3.Lerp(rutaDibujo[i], p[i], t);
                if (tapada) rack.LimitarFondo(p[i], ref rutaDibujo[i]);
            }
            ConstruirMalla(rutaDibujo, n);
        }
        else ConstruirMalla(p, n, sub);
        return largo;
    }

    /// <summary>El cable o alguno de sus conectores pasa por 'caja' (hoja de la puerta cerrada). Los cables
    /// ordenados en el rack y la consola que sale por el pasacables no cuentan.</summary>
    public bool Cruza(Bounds caja)
    {
        if (dibujado == null || EnRack) return false;
        Vector3 min = caja.min, max = caja.max, m = Vector3.one * 0.008f;
        if (ea.raiz != null && Corta(ea.raiz.position, ea.ancla.position, min - m, max + m)) return true;
        if (eb.raiz != null && Corta(eb.raiz.position, eb.ancla.position, min - m, max + m)) return true;
        if (ladoRack != 0 || nOrden > 0 && peso >= 1f) return false;
        m = Vector3.one * radio;
        min -= m; max += m;
        for (int i = 1; i < dibujadoN; i++)
            if (Corta(dibujado[i - 1], dibujado[i], min, max)) return true;
        return false;
    }

    static bool Corta(Vector3 a, Vector3 b, Vector3 min, Vector3 max)
    {
        float t0 = 0f, t1 = 1f;
        return Franja(a.x, b.x - a.x, min.x, max.x, ref t0, ref t1) && Franja(a.y, b.y - a.y, min.y, max.y, ref t0, ref t1)
            && Franja(a.z, b.z - a.z, min.z, max.z, ref t0, ref t1);
    }

    static bool Franja(float o, float d, float min, float max, ref float t0, ref float t1)
    {
        if (Mathf.Abs(d) < 1e-7f) return o >= min && o <= max;
        float u = (min - o) / d, v = (max - o) / d;
        t0 = Mathf.Max(t0, Mathf.Min(u, v)); t1 = Mathf.Min(t1, Mathf.Max(u, v));
        return t0 <= t1;
    }

    void ConstruirMalla(Vector3[] p, int n, int sub = 0)
    {
        dibujado = p; dibujadoN = n;
        if (sub == 0) sub = sim.N > 140 ? (sim.ligero ? 1 : 2) : suavizado;
        if (!Todos.Contains(this)) Todos.Add(this);
        malla.Construir(p, n, sub, Mathf.Clamp(lados, 6, 12), radio, Banda(TipoEfectivo_),
                        ea.Dir, eb.Dir, etiquetas ? textoA : null, etiquetas ? textoB : null,
                        etqA >= 0f ? etqA : Escalon(ea.ancla.position), etqB >= 0f ? etqB : Escalon(eb.ancla.position), tubo.worldToLocalMatrix);
        mesh.Clear();
        mesh.SetVertices(malla.verts, 0, malla.nv);
        mesh.SetNormals(malla.norms, 0, malla.nv);
        mesh.SetTangents(malla.tangs, 0, malla.nv);
        mesh.SetUVs(0, malla.uvs, 0, malla.nv);
        mesh.SetTriangles(malla.tris, 0, malla.nt, 0, false);
        mesh.RecalculateBounds();
    }

    bool tipoListo; TipoCable tipoCache;
    TipoCable TipoEfectivo_
    {
        get { if (!tipoListo) { tipoCache = TipoEfectivo(); tipoListo = true; } return tipoCache; }
    }
}
