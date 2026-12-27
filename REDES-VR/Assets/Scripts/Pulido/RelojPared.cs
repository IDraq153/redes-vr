// =============================================================================
// RelojPared.cs  -  REDES-VR (Pulido P3)
// Pone en hora las agujas de Reloj_Pared.fbx (hijos Aguja_Hora / Aguja_Min, pivote en el centro,
// pose del modelo = 10:10). Giran sobre el +Z del reloj (la cara mira a +Z local).
// Sin Update(): bucle async que actualiza cada 'intervalo' segundos con la hora del PC.
// =============================================================================
using System;
using UnityEngine;

public class RelojPared : MonoBehaviour
{
    public Transform agujaHora;
    public Transform agujaMin;
    [Tooltip("Segundos entre actualizaciones.")]
    public float intervalo = 15f;

    Quaternion rotHora, rotMin;      // rotaciones locales de la pose 10:10
    const float HoraBase = 10f * 30f + 10f * 0.5f;   // 305 grados
    const float MinBase = 10f * 6f;                  // 60 grados

    async void Start()
    {
        if (agujaHora == null) agujaHora = transform.Find("Aguja_Hora");
        if (agujaMin == null) agujaMin = transform.Find("Aguja_Min");
        if (agujaHora != null) rotHora = agujaHora.localRotation;
        if (agujaMin != null) rotMin = agujaMin.localRotation;
        try
        {
            while (true)
            {
                Poner(DateTime.Now);
                await Awaitable.WaitForSecondsAsync(intervalo, destroyCancellationToken);
            }
        }
        catch (OperationCanceledException) { }
    }

    void Poner(DateTime t)
    {
        float h = (t.Hour % 12) * 30f + t.Minute * 0.5f;
        float m = t.Minute * 6f + t.Second * 0.1f;
        // Angulo positivo alrededor de +Z (la cara) = horario visto de frente.
        if (agujaHora != null) agujaHora.localRotation = Quaternion.AngleAxis(h - HoraBase, Eje(agujaHora)) * rotHora;
        if (agujaMin != null) agujaMin.localRotation = Quaternion.AngleAxis(m - MinBase, Eje(agujaMin)) * rotMin;
    }

    // +Z del reloj expresado en el espacio del padre de la aguja (normalmente el propio reloj).
    Vector3 Eje(Transform aguja) =>
        aguja.parent != null ? aguja.parent.InverseTransformDirection(transform.forward) : Vector3.forward;
}
