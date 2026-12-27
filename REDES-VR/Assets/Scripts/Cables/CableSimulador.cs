// =============================================================================
// CableSimulador.cs  -  REDES-VR (cables v5)
// Un solo comportamiento para todos los largos: cadena de particulas (cuerda que no se estira).
// Matematica pura: no usa Physics (se prueba fuera de Unity).
//  - Paso fijo (180 Hz). Segmentos cortos junto a los conectores y largos en el medio (hasta 7,5 cm),
//    asi un cable de 13,5 m son unas 200 particulas.
//  - Colision solo VISUAL contra cajas estaticas ('solidos'), piso y muros (Recintos). No empuja nada.
//  - Forma inicial: cuelga en curva; lo que sobra queda en ochos suaves sobre la superficie de abajo.
//  - Los extremos siguen al conector con velocidad limitada: sin saltos (salvo teletransporte).
//  - Sin asignaciones por frame.
// =============================================================================
using System.Collections.Generic;
using UnityEngine;

public sealed class CableSimulador
{
    /// <summary>Caja estatica que el cable no atraviesa a la vista.</summary>
    public struct Solido
    {
        public Vector3 c, e;              // centro y semiejes (locales)
        public Quaternion q, qi;
        public bool girado;
        public Vector3 min, max;          // caja en mundo

        public static Solido Caja(Vector3 min, Vector3 max) =>
            new Solido { c = (min + max) * 0.5f, e = (max - min) * 0.5f, q = Quaternion.identity, qi = Quaternion.identity, min = min, max = max };
    }

    // Tabiques entre salas (los del pasillo, aula y almacen no tienen collider): mismos datos que Recintos.
    static readonly Solido[] tabiques =
    {
        Tabique(-4.2f, -0.38f, -5.2f, -5f),     Tabique(0.38f, 4.2f, -5.2f, -5f),
        Tabique(-6.5f, -0.42f, -11.35f, -11.2f), Tabique(0.42f, 1.5f, -11.35f, -11.2f),
        Tabique(-1.1f, -1f, -11.1f, -7.85f),    Tabique(-1.1f, -1f, -6.95f, -5.3f),
    };
    static Solido Tabique(float x0, float x1, float z0, float z1) => Solido.Caja(new Vector3(x0, 0f, z0), new Vector3(x1, 3.2f, z1));

    // ---- parametros
    public float radio = 0.0029f;
    public float radioMin = 0.037f;          // radio de curvatura minimo en los conectores
    public float radioSuave = 0.085f;        // radio que se busca a mayor escala (lazos y vueltas suaves)
    public float rigidez = 0.3f;
    public float amortiguacion = 2.2f;       // 1/s, rozamiento con el aire
    public float amortiguacionInterna = 0.12f;
    public float rozamiento = 0.6f;
    public float tramoRecto = 0.033f;        // salida tangente desde 3 mm dentro de la bota
    public float fase;                       // 0..1, estable por cable
    public bool carril;                      // dos extremos enchufados en paralelo: cada cable en su plano
    public bool usarPiso = true; public float pisoY;
    public bool acotar;                      // no atravesar los muros (Recintos)
    public IList<Solido> solidos;
    public bool ligero;                      // este cable se come el presupuesto: menos barridos (mismo paso)
    const float h = H;
    /// <summary>Se lee en el hilo principal: Asentar() corre en otro y alli no se puede usar Physics.</summary>
    public Vector3 gravedad = new Vector3(0f, -9.81f, 0f);
    bool solo;                               // asentando en segundo plano: sin contacto con otros cables
    float caeT;                              // un extremo suelto va cayendo: el cable cae con el

    public const float H = 1f / 180f;
    public const float Dentro = 0.003f;
    public const int MaxParticulas = 260;
    const int MaxSubpasos = 9;               // 50 ms: con un tiron de fotograma no se recupera todo de golpe
    const float PasoCorto = 0.022f, PasoLargo = 0.075f;
    const float SeguirMax = 6f;              // m/s: velocidad maxima con la que un extremo alcanza a su conector
    const float SaltoTeletransporte = 1.2f;  // m

    // ---- estado
    public readonly Vector3[] x = new Vector3[MaxParticulas];
    readonly Vector3[] prev = new Vector3[MaxParticulas], ini = new Vector3[MaxParticulas], tmp = new Vector3[MaxParticulas],
                       vel = new Vector3[MaxParticulas], guia = new Vector3[MaxParticulas];
    readonly float[] r0 = new float[MaxParticulas];     // largo nominal del segmento i (i..i+1)
    readonly float[] r = new float[MaxParticulas];      // largo actual
    readonly float[] s = new float[MaxParticulas];      // arco acumulado
    readonly float[] w = new float[MaxParticulas];      // 0 = fija
    public int N { get; private set; }
    public int K { get; private set; }                  // particulas fijas en cada extremo
    float largo, largoBase, rMax;
    Vector3 salA, dirA, salB, dirB;                     // salida actual (ya seguida)
    Vector3 ancA, ancB;                                 // conector que se esta siguiendo
    float acum, quieto, sinMover, guiaT;
    public float VelMax { get; private set; }
    public bool Dormido => quieto >= 0.4f;
    public bool Guiando => guiaT > 0f;
    /// <summary>true si el ultimo Avanzar rehizo la forma (teletransporte): no fundir ni tirar.</summary>
    public bool Rehecho { get; private set; }
    public float LargoActual => largo;
    /// <summary>Extremo que no sujeta nadie y esta siendo arrastrado: va libre y el conector lo sigue.</summary>
    public bool sueltoA, sueltoB;
    int Lo => sueltoA ? 0 : K;
    int Hi => sueltoB ? N : N - K;
    public Bounds Caja { get; private set; }
    public bool Activo;

    /// <summary>Cables registrados (contacto cable-cable contra los dormidos).</summary>
    public static readonly List<CableSimulador> Todos = new List<CableSimulador>(64);

    // ---- contactos
    const int PorParticula = 4, MaxCerca = 96;
    readonly Solido[] cerca = new Solido[MaxCerca];
    readonly int[] cand = new int[MaxParticulas * PorParticula];
    readonly byte[] ncand = new byte[MaxParticulas];
    readonly bool[] toca = new bool[MaxParticulas];
    readonly Vector3[] nc = new Vector3[MaxParticulas];
    readonly float[] dc = new float[MaxParticulas];
    readonly bool[] conCable = new bool[MaxParticulas];
    int nCerca;

