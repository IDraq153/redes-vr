// =============================================================================
// MonitorPanel.cs  -  REDES-VR (sala NOC)
// Pantalla de monitoreo sobre el canvas World-Space "Monitor_UI" (1220 x 686).
// Construye su interfaz al entrar en Play: cabecera con estado y reloj, tabla de
// equipos, enlaces con tasa, gráfico de tráfico (Texture2D) y eventos %LINK.
// Sin Update: redibuja al llegar cada muestra (2 s); el reloj, 1 vez por segundo.
// Pocos objetos: una columna = un solo TextMeshProUGUI.
//
// INSPECTOR: en Monitor_UI. Client = MonitorClient de DC_Monitoreo (lo pone el builder).
// =============================================================================
using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

public class MonitorPanel : MonoBehaviour
{
    public MonitorClient client;

    const int MaxNodos = 17, MaxEnlaces = 9, MaxEventos = 6;
    const float SegundosPagina = 8f;
    MonNode[] principales = new MonNode[MaxNodos], reservas = new MonNode[MaxNodos];
    TMP_Text equiposTitulo;
    const int GW = 288, GH = 56, PasoX = 2;

    static readonly Color Fondo = new Color(0.035f, 0.055f, 0.09f, 1f);
    static readonly Color Cabecera = new Color(0.07f, 0.11f, 0.18f, 1f);
    static readonly Color Claro = new Color(0.85f, 0.93f, 0.97f);
    static readonly Color Gris = new Color(0.55f, 0.65f, 0.75f);
    const string Verde = "<color=#3DDC84>", Rojo = "<color=#FF5C5C>", Ambar = "<color=#FFB020>", Gris_ = "<color=#8CA6BF>", Fin = "</color>";

    TMP_Text estado, reloj, enlacesTitulo, grafTitulo, eventos;
    readonly TMP_Text[] nodoCols = new TMP_Text[6];
    readonly TMP_Text[] linkCols = new TMP_Text[3];
    readonly StringBuilder[] sn = new StringBuilder[6];
    readonly StringBuilder[] sl = new StringBuilder[3];
    readonly StringBuilder se = new StringBuilder(1024);
    readonly char[] hora = new char[8];
    readonly long[] historia = new long[GW / PasoX];
    Color32[] pix;
    Texture2D grafico;
    CanvasGroup datos;
    CancellationTokenSource cts;
    bool construido;

    void OnEnable()
    {
        if (!construido) Construir();
        if (client == null) client = FindAnyObjectByType<MonitorClient>();
        if (client != null)
        {
            client.Snapshot += Mostrar;
            client.SinConexion += MostrarSinConexion;
        }
        else estado.text = Rojo + "SIN MonitorClient" + Fin;
        cts = new CancellationTokenSource();
        _ = RelojAsync(cts.Token);
    }

    void OnDisable()
    {
        if (client != null)
        {
            client.Snapshot -= Mostrar;
            client.SinConexion -= MostrarSinConexion;
        }
        cts?.Cancel();
        cts?.Dispose();
        cts = null;
    }

    void OnDestroy()
    {
        if (grafico != null) Destroy(grafico);
    }

