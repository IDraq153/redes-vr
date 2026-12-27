// =============================================================================
// ObstaculosCables.cs  -  REDES-VR: cajas (en mundo) de todo lo que un cable largo debe rodear,
// leidas de los colliders de la escena. La lista de colliders se renueva solo cuando algo se crea o cambia
// (ColisionConectores.Version) y sus cajas se releen en cada consulta (puertas, sillas y equipos que se mueven).
// =============================================================================
using System.Collections.Generic;
using UnityEngine;

public static class ObstaculosCables
{
    static readonly List<Collider> colliders = new List<Collider>(512);
    static readonly List<Bounds> cajas = new List<Bounds>(512);
    static float releer;
    static int version, versionSolidos;
    static readonly List<Collider> fijos = new List<Collider>(512);
    static readonly List<CableSimulador.Solido> solidos = new List<CableSimulador.Solido>(512);
    static float releerSolidos;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void Reiniciar() { colliders.Clear(); cajas.Clear(); fijos.Clear(); solidos.Clear(); releer = releerSolidos = 0f; version = versionSolidos = 0; }

    /// <summary>Lo que un cable no atraviesa a la vista: solo colliders sin Rigidbody (muebles, muros, equipos).
    /// Sillas, jugador, puertas y cosas en la mano quedan fuera: el cable no choca con ellos.</summary>
    public static List<CableSimulador.Solido> Solidos()
    {
        float t = Time.time;
        if (versionSolidos != ColisionConectores.Version)
        {
            versionSolidos = ColisionConectores.Version; releerSolidos = 0f;
            fijos.Clear();
            foreach (var c in Object.FindObjectsByType<Collider>(FindObjectsInactive.Exclude))
                if (Cuenta(c) && c.attachedRigidbody == null && !ColisionConectores.EsPuerta(c) && c.GetComponentInParent<CharacterController>() == null)
                    fijos.Add(c);
        }
        if (t >= releerSolidos)
        {
            releerSolidos = t + 0.5f;
            solidos.Clear();
            foreach (var c in fijos)
            {
                if (c == null || !c.enabled || !c.gameObject.activeInHierarchy) continue;
                var b = c.bounds;
                if (!Huella(b)) continue;
                var s = CableSimulador.Solido.Caja(b.min, b.max);
                if (c is BoxCollider bc && Quaternion.Angle(bc.transform.rotation, Quaternion.identity) > 1f)
                {
                    var tr = bc.transform;
                    Vector3 e = Vector3.Scale(bc.size, tr.lossyScale) * 0.5f;
                    s.c = tr.TransformPoint(bc.center);
                    s.e = new Vector3(Mathf.Abs(e.x), Mathf.Abs(e.y), Mathf.Abs(e.z));
                    s.q = tr.rotation; s.qi = Quaternion.Inverse(tr.rotation); s.girado = true;
                }
                solidos.Add(s);
            }
        }
        return solidos;
    }

    // Una malla que abarca una sala entera (paredes, piso) no es una huella: de eso se ocupa Recintos.
    static bool Huella(Bounds b) =>
        !(b.size.x > 1.5f && b.size.z > 1.5f && (b.size.y > 1.5f || b.size.y < 0.2f)) &&
        !(b.max.y < 0.03f || Mathf.Max(b.size.x, Mathf.Max(b.size.y, b.size.z)) < 0.12f);

    public static List<Bounds> Cajas()
    {
        float t = Time.time;
        if (version != ColisionConectores.Version)
        {
            version = ColisionConectores.Version; releer = 0f;
            colliders.Clear();
            foreach (var c in Object.FindObjectsByType<Collider>(FindObjectsInactive.Exclude))
                if (Cuenta(c)) colliders.Add(c);
        }
        if (t >= releer)
        {
            releer = t + 0.2f;
            cajas.Clear();
            foreach (var c in colliders)
            {
                if (c == null || !c.enabled || !c.gameObject.activeInHierarchy) continue;
                var b = c.bounds;
                if (!Huella(b)) continue;
                cajas.Add(b);
            }
        }
        return cajas;
    }

    static bool Cuenta(Collider c)
    {
        if (c.isTrigger || c is CharacterController || c.name == "CableTubular_Sonda") return false;
        var rb = c.attachedRigidbody;
        if (rb == null) return true;
        return rb.GetComponent<CableConnector>() == null && rb.GetComponent<ConectorCorriente>() == null;
    }
}
