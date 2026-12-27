// =============================================================================
// RutaCables.cs  -  REDES-VR: tendido de cables largos rodeando racks, mesas, puertas y paredes.
//  - Obstaculos: las cajas de los colliders de la escena (ObstaculosCables), no cotas a mano.
//  - Sale del equipo por el frente, baja junto a el, va por el piso y sube en el destino.
//  - A* en planta (celdas de 5 cm) sobre las salas de Recintos. Solo matematica de Vector3:
//    Calcular puede correr en un hilo de fondo.
// =============================================================================
using System;
using System.Collections.Generic;
using UnityEngine;

public static class RutaCables
{
    const float Celda = 0.05f, X0 = -6.55f, Z0 = -19.6f;
    const int NX = 214, NZ = 498, N = NX * NZ;
    const float Holgura = 0.05f;          // separacion a muebles y racks
    const float BajoPiso = 0.10f;         // una caja que empieza por debajo de esto corta el paso por el piso

    static readonly bool[] libre = new bool[N], pegada = new bool[N];
    static readonly float[] coste = new float[N];
    static readonly int[] padre = new int[N], visto = new int[N], monton = new int[N * 8];
    static readonly float[] clave = new float[N * 8];
    static int vuelta, nMonton;
    static readonly object candado = new object();
    static readonly List<int> celdas = new List<int>(1024);

    // ------------------------------------------------------------------ geometria
    /// <summary>El segmento atraviesa alguna caja (encogida 'encoge')?</summary>
    public static bool Cruza(List<Bounds> cajas, Vector3 a, Vector3 b, float encoge)
    {
        for (int i = 0; i < cajas.Count; i++)
        {
            Vector3 mn = cajas[i].min, mx = cajas[i].max;
            float t0 = 0f, t1 = 1f;
            if (Franja(a.x, b.x - a.x, mn.x + encoge, mx.x - encoge, ref t0, ref t1)
                && Franja(a.y, b.y - a.y, mn.y + encoge, mx.y - encoge, ref t0, ref t1)
                && Franja(a.z, b.z - a.z, mn.z + encoge, mx.z - encoge, ref t0, ref t1)) return true;
        }
        return false;
    }

    static bool Franja(float o, float d, float min, float max, ref float t0, ref float t1)
    {
        if (min > max) return false;
        if (Mathf.Abs(d) < 1e-7f) return o >= min && o <= max;
        float u = (min - o) / d, v = (max - o) / d;
        t0 = Mathf.Max(t0, Mathf.Min(u, v)); t1 = Mathf.Min(t1, Mathf.Max(u, v));
        return t0 <= t1;
    }

    static bool Dentro(List<Bounds> cajas, Vector3 p)
    {
        for (int i = 0; i < cajas.Count; i++)
        {
            Vector3 mn = cajas[i].min, mx = cajas[i].max;
            if (p.x > mn.x && p.x < mx.x && p.y > mn.y && p.y < mx.y && p.z > mn.z && p.z < mx.z) return true;
        }
        return false;
    }

    /// <summary>Punto ya fuera del equipo o mueble, saliendo del puerto por su eje.</summary>
    public static Vector3 Asomar(List<Bounds> cajas, Vector3 p, Vector3 d)
    {
        for (float t = 0.08f; t <= 1.0f; t += 0.04f)
        {
            Vector3 q = p + d * t;
            if (!Dentro(cajas, q)) return q;
        }
        return p + d * 0.08f;
    }

    // ------------------------------------------------------------------ mapa de planta
    static int Ix(float x) => Mathf.Clamp((int)((x - X0) / Celda), 0, NX - 1);
    static int Iz(float z) => Mathf.Clamp((int)((z - Z0) / Celda), 0, NZ - 1);
    static int Indice(Vector3 p) => Iz(p.z) * NX + Ix(p.x);
    static Vector3 Centro(int c) => new Vector3(X0 + (c % NX + 0.5f) * Celda, 0f, Z0 + (c / NX + 0.5f) * Celda);

    static void Rect(bool[] m, float x0, float x1, float z0, float z1, bool v)
    {
        // celdas cuyo centro cae dentro
        int a = Mathf.Max(0, Mathf.CeilToInt((x0 - X0) / Celda - 0.5f)), b = Mathf.Min(NX - 1, Mathf.CeilToInt((x1 - X0) / Celda - 0.5f) - 1);
        int c = Mathf.Max(0, Mathf.CeilToInt((z0 - Z0) / Celda - 0.5f)), d = Mathf.Min(NZ - 1, Mathf.CeilToInt((z1 - Z0) / Celda - 0.5f) - 1);
        for (int z = c; z <= d; z++)
            for (int x = a; x <= b; x++) m[z * NX + x] = v;
    }

