// =============================================================================
// IpConfigWindow.cs  -  REDES-VR (Fase 6, hito 6.5)
// Ventana "IP Configuration" del escritorio de la laptop (como la de Packet Tracer):
//   Static / DHCP, IP Address, Subnet Mask, Default Gateway, DNS Server, Aplicar, mensajes de
//   validacion con los textos de PT, MAC de la tarjeta e indicador de cable.
//
// - La crea LaptopDesktop por codigo (IpConfigWindow.Build). Sin Update(): todo por eventos y async.
// - Backend: LabBridge.Backend (ILabBackend) -> GET/POST /pcs/{n}/ipconfig (bridge_api.py -> pc_cmd).
//   Timeouts: lectura/estatica 'requestTimeout', DHCP 'dhcpTimeout'. Se cancela al liberar la laptop.
// - Teclado: el campo con foco recibe las teclas que LaptopDesktop le pasa (TerminalPanel.keyRedirect):
//   cifras, '.', '/' (mascara), Backspace, Tab = campo siguiente, Enter = Aplicar. Tambien hay un
//   teclado numerico grande en la ventana (para VR sin usar el teclado virtual).
// - Al pasar del campo IP al siguiente con la mascara vacia se rellena la mascara por clase (como PT).
// =============================================================================
using System;
using System.Threading;
using System.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

public class IpConfigWindow : MonoBehaviour
{
    static readonly string[] FieldNames = { "IP Address", "Subnet Mask", "Default Gateway", "DNS Server" };
    const int MaxLen = 15;

    class Field
    {
        public Image frame;
        public DesktopButton button;
        public TextMeshProUGUI text;
        public string value = "";
    }

    LaptopDesktop _owner;
    readonly Field[] _f = new Field[4];
    DesktopButton _static, _dhcp, _apply;
    TextMeshProUGUI _msg, _mac, _cable;
    int _sel = -1, _errField = -1;
    bool _dhcpMode, _busy, _loaded;

    // ------------------------------------------------------------------ construccion
    public static IpConfigWindow Build(Transform parent, LaptopDesktop owner)
    {
        var root = DesktopUI.Fill("Ventana_IPConfig", parent);
        var bg = root.gameObject.AddComponent<Image>();
        bg.color = DesktopUI.Bg;
        bg.raycastTarget = false;
        var w = root.gameObject.AddComponent<IpConfigWindow>();
        w._owner = owner;
        w.BuildUI(root);
        root.gameObject.SetActive(false);
        return w;
    }

