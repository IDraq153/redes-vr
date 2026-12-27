// =============================================================================
// PuertasBuilder.cs  -  REDES-VR
// Menu: REDES-VR > DC > Puertas y lector   (DataCenter.unity, sin Play; despues de Realismo).
// Da uso a las piezas de DC_Realismo: hojas correderas del pasillo frio (PuertaCorredera,
// abiertas por defecto) y lectores de acceso (LectorAcceso). Idempotente. Lo llaman tambien
// "Realismo > 2. Colocar" (que recrea las piezas) y "Montar TODO".
// =============================================================================
#if UNITY_EDITOR
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Filtering;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

public static class PuertasBuilder
{
    const string Modelo = "Assets/Models/Realismo/Cerramiento_Puerta.fbx";

    [MenuItem("REDES-VR/DC/Puertas y lector", false, 123)]
    public static void Menu()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) { EditorUtility.DisplayDialog("Puertas", "Deten el Play primero.", "OK"); return; }
        var log = new StringBuilder();
        bool ok = Configurar(log);
        var scene = EditorSceneManager.GetActiveScene();
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        Debug.Log("[Puertas]\n" + log);
        EditorUtility.DisplayDialog("Puertas", (ok ? "Listo.\n" : "Con fallos.\n") + log, "OK");
    }

    public static bool Configurar(StringBuilder log)
    {
        var root = GameObject.Find("DC_Realismo");
        if (root == null) { log.AppendLine("Puertas: no existe DC_Realismo (ejecuta Realismo > 2. Colocar)"); return false; }
        var todos = root.GetComponentsInChildren<Transform>(true);
        var asset = AssetDatabase.LoadAssetAtPath<GameObject>(Modelo);
        var original = asset != null ? asset.transform.Find("Puerta_Hoja") : null;

        int puertas = 0;
        foreach (var t in todos.Where(x => x != null && x.name == "Cerramiento_Puerta").ToList())
        {
            var hoja = t.Find("Puerta_Hoja");
            var marca = t.Find("Hoja_Abierta");
            if (hoja == null || marca == null || original == null) { log.AppendLine("Puertas: falta Puerta_Hoja / Hoja_Abierta en " + t.position); continue; }
            Vector3 cerrada = original.localPosition;
            Vector3 abierta = hoja.parent.InverseTransformPoint(marca.position);
            float recorrido = Vector3.Distance(cerrada, abierta);
            if (recorrido < 0.5f || recorrido > 2f) { log.AppendLine($"Puertas: recorrido raro ({recorrido:0.00} m), no se configura"); continue; }
            GameObjectUtility.SetStaticEditorFlags(hoja.gameObject, 0);
            if (hoja.GetComponent<Collider>() == null) hoja.gameObject.AddComponent<BoxCollider>();   // se ajusta a la malla
            if (hoja.GetComponent<XRSimpleInteractable>() == null) hoja.gameObject.AddComponent<XRSimpleInteractable>();
            var p = hoja.GetComponent<PuertaCorredera>();
            if (p == null) p = hoja.gameObject.AddComponent<PuertaCorredera>();
            p.cerrada = cerrada; p.abierta = abierta; p.empiezaAbierta = true;
            hoja.localPosition = abierta;
            EditorUtility.SetDirty(p);
            puertas++;
        }
        log.AppendLine($"Puertas correderas: {puertas}/2 (abiertas; grip o clic sobre la hoja)");

        var on = SwitchSetup.Emissive("LED_On", new Color(0.1f, 1f, 0.2f), 3f);
        var off = SwitchSetup.Mat("LED_Off", new Color(0.05f, 0.06f, 0.05f), 0f, 0.2f);
        int lectores = 0;
        foreach (var t in todos.Where(x => x != null && x.name == "Lector_Acceso").ToList())
        {
            var box = t.GetComponent<BoxCollider>();
            if (box == null) box = t.gameObject.AddComponent<BoxCollider>();
            box.center = new Vector3(0f, 0f, 0.022f);
            box.size = new Vector3(0.104f, 0.154f, 0.045f);
            if (t.GetComponent<XRSimpleInteractable>() == null) t.gameObject.AddComponent<XRSimpleInteractable>();
            if (t.GetComponent<XRPokeFilter>() == null) t.gameObject.AddComponent<XRPokeFilter>();
            var l = t.GetComponent<LectorAcceso>();
            if (l == null) l = t.gameObject.AddComponent<LectorAcceso>();
            var viejo = t.Find("LED_Lector");
            if (viejo != null) Object.DestroyImmediate(viejo.gameObject);
            var led = SwitchSetup.Box("LED_Lector", t, new Vector3(0f, 0.062f, 0.038f), new Vector3(0.05f, 0.008f, 0.004f), off, false);
            l.led = led.GetComponent<Renderer>(); l.ledOn = on; l.ledOff = off;
            EditorUtility.SetDirty(l);
            lectores++;
        }
        log.AppendLine($"Lectores de acceso con LED y pitido: {lectores}/2");
        return puertas == 2 && lectores == 2;
    }
}
#endif
