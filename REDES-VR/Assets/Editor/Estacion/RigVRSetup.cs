// =============================================================================
// RigVRSetup.cs - REDES-VR
// Menu: REDES-VR > Rig VR > Origen en el piso (Floor)           <- recomendado
//       REDES-VR > Rig VR > Origen en el visor (Device, 1,36 m) <- plan B (sentado o suelo sin calibrar)
// Fija el Tracking Origin Mode del XR Origin (antes "Not Specified": con Quest Link la camara quedaba a y=0,
// el CharacterController se reducia a una capsula plana y se atravesaban las paredes). Idempotente.
// Usar con el Play apagado.
// =============================================================================
#if UNITY_EDITOR
using Unity.XR.CoreUtils;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class RigVRSetup
{
    [MenuItem("REDES-VR/Rig VR/Origen en el piso (Floor)")]
    public static void Floor() => Apply(XROrigin.TrackingOriginMode.Floor);

    [MenuItem("REDES-VR/Rig VR/Origen en el visor (Device, 1,36 m)")]
    public static void Device() => Apply(XROrigin.TrackingOriginMode.Device);

    static void Apply(XROrigin.TrackingOriginMode mode)
    {
        if (EditorApplication.isPlaying) { EditorUtility.DisplayDialog("REDES-VR", "Sal del Play y vuelve a ejecutar.", "OK"); return; }
        var origin = Object.FindAnyObjectByType<XROrigin>();
        if (origin == null) { EditorUtility.DisplayDialog("REDES-VR", "No hay XR Origin en la escena abierta.", "OK"); return; }

        Undo.RecordObject(origin, "Tracking Origin Mode");
        origin.RequestedTrackingOriginMode = mode;
        if (mode == XROrigin.TrackingOriginMode.Device) origin.CameraYOffset = 1.36144f;   // altura de ojos de pie
        EditorUtility.SetDirty(origin);

        var scene = origin.gameObject.scene;
        EditorSceneManager.MarkSceneDirty(scene);
        if (!string.IsNullOrEmpty(scene.path)) EditorSceneManager.SaveScene(scene);
        Debug.Log("[REDES-VR] XR Origin: Tracking Origin Mode = " + mode + (mode == XROrigin.TrackingOriginMode.Device ? ", Camera Y Offset = 1,36 m." : "."));
    }
}
#endif
