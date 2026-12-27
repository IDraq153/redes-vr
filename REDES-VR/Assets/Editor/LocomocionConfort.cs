// =============================================================================
// LocomocionConfort.cs - REDES-VR
// Menu: REDES-VR > Locomocion > Confort: giro a saltos (recomendado)
//       REDES-VR > Locomocion > Giro suave lento
// El rig de la plantilla trae a la vez Snap Turn (45 grados) y Continuous Turn (60 grados/s) activos sobre el
// mismo stick, mas una velocidad de 2,5 m/s: el giro se solapa y marea. Este menu deja UN solo tipo de giro
// y una velocidad de paseo de 1,4 m/s (sala de 8 x 10 m). Trabaja con SerializedObject por nombre de clase,
// asi que no depende de las APIs del XRI. Con el Play apagado; guarda la escena abierta. Idempotente.
// =============================================================================
#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class LocomocionConfort
{
    const float MoveSpeed = 1.4f;

    [MenuItem("REDES-VR/Locomocion/Confort: giro a saltos (recomendado)")]
    public static void Snap() => Apply(true);

    [MenuItem("REDES-VR/Locomocion/Giro suave lento")]
    public static void Smooth() => Apply(false);

    static void Apply(bool snap)
    {
        if (EditorApplication.isPlaying) { EditorUtility.DisplayDialog("REDES-VR", "Sal del Play y vuelve a ejecutar.", "OK"); return; }

        int moves = 0, snaps = 0, conts = 0;
        foreach (var mb in Object.FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (mb == null) continue;
            string n = mb.GetType().Name;
            if (n == "DynamicMoveProvider" || n == "ContinuousMoveProvider")
            {
                Set(mb, "m_MoveSpeed", MoveSpeed); moves++;
            }
            else if (n == "SnapTurnProvider")
            {
                Set(mb, "m_TurnAmount", 45f);
                Set(mb, "m_DebounceTime", 0.4f);
                mb.enabled = snap; snaps++;
                EditorUtility.SetDirty(mb);
            }
            else if (n == "ContinuousTurnProvider")
            {
                Set(mb, "m_TurnSpeed", 35f);
                mb.enabled = !snap; conts++;
                EditorUtility.SetDirty(mb);
            }
        }

        if (moves + snaps + conts == 0)
        {
            EditorUtility.DisplayDialog("REDES-VR", "No encuentro proveedores de locomocion en la escena abierta.", "OK");
            return;
        }

        var scene = EditorSceneManager.GetActiveScene();
        EditorSceneManager.MarkSceneDirty(scene);
        if (!string.IsNullOrEmpty(scene.path)) EditorSceneManager.SaveScene(scene);
        Debug.Log("[REDES-VR] Locomocion: velocidad " + MoveSpeed + " m/s (" + moves + " proveedores). Giro " +
                  (snap ? "a saltos de 45 grados (suave desactivado)" : "suave a 35 grados/s (saltos desactivado)") +
                  " [snap=" + snaps + ", continuo=" + conts + "].");
    }

    static void Set(MonoBehaviour mb, string prop, float value)
    {
        var so = new SerializedObject(mb);
        var p = so.FindProperty(prop);
        if (p == null) { Debug.LogWarning("[REDES-VR] " + mb.GetType().Name + " no tiene " + prop); return; }
        p.floatValue = value;
        so.ApplyModifiedProperties();
    }
}
#endif