    void BuildUI(Transform root)
    {
        // Barra de titulo (64 px)
        var bar = DesktopUI.Box("BarraTitulo", root, 0f, 0f, DesktopUI.W, 64f, DesktopUI.Bar);
        DesktopUI.Button("BtnVolver", bar.transform, 10f, 8f, 190f, 48f, "<noparse><</noparse> Escritorio", 22f,
                         DesktopUI.Panel, DesktopUI.Text, () => _owner.ShowView(LaptopDesktop.View.Desktop));
        DesktopUI.Label("Titulo", bar.transform, 220f, 0f, 400f, 64f, "IP Configuration", 26f, DesktopUI.Text,
                        TextAlignmentOptions.MidlineLeft, true);
        _cable = DesktopUI.Label("Cable", bar.transform, 630f, 0f, 355f, 64f, "", 22f, DesktopUI.Muted,
                                 TextAlignmentOptions.MidlineRight);

        // Modo
        DesktopUI.Label("LblModo", root, 20f, 80f, 130f, 56f, "Modo", 22f, DesktopUI.Muted);
        _static = DesktopUI.Button("BtnStatic", root, 150f, 80f, 200f, 56f, "Static", 24f, DesktopUI.Panel, DesktopUI.Text,
                                   () => SetMode(false, true));
        _dhcp = DesktopUI.Button("BtnDhcp", root, 362f, 80f, 200f, 56f, "DHCP", 24f, DesktopUI.Panel, DesktopUI.Text,
                                 () => SetMode(true, true));

        // Campos
        for (int i = 0; i < 4; i++)
        {
            float y = 152f + i * 64f;
            DesktopUI.Label("Lbl_" + i, root, 20f, y, 210f, 56f, FieldNames[i], 22f, DesktopUI.Muted);
            var f = new Field();
            f.frame = DesktopUI.Box("Campo_" + i, root, 240f, y, 360f, 56f, DesktopUI.Line);
            int idx = i;
            f.button = DesktopUI.Button("Entrada", f.frame.transform, 2f, 2f, 356f, 52f, null, 0f,
                                        DesktopUI.FieldBg, DesktopUI.Text, () => Select(idx));
            f.text = DesktopUI.LabelFill("Valor", f.button.transform, "", 26f, DesktopUI.Text,
                                         TextAlignmentOptions.MidlineLeft, false, 0f);
            f.text.margin = new Vector4(14f, 0f, 10f, 0f);
            _f[i] = f;
        }

        // Aplicar + mensaje
        _apply = DesktopUI.Button("BtnAplicar", root, 20f, 416f, 240f, 64f, "Aplicar", 26f, DesktopUI.Accent, DesktopUI.Bg,
                                  () => _ = ApplyAsync());
        _msg = DesktopUI.Label("Mensaje", root, 20f, 490f, 600f, 70f, "", 22f, DesktopUI.Muted, TextAlignmentOptions.TopLeft);
        _msg.textWrappingMode = TextWrappingModes.Normal;

        // Columna derecha: tarjeta de red + teclado numerico
        var card = DesktopUI.Framed("TarjetaNic", root, 640f, 80f, 340f, 104f, DesktopUI.Panel, DesktopUI.Line, 2f, out _);
        DesktopUI.Label("Nic", card.transform, 14f, 6f, 310f, 40f, "FastEthernet0", 22f, DesktopUI.Text,
                        TextAlignmentOptions.MidlineLeft, true);
        _mac = DesktopUI.Label("Mac", card.transform, 14f, 50f, 310f, 40f, "MAC: -", 22f, DesktopUI.Muted);

        string[] keys = { "1", "2", "3", "4", "5", "6", "7", "8", "9", ".", "0", "<-" };
        for (int k = 0; k < keys.Length; k++)
        {
            string key = keys[k];
            float x = 640f + (k % 3) * 118f, y = 200f + (k / 3) * 70f;
            DesktopUI.Button("Tecla_" + key, root, x, y, 104f, 58f, key, 28f, DesktopUI.Panel, DesktopUI.Text,
                             () => HandleKeys(key == "<-" ? "\u007f" : key));
        }
        DesktopUI.Button("BtnSiguiente", root, 640f, 480f, 340f, 58f, "Campo siguiente (Tab)", 22f,
                         DesktopUI.Panel, DesktopUI.Text, () => HandleKeys("\t"));
        Repaint();
    }

    // ------------------------------------------------------------------ API para LaptopDesktop
    /// <summary>Se llama al mostrar la ventana: lee la configuracion real de la PC.</summary>
    public void Open()
    {
        _errField = -1;
        if (!_busy) _ = LoadAsync();
    }

    public void SetCable(bool connected)
    {
        if (_cable == null) return;
        _cable.SetText(connected ? "Cable: conectado" : "Cable: sin cable de red");
        _cable.color = connected ? DesktopUI.Ok : DesktopUI.Err;
    }