    // ------------------------------------------------------------------ segmentos
    void Segmentar(float l)
    {
        largo = largoBase = l;
        float hmax = Mathf.Clamp(l / 170f, PasoCorto, PasoLargo);
        // la mitad: crece de PasoCorto a hmax desde el extremo
        int medio = 0; float suma = 0f, h = PasoCorto;
        while (suma < l * 0.5f && medio < MaxParticulas / 2 - 2)
        {
            r0[medio++] = h; suma += h;
            h = Mathf.Min(hmax, h * 1.25f);
        }
        if (medio < 4) { medio = 4; for (int i = 0; i < 4; i++) r0[i] = l / 8f; suma = l * 0.5f; }
        int seg = medio * 2;
        for (int i = 0; i < medio; i++) r0[seg - 1 - i] = r0[i];
        float f = l / (suma * 2f);
        for (int i = 0; i < seg; i++) r0[i] *= f;
        N = seg + 1;
        Medir(1f);
        K = 1;
        while (K < N / 3 && s[K - 1] < tramoRecto - 0.004f) K++;
        K = Mathf.Max(2, K);
        Pesos();
    }

    void Pesos() { for (int i = 0; i < N; i++) w[i] = i < Lo || i >= Hi ? 0f : 1f; }

    void Medir(float f)
    {
        s[0] = 0f; rMax = 0f;
        for (int i = 0; i < N - 1; i++)
        {
            r[i] = r0[i] * f; s[i + 1] = s[i] + r[i];
            if (r[i] > rMax) rMax = r[i];
        }
    }

    void CambiarLargo(float l)
    {
        float f = l / largoBase;
        if (f > 1.3f || f < 0.77f)
        {
            int viejo = N;
            for (int i = 0; i < viejo; i++) tmp[i] = x[i];
            Segmentar(l);
            Repartir(tmp, viejo, x);
            for (int i = 0; i < N; i++) prev[i] = x[i];
        }
        else { largo = l; Medir(f); }
    }

    /// <summary>Coloca src (n puntos) en dst a las mismas fracciones de arco que las particulas.</summary>
    public void Repartir(Vector3[] src, int n, Vector3[] dst)
    {
        float total = 0f;
        for (int i = 1; i < n; i++) total += Vector3.Distance(src[i - 1], src[i]);
        int k = 1; float ac = 0f, seg = Vector3.Distance(src[0], src[1]);
        float total_s = Mathf.Max(1e-6f, s[N - 1]);
        for (int i = 0; i < N; i++)
        {
            float obj = total * s[i] / total_s;
            while (k < n - 1 && ac + seg < obj) { ac += seg; k++; seg = Vector3.Distance(src[k - 1], src[k]); }
            dst[i] = Vector3.Lerp(src[k - 1], src[k], seg > 1e-7f ? Mathf.Clamp01((obj - ac) / seg) : 0f);
        }
    }

    void Extremos(Vector3 a, Vector3 dA, Vector3 b, Vector3 dB)
    {
        ancA = a; ancB = b; dirA = dA; dirB = dB;
        salA = a - dA * Dentro; salB = b - dB * Dentro;
    }

    // ------------------------------------------------------------------ inicio
    /// <summary>a/b = punto de salida (CableAnchor) y dA/dB = direccion en la que SALE el cable.
    /// paso = puntos por los que conviene que pase (puertas, esquinas, borde de mesa), de a hacia b.</summary>
    public void Iniciar(Vector3 a, Vector3 dA, Vector3 b, Vector3 dB, float largoCable, IList<Vector3> paso = null)
    {
        Segmentar(Mathf.Max(0.08f, largoCable));
        Extremos(a, dA, b, dB);
        Forma(x, paso);
        for (int i = 0; i < N; i++) { prev[i] = x[i]; toca[i] = false; }
        acum = quieto = sinMover = guiaT = 0f; VelMax = 0f;
        CalcularCaja();
    }

    /// <summary>Coloca las particulas sobre un recorrido dado, sin velocidad.</summary>
    public void Sembrar(Vector3[] camino, int m, float largoCable, Vector3 a, Vector3 dA, Vector3 b, Vector3 dB)
    {
        float l = Mathf.Max(0.08f, largoCable);
        if (N < 2 || Mathf.Abs(l - largo) > 0.001f) Segmentar(l);
        Extremos(a, dA, b, dB);
        Repartir(camino, m, x);
        for (int i = 0; i < N; i++) prev[i] = x[i];
        acum = quieto = 0f; VelMax = 0f;
        CalcularCaja();
    }

    /// <summary>Superficie (piso o tapa de una caja) que queda debajo del punto.</summary>
    public float Apoyo(Vector3 p)
    {
        float y = usarPiso ? pisoY : p.y - 3f;
        if (solidos != null)
            for (int i = 0; i < solidos.Count; i++)
            {
                var c = solidos[i];
                if (c.max.y > y && c.max.y <= p.y + 0.03f && p.x >= c.min.x && p.x <= c.max.x && p.z >= c.min.z && p.z <= c.max.z) y = c.max.y;
            }
        return y;
    }

    // Caja sobre la que esta el punto (para que los lazos no se salgan de la mesa).
    bool Tablero(Vector3 p, float y, out Vector3 min, out Vector3 max)
    {
        min = max = Vector3.zero;
        if (solidos == null) return false;
        for (int i = 0; i < solidos.Count; i++)
        {
            var c = solidos[i];
            if (Mathf.Abs(c.max.y - y) < 0.002f && p.x >= c.min.x && p.x <= c.max.x && p.z >= c.min.z && p.z <= c.max.z) { min = c.min; max = c.max; return true; }
        }
        return false;
    }

    readonly List<Vector3> linea = new List<Vector3>(400);
    static Vector3 Plano(Vector3 v) { v.y = 0f; return v; }

    static float Largura(List<Vector3> l)
    {
        float t = 0f;
        for (int i = 1; i < l.Count; i++) t += Vector3.Distance(l[i - 1], l[i]);
        return t;
    }

    static Vector3 Bez(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float t, float comba)
    {
        float u = 1f - t;
        Vector3 q = a * (u * u * u) + b * (3f * u * u * t) + c * (3f * u * t * t) + d * (t * t * t);
        q.y -= comba * 4f * t * u;
        return q;
    }

