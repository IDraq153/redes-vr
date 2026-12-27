// =============================================================================
// SillaMovil.cs  -  REDES-VR
// Silla del aula que se agarra (una o dos manos / clic en modo PC) y se empuja con el cuerpo.
// Rueda y gira con peso, siempre de pie y apoyada. Con un tiron claro hacia arriba (visor) se levanta;
// al soltarla cae. La altura la calcula este script: apoyada, Pos Y va congelada; en el aire se libera
// y se le da la velocidad vertical (el Rigidbody sigue sin gravedad propia).
// Sin Update(): corrutinas de fisica solo mientras se agarra o hasta que se vuelve a dormir.
// INSPECTOR (lo pone REDES-VR > Aula > Sillas movibles > 1. Aplicar), en Silla_PCnn:
//   Rigidbody 14 kg, sin gravedad, congelado Pos Y y Rot X/Z. CapsuleCollider + 2 BoxCollider (layer Default).
//   'sombra': hijo Sombra_Contacto (quad con el material compartido SombraSilla).
//   XRGrabInteractable: Velocity Tracking, Track Position/Rotation/Scale OFF, Select Mode Multiple.
//   Silla_Colision (MeshCollider no convexo) desactivado. Sin flags estaticos.
// =============================================================================
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Filtering;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

[RequireComponent(typeof(Rigidbody), typeof(XRGrabInteractable))]
public class SillaMovil : MonoBehaviour, IXRSelectFilter
{
    [Tooltip("Sitio original (mundo). Lo escribe el menu al aplicar.")]
    public Vector3 posCasa;
    public Quaternion rotCasa = Quaternion.identity;
    [Tooltip("Distancia maxima mano-silla para agarrarla con el visor (no se agarra de lejos).")]
    public float alcanceMano = 0.45f;
    [Tooltip("Sombra de contacto (hijo). La crea el menu.")]
    public Transform sombra;

    public static readonly List<SillaMovil> Todas = new List<SillaMovil>(12);
    static CableConnector[] conectores;
    static readonly RaycastHit[] golpes = new RaycastHit[16];
    static readonly Collider[] cercanos = new Collider[32];

    Rigidbody rb;
    XRGrabInteractable grab;
    Collider[] solidos;
    Coroutine llevar, vigilar;
    bool referencia;          // hay que volver a tomar la referencia mano-silla
    float hastaVigilar;
    float vy;                 // velocidad vertical (la integra este script)
    Vector3 inercia;          // velocidad al soltar
    SonidoSilla sonido;
    bool sinChoques;          // escapando de un atasco
    static Vector3[] baldosas;   // piso perforado del data center (se ve 9 mm mas alto que su colision)

    /// <summary>Levantada o cayendo.</summary>
    public bool EnAire => rb.position.y - posCasa.y > 0.005f;

    public Rigidbody Cuerpo => rb;
    public bool Agarrada => grab != null && grab.isSelected;
    /// <summary>La colision con el jugador esta apagada (agarrada, o recien soltada y aun encima de el).</summary>
    public bool SinJugador { get; private set; }
    public bool canProcess => isActiveAndEnabled;

    void Awake()
    {
        rb = GetComponent<Rigidbody>();
        grab = GetComponent<XRGrabInteractable>();
        var lista = new List<Collider>(GetComponents<Collider>());
        lista.RemoveAll(c => c.isTrigger);
        solidos = lista.ToArray();
        // el asiento de la malla llega 10 cm mas adelante que su caja: un respaldo ajeno se metia dentro
        foreach (var c in solidos)
            if (c is BoxCollider asiento && asiento.size.y < 0.3f)
            {
                asiento.center = new Vector3(0f, 0.56f, -0.02f);
                asiento.size = new Vector3(0.58f, 0.20f, 0.48f);
            }
        rb.maxDepenetrationVelocity = 1f;       // nunca sale disparada
        rb.mass = SillaLogica.Masa;
        rb.centerOfMass = new Vector3(0f, 0.2f, 0f);
        // Unity congela la rotacion en los ejes de INERCIA, no en los del mundo. Con la inercia calculada de los
        // colliders (respaldo atras) esos ejes salen inclinados y al girar la silla se ladeaba. Se alinean.
        rb.inertiaTensorRotation = Quaternion.identity;
        rb.inertiaTensor = new Vector3(1.2f, 0.7f, 1.2f);
        sonido = new SonidoSilla(gameObject);
        var r = GetComponent<Renderer>();
        if (r != null) r.lightmapIndex = -1;    // ya no usa el lightmap viejo: luz por probes
    }

