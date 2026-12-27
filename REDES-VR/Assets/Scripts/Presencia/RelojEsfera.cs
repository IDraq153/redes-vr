// =============================================================================
// RelojEsfera.cs  -  REDES-VR
// Textura 64x64 con la hora del sistema en cifras de 7 segmentos. Solo se redibuja al cambiar el minuto.
// =============================================================================
using System;
using UnityEngine;

public class RelojEsfera
{
    public readonly Material material;
    readonly Texture2D textura;
    readonly Color32[] pixeles = new Color32[64 * 64];
    int minuto = -1;
    static readonly int[] Segmentos = { 0x3F, 0x06, 0x5B, 0x4F, 0x66, 0x6D, 0x7D, 0x07, 0x7F, 0x6F };   // a=1 .. g=64

    public RelojEsfera()
    {
        textura = new Texture2D(64, 64, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
        material = new Material(ManoMalla.Buscar("Universal Render Pipeline/Unlit")) { name = "Reloj_Esfera" };
        material.mainTexture = textura;
        if (material.HasProperty("_BaseMap")) material.SetTexture("_BaseMap", textura);
        Actualizar();
    }

    public void Actualizar()
    {
        var ahora = DateTime.Now;
        if (ahora.Minute == minuto) return;
        minuto = ahora.Minute;
        int h = PresenciaAjustes.Hora24 ? ahora.Hour : (ahora.Hour + 11) % 12 + 1;
        var fondo = PresenciaAjustes.RelojFondo;
        for (int i = 0; i < pixeles.Length; i++) pixeles[i] = fondo;
        Cifra(h / 10, 4); Cifra(h % 10, 17);
        Barra(31, 25, 2, 3); Barra(31, 36, 2, 3);
        Cifra(minuto / 10, 36); Cifra(minuto % 10, 49);
        textura.SetPixels32(pixeles);
        textura.Apply(false);
    }

    void Cifra(int n, int x)
    {
        const int w = 11, alto = 24, g = 2, y = 20;
        int s = Segmentos[n];
        if ((s & 1) != 0) Barra(x, y + alto - g, w, g);
        if ((s & 2) != 0) Barra(x + w - g, y + alto / 2, g, alto / 2);
        if ((s & 4) != 0) Barra(x + w - g, y, g, alto / 2);
        if ((s & 8) != 0) Barra(x, y, w, g);
        if ((s & 16) != 0) Barra(x, y, g, alto / 2);
        if ((s & 32) != 0) Barra(x, y + alto / 2, g, alto / 2);
        if ((s & 64) != 0) Barra(x, y + alto / 2 - g / 2, w, g);
    }

    void Barra(int x, int y, int w, int h)
    {
        for (int j = y; j < y + h; j++)
            for (int i = x; i < x + w; i++) pixeles[j * 64 + i] = PresenciaAjustes.RelojCifras;
    }
}
