using System;
using System.Text;

/// <summary>
/// Emulador minimo de terminal VT100/ANSI para el panel de consola de REDES-VR (Fase 3).
/// Mantiene una rejilla fija (Cols x Rows) con el color de cada celda, un cursor y una
/// maquina de estados que interpreta lo que mandan vtysh (readline) y el sh de BusyBox:
///   - Texto, \r, \n, \b, \t (con salto de linea automatico y scroll al llegar abajo).
///   - CSI: A B C D E F G d H f (mover cursor), J K (borrar), P @ X (borrar/insertar
///     caracteres), s u (guardar/restaurar cursor), m (colores 30-37, 90-97, negrita).
///   - Se ignoran sin romper: modos privados (ESC[?...), OSC (titulos), juegos de caracteres.
/// No usa red ni Unity: solo texto. Render() devuelve texto con etiquetas TextMeshPro.
/// </summary>
public class TerminalScreen
{
    public readonly int Cols;
    public readonly int Rows;

    // Paleta: 0 = color por defecto; 1..8 = ANSI 30..37; 9..16 = brillantes (90..97 o negrita).
    static readonly string[] Palette =
    {
        "D4D4D4",
        "7A7A7A", "F14C4C", "23D18B", "F5F543", "3B8EEA", "D670D6", "29B8DB", "E5E5E5",
        "A0A0A0", "FF6B6B", "4DF0A8", "FFFF7A", "6CB0FF", "F08FF0", "5CD6F0", "FFFFFF",
    };

    enum State { Normal, Esc, Csi, Osc, OscEsc, Charset }

    readonly char[] _ch;
    readonly byte[] _fg;
    readonly StringBuilder _csi = new StringBuilder(32);
    State _state = State.Normal;
    int _cx, _cy, _savedX, _savedY;
    int _fg8;
    bool _fgBright, _bold;
    byte _curFg;
    bool _dirty = true;

    // Historial (scrollback): filas que salieron por arriba al hacer scroll. Anillo de 1000 filas.
    const int MaxHistory = 1000;
    readonly char[][] _hCh = new char[MaxHistory][];
    readonly byte[][] _hFg = new byte[MaxHistory][];
    int _hHead, _hCount;      // _hHead = fila mas antigua; _hCount = filas guardadas
    int _offset;              // lineas retrocedidas (0 = pantalla en vivo)

    /// <summary>Filas de historial disponibles.</summary>
    public int HistoryCount => _hCount;
    /// <summary>Lineas que se ha retrocedido (0 = en vivo).</summary>
    public int ScrollOffset => _offset;
    public bool IsScrolled => _offset > 0;

    /// <summary>Retrocede (lines &gt; 0) o avanza (lines &lt; 0) por el historial.</summary>
    public void Scroll(int lines)
    {
        int o = Math.Max(0, Math.Min(_hCount, _offset + lines));
        if (o != _offset) { _offset = o; _dirty = true; }
    }

    /// <summary>Vuelve a la pantalla en vivo (se usa al escribir).</summary>
    public void ScrollToLive()
    {
        if (_offset != 0) { _offset = 0; _dirty = true; }
    }

    public bool Dirty => _dirty;
    public void Touch() => _dirty = true;
    public void ClearDirty() => _dirty = false;

    public TerminalScreen(int cols, int rows)
    {
        Cols = Math.Max(10, cols);
        Rows = Math.Max(3, rows);
        _ch = new char[Cols * Rows];
        _fg = new byte[Cols * Rows];
        Reset();
    }

    /// <summary>Borra la pantalla y deja todo como recien abierto.</summary>
    public void Reset()
    {
        Fill(0, _ch.Length);
        _hHead = _hCount = _offset = 0;
        _cx = _cy = _savedX = _savedY = 0;
        ResetAttrs();
        _state = State.Normal;
        _csi.Clear();
        _dirty = true;
    }

    /// <summary>Procesa texto recibido del equipo (puede venir cortado en cualquier punto).</summary>
    public void Write(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        foreach (char c in text) Feed(c);
    }

    // ------------------------------------------------------------ interprete

    void Feed(char c)
    {
        switch (_state)
        {
            case State.Normal:
                Normal(c);
                break;

            case State.Esc:
                switch (c)
                {
                    case '[': _csi.Clear(); _state = State.Csi; break;
                    case ']': _state = State.Osc; break;
                    case '(': case ')': case '*': case '+': _state = State.Charset; break;
                    case '7': _savedX = _cx; _savedY = _cy; _state = State.Normal; break;
                    case '8': _cx = _savedX; _cy = _savedY; _state = State.Normal; _dirty = true; break;
                    case '\u001b': break;                       // ESC ESC: seguimos esperando
                    default: _state = State.Normal; break;      // ESC = , ESC > , ...: se ignoran
                }
                break;

            case State.Csi:
                if (c >= '@' && c <= '~') { _state = State.Normal; ExecCsi(c); }
                else if (c == '\u001b') { _state = State.Esc; }
                else if (c >= ' ' && c <= '?') { if (_csi.Length < 64) _csi.Append(c); }
                break;

            case State.Osc:
                if (c == '\a') _state = State.Normal;
                else if (c == '\u001b') _state = State.OscEsc;
                break;

            case State.OscEsc:
                _state = State.Normal;                           // ESC \ cierra el OSC
                break;

            case State.Charset:
                _state = State.Normal;                           // ESC ( B : consume 1 caracter
                break;
        }
    }