    // ------------------------------------------------------------------ construcción
    void Construir()
    {
        construido = true;
        var raiz = Hijo("NOC", transform, 0, 0, 1220, 686);
        Caja("Fondo", raiz, 0, 0, 1220, 686, Fondo);
        Caja("Barra", raiz, 0, 0, 1220, 54, Cabecera);
        Texto(raiz, "Titulo", 16, 8, 420, 40, 32, Claro).text = "<b>NOC</b>  redes-vr";
        estado = Texto(raiz, "Estado", 430, 12, 600, 34, 26, Claro);
        estado.text = Ambar + "CONECTANDO..." + Fin;
        reloj = Texto(raiz, "Reloj", 1056, 8, 160, 40, 32, Claro);

        var d = Hijo("Datos", raiz, 0, 0, 1220, 686);
        datos = d.gameObject.AddComponent<CanvasGroup>();
        datos.blocksRaycasts = false;

        equiposTitulo = Texto(d, "EquiposTitulo", 16, 60, 600, 28, 22, Gris);
        equiposTitulo.text = "EQUIPOS";
        float[] x = { 16, 126, 250, 328, 424, 534 };
        float[] w = { 108, 122, 76, 94, 108, 80 };
        string[] h = { "NODO", "ESTADO", "CPU", "MEM", "UPTIME", "IF up" };
        for (int c = 0; c < 6; c++)
        {
            Texto(d, "H" + c, x[c], 86, w[c], 24, 18, Gris).text = h[c];
            nodoCols[c] = Texto(d, "N" + c, x[c], 112, w[c], MaxNodos * 22 + 2, 19, Claro);
            sn[c] = new StringBuilder(512);
        }

        enlacesTitulo = Texto(d, "EnlacesTitulo", 630, 60, 570, 28, 22, Gris);
        enlacesTitulo.text = "ENLACES";
        float[] lx = { 630, 936, 1028 };
        float[] lw = { 302, 88, 178 };
        string[] lh = { "EXTREMOS", "ESTADO", "TRÁFICO" };
        for (int c = 0; c < 3; c++)
        {
            Texto(d, "LH" + c, lx[c], 86, lw[c], 24, 18, Gris).text = lh[c];
            linkCols[c] = Texto(d, "L" + c, lx[c], 112, lw[c], MaxEnlaces * 23 + 4, 20, Claro);
            sl[c] = new StringBuilder(512);
        }

        grafTitulo = Texto(d, "GraficoTitulo", 630, 332, 574, 28, 20, Gris);
        grafTitulo.text = "TRÁFICO TOTAL";
        grafico = new Texture2D(GW, GH, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
        pix = new Color32[GW * GH];
        var img = Hijo("Grafico", d, 630, 364, 574, 112).gameObject.AddComponent<RawImage>();
        img.texture = grafico;
        img.raycastTarget = false;
        Dibujar(1000);

        Caja("BarraEventos", d, 0, 486, 1220, 30, Cabecera);
        Texto(d, "EventosTitulo", 16, 488, 600, 28, 22, Gris).text = "ÚLTIMOS EVENTOS";
        eventos = Texto(d, "Eventos", 16, 522, 1190, MaxEventos * 25 + 8, 20, Claro);
        eventos.richText = false;
    }

    static RectTransform Hijo(string n, Transform parent, float x, float y, float w, float h)
    {
        var go = new GameObject(n, typeof(RectTransform));
        go.layer = parent.gameObject.layer;
        var rt = (RectTransform)go.transform;
        rt.SetParent(parent, false);
        rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0f, 1f);   // origen arriba a la izquierda
        rt.anchoredPosition = new Vector2(x, -y);
        rt.sizeDelta = new Vector2(w, h);
        return rt;
    }

    static void Caja(string n, Transform parent, float x, float y, float w, float h, Color c)
    {
        var img = Hijo(n, parent, x, y, w, h).gameObject.AddComponent<Image>();
        img.color = c;
        img.raycastTarget = false;
    }

    static TMP_Text Texto(Transform parent, string n, float x, float y, float w, float h, float size, Color c)
    {
        var t = Hijo(n, parent, x, y, w, h).gameObject.AddComponent<TextMeshProUGUI>();
        t.fontSize = size;
        t.color = c;
        t.alignment = TextAlignmentOptions.TopLeft;
        t.textWrappingMode = TextWrappingModes.NoWrap;
        t.overflowMode = TextOverflowModes.Truncate;
        t.raycastTarget = false;
        return t;
    }

