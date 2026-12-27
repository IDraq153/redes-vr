// =============================================================================
// ProyectorLogica.cs  -  REDES-VR: decisiones del proyector (encendido, antirrebote, latido, sonido).
// Sin Unity (se puede probar fuera). No va en ningun GameObject.
// =============================================================================
using System;

public sealed class ProyectorLogica
{
    public enum Situacion { Apagado, Encendiendo, Activo, Pausado, Error }
    public enum Accion { Nada, Pausar, Reanudar, Descargar }

    public const float Rebote = 0.7f;
    public const int LatidosPerdidos = 6;           // comprobaciones seguidas sin respuesta (~3 s)

    float _ultima = float.NegativeInfinity;
    int _perdidos;

    /// <summary>false = rebote (dos manos, rayo y mano a la vez, doble clic).</summary>
    public bool Pulsar(float ahora)
    {
        if (ahora - _ultima < Rebote) return false;
        _ultima = ahora;
        return true;
    }

    /// <summary>false = el navegador lleva demasiado sin responder.</summary>
    public bool Latido(bool responde)
    {
        _perdidos = responde ? 0 : _perdidos + 1;
        if (_perdidos < LatidosPerdidos) return true;
        _perdidos = 0;
        return false;
    }

    /// <summary>Que hacer segun la distancia. Nunca enciende: eso solo lo hacen los botones.</summary>
    /// <param name="lejos">mas alla de la distancia de descarga (solo cuenta sin mantenerEncendido)</param>
    public static Accion Decidir(Situacion s, bool dentro, bool lejos, bool mantener)
    {
        if (mantener) return s == Situacion.Pausado ? Accion.Reanudar : Accion.Nada;   // (casilla cambiada en Play)
        switch (s)
        {
            case Situacion.Activo: return dentro ? Accion.Nada : Accion.Pausar;
            case Situacion.Pausado: return dentro ? Accion.Reanudar : lejos ? Accion.Descargar : Accion.Nada;
            case Situacion.Error: return lejos ? Accion.Descargar : Accion.Nada;
            default: return Accion.Nada;
        }
    }

    /// <summary>
    /// Cuanto del sonido llega (0..1) segun donde este la cabeza. dx, dz: respecto del centro del aula; mx, mz: semiejes.
    /// La puerta esta en la pared +Z y da al pasillo (dxPasillo: distancia lateral al eje del pasillo).
    /// Dentro 1; por el pasillo baja hasta 0 en 'alcance' m; en el almacen y el data center 0.
    /// </summary>
    public static float Ganancia(float dx, float dz, float mx, float mz, float dxPasillo, float alcance)
    {
        const float holgura = 0.25f;                // la caja es algo menor que el aula real
        if (Math.Abs(dx) <= mx + holgura && Math.Abs(dz) <= mz + holgura) return 1f;
        float a = dz - (mz + holgura);
        if (a < 0f) return 0f;
        float g = 1f - Math.Min(1f, a / Math.Max(0.1f, alcance));
        float lado = 1f - Math.Min(1f, Math.Max(0f, (Math.Abs(dxPasillo) - 0.8f) / 0.25f));
        return g * g * lado;
    }
}
