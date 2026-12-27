using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

/// <summary>
/// Estacion de terminal (Fase 3, hito 3.5b-1): apuntas a la pantalla con el rayo y haces clic (gatillo /
/// clic del simulador) -> el XR Origin se coloca solo delante de la pantalla, mirandola, y se captura el
/// teclado. F2 (o la tecla del panel) suelta el teclado y te devuelve donde estabas. Pulsar F2 desde
/// cualquier punto de la sala tambien te lleva a la pantalla.
///
/// Inspector: va en la raiz del objeto Terminal_Consola. 'panel' = el TerminalPanel hijo.
/// Se mueve solo en horizontal (la altura y el CharacterController del rig no se tocan). Sin red ni Update().
/// </summary>
public class TerminalFocusStation : MonoBehaviour
{
    [Tooltip("TerminalPanel de esta pantalla")]
    public TerminalPanel panel;
    [Tooltip("Distancia (m) entre tus ojos y la pantalla al enfocar")]
    public float eyeDistance = 0.55f;
    [Tooltip("Al soltar el teclado, volver a la posicion en que estabas")]
    public bool returnOnRelease = true;

    XROrigin _origin;
    Vector3 _savedPos;
    Quaternion _savedRot;
    bool _hasSaved;

    void Awake()
    {
        if (panel == null) panel = GetComponentInChildren<TerminalPanel>(true);
        if (panel == null) { Debug.LogError("[Terminal] TerminalFocusStation: falta el TerminalPanel."); return; }

        panel.focusOnStart = false;           // ahora se enfoca apuntando, no al arrancar
        panel.focusKeyOverride = Toggle;      // F2 pasa por aqui

        // Hace que el collider de la terminal sea "seleccionable" con el rayo del control.
        var col = FindCollider();
        if (col == null) { Debug.LogError("[Terminal] No hay Collider en el modelo de la terminal."); return; }
        var inter = col.GetComponent<XRSimpleInteractable>();
        if (inter == null) inter = col.gameObject.AddComponent<XRSimpleInteractable>();
        inter.selectEntered.AddListener(_ => Enter());
    }

    Collider FindCollider()
    {
        Collider best = null;
        foreach (var c in GetComponentsInChildren<Collider>(true))
        {
            if (panel != null && c.transform.IsChildOf(panel.transform)) continue;
            if (best == null || c.name.Contains("Colision")) best = c;
        }
        return best;
    }

    public void Toggle()
    {
        if (panel.IsFocused) Release(); else Enter();
    }

    public void Enter()
    {
        if (panel == null || panel.IsFocused) return;
        if (_origin == null) _origin = FindAnyObjectByType<XROrigin>();
        if (_origin != null && _origin.Camera != null) Approach();
        panel.SetFocus(true);
    }

    public void Release()
    {
        if (panel == null || !panel.IsFocused) return;
        panel.SetFocus(false);
        if (returnOnRelease && _hasSaved && _origin != null) Place(_savedPos, _savedRot);
        _hasSaved = false;
    }

    void Approach()
    {
        var t = _origin.transform;
        if (!_hasSaved) { _savedPos = t.position; _savedRot = t.rotation; _hasSaved = true; }

        // El panel mira hacia el jugador con su -forward (ver TerminalStationBuilder): normal = -panel.forward.
        Vector3 n = -panel.transform.forward; n.y = 0f;
        if (n.sqrMagnitude < 1e-4f) n = Vector3.back;
        n.Normalize();

        Transform cam = _origin.Camera.transform;
        Vector3 target = panel.transform.position + n * eyeDistance;   // donde deben quedar los ojos (en XZ)

        var cc = _origin.GetComponentInChildren<CharacterController>();
        if (cc != null) cc.enabled = false;                              // si no, el CharacterController se resiste
        _origin.MatchOriginUpCameraForward(Vector3.up, -n);              // gira el rig para mirar la pantalla
        Vector3 d = target - cam.position; d.y = 0f;
        t.position += d;                                                 // y lo desplaza en horizontal
        if (cc != null) { cc.enabled = true; ColisionConectores.JugadorReactivado(); }
    }

    void Place(Vector3 pos, Quaternion rot)
    {
        var t = _origin.transform;
        var cc = _origin.GetComponentInChildren<CharacterController>();
        if (cc != null) cc.enabled = false;
        t.SetPositionAndRotation(pos, rot);
        if (cc != null) { cc.enabled = true; ColisionConectores.JugadorReactivado(); }
    }
}