    // Forma en reposo aproximada: curva colgando o, si toca abajo, apoyada con el sobrante en ochos.
    void Forma(Vector3[] dst, IList<Vector3> paso)
    {
        float recto = s[K - 1];
        Vector3 p0 = salA + dirA * recto, p3 = salB + dirB * recto;
        float libre = largo - 2f * recto;
        float cuerda = Vector3.Distance(p0, p3);
        linea.Clear();
        linea.Add(salA); linea.Add(p0);

        bool colgando = false;
        if (paso == null || paso.Count == 0)
        {
            float brazo = Mathf.Clamp(cuerda * 0.35f, radioMin * 2f, 0.12f);
            Vector3 p1 = p0 + dirA * brazo, p2 = p3 + dirB * brazo;
            float lo = 0f, hi = largo * 0.6f;
            for (int it = 0; it < 18; it++)
            {
                float m = (lo + hi) * 0.5f, l = 0f; Vector3 ant = p0;
                for (int i = 1; i <= 24; i++) { Vector3 q = Bez(p0, p1, p2, p3, i / 24f, m); l += Vector3.Distance(ant, q); ant = q; }
                if (l < libre) lo = m; else hi = m;
            }
            colgando = true;
            for (int i = 1; i < 40 && colgando; i++)
            {
                Vector3 q = Bez(p0, p1, p2, p3, i / 40f, lo);
                Vector3 alto = q; alto.y = Mathf.Max(p0.y, p3.y);
                float suelo = Apoyo(alto);
                if ((q.y < suelo + radio && suelo < Mathf.Min(p0.y, p3.y) + 0.02f) || (usarPiso && q.y < pisoY + radio)) colgando = false;
            }
            if (colgando) for (int i = 1; i < 40; i++) linea.Add(Bez(p0, p1, p2, p3, i / 40f, lo));
        }
        if (!colgando) Tendido(p0, p3, libre, paso);

        linea.Add(p3); linea.Add(salB);
        int n = linea.Count;
        if (n > puntos.Length) puntos = new Vector3[n + 64];
        linea.CopyTo(puntos);
        Repartir(puntos, n, dst);
        for (int i = 0; i < K; i++) { dst[i] = salA + dirA * s[i]; dst[N - 1 - i] = salB + dirB * s[i]; }
        // redondear las esquinas sin perder los apoyos
        for (int it = 0; it < 2; it++)
            for (int i = K; i < N - K; i++)
            {
                Vector3 q = Vector3.Lerp(dst[i], (dst[i - 1] + dst[i + 1]) * 0.5f, 0.45f);
                if (usarPiso && q.y < pisoY + radio) q.y = pisoY + radio;
                dst[i] = q;
            }
    }
    Vector3[] puntos = new Vector3[512];

    // Baja junto a cada extremo, va por la superficie de abajo y deja el sobrante en ochos a mitad de camino.
    void Tendido(Vector3 p0, Vector3 p3, float libre, IList<Vector3> paso)
    {
        Vector3 ab = Plano(p3 - p0);
        Vector3 hacia = ab.sqrMagnitude > 1e-4f ? ab.normalized : Plano(dirA).sqrMagnitude > 1e-4f ? Plano(dirA).normalized : new Vector3(1f, 0f, 0f);
        float caeA = Mathf.Min(0.12f, ab.magnitude * 0.3f);
        Vector3 qa = p0 + hacia * caeA + Plano(dirA) * 0.04f, qb = p3 - hacia * caeA + Plano(dirB) * 0.04f;
        // conector sobre una mesa: el cable se apoya en ella antes de buscar el canto
        float piso = usarPiso ? pisoY : -100f;
        if (Apoyo(p0) > piso + 0.05f) qa = p0;
        if (Apoyo(p3) > piso + 0.05f) qb = p3;
        qa.y = Apoyo(new Vector3(qa.x, p0.y, qa.z)) + radio;
        qb.y = Apoyo(new Vector3(qb.x, p3.y, qb.z)) + radio;
        int primero = linea.Count;
        linea.Add(qa);
        // si un extremo queda sobre una mesa o mueble, se baja por su canto (no a traves de el)
        bool directo = paso == null || paso.Count == 0;
        if (directo && Mathf.Abs(qa.y - qb.y) > 0.02f) Canto(qa, qb, false);
        if (paso != null)
            for (int i = 0; i < paso.Count; i++) linea.Add(paso[i]);
        if (directo && Mathf.Abs(qa.y - qb.y) > 0.02f) Canto(qb, qa, true);
        linea.Add(qb);

        float falta = libre - (Largura(linea) - Vector3.Distance(linea[0], linea[1]) + Vector3.Distance(p0, qa) + Vector3.Distance(qb, p3));
        if (falta < 0.06f) return;

        // tramo apoyado mas largo: ahi van los lazos
        int k = primero; float mejor = -1f;
        for (int q = primero; q < linea.Count - 1; q++)
        {
            float d = Plano(linea[q + 1] - linea[q]).magnitude - Mathf.Abs(linea[q + 1].y - linea[q].y) * 2f;
            if (d > mejor) { mejor = d; k = q; }
        }
        Lazos(k, falta, hacia);
    }

