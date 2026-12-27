// =============================================================================
// Plumon.cs  -  REDES-VR (Pulido P2: pizarra usable)
// Plumon (modo Escribir) o borrador (modo Borrar) agarrable para la pizarra del aula.
// Requiere en el mismo GameObject: Rigidbody + XRGrabInteractable + Collider (no trigger).
// Hijo 'punta': su +Z apunta hacia donde escribe/borra.
//
// Coste: sin Update(). Bucle async (Awaitable):
//  - En la mano: 1 raycast corto por frame desde la punta; si toca una PizarraSuperficie a menos de
//    'contacto' m, traza el segmento desde el punto anterior (GPU, solo el rectangulo del trazo).
//  - Suelto: cada 0,5 s mira si se cayo (como CableConnector) y vuelve a la bandeja.
// Haptica suave al empezar a tocar la pizarra.
// =============================================================================
using System;
using System.Threading;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

[RequireComponent(typeof(XRGrabInteractable))]
public class Plumon : MonoBehaviour
{
    public enum Modo { Escribir, Borrar }

    public Modo modo = Modo.Escribir;
    public Color color = Color.black;
    [Tooltip("Hijo en la punta; su +Z apunta hacia la pizarra al escribir.")]
    public Transform punta;
    [Tooltip("Radio del trazo en mm (plumon ~3, borrador ~25).")]
    public float radioMm = 3f;
    [Tooltip("Distancia maxima (m) de la punta a la pizarra para que escriba.")]
    public float contacto = 0.012f;

    [Header("Anti-caida")]
    public float caidaMax = 0.4f;
    public float respawnDelay = 1.0f;

    XRGrabInteractable grab;
    Rigidbody rb;
    Vector3 homePos; Quaternion homeRot;
    CancellationTokenSource cts, esperaCts;
    PizarraSuperficie ultima;
    Vector2 ultimoUv;
    bool tocando;
    static readonly RaycastHit[] hits = new RaycastHit[8];

    void Awake()
    {
        grab = GetComponent<XRGrabInteractable>();
        rb = GetComponent<Rigidbody>();
        homePos = transform.position; homeRot = transform.rotation;
        if (punta == null) punta = transform;
    }

    void OnEnable()
    {
        grab.selectEntered.AddListener(OnSelect);
        cts = new CancellationTokenSource();
        _ = Bucle(cts.Token);
    }

    void OnDisable()
    {
        grab.selectEntered.RemoveListener(OnSelect);
        cts?.Cancel(); cts?.Dispose(); cts = null;
    }

    void OnSelect(SelectEnterEventArgs a) => esperaCts?.Cancel();     // empieza a escribir sin esperar el sondeo

    bool EnMano(out XRBaseInputInteractor mano)
    {
        mano = null;
        if (!grab.isSelected) return false;
        foreach (var i in grab.interactorsSelecting)
            if (!(i is XRSocketInteractor)) { mano = i as XRBaseInputInteractor; return true; }
        return false;
    }

    async Awaitable Bucle(CancellationToken ct)
    {
        try
        {
            float caido = 0f;
            while (true)
            {
                if (EnMano(out _)) { caido = 0f; await Escribiendo(ct); continue; }

                // suelto: anti-caida
                bool lejos = homePos.y - transform.position.y > caidaMax || (transform.position - homePos).sqrMagnitude > 64f;
                caido = lejos ? caido + 0.5f : 0f;
                if (caido > respawnDelay) { Volver(); caido = 0f; }

                esperaCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                try { await Awaitable.WaitForSecondsAsync(0.5f, esperaCts.Token); }
                catch (OperationCanceledException) { if (ct.IsCancellationRequested) throw; }
                finally { esperaCts.Dispose(); esperaCts = null; }
            }
        }
        catch (OperationCanceledException) { }
    }

    async Awaitable Escribiendo(CancellationToken ct)
    {
        tocando = false; ultima = null;
        while (EnMano(out var mano))
        {
            Tick(mano);
            await Awaitable.NextFrameAsync(ct);
        }
        tocando = false; ultima = null;
    }

    void Tick(XRBaseInputInteractor mano)
    {
        Vector3 dir = punta.forward;
        const float atras = 0.03f;
        int c = Physics.RaycastNonAlloc(punta.position - dir * atras, dir, hits, atras + contacto, ~0, QueryTriggerInteraction.Ignore);
        PizarraSuperficie s = null; float best = float.MaxValue; Vector3 punto = default;
        for (int k = 0; k < c; k++)
        {
            var sup = hits[k].collider.GetComponent<PizarraSuperficie>();
            if (sup == null || sup.Pizarra == null || hits[k].distance >= best) continue;
            best = hits[k].distance; s = sup; punto = hits[k].point;
        }
        if (s == null || !s.UvDesdeMundo(punto, out var uv)) { tocando = false; return; }

        var piz = s.Pizarra;
        float rpx = radioMm * 0.001f * s.PxPorMetro(piz.ancho);
        bool borrar = modo == Modo.Borrar;
        if (tocando && ultima == s && (uv - ultimoUv).sqrMagnitude < 0.04f)
        {
            float minMov = 0.5f / (s.uvRect.width * piz.ancho);          // < medio pixel: no repetir
            if ((uv - ultimoUv).sqrMagnitude < minMov * minMov) return;
            piz.Trazar(s, ultimoUv, uv, color, rpx, borrar);
        }
        else
        {
            piz.Trazar(s, uv, uv, color, rpx, borrar);
            if (mano != null) mano.SendHapticImpulse(borrar ? 0.25f : 0.15f, 0.03f);
        }
        ultima = s; ultimoUv = uv; tocando = true;
    }

    void Volver()
    {
        if (rb != null) { rb.linearVelocity = Vector3.zero; rb.angularVelocity = Vector3.zero; }
        transform.SetPositionAndRotation(homePos, homeRot);
    }
}