    void OnEnable()
    {
        if (!Todas.Contains(this)) Todas.Add(this);
        grab.selectFilters.Add(this);
        grab.selectEntered.AddListener(AlAgarrar);
        grab.selectExited.AddListener(AlSoltar);
        DispensadorCentral.AlCambiar += CablesNuevos;      // cables sacados del tablero
    }

    void OnDisable()
    {
        Todas.Remove(this);
        grab.selectFilters.Remove(this);
        grab.selectEntered.RemoveListener(AlAgarrar);
        grab.selectExited.RemoveListener(AlSoltar);
        DispensadorCentral.AlCambiar -= CablesNuevos;
        llevar = vigilar = null;
        if (rb != null) RestaurarChoques();
        if (rb != null && EnAire) Posar(posCasa.y);      // nunca se queda en el aire
        if (sonido != null) sonido.Callar();
    }

    void Start()
    {
        BuscarBaldosas();
        Enderezar();
        Sombra(posCasa.y);
        conectores = null;
        IgnorarConectores();
        if (EnAire) Vigilar(0.5f);
        else rb.Sleep();
    }

    // otra silla la golpeo: se atiende (sonido) hasta que se vuelva a dormir
    void OnCollisionEnter(Collision c)
    {
        if (c.rigidbody != null && !Agarrada && c.rigidbody.TryGetComponent<SillaMovil>(out _)) Vigilar(0.3f);
    }

    // ------------------------------------------------------------------ quien puede agarrarla
    public bool Process(IXRSelectInteractor interactor, IXRSelectInteractable interactable)
    {
        if (interactor is XRSocketInteractor) return false;
        if (interactor.IsSelecting(interactable)) return true;
        var c = interactor as Component;
        if (c == null) return true;
        if (EsModoPC(interactor)) return true;       // el modo PC ya limita la distancia
        return Distancia(c.transform.position) <= alcanceMano;
    }

    static bool EsModoPC(object o) => o != null && o.GetType().Name == "ModoPCInteractor";

    public float Distancia(Vector3 p)
    {
        float menor = float.MaxValue;
        for (int i = 0; i < solidos.Length; i++)
            menor = Mathf.Min(menor, Vector3.Distance(p, solidos[i].ClosestPoint(p)));
        return menor;
    }

    /// <summary>Distancia en planta entre la silla y el eje vertical del jugador, a las alturas de la silla.</summary>
    public float DistanciaPlana(Vector3 eje)
    {
        float menor = float.MaxValue, suelo = transform.position.y;
        for (int i = 0; i < solidos.Length; i++)
            for (int k = 0; k < 3; k++)
            {
                var p = new Vector3(eje.x, suelo + 0.3f + 0.25f * k, eje.z);
                var q = solidos[i].ClosestPoint(p);
                q.y = p.y;
                menor = Mathf.Min(menor, Vector3.Distance(p, q));
            }
        return menor;
    }

    // ------------------------------------------------------------------ agarre
    void AlAgarrar(SelectEnterEventArgs a)
    {
        referencia = true;
        SinJugador = true;
        if (vigilar != null) { StopCoroutine(vigilar); vigilar = null; }
        RestaurarChoques();
        CuerpoJugadorSillas.Revisar(this);
        IgnorarConectores();
        if (llevar == null) llevar = StartCoroutine(Llevar());
    }