    // El sobrante, en ochos a mitad del tramo k de 'linea'.
    void Lazos(int k, float falta, Vector3 hacia, bool exacto = false)
    {
        Vector3 u = linea[k], v = linea[k + 1];
        Vector3 medio = (u + v) * 0.5f;
        Vector3 eje = Plano(v - u).sqrMagnitude > 1e-4f ? Plano(v - u).normalized : hacia;
        Vector3 lat = new Vector3(-eje.z, 0f, eje.x);
        float alto = Apoyo(new Vector3(medio.x, Mathf.Max(u.y, v.y), medio.z));
        medio.y = alto + radio;

        float radioLazo = Mathf.Clamp(falta / 6.2832f, 0.07f, 0.17f);
        if (Tablero(medio, alto, out var mn, out var mx))
        {
            radioLazo = Mathf.Max(0.05f, Mathf.Min(radioLazo, Mathf.Min(mx.x - mn.x, mx.z - mn.z) * 0.22f));
            float m = radioLazo * 2f + 0.01f;
            if (mx.x - mn.x > m * 2f) medio.x = Mathf.Clamp(medio.x, mn.x + m, mx.x - m);
            if (mx.z - mn.z > m * 2f) medio.z = Mathf.Clamp(medio.z, mn.z + m, mx.z - m);
        }
        float vuelta = 6.2832f * radioLazo;
        // forma fija (sin fisica que la corrija): vueltas enteras que suman justo lo que sobra
        if (exacto && falta > 0.45f)
        {
            radioLazo = falta / (6.2832f * Mathf.CeilToInt(falta / (6.2832f * 0.17f)));
            vuelta = 6.2832f * radioLazo;
        }
        int lazos = (int)(falta / vuelta + 0.001f);
        float resto = falta - lazos * vuelta;

        int at = k + 1;
        linea.Insert(at++, medio);
        for (int n = 0; n < lazos && linea.Count < 360; n++)
        {
            float lado = n % 2 == 0 ? 1f : -1f;                       // alternados: un ocho
            float rl = radioLazo * (exacto ? 1f : 1f - 0.012f * (n % 5));
            Vector3 centro = medio + lat * (lado * rl);
            for (int i = 1; i <= 16; i++)
            {
                float ang = i * (6.2832f / 16f);
                Vector3 q = centro - lat * (lado * rl * Mathf.Cos(ang)) + eje * (rl * Mathf.Sin(ang));
                q.y = medio.y + (n % 3) * 0.0012f;
                linea.Insert(at++, q);
            }
        }
        if (resto < 0.03f) return;
        // lo que no llena una vuelta: una panza lateral
        float amp = Mathf.Min(0.2f, Mathf.Sqrt(resto * 0.12f));
        Vector3 fin = linea[at];
        for (int i = 1; i <= 7; i++)
        {
            float t = i / 8f;
            Vector3 q = Vector3.Lerp(medio, fin, t) - lat * (amp * Mathf.Sin(t * 3.14159f));
            q.y = Mathf.Max(q.y, Apoyo(new Vector3(q.x, medio.y + 0.02f, q.z)) + radio);
            linea.Insert(at++, q);
        }
    }

    /// <summary>Forma fija (sin fisica) por unos puntos, de largo l, con el sobrante apoyado en el tramo k.
    /// Devuelve cuantos puntos deja en dst.</summary>
    public int Trazar(List<Vector3> claves, int k, float l, Vector3[] dst)
    {
        linea.Clear();
        linea.AddRange(claves);
        float falta = l - Largura(linea);
        if (falta >= 0.06f) Lazos(k, falta, new Vector3(1f, 0f, 0f), true);
        float total = Largura(linea), ds = Mathf.Max(0.02f, total / (dst.Length - 2));
        int n = 0; float queda = 0f;
        dst[n++] = linea[0];
        for (int i = 1; i < linea.Count && n < dst.Length - 1; i++)
        {
            Vector3 a = linea[i - 1], b = linea[i];
            float largoTramo = Vector3.Distance(a, b), t = ds - queda;
            while (t < largoTramo && n < dst.Length - 1) { dst[n++] = Vector3.Lerp(a, b, t / largoTramo); t += ds; }
            queda = largoTramo - (t - ds);
        }
        dst[n++] = linea[linea.Count - 1];
        for (int it = 0; it < 2; it++)
            for (int i = 2; i < n - 2; i++)
            {
                Vector3 q = Vector3.Lerp(dst[i], (dst[i - 1] + dst[i + 1]) * 0.5f, 0.5f);
                if (usarPiso && q.y < pisoY + radio) q.y = pisoY + radio;
                dst[i] = q;
            }
        return n;
    }

    // Puntos para pasar del apoyo de 'alto' al de 'bajo' por el borde de la caja en la que esta.
    void Canto(Vector3 alto, Vector3 bajo, bool alReves)
    {
        if (alto.y <= bajo.y || !Tablero(alto, Apoyo(alto), out var mn, out var mx)) return;
        Vector3 d = Plano(bajo - alto);
        if (d.sqrMagnitude < 1e-4f) return;
        float t = 1f;
        if (d.x > 1e-5f) t = Mathf.Min(t, (mx.x - alto.x) / d.x); else if (d.x < -1e-5f) t = Mathf.Min(t, (mn.x - alto.x) / d.x);
        if (d.z > 1e-5f) t = Mathf.Min(t, (mx.z - alto.z) / d.z); else if (d.z < -1e-5f) t = Mathf.Min(t, (mn.z - alto.z) / d.z);
        if (t >= 1f) return;
        Vector3 borde = alto + d * t + d.normalized * 0.025f;
        borde.y = alto.y;
        Vector3 abajo = borde; abajo.y = bajo.y;
        if (alReves) { linea.Add(abajo); linea.Add(borde); }
        else { linea.Add(borde); linea.Add(abajo); }
    }

    // ------------------------------------------------------------------ rescate
    /// <summary>El cable quedo enganchado: en 1 s se lleva suavemente a una forma libre (sin salto).</summary>
    public void Guiar(IList<Vector3> paso = null)
    {
        if (N < 2) return;
        Forma(guia, paso);
        guiaT = 1.0f; quieto = 0f;
    }

    // ------------------------------------------------------------------ avance
    public void Despertar() { quieto = 0f; sinMover = 0f; }