    /// <summary>Teclas del teclado del PC / teclado virtual / teclado numerico.</summary>
    public void HandleKeys(string keys)
    {
        if (string.IsNullOrEmpty(keys) || keys[0] == '\u001b') return;      // flechas, Esc: nada
        if (keys == "\r") { _ = ApplyAsync(); return; }
        if (keys == "\t") { Select(_sel < 0 ? 0 : (_sel + 1) % 4); return; }
        if (!Editable) return;
        if (_sel < 0) Select(0);
        var f = _f[_sel];
        foreach (char c in keys)
        {
            if (c == '\u007f' || c == '\b') { if (f.value.Length > 0) f.value = f.value.Substring(0, f.value.Length - 1); }
            else if ((c >= '0' && c <= '9') || c == '.' || (c == '/' && _sel == IpValidator.FieldMask))
            {
                if (f.value.Length < MaxLen) f.value += c;
            }
        }
        if (_errField == _sel) _errField = -1;
        Repaint();
    }

    // ------------------------------------------------------------------ interaccion
    bool Editable => !_dhcpMode && !_busy && _loaded;

    void Select(int i)
    {
        if (i < 0 || i > 3) return;
        // Como PT: al salir del campo IP con la mascara vacia, se pone la mascara por clase.
        if (_sel == IpValidator.FieldIp && i != _sel && _f[1].value.Length == 0)
        {
            string m = IpValidator.DefaultMask(_f[0].value);
            if (m != null) _f[1].value = m;
        }
        _sel = i;
        Repaint();
    }

    void SetMode(bool dhcp, bool fromUser)
    {
        if (_busy) return;
        _dhcpMode = dhcp;
        _errField = -1;
        if (fromUser)
        {
            if (dhcp) { _ = DhcpAsync(); return; }                  // PT pide la IP al pulsar DHCP
            SetMessage("Modo Static: escribe los datos y pulsa Aplicar.", DesktopUI.Muted);
            if (_sel < 0) _sel = 0;
        }
        Repaint();
    }

    void Repaint()
    {
        if (_static == null) return;
        _static.SetSelected(!_dhcpMode);
        _dhcp.SetSelected(_dhcpMode);
        _static.SetEnabled(!_busy && _loaded);
        _dhcp.SetEnabled(!_busy && _loaded);
        _apply.SetEnabled(!_busy && _loaded);
        _apply.SetText(_busy ? "Aplicando..." : "Aplicar");
        for (int i = 0; i < 4; i++)
        {
            var f = _f[i];
            bool sel = i == _sel && Editable;
            f.frame.color = i == _errField ? DesktopUI.Err : sel ? DesktopUI.Accent : DesktopUI.Line;
            f.button.SetEnabled(Editable);
            string caret = sel ? "<color=" + DesktopUI.HexOf(DesktopUI.Accent) + ">|</color>" : "";
            f.text.SetText(f.value + caret);
            f.text.color = Editable ? DesktopUI.Text : DesktopUI.OffText;
        }
    }

    void SetMessage(string text, Color color)
    {
        _msg.SetText(text ?? "");
        _msg.color = color;
    }

    void Fill(PcIpConfig c)
    {
        if (c == null) return;
        _dhcpMode = c.Dhcp;
        _f[0].value = c.Ip ?? "";
        _f[1].value = c.Mask ?? "";
        _f[2].value = c.Gateway ?? "";
        _f[3].value = c.Dns ?? "";
        _mac.SetText("MAC: " + (c.Mac != null ? c.Mac.ToUpperInvariant().Replace(':', '-') : "-"));
        SetCable(c.Connected);
        _owner.UpdateNet(c);
    }

