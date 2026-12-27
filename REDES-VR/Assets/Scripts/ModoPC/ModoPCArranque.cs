// =============================================================================
// ModoPCArranque.cs  -  REDES-VR (modo de escritorio)
// Decide si se juega con teclado y raton. Editor: menu REDES-VR > Modo PC > ON/OFF (EditorPrefs).
// App compilada: argumento -pc (teclado y raton) o -vr; sin visor detectado entra solo en Modo PC.
// Con el modo ON: no se inicializa OpenXR, no aparece el XR Interaction Simulator y se crea el
// controlador de escritorio. Todo en memoria: no se guarda ningun asset ni la escena.
// Con el modo OFF esta clase no hace nada.
// =============================================================================
using System;
using System.Reflection;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.XR.Management;

public static class ModoPCArranque
{
#if UNITY_EDITOR
    public static string ClaveEditor => "REDESVR.ModoPC:" + Application.dataPath;
#endif

    public static bool Activo { get; private set; }

    /// <summary>App compilada sin -pc en la que no arranco ningun visor.</summary>
    public static bool PorFaltaDeVisor { get; private set; }

#if UNITY_EDITOR
    static bool restaurarXR;
#endif
    static ScriptableObject simulador;
    static FieldInfo campoSimulador;
    static bool restaurarSimulador;

    static bool Pedido()
    {
#if UNITY_EDITOR
        return UnityEditor.EditorPrefs.GetBool(ClaveEditor, false);
#else
        foreach (var a in Environment.GetCommandLineArgs())
            if (string.Equals(a, "-pc", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
#endif
    }

    // Antes de que XR Management cargue OpenXR (AfterAssembliesLoaded).
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void Preparar()
    {
        Activo = Pedido();
        PorFaltaDeVisor = false;
        restaurarSimulador = false;
#if UNITY_EDITOR
        restaurarXR = false;
#endif
        if (!Activo) return;
        Application.quitting -= Restaurar;
        Application.quitting += Restaurar;
#if UNITY_EDITOR
        // El setter de InitManagerOnStart solo existe en el editor (XR Management 4.7.0). En la app compilada
        // OpenXR llega a arrancar y se apaga en AntesDeLaEscena.
        var xr = XRGeneralSettings.Instance;
        if (xr != null && xr.InitManagerOnStart) { xr.InitManagerOnStart = false; restaurarXR = true; }
#endif
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void AntesDeLaEscena()
    {
#if !UNITY_EDITOR
        // XR Management ya intento arrancar OpenXR: sin cargador activo no hay visor.
        var ajustes = XRGeneralSettings.Instance;
        if (!Activo && (ajustes == null || ajustes.Manager == null || ajustes.Manager.activeLoader == null))
        {
            Activo = true;
            PorFaltaDeVisor = true;
            Application.quitting -= Restaurar;
            Application.quitting += Restaurar;
        }
#endif
        if (!Activo) return;
        // Si OpenXR ya se habia inicializado (app compilada o respaldo en el editor), se apaga.
        var xr = XRGeneralSettings.Instance;
        var gestor = xr != null ? xr.Manager : null;
        if (gestor != null && gestor.activeLoader != null)
        {
            gestor.StopSubsystems();
            gestor.DeinitializeLoader();
        }
        ApagarSimulador();
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void TrasLaEscena()
    {
        if (!Activo) return;
        if (SceneManager.GetActiveScene().name.StartsWith("InitTestScene", StringComparison.Ordinal)) return;
        var go = new GameObject("ModoPC");
        UnityEngine.Object.DontDestroyOnLoad(go);
        go.AddComponent<ModoPCControlador>();
    }

    // XRDeviceSimulatorSettings es interno de XRI: se toca por reflexion, solo en memoria.
    static void ApagarSimulador()
    {
        simulador = Resources.Load<ScriptableObject>("XRDeviceSimulatorSettings");
        if (simulador == null) return;
        campoSimulador = simulador.GetType().GetField("m_AutomaticallyInstantiateSimulatorPrefab",
                                                      BindingFlags.Instance | BindingFlags.NonPublic);
        if (campoSimulador == null) { Debug.LogWarning("[Modo PC] No pude apagar el simulador automatico: usa REDES-VR > Simulador XR > OFF."); return; }
        if ((bool)campoSimulador.GetValue(simulador)) { campoSimulador.SetValue(simulador, false); restaurarSimulador = true; }
    }

    static void Restaurar()
    {
#if UNITY_EDITOR
        if (restaurarXR && XRGeneralSettings.Instance != null) XRGeneralSettings.Instance.InitManagerOnStart = true;
        restaurarXR = false;
#endif
        if (restaurarSimulador && simulador != null) campoSimulador.SetValue(simulador, true);
        restaurarSimulador = false;
    }
}