    public void Avanzar(float dt, Vector3 a, Vector3 dA, Vector3 b, Vector3 dB, float largoCable)
    {
        Rehecho = false;
        float obj = Mathf.Max(0.08f, largoCable);
        if (!(dt > 0f)) return;
        // extremo libre: manda la cuerda, no el conector
        if (sueltoA && N > 1) { a = x[0]; dA = dirA; ancA = a; }
        if (sueltoB && N > 1) { b = x[N - 1]; dB = dirB; ancB = b; }
        float sa = Vector3.Distance(a, ancA), sb = Vector3.Distance(b, ancB);
        if (N < 2 || sa > SaltoTeletransporte || sb > SaltoTeletransporte)
        {
            Iniciar(a, dA, b, dB, obj);
            Rehecho = true;
            return;
        }
        dt = Mathf.Min(dt, MaxSubpasos * H);
        if (Mathf.Abs(obj - largo) > 1e-4f) CambiarLargo(Mathf.MoveTowards(largo, obj, 1.2f * dt));

        // los extremos alcanzan al conector sin saltar
        float v = SeguirMax * dt;
        Vector3 nA = Acercar(ancA, a, v), nB = Acercar(ancB, b, v);
        Vector3 ndA = Girar(dirA, dA, 30f * dt), ndB = Girar(dirB, dB, 30f * dt);
        bool movidos = (nA - ancA).sqrMagnitude > 4e-8f || (nB - ancB).sqrMagnitude > 4e-8f;
        // bajando a mas de 0,3 m/s (un conector que se suelta): se quita el freno del aire un momento
        if ((!sueltoA && ancA.y - nA.y > 0.3f * dt) || (!sueltoB && ancB.y - nB.y > 0.3f * dt)) caeT = 0.3f;
        else caeT -= dt;
        if (movidos) { sinMover = 0f; quieto = 0f; } else sinMover += dt;
        Vector3 antA = salA, antDA = dirA, antB = salB, antDB = dirB;
        Extremos(nA, ndA, nB, ndB);

        // tirante: si la mano separa los extremos mas que el cable, se dibuja recto (no explota)
        float libre = Mathf.Max(0.01f, largo - 2f * s[K - 1]);
        float cuerda = Vector3.Distance(salA + dirA * s[K - 1], salB + dirB * s[K - 1]);
        bool estirado = !sueltoA && !sueltoB && cuerda * 1.002f > libre;
        Pesos();
        if (estirado) Medir(largo / largoBase * (cuerda * 1.002f / libre));

        acum += dt;
        int pasos = Mathf.Min(MaxSubpasos, (int)(acum / h + 1e-3f));
        if (pasos == 0) { if (estirado) Medir(largo / largoBase); return; }
        acum = Mathf.Max(0f, acum - pasos * h);

        for (int i = 0; i < N; i++) ini[i] = x[i];
        if (guiaT > 0f)
        {
            guiaT -= pasos * h;
            float m = 1.4f * pasos * h;
            for (int i = Lo; i < Hi; i++) { Vector3 q = Acercar(x[i], guia[i], m); prev[i] += q - x[i]; x[i] = q; }
            sinMover = 0f;
        }
        Cercanos();
        // quieto desde hace rato: se frena mas y termina de asentarse (nunca se queda temblando)
        float freno = (caeT > 0f ? Mathf.Min(0.3f, amortiguacion) : amortiguacion) + Mathf.Max(0f, sinMover - 0.8f) * 12f;
        for (int p = 1; p <= pasos; p++)
        {
            float t = p / (float)pasos;
            Subpaso(Vector3.Lerp(antA, salA, t), Girar(antDA, dirA, t), Vector3.Lerp(antB, salB, t), Girar(antDB, dirB, t), freno);
        }
        if (estirado) Medir(largo / largoBase);

        float dtSim = pasos * h, m2 = 0f;
        for (int i = 0; i < N; i++)
        {
            float d2 = (x[i] - ini[i]).sqrMagnitude;
            if (!(d2 < 4f)) { Iniciar(a, dA, b, dB, obj); Rehecho = true; return; }     // NaN o explosion
            if (d2 > m2) m2 = d2;
        }
        VelMax = Mathf.Sqrt(m2) / dtSim;
        if (guiaT <= 0f && (VelMax < 0.015f || sinMover > 2.2f)) quieto += dtSim; else quieto = 0f;
        CalcularCaja();
    }

    /// <summary>Deja el cable ya quieto, sin mostrarlo. Matematica pura: puede correr en otro hilo
    /// ('solidos' debe ser una copia propia).</summary>
    public void Asentar(float maximo = 8f)
    {
        solo = true; ligero = false;
        Vector3 a = ancA, dA = dirA, b = ancB, dB = dirB;
        float l = largo;
        const float paso = 1f / 60f;
        for (float t = 0f; t < maximo && !Dormido; t += paso) Avanzar(paso, a, dA, b, dB, l);
        for (int i = 0; i < N; i++) prev[i] = x[i];
        quieto = 0.4f; VelMax = 0f; caeT = 0f; acum = 0f;
        solo = false;
    }

    static Vector3 Acercar(Vector3 de, Vector3 a, float max)
    {
        Vector3 d = a - de;
        float l = d.magnitude;
        return l <= max || l < 1e-7f ? a : de + d * (max / l);
    }

    static Vector3 Girar(Vector3 de, Vector3 a, float t)
    {
        if (t >= 1f) return a;
        Vector3 v = Vector3.Lerp(de, a, t);
        return v.sqrMagnitude > 1e-6f ? v.normalized : a;
    }

    void Subpaso(Vector3 pa, Vector3 da, Vector3 pb, Vector3 db, float freno)
    {
        float keep = 1f / (1f + freno * h);
        Vector3 g = gravedad * (h * h);
        float vmax = 4f * h;
        int fin = Hi;
        for (int i = 0; i < N; i++) vel[i] = x[i] - prev[i];
        for (int i = Lo; i < fin; i++)
        {
            Vector3 v = (vel[i] + ((vel[Mathf.Max(0, i - 1)] + vel[Mathf.Min(N - 1, i + 1)]) * 0.5f - vel[i]) * amortiguacionInterna) * keep;
            float m2 = v.sqrMagnitude;
            if (m2 > vmax * vmax) v *= vmax / Mathf.Sqrt(m2);
            prev[i] = x[i];
            x[i] += v + g;
        }
        for (int i = 0; i < K; i++)
        {
            if (!sueltoA) prev[i] = x[i] = pa + da * s[i];
            if (!sueltoB) prev[N - 1 - i] = x[N - 1 - i] = pb + db * s[i];
        }
        Flexion(rigidez * 0.5f);
        Distancias(); Distancias();
        Suavizar();
        if (carril && !sueltoA && !sueltoB) Carril(pa, da, pb);
        Anclas();
        Limitar();
        Contactos(true);
        Flexion(0f);
        Distancias();
        if (caeT > 0f) Caer();
        Limitar();
        Contactos(false);
        Flexion(0f);
        // tramos largos colgando: mas barridos para que el peso no los estire (son muy baratos)
        for (int it = ligero ? 6 : 0; it < 10; it++) Distancias();
        Limitar();
        Contactos(false);
    }

    // Mientras cae un conector, nada que no este apoyado queda por encima de los dos extremos (sin joroba).
    void Caer()
    {
        float tope = Mathf.Max(salA.y, salB.y) + 0.03f;
        for (int i = Lo; i < Hi; i++)
        {
            if (toca[i] || x[i].y <= tope) continue;
            float baja = x[i].y - Mathf.Max(tope, x[i].y - 0.02f);
            x[i].y -= baja; prev[i].y = x[i].y;
        }
    }

    // Lo que esta en el piso no se levanta por la rigidez (nada de aros de pie al tirar de un lazo).
    Vector3 Tumbado(int i, Vector3 d)
    {
        if (d.y > 0f && usarPiso && x[i].y < pisoY + 0.03f) d.y = 0f;
        return d;
    }

