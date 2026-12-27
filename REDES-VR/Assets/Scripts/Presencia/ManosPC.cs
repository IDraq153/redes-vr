// =============================================================================
// ManosPC.cs  -  REDES-VR (modo de escritorio)
// Manos en primera persona. Solo LEE el estado del modo PC (no lo cambia):
//   - Mano_PC (ModoPCInteractor.Tomado): que se lleva.   - TerminalPanel.Focused.
//   - HUD_PC/Mira: la mira agrandada = hay algo utilizable (pedido: ModoPCControlador.MiraUtil).
//   - SillaMovil.Todas: empujar una silla con el cuerpo. - cam.fieldOfView: zoom.
// Equipo (o silla) en la mano: cada mano toma el canto de su lado; la posicion sale de la pose y las
// mallas reales del objeto sostenido (tambien de canto y con la silla por el respaldo).
// Las manos cuelgan de la camara. Con las manos libres se dibujan "encogidas" hacia el ojo (misma
// imagen, dentro de la capsula del jugador: no atraviesan paredes, sin segunda camara). Al llevar algo
// van a escala real para cruzarse bien con el objeto.
// Sin sombras; 3 draw calls (2 manos + esfera del reloj). Sin asignaciones por fotograma.
// =============================================================================
using System.Collections.Generic;
using System.Globalization;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

[DefaultExecutionOrder(500)]                    // despues de que ModoPC coloque la camara
public class ManosPC : MonoBehaviour
{
    enum Estado { Libre, Terminal, Pinza, Sostener, Empujar }

    const int N = 30;                           // muneca 3, giro 3, codo 3, dedos 16, pulgar 5
    const float EscalaLibre = 0.35f, Alcance = 0.72f, FovZoomUmbral = 56f;
    const float AlcanceAgarre = 1.3f;            // m desde los ojos: mas lejos no se finge el contacto
    const float GrosorAgarrable = 0.08f;         // m: mas grueso que esto no se puede abarcar con la mano
    const float RetrasoAgarre = 0.09f, RetrasoCanto = 0.14f;           // m desde la cara cercana del equipo
    static readonly Vector3 BraceoCorrer = new Vector3(0.030f, 0.032f, 0.075f);   // m: hacia el centro, arriba, adelante

    ModoPCControlador control;
    ModoPCInteractor mano;
    RectTransform mira;
    XROrigin origen;
    Camera cam;
    CharacterController cc;
    RelojEsfera reloj;
    readonly ManoRig[] rig = new ManoRig[2];    // 0 izquierda, 1 derecha
    readonly Dictionary<string, float[]> poses = new Dictionary<string, float[]>();
    float[] pReposo, pCorrer, pAgachado, pSenalar, pSenalarDer, pPinza, pPinzaDer, pSostener, pEmpujar, pTeclear;
    readonly float[][] actual = { new float[N], new float[N] };
    readonly float[] meta = new float[N];

    Component llevado;                          // lo que habia el fotograma anterior
    Estado estado;
    bool conCaja, altoCaja;
    Bounds caja;
    readonly List<Bounds> piezas = new List<Bounds>(64);     // mallas de lo sostenido, en su espacio
    readonly Vector3[] agarrePos = new Vector3[2], agarreCodo = new Vector3[2];
    readonly float[] agarreManga = new float[2];
    readonly Quaternion[] agarreGiro = new Quaternion[2];
    readonly float[] agarre = new float[2];                  // 0 = pose libre, 1 = en el canto
    float carrera;                                           // 0 caminando, 1 corriendo
    Vector3 pieAntes;
    float velocidad, fase, oculta, ultimaTecla = -10f, proximoReloj, proximaBusqueda;
    bool visibles = true, primera = true;

    void Start()
    {
        var datos = Resources.Load<TextAsset>("Presencia/mano");
        var texto = Resources.Load<TextAsset>("Presencia/poses");
        if (datos == null || texto == null) { Debug.LogWarning("[Presencia] Faltan Resources/Presencia/mano.bytes o poses.txt"); enabled = false; return; }
        LeerPoses(texto.text);
        pReposo = Pose("reposo"); pCorrer = Pose("correr"); pAgachado = Pose("agachado"); pSenalar = Pose("senalar");
        pSenalarDer = Pose("senalar_der"); pPinza = Pose("pinza"); pPinzaDer = Pose("pinza_der");
        pSostener = Pose("sostener"); pEmpujar = Pose("empujar"); pTeclear = Pose("teclear");
        bytes = datos.bytes;
    }

