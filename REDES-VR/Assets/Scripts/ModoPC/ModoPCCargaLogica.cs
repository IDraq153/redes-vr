// =============================================================================
// ModoPCCargaLogica.cs  -  REDES-VR (modo de escritorio)
// Calculos puros para cargar y montar equipos (se prueban fuera de Unity). Constantes editables.
// =============================================================================
using UnityEngine;

public static class ModoPCCargaLogica
{
    public const float Distancia = 0.65f;        // m: cara frontal del equipo delante de los ojos
    public const float Bajada = 0.30f;           // m: cuanto queda bajo los ojos mirando al frente
    public const float ElevMin = 12f, ElevMax = 52f;   // grados bajo la horizontal
    public const float FactorAndando = 0.85f;    // 2,5 -> 2,1 m/s cargando
    public const float FactorCorriendo = 0.65f;  // 5 -> 3,25 m/s cargando
    public const float MantenerSacar = 0.4f;     // s de clic para sacar un equipo montado
    public const float AlcanceRack = 2.5f;
    public const float TiempoColocar = 0.35f;    // s del movimiento final
    public const float Holgura = 0.02f;          // m extra para volver a una postura mejor (no parpadea)
    public const int UMin = 2, UMax = 39;       // solo se monta de U2 a U39

    /// <summary>U de abajo permitida para un equipo de 'altura' U (todo el queda entre UMin y UMax).</summary>
    public static int LimitarU(int u, int altura) => (int)Mathf.Clamp(u, UMin, UMax + 1 - (altura < 1 ? 1 : altura));

    /// <summary>Forma de llevar el equipo: factor de distancia, desplazamiento lateral (m), giro (grados)
    /// y 'canto' (de punta: cara frontal arriba, el fondo hacia abajo).</summary>
    public struct Postura
    {
        public readonly float f, x, giro;
        public readonly bool canto;
        public Postura(float f, float x, float giro = 0f, bool canto = false) { this.f = f; this.x = x; this.giro = giro; this.canto = canto; }
    }

    // En orden de preferencia: delante; de lado; mas cerca; de punta pegado al cuerpo (cabe casi siempre).
    public static readonly Postura[] Posturas =
    {
        new Postura(1f, 0f), new Postura(1f, 0.08f), new Postura(1f, -0.08f),
        new Postura(0.77f, 0f), new Postura(0.77f, 0.08f), new Postura(0.77f, -0.08f),
        new Postura(1f, 0.17f), new Postura(1f, -0.17f),
        new Postura(0.55f, 0f), new Postura(0.55f, 0.1f), new Postura(0.55f, -0.1f), new Postura(0.55f, 0.2f), new Postura(0.55f, -0.2f),
        new Postura(0.55f, 0f, 0f, true), new Postura(0.55f, 0.12f, 0f, true), new Postura(0.55f, -0.12f, 0f, true),
        new Postura(0.4f, 0f, 0f, true), new Postura(0.4f, 0.12f, 0f, true), new Postura(0.4f, -0.12f, 0f, true),
        new Postura(0.26f, 0f, 0f, true), new Postura(0.26f, 0.08f, 0f, true), new Postura(0.26f, -0.08f, 0f, true),
        new Postura(0.55f, 0f, 90f), new Postura(0.26f, 0f, 90f, true),
    };

    public delegate bool Libre(int postura, float margen);

    /// <summary>La primera postura libre por preferencia; -1 si ninguna. Para volver a una mejor que la
    /// actual se exige un poco de holgura.</summary>
    public static int Elegir(Libre libre, int actual)
    {
        for (int i = 0; i < actual; i++)
            if (libre(i, Holgura)) return i;
        for (int i = Mathf.Max(actual, 0); i < Posturas.Length; i++)
            if (libre(i, 0f)) return i;
        for (int i = 0; i < actual; i++)
            if (libre(i, 0f)) return i;
        return -1;
    }

    /// <summary>Centro de la caja del equipo en el marco del jugador (x derecha, y arriba desde los pies,
    /// z adelante). 'mitad' = semiejes de la caja del equipo (ancho, alto, fondo).</summary>
    public static Vector3 Centro(Postura p, float distancia, float bajada, float ojos, float cabeceo, Vector3 mitad)
    {
        float elev = Mathf.Clamp(Mathf.Atan2(bajada, distancia) * Mathf.Rad2Deg + cabeceo, ElevMin, ElevMax);
        float alto = ojos - distancia * Mathf.Tan(elev * Mathf.Deg2Rad);
        float d = distancia * p.f;
        if (p.canto) return new Vector3(p.x, Mathf.Max(alto - mitad.z, mitad.z + 0.05f), d + mitad.y);
        return new Vector3(p.x, Mathf.Max(alto, mitad.y + 0.05f), d + (p.giro == 0f ? mitad.z : mitad.x));
    }

    /// <summary>U elegida con la rueda: se mantiene mientras la mira no se aleje mas de 1 U de donde estaba.</summary>
    public sealed class SelectorU
    {
        int ancla, elegida;
        bool activo;

        public int Actual(int apuntada)
        {
            if (activo && (apuntada - ancla > 1 || ancla - apuntada > 1)) activo = false;
            return activo ? elegida : apuntada;
        }

        public void Rueda(int apuntada, int paso)
        {
            elegida = (int)Mathf.Clamp(Actual(apuntada) + paso, UMin, UMax);
            ancla = apuntada;
            activo = true;
        }

        public void Limpiar() => activo = false;
    }

    /// <summary>Corte de un rayo con una caja centrada en el origen (semiejes h), en su espacio.</summary>
    public static bool RayoCaja(Vector3 o, Vector3 d, Vector3 h, out float t)
    {
        float t0 = 0f, t1 = float.MaxValue;
        t = 0f;
        if (!Franja(o.x, d.x, h.x, ref t0, ref t1) || !Franja(o.y, d.y, h.y, ref t0, ref t1) ||
            !Franja(o.z, d.z, h.z, ref t0, ref t1)) return false;
        t = t0;
        return true;
    }

    static bool Franja(float o, float d, float h, ref float t0, ref float t1)
    {
        if (Mathf.Abs(d) < 1e-6f) return o >= -h && o <= h;
        float a = (-h - o) / d, b = (h - o) / d;
        t0 = Mathf.Max(t0, Mathf.Min(a, b));
        t1 = Mathf.Min(t1, Mathf.Max(a, b));
        return t0 <= t1;
    }
}
