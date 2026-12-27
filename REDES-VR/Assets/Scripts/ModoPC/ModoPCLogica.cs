// =============================================================================
// ModoPCLogica.cs  -  REDES-VR (modo de escritorio)
// Calculos puros (solo Vector3 y Mathf): se pueden probar fuera de Unity.
// =============================================================================
using UnityEngine;

public static class ModoPCLogica
{
    // ---- movimiento (editables)
    public const float VelCaminar = 2.5f;      // m/s
    public const float VelCorrer = 5.0f;       // m/s (Shift)
    public const float VelAgachado = 1.2f;     // m/s
    public const float OjosDePie = 1.65f;      // m
    public const float OjosAgachado = 1.05f;   // m

    // ---- punteria
    // ---- terminales del data center
    public const float DistanciaTerminal = 0.5f;   // m entre la camara y la pantalla
    public const float LlenadoTerminal = 0.85f;    // fraccion de la ventana que ocupa la pantalla

    /// <summary>FOV vertical (grados) para que una pantalla de ese medio ancho y medio alto (m), vista de
    /// frente a 'distancia', llene la ventana sin salirse.</summary>
    public static float FovTerminal(float medioAncho, float medioAlto, float distancia, float aspecto)
    {
        float medio = Mathf.Max(medioAlto, medioAncho / Mathf.Max(0.1f, aspecto)) / LlenadoTerminal;
        return Mathf.Clamp(2f * Mathf.Atan(medio / distancia) * Mathf.Rad2Deg, FovMin, FovNormal);
    }

    public const float RadioPuerto = 0.012f;   // m: maximo error rayo-puerto (paso entre puertos: 15 mm)
    public const float RadioToma = 0.018f;     // las tomas de corriente son mas grandes (en la PDU estan a 4 cm)
    public const float FondoBoca = 0f;         // m: en SW2 el ancla esta en el mismo plano que la cara
    public const float MargenSoltar = 0.05f;   // m: con un cable, a menos de esto de un puerto el clic no suelta
    public const float MinFrente = 0.2f;       // coseno minimo entre la mira y la direccion de insercion
    public const float HolguraTapado = 0.06f;  // m: margen para que la propia cara del equipo no tape

    /// <summary>Velocidad horizontal en mundo. 'x' = derecha/izquierda, 'z' = adelante/atras (-1..1).</summary>
    public static Vector3 Velocidad(float x, float z, float yawGrados, bool correr, bool agachado)
    {
        float l2 = x * x + z * z;
        if (l2 < 1e-6f) return Vector3.zero;
        if (l2 > 1f) { float k = 1f / Mathf.Sqrt(l2); x *= k; z *= k; }     // en diagonal no se va mas rapido
        float v = agachado ? VelAgachado : correr ? VelCorrer : VelCaminar;
        float a = yawGrados * Mathf.Deg2Rad, s = Mathf.Sin(a), c = Mathf.Cos(a);
        return new Vector3((x * c + z * s) * v, 0f, (z * c - x * s) * v);
    }

    /// <summary>true si el puerto (ancla, direccion de insercion) esta bajo la mira. 'error' = a cuanto de la
    /// boca pasa el rayo (m), medido sobre el plano de la cara del equipo: entre varios puertos gana el menor.
    /// Medirlo en ese plano evita que, mirando de lado, gane el vecino.</summary>
    public static bool PuertoApuntado(Vector3 o, Vector3 d, Vector3 ancla, Vector3 adentro,
                                      float alcance, float obstaculo, out float error, float radio = RadioPuerto)
    {
        error = float.MaxValue;
        float frente = Vector3.Dot(d, adentro);
        if (frente < MinFrente) return false;                     // de canto o por detras del equipo
        Vector3 boca = ancla - adentro * FondoBoca;
        float t = Vector3.Dot(boca - o, adentro) / frente;        // corte del rayo con la cara
        if (t < 0.02f || t > alcance || t > obstaculo + HolguraTapado) return false;
        error = (o + d * t - boca).magnitude;
        return error <= radio;
    }

    /// <summary>true si el rayo pasa a menos de MargenSoltar del puerto, delante de la camara y sin algo que lo
    /// tape claramente.</summary>
    public static bool PuertoCerca(Vector3 o, Vector3 d, Vector3 ancla, float alcance, float obstaculo)
    {
        float t = Vector3.Dot(ancla - o, d);
        if (t <= 0f || t > alcance || t > obstaculo + 0.1f) return false;
        return (o + d * t - ancla).magnitude <= MargenSoltar;
    }

