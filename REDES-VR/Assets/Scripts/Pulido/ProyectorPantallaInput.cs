// =============================================================================
// ProyectorPantallaInput.cs  -  REDES-VR (pulido: "Proyector con YouTube", bloque 2)
// Superficie invisible (Image alfa 0 + BoxCollider) delante de la pantalla proyectada.
// Lleva al navegador: mover, clic (abajo/arriba = tambien arrastrar) y rueda.
//
// - VR: el gatillo sobre la UI (TrackedDeviceGraphicRaycaster + XRUIInputModule) -> IPointer*/IScroll.
// - Simulador de PC: el clic hace "Select" con el rayo -> XRSimpleInteractable; mientras el rayo esta
//   encima, un bucle async (20 Hz) manda la posicion (IXRRayProvider.rayEndPoint). Rueda del raton
//   por InputAction mientras haya hover. Sin Update().
// - En VR pueden llegar los dos caminos por una sola pulsacion: antirrebote de 0,25 s.
// =============================================================================
using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

[RequireComponent(typeof(RectTransform))]
public class ProyectorPantallaInput : MonoBehaviour,
    IPointerDownHandler, IPointerUpHandler, IPointerEnterHandler, IPointerExitHandler, IPointerMoveHandler, IScrollHandler
{
    public ProyectorAula proyector;
    public float hzRayo = 20f;
    public int scrollPorMuesca = 120;

    const float Antirrebote = 0.25f;
    RectTransform _rt;
    XRSimpleInteractable _xr;
    InputAction _rueda;
    Vector2 _uv = new Vector2(0.5f, 0.5f);
    float _ultimoUiAbajo = -10f, _ultimoUiArriba = -10f, _ultimoXrAbajo = -10f;
    bool _uiHover, _xrAbajo;
    IXRHoverInteractor _hoverXr;
    int _hoverId;

    void Awake()
    {
        _rt = (RectTransform)transform;
        if (proyector == null) proyector = GetComponentInParent<ProyectorAula>();
        if (proyector == null) proyector = FindAnyObjectByType<ProyectorAula>();
        _xr = GetComponent<XRSimpleInteractable>();
        if (_xr != null)
        {
            _xr.hoverEntered.AddListener(a => { _hoverXr = a.interactorObject; _ = SeguirRayo(++_hoverId); });
            _xr.hoverExited.AddListener(a => { if (a.interactorObject == _hoverXr) { _hoverXr = null; _hoverId++; } });
            _xr.selectEntered.AddListener(a => XrClic(a.interactorObject, true));
            _xr.selectExited.AddListener(a => XrClic(a.interactorObject, false));
        }
        _rueda = new InputAction("rueda_proyector", InputActionType.PassThrough, "<Mouse>/scroll");
        _rueda.performed += c =>
        {
            if (!_uiHover && _hoverXr == null) return;
            float y = c.ReadValue<Vector2>().y;
            if (y != 0f) proyector?.EnviarScroll(_uv, (int)(Mathf.Sign(y) * scrollPorMuesca));
        };
    }

    void OnEnable() => _rueda?.Enable();
    void OnDisable() { _rueda?.Disable(); _hoverXr = null; _hoverId++; _uiHover = false; }
    void OnDestroy() => _rueda?.Dispose();

    // ------------------------------------------------------------------ UI (VR: gatillo)
    public void OnPointerEnter(PointerEventData e) => _uiHover = true;
    public void OnPointerExit(PointerEventData e) => _uiHover = false;

    public void OnPointerMove(PointerEventData e)
    {
        if (Uv(e.pointerCurrentRaycast.worldPosition, out var uv)) { _uv = uv; proyector?.EnviarMovimiento(uv); }
    }

    public void OnPointerDown(PointerEventData e)
    {
        if (e.button != PointerEventData.InputButton.Left) return;
        if (Time.unscaledTime - _ultimoXrAbajo < Antirrebote) return;
        if (Uv(e.pointerCurrentRaycast.worldPosition, out var uv)) _uv = uv;
        _ultimoUiAbajo = Time.unscaledTime;
        proyector?.EnviarClic(_uv, true);
    }

    public void OnPointerUp(PointerEventData e)
    {
        if (e.button != PointerEventData.InputButton.Left) return;
        if (Time.unscaledTime - _ultimoUiAbajo > 30f) return;   // no hubo "abajo" por la UI
        _ultimoUiArriba = Time.unscaledTime;
        proyector?.EnviarClic(_uv, false);
    }

    public void OnScroll(PointerEventData e)
    {
        float y = e.scrollDelta.y;
        if (y != 0f) proyector?.EnviarScroll(_uv, (int)(Mathf.Sign(y) * scrollPorMuesca));
    }

    // ------------------------------------------------------------------ XR Select (simulador de PC)
    void XrClic(IXRInteractor interactor, bool abajo)
    {
        if (abajo)
        {
            if (Time.unscaledTime - _ultimoUiAbajo < Antirrebote) return;   // ya lo mando la UI
            if (PuntoRayo(interactor, out var p) && Uv(p, out var uv)) _uv = uv;
            _ultimoXrAbajo = Time.unscaledTime;
            _xrAbajo = true;
            proyector?.EnviarClic(_uv, true);
        }
        else
        {
            if (!_xrAbajo) return;
            _xrAbajo = false;
            if (Time.unscaledTime - _ultimoUiArriba < Antirrebote) return;
            proyector?.EnviarClic(_uv, false);
        }
    }

    async Awaitable SeguirRayo(int id)
    {
        Vector2 ultimo = new Vector2(-1f, -1f);
        while (id == _hoverId && _hoverXr != null)
        {
            if (!_uiHover && PuntoRayo(_hoverXr, out var p) && Uv(p, out var uv) && (uv - ultimo).sqrMagnitude > 1e-7f)
            {
                _uv = uv; ultimo = uv;
                proyector?.EnviarMovimiento(uv);
            }
            try { await Awaitable.WaitForSecondsAsync(1f / Mathf.Max(1f, hzRayo), destroyCancellationToken); }
            catch (OperationCanceledException) { return; }
        }
    }

    bool PuntoRayo(IXRInteractor interactor, out Vector3 p)
    {
        if (interactor is IXRRayProvider rp) { p = rp.rayEndPoint; return true; }
        // Respaldo: rayo desde el transform del interactor contra el plano de la pantalla.
        var t = interactor?.transform;
        p = default;
        if (t == null) return false;
        var plano = new Plane(-_rt.forward, _rt.position);
        var r = new Ray(t.position, t.forward);
        if (!plano.Raycast(r, out float d)) return false;
        p = r.GetPoint(d);
        return true;
    }

    // Mundo -> uv (0..1, origen abajo-izquierda) sobre el rect de la superficie.
    bool Uv(Vector3 mundo, out Vector2 uv)
    {
        uv = default;
        if (_rt == null || mundo == Vector3.zero) return false;
        Vector3 l = _rt.InverseTransformPoint(mundo);
        Rect r = _rt.rect;
        uv = new Vector2((l.x - r.xMin) / r.width, (l.y - r.yMin) / r.height);
        return uv.x >= 0f && uv.x <= 1f && uv.y >= 0f && uv.y <= 1f;
    }
}
