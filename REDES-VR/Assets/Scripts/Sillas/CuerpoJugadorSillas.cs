// =============================================================================
// CuerpoJugadorSillas.cs  -  REDES-VR
// Hace que las sillas noten el cuerpo del jugador, con visor y en modo PC, sin tocar el rig guardado.
//  - El CharacterController ya choca con la silla (no la atraviesa); EmpujeSillas avisa del choque
//    y aqui se le da velocidad a la silla.
//  - Caminando de verdad en la sala (el CharacterController no se mueve) se usa la cabeza, solo de pie y andando
//    (sentarse o asomarse no la mueve).
//  - Un salto del cuerpo (> 0,4 m en un paso) o una laptop/terminal enfocada no mueven ninguna silla.
//  - Limita el Step Offset a 0,2 m en Play para que no se suba a las sillas.
// Va en /Sillas_Movibles (lo crea el menu). Solo FixedUpdate (fisica).
// =============================================================================
using Unity.XR.CoreUtils;
using UnityEngine;

public class CuerpoJugadorSillas : MonoBehaviour
{
    static CuerpoJugadorSillas actual;
    XROrigin origen;
    CharacterController cc;
    Vector3 cabezaAntes;
    Vector2 velCabeza;
    float rapidez;            // rapidez reciente del jugador (se conserva un instante al topar)
    bool hayAntes;

    void OnEnable() => actual = this;
    void OnDisable() { if (actual == this) actual = null; }

    /// <summary>Al agarrar: se apaga ya la colision con el cuerpo.</summary>
    public static void Revisar(SillaMovil s)
    {
        if (actual != null && actual.cc != null) s.SinColisionCon(actual.cc, true);
    }

    bool Buscar()
    {
        if (origen == null) origen = FindAnyObjectByType<XROrigin>();
        if (origen == null || origen.Camera == null) return false;
        if (cc == null)
        {
            cc = origen.GetComponent<CharacterController>();
            if (cc == null) cc = origen.GetComponentInChildren<CharacterController>(true);
            if (cc == null) return false;
        }
        if (!cc.TryGetComponent<EmpujeSillas>(out _)) cc.gameObject.AddComponent<EmpujeSillas>();
        if (cc.stepOffset > 0.2f) cc.stepOffset = 0.2f;
        return true;
    }

    void FixedUpdate()
    {
        if (!Buscar()) return;
        Vector3 cabeza = origen.Camera.transform.position;
        Vector3 d = cabeza - cabezaAntes;
        bool salto = hayAntes && d.x * d.x + d.z * d.z > SillaLogica.SaltoCuerpo * SillaLogica.SaltoCuerpo;
        velCabeza = salto || !hayAntes ? Vector2.zero : new Vector2(d.x, d.z) / Time.fixedDeltaTime;
        float vertical = hayAntes ? Mathf.Abs(d.y) / Time.fixedDeltaTime : 0f;
        cabezaAntes = cabeza;
        hayAntes = true;
        rapidez = salto ? 0f : Mathf.Max(velCabeza.magnitude, rapidez - 6f * Time.fixedDeltaTime);
        bool enfocado = TerminalPanel.Focused != null;      // el rig se teletransporta delante de la pantalla

        var todas = SillaMovil.Todas;
        for (int i = 0; i < todas.Count; i++)
        {
            var s = todas[i];
            Vector3 hacia = s.Cuerpo.position - cabeza;
            hacia.y = 0f;
            bool encima = (enfocado || salto) && !s.Agarrada && (enfocado || Solapa(s));
            if (encima)
            {
                if (!s.SinJugador) s.Quieta();
                s.SinColisionCon(cc, true);
                continue;
            }
            if (s.SinJugador)
            {
                // ModoPC vuelve a encender la colision al soltar: se apaga otra vez hasta que no se solapen
                s.SinColisionCon(cc, s.Agarrada || Solapa(s));
                continue;
            }
            if (salto || s.Agarrada || hacia.sqrMagnitude > 1f) continue;
            if (!SillaLogica.CabezaEmpuja(cabeza.y - s.Cuerpo.position.y, velCabeza.magnitude, vertical)) continue;
            if (velCabeza.x * hacia.x + velCabeza.y * hacia.z <= 0f) continue;
            if (s.DistanciaPlana(cabeza) < 0.18f) s.Empujar(hacia, SillaLogica.VelocidadEmpuje(rapidez), cabeza);
        }
    }

    bool Solapa(SillaMovil s) => s.DistanciaPlana(cc.transform.TransformPoint(cc.center)) < cc.radius + cc.skinWidth + 0.02f;

    /// <summary>El CharacterController topo con una silla al moverse.</summary>
    public static void Choque(SillaMovil s, CharacterController quien, Vector3 movimiento, Vector3 punto)
    {
        if (actual == null || s.Agarrada || s.SinJugador || TerminalPanel.Focused != null) return;
        movimiento.y = 0f;
        Vector3 hacia = s.Cuerpo.worldCenterOfMass - quien.transform.TransformPoint(quien.center);
        hacia.y = 0f;
        if (movimiento.magnitude < 0.3f || Vector3.Dot(movimiento.normalized, hacia.normalized) < 0.25f) return;
        s.Empujar(hacia, SillaLogica.VelocidadEmpuje(actual.rapidez), punto);
    }
}
