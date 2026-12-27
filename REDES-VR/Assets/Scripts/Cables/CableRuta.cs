// =============================================================================
// CableRuta.cs  -  REDES-VR (M3: orden en los racks)
// Un componente por rack. Con los DOS extremos de un cable enchufados dentro de la zona,
// calcula el recorrido por organizadores (horizontales y verticales). Solo geometria:
// no tiene Update, no toca conectores ni puertos.
// Coordenadas internas: u = lateral, v = altura (mundo), d = hacia fuera de la cara de equipos.
// =============================================================================
using System.Collections.Generic;
using UnityEngine;

public class CableRuta : MonoBehaviour
{
    [Tooltip("Zona (mundo) donde deben estar las dos salidas de cable.")]
    public Vector3 zonaCentro, zonaMedida;
    [Tooltip("Punto del plano frontal de los equipos, en el centro del rack (y = 0).")]
    public Vector3 origen;
    [Tooltip("Direccion hacia fuera del frente (horizontal, unitaria).")]
    public Vector3 frente;
    [Tooltip("Alturas (mundo) de los organizadores horizontales.")]
    public float[] organizadores = new float[0];
    [Tooltip("Posicion lateral de los canales verticales.")]
    public float[] verticales = new float[0];
    [Tooltip("Una frontera entre unidades de rack (mundo, y).")]
    public float baseU = 0.1f;
    public float fondo = 0.060f;

    [Tooltip("Rack con puerta frontal: los cables largos bajan por dentro y salen por la base.")]
    public bool puerta;
    // Modo ruta (m): fondo maximo del eje (3 mm libres hasta la puerta), fondo de la bajada y salida por la base.
    const float FondoMax = 0.069f, FondoBajada = 0.048f, FondoSalida = 0.170f, AlturaPaso = 0.030f;

    public const float U = 0.04445f, RadioCurva = 0.031f, Alcance = 0.075f;

    public static readonly List<CableRuta> Todas = new List<CableRuta>(8);

    class Ocupante { public object quien; public int carril; public Vector3 etqA, etqB; }
    readonly List<Ocupante> ocupantes = new List<Ocupante>(32);
    readonly List<Vector3> pts = new List<Vector3>(16);
    readonly Vector3[] tmp = new Vector3[800];

    void OnEnable() { if (!Todas.Contains(this)) Todas.Add(this); }
    void OnDisable() { Todas.Remove(this); ocupantes.Clear(); }

    bool Dentro(Vector3 p)
    {
        Vector3 d = p - zonaCentro;
        return Mathf.Abs(d.x) <= zonaMedida.x * 0.5f && Mathf.Abs(d.y) <= zonaMedida.y * 0.5f && Mathf.Abs(d.z) <= zonaMedida.z * 0.5f;
    }

    public static CableRuta Buscar(Vector3 a, Vector3 dA, Vector3 b, Vector3 dB)
    {
        for (int i = 0; i < Todas.Count; i++)
        {
            var r = Todas[i];
            if (r.Dentro(a) && r.Dentro(b) && Vector3.Dot(dA, r.frente) > 0.9f && Vector3.Dot(dB, r.frente) > 0.9f) return r;
        }
        return null;
    }

    /// <summary>Rack con puerta en el que esta enchufada la salida 'a', o null.</summary>
    public static CableRuta ConPuerta(Vector3 a, Vector3 dA)
    {
        for (int i = 0; i < Todas.Count; i++)
        {
            var r = Todas[i];
            if (r.puerta && r.verticales.Length > 0 && r.Dentro(a) && Vector3.Dot(dA, r.frente) > 0.9f) return r;
        }
        return null;
    }

    public bool Contiene(Vector3 p) => Dentro(p);

    /// <summary>Puntos del recorrido de piso que se sustituyen por la salida interior.</summary>
    public bool Junto(Vector3 q, Vector3 puerto)
    {
        Vector3 o = q - origen, h = q - puerto;
        h.y = 0f;
        return h.sqrMagnitude < 0.35f * 0.35f || (Mathf.Abs(Vector3.Dot(o, Lateral)) < 0.55f && Vector3.Dot(o, frente) < 0.25f);
    }

