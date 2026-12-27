// =============================================================================
// ReinicioLogica.cs  -  REDES-VR: confirmacion en dos pulsaciones de "REINICIAR TODO".
// Sin Unity (se puede probar fuera). No va en ningun GameObject.
// =============================================================================
public sealed class ReinicioLogica
{
    public enum Estado { Reposo, Confirmando, OfreceEscena, Trabajando }
    public enum Accion { Nada, Pedir, Todo, SoloEscena }

    public const float Rebote = 0.4f, Caducidad = 5f, CaducidadEscena = 15f;

    public Estado Actual { get; private set; } = Estado.Reposo;
    float ultima = float.NegativeInfinity, hasta;
    /// <summary>Cambia con cada estado nuevo: una caducidad atrasada no apaga una confirmacion nueva.</summary>
    public int Turno { get; private set; }

    public Accion Pulsar(float ahora)
    {
        if (Actual == Estado.Trabajando || ahora - ultima < Rebote) return Accion.Nada;   // dos manos a la vez no confirman
        ultima = ahora;
        if (Actual != Estado.Reposo && ahora <= hasta)
        {
            var accion = Actual == Estado.OfreceEscena ? Accion.SoloEscena : Accion.Todo;
            Cambiar(Estado.Trabajando);
            return accion;
        }
        hasta = ahora + Caducidad;
        Cambiar(Estado.Confirmando);
        return Accion.Pedir;
    }

    /// <summary>El laboratorio no responde: la siguiente pulsacion reinicia solo la escena.</summary>
    public void Ofrecer(float ahora)
    {
        hasta = ahora + CaducidadEscena;
        ultima = ahora;
        Cambiar(Estado.OfreceEscena);
    }

    public void Empezar() => Cambiar(Estado.Trabajando);
    public void Terminar() => Cambiar(Estado.Reposo);

    void Cambiar(Estado e) { Actual = e; Turno++; }
}