    static void Mapa(List<Bounds> cajas)
    {
        Array.Clear(libre, 0, N);
        for (int i = 0; i < Recintos.Salas; i++)
        {
            var s = Recintos.Sala(i);
            Rect(libre, s[0] + 0.03f, s[1] - 0.03f, s[2] + 0.03f, s[3] - 0.03f, true);
        }
        foreach (var v in Recintos.Vanos) Rect(libre, v[0], v[1], v[2], v[3], true);
        for (int i = 0; i < cajas.Count; i++)
        {
            Vector3 mn = cajas[i].min, mx = cajas[i].max;
            if (mn.y > BajoPiso || mx.y < 0.03f) continue;
            if (PuertaDeSala(mn, mx)) continue;                       // cerrada o no, el cable pasa por debajo
            Rect(libre, mn.x - Holgura, mx.x + Holgura, mn.z - Holgura, mx.z + Holgura, false);
        }
        // junto a una pared o un mueble el cable estorba menos que en medio del paso
        for (int z = 0; z < NZ; z++)
            for (int x = 0; x < NX; x++)
            {
                bool p = x < 3 || z < 3 || x >= NX - 3 || z >= NZ - 3;
                int c = z * NX + x;
                if (!p) p = !libre[c - 3] || !libre[c + 3] || !libre[c - 3 * NX] || !libre[c + 3 * NX];
                pegada[c] = p;
            }
    }

    static bool PuertaDeSala(Vector3 mn, Vector3 mx)
    {
        if (mx.x - mn.x > 0.16f && mx.z - mn.z > 0.16f) return false;
        foreach (var v in Recintos.Vanos)
            if (mn.x < v[1] && mx.x > v[0] && mn.z < v[3] && mx.z > v[2] && mx.y > 1.5f) return true;
        return false;
    }

    // Celda libre por donde baja el extremo: por el eje del puerto; si no, la mas cercana.
    static int Salida(Vector3 p, Vector3 d)
    {
        if (libre[Indice(p)]) return Indice(p);
        d.y = 0f;
        if (d.sqrMagnitude > 0.25f)
        {
            d = d.normalized;
            for (float t = 0.04f; t <= 1.2f; t += 0.025f)
            {
                int c = Indice(p + d * t);
                if (libre[c]) return Indice(p + d * (t + 0.03f)) is var e && libre[e] ? e : c;
            }
        }
        int ix = Ix(p.x), iz = Iz(p.z), mejor = -1; float md = float.MaxValue;
        for (int r = 1; r <= 30 && (mejor < 0 || r * Celda < md); r++)
            for (int k = -r; k <= r; k++)
                foreach (var (x, z) in new[] { (ix + k, iz - r), (ix + k, iz + r), (ix - r, iz + k), (ix + r, iz + k) })
                {
                    if (x < 0 || z < 0 || x >= NX || z >= NZ || !libre[z * NX + x]) continue;
                    float q = Mathf.Sqrt((x - ix) * (x - ix) + (z - iz) * (z - iz)) * Celda;
                    if (q < md) { md = q; mejor = z * NX + x; }
                }
        return mejor;
    }

    static void Meter(int c, float k)
    {
        if (nMonton >= monton.Length) return;
        int i = nMonton++;
        while (i > 0) { int p = (i - 1) / 2; if (clave[p] <= k) break; monton[i] = monton[p]; clave[i] = clave[p]; i = p; }
        monton[i] = c; clave[i] = k;
    }

    static int Sacar()
    {
        int r = monton[0], c = monton[--nMonton]; float k = clave[nMonton];
        int i = 0;
        while (true)
        {
            int h = 2 * i + 1;
            if (h >= nMonton) break;
            if (h + 1 < nMonton && clave[h + 1] < clave[h]) h++;
            if (clave[h] >= k) break;
            monton[i] = monton[h]; clave[i] = clave[h]; i = h;
        }
        monton[i] = c; clave[i] = k;
        return r;
    }

    static float Octil(int a, int b)
    {
        int dx = Math.Abs(a % NX - b % NX), dz = Math.Abs(a / NX - b / NX);
        return Math.Max(dx, dz) + 0.4142f * Math.Min(dx, dz);
    }

