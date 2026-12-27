// =============================================================================
// CableLineRenderer.cs  -  REDES-VR (Fase 1; recorrido por el piso y rollo: hito 6.3)
// Cable visual provisional entre dos conectores: LineRenderer con una curva que
// "cuelga" segun la holgura. Barato para VR (1 draw call, sin fisica, sin red).
// Mas adelante se reemplaza por el cable Verlet/Spline.
// Pulido P1: si el GameObject tiene CableTubular, este componente queda desactivado y solo
// se usa su BuildPath() (forma inicial y modo ruta de los cables largos).
//
// Hito 6.3 (cable de consola largo del aula, ~10 m). Todo es OPCIONAL: con los valores
// por defecto (useFloor = false, sin 'viaNearA', coilDistance = 0) el cable se dibuja
// EXACTAMENTE igual que antes (patch cords del aula y del data center).
//  - useFloor + floorY : ningun punto baja del piso; si los extremos estan lejos
//                        (> floorRouteDistance) el cable baja al piso, va por el piso y
//                        sube al otro extremo (en vez de atravesar mesas en linea recta).
//  - viaNearA          : puntos de paso (p. ej. por detras de la laptop hasta el borde de
//                        la mesa) que se usan solo mientras el extremo A esta a menos de
//                        'viaRadius' del primero: o sea, cuando A esta enchufado en su puesto.
//  - coilDistance      : si los dos extremos estan juntos (cable guardado) y sobra mucho
//                        cable, se dibuja enrollado (anillos planos) en 'coilCenter'.
// =============================================================================
using System.Collections.Generic;
using UnityEngine;

[RequireComponent(typeof(LineRenderer))]
public class CableLineRenderer : MonoBehaviour
{
    [Tooltip("Punto de salida del cable en el conector A (la 'bota' trasera).")]
    public Transform anchorA;
    [Tooltip("Punto de salida del cable en el conector B.")]
    public Transform anchorB;
    [Tooltip("Largo total del cable en metros.")]
    public float cableLength = 0.8f;
    [Range(4, 40)] public int segments = 16;

    [Header("Piso (hito 6.3, opcional)")]
    public bool useFloor = false;
    [Tooltip("Altura del piso en el mundo (m)")]
    public float floorY = 0f;
    [Tooltip("Si los extremos estan mas lejos que esto (m, en horizontal), el cable va por el piso")]
    public float floorRouteDistance = 1.0f;
    [Tooltip("Al bajar al piso, cuanto se separa (m) del extremo hacia el otro extremo")]
    public float dropOffset = 0.15f;

    [Header("Puntos de paso junto al extremo A (opcional)")]
    public Transform[] viaNearA;
    [Tooltip("Se usan solo si A esta a menos de esto (m) del primer punto de paso")]
    public float viaRadius = 0.25f;

    [Header("Rollo (cable guardado, opcional)")]
    [Tooltip("0 = desactivado. Si A y B estan mas cerca que esto (m) y sobra cable, se dibuja enrollado")]
    public float coilDistance = 0f;
    public Transform coilCenter;
    public float coilRadius = 0.05f;
    [Range(1, 12)] public int coilTurns = 6;

    LineRenderer line;
    readonly List<Vector3> keys = new List<Vector3>(12);
    readonly List<Vector3> pts = new List<Vector3>(128);
    const float FloorLift = 0.004f;      // radio del cable sobre el piso

    void Awake()
    {
        line = GetComponent<LineRenderer>();
        line.useWorldSpace = true;
        line.positionCount = segments;
    }

    void LateUpdate()
    {
        if (anchorA == null || anchorB == null) return;
        ComputePath();
        if (line.positionCount != pts.Count) line.positionCount = pts.Count;
        for (int i = 0; i < pts.Count; i++) line.SetPosition(i, pts[i]);
    }

    // Calcula el recorrido actual en 'pts'. Devuelve true si el cable esta enrollado.
    bool ComputePath()
    {
        Vector3 a = anchorA.position, b = anchorB.position;
        pts.Clear();
        bool coiled = coilDistance > 0f && Vector3.Distance(a, b) < coilDistance && cableLength > 1f;
        if (coiled) BuildCoil(a, b);
        else if (useFloor || (viaNearA != null && viaNearA.Length > 0)) BuildRouted(a, b);
        else BuildSag(a, b, cableLength, segments, false);      // comportamiento original
        return coiled;
    }

