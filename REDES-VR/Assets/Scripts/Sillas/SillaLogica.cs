// SillaLogica.cs - REDES-VR: calculos puros de las sillas movibles (sin UnityEngine, probables fuera de Unity).
// Todo en el plano del piso (x, z). Angulos en grados, igual que el eje Y de Unity.
using System;

public static class SillaLogica
{
    public const float VelMaxLlevada = 3f;     // m/s de la silla agarrada
    public const float AcelMax = 7.5f;         // m/s2: da sensacion de peso
    public const float Retraso = 0.15f;        // s: la silla va detras de la mano
    public const float GiroMax = 170f;         // grados/s
    public const float AcelGiro = 450f;        // grados/s2
    public const float SaltoMano = 1.2f;       // m en un paso: la mano salto (teletransporte) => nueva referencia
    public const float ManosJuntas = 0.1f;     // m en planta: mas cerca, el angulo entre manos no vale
    public const float ErrorTrabada = 1f, TiempoTrabada = 1.5f, ErrorSoltar = 3f;
    public const float SaltoCuerpo = 0.4f;     // m en un paso: salto del cuerpo, no mueve sillas
    public const float EmpujeMin = 0.7f, EmpujeMax = 1.5f;   // m/s al empujar con el cuerpo
    public const float AcelEmpuje = 9f;
    // peso y altura
    public const float Masa = 14f;                             // kg
    public const float VelSoltarMax = 1.5f;                    // m/s que conserva al soltarla
    public const float Tiron1 = 0.18f, Tiron2 = 0.12f;         // m que hay que subir la mano (1 o 2) para despegarla
    public const float Sube1 = 0.6f, Sube2 = 0.8f;             // m de silla por m de mano
    public const float AltoMax1 = 0.8f, AltoMax2 = 1.1f;
    public const float VelSubir = 1f, AcelSubir = 4f, Gravedad = 9.81f;
    public const float Escalon = 0.06f;                        // m: mas alto que esto no es piso
    public const float VelDeslizar = 1.2f;                     // m/s al resbalar de una mesa u otra silla
    public const float TiempoResbalar = 0.6f;                  // s: llega al sitio libre como mucho en este tiempo
    public const float TiempoAtascada = 0.2f;                  // s sin moverse en el aire = trabada
    public const float VelSoltarPC = 0.55f;                    // m/s en modo PC: desliza menos de 15 cm

    static float Limitar(float v, float a, float b) => v < a ? a : v > b ? b : v;

    public static float Acercar(float actual, float meta, float paso)
        => Math.Abs(meta - actual) <= paso ? meta : actual + Math.Sign(meta - actual) * paso;

    public static float DeltaAngulo(float desde, float hasta)
    {
        float d = (hasta - desde) % 360f;
        if (d > 180f) d -= 360f;
        if (d < -180f) d += 360f;
        return d;
    }

    /// <summary>Giro en Y contenido en un cuaternion (descomposicion giro/inclinacion).</summary>
    public static float GiroY(float qy, float qw)
        => Math.Abs(qy) < 1e-6f && Math.Abs(qw) < 1e-6f ? 0f : DeltaAngulo(0f, (float)(2.0 * Math.Atan2(qy, qw) * 180.0 / Math.PI));

    /// <summary>Donde debe estar la silla: se mueve como un solido pegado a la mano, pero solo en el piso.</summary>
    public static void Objetivo(float sx, float sz, float mx0, float mz0, float mx, float mz, float giro, out float x, out float z)
    {
        double a = giro * Math.PI / 180.0;
        float c = (float)Math.Cos(a), s = (float)Math.Sin(a);
        float dx = sx - mx0, dz = sz - mz0;
        x = mx + dx * c + dz * s;
        z = mz - dx * s + dz * c;
    }

    /// <summary>Velocidad siguiente de la silla agarrada: hacia el objetivo, con tope de velocidad y aceleracion.</summary>
    public static void Velocidad(float ex, float ez, float vx, float vz, float dt, out float nx, out float nz)
    {
        // rapidez deseada: proporcional al error, con tope y sin ir mas rapido de lo que puede frenar
        float e = (float)Math.Sqrt(ex * ex + ez * ez);
        float quiere = Math.Min(Math.Min(e / Retraso, (float)Math.Sqrt(2f * AcelMax * 0.7f * e)), VelMaxLlevada);
        float dx = e > 1e-5f ? ex / e * quiere : 0f, dz = e > 1e-5f ? ez / e * quiere : 0f;
        float ax = dx - vx, az = dz - vz;
        float a = (float)Math.Sqrt(ax * ax + az * az), tope = AcelMax * dt;
        if (a > tope) { ax *= tope / a; az *= tope / a; }
        nx = vx + ax; nz = vz + az;
    }

    public static float VelocidadGiro(float error, float actual, float dt)
    {
        float freno = (float)Math.Sqrt(2f * AcelGiro * 0.7f * Math.Abs(error));
        float tope = Math.Min(GiroMax, freno);
        return Acercar(actual, Limitar(error / 0.1f, -tope, tope), AcelGiro * dt);
    }