    void AlSoltar(SelectExitEventArgs a)
    {
        referencia = true;
        if (grab.isSelected || !isActiveAndEnabled) return;     // queda la otra mano
        if (llevar != null) { StopCoroutine(llevar); llevar = null; }
        inercia = Vector3.ClampMagnitude(new Vector3(rb.linearVelocity.x, 0f, rb.linearVelocity.z),
                                         EsModoPC(a.interactorObject) ? SillaLogica.VelSoltarPC : SillaLogica.VelSoltarMax);
        if (EnAire) inercia = Vector3.zero;          // en alto: cae a plomo
        rb.linearVelocity = new Vector3(inercia.x, rb.linearVelocity.y, inercia.z);
        rb.angularVelocity = Vector3.zero;
        Vigilar(0.4f);
    }

    IEnumerator Llevar()
    {
        var paso = new WaitForFixedUpdate();
        Vector3 mano0 = default, silla0 = default, manoAntes = default;
        Quaternion rot0 = Quaternion.identity;
        float angulo0 = 0f, yaw0 = 0f, giro = 0f, trabada = 0f;
        bool anguloValido = false;
        float manoY0 = 0f;
        vy = 0f;
        while (grab.isSelected)
        {
            yield return paso;
            Enderezar();
            int n = grab.interactorsSelecting.Count;
            if (n == 0) break;
            var t = grab.interactorsSelecting[0].GetAttachTransform(grab);
            Vector3 mano = t.position, entre = default;
            if (n > 1)
            {
                Vector3 otra = grab.interactorsSelecting[1].GetAttachTransform(grab).position;
                entre = otra - mano;
                mano = (mano + otra) * 0.5f;
            }
            float dmx = mano.x - manoAntes.x, dmz = mano.z - manoAntes.z;
            manoAntes = mano;
            if (referencia || dmx * dmx + dmz * dmz > SillaLogica.SaltoMano * SillaLogica.SaltoMano)
            {
                referencia = false;
                mano0 = mano; rot0 = t.rotation;
                giro = 0f; anguloValido = false;
                if (n > 1) SillaLogica.GiroDosManos(entre.x, entre.z, ref anguloValido, ref angulo0, ref giro);
                silla0 = rb.position; yaw0 = rb.rotation.eulerAngles.y;
                manoY0 = mano.y - SillaLogica.SubidaPara(rb.position.y - posCasa.y, n);
                continue;
            }
            // en modo PC la mano no sube ni baja: no hay gesto para levantarla
            bool visor = !EsModoPC(grab.interactorsSelecting[0]);
            var v = rb.linearVelocity;      // tras la fisica (y antes de tocar la altura): si esta trabada, casi cero
            AlturaEnMano(visor ? SillaLogica.AlturaPedida(mano.y - manoY0, n) : 0f);
            if (n > 1) SillaLogica.GiroDosManos(entre.x, entre.z, ref anguloValido, ref angulo0, ref giro);
            else
            {
                Quaternion dq = t.rotation * Quaternion.Inverse(rot0);
                giro = SillaLogica.GiroY(dq.y, dq.w);
            }
            SillaLogica.Objetivo(silla0.x, silla0.z, mano0.x, mano0.z, mano.x, mano.z, giro, out float x, out float z);
            float ex = x - rb.position.x, ez = z - rb.position.z;
            if (SillaLogica.Rendirse(Mathf.Sqrt(ex * ex + ez * ez), Mathf.Sqrt(v.x * v.x + v.z * v.z), Time.fixedDeltaTime, ref trabada))
            {
                llevar = null;
                grab.interactionManager.CancelInteractableSelection((IXRSelectInteractable)grab);   // AlSoltar la deja quieta
                yield break;
            }
            SillaLogica.Velocidad(ex, ez, v.x, v.z, Time.fixedDeltaTime, out float nx, out float nz);
            rb.linearVelocity = new Vector3(nx, rb.linearVelocity.y, nz);
            float error = SillaLogica.DeltaAngulo(rb.rotation.eulerAngles.y, yaw0 + giro);
            float w = SillaLogica.VelocidadGiro(error, rb.angularVelocity.y * Mathf.Rad2Deg, Time.fixedDeltaTime);
            rb.angularVelocity = new Vector3(0f, w * Mathf.Deg2Rad, 0f);
            sonido.Rodar(EnAire ? 0f : new Vector2(v.x, v.z).magnitude);
            if (!EnAire) Sombra(posCasa.y);
        }
        llevar = null;
    }

