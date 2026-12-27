// =============================================================================
// PostProceso.cs  -  REDES-VR (pulido 2a: post-proceso suave, apto para VR)
// Menu: REDES-VR > Pulido > Iluminacion > 4. Post-proceso (escena abierta)   (idempotente)
// - URP (Performance URP Config): HDR = ON y Color Grading = HDR (las luminarias/LEDs emisivos > 1 dan bloom).
// - Perfil Assets/Settings/Iluminacion/REDES-VR_PostPro.asset: Tonemapping Neutral, Bloom suave
//   (umbral 1,1, intensidad 0,25), Color Adjustments (contraste +8, saturacion +5). Sin vineta, motion blur,
//   profundidad de campo ni aberracion cromatica (marean en VR).
// - GameObject "Global_PostPro" (Volume global, prioridad 10) y post-proceso ON en la camara del XR Origin.
// Revertir: borrar Global_PostPro y desmarcar Post Processing en la camara (URP respaldado en
// _Archivo_scripts/pre-iluminacion). Informe: Logs/iluminacion_postpro.txt
// =============================================================================
#if UNITY_EDITOR
using System.IO;
using System.Text;
using Unity.XR.CoreUtils;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

public static class PostProceso
{
    const string PerfilPath = "Assets/Settings/Iluminacion/REDES-VR_PostPro.asset";
    const string UrpPath = "Assets/Settings/Project Configuration/Performance URP Config.asset";
    const string NombreVolume = "Global_PostPro";

    [MenuItem("REDES-VR/Pulido/Iluminacion/4. Post-proceso (escena abierta)", false, 333)]
    public static void Aplicar()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) { EditorUtility.DisplayDialog("Post-proceso", "Deten el Play primero.", "OK"); return; }
        var scene = EditorSceneManager.GetActiveScene();
        var log = new StringBuilder();
        log.AppendLine("Post-proceso  " + System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + scene.path);

        // 1) URP: HDR + color grading HDR
        var urp = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(UrpPath);
        if (urp != null)
        {
            var so = new SerializedObject(urp);
            var hdr = so.FindProperty("m_SupportsHDR"); if (hdr != null) hdr.boolValue = true;
            var cg = so.FindProperty("m_ColorGradingMode"); if (cg != null) cg.intValue = (int)ColorGradingMode.HighDynamicRange;
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(urp);
            log.AppendLine("URP: HDR = ON, Color Grading = HDR");
        }
        else log.AppendLine("AVISO: no encontre " + UrpPath);

        // 2) Perfil (se recrea)
        if (AssetDatabase.LoadAssetAtPath<VolumeProfile>(PerfilPath) != null) AssetDatabase.DeleteAsset(PerfilPath);
        var perfil = ScriptableObject.CreateInstance<VolumeProfile>();
        AssetDatabase.CreateAsset(perfil, PerfilPath);

        var tm = perfil.Add<Tonemapping>(true);
        tm.mode.Override(TonemappingMode.Neutral);
        var bl = perfil.Add<Bloom>(true);
        bl.threshold.Override(1.1f);
        bl.intensity.Override(0.25f);
        bl.scatter.Override(0.6f);
        bl.highQualityFiltering.Override(false);
        var ca = perfil.Add<ColorAdjustments>(true);
        ca.contrast.Override(8f);
        ca.saturation.Override(5f);
        foreach (var c in perfil.components) { c.hideFlags = HideFlags.HideInInspector | HideFlags.HideInHierarchy; AssetDatabase.AddObjectToAsset(c, perfil); }
        EditorUtility.SetDirty(perfil);
        AssetDatabase.SaveAssets();
        log.AppendLine("Perfil " + PerfilPath + ": Tonemapping Neutral; Bloom umbral 1,1 int 0,25 scatter 0,6; Color Adjustments contraste +8 saturacion +5");

        // 3) Volume global
        var viejo = GameObject.Find(NombreVolume);
        if (viejo != null) Object.DestroyImmediate(viejo);
        var go = new GameObject(NombreVolume);
        var vol = go.AddComponent<Volume>();
        vol.isGlobal = true;
        vol.priority = 10;
        vol.sharedProfile = perfil;
        log.AppendLine("Volume global '" + NombreVolume + "' (prioridad 10)");

        // 4) Camara del rig
        int cams = 0;
        foreach (var o in Object.FindObjectsByType<XROrigin>(FindObjectsInactive.Include))
        {
            if (o.Camera == null) continue;
            var data = o.Camera.GetComponent<UniversalAdditionalCameraData>();
            if (data == null) data = o.Camera.gameObject.AddComponent<UniversalAdditionalCameraData>();
            data.renderPostProcessing = true;
            EditorUtility.SetDirty(data);
            cams++;
            log.AppendLine("Camara '" + o.Camera.name + "' del rig '" + o.name + "': Post Processing = ON");
        }
        if (cams == 0) log.AppendLine("AVISO: no encontre la camara del XR Origin");

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        string f = Path.GetFullPath(Path.Combine(Application.dataPath, "../Logs/iluminacion_postpro.txt"));
        File.WriteAllText(f, log.ToString());
        Debug.Log("[Post-proceso] " + f + "\n" + log);
    }
}
#endif
