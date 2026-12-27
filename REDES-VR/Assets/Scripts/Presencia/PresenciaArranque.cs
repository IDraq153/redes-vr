// =============================================================================
// PresenciaArranque.cs  -  REDES-VR
// Crea las manos y los pasos al dar Play SOLO con el Modo PC activo. No toca la escena.
// Con visor no se crea nada: coste cero.
// =============================================================================
using System;
using UnityEngine;
using UnityEngine.SceneManagement;

public static class PresenciaArranque
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void TrasLaEscena()
    {
        if (!ModoPCArranque.Activo) return;
        if (SceneManager.GetActiveScene().name.StartsWith("InitTestScene", StringComparison.Ordinal)) return;
        bool manos = PresenciaAjustes.ManosActivas, pasos = PresenciaAjustes.PasosActivos;
        if (!manos && !pasos) return;
        var go = new GameObject("Presencia_PC");
        UnityEngine.Object.DontDestroyOnLoad(go);
        if (manos) go.AddComponent<ManosPC>();
        if (pasos) go.AddComponent<PasosPC>();
    }
}