    // ------------------------------------------------------------------ empujon del cuerpo
    public void Empujar(Vector3 direccion, float rapidez, Vector3 punto)
    {
        if (Agarrada || !isActiveAndEnabled || EnAire) return;
        direccion.y = 0f;
        if (direccion.sqrMagnitude < 1e-6f) return;
        direccion.Normalize();
        if (vigilar == null) IgnorarConectores();
        var v = rb.linearVelocity;
        SillaLogica.Empujar(v.x, v.z, direccion.x, direccion.z, rapidez, Time.deltaTime, out float nx, out float nz);
        rb.linearVelocity = new Vector3(nx, 0f, nz);
        // un golpe descentrado la hace girar un poco
        float palanca = Vector3.Cross(punto - rb.worldCenterOfMass, direccion).y;
        float w = SillaLogica.Acercar(rb.angularVelocity.y, Mathf.Clamp(palanca * rapidez * 6f, -2.5f, 2.5f), 15f * Time.deltaTime);
        rb.angularVelocity = new Vector3(0f, w, 0f);
        Vigilar(0.3f);
    }

    // ------------------------------------------------------------------ colisiones que se apagan
    public void SinColisionCon(Collider jugador, bool sin)
    {
        SinJugador = sin;
        if (jugador == null || !jugador.enabled || !jugador.gameObject.activeInHierarchy) return;
        for (int i = 0; i < solidos.Length; i++)
            if (solidos[i].enabled) Physics.IgnoreCollision(solidos[i], jugador, sin);
    }

    void CablesNuevos()
    {
        conectores = null;
        IgnorarConectores();
        foreach (var cn in FindObjectsByType<ConectorCorriente>(FindObjectsInactive.Exclude))
            foreach (var c in cn.GetComponentsInChildren<Collider>())
                if (!c.isTrigger && c.enabled)
                    for (int i = 0; i < solidos.Length; i++) Physics.IgnoreCollision(solidos[i], c, true);
    }

    // La silla nunca arrastra un conector: los atraviesa.
    void IgnorarConectores()
    {
        if (conectores == null) conectores = FindObjectsByType<CableConnector>(FindObjectsInactive.Exclude);
        foreach (var cn in conectores)
        {
            if (cn == null) continue;
            foreach (var c in cn.GetComponentsInChildren<Collider>())
                if (!c.isTrigger && c.enabled)
                    for (int i = 0; i < solidos.Length; i++) Physics.IgnoreCollision(solidos[i], c, true);
        }
    }

    // ------------------------------------------------------------------ reposo y vuelta a casa
    // De pie siempre: solo queda el giro en Y.
    void Enderezar()
    {
        Quaternion q = rb.rotation;
        Quaternion recta = Quaternion.Euler(0f, SillaLogica.GiroY(q.y, q.w), 0f);
        if (Vector3.Angle(q * Vector3.up, Vector3.up) < 0.05f && Vector3.Angle(transform.up, Vector3.up) < 0.05f) return;
        rb.rotation = recta;
        transform.rotation = recta;
    }

    public void Quieta()
    {
        Enderezar();
        rb.linearVelocity = Vector3.zero;
        rb.angularVelocity = Vector3.zero;
        rb.Sleep();
    }

    void Vigilar(float segundos)
    {
        hastaVigilar = Time.time + segundos;
        if (vigilar == null && isActiveAndEnabled) vigilar = StartCoroutine(HastaDormir());
    }

