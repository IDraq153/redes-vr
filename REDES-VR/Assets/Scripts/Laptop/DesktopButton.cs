// =============================================================================
// DesktopButton.cs  -  REDES-VR (Fase 6, hito 6.5)
// Boton del escritorio de las laptops. Lo crea DesktopUI.Button() por codigo.
//
// - VR: el gatillo sobre la UI (TrackedDeviceGraphicRaycaster + XRUIInputModule) dispara Button.onClick.
// - Simulador de PC: el clic del raton hace "Select" con el rayo, que no pulsa UI; por eso, como en
//   VirtualKeyboard, el boton es ademas un XRSimpleInteractable con BoxCollider.
// - En VR pueden llegar LOS DOS eventos por una sola pulsacion: antirrebote de 0,25 s.
// - Colores propios (sin ColorTint): normal / hover / seleccionado / deshabilitado. Sin Update().
// - Deshabilitado: no llama a onClick pero si a onDisabledClick (p. ej. aviso "conecta el cable").
// =============================================================================
using System;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

public class DesktopButton : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
{
    public Image Image { get; private set; }
    public TextMeshProUGUI Label { get; private set; }
    public Action onDisabledClick;
    public bool Interactable => _enabled;

    const float Debounce = 0.25f;

    Color _fill, _textColor;
    Color _selectedFill = DesktopUI.Accent, _selectedText = DesktopUI.Bg;
    Action _onClick;
    bool _enabled = true, _hover, _selected;
    float _lastPress = -10f;
    int _pressAnim;

    public void Init(Color fill, Color textColor, string text, float size, Action onClick)
    {
        var rt = (RectTransform)transform;
        _fill = fill; _textColor = textColor; _onClick = onClick;

        Image = gameObject.AddComponent<Image>();
        Image.raycastTarget = true;                       // recibe el rayo de la UI
        var btn = gameObject.AddComponent<Button>();
        btn.transition = Selectable.Transition.None;
        btn.navigation = new Navigation { mode = Navigation.Mode.None };
        btn.onClick.AddListener(Press);

        // El collider debe existir antes que el interactable (lo registra al activarse).
        var box = gameObject.AddComponent<BoxCollider>();
        box.size = new Vector3(rt.sizeDelta.x, rt.sizeDelta.y, 10f);
        box.center = new Vector3(rt.sizeDelta.x * 0.5f, -rt.sizeDelta.y * 0.5f, 0f);   // pivote arriba-izquierda
        var xr = gameObject.AddComponent<XRSimpleInteractable>();
        xr.selectEntered.AddListener(_ => Press());
        xr.hoverEntered.AddListener(_ => SetHover(true));
        xr.hoverExited.AddListener(_ => SetHover(false));

        if (text != null)
        {
            Label = DesktopUI.LabelFill("Texto", transform, text, size, textColor, TextAlignmentOptions.Center, true, 4f);
            Label.overflowMode = TextOverflowModes.Overflow;
        }
        Paint();
    }

    public void SetText(string text) { if (Label != null) Label.SetText(text); }

    public void SetEnabled(bool on) { if (_enabled == on) return; _enabled = on; Paint(); }

    /// <summary>Estado "activo" de un boton conmutador (Static / DHCP).</summary>
    public void SetSelected(bool on) { if (_selected == on) return; _selected = on; Paint(); }

    public void SetColors(Color fill, Color text) { _fill = fill; _textColor = text; Paint(); }

    public void OnPointerEnter(PointerEventData e) => SetHover(true);
    public void OnPointerExit(PointerEventData e) => SetHover(false);

    void SetHover(bool on) { if (_hover == on) return; _hover = on; Paint(); }

    void OnDisable() { _hover = false; Paint(); transform.localScale = Vector3.one; }

    void Paint()
    {
        if (Image == null) return;
        Color f, t;
        if (!_enabled) { f = DesktopUI.Off; t = DesktopUI.OffText; }
        else if (_selected) { f = _selectedFill; t = _selectedText; }
        else { f = _fill; t = _textColor; }
        if (_hover && _enabled) f = _fill == DesktopUI.Panel && !_selected ? DesktopUI.PanelHover : Color.Lerp(f, Color.white, 0.18f);
        Image.color = f;
        if (Label != null) Label.color = t;
    }

    void Press()
    {
        float now = Time.unscaledTime;
        if (now - _lastPress < Debounce) return;          // gatillo en VR = UI + interactable
        _lastPress = now;
        if (!_enabled) { onDisabledClick?.Invoke(); return; }
        PressAnimAsync();
        _onClick?.Invoke();
    }

    async void PressAnimAsync()
    {
        int id = ++_pressAnim;
        transform.localScale = Vector3.one * 0.97f;
        try { await Awaitable.WaitForSecondsAsync(0.09f, destroyCancellationToken); }
        catch (OperationCanceledException) { return; }
        if (id == _pressAnim && this != null) transform.localScale = Vector3.one;
    }
}