    // Con la puerta cerrada: lo que acaba dentro del rack no se funde por delante de ella.
    public void LimitarFondo(Vector3 destino, ref Vector3 p)
    {
        float d = Vector3.Dot(p - origen, frente);
        if (d > FondoMax && Vector3.Dot(destino - origen, frente) <= FondoMax + 0.001f) p -= frente * (d - FondoMax);
    }

    static float Suave(float t) { t = Mathf.Clamp01(t); return t * t * (3f - 2f * t); }

    /// <summary>Del puerto, por el canal vertical, hasta salir por la base del marco. p0 = donde sigue el recorrido por el piso.</summary>
    public int SalidaPorPuerta(Vector3 a, Vector3 dA, float dentro, float pisoY, Vector3[] dst, out Vector3 p0)
    {
        Vector3 lat = Lateral;
        float u = Vector3.Dot(a - origen, lat), d0 = Vector3.Dot(a - origen, frente), v = a.y, uc = verticales[0];
        for (int i = 1; i < verticales.Length; i++) if (Mathf.Abs(u - verticales[i]) < Mathf.Abs(u - uc)) uc = verticales[i];
        float s = uc >= u ? 1f : -1f, du = Mathf.Abs(uc - u);
        float R = Mathf.Clamp(FondoMax - d0 - 0.002f, 0.008f, 0.028f), d = d0 + 0.002f + R;
        const float R2 = 0.030f, R3 = 0.029f, Cuarto = Mathf.PI * 0.5f;
        const int Arco = 10;
        pts.Clear();
        pts.Add(a - dA * dentro); pts.Add(a); pts.Add(a + dA * 0.002f);

        float uIni = u, largoU = 0f;
        if (du >= R + R2)
        {
            // curva hacia el lado, tramo horizontal por delante de los conectores y curva hacia abajo
            for (int i = 1; i <= Arco; i++)
            {
                float t = Cuarto * i / Arco;
                pts.Add(Mundo(u + s * R * (1f - Mathf.Cos(t)), v, d0 + 0.002f + R * Mathf.Sin(t)));
            }
            float ini = u + s * R, fin = uc - s * R2, L = du - R - R2;
            // altura entre dos filas de dedos del vertical (solo lo que permita el radio)
            float hv = baseU + (Mathf.Floor((v + 0.004f - baseU) / U - 0.75f) + 0.75f) * U;
            float baja = Mathf.Clamp(hv - v, -L * L / 0.15f, L * L / 0.15f);
            for (int i = 1; i <= 8; i++) pts.Add(Mundo(Mathf.Lerp(ini, fin, i / 8f), v + baja * Suave(i / 8f), d));
            v += baja;
            for (int i = 1; i <= Arco; i++)
            {
                float t = Cuarto * i / Arco;
                pts.Add(Mundo(fin + s * R2 * Mathf.Sin(t), v - R2 * (1f - Mathf.Cos(t)), d));
            }
            v -= R2; uIni = uc;
        }
        else
        {
            // puerto pegado al canal: curva directa hacia abajo y se desplaza al canal bajando
            for (int i = 1; i <= Arco; i++)
            {
                float t = Cuarto * i / Arco;
                pts.Add(Mundo(u, v - R * (1f - Mathf.Cos(t)), d0 + 0.002f + R * Mathf.Sin(t)));
            }
            v -= R; largoU = Mathf.Max(0.15f, Mathf.Sqrt(du * 0.18f));
        }

        float y0 = pisoY + AlturaPaso, yb = y0 + R3;
        int n = Mathf.Max(1, Mathf.CeilToInt((v - yb) / 0.02f));
        for (int i = 1; i <= n; i++)
        {
            float y = Mathf.Lerp(v, yb, i / (float)n), baja = v - y;
            float x = largoU > 0f ? Mathf.Lerp(uIni, uc, Suave(baja / largoU)) : uc;
            pts.Add(Mundo(x, y, Mathf.Lerp(d, FondoBajada, Suave(baja / 0.16f))));
        }
        for (int i = 1; i <= Arco; i++)
        {
            float t = Cuarto * i / Arco;
            pts.Add(Mundo(uc, yb - R3 * Mathf.Sin(t), FondoBajada + R3 * (1f - Mathf.Cos(t))));
        }
        pts.Add(Mundo(uc, y0, FondoSalida - 0.010f));
        p0 = Mundo(uc, y0, FondoSalida);
        return Remuestrear(pts, dst, 0.008f);
    }