    // ------------------------------------------------------------------ datos
    void Mostrar(MonSnapshot s)
    {
        datos.alpha = 1f;
        estado.text = Verde + "CONECTADO" + Fin;
        Equipos(Pagina(s.nodes ?? Array.Empty<MonNode>(), out int n), n);
        long total = Enlaces(s.links ?? Array.Empty<MonLink>());
        Eventos(s.events ?? Array.Empty<MonEvent>());

        Array.Copy(historia, 1, historia, 0, historia.Length - 1);
        historia[historia.Length - 1] = total;
        long max = 1000;
        foreach (var v in historia) if (v > max) max = v;
        Dibujar(max);
        grafTitulo.text = "TRÁFICO TOTAL  " + Tasa(total) + "   (escala " + Tasa(max) + ")";
    }

    void MostrarSinConexion(string motivo, float espera)
    {
        datos.alpha = 0.35f;                       // datos viejos atenuados
        estado.text = Rojo + "SIN CONEXIÓN" + Fin + "  <size=70%>reintento en " + Mathf.RoundToInt(espera) + " s</size>";
    }

    static bool Montado(string node)
    {
        var todos = EquipoMontable.Todos;
        for (int i = 0; i < todos.Count; i++)
            if (todos[i].Montado && string.Equals(todos[i].DeviceId, node, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    // Página 1: los de siempre. Página 2: reservas montadas en un rack. Rotan cada 8 s y el título lo dice.
    MonNode[] Pagina(MonNode[] nodes, out int cuantos)
    {
        int p = 0, r = 0;
        foreach (var n in nodes) if (!n.reserva) p++;
        if (principales.Length < p) principales = new MonNode[p];
        if (reservas.Length < nodes.Length) reservas = new MonNode[nodes.Length];
        p = 0;
        foreach (var n in nodes)
            if (!n.reserva) principales[p++] = n;
            else if (Montado(n.node)) reservas[r++] = n;
        bool segunda = r > 0 && (int)(Time.unscaledTime / SegundosPagina) % 2 == 1;
        equiposTitulo.text = r == 0 ? "EQUIPOS" :
            segunda ? "EQUIPOS 2/2  RESERVA montados  (los " + p + " en la pág. 1)"
                    : "EQUIPOS 1/2  (+" + r + " de reserva en la pág. 2)";
        cuantos = segunda ? r : p;
        return segunda ? reservas : principales;
    }

    void Equipos(MonNode[] nodes, int total)
    {
        foreach (var b in sn) b.Clear();
        int filas = total > MaxNodos ? MaxNodos - 1 : total;
        for (int i = 0; i < filas; i++)
        {
            var n = nodes[i];
            int up = 0, tot = n.ifaces?.Length ?? 0;
            for (int k = 0; k < tot; k++) if (n.ifaces[k].up) up++;
            sn[0].Append(n.node).Append('\n');
            sn[1].Append(n.power == "booting" ? Ambar + "ARRANCA" : n.running ? Verde + "ACTIVO" :
                         n.reserva ? Gris_ + "APAGADO" : Rojo + "PARADO").Append(Fin).Append('\n');
            if (n.cpu >= 0f) sn[2].Append(n.cpu.ToString("0.0")).Append('%'); else sn[2].Append('-');
            sn[2].Append('\n');
            if (n.mem >= 0) sn[3].Append((n.mem / 1048576f).ToString("0.0")).Append(" MB"); else sn[3].Append('-');
            sn[3].Append('\n');
            Duracion(sn[4], n.uptime);
            sn[4].Append('\n');
            sn[5].Append(up).Append('/').Append(tot).Append('\n');
        }
        if (total > filas) sn[0].Append('+').Append(total - filas).Append(" más");
        for (int c = 0; c < 6; c++) nodoCols[c].SetText(sn[c]);
    }

    long Enlaces(MonLink[] links)
    {
        foreach (var b in sl) b.Clear();
        int filas = links.Length > MaxEnlaces ? MaxEnlaces - 1 : links.Length, activos = 0;
        long total = 0;
        for (int i = 0; i < links.Length; i++)
        {
            var l = links[i];
            long bps = l.txBps + l.rxBps;
            total += bps;
            if (l.up) activos++;
            if (i >= filas) continue;
            sl[0].Append(l.a.node).Append(':').Append(l.a.port).Append("  -  ").Append(l.b.node).Append(':').Append(l.b.port).Append('\n');
            bool stp = Transitorio(l.a.stp) || Transitorio(l.b.stp);
            sl[1].Append(!l.up ? Rojo + "DOWN" : stp ? Ambar + "STP" : Verde + "UP").Append(Fin).Append('\n');
            sl[2].Append(Tasa(bps)).Append('\n');
        }
        if (links.Length > filas) sl[0].Append('+').Append(links.Length - filas).Append(" más");
        if (links.Length == 0) sl[0].Append("(sin cables)");
        for (int c = 0; c < 3; c++) linkCols[c].SetText(sl[c]);
        enlacesTitulo.text = "ENLACES  " + activos + "/" + links.Length + " activos";
        return total;
    }

    static bool Transitorio(string s) => s == "listening" || s == "learning" || s == "blocking";

    void Eventos(MonEvent[] ev)
    {
        se.Clear();
        for (int i = ev.Length - 1; i >= 0 && i >= ev.Length - MaxEventos; i--)   // el más nuevo arriba
            se.Append(ev[i].time).Append("  ").Append(ev[i].node).Append("  ").Append(ev[i].text).Append('\n');
        if (ev.Length == 0) se.Append("(sin eventos)");
        eventos.SetText(se);
    }

    static string Tasa(long bps) =>
        bps >= 1000000 ? (bps / 1000000f).ToString("0.0") + " Mb/s" :
        bps >= 1000 ? (bps / 1000f).ToString("0.0") + " kb/s" : bps + " b/s";

    static void Duracion(StringBuilder b, long s)
    {
        if (s < 0) { b.Append('-'); return; }
        if (s >= 86400) b.Append(s / 86400).Append("d ").Append(s / 3600 % 24).Append('h');
        else if (s >= 3600) b.Append(s / 3600).Append("h ").Append(s / 60 % 60).Append('m');
        else b.Append(s / 60).Append("m ").Append(s % 60).Append('s');
    }

    void Dibujar(long max)
    {
        var bg = new Color32(12, 22, 36, 255);
        var rejilla = new Color32(30, 48, 70, 255);
        var area = new Color32(24, 120, 90, 255);
        var linea = new Color32(61, 220, 132, 255);
        for (int y = 0; y < GH; y++)
        {
            var c = y % 14 == 0 ? rejilla : bg;
            for (int x = 0; x < GW; x++) pix[y * GW + x] = c;
        }
        for (int i = 0; i < historia.Length; i++)
        {
            if (historia[i] <= 0) continue;
            int alto = Mathf.Clamp((int)(historia[i] * (GH - 2) / max), 1, GH - 2);
            for (int dx = 0; dx < PasoX; dx++)
            {
                int x = i * PasoX + dx;
                for (int y = 0; y < alto; y++) pix[y * GW + x] = area;
                pix[alto * GW + x] = linea;
            }
        }
        grafico.SetPixelData(pix, 0);
        grafico.Apply(false);
    }

    // ------------------------------------------------------------------ reloj
    async Task RelojAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var t = DateTime.Now;
                Dos(0, t.Hour); hora[2] = ':'; Dos(3, t.Minute); hora[5] = ':'; Dos(6, t.Second);
                reloj.SetCharArray(hora, 0, hora.Length);
                await Task.Delay(1000 - t.Millisecond + 5, ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Debug.LogException(e); }
    }

    void Dos(int i, int v)
    {
        hora[i] = (char)('0' + v / 10);
        hora[i + 1] = (char)('0' + v % 10);
    }
}