    // Corre en cada paso de fisica solo desde que se suelta o empuja hasta que queda apoyada y quieta.
    IEnumerator HastaDormir()
    {
        var paso = new WaitForFixedUpdate();
        bool deslizando = false;
        float destinoX = 0f, destinoZ = 0f, tope = Time.time + 8f;
        float rapidezDesliz = SillaLogica.VelDeslizar, atascada = 0f;
        Vector3 antes = new Vector3(0f, float.MaxValue, 0f);
        yield return paso;
        if (inercia != Vector3.zero && !EnAire) { rb.WakeUp(); rb.linearVelocity = inercia; }
        inercia = Vector3.zero;
        float suelo = Suelo(rb.position);
        while (true)
        {
            Enderezar();
            float y = rb.position.y;
            if (Mathf.Abs(y - suelo) > 0.002f || vy < -0.01f || deslizando)
            {
                // en el aire: cae (y, si estaba sobre algo, resbala a la vez hacia el sitio libre)
                rb.angularVelocity = Vector3.zero;
                Vector3 p = rb.position;
                float dt = Time.fixedDeltaTime;
                atascada = (p - antes).sqrMagnitude < 1e-6f ? atascada + dt : 0f;
                antes = p;
                if (atascada >= SillaLogica.TiempoAtascada && !sinChoques)
                {
                    // trabada en algo que el apoyo no ve: va al sitio libre sin chocar (rapido, no salta)
                    float y0 = p.y;
                    if (!SillaLogica.BuscarSitio((x, z) => Libre(x, z, y0), p.x, p.z, out destinoX, out destinoZ)) break;
                    deslizando = true;
                    rapidezDesliz = SillaLogica.RapidezResbalar(destinoX - p.x, destinoZ - p.z);
                    vy = 0f;            // la caida empieza de nuevo, sin velocidad acumulada
                    sinChoques = true;
                    rb.detectCollisions = false;
                }
                if (deslizando)
                {
                    p.x = Mathf.MoveTowards(p.x, destinoX, rapidezDesliz * dt);
                    p.z = Mathf.MoveTowards(p.z, destinoZ, rapidezDesliz * dt);
                    deslizando = Mathf.Abs(p.x - destinoX) > 0.001f || Mathf.Abs(p.z - destinoZ) > 0.001f;
                    if (!deslizando) suelo = Suelo(p);
                }
                float apoyo = Apoyo(p);
                bool sobreAlgo = apoyo > suelo + SillaLogica.Escalon;
                // nunca sube de golpe: el objetivo de la caida no queda por encima de donde esta
                float golpe = SillaLogica.Caer(ref p.y, ref vy, Mathf.Min(sobreAlgo ? apoyo : suelo, Mathf.Max(p.y, suelo)), dt);
                Mover(p);
                if (golpe > 0.4f) sonido.Golpe(golpe);
                if (p.y <= apoyo + 0.001f && sobreAlgo && !deslizando)
                {
                    float alto = p.y;
                    if (!SillaLogica.BuscarSitio((x, z) => Libre(x, z, alto), p.x, p.z, out destinoX, out destinoZ)) break;
                    deslizando = true;
                    rapidezDesliz = SillaLogica.RapidezResbalar(destinoX - p.x, destinoZ - p.z);
                }
                sonido.Rodar(0f);
                Sombra(Mathf.Max(apoyo, suelo));
                if (Time.time > tope) break;
            }
            else
            {
                if (y != suelo) Posar(suelo);
                RestaurarChoques();
                Sombra(suelo);
                var v = rb.linearVelocity;
                float rapidez = Mathf.Sqrt(v.x * v.x + v.z * v.z);
                sonido.Rodar(rapidez);
                if (Time.time >= hastaVigilar && (rb.IsSleeping() || (rapidez < 0.03f && Mathf.Abs(rb.angularVelocity.y) < 0.05f))) break;
                if (Time.time > hastaVigilar + 4f) break;
            }
            yield return paso;
        }
        vigilar = null;
        RestaurarChoques();
        sonido.Callar();
        if (Agarrada) yield break;
        if (EnAire || Imposible()) Volver();      // sin sitio donde caer: a su casa
        else { Posar(Suelo(rb.position)); Quieta(); }
    }

    void RestaurarChoques()
    {
        if (!sinChoques) return;
        sinChoques = false;
        rb.detectCollisions = true;
        CablesNuevos();          // por si se perdieron las colisiones ignoradas
    }

    // ------------------------------------------------------------------ altura
    const RigidbodyConstraints SinVolcar = RigidbodyConstraints.FreezeRotationX | RigidbodyConstraints.FreezeRotationZ;