    /// <summary>
    /// Pulido P1: devuelve en 'output' el mismo recorrido que dibujaria este componente (en mundo),
    /// sin tocar el LineRenderer. Lo usa CableTubular como forma inicial / modo ruta.
    /// Devuelve true si el cable esta enrollado (rollo).
    /// </summary>
    public bool BuildPath(List<Vector3> output)
    {
        output.Clear();
        if (anchorA == null || anchorB == null) return false;
        bool coiled = ComputePath();
        output.AddRange(pts);
        return coiled;
    }

    // Curva original: parabola con la gravedad hacia abajo segun la holgura.
    void BuildSag(Vector3 a, Vector3 b, float length, int n, bool skipFirst)
    {
        float dist = Vector3.Distance(a, b);
        float slack = Mathf.Max(0f, length - dist);
        float sag = Mathf.Sqrt(slack * (length + dist)) * 0.35f;
        for (int i = skipFirst ? 1 : 0; i < n; i++)
        {
            float t = i / (n - 1f);
            Vector3 p = Vector3.Lerp(a, b, t);
            p.y -= sag * 4f * t * (1f - t);
            if (useFloor && p.y < floorY + FloorLift) p.y = floorY + FloorLift;
            pts.Add(p);
        }
    }

    // A -> (puntos de paso) -> piso -> piso -> B. Sin holgura visible: lo que sobra "queda en el piso".
    void BuildRouted(Vector3 a, Vector3 b)
    {
        keys.Clear();
        keys.Add(a);
        bool vias = viaNearA != null && viaNearA.Length > 0 && viaNearA[0] != null &&
                    Vector3.Distance(a, viaNearA[0].position) < viaRadius;
        if (vias) foreach (var v in viaNearA) if (v != null) keys.Add(v.position);

        Vector3 tail = keys[keys.Count - 1];
        bool floor = useFloor && Flat(b - tail).magnitude > floorRouteDistance;
        if (!floor && !vias) { BuildSag(a, b, cableLength, segments, false); return; }

        if (floor)
        {
            Vector3 dir = Flat(b - tail).normalized;
            Vector3 dA = tail + (vias ? Vector3.zero : dir * dropOffset);   // tras los puntos de paso: cae en vertical
            Vector3 dB = b - dir * dropOffset;
            dA.y = dB.y = floorY + FloorLift;
            keys.Add(dA);
            keys.Add(dB);
        }
        keys.Add(b);

        // Tramo final con algo de comba si no va por el piso; el resto, rectas subdivididas.
        for (int k = 0; k < keys.Count - 1; k++)
        {
            Vector3 p = keys[k], q = keys[k + 1];
            if (!floor && k == keys.Count - 2)
            {
                float used = 0f;
                for (int j = 0; j < keys.Count - 2; j++) used += Vector3.Distance(keys[j], keys[j + 1]);
                BuildSag(p, q, Mathf.Max(Vector3.Distance(p, q), cableLength - used), Mathf.Max(4, segments / 2), k > 0);
                continue;
            }
            int n = Mathf.Clamp(Mathf.CeilToInt(Vector3.Distance(p, q) / 0.25f) + 1, 2, 12);
            for (int i = (k == 0 ? 0 : 1); i < n; i++)
            {
                Vector3 r = Vector3.Lerp(p, q, i / (n - 1f));
                if (useFloor && r.y < floorY + FloorLift) r.y = floorY + FloorLift;
                pts.Add(r);
            }
        }
    }

    // Cable guardado: sale de A, da 'coilTurns' vueltas planas alrededor de coilCenter y llega a B.
    void BuildCoil(Vector3 a, Vector3 b)
    {
        Vector3 c = coilCenter != null ? coilCenter.position : (a + b) * 0.5f;
        float y0 = Mathf.Min(a.y, b.y, c.y);
        const int perTurn = 14;
        int total = coilTurns * perTurn;
        Vector3 start = a - c; start.y = 0f;
        float ang0 = start.sqrMagnitude > 1e-6f ? Mathf.Atan2(start.z, start.x) : 0f;
        pts.Add(a);
        for (int i = 0; i <= total; i++)
        {
            float t = i / (float)total;
            float ang = ang0 + t * coilTurns * 2f * Mathf.PI;
            float r = coilRadius * (0.92f + 0.08f * Mathf.Sin(t * 9f));      // vueltas no perfectas
            pts.Add(new Vector3(c.x + Mathf.Cos(ang) * r, y0 + 0.002f + t * 0.010f, c.z + Mathf.Sin(ang) * r));
        }
        pts.Add(b);
    }

    static Vector3 Flat(Vector3 v) { v.y = 0f; return v; }
}