    // Ni muy estirado puede una particula moverse mas de 3 cm por paso: nunca salta al otro lado de un muro.
    void Limitar()
    {
        const float max = 0.03f;
        for (int i = Lo; i < Hi; i++)
        {
            float dx = x[i].x - prev[i].x, dy = x[i].y - prev[i].y, dz = x[i].z - prev[i].z;
            float m2 = dx * dx + dy * dy + dz * dz;
            if (m2 <= max * max) continue;
            float f = max / Mathf.Sqrt(m2);
            x[i] = new Vector3(prev[i].x + dx * f, prev[i].y + dy * f, prev[i].z + dz * f);
        }
    }

    // Patch cord entre puertos vecinos: el sobrante cae en el plano de sus dos puertos, sin cruzarse.
    void Carril(Vector3 pa, Vector3 da, Vector3 pb)
    {
        Vector3 lat = Vector3.Cross(Vector3.up, da);
        if (lat.sqrMagnitude < 0.1f) return;
        lat.Normalize();
        float a = Vector3.Dot(lat, pa), b = Vector3.Dot(lat, pb);
        for (int i = K; i < N - K; i++)
        {
            float t = (i - K + 1) / (float)(N - 2 * K + 1);
            x[i] += lat * ((a + (b - a) * t - Vector3.Dot(lat, x[i])) * 0.02f);
        }
    }

    // Ida y vuelta: la tension llega de punta a punta en un solo barrido.
    void Distancias()
    {
        int m = N - 1;
        for (int k = 0; k < m; k++) Distancia(k);
        for (int k = m - 1; k >= 0; k--) Distancia(k);
    }

    void Distancia(int j)
    {
        float wa = w[j], wb = w[j + 1], t = wa + wb;
        if (t == 0f) return;
        float dx = x[j + 1].x - x[j].x, dy = x[j + 1].y - x[j].y, dz = x[j + 1].z - x[j].z;
        float l = Mathf.Sqrt(dx * dx + dy * dy + dz * dz);
        if (l < 1e-7f) return;
        float f = (l - r[j]) / (l * t);
        x[j].x += dx * f * wa; x[j].y += dy * f * wa; x[j].z += dz * f * wa;
        x[j + 1].x -= dx * f * wb; x[j + 1].y -= dy * f * wb; x[j + 1].z -= dz * f * wb;
    }

    // Tripletas: flecha maxima = l1*l2/(2R), o sea radio >= R.
    void Flexion(float suave)
    {
        for (int i = Lo - 1; i <= Hi; i++)
        {
            if (i < 1 || i > N - 2) continue;
            float wa = w[i - 1], wb = w[i], wc = w[i + 1];
            if (wa + wb + wc == 0f) continue;
            float l1 = r[i - 1], l2 = r[i], u = l1 / (l1 + l2);
            Vector3 v = x[i] - (x[i - 1] + (x[i + 1] - x[i - 1]) * u);
            float h = v.magnitude;
            if (h < 1e-7f) continue;
            // en el medio (segmentos largos) el radio crece: nada de picos ni zigzag
            float rmin = Mathf.Max(radioMin, Mathf.Min(l1, l2) * 1.6f);
            float hmax = l1 * l2 / (2f * rmin);
            float corr = h > hmax ? h - hmax + hmax * suave : h * suave;
            if (corr <= 0f) continue;
            float den = wa * (1f - u) * (1f - u) + wb + wc * u * u;
            if (den == 0f) continue;
            Vector3 c = v * (corr / (h * den));
            x[i] += Tumbado(i, c * -wb);
            x[i - 1] += Tumbado(i - 1, c * ((1f - u) * wa));
            x[i + 1] += Tumbado(i + 1, c * (u * wc));
        }
    }

    // Radio a mayor escala: dos puntos separados un arco no pueden acercarse mas que la cuerda de ese arco.
    void Suavizar()
    {
        for (int i = Lo; i < Hi; i += 2)
        {
            int a = i - 3, b = i + 3;
            if (a < 0 || b >= N) continue;
            float arco = s[b] - s[a];
            float ang = Mathf.Min(2.6f, arco / radioSuave);
            float minimo = arco * (1f - ang * ang / 24f);
            Vector3 d = x[b] - x[a];
            float l2 = d.sqrMagnitude;
            if (l2 >= minimo * minimo || l2 < 1e-8f) continue;
            float t = w[a] + w[b];
            if (t == 0f) continue;
            float l = Mathf.Sqrt(l2);
            Vector3 c = d * (0.25f * (minimo - l) / (l * t));
            x[a] += Tumbado(a, c * -w[a]);
            x[b] += Tumbado(b, c * w[b]);
        }
    }

    // Ninguna particula puede quedar mas lejos de un extremo que el cable que las une (sin estiramiento).
    void Anclas()
    {
        Vector3 a = x[K - 1], b = x[N - K];
        float sa = s[K - 1], sb = s[N - K];
        for (int i = K; i < N - K; i++)
        {
            if (!sueltoA) Recortar(i, a, s[i] - sa);
            if (!sueltoB) Recortar(i, b, sb - s[i]);
        }
        for (int i = 0; i < K; i++)
        {
            if (sueltoA) Recortar(i, b, sb - s[i]);
            if (sueltoB) Recortar(N - 1 - i, a, s[N - 1 - i] - sa);
        }
    }
    void Recortar(int i, Vector3 c, float max)
    {
        Vector3 d = x[i] - c;
        float m2 = d.sqrMagnitude;
        if (m2 > max * max) x[i] = c + d * (max / Mathf.Sqrt(m2));
    }

    // ------------------------------------------------------------------ colision (solo del cable)
    void CalcularCaja()
    {
        Vector3 mn = x[0], mx = x[0];
        for (int i = 1; i < N; i++) { mn = Vector3.Min(mn, x[i]); mx = Vector3.Max(mx, x[i]); }
        var b = new Bounds((mn + mx) * 0.5f, mx - mn);
        b.Expand(radio * 2f);
        Caja = b;
    }

    static bool Toca(in Solido c, Vector3 mn, Vector3 mx) =>
        c.min.x <= mx.x && c.max.x >= mn.x && c.min.y <= mx.y && c.max.y >= mn.y && c.min.z <= mx.z && c.max.z >= mn.z;