    // ---- zoom (clic derecho mantenido; editables)
    public const float FovNormal = 65f;          // grados (vertical)
    public const float FovZoom = 25f;            // aumento al empezar el zoom
    public const float FovMin = 12f;             // maximo aumento con la rueda
    public const float FovMax = 40f;             // minimo aumento con la rueda
    public const float PasoRueda = 0.85f;        // factor de FOV por muesca
    public const float TiempoZoom = 0.15f;       // s: en este tiempo se completa el 95 % de la transicion
    public const float ConoEnganche = 6f;        // grados: con un cable, puerto al que se centra al empezar
    public const float ConoEngancheMano = 1.2f;  // grados: manos vacias, solo si ya esta casi en la mira
    public const float ConoElegir = 2.5f;        // grados: con un cable, puerto resaltado
    public const float ConoIman = 1.2f;          // grados: el iman solo actua asi de cerca
    public const float Preferencia = 0.7f;       // el puerto ya elegido cuenta como mas cercano (no parpadea)
    public const float TiempoEnganche = 0.25f;   // s que dura el centrado inicial
    public const float VelEnganche = 18f;        // 1/s
    public const float VelIman = 4f;             // 1/s
    public const float QuietoIman = 0.15f;       // s sin mover el raton para que actue el iman
    public const float RatonCancela = 4f;        // px en un fotograma: el usuario manda

    public static float SuavizarFov(float actual, float meta, float dt)
    {
        float v = meta + (actual - meta) * Mathf.Exp(-3f * dt / TiempoZoom);
        return Mathf.Abs(v - meta) < 0.05f ? meta : v;
    }

    /// <summary>Sensibilidad del raton proporcional al aumento (1 con el FOV normal).</summary>
    public static float FactorSensibilidad(float fov)
        => Mathf.Min(1f, Mathf.Tan(fov * 0.5f * Mathf.Deg2Rad) / Mathf.Tan(FovNormal * 0.5f * Mathf.Deg2Rad));

    public static float RuedaFov(float fov, float rueda, float maximo)
    {
        if (rueda == 0f) return fov;
        return Mathf.Clamp(rueda > 0f ? fov * PasoRueda : fov / PasoRueda, FovMin, maximo);
    }

    /// <summary>Grados entre la direccion 'd' (unitaria) y el punto 'p' visto desde 'o'.</summary>
    public static float Angulo(Vector3 o, Vector3 d, Vector3 p)
    {
        Vector3 v = p - o;
        float largo = v.magnitude;
        if (largo < 1e-4f) return 180f;
        return Mathf.Acos(Mathf.Clamp(Vector3.Dot(d, v) / largo, -1f, 1f)) * Mathf.Rad2Deg;
    }

    /// <summary>Puntuacion de un puerto para el zoom (menor gana; float.MaxValue = fuera del cono).</summary>
    public static float Puntuar(float angulo, float cono, bool esElActual)
        => angulo > cono ? float.MaxValue : esElActual ? angulo * Preferencia : angulo;

    /// <summary>Guinada y cabeceo (positivo = abajo) para mirar 'p' desde 'o', en grados.</summary>
    public static void Orientacion(Vector3 o, Vector3 p, out float guinada, out float cabeceo)
    {
        Vector3 v = p - o;
        guinada = Mathf.Atan2(v.x, v.z) * Mathf.Rad2Deg;
        cabeceo = -Mathf.Atan2(v.y, Mathf.Sqrt(v.x * v.x + v.z * v.z)) * Mathf.Rad2Deg;
    }

    /// <summary>Diferencia de 'desde' a 'hasta' por el camino corto (-180..180).</summary>
    public static float Giro(float desde, float hasta)
    {
        float d = (hasta - desde) % 360f;
        return d > 180f ? d - 360f : d < -180f ? d + 360f : d;
    }

    /// <summary>Fraccion del error que el iman corrige este fotograma; 0 mientras se mueve el raton.</summary>
    public static float FactorIman(float dt, float segundosQuieto)
        => segundosQuieto < QuietoIman ? 0f : 1f - Mathf.Exp(-VelIman * dt);

    /// <summary>Donde sostener el conector con zoom: abajo a la derecha, fuera del centro de la vista.</summary>
    public static Vector3 PosApartada(float distancia, float fov, float aspecto)
    {
        float medio = distancia * Mathf.Tan(fov * 0.5f * Mathf.Deg2Rad);
        return new Vector3(medio * aspecto * 0.6f, -medio * 0.65f, distancia);
    }

    public const float MargenMano = 0.08f;       // m: con zoom, lo que se lleva queda a esto de puertos y caras
    public const float DistanciaMinMano = 0.1f;  // m desde los ojos: delante de la camara y sin corte por near clip

    /// <summary>Recorta 't' para que el punto o + d*t (d unitaria) no entre en la esfera (centro, radio).</summary>
    public static float AntesDeEsfera(Vector3 o, Vector3 d, float t, Vector3 centro, float radio)
    {
        Vector3 v = centro - o;
        float b = Vector3.Dot(v, d);
        float c = Vector3.Dot(v, v) - radio * radio;
        float disc = b * b - c;
        if (disc <= 0f || (b <= 0f && c > 0f)) return t;            // no la cruza, o queda detras
        return Mathf.Min(t, Mathf.Max(0f, b - Mathf.Sqrt(disc)));
    }

    /// <summary>Distancia a los ojos con zoom: nunca mas que sin zoom ('sinZoom') ni que el sitio libre.
    /// Si no hay sitio, se acerca a la camara hasta DistanciaMinMano.</summary>
    public static float ProfundidadZoom(float deseada, float sinZoom, float libre)
        => Mathf.Max(DistanciaMinMano, Mathf.Min(deseada, Mathf.Min(sinZoom, libre)));
}