    // En el aire: velocidad para estar en p en el siguiente paso (asi la interpolacion sigue suave).
    void Mover(Vector3 p)
    {
        if (rb.constraints != SinVolcar) rb.constraints = SinVolcar;
        float dt = Time.fixedDeltaTime, frenado = Mathf.Max(0.5f, 1f - rb.linearDamping * dt);
        Vector3 v = (p - rb.position) / (dt * frenado);
        rb.WakeUp();
        rb.linearVelocity = v;
    }

    // Apoyada: altura exacta y otra vez con Pos Y congelada.
    void Posar(float suelo)
    {
        vy = 0f;
        var v = rb.linearVelocity;
        v.y = 0f;
        rb.linearVelocity = v;
        rb.constraints = SinVolcar | RigidbodyConstraints.FreezePositionY;
        Vector3 p = rb.position;
        if (p.y != suelo)
        {
            p.y = suelo;
            rb.position = p;
            transform.position = p;
        }
        Sombra(suelo);
    }

    void AlturaEnMano(float meta)
    {
        float suelo = Suelo(rb.position), altura = rb.position.y - suelo;
        if (meta <= 0f && altura <= 0.002f)
        {
            if (altura != 0f || (rb.constraints & RigidbodyConstraints.FreezePositionY) == 0) Posar(suelo);
            return;
        }
        float antes = altura;
        SillaLogica.Levantar(ref altura, ref vy, meta, Time.fixedDeltaTime);
        float apoyo = Mathf.Max(suelo, Apoyo(rb.position));
        Vector3 p = rb.position;
        p.y = Mathf.Max(suelo + altura, apoyo);
        // no atraviesa por debajo un tablero
        if (altura > antes && HayTecho(altura - antes)) { vy = 0f; p.y = rb.position.y; }
        if (p.y <= apoyo) vy = 0f;
        Mover(p);
        Sombra(apoyo);
    }

    /// <summary>Altura del piso real bajo la silla (todas las salas van a la altura de su casa).</summary>
    float Suelo(Vector3 p)
    {
        float mejor = posCasa.y, error = SillaLogica.Escalon;
        int n = Physics.RaycastNonAlloc(new Vector3(p.x, posCasa.y + 0.3f, p.z), Vector3.down, golpes, 0.8f, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++)
        {
            if (golpes[i].collider.attachedRigidbody != null || golpes[i].collider is CharacterController) continue;
            float e = Mathf.Abs(golpes[i].point.y - posCasa.y);
            if (e < error) { error = e; mejor = golpes[i].point.y; }
        }
        return mejor;
    }

    bool Ajeno(Collider c)
    {
        if (c is CharacterController || c.attachedRigidbody == rb) return false;
        return c.GetComponentInParent<CableConnector>() == null && c.GetComponentInParent<ConectorCorriente>() == null;
    }

    /// <summary>Lo mas alto que hay bajo la huella de la silla (mesa, otra silla, piso).</summary>
    float Apoyo(Vector3 p)
    {
        float alto = float.MinValue;
        Quaternion q = rb.rotation;
        int n = Physics.BoxCastNonAlloc(p + q * new Vector3(0f, 0.35f, -0.03f), new Vector3(0.28f, 0.01f, 0.27f), Vector3.down,
                                        golpes, q, 3f, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++)
            if (golpes[i].distance > 0f && golpes[i].point.y > alto && Ajeno(golpes[i].collider)) alto = golpes[i].point.y;
        return alto;
    }

    // algo encima del asiento a menos de 'sube'
    bool HayTecho(float sube)
    {
        Quaternion q = rb.rotation;
        int n = Physics.BoxCastNonAlloc(rb.position + q * new Vector3(0f, 0.55f, -0.05f), new Vector3(0.24f, 0.01f, 0.17f), Vector3.up,
                                        golpes, q, 0.11f + sube, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++)
            if (golpes[i].distance > 0f && Ajeno(golpes[i].collider)) return true;
        return false;
    }