    public static void Soltar(object quien)
    {
        for (int i = 0; i < Todas.Count; i++)
            for (int k = Todas[i].ocupantes.Count - 1; k >= 0; k--)
                if (Todas[i].ocupantes[k].quien == quien) Todas[i].ocupantes.RemoveAt(k);
    }

    Vector3 Lateral => Vector3.Cross(Vector3.up, frente);
    Vector3 Mundo(float u, float v, float d) { var p = origen + Lateral * u + frente * d; p.y = v; return p; }

    int Organizador(float v)
    {
        int m = -1; float mejor = Alcance;
        for (int i = 0; i < organizadores.Length; i++)
            if (Mathf.Abs(organizadores[i] - v) < mejor) { mejor = Mathf.Abs(organizadores[i] - v); m = i; }
        return m;
    }

    // Frontera entre unidades junto al puerto, del lado 'hacia': ahi no hay puertos.
    float Hueco(float v, float hacia)
    {
        float k = (v - baseU) / U;
        return baseU + (hacia > v ? Mathf.CeilToInt(k + 0.1f) : Mathf.FloorToInt(k - 0.1f)) * U;
    }

    /// <summary>a/b = salidas de cable, dA/dB = direccion de salida, dentro = cuanto empieza el tubo dentro de la bota.
    /// Devuelve false si el cable no alcanza (entonces se usa la fisica normal).</summary>
    public bool Trazar(object quien, Vector3 a, Vector3 dA, Vector3 b, Vector3 dB, float dentro, float largoCable,
                       Vector3[] dst, out int n, out float largo, out float distA, out float distB)
    {
        n = 0; largo = 0f; distA = distB = 0.012f;
        Soltar(quien);
        int carril = 0;
        for (bool ocupado = true; ocupado; )
        {
            ocupado = false;
            foreach (var o in ocupantes) if (o.carril == carril) { carril++; ocupado = true; break; }
        }
        Vector3 lat = Lateral;
        float uA = Vector3.Dot(a - origen, lat), uB = Vector3.Dot(b - origen, lat), vA = a.y, vB = b.y;
        // carriles: 2 fondos x 3 alturas dentro de la anilla
        float D = fondo + (carril % 2) * 0.0058f - 0.0029f;
        float dv = ((carril / 2) % 3 - 1) * 0.0064f;

        int oa = Organizador(vA), ob = Organizador(vB);
        bool mismaFila = Mathf.Abs(vA - vB) < 0.012f;
        float s = uB >= uA ? 1f : -1f;
        Vector3 sa = a - dA * dentro, sb = b - dB * dentro;
        pts.Clear();
        pts.Add(sa);
        pts.Add(a + dA * 0.004f);

        bool comun = (oa >= 0 && oa == ob) || (oa < 0 && ob < 0 && Mathf.Abs(vA - vB) < 0.05f);
        if (comun)
        {
            float h = oa >= 0 ? organizadores[oa] + dv : Hueco(Mathf.Min(vA, vB), -100f) + dv * 0.5f;
            bool mismoLado = (vA - h) * (vB - h) > 0f;
            // del mismo lado hay que volver a subir: se abre el lazo para respetar el radio
            float abrir = mismoLado ? Mathf.Max(0f, (2.4f * RadioCurva - Mathf.Abs(uB - uA)) * 0.5f) : 0f;
            float ua = uA - s * abrir, ub = uB + s * abrir;
            float medio = Mathf.Min(RadioCurva, Mathf.Abs(ub - ua) * 0.5f);
            pts.Add(Mundo(ua, (vA + h) * 0.5f, D));
            pts.Add(Mundo(ua + s * medio * 0.3f, h, D));
            pts.Add(Mundo((ua + ub) * 0.5f, h, D));
            pts.Add(Mundo(ub - s * medio * 0.3f, h, D));
            pts.Add(Mundo(ub, (vB + h) * 0.5f, D));
        }
        else
        {
            if (verticales.Length == 0) return false;
            float uV = verticales[0];
            for (int i = 1; i < verticales.Length; i++)
                if (Mathf.Abs(uA - verticales[i]) + Mathf.Abs(uB - verticales[i]) < Mathf.Abs(uA - uV) + Mathf.Abs(uB - uV)) uV = verticales[i];
            float hA = oa >= 0 ? organizadores[oa] + dv : Hueco(vA, mismaFila ? -100f : vB) + dv * 0.3f;
            float hB = ob >= 0 ? organizadores[ob] + dv : Hueco(vB, mismaFila ? -100f : vA) + dv * 0.3f;
            float uc = uV + (carril % 3 - 1) * 0.004f;
            float ea_ = Mathf.Sign(uc - uA), eb_ = Mathf.Sign(uc - uB);
            pts.Add(Mundo(uA, (vA + hA) * 0.5f, D));
            pts.Add(Mundo(uA + ea_ * 0.03f, hA, D));
            pts.Add(Mundo(uc - ea_ * 0.028f, hA, D));
            if (Mathf.Abs(hA - hB) > 0.02f)
            {
                float g = Mathf.Sign(hB - hA), t = Mathf.Min(0.028f, Mathf.Abs(hB - hA) * 0.4f);
                pts.Add(Mundo(uc, hA + g * t, D));
                pts.Add(Mundo(uc, hB - g * t, D));
            }
            pts.Add(Mundo(uc - eb_ * 0.028f, hB, D));
            pts.Add(Mundo(uB + eb_ * 0.03f, hB, D));
            pts.Add(Mundo(uB, (vB + hB) * 0.5f, D));
        }
        pts.Add(b + dB * 0.004f);
        pts.Add(sb);

        n = Suavizar(dst, dentro + 0.004f);
        for (int i = 1; i < n; i++) largo += Vector3.Distance(dst[i - 1], dst[i]);
        if (largo > largoCable - 0.02f) { n = 0; return false; }

        var oc = new Ocupante { quien = quien, carril = carril };
        distA = Etiqueta(dst, n, largo, false, out oc.etqA);
        ocupantes.Add(oc);
        distB = Etiqueta(dst, n, largo, true, out oc.etqB);
        return true;
    }