    // ------------------------------------------------------------------ backend (async)
    CancellationTokenSource Timeout(float seconds)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_owner.Token);
        cts.CancelAfter(TimeSpan.FromSeconds(seconds));
        return cts;
    }

    string ErrorText(Exception e)
    {
        if (e is LabBackendException le)
        {
            if (le.StatusCode == 0)
                return le.Message.Contains("timeout") ? "El laboratorio no respondio a tiempo."
                                                      : "Sin conexion con el laboratorio (bridge_api).";
            if (!string.IsNullOrEmpty(le.Detail)) return le.Detail;
            return le.Message;
        }
        if (e is OperationCanceledException) return "El laboratorio no respondio a tiempo.";
        return "Error: " + e.Message;
    }

    static int FieldOf(string ptMessage)
    {
        if (ptMessage == null) return -1;
        if (ptMessage.Contains("Gateway")) return IpValidator.FieldGateway;
        if (ptMessage.Contains("DNS")) return IpValidator.FieldDns;
        if (ptMessage.Contains("Mask")) return IpValidator.FieldMask;
        if (ptMessage.Contains("IP")) return IpValidator.FieldIp;
        return -1;
    }

    bool Gone => this == null || _owner == null || _owner.Token.IsCancellationRequested;

    async Task LoadAsync()
    {
        var api = _owner.Backend;
        if (api == null) { SetMessage("No hay LabBridge en la escena.", DesktopUI.Err); return; }
        _busy = true; _loaded = false;
        SetMessage("Leyendo configuracion...", DesktopUI.Warn);
        Repaint();
        try
        {
            using (var cts = Timeout(_owner.requestTimeout))
            {
                var c = await api.GetPcIpConfigAsync(_owner.Station.PcNumber, cts.Token);
                if (Gone) return;
                Fill(c);
                _loaded = true;
                SetMessage(c.Dhcp ? "Modo DHCP." : "", DesktopUI.Muted);
            }
        }
        catch (Exception e)
        {
            if (Gone) return;
            SetMessage(ErrorText(e), DesktopUI.Err);
        }
        finally
        {
            if (!Gone) { _busy = false; if (_sel < 0) _sel = 0; Repaint(); }
        }
    }

    async Task ApplyAsync()
    {
        if (_busy) return;
        if (!_loaded) { _ = LoadAsync(); return; }                // reintento tras un fallo de lectura
        if (_dhcpMode) { await DhcpAsync(); return; }

        var v = IpValidator.ValidateStatic(_f[0].value, _f[1].value, _f[2].value, _f[3].value);
        if (!v.Ok)
        {
            _errField = v.Field; _sel = v.Field;
            SetMessage(v.Message, DesktopUI.Err);
            Repaint();
            return;
        }
        var api = _owner.Backend;
        if (api == null) { SetMessage("No hay LabBridge en la escena.", DesktopUI.Err); return; }
        _busy = true; _errField = -1;
        SetMessage("Aplicando...", DesktopUI.Warn);
        Repaint();
        try
        {
            using (var cts = Timeout(_owner.requestTimeout))
            {
                var r = await api.SetPcStaticAsync(_owner.Station.PcNumber, _f[0].value, _f[1].value,
                                                   _f[2].value, _f[3].value, cts.Token);
                if (Gone) return;
                Fill(r.Config);
                SetMessage(r.Message ?? "Configuration applied.", r.Ok ? DesktopUI.Ok : DesktopUI.Warn);
            }
        }
        catch (Exception e)
        {
            if (Gone) return;
            string t = ErrorText(e);
            if (e is LabBackendException le && le.StatusCode == 400) _errField = FieldOf(t);
            SetMessage(t, DesktopUI.Err);
        }
        finally
        {
            if (!Gone) { _busy = false; Repaint(); }
        }
    }

    async Task DhcpAsync()
    {
        var api = _owner.Backend;
        if (api == null) { SetMessage("No hay LabBridge en la escena.", DesktopUI.Err); return; }
        _busy = true; _dhcpMode = true; _errField = -1;
        SetMessage("Requesting IP Address...", DesktopUI.Warn);
        Repaint();
        try
        {
            using (var cts = Timeout(_owner.dhcpTimeout))
            {
                var r = await api.SetPcDhcpAsync(_owner.Station.PcNumber, cts.Token);
                if (Gone) return;
                Fill(r.Config);
                SetMessage(r.Message, r.Ok ? DesktopUI.Ok : DesktopUI.Warn);
            }
        }
        catch (Exception e)
        {
            if (Gone) return;
            SetMessage(ErrorText(e), DesktopUI.Err);
        }
        finally
        {
            if (!Gone) { _busy = false; Repaint(); }
        }
    }
}
