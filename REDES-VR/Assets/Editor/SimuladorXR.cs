// =============================================================================
// SimuladorXR.cs - REDES-VR
// Menu: REDES-VR > Simulador XR > OFF (para probar con visor)
//       REDES-VR > Simulador XR > ON (para probar solo en PC)
// El proyecto tiene activado "Automatically Instantiate Simulator Prefab": al pulsar Play el XR Interaction
// Simulator se crea solo y toma el control de la camara y los controles aunque haya un visor conectado
// (vuelo libre, a ras de suelo, sin manos). Este menu cambia ese ajuste. Con el Play apagado.
// =============================================================================
#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;

public static class SimuladorXR
{
    const string AssetPath = "Assets/XRI/Settings/Resources/XRDeviceSimulatorSettings.asset";
    const string Prop = "m_AutomaticallyInstantiateSimulatorPrefab";

    [MenuItem("REDES-VR/Simulador XR/OFF (para probar con visor)")]
    public static void Off() => Set(false);

    [MenuItem("REDES-VR/Simulador XR/ON (para probar solo en PC)")]
    public static void On() => Set(true);

    static void Set(bool on)
    {
        if (EditorApplication.isPlaying) { EditorUtility.DisplayDialog("REDES-VR", "Sal del Play y vuelve a ejecutar.", "OK"); return; }
        var so = AssetDatabase.LoadAssetAtPath<ScriptableObject>(AssetPath);
        if (so == null) { Debug.LogError("[REDES-VR] No encuentro " + AssetPath); return; }
        var ser = new SerializedObject(so);
        var p = ser.FindProperty(Prop);
        if (p == null) { Debug.LogError("[REDES-VR] El asset no tiene la propiedad " + Prop); return; }
        p.boolValue = on;
        if (on)
        {
            // Si la referencia al prefab se perdio, Unity no puede crear el simulador y no hay movimiento en PC.
            var prefabProp = ser.FindProperty("m_SimulatorPrefab");
            if (prefabProp != null && prefabProp.objectReferenceValue == null)
            {
                var prefab = FindSimulatorPrefab();
                if (prefab == null)
                {
                    Debug.LogError("[REDES-VR] No encuentro 'XR Interaction Simulator.prefab': reimporta ese sample en Package Manager.");
                    return;
                }
                prefabProp.objectReferenceValue = prefab;
                Debug.Log("[REDES-VR] Prefab del simulador asignado: " + AssetDatabase.GetAssetPath(prefab));
            }
        }
        ser.ApplyModifiedProperties();
        EditorUtility.SetDirty(so);
        AssetDatabase.SaveAssets();
        Debug.Log("[REDES-VR] XR Interaction Simulator automatico: " + (on ? "ON (solo PC)." : "OFF (visor)."));
    }

    static GameObject FindSimulatorPrefab()
    {
        foreach (var guid in AssetDatabase.FindAssets("XR Interaction Simulator t:Prefab"))
        {
            var path = AssetDatabase.GUIDToAssetPath(guid);
            if (path.EndsWith("/XR Interaction Simulator.prefab"))
                return AssetDatabase.LoadAssetAtPath<GameObject>(path);
        }
        return null;
    }
}
#endif
