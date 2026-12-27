using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>Menu: REDES-VR > Anadir enfoque a la Terminal (escena abierta). Idempotente.</summary>
public static class TerminalFocusBuilder
{
    public static void Build()
    {
        var panel = Object.FindAnyObjectByType<TerminalPanel>();
        if (panel == null) { EditorUtility.DisplayDialog("REDES-VR", "No hay TerminalPanel en la escena.", "OK"); return; }

        // Raiz del modelo: el ancestro llamado Terminal_Consola*, o el padre del ScreenAnchor.
        Transform root = panel.transform;
        while (root.parent != null && !root.name.StartsWith("Terminal_Consola")) root = root.parent;

        var st = root.GetComponent<TerminalFocusStation>();
        if (st == null) st = Undo.AddComponent<TerminalFocusStation>(root.gameObject);
        st.panel = panel;
        EditorUtility.SetDirty(st);

        var scene = root.gameObject.scene;
        EditorSceneManager.MarkSceneDirty(scene);
        if (!string.IsNullOrEmpty(scene.path)) EditorSceneManager.SaveScene(scene);
        Selection.activeGameObject = root.gameObject;
        Debug.Log("[REDES-VR] TerminalFocusStation anadido a " + root.name);
    }
}