    // Una vez por frame: que cajas pueden tocar a cada particula.
    void Cercanos()
    {
        for (int i = 0; i < N; i++) { ncand[i] = 0; toca[i] = false; conCable[i] = false; }
        nCerca = 0;
        if (solidos != null)
        {
            Vector3 mn = Caja.min, mx = Caja.max, m = new Vector3(0.2f, 0.2f, 0.2f);
            mn = Vector3.Min(mn, Vector3.Min(salA, salB)) - m; mx = Vector3.Max(mx, Vector3.Max(salA, salB)) + m;
            for (int k = 0; k < solidos.Count && nCerca < MaxCerca; k++) if (Toca(solidos[k], mn, mx)) cerca[nCerca++] = solidos[k];
        }
        if (acotar)
        {
            Vector3 mn = Caja.min, mx = Caja.max, m = new Vector3(0.2f, 0.2f, 0.2f);
            mn = Vector3.Min(mn, Vector3.Min(salA, salB)) - m; mx = Vector3.Max(mx, Vector3.Max(salA, salB)) + m;
            for (int k = 0; k < tabiques.Length && nCerca < MaxCerca; k++) if (Toca(tabiques[k], mn, mx)) cerca[nCerca++] = tabiques[k];
        }
        float holg = 0.08f + rMax;
        Vector3 h = new Vector3(holg, holg, holg);
        for (int j = 0; j < nCerca; j++)
        {
            var c = cerca[j];
            Vector3 mn = c.min - h, mx = c.max + h;
            // un conector metido en la caja (puerto de un rack o equipo): su salida no choca con ella.
            // Uno apoyado ENCIMA (mesa, repisa) no esta metido: ese cable si se queda arriba.
            Vector3 m = new Vector3(0.02f, 0.02f, 0.02f);
            bool enA = ancA.y < c.max.y && Contiene(c.min - m, c.max + m, ancA), enB = ancB.y < c.max.y && Contiene(c.min - m, c.max + m, ancB);
            for (int i = Lo; i < Hi; i++)
            {
                if (ncand[i] >= PorParticula || !Contiene(mn, mx, x[i])) continue;
                if ((enA && s[i] < 0.3f) || (enB && s[N - 1] - s[i] < 0.3f)) continue;
                cand[i * PorParticula + ncand[i]++] = j;
            }
        }
        if (largo <= 3.05f && !solo) ContactoCables();
    }

    static bool Contiene(Vector3 mn, Vector3 mx, Vector3 p) =>
        p.x > mn.x && p.x < mx.x && p.y > mn.y && p.y < mx.y && p.z > mn.z && p.z < mx.z;

    // Devuelve cuanto hay que mover p para que quede fuera de la caja (antes = donde estaba).
    bool Sacar(in Solido c, Vector3 p, Vector3 antes, out Vector3 d, out Vector3 n)
    {
        d = n = Vector3.zero;
        Vector3 lp = p - c.c, la = antes - c.c;
        if (c.girado) { lp = c.qi * lp; la = c.qi * la; }
        float ex = c.e.x + radio, ey = c.e.y + radio, ez = c.e.z + radio;
        if (Mathf.Abs(lp.x) >= ex || Mathf.Abs(lp.y) >= ey || Mathf.Abs(lp.z) >= ez) return false;
        // por la cara por la que venia
        float ox = Mathf.Abs(la.x) - ex, oy = Mathf.Abs(la.y) - ey, oz = Mathf.Abs(la.z) - ez;
        int eje; float signo, max = 1f;
        if (ox >= -0.0005f || oy >= -0.0005f || oz >= -0.0005f)
        {
            eje = oy >= ox && oy >= oz ? 1 : ox >= oz ? 0 : 2;
            signo = (eje == 0 ? la.x : eje == 1 ? la.y : la.z) >= 0f ? 1f : -1f;
        }
        else
        {
            // ya estaba dentro (se movio la caja o nacio ahi): sale poco a poco, de preferencia por arriba
            float px = ex - Mathf.Abs(lp.x), py = ey - lp.y, pz = ez - Mathf.Abs(lp.z);
            if (py < 0.06f || (py <= px && py <= pz)) { eje = 1; signo = 1f; }
            else if (px <= pz) { eje = 0; signo = lp.x >= 0f ? 1f : -1f; }
            else { eje = 2; signo = lp.z >= 0f ? 1f : -1f; }
            max = 0.008f;
        }
        if (eje == 0) { n = new Vector3(signo, 0f, 0f); d = new Vector3(signo * ex - lp.x, 0f, 0f); }
        else if (eje == 1) { n = new Vector3(0f, signo, 0f); d = new Vector3(0f, signo * ey - lp.y, 0f); }
        else { n = new Vector3(0f, 0f, signo); d = new Vector3(0f, 0f, signo * ez - lp.z); }
        float l = d.magnitude;
        if (l > max) d *= max / l;
        if (c.girado) { n = c.q * n; d = c.q * d; }
        return true;
    }

    // Muros: quien estaba dentro de una sala (o de un vano) no sale de ella atravesando la pared.
    bool Muro(ref Vector3 p, Vector3 antes, out Vector3 n)
    {
        n = Vector3.zero;
        for (int i = 0; i < Recintos.Salas; i++) if (En(Recintos.Sala(i), p.x, p.z, radio)) return false;
        var vanos = Recintos.Vanos;
        for (int i = 0; i < vanos.Length; i++) if (En(vanos[i], p.x, p.z, 0f)) return false;
        float mejor = 1e9f, bx = 0f, bz = 0f;
        for (int i = 0; i < Recintos.Salas + vanos.Length; i++)
        {
            var q = i < Recintos.Salas ? Recintos.Sala(i) : vanos[i - Recintos.Salas];
            float m = i < Recintos.Salas ? radio : 0f;
            if (!En(q, antes.x, antes.z, m - 0.001f)) continue;
            float cx = Mathf.Clamp(p.x, q[0] + m, q[1] - m), cz = Mathf.Clamp(p.z, q[2] + m, q[3] - m);
            float d = (cx - p.x) * (cx - p.x) + (cz - p.z) * (cz - p.z);
            if (d < mejor) { mejor = d; bx = cx; bz = cz; }
        }
        if (mejor > 0.25f) return false;
        n = new Vector3(bx - p.x, 0f, bz - p.z).normalized;
        p.x = bx; p.z = bz;
        return true;
    }

    static bool En(float[] q, float x, float z, float m) => x >= q[0] + m && x <= q[1] - m && z >= q[2] + m && z <= q[3] - m;