    byte[] bytes;

    void LeerPoses(string texto)
    {
        foreach (var linea in texto.Split('\n'))
        {
            var l = linea.Split('#')[0].Split(new[] { ' ', '\t', '\r' }, System.StringSplitOptions.RemoveEmptyEntries);
            if (l.Length != N + 1) continue;
            var v = new float[N];
            for (int i = 0; i < N; i++) v[i] = float.Parse(l[i + 1], CultureInfo.InvariantCulture);
            poses[l[0]] = v;
        }
    }

    // pose de la izquierda, o "nombre_der" (ya en el lado derecho)
    float[] Pose(string nombre) => poses.TryGetValue(nombre, out var p) ? p : new float[N];

    bool Buscar()
    {
        if (rig[1] != null && cam != null && mano != null) return true;
        if (Time.unscaledTime < proximaBusqueda) return false;
        proximaBusqueda = Time.unscaledTime + 0.25f;
        if (control == null) control = FindAnyObjectByType<ModoPCControlador>();
        if (control == null) return false;
        var t = control.transform.Find("Mano_PC");
        if (t == null) return false;            // el controlador aun no termino de prepararse
        mano = t.GetComponent<ModoPCInteractor>();
        var m = control.transform.Find("HUD_PC/Mira");
        mira = m as RectTransform;
        origen = FindAnyObjectByType<XROrigin>();
        if (origen == null || origen.Camera == null) return false;
        cam = origen.Camera;
        cc = origen.GetComponentInChildren<CharacterController>();
        pieAntes = origen.transform.position;
        reloj = new RelojEsfera();
        var mat = ManoMalla.MaterialPaleta();
        rig[0] = ManoMalla.Crear(bytes, cam.transform, 1f, mat, reloj.material);
        rig[1] = ManoMalla.Crear(bytes, cam.transform, -1f, mat, reloj.material);
        return mano != null;
    }

    void OnDisable() => Ver(false);

    void Ver(bool ver)
    {
        if (ver == visibles) return;
        visibles = ver;
        for (int i = 0; i < 2; i++)
        {
            if (rig[i] == null || rig[i].malla == null) continue;
            rig[i].malla.enabled = ver;
            if (rig[i].esfera != null) rig[i].esfera.enabled = ver;
        }
    }

