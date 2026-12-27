// =============================================================================
// TerminalPanelBuilder.cs  -  REDES-VR  (Fase 3, hito 3.4)
// Menu: REDES-VR > Construir Panel de Terminal (escena abierta)
//
// Crea en la escena abierta un panel World-Space de 1,0 x 0,6 m con:
//   barra de estado + pantalla TextMeshPro + ConsoleClient + TerminalPanel.
// Lo coloca delante del XR Origin (1,5 m al frente y a 1,7 m de altura) y desactiva el objeto
// de prueba "ConsolaTest" (hito 3.3) para no abrir dos conexiones. Es idempotente.
// =============================================================================
#if UNITY_EDITOR
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;

public static class TerminalPanelBuilder
{
    const string RootName = "TerminalPanel";

    public static void Build()
    {
        var scene = EditorSceneManager.GetActiveScene();
        var existing = GameObject.Find(RootName);
        if (existing != null)
        {
            Selection.activeGameObject = existing;
            Debug.Log("[REDES-VR] 'TerminalPanel' ya existe en la escena; seleccionado.");
            return;
        }

        // --- Canvas World-Space de 1000 x 600 unidades a escala 0,001 = 1,0 x 0,6 m
        var root = new GameObject(RootName, typeof(RectTransform));
        Undo.RegisterCreatedObjectUndo(root, "Crear TerminalPanel");
        var canvas = root.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        var rt = (RectTransform)root.transform;
        rt.sizeDelta = new Vector2(1000f, 600f);
        rt.localScale = Vector3.one * 0.001f;

        PlaceInFrontOfRig(root.transform, scene);

        // --- Fondo y barra de estado
        var bg = NewChild("Fondo", root.transform);
        bg.gameObject.AddComponent<Image>().color = new Color(0.04f, 0.05f, 0.07f, 0.95f);
        Stretch(bg, Vector2.zero, Vector2.zero);

        var bar = NewChild("Barra", root.transform);
        bar.gameObject.AddComponent<Image>().color = new Color(0.10f, 0.14f, 0.20f, 1f);
        bar.anchorMin = new Vector2(0f, 1f);
        bar.anchorMax = new Vector2(1f, 1f);
        bar.pivot = new Vector2(0.5f, 1f);
        bar.sizeDelta = new Vector2(0f, 40f);
        bar.anchoredPosition = Vector2.zero;

        // --- Textos
        var status = NewText("Estado", bar, 20f, TextAlignmentOptions.MidlineLeft);
        Stretch(status.rectTransform, new Vector2(15f, 0f), new Vector2(-15f, 0f));
        status.text = "REDES-VR - terminal";

        var screen = NewText("Pantalla", root.transform, 15f, TextAlignmentOptions.TopLeft);
        Stretch(screen.rectTransform, new Vector2(20f, 15f), new Vector2(-20f, -50f));

        // --- Componentes
        var client = root.AddComponent<ConsoleClient>();
        var panel = root.AddComponent<TerminalPanel>();
        panel.client = client;
        panel.screenText = screen;
        panel.statusText = status;
        panel.node = "r1";
        panel.cols = 100;
        panel.rows = 30;

        // El objeto de prueba del hito 3.3 se apaga (no se borra).
        var old = GameObject.Find("ConsolaTest");
        if (old != null)
        {
            Undo.RecordObject(old, "Desactivar ConsolaTest");
            old.SetActive(false);
        }

        Selection.activeGameObject = root;
        EditorSceneManager.MarkSceneDirty(scene);
        if (!string.IsNullOrEmpty(scene.path)) EditorSceneManager.SaveScene(scene);
        Debug.Log("[REDES-VR] 'TerminalPanel' creado en la escena '" + scene.name + "'.");
    }

    // ------------------------------------------------------------ ayudas

    static void PlaceInFrontOfRig(Transform panel, UnityEngine.SceneManagement.Scene scene)
    {
        Transform rig = null;
        foreach (var go in scene.GetRootGameObjects())
            if (go.name.StartsWith("XR Origin")) { rig = go.transform; break; }

        if (rig == null)
        {
            panel.position = new Vector3(0f, 1.7f, 1.5f);
            panel.rotation = Quaternion.identity;
            return;
        }

        Vector3 fwd = Vector3.ProjectOnPlane(rig.forward, Vector3.up);
        fwd = fwd.sqrMagnitude < 0.0001f ? Vector3.forward : fwd.normalized;
        panel.position = rig.position + fwd * 1.5f + Vector3.up * 1.7f;
        panel.rotation = Quaternion.LookRotation(fwd, Vector3.up);   // el texto se lee mirando hacia 'fwd'
    }

    static RectTransform NewChild(string name, Transform parent)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        return (RectTransform)go.transform;
    }

    static void Stretch(RectTransform r, Vector2 offsetMin, Vector2 offsetMax)
    {
        r.anchorMin = Vector2.zero;
        r.anchorMax = Vector2.one;
        r.offsetMin = offsetMin;
        r.offsetMax = offsetMax;
    }

    static TextMeshProUGUI NewText(string name, Transform parent, float size, TextAlignmentOptions align)
    {
        var rect = NewChild(name, parent);
        var t = rect.gameObject.AddComponent<TextMeshProUGUI>();
        t.fontSize = size;
        t.alignment = align;
        t.color = new Color(0.83f, 0.83f, 0.83f, 1f);
        t.textWrappingMode = TextWrappingModes.NoWrap;
        t.overflowMode = TextOverflowModes.Overflow;
        t.richText = true;
        t.parseCtrlCharacters = false;   // el texto del terminal puede traer "\n" literales
        t.raycastTarget = false;
        return t;
    }
}
#endif
