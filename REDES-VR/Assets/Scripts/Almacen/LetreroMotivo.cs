// =============================================================================
// LetreroMotivo.cs  -  REDES-VR (hito 3): en el visor, al intentar sacar un equipo bloqueado,
// muestra el motivo unos segundos junto a el. Un solo objeto compartido, creado en Play la primera
// vez; nada que configurar. Sin Update().
// =============================================================================
using System.Collections;
using TMPro;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

public sealed class LetreroMotivo : MonoBehaviour
{
    const float Segundos = 2.5f;
    static LetreroMotivo unico;
    TextMeshPro texto;

    /// <summary>Solo al apretar el agarre con la mano libre (no si apunta a un cable).</summary>
    public static void Intento(EquipoMontable equipo, IXRSelectInteractor interactor, string motivo)
    {
        if (!(interactor is XRBaseInputInteractor mano) || mano.hasSelection) return;
        if (!mano.logicalSelectState.wasPerformedThisFrame) return;
        foreach (var h in mano.interactablesHovered)
            if (h.transform.GetComponent<CableConnector>() != null || h.transform.GetComponent<ConectorCorriente>() != null) return;
        Mostrar(equipo.transform.position, mano.transform.position, motivo);
    }

    static void Mostrar(Vector3 equipo, Vector3 mano, string motivo)
    {
        if (unico == null)
        {
            var go = new GameObject("Letrero_Motivo");
            unico = go.AddComponent<LetreroMotivo>();
            unico.texto = go.AddComponent<TextMeshPro>();
            unico.texto.fontSize = 0.3f;                          // unos 3 cm de alto de letra
            unico.texto.alignment = TextAlignmentOptions.Center;
            unico.texto.color = new Color(1f, 0.85f, 0.2f);
            unico.texto.rectTransform.sizeDelta = new Vector2(0.7f, 0.1f);
        }
        var cam = Camera.main;
        Vector3 ojo = cam != null ? cam.transform.position : mano;
        Vector3 p = equipo + Vector3.up * 0.09f;
        p += (ojo - p).normalized * 0.3f;                         // delante del rack
        unico.transform.SetPositionAndRotation(p, Quaternion.LookRotation(p - ojo, Vector3.up));
        unico.texto.text = motivo;
        unico.gameObject.SetActive(true);
        unico.StopAllCoroutines();
        unico.StartCoroutine(unico.Ocultar());
    }

    IEnumerator Ocultar()
    {
        yield return new WaitForSeconds(Segundos);
        gameObject.SetActive(false);
    }
}
