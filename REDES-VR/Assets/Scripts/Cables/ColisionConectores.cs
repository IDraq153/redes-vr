// =============================================================================
// ColisionConectores.cs  -  REDES-VR (cables v6)
// Los conectores no chocan con nada que se mueva: cuerpo y manos del jugador, sillas, equipos en mano
// ni puertas. Siguen descansando en mesas, repisas y piso, y los puertos (triggers) no se tocan.
// Solo IgnoreCollision por pareja: no cambia capas ni componentes. Sin Update() ni busquedas periodicas:
// la lista se rehace solo cuando algo se crea o cambia (tablero, equipos montados, jugador nuevo).
// Tambien guarda que conectores va arrastrando un cable: esos no se enchufan solos (solo con la mano).
// =============================================================================
using System.Collections.Generic;
using UnityEngine;

public static class ColisionConectores
{
    static readonly List<Collider> moviles = new List<Collider>(128);
    static readonly List<Collider> jugador = new List<Collider>(4);
    static readonly Dictionary<Transform, Collider[]> propios = new Dictionary<Transform, Collider[]>(64);
    static readonly HashSet<Transform> arrastrados = new HashSet<Transform>();
    static bool sucio = true, arrancado, pendiente;
    static int ultimo = -1;               // fotograma del ultimo Cambio aplicado

    /// <summary>Cambia cada vez que hay que releer la escena (lo usa tambien ObstaculosCables).</summary>
    public static int Version { get; private set; } = 1;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void Reiniciar() { moviles.Clear(); jugador.Clear(); propios.Clear(); arrastrados.Clear(); sucio = true; arrancado = false; pendiente = false; ultimo = -1; Version++; }

    // ------------------------------------------------------------------ enchufe
    /// <summary>Lo arrastro el cable: los puertos lo ignoran hasta que lo tome una mano.</summary>
    public static void SoloMano(Transform conector) { if (conector != null) arrastrados.Add(conector); }
    public static void PermitirEnchufe(Transform conector) { if (conector != null) arrastrados.Remove(conector); }
    public static bool SinEnchufe(Transform conector) => arrastrados.Count > 0 && arrastrados.Contains(conector);

    // ------------------------------------------------------------------ colision
    /// <summary>true si el collider pertenece a algo que no debe empujar ni ser empujado por un conector.</summary>
    public static bool EsMovil(Collider c)
    {
        if (c == null || c.isTrigger) return false;
        if (c is CharacterController || c.GetComponentInParent<CharacterController>() != null) return true;
        var rb = c.attachedRigidbody;
        if (rb != null) return rb.GetComponent<CableConnector>() == null && rb.GetComponent<ConectorCorriente>() == null;
        return EsPuerta(c);
    }

    public static bool EsPuerta(Collider c) =>
        c.name == "Hoja" || c.name == "Puerta_Hoja" || c.GetComponentInParent<RackDoor>() != null;

    /// <summary>Se creo, se saco o cambio un objeto: se relee la escena y se reaplica a todos los conectores.</summary>
    public static void Cambio()
    {
        sucio = true; Version++;
        // como mucho una vez por fotograma; lo que llegue despues se atiende en el siguiente
        if (Time.frameCount == ultimo) { if (!pendiente) _ = EnElSiguiente(); return; }
        ultimo = Time.frameCount;
        Releer();
        foreach (var par in propios) if (par.Key != null) Parejas(par.Key, par.Value, moviles);
    }

    static async Awaitable EnElSiguiente()
    {
        pendiente = true;
        await Awaitable.NextFrameAsync();
        if (!pendiente) return;               // la escena se recargo mientras tanto
        pendiente = false;
        Cambio();
    }

    /// <summary>El CharacterController se apago y encendio (teletransporte): PhysX olvida sus parejas.</summary>
    public static void JugadorReactivado()
    {
        foreach (var par in propios) if (par.Key != null) Parejas(par.Key, par.Value, jugador);
    }

    /// <summary>Una vez por escena, cuando todos los Start ya corrieron (las sillas montan su fisica ahi).</summary>
    public static void TrasElArranque() { if (arrancado) return; arrancado = true; Cambio(); }

    static void AlSacar(EquipoMontable e) => Cambio();

    static void Releer()
    {
        if (!sucio) return;
        sucio = false;
        // se suscribe aqui: los Reiniciar() de estas clases vacian sus eventos al recargar la escena
        DispensadorCentral.AlCambiar -= Cambio; DispensadorCentral.AlCambiar += Cambio;
        EquipoMontable.AlMontar -= AlSacar; EquipoMontable.AlMontar += AlSacar;
        EquipoMontable.AlDesmontar -= AlSacar; EquipoMontable.AlDesmontar += AlSacar;
        moviles.Clear(); jugador.Clear();
        foreach (var c in Object.FindObjectsByType<Collider>(FindObjectsInactive.Exclude))
        {
            if (!EsMovil(c)) continue;
            moviles.Add(c);
            if (c is CharacterController) jugador.Add(c);
        }
    }

    public static void Aplicar(Transform conector)
    {
        if (conector == null) return;
        Releer();
        if (!propios.TryGetValue(conector, out var mios) || mios.Length == 0 || mios[0] == null)
            propios[conector] = mios = conector.GetComponentsInChildren<Collider>();
        Parejas(conector, mios, moviles);
    }

    static void Parejas(Transform conector, Collider[] mios, List<Collider> otros)
    {
        foreach (var m in mios)
        {
            if (m == null || m.isTrigger || !m.enabled || !m.gameObject.activeInHierarchy) continue;
            for (int i = 0; i < otros.Count; i++)
            {
                var o = otros[i];
                if (o != null && o != m && o.enabled && o.gameObject.activeInHierarchy && !o.transform.IsChildOf(conector))
                    Physics.IgnoreCollision(m, o, true);
            }
        }
    }
}