    void Normal(char c)
    {
        switch (c)
        {
            case '\u001b': _state = State.Esc; break;
            case '\r': _cx = 0; break;
            case '\n': case '\u000b': case '\u000c': LineFeed(); break;
            case '\b':
                if (_cx >= Cols) _cx = Cols - 1;
                if (_cx > 0) _cx--;
                break;
            case '\t':
                if (_cx >= Cols) _cx = Cols - 1;
                _cx = Math.Min(Cols - 1, (_cx / 8 + 1) * 8);
                break;
            default:
                if (c >= ' ' && c != '\u007f') Put(c);          // el resto de controles se ignora
                break;
        }
        _dirty = true;
    }

    void Put(char c)
    {
        if (_cx >= Cols) { _cx = 0; LineFeed(); }               // salto de linea automatico (diferido)
        int i = _cy * Cols + _cx;
        _ch[i] = c;
        _fg[i] = _curFg;
        _cx++;
    }

    void LineFeed()
    {
        if (_cy < Rows - 1) { _cy++; return; }
        // Scroll: la fila de arriba pasa al historial, sube todo una fila y se limpia la ultima.
        PushHistory();
        Array.Copy(_ch, Cols, _ch, 0, (Rows - 1) * Cols);
        Array.Copy(_fg, Cols, _fg, 0, (Rows - 1) * Cols);
        Fill((Rows - 1) * Cols, Rows * Cols);
    }

    void PushHistory()
    {
        int idx;
        if (_hCount == MaxHistory) { idx = _hHead; _hHead = (_hHead + 1) % MaxHistory; }
        else { idx = (_hHead + _hCount) % MaxHistory; _hCount++; }
        if (_hCh[idx] == null) { _hCh[idx] = new char[Cols]; _hFg[idx] = new byte[Cols]; }
        Array.Copy(_ch, 0, _hCh[idx], 0, Cols);
        Array.Copy(_fg, 0, _hFg[idx], 0, Cols);
        if (_offset > 0) _offset = Math.Min(_offset + 1, _hCount);   // la vista no se mueve al llegar texto nuevo
    }

    void ExecCsi(char final)
    {
        string raw = _csi.ToString();
        if (raw.Length > 0 && "?<=>".IndexOf(raw[0]) >= 0) return;   // modos privados: se ignoran

        var args = new int[16];
        int n = 0, cur = 0;
        foreach (char ch in raw)
        {
            if (ch >= '0' && ch <= '9') cur = Math.Min(cur * 10 + (ch - '0'), 9999);
            else if (ch == ';' || ch == ':') { if (n < args.Length) args[n++] = cur; cur = 0; }
            else return;                                              // byte intermedio: se ignora
        }
        if (raw.Length > 0 && n < args.Length) args[n++] = cur;

        // P = parametro con valor por defecto (0 o ausente -> def); R = valor tal cual.
        int P(int i, int def) => i < n && args[i] > 0 ? args[i] : def;
        int R(int i) => i < n ? args[i] : 0;

        if (final == 'm') { Sgr(args, n); return; }

        if (_cx >= Cols) _cx = Cols - 1;                              // cualquier orden cancela el salto pendiente
        int row = _cy * Cols;

        switch (final)
        {
            case 'A': _cy = Math.Max(0, _cy - P(0, 1)); break;
            case 'B': _cy = Math.Min(Rows - 1, _cy + P(0, 1)); break;
            case 'C': _cx = Math.Min(Cols - 1, _cx + P(0, 1)); break;
            case 'D': _cx = Math.Max(0, _cx - P(0, 1)); break;
            case 'E': _cy = Math.Min(Rows - 1, _cy + P(0, 1)); _cx = 0; break;
            case 'F': _cy = Math.Max(0, _cy - P(0, 1)); _cx = 0; break;
            case 'G': case '`': _cx = Clamp(P(0, 1) - 1, 0, Cols - 1); break;
            case 'd': _cy = Clamp(P(0, 1) - 1, 0, Rows - 1); break;
            case 'H': case 'f':
                _cy = Clamp(P(0, 1) - 1, 0, Rows - 1);
                _cx = Clamp(P(1, 1) - 1, 0, Cols - 1);
                break;
            case 'J':
                switch (R(0))
                {
                    case 0: Fill(row + _cx, Rows * Cols); break;
                    case 1: Fill(0, row + _cx + 1); break;
                    default: Fill(0, Rows * Cols); break;
                }
                break;
            case 'K':
                switch (R(0))
                {
                    case 0: Fill(row + _cx, row + Cols); break;
                    case 1: Fill(row, row + _cx + 1); break;
                    default: Fill(row, row + Cols); break;
                }
                break;
            case 'P':   // borrar n caracteres y arrastrar el resto hacia la izquierda
            {
                int k = Math.Min(P(0, 1), Cols - _cx);
                for (int i = _cx; i < Cols - k; i++) { _ch[row + i] = _ch[row + i + k]; _fg[row + i] = _fg[row + i + k]; }
                Fill(row + Cols - k, row + Cols);
                break;
            }
            case '@':   // insertar n espacios y empujar el resto hacia la derecha
            {
                int k = Math.Min(P(0, 1), Cols - _cx);
                for (int i = Cols - 1; i >= _cx + k; i--) { _ch[row + i] = _ch[row + i - k]; _fg[row + i] = _fg[row + i - k]; }
                Fill(row + _cx, row + _cx + k);
                break;
            }
            case 'X':   // borrar n caracteres sin mover el resto
            {
                int k = Math.Min(P(0, 1), Cols - _cx);
                Fill(row + _cx, row + _cx + k);
                break;
            }
            case 's': _savedX = _cx; _savedY = _cy; break;
            case 'u': _cx = _savedX; _cy = _savedY; break;
        }
        _dirty = true;
    }