    static bool Buscar(int ini, int fin)
    {
        vuelta++; nMonton = 0;
        visto[ini] = vuelta; coste[ini] = 0f; padre[ini] = -1; Meter(ini, Octil(ini, fin));
        while (nMonton > 0)
        {
            float k = clave[0];
            int c = Sacar();
            if (c == fin) return true;
            if (k > coste[c] + Octil(c, fin) + 0.001f) continue;      // entrada vieja
            int x = c % NX, z = c / NX;
            for (int dz = -1; dz <= 1; dz++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dz == 0 || x + dx < 0 || x + dx >= NX || z + dz < 0 || z + dz >= NZ) continue;
                    int v = c + dz * NX + dx;
                    if (!libre[v] || (dx != 0 && dz != 0 && (!libre[c + dx] || !libre[c + dz * NX]))) continue;
                    float g = coste[c] + (dx != 0 && dz != 0 ? 1.4142f : 1f) * (pegada[v] ? 1f : 1.12f);
                    if (visto[v] == vuelta && g >= coste[v]) continue;
                    visto[v] = vuelta; coste[v] = g; padre[v] = c;
                    Meter(v, g + Octil(v, fin));
                }
        }
        return false;
    }

    static bool Recta(Vector3 a, Vector3 b)
    {
        int n = Mathf.CeilToInt(Vector3.Distance(a, b) / (Celda * 0.4f)) + 1;
        for (int i = 0; i <= n; i++) if (!libre[Indice(Vector3.Lerp(a, b, i / (float)n))]) return false;
        return true;
    }

    // ------------------------------------------------------------------ recorrido
    /// <summary>
    /// camino: puntos intermedios del cable de a hacia b (con alturas). esquinas: los mismos en tenso, para tirar
    /// del cable. largo: cable disponible; si sobra, baja al piso. Devuelve el largo minimo que pide la ruta,
    /// o -1 si no hay paso.
    /// </summary>
    public static float Calcular(List<Bounds> cajas, Vector3 a, Vector3 dA, Vector3 b, Vector3 dB, float largo, float piso,
                                 List<Vector3> camino, List<Vector3> esquinas)
    {
        lock (candado)
        {
            camino.Clear(); esquinas.Clear();
            Mapa(cajas);
            int ca = Salida(a, dA), cb = Salida(b, dB);
            if (ca < 0 || cb < 0 || !Buscar(ca, cb)) return -1f;

            celdas.Clear();
            for (int c = cb; c >= 0; c = padre[c]) celdas.Add(c);
            celdas.Reverse();
            // tensar: solo quedan las esquinas
            var p = new List<Vector3>(32) { Centro(celdas[0]) };
            for (int i = 0; i < celdas.Count - 1;)
            {
                int j = i + 1;
                while (j + 1 < celdas.Count && Recta(Centro(celdas[i]), Centro(celdas[j + 1]))) j++;
                p.Add(Centro(celdas[j])); i = j;
            }

            // tenso: la altura va de a hasta b en proporcion a lo andado
            float plano = 0f; Vector3 u = a;
            for (int i = 0; i <= p.Count; i++) { Vector3 q = i < p.Count ? p[i] : b; plano += Dist2(u, q); u = q; }
            float andado = 0f, tenso = 0f; u = a; Vector3 v = a;
            for (int i = 0; i < p.Count; i++)
            {
                andado += Dist2(u, p[i]); u = p[i];
                Vector3 q = p[i];
                float t = plano > 1e-4f ? andado / plano : 0.5f;
                q.y = a.y + (b.y - a.y) * t;
                // por encima de la mesa o el equipo desde el que sale
                if (i == 0) q.y = a.y; else if (i == p.Count - 1) q.y = b.y;
                esquinas.Add(q); tenso += Vector3.Distance(v, q); v = q;
            }
            tenso += Vector3.Distance(v, b);

            float suelo = piso + 0.004f;
            Vector3 pa = p[0], pb = p[p.Count - 1];
            float bajo = Vector3.Distance(a, new Vector3(pa.x, a.y, pa.z)) + (a.y - suelo) + Vector3.Distance(b, new Vector3(pb.x, b.y, pb.z)) + (b.y - suelo);
            for (int i = 1; i < p.Count; i++) bajo += Dist2(p[i - 1], p[i]);
            float f = bajo > tenso + 1e-4f ? Mathf.Clamp01((largo - tenso) / (bajo - tenso)) : 0f;
            // parte del camino: baja junto a cada extremo y, si sobra cable, sigue por el piso
            for (int i = 0; i < p.Count; i++)
            {
                Vector3 q = esquinas[i];
                Vector3 r = q; r.y = q.y + (suelo - q.y) * f;
                if (i == 0 && f > 0f) { camino.Add(q); Vertical(camino, q, r); }
                else if (i == p.Count - 1 && f > 0f) { Vertical(camino, r, q); camino.Add(q); }
                else camino.Add(r);
            }
            return tenso;
        }
    }

    static void Vertical(List<Vector3> l, Vector3 de, Vector3 a)
    {
        l.Add(de);
        l.Add(Vector3.Lerp(de, a, 0.5f));
        l.Add(a);
    }

    static float Dist2(Vector3 a, Vector3 b) => Mathf.Sqrt((a.x - b.x) * (a.x - b.x) + (a.z - b.z) * (a.z - b.z));
}
