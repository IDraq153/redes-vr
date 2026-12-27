// =============================================================================
// AmbienteBuilder.cs  -  REDES-VR
// Menu: REDES-VR > DC > Ambiente sonoro. Raiz propia "DC_Ambiente" (idempotente), 3 AudioSource:
// zumbido de sala y ventiladores en las dos filas de racks. El clic al conectar ya lo hace
// CableConnector.
// =============================================================================
#if UNITY_EDITOR
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class AmbienteBuilder
{
    const string Raiz = "DC_Ambiente";

    [MenuItem("REDES-VR/DC/Ambiente sonoro", false, 124)]
    public static void Menu()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) { EditorUtility.DisplayDialog("Ambiente", "Deten el Play primero.", "OK"); return; }
        var log = new StringBuilder();
        bool ok = Montar(log);
        var scene = EditorSceneManager.GetActiveScene();
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        Debug.Log("[Ambiente]\n" + log);
        EditorUtility.DisplayDialog("Ambiente", (ok ? "Listo.\n" : "Con fallos.\n") + log, "OK");
    }

    public static bool Montar(StringBuilder log)
    {
        if (GameObject.Find("/DataCenter") == null) { log.AppendLine("Ambiente: no encuentro DataCenter"); return false; }
        var vieja = GameObject.Find(Raiz);
        if (vieja != null) Object.DestroyImmediate(vieja);
        var root = new GameObject(Raiz).transform;
        Fuente(root, "Zumbido_Sala", new Vector3(0f, 2.6f, 0f), AmbienteSala.Tipo.Zumbido, 0.12f, 2f, 9f, 0f);
        Fuente(root, "Ventiladores_A", new Vector3(-1.35f, 1.2f, -1.5f), AmbienteSala.Tipo.Ventiladores, 0.14f, 0.5f, 5f, 0f);
        Fuente(root, "Ventiladores_B", new Vector3(1.35f, 1.2f, 0.6f), AmbienteSala.Tipo.Ventiladores, 0.10f, 0.5f, 5f, 1.7f);
        log.AppendLine("Ambiente: 3 fuentes en " + Raiz + " (suenan solo en Play)");
        return true;
    }

    static void Fuente(Transform root, string nombre, Vector3 pos, AmbienteSala.Tipo tipo, float vol, float min, float max, float desfase)
    {
        var go = new GameObject(nombre, typeof(AudioSource));
        go.transform.SetParent(root, false);
        go.transform.position = pos;
        go.GetComponent<AudioSource>().playOnAwake = false;
        var a = go.AddComponent<AmbienteSala>();
        a.tipo = tipo; a.volumen = vol; a.distanciaMin = min; a.distanciaMax = max; a.desfase = desfase;
    }
}
#endif