    void LateUpdate()
    {
        if (!Buscar()) return;
        float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
        if (dt <= 0f) return;
        if (Time.unscaledTime >= proximoReloj) { proximoReloj = Time.unscaledTime + 1f; reloj.Actualizar(); }

        // ---- movimiento real (contra una pared no hay)
        Vector3 pie = origen.transform.position, paso = pie - pieAntes;
        pieAntes = pie;
        paso.y = 0f;
        float metros = paso.magnitude;
        if (metros > 0.4f) metros = 0f;          // teletransporte
        velocidad = Mathf.Lerp(velocidad, metros / dt, 1f - Mathf.Exp(-10f * dt));
        carrera = Mathf.InverseLerp(2.7f, 3.6f, velocidad);     // sin salto entre caminar y correr
        fase += metros * Mathf.Lerp(3f, 2f, carrera);
        bool agachado = cam.transform.position.y - pie.y < ModoPCLogica.OjosDePie - 0.15f;

        // ---- estado
        bool terminal = TerminalPanel.Focused != null;
        var tomado = mano.Tomado as Component;
        if (!ReferenceEquals(tomado, llevado)) Cambio(tomado);
        estado = terminal ? Estado.Terminal
               : tomado != null ? (conCaja ? (altoCaja ? Estado.Empujar : Estado.Sostener) : Estado.Pinza)
               : SillaDelante(pie) ? Estado.Empujar : Estado.Libre;

        var teclado = Keyboard.current;
        if (terminal && teclado != null && teclado.anyKey.isPressed) ultimaTecla = Time.unscaledTime;

        // zoom: se bajan y se esconden. Terminal: solo asoman mientras se escribe.
        bool fuera = !terminal && cam.fieldOfView < FovZoomUmbral;
        if (terminal && Time.unscaledTime - ultimaTecla > 1.5f) fuera = true;
        oculta = primera ? 0f : Mathf.MoveTowards(oculta, fuera ? 1f : 0f, dt * 6f);
        Ver(oculta < 0.98f);

        bool util = estado == Estado.Libre && mira != null && mira.sizeDelta.x > 7f;
        float k = primera ? 1f : 1f - Mathf.Exp(-13f * dt);
        primera = false;
        float escala = estado == Estado.Libre || estado == Estado.Terminal ? EscalaLibre : 1f;

        for (int h = 0; h < 2; h++)
        {
            bool der = h == 1;
            switch (estado)
            {
                case Estado.Terminal: Copiar(pTeclear, der); break;
                case Estado.Pinza:
                    if (der) System.Array.Copy(pPinzaDer, meta, N); else Copiar(pReposo, false);
                    break;
                case Estado.Sostener:
                case Estado.Empujar:
                    bool toma = tomado != null && Agarre(h, tomado);
                    if (toma)
                    {
                        Copiar(pReposo, der);
                        System.Array.Copy(pSostener, 9, meta, 9, N - 9);      // dedos (iguales en las dos manos)
                    }
                    else Copiar(pEmpujar, der);
                    agarre[h] = Mathf.MoveTowards(agarre[h], toma ? 1f : 0f, dt * 6f);
                    break;
                default:
                    if (util && der) System.Array.Copy(pSenalarDer, meta, N);
                    else
                    {
                        Copiar(agachado ? pAgachado : util ? pSenalar : pReposo, der);
                        if (!agachado && carrera > 0f) Mezclar(pCorrer, der, carrera);
                    }
                    break;
            }
            if (estado != Estado.Sostener && estado != Estado.Empujar) agarre[h] = Mathf.MoveTowards(agarre[h], 0f, dt * 6f);
            var a = actual[h];
            for (int i = 0; i < N; i++) a[i] += (meta[i] - a[i]) * k;
            Aplicar(h, a, escala, tomado);
        }
    }

    // copia una pose de la izquierda a 'meta', reflejada si es para la derecha
    void Copiar(float[] p, bool der)
    {
        System.Array.Copy(p, meta, N);
        if (!der) return;
        meta[0] = -meta[0]; meta[4] = -meta[4]; meta[5] = -meta[5]; meta[6] = -meta[6];
    }

    // mezcla 'meta' con otra pose de la izquierda (reflejada si es la derecha)
    void Mezclar(float[] p, bool der, float t)
    {
        for (int i = 0; i < N; i++)
        {
            float v = der && (i == 0 || i == 4 || i == 5 || i == 6) ? -p[i] : p[i];
            meta[i] += (v - meta[i]) * t;
        }
    }

