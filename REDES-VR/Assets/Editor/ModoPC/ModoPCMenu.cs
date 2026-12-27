// =============================================================================
// ModoPCMenu.cs  -  REDES-VR
// Menu REDES-VR > Modo PC > ON / OFF (con marca en el activo). La eleccion se guarda en EditorPrefs.
// Ademas, con el modo ON, apaga el arranque de XR mientras dura el Play (en memoria) y lo repone al salir.
// =============================================================================
#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.XR.Management;
using UnityEngine;
using UnityEngine.XR.Management;

[InitializeOnLoad]
public static class ModoPCMenu
{
    const string MenuOn = "REDES-VR/Modo PC/ON";
    const string MenuOff = "REDES-VR/Modo PC/OFF";
    const string Repuesto = "REDESVR.ModoPC.ReponerXR";

    static ModoPCMenu()
    {
        EditorApplication.playModeStateChanged -= AlCambiarPlay;
        EditorApplication.playModeStateChanged += AlCambiarPlay;
        EditorApplication.delayCall += ReponerSiNoHayPlay;      // un Play abortado puede dejar la marca puesta
    }

    static bool Activo => EditorPrefs.GetBool(ModoPCArranque.ClaveEditor, false);

    [MenuItem(MenuOn)]
    static void On() => Poner(true);

    [MenuItem(MenuOff)]
    static void Off() => Poner(false);

    [MenuItem(MenuOn, true)]
    static bool MarcarOn()
    {
        Menu.SetChecked(MenuOn, Activo);
        return !EditorApplication.isPlaying;
    }

    [MenuItem(MenuOff, true)]
    static bool MarcarOff()
    {
        Menu.SetChecked(MenuOff, !Activo);
        return !EditorApplication.isPlaying;
    }

    static void Poner(bool on)
    {
        EditorPrefs.SetBool(ModoPCArranque.ClaveEditor, on);
        if (!on) Reponer();
        Debug.Log("[Modo PC] " + (on ? "ON: al dar Play se juega con teclado y raton (F1 = ayuda), sin OpenXR ni simulador."
                                     : "OFF: visor como siempre."));
    }

    static XRGeneralSettings Ajustes()
        => XRGeneralSettingsPerBuildTarget.XRGeneralSettingsForBuildTarget(BuildTargetGroup.Standalone);

    static void ReponerSiNoHayPlay()
    {
        if (!EditorApplication.isPlayingOrWillChangePlaymode) Reponer();
    }

    // Devuelve el arranque de XR a como estaba, solo si lo apago este menu.
    static void Reponer()
    {
        if (!SessionState.GetBool(Repuesto, false)) return;
        var xr = Ajustes();
        if (xr == null) return;
        xr.InitManagerOnStart = true;
        SessionState.SetBool(Repuesto, false);
    }

    static void AlCambiarPlay(PlayModeStateChange estado)
    {
        if (estado == PlayModeStateChange.EnteredEditMode) { Reponer(); return; }
        if (estado != PlayModeStateChange.ExitingEditMode || !Activo) return;
        var xr = Ajustes();
        if (xr == null || !xr.InitManagerOnStart) return;
        xr.InitManagerOnStart = false;                 // sin SetDirty: no se escribe en disco
        SessionState.SetBool(Repuesto, true);
    }
}
#endif
