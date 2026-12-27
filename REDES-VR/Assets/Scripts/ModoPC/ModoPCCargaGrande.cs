// =============================================================================
// ModoPCCargaGrande.cs  -  REDES-VR (modo de escritorio; preparado para la etapa del almacen)
// - ModoPCCargaGrande: ponlo en un equipo grande (con Rigidbody + XRGrabInteractable). En modo PC se
//   carga con una sola "mano", a su propia distancia, y choca al llevarlo (VelocityTracking).
// - IModoPCRanura: implementalo en el collider de una ranura de rack. La mira la detecta y, al hacer
//   clic con el equipo en la mano, se suelta y se llama a Colocar(). Aun no hay ninguna ranura.
// =============================================================================
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

public class ModoPCCargaGrande : MonoBehaviour
{
    [Tooltip("Distancia (m) delante de los ojos a la que se lleva.")]
    public float distancia = 0.9f;
    [Tooltip("Cuanto baja respecto de la mira (m), para no taparla.")]
    public float bajada = 0.35f;
}

public interface IModoPCRanura
{
    /// <summary>Texto para la mira, p. ej. "Rack A3 / U12".</summary>
    string Nombre { get; }
    bool Acepta(XRGrabInteractable equipo);
    void Colocar(XRGrabInteractable equipo);
}