    // Distancia al extremo que mas separa la etiqueta de las ya puestas en este rack.
    static readonly float[] Candidatas = { 0.012f, 0.028f, 0.046f, 0.066f, 0.090f, 0.118f };
    float Etiqueta(Vector3[] p, int n, float largo, bool desdeB, out Vector3 centro)
    {
        float mejor = -1f, dist = 0.012f; centro = desdeB ? p[n - 1] : p[0];
        foreach (float c in Candidatas)
        {
            if (c + 0.035f > largo * 0.5f && mejor >= 0f) break;
            float obj = desdeB ? largo - c - 0.018f : c + 0.018f, ac = 0f;
            int i = 1;
            while (i < n - 1 && ac + Vector3.Distance(p[i - 1], p[i]) < obj) { ac += Vector3.Distance(p[i - 1], p[i]); i++; }
            Vector3 q = p[i];
            float libre = 0.06f;
            foreach (var o in ocupantes) libre = Mathf.Min(libre, Mathf.Min(Vector3.Distance(q, o.etqA), Vector3.Distance(q, o.etqB)));
            libre -= c * 0.02f;                       // a igualdad, cerca del conector
            if (libre > mejor) { mejor = libre; dist = c; centro = q; }
        }
        return dist;
    }

    // Curva con radio >= RadioCurva: se redondean solo las esquinas que lo violan; las salidas quedan rectas.
    int Suavizar(Vector3[] dst, float recto)
    {
        const float ds = 0.011f;
        int m = Remuestrear(pts, dst, ds);
        for (int pasada = 0; pasada < 60; pasada++)
        {
            float paso = 0f;
            for (int i = 1; i < m; i++) paso += Vector3.Distance(dst[i - 1], dst[i]);
            paso /= m - 1;
            int fijos = Mathf.Max(2, Mathf.CeilToInt(recto / paso) + 1);
            float hmax = paso * paso / (2f * RadioCurva);
            int malos = 0;
            for (int it = 0; it < 200; it++)
            {
                malos = 0;
                for (int i = fijos - 1; i <= m - fijos; i++)
                {
                    if (i < 1 || i > m - 2) continue;
                    Vector3 v = dst[i] - (dst[i - 1] + dst[i + 1]) * 0.5f;
                    float h = v.magnitude;
                    if (h <= hmax) continue;
                    malos++;
                    float wa = i - 1 >= fijos && i - 1 < m - fijos ? 1f : 0f, wb = i >= fijos && i < m - fijos ? 1f : 0f, wc = i + 1 >= fijos && i + 1 < m - fijos ? 1f : 0f;
                    float den = wa * 0.25f + wb + wc * 0.25f;
                    if (den == 0f) continue;
                    Vector3 c = v * ((h - hmax * 0.95f) / (h * den));
                    dst[i] -= c * wb; dst[i - 1] += c * (0.5f * wa); dst[i + 1] += c * (0.5f * wc);
                }
                if (malos == 0) break;
            }
            // reparte los puntos otra vez (el redondeo acorta el recorrido)
            for (int i = 0; i < m; i++) tmp[i] = dst[i];
            m = Remuestrear(tmp, m, dst, ds);
            if (malos == 0 && pasada > 2) break;
        }
        return m;
    }