    void Aplicar(int h, float[] a, float escala, Component tomado)
    {
        ManoRig r = rig[h];
        bool der = h == 1;
        float lado = r.lado;
        // dedos
        for (int d = 1; d < 5; d++)
        {
            int b = 2 + 3 * d, o = 9 + 4 * (d - 1);
            float tecla = estado == Estado.Terminal ? 7f * Mathf.Max(0f, Mathf.Sin(Time.unscaledTime * 17f + d * 2.1f + (der ? 1.3f : 0f))) : 0f;
            r.hueso[b].localRotation = Quaternion.AngleAxis(a[o + 3] * lado, Vector3.up) * Quaternion.AngleAxis(a[o] + tecla, r.eje[b]);
            r.hueso[b + 1].localRotation = Quaternion.AngleAxis(a[o + 1], r.eje[b + 1]);
            r.hueso[b + 2].localRotation = Quaternion.AngleAxis(a[o + 2], r.eje[b + 2]);
        }
        r.hueso[2].localRotation = Quaternion.AngleAxis(a[25] * lado, Vector3.up) * Quaternion.AngleAxis(a[26] * lado, Vector3.forward)
                                   * Quaternion.AngleAxis(a[27], r.eje[2]);
        r.hueso[3].localRotation = Quaternion.AngleAxis(a[28], r.eje[3]);
        r.hueso[4].localRotation = Quaternion.AngleAxis(a[29], r.eje[4]);

        Vector3 muneca = new Vector3(a[0], a[1], a[2]), codo = new Vector3(a[6], a[7], a[8]);
        Quaternion giro = Quaternion.Euler(a[3], a[4], a[5]);

        if (estado == Estado.Pinza && der && tomado != null)
        {
            // la punta del pulgar y la del indice caen sobre el agarre del conector
            var g = (XRGrabInteractable)mano.Tomado;
            Vector3 agarre = cam.transform.InverseTransformPoint(g.GetAttachTransform(mano).position);
            Vector3 entre = r.hueso[1].InverseTransformPoint((r.punta[0].position + r.punta[1].position) * 0.5f);
            Vector3 quiero = agarre + new Vector3(0.006f, -0.008f, 0f) - giro * entre;
            Seguir(ref muneca, ref codo, quiero);
        }
        else if (!conCaja || tomado == null)
        {
            // respiracion y balanceo
            float t = Time.unscaledTime;
            muneca.y += 0.004f * Mathf.Sin(t * 1.6f + (der ? 0.6f : 0f));
            float marcha = Mathf.Clamp01(velocidad / 2.5f);
            float amplitud = marcha * 0.016f * (estado == Estado.Libre ? 1f : 0.3f);
            float s = Mathf.Sin(fase + (der ? Mathf.PI : 0f));
            Vector3 v = new Vector3(0f, amplitud * (0.5f * s + 0.35f * Mathf.Abs(Mathf.Cos(fase))), amplitud * 1.4f * s);
            float codoSigue = 0.4f;
            if (estado == Estado.Libre && carrera > 0f)
            {
                // braceo: adelante y atras alternado; al ir adelante se acerca al centro (sin cruzarlo) y sube
                Vector3 brazo = BraceoCorrer * s;
                brazo.x *= r.lado;
                v = Vector3.Lerp(v, brazo * Mathf.Clamp01(velocidad / 3.5f), carrera);
                codoSigue = Mathf.Lerp(0.4f, 0.55f, carrera);
            }
            muneca += v; codo += v * codoSigue;
        }

        if (agarre[h] > 0f)
        {
            float w = Mathf.SmoothStep(0f, 1f, agarre[h]);
            muneca = Vector3.Lerp(muneca, agarrePos[h], w);
            codo = Vector3.Lerp(codo, agarreCodo[h], w);
            giro = Quaternion.Slerp(giro, agarreGiro[h], w);
        }

        if (estado == Estado.Terminal)
        {
            // solo las puntas asoman por el margen inferior, con cualquier aumento
            float medio = Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
            float z = 0.45f, y = -medio * z - 0.052f;
            Vector3 quiero = new Vector3(-lado * medio * cam.aspect * z * 0.3f, y, z - 0.09f);
            codo += quiero - muneca; muneca = quiero;
        }

        r.estira.localPosition = new Vector3(0f, 0f, -agarreManga[h] * Mathf.SmoothStep(0f, 1f, agarre[h]));

        float baja = oculta * 0.3f;
        muneca.y -= baja; codo.y -= baja;

        Transform antebrazo = r.hueso[0], palma = r.hueso[1];
        palma.localPosition = muneca;
        palma.localRotation = giro;
        antebrazo.localPosition = muneca;
        antebrazo.localRotation = Quaternion.LookRotation(muneca - codo, giro * Vector3.up);
        r.raiz.localScale = new Vector3(escala, escala, escala);

        // nunca delante de la mira: si una punta cae en el centro, la mano baja
        if (estado != Estado.Terminal && agarre[h] <= 0f)
        {
            float sobra = 0f;
            for (int i = 0; i < 5; i++)
            {
                Vector3 p = cam.transform.InverseTransformPoint(r.punta[i].position);
                if (p.z > 0.01f && Mathf.Abs(p.x) < 0.075f * p.z && p.y > -0.085f * p.z) sobra = Mathf.Max(sobra, (p.y + 0.085f * p.z) / escala);
            }
            if (sobra > 0f) { palma.localPosition -= new Vector3(0f, sobra, 0f); antebrazo.localPosition = palma.localPosition; }
        }
    }

    // mueve muneca y codo hacia un punto del mundo (en espacio de camara), sin estirar el brazo
    static void Seguir(ref Vector3 muneca, ref Vector3 codo, Vector3 quiero)
    {
        quiero.z = Mathf.Max(quiero.z, 0.12f);
        float largo = quiero.magnitude;
        if (largo > Alcance) quiero *= Alcance / largo;
        codo += (quiero - muneca) * 0.5f;
        muneca = quiero;
    }

