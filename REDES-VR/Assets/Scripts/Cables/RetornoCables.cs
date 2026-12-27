// =============================================================================
// RetornoCables.cs  -  REDES-VR: ningun cable se pierde.
//  - Cable sin ningun extremo enchufado ni en la mano, con los dos extremos en el piso (o alguno
//    fuera de las salas / encima de un rack) durante 'Segundos': vuelve solo (los del tablero a su
//    gancho; los demas a su posicion inicial). En mesa, carrito o repisa NO se toca.
//  - Un solo extremo enchufado y el otro en el piso: el suelto queda colgando junto al enchufado.
//  Sin Update(): un Awaitable que mira una vez por segundo. Se instala solo.
// =============================================================================
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

public sealed class RetornoCables : MonoBehaviour
{
    /// <summary>Segundos tirado antes de volver (se puede cambiar).</summary>
    public static float Segundos = 10f;
    const float Piso = 0.12f;          // m: por debajo de esto el conector esta en el piso
    const float Alto = 2.3f;           // m: por encima no se alcanza
    const float EnSuSitio = 0.3f;      // m: a menos de esto de su posicion inicial no hay nada que hacer

    readonly Dictionary<CableTubular, float> tirados = new Dictionary<CableTubular, float>(64);
    readonly List<XRGrabInteractable> colgados = new List<XRGrabInteractable>(8);
    readonly List<CableTubular> colgadosDe = new List<CableTubular>(8);
    static RetornoCables actual;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Instalar()
    {
        if (actual == null) actual = new GameObject("RetornoCables").AddComponent<RetornoCables>();
    }

    void Start() => _ = Mirar();

    async Awaitable Mirar()
    {
        try
        {
            while (true)
            {
                await Awaitable.WaitForSecondsAsync(1f, destroyCancellationToken);
                Revisar(1f);
            }
        }
        catch (OperationCanceledException) { }
    }

    static bool Perdido(Vector3 p) => p.y < -0.3f || p.y > Alto || Recintos.SalaDe(p, 0f) < 0;
    static bool Quieto(XRGrabInteractable g) =>
        !g.TryGetComponent<Rigidbody>(out var rb) || rb.isKinematic || rb.IsSleeping() || rb.linearVelocity.sqrMagnitude < 0.01f;

    static bool Fuera(XRGrabInteractable g) =>
        g.TryGetComponent<CableConnector>(out var c) ? (g.transform.position - c.Casa).sqrMagnitude > EnSuSitio * EnSuSitio : true;

    /// <summary>Sin enchufar, sin mano, y en el piso o fuera de alcance.</summary>
    static bool Tirado(CableTubular t)
    {
        var a = t.GrabA; var b = t.GrabB;
        if (a == null || b == null || a.isSelected || b.isSelected || t.EnchufadoA || t.EnchufadoB) return false;
        if (!Fuera(a) && !Fuera(b)) return false;
        Vector3 pa = a.transform.position, pb = b.transform.position;
        return Perdido(pa) || Perdido(pb) || (pa.y < Piso && pb.y < Piso);
    }

    static void Devolver(CableTubular t)
    {
        var d = DispensadorCentral.Actual;
        var cable = d != null ? d.De(t.GrabA) : null;
        if (cable != null) { d.Devolver(cable); return; }
        foreach (var g in new[] { t.GrabA, t.GrabB })
            if (g != null && g.TryGetComponent<CableConnector>(out var c)) c.VolverASitio();
    }

    /// <summary>Boton "Devolver todo": recoge ya los tirados.</summary>
    public static void DevolverSueltos()
    {
        foreach (var t in CableTubular.Todos.ToArray())
            if (t != null && Tirado(t)) Devolver(t);
    }

    void Revisar(float dt)
    {
        for (int i = CableTubular.Todos.Count - 1; i >= 0; i--)
        {
            if (i >= CableTubular.Todos.Count) continue;
            var t = CableTubular.Todos[i];
            if (t == null || t.GrabA == null || t.GrabB == null) continue;
            var a = t.GrabA; var b = t.GrabB;

            bool ea = t.EnchufadoA, eb = t.EnchufadoB;
            bool caido = false;
            if (ea != eb && (ea ? t.AnclaA : t.AnclaB).position.y > 0.3f)
            {
                var suelto = ea ? b : a;
                caido = !suelto.isSelected && Quieto(suelto) && (suelto.transform.position.y < Piso || Perdido(suelto.transform.position));
            }
            else if (!ea && !eb) caido = Tirado(t) && Quieto(a) && Quieto(b);

            if (!caido) { tirados.Remove(t); continue; }
            tirados.TryGetValue(t, out float s);
            s += dt;
            if (s < Segundos) { tirados[t] = s; continue; }
            tirados.Remove(t);
            if (ea != eb) Colgar(t, ea);
            else Devolver(t);
        }

        // un colgado cuyo otro extremo se desenchufo vuelve a ser un conector normal
        for (int i = colgados.Count - 1; i >= 0; i--)
        {
            var g = colgados[i]; var t = colgadosDe[i];
            if (g != null && t != null && !g.isSelected && (t.EnchufadoA || t.EnchufadoB)) continue;
            if (g != null && !g.isSelected) Kinematico(g, false);
            colgados.RemoveAt(i); colgadosDe.RemoveAt(i);
        }
    }

    // El suelto queda en el aire, bajo el extremo enchufado, listo para agarrarlo.
    void Colgar(CableTubular t, bool fijoEsA)
    {
        var suelto = fijoEsA ? t.GrabB : t.GrabA;
        Vector3 p = (fijoEsA ? t.AnclaA : t.AnclaB).position;
        Vector3 sale = fijoEsA ? t.SalidaA : t.SalidaB;
        sale.y = 0f;
        if (sale.sqrMagnitude < 0.01f) sale = Vector3.forward;
        Vector3 q = p + sale.normalized * 0.09f;
        q.y = Mathf.Clamp(p.y - Mathf.Min(0.3f, t.Largo * 0.5f), Mathf.Min(p.y, 0.6f), 1.5f);
        DispensadorCentral.Colocar(suelto.transform, q, Quaternion.LookRotation(Vector3.up, -sale));
        Kinematico(suelto, true);
        if (!colgados.Contains(suelto))
        {
            colgados.Add(suelto); colgadosDe.Add(t);
            suelto.selectExited.AddListener(Soltado);
        }
    }

    static void Kinematico(XRGrabInteractable g, bool si)
    {
        if (!g.TryGetComponent<Rigidbody>(out var rb)) return;
        rb.isKinematic = si;
        if (!si) rb.WakeUp();
    }

    // XRI devuelve al soltar el estado kinematico que habia al agarrar: se corrige un frame despues.
    void Soltado(SelectExitEventArgs a)
    {
        var g = a.interactableObject as XRGrabInteractable;
        if (g == null) return;
        g.selectExited.RemoveListener(Soltado);
        int i = colgados.IndexOf(g);
        if (i >= 0) { colgados.RemoveAt(i); colgadosDe.RemoveAt(i); }
        _ = Liberar(g);
    }

    async Awaitable Liberar(XRGrabInteractable g)
    {
        try
        {
            await Awaitable.NextFrameAsync(destroyCancellationToken);
            await Awaitable.NextFrameAsync(destroyCancellationToken);
            while (g != null && g.isSelected) await Awaitable.WaitForSecondsAsync(0.5f, destroyCancellationToken);   // en un puerto
            if (g != null) Kinematico(g, false);
        }
        catch (OperationCanceledException) { }
    }
}
