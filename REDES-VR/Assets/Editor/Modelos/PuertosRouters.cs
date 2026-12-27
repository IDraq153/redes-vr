// PuertosRouters.cs - REDES-VR. Menu REDES-VR > Modelos > Enderezar puertos de routers.
// Los Attach de R1, R2 y RA1 (Router_1U) miraban 90 grados de lado. Solo cambia su ROTACION:
// no toca posicion, deviceId, portName ni componentes. Se puede repetir. Informe: Logs/puertos_routers.txt
#if UNITY_EDITOR
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

public static class PuertosRouters
{
    [MenuItem("REDES-VR/Modelos/Enderezar puertos de routers", false, 240)]
    public static void Aplicar()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) { EditorUtility.DisplayDialog("Routers", "Deten el Play primero.", "OK"); return; }
        var scene = EditorSceneManager.GetActiveScene();
        if (!scene.path.EndsWith("DataCenter.unity")) { EditorUtility.DisplayDialog("Routers", "Abre Assets/Scenes/DataCenter.unity.", "OK"); return; }

        var log = new StringBuilder("Enderezar puertos de routers  " + System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\n");
        int girados = 0, bien = 0;
        foreach (var grupo in Object.FindObjectsByType<PortSocket>(FindObjectsInactive.Include)
                     .Where(p => p.deviceId == "R1" || p.deviceId == "R2" || p.deviceId == "RA1").GroupBy(p => p.deviceId))
        {
            var raiz = PrefabUtility.GetNearestPrefabInstanceRoot(grupo.First().gameObject);
            if (raiz == null) { log.AppendLine("AVISO: " + grupo.Key + " no es una instancia del modelo; omitido"); continue; }
            Vector3 frente = SwitchSetup.FrontOf(raiz);
            foreach (var p in grupo)
            {
                var s = p.GetComponent<XRSocketInteractor>();
                var a = s != null ? s.attachTransform : null;
                if (a == null || a == p.transform) { log.AppendLine($"AVISO: {p.deviceId}/{p.portName} sin Attach propio"); continue; }
                float antes = Vector3.Angle(-a.forward, frente);
                Vector3 pos = a.position;
                if (antes > 1f)
                {
                    Undo.RecordObject(a, "Enderezar puertos");
                    a.rotation = Quaternion.LookRotation(-frente, Vector3.up);
                    EditorUtility.SetDirty(a);
                    girados++;
                }
                else bien++;
                log.AppendLine($"{p.deviceId}/{p.portName}: desviado {antes:0} grados -> {Vector3.Angle(-a.forward, frente):0}; frente {frente}; movido {Vector3.Distance(pos, a.position) * 1000f:0.00} mm");
            }
        }
        log.AppendLine($"TOTAL: {girados} enderezados, {bien} ya estaban bien");
        if (girados > 0) { EditorSceneManager.MarkSceneDirty(scene); EditorSceneManager.SaveScene(scene); }
        Directory.CreateDirectory("Logs");
        File.WriteAllText("Logs/puertos_routers.txt", log.ToString());
        Debug.Log(log.ToString());
    }
}
#endif
