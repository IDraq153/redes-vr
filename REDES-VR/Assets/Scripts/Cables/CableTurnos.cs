// =============================================================================
// CableTurnos.cs  -  REDES-VR (cables v6)
// Presupuesto de CPU compartido por todos los cables, medido con Stopwatch en el propio juego.
//  - Prioridad 0 (lo lleva una mano): se calcula siempre.
//  - Prioridad 1 (su conector se mueve solo, p. ej. cayendo): si cabe; si no, al menos cada 2 fotogramas.
//  - Prioridad 2 (terminando de asentarse): por turnos, el que mas lleva esperando primero.
// Al que no le toca no hace nada ese fotograma (va mas lento, sin saltos). Sin asignaciones.
// =============================================================================
using UnityEngine;

public static class CableTurnos
{
    /// <summary>Milisegundos por fotograma para todos los cables juntos.</summary>
    public static float PresupuestoMs = 2f;
    /// <summary>Lo gastado en el ultimo fotograma con cables activos (para diagnostico).</summary>
    public static float UltimoMs { get; private set; }

    static int fotograma = -1, umbral, masEsperado, umbralMovil, masEsperadoMovil;
    static float enMano, moviendose, asentando, enManoAntes, moviendoseAntes;
    static bool forzadoMovil, forzadoQuieto;

    static void Nuevo()
    {
        if (Time.frameCount == fotograma) return;
        fotograma = Time.frameCount;
        UltimoMs = enMano + moviendose + asentando;
        enManoAntes = enMano; moviendoseAntes = moviendose;
        enMano = moviendose = asentando = 0f;
        umbral = masEsperado; masEsperado = 0;
        umbralMovil = masEsperadoMovil; masEsperadoMovil = 0;
        forzadoMovil = forzadoQuieto = false;
    }

    /// <summary>true si este cable puede calcularse en este fotograma. 'coste' = ms que tardo la ultima vez.</summary>
    public static bool Turno(int prioridad, float coste, ref int espera)
    {
        Nuevo();
        if (prioridad == 0) { espera = 0; return true; }
        // se reserva lo que gastaran los de mas prioridad que vienen despues en el mismo fotograma
        float usado = moviendose + asentando + Mathf.Max(enMano, enManoAntes);
        if (prioridad == 2) usado += Mathf.Max(0f, moviendoseAntes - moviendose);
        bool cabe = usado + coste <= PresupuestoMs && (prioridad == 1 || espera >= umbral);
        // nadie se queda congelado aunque la mano gaste todo
        // el turno forzado es del que mas lleva esperando (rota entre todos, sea cual sea su orden)
        if (!cabe && prioridad == 1 && espera >= 1 && espera >= umbralMovil && !forzadoMovil) cabe = forzadoMovil = true;
        if (!cabe && prioridad == 2 && espera >= 8 && espera >= umbral && !forzadoQuieto) cabe = forzadoQuieto = true;
        if (cabe) { espera = 0; return true; }
        espera++;
        if (prioridad == 2 && espera > masEsperado) masEsperado = espera;
        if (prioridad == 1 && espera > masEsperadoMovil) masEsperadoMovil = espera;
        return false;
    }

    public static void Gastar(int prioridad, float ms)
    {
        if (prioridad == 0) enMano += ms; else if (prioridad == 1) moviendose += ms; else asentando += ms;
    }
}