    void Sgr(int[] a, int n)
    {
        if (n == 0) { ResetAttrs(); return; }
        for (int i = 0; i < n; i++)
        {
            int v = a[i];
            if (v == 0) { _fg8 = 0; _fgBright = false; _bold = false; }
            else if (v == 1) _bold = true;
            else if (v == 22) _bold = false;
            else if (v >= 30 && v <= 37) { _fg8 = v - 29; _fgBright = false; }
            else if (v == 39) { _fg8 = 0; _fgBright = false; }
            else if (v >= 90 && v <= 97) { _fg8 = v - 89; _fgBright = true; }
            else if (v == 38 || v == 48)
            {
                // Colores de 256 / RGB: se saltan sus parametros (no se dibujan).
                if (i + 1 < n) i += (a[i + 1] == 5) ? 2 : (a[i + 1] == 2 ? 4 : 1);
            }
            // fondos (40-47, 49, 100-107), subrayado, inversa...: se ignoran
        }
        UpdateCurFg();
    }

    void ResetAttrs()
    {
        _fg8 = 0; _fgBright = false; _bold = false;
        UpdateCurFg();
    }

    void UpdateCurFg() => _curFg = (byte)(_fg8 == 0 ? 0 : _fg8 + ((_bold || _fgBright) ? 8 : 0));

    void Fill(int from, int to)
    {
        for (int i = from; i < to; i++) { _ch[i] = ' '; _fg[i] = 0; }
        _dirty = true;
    }

    static int Clamp(int v, int lo, int hi) => v < lo ? lo : (v > hi ? hi : v);

    // ------------------------------------------------------------ dibujo

    /// <summary>
    /// Agrega a 'sb' el contenido de la pantalla como texto TextMeshPro (etiquetas de color).
    /// Los espacios finales de cada fila se recortan. Con showCursor dibuja un bloque en el cursor.
    /// </summary>
    public void Render(StringBuilder sb, bool showCursor)
    {
        int cursorX = Math.Min(_cx, Cols - 1);
        int start = _hCount - _offset;                    // fila virtual (historial + pantalla) que va arriba
        for (int y = 0; y < Rows; y++)
        {
            int v = start + y;
            char[] ch; byte[] fgs; int b;
            if (v < _hCount) { int h = (_hHead + v) % MaxHistory; ch = _hCh[h]; fgs = _hFg[h]; b = 0; }
            else { ch = _ch; fgs = _fg; b = (v - _hCount) * Cols; }

            int last = Cols - 1;
            while (last >= 0 && ch[b + last] == ' ') last--;
            bool cursorHere = showCursor && _offset == 0 && y == _cy;
            if (cursorHere && cursorX > last) last = cursorX;

            int x = 0;
            while (x <= last)
            {
                if (cursorHere && x == cursorX)
                {
                    sb.Append("<mark=#C8C8C8CC><color=#101010>");
                    AppendChar(sb, ch[b + x]);
                    sb.Append("</color></mark>");
                    x++;
                    continue;
                }
                byte fg = fgs[b + x];
                int end = x;
                while (end <= last && fgs[b + end] == fg && !(cursorHere && end == cursorX)) end++;
                if (fg != 0) sb.Append("<color=#").Append(Palette[fg]).Append('>');
                for (int i = x; i < end; i++) AppendChar(sb, ch[b + i]);
                if (fg != 0) sb.Append("</color>");
                x = end;
            }
            if (y < Rows - 1) sb.Append('\n');
        }
    }

    // '<' se escapa para que TextMeshPro no lo tome por una etiqueta (vtysh imprime cosas como <cr>).
    static void AppendChar(StringBuilder sb, char c)
    {
        if (c == '<') sb.Append("<noparse><</noparse>");
        else sb.Append(c);
    }
}