    // =================================================================== lo que se lleva

    // Una vez al tomar algo: decide la pose y guarda las cajas de las mallas de lo grande.
    void Cambio(Component tomado)
    {
        llevado = tomado;
        conCaja = altoCaja = false;
        piezas.Clear();
        if (tomado == null) return;
        if (tomado.GetComponent<CableConnector>() != null || tomado.GetComponent<ConectorCorriente>() != null ||
            tomado.GetComponent<Plumon>() != null) return;
        bool silla = tomado.GetComponent<SillaMovil>() != null;
        var raiz = tomado.transform;
        foreach (var f in tomado.GetComponentsInChildren<MeshFilter>())
        {
            var dibujo = f.GetComponent<MeshRenderer>();
            if (f.sharedMesh == null || dibujo == null || !dibujo.enabled || f.name.EndsWith("Colision", System.StringComparison.Ordinal)) continue;
            var b = f.sharedMesh.bounds;
            var pieza = new Bounds();
            for (int i = 0; i < 8; i++)
            {
                var c = b.center + Vector3.Scale(b.extents, new Vector3((i & 1) * 2 - 1, (i & 2) - 1, (i & 4) / 2 - 1));
                var p = raiz.InverseTransformPoint(f.transform.TransformPoint(c));
                if (i == 0) pieza = new Bounds(p, Vector3.zero); else pieza.Encapsulate(p);
            }
            if (piezas.Count == 0) caja = pieza; else caja.Encapsulate(pieza);
            piezas.Add(pieza);
        }
        if (piezas.Count == 0) return;
        Vector3 tam = Vector3.Scale(caja.size, raiz.lossyScale);
        bool grande = silla || tomado.GetComponent<EquipoMontable>() != null || tomado.GetComponent<ModoPCCargaGrande>() != null ||
                      Mathf.Max(Mathf.Abs(tam.x), Mathf.Abs(tam.y), Mathf.Abs(tam.z)) > 0.3f;
        conCaja = grande;                        // lo pequeno: pinza
        altoCaja = grande && silla;
    }

    static Vector3 Eje(int i) => i == 0 ? Vector3.right : i == 1 ? Vector3.up : Vector3.forward;

