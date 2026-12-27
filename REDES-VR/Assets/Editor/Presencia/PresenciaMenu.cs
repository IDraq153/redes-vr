// =============================================================================
// PresenciaMenu.cs  -  REDES-VR
// REDES-VR > Modo PC > Manos / Pasos: interruptores separados (se aplican al siguiente Play).
// =============================================================================
#if UNITY_EDITOR
using UnityEditor;

public static class PresenciaMenu
{
    const string Manos = "REDES-VR/Modo PC/Manos", Pasos = "REDES-VR/Modo PC/Pasos";

    [MenuItem(Manos, false, 220)]
    static void AlternarManos() => EditorPrefs.SetBool(PresenciaAjustes.ClaveManos, !PresenciaAjustes.ManosActivas);

    [MenuItem(Manos, true)]
    static bool MarcarManos() { Menu.SetChecked(Manos, PresenciaAjustes.ManosActivas); return true; }

    [MenuItem(Pasos, false, 221)]
    static void AlternarPasos() => EditorPrefs.SetBool(PresenciaAjustes.ClavePasos, !PresenciaAjustes.PasosActivos);

    [MenuItem(Pasos, true)]
    static bool MarcarPasos() { Menu.SetChecked(Pasos, PresenciaAjustes.PasosActivos); return true; }
}
#endif
