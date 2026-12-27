// =============================================================================
// PizarraBoton.cs  -  REDES-VR (Pulido P2)
// Boton fisico de la bandeja de la pizarra: LIMPIAR (borra esa pizarra) o GUARDAR (PNG en EVIDENCIA\).
// Se pulsa con el rayo + gatillo (VR) o clic (simulador), como el teclado virtual.
// Requiere XRSimpleInteractable + Collider. Antirrebote 0,4 s; se hunde 4 mm al pulsar. Sin Update().
// =============================================================================
using TMPro;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

[RequireComponent(typeof(XRSimpleInteractable))]
public class PizarraBoton : MonoBehaviour
{
    public enum Accion { Limpiar, Guardar }

    public Accion accion = Accion.Limpiar;
    public PizarraAula pizarra;
    [Tooltip("Pizarra que borra LIMPIAR.")]
    public PizarraSuperficie superficie;
    public TextMeshPro etiqueta;

    XRSimpleInteractable inter;
    float ultimo = -10f;
    string textoBase;

    void Awake()
    {
        inter = GetComponent<XRSimpleInteractable>();
        if (etiqueta != null) textoBase = etiqueta.text;
    }
    void OnEnable() => inter.selectEntered.AddListener(OnSelect);
    void OnDisable() => inter.selectEntered.RemoveListener(OnSelect);

    void OnSelect(SelectEnterEventArgs a)
    {
        if (Time.unscaledTime - ultimo < 0.4f) return;
        ultimo = Time.unscaledTime;
        if (a.interactorObject is UnityEngine.XR.Interaction.Toolkit.Interactors.XRBaseInputInteractor h) h.SendHapticImpulse(0.3f, 0.05f);
        _ = Pulsar();
    }

    async Awaitable Pulsar()
    {
        var p = pizarra != null ? pizarra : PizarraAula.Instancia;
        Vector3 pos = transform.position;
        transform.position = pos - transform.up * 0.004f;
        try
        {
            if (p == null) return;
            if (accion == Accion.Limpiar)
            {
                p.Limpiar(superficie);
                await Awaitable.WaitForSecondsAsync(0.15f, destroyCancellationToken);
            }
            else
            {
                Texto("GUARDANDO...");
                string ruta = await p.GuardarPngAsync();
                Texto(ruta != null ? "GUARDADO" : "ERROR");
                await Awaitable.WaitForSecondsAsync(2f, destroyCancellationToken);
            }
        }
        catch (System.OperationCanceledException) { return; }
        finally
        {
            if (this != null) { transform.position = pos; Texto(textoBase); }
        }
    }

    void Texto(string t) { if (etiqueta != null && t != null) etiqueta.text = t; }
}
