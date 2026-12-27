// =============================================================================
// DispensadorLogica.cs  -  REDES-VR (hito 3): datos y calculos de los cables del tablero.
// Sin MonoBehaviour: se prueba fuera de Unity.
// =============================================================================
using System;

public enum TipoDispensado { RedCorto, RedLargo, Troncal, Consola, Corriente }

public static class DispensadorLogica
{
    public const int Tipos = 5;
    /// <summary>Cables del tablero fuera a la vez (cada uno son unas 5 llamadas de dibujo).</summary>
    public const int MaxTotal = 16;

    // RedCorto, RedLargo, Troncal, Consola, Corriente
    static readonly int[] limites = { 8, 4, 3, 2, 7 };
    static readonly float[] largos = { 1.5f, 4f, 4f, 10f, 2.5f };

    public static int Limite(TipoDispensado t) => limites[(int)t];
    public static float Largo(TipoDispensado t) => largos[(int)t];
    public static float LargoMaxSimulado(float largo) => Math.Max(3f, largo);
    /// <summary>Sobrante que se dibuja en los cables largos (0 = todo, como los demas).</summary>
    public static float HolguraEnMano(float largo) => largo > 3f ? 0.8f : 0f;

    /// <summary>Cuantos quedan en un gancho, contando tambien el tope global.</summary>
    public static int Quedan(TipoDispensado t, int delTipo, int total)
        => Math.Max(0, Math.Min(Limite(t) - delTipo, MaxTotal - total));

    public static string Rotulo(int quedan) => quedan <= 0 ? "no quedan" : quedan == 1 ? "queda 1" : "quedan " + quedan;

    /// <summary>Id unico entre sesiones (azar de un Guid) y distinto de los de la escena (prefijo ALM_).
    /// Los de consola empiezan por "Consola" para que CableConnector.IsConsole sea true.</summary>
    public static string NuevoId(TipoDispensado t, Guid g)
    {
        const string abc = "0123456789ABCDEFGHJKLMNPQRSTUVWXYZ";
        var b = g.ToByteArray();
        ulong v = BitConverter.ToUInt64(b, 0) ^ BitConverter.ToUInt64(b, 8);
        var c = new char[8];
        for (int i = 0; i < c.Length; i++) { c[i] = abc[(int)(v % (ulong)abc.Length)]; v /= (ulong)abc.Length; }
        string s = new string(c);
        return t == TipoDispensado.Consola ? "Consola_ALM_" + s : "ALM_" + s;
    }

    // x0, x1, z0, z1 de cada sala (metros, planta): data center, almacen, pasillo, aula.
    static readonly float[][] salas =
    {
        new[] { -4.2f, 4.2f, -5.25f, 5.2f },
        new[] { -5.0f, -1.0f, -11.25f, -5.2f },
        new[] { -1.15f, 1.15f, -11.35f, -5.0f },
        new[] { -6.6f, 1.6f, -19.7f, -11.25f },
    };

    public static bool EnSalas(float x, float y, float z)
    {
        if (y < -0.3f || y > 3.2f) return false;
        foreach (var s in salas)
            if (x >= s[0] && x <= s[1] && z >= s[2] && z <= s[3]) return true;
        return false;
    }

    /// <summary>Delante del tablero (d = posicion respecto de su centro, en ejes del mundo; el tablero mira a +Z).</summary>
    public static bool EnTablero(float dx, float dy, float dz)
        => Math.Abs(dx) <= 1.0f && Math.Abs(dy) <= 0.6f && dz >= -0.1f && dz <= 0.45f;
}
