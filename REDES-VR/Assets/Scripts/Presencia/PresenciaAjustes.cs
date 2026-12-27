// =============================================================================
// PresenciaAjustes.cs  -  REDES-VR
// TODO lo que se suele querer cambiar de las manos, el reloj y los pasos esta aqui.
// Manos y pasos solo existen en Modo PC (ver PresenciaArranque).
// =============================================================================
using System;
using UnityEngine;

public static class PresenciaAjustes
{
    // ---- piel y ropa (sRGB)
    public static readonly Color32 Piel = new Color32(196, 155, 129, 255);
    public static readonly Color32 Unas = new Color32(206, 166, 146, 255);
    public static readonly Color32 Manga = new Color32(47, 50, 60, 255);
    public static readonly Color32 Puno = new Color32(36, 40, 48, 255);

    // ---- reloj (muneca izquierda). Metros.
    public static readonly Color32 RelojCorrea = new Color32(29, 29, 31, 255);
    public static readonly Color32 RelojCaja = new Color32(48, 51, 55, 255);
    public static readonly Color32 RelojBoton = new Color32(137, 140, 144, 255);
    public static readonly Color32 RelojFondo = new Color32(0, 39, 33, 255);
    public static readonly Color32 RelojCifras = new Color32(149, 255, 225, 255);
    public const float CajaAncho = 0.040f, CajaLargo = 0.040f, CajaAlto = 0.011f;
    public const float CajaRadio = 0.009f;      // esquinas: 0 = cuadrado, mitad del ancho = redondo
    public const int PuntosEsquina = 4;
    public const float CorreaAncho = 0.021f, CorreaGrosor = 0.0028f;
    public const float RelojPosZ = -0.045f;     // desde la muneca hacia el codo
    public const float PantallaLado = 0.033f;
    public const bool Hora24 = true;

    // ---- volumen de los pasos (0..1); el ambiente esta en 0.10-0.14
    public const float VolCaminar = 0.20f, VolCorrer = 0.30f, VolAgachado = 0.05f, VolRoce = 0.14f;

    // ---- interruptores (menu REDES-VR > Modo PC; app compilada: -sinmanos / -sinpasos)
    public const string ClaveManos = "REDESVR.Manos", ClavePasos = "REDESVR.Pasos";
    public static bool ManosActivas => Activo(ClaveManos, "-sinmanos");
    public static bool PasosActivos => Activo(ClavePasos, "-sinpasos");

    static bool Activo(string clave, string argumento)
    {
#if UNITY_EDITOR
        return UnityEditor.EditorPrefs.GetBool(clave, true);
#else
        foreach (var a in Environment.GetCommandLineArgs())
            if (string.Equals(a, argumento, StringComparison.OrdinalIgnoreCase)) return false;
        return true;
#endif
    }
}