    void Contactos(bool conRozamiento)
    {
        float piso = pisoY + radio;
        if (guiaT > 0f)                     // rescate: sin cajas ni muros un instante, pero nunca bajo el piso
        {
            if (usarPiso) for (int i = Lo; i < Hi; i++) if (x[i].y < piso) x[i].y = piso;
            return;
        }
        for (int i = Lo; i < Hi; i++)
        {
            float apoyo = 0f;
            Vector3 n = Vector3.up, p = x[i];
            int nk = ncand[i];
            for (int k = 0; k < nk; k++)
            {
                ref readonly Solido c = ref cerca[cand[i * PorParticula + k]];
                if (Sacar(c, p, prev[i], out var d, out var cn)) { p += d; n = cn; apoyo += d.magnitude; }
                // punto medio: el segmento no corta el canto de una mesa o de un rack
                if (i + 1 < Hi && r[i] > 0.02f)
                {
                    Vector3 m = (p + x[i + 1]) * 0.5f;
                    if (Sacar(c, m, (prev[i] + prev[i + 1]) * 0.5f, out var dm, out var mn)) { p += dm; x[i + 1] += dm; n = mn; apoyo += dm.magnitude; }
                }
            }
            if (conCable[i]) { float e = dc[i] - Vector3.Dot(nc[i], p); if (e > 0f) p += nc[i] * Mathf.Min(e, 0.0015f); }
            if (acotar && Muro(ref p, prev[i], out var mu)) { n = mu; apoyo += 0.0005f; }
            if (usarPiso && p.y < piso) { apoyo += piso - p.y; p.y = piso; n = Vector3.up; }
            if (apoyo > 0f)
            {
                toca[i] = true;
                if (conRozamiento)
                {
                    Vector3 v = p - prev[i];
                    Vector3 tg = v - n * Vector3.Dot(v, n);
                    float t = tg.magnitude;
                    if (t < 0.00002f) p -= tg;                                     // ~4 mm/s: se queda donde cayo
                    else p -= tg * Mathf.Min(1f, rozamiento * 0.5f * apoyo / t);
                }
            }
            x[i] = p;
        }
    }

    // Solo el cable activo se aparta de los dormidos que tenga cerca.
    void ContactoCables()
    {
        float min = radio * 2f, alcance = min + 0.010f;
        var mia = Caja; mia.Expand(alcance * 2f);
        for (int o = 0; o < Todos.Count; o++)
        {
            var c = Todos[o];
            if (c == this || c.Activo || c.N < 2 || c.largo > 3.05f || !mia.Intersects(c.Caja)) continue;
            var caja = c.Caja; caja.Expand(alcance * 2f);
            for (int i = K + 1; i < N - K - 1; i++)
            {
                Vector3 q = x[i];
                if (!caja.Contains(q)) continue;
                float mejor = conCable[i] ? Mathf.Abs(Vector3.Dot(nc[i], q) - dc[i] + min) : alcance;
                Vector3 pm = Vector3.zero; bool hay = false;
                float lim = alcance + c.rMax;
                for (int j = 0; j < c.N - 1; j++)
                {
                    Vector3 a = c.x[j];
                    float dx = a.x - q.x, dy = a.y - q.y, dz = a.z - q.z;
                    if (dx * dx + dy * dy + dz * dz > lim * lim) continue;
                    Vector3 ab = c.x[j + 1] - a;
                    float t = Mathf.Clamp01(Vector3.Dot(q - a, ab) / Mathf.Max(1e-9f, ab.sqrMagnitude));
                    Vector3 p = a + ab * t;
                    float d = Vector3.Distance(p, q);
                    if (d < mejor) { mejor = d; pm = p; hay = true; }
                }
                if (hay && mejor > 1e-5f)
                {
                    Vector3 n = (q - pm) / mejor;
                    nc[i] = n; dc[i] = Vector3.Dot(n, pm) + min; conCable[i] = true;
                }
            }
        }
    }

    // ------------------------------------------------------------------ tension
    public float Longitud()
    {
        float l = 0f;
        for (int i = 1; i < N; i++) l += Vector3.Distance(x[i - 1], x[i]);
        return l;
    }

    /// <summary>
    /// Punto del que cuelga un extremo libre: el apoyo (borde de mesa...) mas cercano a ese extremo
    /// o, si no toca nada, el anclaje del otro. 'tramo' = cable entre el pivote y ese extremo.
    /// </summary>
    public bool Pivote(bool extremoB, out Vector3 punto, out float tramoLibre)
    {
        for (int k = K + 1; k < N - K; k++)
        {
            int i = extremoB ? N - 1 - k : k;
            float arco = extremoB ? s[N - 1] - s[i] : s[i];
            if (toca[i] && arco > 0.04f) { punto = x[i]; tramoLibre = arco; return true; }
        }
        punto = extremoB ? x[0] : x[N - 1]; tramoLibre = s[N - 1];
        return false;
    }

    /// <summary>Metros que "faltan" de cable respecto del largo real (0 = holgado).</summary>
    public float Exceso(Vector3 a, Vector3 b, float largoReal)
    {
        float cuerda = Vector3.Distance(a, b) - 0.975f * largoReal;
        float camino = largo >= largoReal * 0.99f ? Longitud() - 1.04f * largoReal : 0f;
        return Mathf.Max(0f, Mathf.Max(cuerda, camino));
    }

    /// <summary>Cambio de velocidad (m/s) para el conector libre: muelle critico con aceleracion acotada.</summary>
    public static Vector3 Tiron(Vector3 haciaCable, float exceso, Vector3 vel, float dt)
    {
        float vd = Vector3.Dot(vel, haciaCable);
        float a = Mathf.Clamp(400f * exceso - 40f * vd, 0f, 25f);
        float dv = a * Mathf.Min(dt, 0.03f);
        if (vd + dv > 2.5f) dv = Mathf.Max(0f, 2.5f - vd);
        return haciaCable * dv;
    }

    /// <summary>Direccion (desde el conector) en la que tira el cable en el extremo indicado.</summary>
    public Vector3 DireccionTiron(bool extremoB, Vector3 ancla)
    {
        int i = extremoB ? Mathf.Max(0, N - 1 - K - 3) : Mathf.Min(N - 1, K + 3);
        Vector3 d = x[i] - ancla;
        return d.sqrMagnitude > 1e-8f ? d.normalized : Vector3.up;
    }
}
