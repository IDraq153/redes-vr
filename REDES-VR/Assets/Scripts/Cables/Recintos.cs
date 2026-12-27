// =============================================================================
// Recintos.cs  -  REDES-VR: salas y puertas del edificio (planta, en metros).
// Los cables no cruzan muros: con los dos extremos en la misma sala, la fisica queda
// encerrada en ella; en salas distintas, RutaCables lo lleva por los vanos de las puertas.
// Los racks y muebles NO estan aqui: se leen de los colliders de la escena (RutaCables).
// Si se mueve un muro o una puerta en Blender, cambiar aqui las medidas.
// =============================================================================
using UnityEngine;

public static class Recintos
{
    public const int DataCenter = 0, Pasillo = 1, Almacen = 2, Aula = 3;
    // x0, x1, z0, z1 (caras interiores)
    static readonly float[][] salas =
    {
        new[] { -4f,    4f,    -5f,     5f     },
        new[] { -1f,    1f,    -11.2f,  -5.2f  },
        new[] { -4.9f,  -1.1f, -11.1f,  -5.3f  },
        new[] { -6.5f,  1.5f,  -19.55f, -11.35f },
    };

    /// <summary>Vanos de las puertas en planta (x0, x1, z0, z1), solapados con las dos salas.</summary>
    public static readonly float[][] Vanos =
    {
        new[] { -0.38f, 0.38f,  -5.3f,  -4.9f  },   // data center - pasillo
        new[] { -1.2f,  -0.9f,  -7.85f, -6.95f },   // almacen - pasillo
        new[] { -0.42f, 0.42f,  -11.45f, -11.1f },  // aula - pasillo
    };
    public static float[] Sala(int i) => salas[i];
    public const int Salas = 4;

    /// <summary>Sala del punto (la mas cercana si esta dentro de un muro); -1 = lejos del edificio.</summary>
    public static int SalaDe(Vector3 p, float margen = 0.35f)
    {
        int mejor = -1; float d = margen * margen + 1e-6f;
        for (int i = 0; i < salas.Length; i++)
        {
            var s = salas[i];
            float dx = p.x - Mathf.Clamp(p.x, s[0], s[1]), dz = p.z - Mathf.Clamp(p.z, s[2], s[3]);
            float q = dx * dx + dz * dz;
            if (q < d) { d = q; mejor = i; if (q <= 0f) break; }
        }
        return mejor;
    }

    /// <summary>Caja de la sala (con 'r' de holgura a las paredes), ampliada para incluir a y b.</summary>
    public static void Caja(int sala, float r, Vector3 a, Vector3 b, out float x0, out float x1, out float z0, out float z1)
    {
        var s = salas[sala];
        x0 = Mathf.Min(s[0] + r, Mathf.Min(a.x, b.x)); x1 = Mathf.Max(s[1] - r, Mathf.Max(a.x, b.x));
        z0 = Mathf.Min(s[2] + r, Mathf.Min(a.z, b.z)); z1 = Mathf.Max(s[3] - r, Mathf.Max(a.z, b.z));
    }
}
