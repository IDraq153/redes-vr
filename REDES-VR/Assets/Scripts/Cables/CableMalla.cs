// =============================================================================
// CableMalla.cs  -  REDES-VR (M2: cables v3)
// Tubo + etiquetas en una sola malla (un material, un draw call por cable).
// Atlas 1024x1024 (ver Editor/Pulido/CablesTubulares.cs):
//   v (desde abajo): 4 bandas de 160 px (azul, naranja, celeste, morado) y celdas de letras.
//   u repite cada 'PeriodoU' metros de cable (serigrafia).
// =============================================================================
using UnityEngine;

public sealed class CableMalla
{
    public const float PeriodoU = 0.16f;
    public const float TexLado = 1024f, BandaPx = 160f, MargenPx = 8f;
    public const float GlifoW = 48f, GlifoH = 80f;
    public const int GlifosPorFila = 21;
    public const float GlifosY = 648f;             // px desde abajo de la primera fila de letras
    public const string Letras = " ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-/.";

    const int MaxVerts = 8000;
    const float Hcar = 0.0068f, Wcar = 0.0040f, GrosorFlag = 0.0105f;

    public readonly Vector3[] verts = new Vector3[MaxVerts];
    public readonly Vector3[] norms = new Vector3[MaxVerts];
    public readonly Vector4[] tangs = new Vector4[MaxVerts];
    public readonly Vector2[] uvs = new Vector2[MaxVerts];
    public readonly int[] tris = new int[MaxVerts * 6];
    public int nv, nt;

    readonly Vector3[] espina = new Vector3[2400];
    readonly float[] arco = new float[2400];
    readonly int[] anillos = new int[2400];
    int ne;

    /// <param name="p">particulas (mundo)</param>
    /// <param name="etiquetaA">texto A (max 12) o null</param>
    public void Construir(Vector3[] p, int n, int sub, int lados, float radio, int color,
                          Vector3 salidaA, Vector3 salidaB, string etiquetaA, string etiquetaB,
                          float distA, float distB, Matrix4x4 w2l)
    {
        // 1) espina Catmull-Rom
        ne = 0;
        if (n * sub >= espina.Length) sub = 1;
        for (int i = 0; i < n - 1; i++)
        {
            Vector3 p1 = p[i], p2 = p[i + 1];
            Vector3 p0 = i > 0 ? p[i - 1] : p1 * 2f - p2, p3 = i + 2 < n ? p[i + 2] : p2 * 2f - p1;
            for (int s = 0; s < sub; s++)
            {
                float t = s / (float)sub, t2 = t * t, t3 = t2 * t;
                espina[ne++] = 0.5f * (2f * p1 + (-p0 + p2) * t + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 + (-p0 + 3f * p1 - 3f * p2 + p3) * t3);
            }
        }
        espina[ne++] = p[n - 1];
        arco[0] = 0f;
        for (int i = 1; i < ne; i++) arco[i] = arco[i - 1] + Vector3.Distance(espina[i - 1], espina[i]);

        // 2) menos anillos donde el cable va recto (cada 9 grados o 7 cm)
        int na = 0; anillos[na++] = 0;
        Vector3 ult = Tangente(0);
        const float cosMax = 0.9877f;
        for (int i = 1; i < ne - 1; i++)
        {
            Vector3 t = Tangente(i + 1);
            if (Vector3.Dot(t, ult) < cosMax || arco[i + 1] - arco[anillos[na - 1]] > 0.07f) { anillos[na++] = i; ult = Tangente(i); }
        }
        anillos[na++] = ne - 1;
        int maxAn = (MaxVerts - 700) / (lados + 1);
        if (na > maxAn) { int salto = na / maxAn + 1, m = 0; for (int i = 0; i < na - 1; i += salto) anillos[m++] = anillos[i]; anillos[m++] = ne - 1; na = m; }

        // 3) anillos con transporte paralelo, costura duplicada para las UV
        nv = 0; nt = 0;
        float v0 = (color * BandaPx + MargenPx) / TexLado, v1 = ((color + 1) * BandaPx - MargenPx) / TexLado;
        Vector3 N = Vector3.zero;
        int L1 = lados + 1;
        for (int r = 0; r < na; r++)
        {
            int e = anillos[r];
            Vector3 T = Tangente(e);
            if (r == 0) N = Vector3.Cross(T, Mathf.Abs(T.y) < 0.9f ? Vector3.up : Vector3.right);
            N -= Vector3.Dot(N, T) * T;
            if (N.sqrMagnitude < 1e-8f) N = Vector3.Cross(T, Mathf.Abs(T.y) < 0.9f ? Vector3.up : Vector3.right);
            N.Normalize();
            Vector3 B = Vector3.Cross(T, N), c = espina[e];
            Vector3 tl = w2l.MultiplyVector(T);
            float u = arco[e] / PeriodoU;
            for (int k = 0; k < L1; k++)
            {
                float ang = k * (2f * Mathf.PI / lados);
                Vector3 dir = N * Mathf.Cos(ang) + B * Mathf.Sin(ang);
                verts[nv] = w2l.MultiplyPoint3x4(c + dir * radio);
                norms[nv] = w2l.MultiplyVector(dir);
                tangs[nv] = new Vector4(tl.x, tl.y, tl.z, 1f);
                uvs[nv] = new Vector2(u, Mathf.Lerp(v0, v1, k / (float)lados));
                nv++;
            }
        }
        for (int r = 0; r < na - 1; r++)
            for (int k = 0; k < lados; k++)
            {
                int a = r * L1 + k, b = a + 1, c = a + L1, d = b + L1;
                tris[nt++] = a; tris[nt++] = b; tris[nt++] = c;
                tris[nt++] = b; tris[nt++] = d; tris[nt++] = c;
            }

        // 4) etiquetas (manguito plano) junto a cada extremo
        float total = arco[ne - 1];
        if (etiquetaA != null) Etiqueta(etiquetaA, distA, false, salidaA, total, radio, w2l);
        if (etiquetaB != null) Etiqueta(etiquetaB, distB, true, salidaB, total, radio, w2l);
    }

