// =============================================================================
// TerminalStationBuilder.cs  -  REDES-VR  (Fase 3, hito 3.5a)
// Menu: REDES-VR > Colocar Terminal de Consola (escena abierta)
//
// Coloca el modelo Assets/Models/Terminal_Consola.fbx sobre un escritorio sencillo a la
// derecha de la mesa de prueba, orienta la pantalla hacia el jugador (-Z), prepara el
// colisionador y acopla el panel de terminal (TerminalPanel) a la pantalla del modelo
// (objeto "ScreenAnchor", 0,50 x 0,30 m). Si el panel aun no existe, lo crea antes.
// Es idempotente: si el terminal ya esta en la escena, solo lo selecciona.
// =============================================================================
#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class TerminalStationBuilder
{
    const string ModelPath = "Assets/Models/Terminal_Consola.fbx";
    const string StationName = "Terminal_Consola";
    const string DeskName = "Escritorio_Terminal";

    // Pantalla fisica del modelo: 0,50 m de ancho. El canvas del panel mide 1000 unidades de ancho.
    const float ScreenWidthM = 0.50f;
    const float CanvasWidthUnits = 1000f;

    public static void Place()
    {
        var scene = EditorSceneManager.GetActiveScene();

        var already = GameObject.Find(StationName);
        if (already != null)
        {
            Selection.activeGameObject = already;
            Debug.Log("[REDES-VR] '" + StationName + "' ya esta en la escena; seleccionado.");
            return;
        }

        var model = AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath);
        if (model == null)
        {
            Debug.LogError("[REDES-VR] No encuentro " + ModelPath + ". Revisa que el FBX este en Assets/Models.");
            return;
        }

        // 1) Escritorio: la mesa de prueba esta ocupada por el switch (el monitor mide 0,53 m de ancho).
        var desk = GameObject.Find(DeskName);
        if (desk == null)
        {
            desk = GameObject.CreatePrimitive(PrimitiveType.Cube);
            desk.name = DeskName;
            Undo.RegisterCreatedObjectUndo(desk, "Crear escritorio del terminal");
            desk.transform.position = new Vector3(1.3f, 0.375f, 0f);
            desk.transform.localScale = new Vector3(0.9f, 0.75f, 0.6f);
        }
        float deskTop = desk.transform.position.y + desk.transform.localScale.y * 0.5f;

        // 2) Modelo sobre el escritorio
        var station = (GameObject)PrefabUtility.InstantiatePrefab(model);
        Undo.RegisterCreatedObjectUndo(station, "Colocar terminal de consola");
        station.name = StationName;
        station.transform.SetPositionAndRotation(
            new Vector3(desk.transform.position.x, deskTop, desk.transform.position.z), Quaternion.identity);

        var screen = FindDeep(station.transform, "Pantalla");
        var anchor = FindDeep(station.transform, "ScreenAnchor");
        var collision = FindDeep(station.transform, "Terminal_Colision");
        if (screen == null || anchor == null)
        {
            Debug.LogError("[REDES-VR] El FBX no tiene 'Pantalla' y 'ScreenAnchor'. Se cancela.");
            Undo.DestroyObjectImmediate(station);
            return;
        }

        // 3) Girar el modelo para que la pantalla mire hacia el jugador (-Z).
        //    La direccion real se lee de la normal de la malla, asi no depende de los ejes del FBX.
        Vector3 flat = Vector3.ProjectOnPlane(ScreenNormal(screen), Vector3.up);
        if (flat.sqrMagnitude > 1e-4f)
            station.transform.rotation = Quaternion.FromToRotation(flat.normalized, Vector3.back) * station.transform.rotation;

        // 4) Colisionador: la malla auxiliar se oculta y se sustituye por una caja ajustada.
        if (collision != null)
        {
            var r = collision.GetComponent<Renderer>();
            if (r != null) r.enabled = false;
            var mf = collision.GetComponent<MeshFilter>();
            if (mf != null && mf.sharedMesh != null && collision.GetComponent<Collider>() == null)
            {
                var box = collision.gameObject.AddComponent<BoxCollider>();
                box.center = mf.sharedMesh.bounds.center;
                box.size = mf.sharedMesh.bounds.size;
            }
        }

        // 5) Acoplar el panel de terminal a la pantalla
        var panel = GameObject.Find("TerminalPanel");
        if (panel == null)
        {
            TerminalPanelBuilder.Build();
            panel = GameObject.Find("TerminalPanel");
        }
        if (panel == null)
        {
            Debug.LogError("[REDES-VR] No pude crear 'TerminalPanel'. Ejecuta antes 'Construir Panel de Terminal'.");
            return;
        }

        Vector3 n = ScreenNormal(screen);
        var t = panel.transform;
        Undo.SetTransformParent(t, anchor, "Acoplar panel a la pantalla");
        t.position = anchor.position + n * 0.002f;                  // 2 mm delante de la pantalla (sin parpadeo)
        t.rotation = Quaternion.LookRotation(-n, Vector3.up);       // el canvas se lee desde delante de la pantalla
        float s = ScreenWidthM / CanvasWidthUnits / Mathf.Max(0.0001f, anchor.lossyScale.x);
        t.localScale = Vector3.one * s;

        Selection.activeGameObject = station;
        EditorSceneManager.MarkSceneDirty(scene);
        if (!string.IsNullOrEmpty(scene.path)) EditorSceneManager.SaveScene(scene);
        Debug.Log("[REDES-VR] Terminal de consola colocado en " + station.transform.position + " y panel acoplado a la pantalla.");
    }

    // Direccion (en mundo) hacia la que mira la pantalla, leida de la normal de la malla.
    static Vector3 ScreenNormal(Transform screen)
    {
        var mf = screen.GetComponent<MeshFilter>();
        if (mf != null && mf.sharedMesh != null && mf.sharedMesh.normals.Length > 0)
            return screen.TransformDirection(mf.sharedMesh.normals[0]).normalized;
        return -screen.forward;   // respaldo
    }

    static Transform FindDeep(Transform root, string name)
    {
        if (root.name == name) return root;
        foreach (Transform child in root)
        {
            var found = FindDeep(child, name);
            if (found != null) return found;
        }
        return null;
    }
}
#endif