    /// <summary>Velocidad que el cuerpo le da a la silla segun la rapidez del jugador. Correr no la dispara.</summary>
    public static float VelocidadEmpuje(float rapidezJugador) => Limitar(0.65f * rapidezJugador, EmpujeMin, EmpujeMax);

    /// <summary>Empuje en la direccion (dx, dz) unitaria: nunca frena ni acumula por encima de 'meta'.</summary>
    public static void Empujar(float vx, float vz, float dx, float dz, float meta, float dt, out float nx, out float nz)
    {
        float falta = meta - (vx * dx + vz * dz);
        if (falta <= 0f) { nx = vx; nz = vz; return; }
        float paso = Math.Min(falta, AcelEmpuje * dt);
        nx = vx + dx * paso; nz = vz + dz * paso;
    }

    /// <summary>Con dos manos: actualiza 'giro' con el angulo entre ellas; si estan casi encima, lo conserva.</summary>
    public static void GiroDosManos(float dx, float dz, ref bool valido, ref float angulo0, ref float giro)
    {
        if (dx * dx + dz * dz < ManosJuntas * ManosJuntas) { valido = false; return; }
        float angulo = (float)(Math.Atan2(dx, dz) * 180.0 / Math.PI);
        if (!valido) { valido = true; angulo0 = angulo - giro; }     // sigue desde el giro que ya tenia
        giro = DeltaAngulo(angulo0, angulo);
    }

    /// <summary>Altura que pide la mano: nada hasta un tiron claro y despues sube menos que ella.</summary>
    public static float AlturaPedida(float subidaMano, int manos)
        => manos > 1 ? Limitar((subidaMano - Tiron2) * Sube2, 0f, AltoMax2) : Limitar((subidaMano - Tiron1) * Sube1, 0f, AltoMax1);

    /// <summary>Inversa de AlturaPedida: para tomar la referencia con la silla ya en alto sin que salte.</summary>
    public static float SubidaPara(float altura, int manos)
        => altura <= 0.001f ? 0f : manos > 1 ? Tiron2 + altura / Sube2 : Tiron1 + altura / Sube1;

    /// <summary>Altura de la silla agarrada: sube con esfuerzo, baja como mucho con la gravedad, nunca bajo el piso.</summary>
    public static void Levantar(ref float altura, ref float vy, float meta, float dt)
    {
        float quiere = Limitar((meta - altura) / 0.12f, -2.5f, VelSubir);
        vy = Acercar(vy, quiere, (quiere > vy ? AcelSubir : Gravedad) * dt);
        altura += vy * dt;
        if (altura <= 0f || (meta <= 0f && altura < 0.005f)) { altura = 0f; vy = 0f; }
    }

    /// <summary>Caida libre hasta 'apoyo'. Devuelve la rapidez del golpe (0 = sigue en el aire). Sin rebote.</summary>
    public static float Caer(ref float y, ref float vy, float apoyo, float dt)
    {
        vy -= Gravedad * dt;
        y += vy * dt;
        if (y > apoyo) return 0f;
        float golpe = -vy;
        y = apoyo; vy = 0f;
        return golpe;
    }

    /// <summary>Sitio libre mas cercano (anillos de 15 cm hasta 1,8 m).</summary>
    public static bool BuscarSitio(Func<float, float, bool> libre, float x, float z, out float sx, out float sz)
    {
        for (int r = 1; r <= 12; r++)
            for (int k = 0; k < 16; k++)
            {
                double a = k * Math.PI / 8.0;
                sx = x + (float)Math.Cos(a) * r * 0.15f;
                sz = z + (float)Math.Sin(a) * r * 0.15f;
                if (libre(sx, sz)) return true;
            }
        sx = x; sz = z;
        return false;
    }

    public static float RapidezResbalar(float dx, float dz)
        => Math.Max(VelDeslizar, (float)Math.Sqrt(dx * dx + dz * dz) / TiempoResbalar);

    /// <summary>La sombra (0,85 m) pisa una baldosa de 0,6 m; (dx, dz) entre sus centros.</summary>
    public static bool SombraSobreBaldosa(float dx, float dz) => Math.Abs(dx) < 0.55f && Math.Abs(dz) < 0.55f;

    /// <summary>true = la silla no puede seguir a la mano y hay que soltarla.</summary>
    public static bool Rendirse(float error, float rapidezSilla, float dt, ref float tiempo)
    {
        tiempo = error > ErrorTrabada && rapidezSilla < 0.2f ? tiempo + dt : 0f;
        return tiempo >= TiempoTrabada || error > ErrorSoltar;
    }

    /// <summary>La cabeza sola solo empuja andando de pie: sentarse o asomarse no.</summary>
    public static bool CabezaEmpuja(float altura, float rapidezPlana, float rapidezVertical)
        => altura > 1.3f && rapidezPlana > 0.5f && rapidezVertical < 0.3f;

    public static bool SitioImposible(float desnivel, float lejosDeCasa, bool haySuelo, float penetracion)
        => float.IsNaN(desnivel) || float.IsNaN(lejosDeCasa) || Math.Abs(desnivel) > 0.1f
           || lejosDeCasa > 25f || !haySuelo || penetracion > 0.08f;
}