    // Coloca la mano h (0 izquierda, 1 derecha) en el canto de su lado. Falso si no se puede abarcar o no llega.
    // Marco de agarre: z = largo del canto (dedos), y = grosor (pulgar), x = hacia la derecha del jugador.
    bool Agarre(int h, Component tomado)
    {
        if (!conCaja) return false;
        Transform t = tomado.transform, c = cam.transform;
        float lado = rig[h].lado;
        Vector3 derecha = t.InverseTransformDirection(c.right);
        if (altoCaja && Mathf.Abs(derecha.x) < 0.75f) return false;   // silla de lado: pose de empujar (las manos se cruzarian)
        int ancho, grueso, largo;
        if (altoCaja) { ancho = 0; grueso = 2; largo = 1; }      // silla: respaldo de pie
        else
        {
            ancho = Mathf.Abs(derecha.x) >= Mathf.Abs(derecha.z) ? 0 : 2;
            int a = ancho == 0 ? 1 : 0, b = ancho == 0 ? 2 : 1;
            grueso = caja.size[a] <= caja.size[b] ? a : b;
            largo = 3 - ancho - grueso;
        }
        float sx = derecha[ancho] >= 0f ? 1f : -1f;
        Vector3 ejeT = Eje(grueso), ejeL = Eje(largo);
        // criterios del mundo (no de la camara: no cambian al mirar arriba o abajo). Llevado plano: pulgar
        // arriba y dedos hacia delante. De canto y en el respaldo: dedos arriba y pulgar del lado del jugador.
        Vector3 delante = origen.transform.forward, l = t.TransformDirection(ejeL), g = t.TransformDirection(ejeT);
        bool vertical = Mathf.Abs(l.y) > 0.7f;
        if (vertical ? l.y < 0f : Vector3.Dot(l, delante) < 0f) ejeL = -ejeL;
        if (vertical ? Vector3.Dot(g, delante) > 0f : g.y < 0f) ejeT = -ejeT;
        float signoL = ejeL[largo] >= 0f ? 1f : -1f;

        Vector3 punto;
        float medio, grosor;
        if (altoCaja)
        {
            // respaldo de Silla_Aula (ver SillasMovibles): 0,44 m de ancho, detras del asiento
            punto = new Vector3(-lado * sx * 0.222f, 0.86f, -0.205f);
            grosor = 0.04f;
        }
        else
        {
            float alo = caja.min[largo], ahi = caja.max[largo];
            // plano: junto al extremo cercano. De canto: bajo la cara de arriba, sin tapar los puertos
            float pos = vertical ? (signoL > 0f ? ahi - RetrasoCanto : alo + RetrasoCanto)
                                 : (signoL > 0f ? alo + RetrasoAgarre : ahi - RetrasoAgarre);
            pos = Mathf.Clamp(pos, alo + 0.05f, Mathf.Max(alo + 0.05f, ahi - 0.05f));
            // ancho y grosor de lo que de verdad hay a esa profundidad (el servidor es mas estrecho que su frontal)
            float wlo = 1e3f, whi = -1e3f, tlo = 1e3f, thi = -1e3f;
            for (int i = 0; i < piezas.Count; i++)
            {
                var b = piezas[i];
                if (pos < b.min[largo] || pos > b.max[largo]) continue;
                wlo = Mathf.Min(wlo, b.min[ancho]); whi = Mathf.Max(whi, b.max[ancho]);
                tlo = Mathf.Min(tlo, b.min[grueso]); thi = Mathf.Max(thi, b.max[grueso]);
            }
            if (whi < wlo) return false;
            grosor = thi - tlo;
            if (grosor > GrosorAgarrable) return false;
            medio = -lado * sx;                  // cara izquierda para la mano izquierda
            punto = Vector3.zero;
            punto[largo] = pos;
            punto[ancho] = medio < 0f ? wlo : whi;
            punto[grueso] = (tlo + thi) * 0.5f;
        }

        var p = pSostener;
        Quaternion marco = Quaternion.LookRotation(c.InverseTransformDirection(t.TransformDirection(ejeL)),
                                                   c.InverseTransformDirection(t.TransformDirection(ejeT)));
        Vector3 muneca = c.InverseTransformPoint(t.TransformPoint(punto)) + marco * new Vector3(p[0] * lado, p[1], p[2]);
        if (muneca.sqrMagnitude > AlcanceAgarre * AlcanceAgarre || muneca.z < 0.08f) return false;
        agarrePos[h] = muneca;
        agarreGiro[h] = marco * Quaternion.Euler(p[3], p[4] * lado, p[5] * lado);
        // antebrazo: entre seguir la linea de la mano y venir del hombro
        Vector3 hombro = c.InverseTransformDirection(origen.transform.TransformDirection(new Vector3(-lado * 0.22f, -0.28f, -0.05f)));
        Vector3 brazo = ((hombro - muneca).normalized - marco * Vector3.forward).normalized;
        agarreCodo[h] = muneca + brazo * 0.29f;
        // la manga se alarga hasta salir de la pantalla
        float medioAlto = Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad), manga = 0f;
        for (; manga < 0.9f; manga += 0.05f)
        {
            Vector3 fin = muneca + brazo * (0.42f + manga);
            if (fin.z < 0.12f || fin.y < -medioAlto * fin.z - 0.07f) break;
        }
        agarreManga[h] = manga;
        return true;
    }

    // Una silla suelta rodando pegada a las piernas y delante: se esta empujando con el cuerpo.
    bool SillaDelante(Vector3 pie)
    {
        if (cc == null || velocidad < 0.15f) return false;
        Vector3 frente = origen.transform.forward;
        var sillas = SillaMovil.Todas;
        for (int i = 0; i < sillas.Count; i++)
        {
            var s = sillas[i];
            if (s == null || s.Agarrada || s.SinJugador) continue;
            Vector3 d = s.transform.position - pie;
            d.y = 0f;
            if (d.sqrMagnitude > 1.2f || Vector3.Dot(frente, d) < 0.25f) continue;
            if (s.DistanciaPlana(pie) < cc.radius + 0.14f) return true;
        }
        return false;
    }
}