    // Cabe de pie en el piso en (x, z) y no hay pared entre medias.
    bool Libre(float x, float z, float alto)
    {
        Vector3 p = new Vector3(x, posCasa.y, z);
        float suelo = Suelo(p);
        p.y = suelo;
        int n = Physics.OverlapCapsuleNonAlloc(p + Vector3.up * 0.36f, p + Vector3.up * 0.75f, 0.29f, cercanos, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++)
            if (Ajeno(cercanos[i])) return false;
        if (Apoyo(new Vector3(x, Mathf.Max(alto, suelo + 1.2f), z)) > suelo + SillaLogica.Escalon) return false;
        Vector3 desde = new Vector3(rb.position.x, alto + 0.7f, rb.position.z), hasta = new Vector3(x, alto + 0.7f, z);
        Vector3 v = hasta - desde;
        n = Physics.RaycastNonAlloc(desde, v.normalized, golpes, v.magnitude, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++)
            if (golpes[i].collider.attachedRigidbody == null && Ajeno(golpes[i].collider)) return false;
        return true;
    }

    static void BuscarBaldosas()
    {
        var lista = new List<Vector3>(16);
        var piso = GameObject.Find("/DC_Realismo/Suelo");
        if (piso != null)
            foreach (Transform h in piso.transform)
                if (h.name.StartsWith("Baldosa_Perforada", System.StringComparison.Ordinal)) lista.Add(h.position);
        baldosas = lista.ToArray();
    }

    // En el piso: si la sombra toca una baldosa perforada, va a la altura de la baldosa.
    float SobrePisoVisible(float superficie)
    {
        if (baldosas == null || superficie - posCasa.y > SillaLogica.Escalon) return superficie;
        Vector3 p = rb.position;
        for (int i = 0; i < baldosas.Length; i++)
            if (SillaLogica.SombraSobreBaldosa(p.x - baldosas[i].x, p.z - baldosas[i].z))
                superficie = Mathf.Max(superficie, baldosas[i].y);
        return superficie;
    }

    // La sombra se queda en la superficie de abajo y se encoge al subir la silla.
    void Sombra(float superficie)
    {
        if (sombra == null) return;
        float y = rb.position.y;
        superficie = SobrePisoVisible(superficie);
        float alto = Mathf.Max(0f, y - superficie);
        Quaternion giro = Quaternion.Euler(0f, SillaLogica.GiroY(rb.rotation.y, rb.rotation.w), 0f);
        Vector3 centro = transform.position + giro * new Vector3(0f, 0f, -0.02f);
        centro.y = superficie + 0.004f;
        sombra.SetPositionAndRotation(centro, giro * Quaternion.Euler(90f, 0f, 0f));
        float k = 0.85f * Mathf.Clamp(1f - alto * 0.5f, 0.45f, 1f);
        sombra.localScale = new Vector3(k, k, 1f);
    }

    bool Imposible()
    {
        Vector3 p = rb.position;
        bool suelo = false;
        int n = Physics.RaycastNonAlloc(p + Vector3.up * 0.3f, Vector3.down, golpes, 0.8f, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++)
            if (golpes[i].collider.attachedRigidbody == null && !(golpes[i].collider is CharacterController)) suelo = true;

        float hondo = 0f;
        n = Physics.OverlapSphereNonAlloc(p + Vector3.up * 0.5f, 0.6f, cercanos, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++)
        {
            var o = cercanos[i];
            if (o.attachedRigidbody != null || o is CharacterController) continue;
            foreach (var mio in solidos)
                if (Physics.ComputePenetration(mio, mio.transform.position, mio.transform.rotation,
                                               o, o.transform.position, o.transform.rotation, out _, out float d))
                    hondo = Mathf.Max(hondo, d);
        }
        float lejos = Vector2.Distance(new Vector2(p.x, p.z), new Vector2(posCasa.x, posCasa.z));
        return SillaLogica.SitioImposible(p.y - posCasa.y, lejos, suelo, hondo);
    }

    public void Volver()
    {
        transform.SetPositionAndRotation(posCasa, rotCasa);
        rb.position = posCasa;
        rb.rotation = rotCasa;
        inercia = Vector3.zero;
        if (vigilar != null) { StopCoroutine(vigilar); vigilar = null; }
        RestaurarChoques();
        Posar(posCasa.y);
        Quieta();
        SinJugador = true;       // si el jugador esta en su sitio, no lo golpea
    }
}