    Vector3 Tangente(int i)
    {
        Vector3 t = espina[i + 1 < ne ? i + 1 : ne - 1] - espina[i > 0 ? i - 1 : 0];
        return t.sqrMagnitude > 1e-12f ? t.normalized : Vector3.forward;
    }

    void Etiqueta(string texto, float dist, bool desdeB, Vector3 salida, float total, float radio, Matrix4x4 w2l)
    {
        int len = Mathf.Min(texto.Length, 12);
        float largo = len * Wcar + 0.004f;
        if (total < (dist + largo) * 2f) { dist = total * 0.12f; if (total < largo * 2.2f) return; }
        float s = desdeB ? total - dist - largo * 0.5f : dist + largo * 0.5f;
        int i = 0; while (i < ne - 2 && arco[i + 1] < s) i++;
        Vector3 c = Vector3.Lerp(espina[i], espina[i + 1], (s - arco[i]) / Mathf.Max(1e-6f, arco[i + 1] - arco[i]));
        Vector3 T = Tangente(i);

        // cara principal mirando hacia donde sale el conector (hacia el usuario en un rack); en la mesa, hacia arriba
        Vector3 F = salida - T * Vector3.Dot(salida, T);
        if (F.sqrMagnitude < 0.12f) F = Vector3.up - T * T.y;
        if (F.sqrMagnitude < 1e-4f) F = Vector3.right - T * T.x;
        F.Normalize();
        // sentido de lectura: de arriba a abajo si cuelga, de izquierda a derecha si va horizontal
        Vector3 der = T;
        if (Mathf.Abs(der.y) > 0.5f ? der.y > 0f : Vector3.Dot(der, Vector3.Cross(Vector3.up, -F)) < 0f) der = -der;

        for (int cara = 0; cara < 2; cara++)
        {
            Vector3 nf = cara == 0 ? F : -F;
            Vector3 r = cara == 0 ? der : -der;            // que no se lea en espejo por detras
            // Unity (mano izquierda): para quien mira la cara, arriba = derecha x normal
            Vector3 arriba = Vector3.Cross(r, nf).normalized;
            Vector3 o = c + nf * (radio + 0.0006f);
            // fondo blanco (celda del espacio)
            Quad(o, r, arriba, nf, largo, GrosorFlag, ' ', true, w2l);
            for (int k = 0; k < len; k++)
                Quad(o + r * ((k - (len - 1) * 0.5f) * Wcar) + nf * 0.00012f, r, arriba, nf, Wcar, Hcar, texto[k], false, w2l);
        }
        // cantos
        Vector3 up = Vector3.Cross(der, F).normalized;
        float g = radio + 0.0006f;
        Quad(c + up * (GrosorFlag * 0.5f), der, -F, up, largo, g * 2f, ' ', true, w2l);
        Quad(c - up * (GrosorFlag * 0.5f), der, F, -up, largo, g * 2f, ' ', true, w2l);
    }

    // Quad centrado en o, visto desde 'n': r = derecha, a = arriba.
    void Quad(Vector3 o, Vector3 r, Vector3 a, Vector3 n, float w, float h, char ch, bool liso, Matrix4x4 w2l)
    {
        if (nv + 4 > MaxVerts || nt + 6 > tris.Length) return;
        int gi = Letras.IndexOf(char.ToUpperInvariant(ch));
        if (gi < 0) gi = 0;
        float x0 = (gi % GlifosPorFila) * GlifoW, y0 = GlifosY + (gi / GlifosPorFila) * GlifoH;
        float u0 = (x0 + 2f) / TexLado, u1 = (x0 + GlifoW - 2f) / TexLado, w0 = (y0 + 2f) / TexLado, w1 = (y0 + GlifoH - 2f) / TexLado;
        if (liso) { u0 = u1 = (GlifoW * 0.5f) / TexLado; w0 = w1 = (GlifosY + GlifoH * 0.5f) / TexLado; }
        Vector3 hx = r * (w * 0.5f), hy = a * (h * 0.5f);
        Vector3 nl = w2l.MultiplyVector(n), tl = w2l.MultiplyVector(r);
        var tg = new Vector4(tl.x, tl.y, tl.z, 1f);
        int b = nv;
        verts[nv] = w2l.MultiplyPoint3x4(o - hx - hy); uvs[nv] = new Vector2(u0, w0); norms[nv] = nl; tangs[nv++] = tg;
        verts[nv] = w2l.MultiplyPoint3x4(o - hx + hy); uvs[nv] = new Vector2(u0, w1); norms[nv] = nl; tangs[nv++] = tg;
        verts[nv] = w2l.MultiplyPoint3x4(o + hx + hy); uvs[nv] = new Vector2(u1, w1); norms[nv] = nl; tangs[nv++] = tg;
        verts[nv] = w2l.MultiplyPoint3x4(o + hx - hy); uvs[nv] = new Vector2(u1, w0); norms[nv] = nl; tangs[nv++] = tg;
        tris[nt++] = b; tris[nt++] = b + 1; tris[nt++] = b + 2;
        tris[nt++] = b; tris[nt++] = b + 2; tris[nt++] = b + 3;
    }
}