    static int Remuestrear(List<Vector3> src, Vector3[] dst, float ds)
    {
        float total = 0f;
        for (int i = 1; i < src.Count; i++) total += Vector3.Distance(src[i - 1], src[i]);
        int m = Mathf.Clamp(Mathf.CeilToInt(total / ds) + 1, 12, dst.Length);
        float paso = total / (m - 1), ac = 0f, seg = Vector3.Distance(src[0], src[1]);
        int k = 1;
        for (int i = 0; i < m; i++)
        {
            float obj = paso * i;
            while (k < src.Count - 1 && ac + seg < obj) { ac += seg; k++; seg = Vector3.Distance(src[k - 1], src[k]); }
            dst[i] = Vector3.Lerp(src[k - 1], src[k], seg > 1e-7f ? Mathf.Clamp01((obj - ac) / seg) : 0f);
        }
        return m;
    }

    /// <summary>Remuestrea n puntos de src en m puntos equiespaciados de dst.</summary>
    public static int Remuestrear(Vector3[] src, int n, Vector3[] dst, float ds, int fijo = 0)
    {
        float total = 0f;
        for (int i = 1; i < n; i++) total += Vector3.Distance(src[i - 1], src[i]);
        int m = fijo > 0 ? fijo : Mathf.Clamp(Mathf.CeilToInt(total / ds) + 1, 12, dst.Length);
        float paso = total / (m - 1), ac = 0f, seg = Vector3.Distance(src[0], src[1]);
        int k = 1;
        for (int i = 0; i < m; i++)
        {
            float obj = paso * i;
            while (k < n - 1 && ac + seg < obj) { ac += seg; k++; seg = Vector3.Distance(src[k - 1], src[k]); }
            dst[i] = Vector3.Lerp(src[k - 1], src[k], seg > 1e-7f ? Mathf.Clamp01((obj - ac) / seg) : 0f);
        }
        return m;
    }
}
