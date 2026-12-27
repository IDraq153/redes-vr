// MedirDraws.cs - REDES-VR. En Play: REDES-VR > Pruebas > Medir draw calls (puntos fijos).
// Mide con una camara temporal desde 7 puntos y agrupa los renderers visibles. No modifica la escena.
// Informe: Logs/draw_calls.txt
#if UNITY_EDITOR
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Unity.Profiling;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

public static class MedirDraws
{
    const string Menu = "REDES-VR/Pruebas/Medir draw calls (puntos fijos)";
    static bool midiendo;

    [MenuItem(Menu, true)]
    static bool Puede() => EditorApplication.isPlaying && !midiendo;

    [MenuItem(Menu, false, 60)]
    static async void Medir()
    {
        midiendo = true;
        var principal = Camera.main;
        var log = new StringBuilder("Draw calls por punto  " + System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\n");
        GameObject go = null;
        ProfilerRecorder draws = default, pases = default, tris = default, sombras = default;
        try
        {
            if (principal == null) { Debug.LogError("[Draws] No hay camara principal."); return; }
            log.AppendLine($"Camara actual: {principal.transform.position} mira {principal.transform.forward}; oclusion={principal.useOcclusionCulling}; " +
                           $"SRP Batcher={GraphicsSettings.useScriptableRenderPipelineBatching}; pipeline={(GraphicsSettings.currentRenderPipeline != null ? GraphicsSettings.currentRenderPipeline.name : "-")}");
            draws = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count");
            pases = ProfilerRecorder.StartNew(ProfilerCategory.Render, "SetPass Calls Count");
            tris = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Triangles Count");
            sombras = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Shadow Casters Count");
            var puntos = new List<(string n, Vector3 p, Vector3 m)>
            {
                ("actual", principal.transform.position, principal.transform.position + principal.transform.forward),
                ("aula hacia el rack", new Vector3(-3f, 1.6f, -17f), new Vector3(-4.5f, 1.2f, -12.3f)),
                ("aula hacia las mesas", new Vector3(-4f, 1.6f, -13.5f), new Vector3(-1f, 0.8f, -19f)),
                ("DC de frente", new Vector3(1.2f, 1.6f, -1.5f), new Vector3(-0.7f, 1.2f, -1.5f)),
                ("DC en diagonal", new Vector3(1.5f, 1.6f, 1f), new Vector3(-0.7f, 1f, -2.5f)),
                ("almacen, desde la puerta", new Vector3(-1.4f, 1.6f, -7.4f), new Vector3(-4.5f, 1f, -9.6f)),
                ("pasillo hacia el almacen", new Vector3(0.6f, 1.6f, -6f), new Vector3(-1.2f, 1.2f, -7.6f)),
            };
            go = new GameObject("MedirDraws_Temporal") { hideFlags = HideFlags.DontSave };
            var cam = go.AddComponent<Camera>();
            cam.CopyFrom(principal);
            cam.stereoTargetEye = StereoTargetEyeMask.None;
            cam.fieldOfView = 90f;
            principal.enabled = false;
            foreach (var (n, p, m) in puntos)
            {
                go.transform.SetPositionAndRotation(p, Quaternion.LookRotation(m - p));
                for (int i = 0; i < 20; i++) await Awaitable.NextFrameAsync();
                long d = 0, s = 0, t = 0, c = 0; const int N = 30;
                for (int i = 0; i < N; i++) { await Awaitable.NextFrameAsync(); d += draws.LastValue; s += pases.LastValue; t += tris.LastValue; c += sombras.LastValue; }
                var planos = GeometryUtility.CalculateFrustumPlanes(cam);
                var vis = Object.FindObjectsByType<Renderer>(FindObjectsInactive.Exclude)
                    .Where(r => r.enabled && r.isVisible && (cam.cullingMask & (1 << r.gameObject.layer)) != 0 && GeometryUtility.TestPlanesAABB(planos, r.bounds)).ToList();
                log.AppendLine($"\n== {n}: draw calls {d / N}, set pass {s / N}, triangulos {t / N}, proyectores de sombra {c / N}");
                log.AppendLine($"   renderers visibles {vis.Count}, submallas {vis.Sum(r => r.sharedMaterials.Length)}, en lote estatico {vis.Count(r => r.isPartOfStaticBatch)}, materiales {vis.SelectMany(r => r.sharedMaterials).Where(x => x != null).Distinct().Count()}");
                foreach (var g in vis.GroupBy(Grupo).OrderByDescending(g => g.Sum(r => r.sharedMaterials.Length)).Take(22))
                    log.AppendLine($"   {g.Sum(r => r.sharedMaterials.Length),4} submallas {g.Count(),4} renderers ({g.Count(r => r.isPartOfStaticBatch)} en lote)  {g.Key}");
            }
        }
        catch (System.Exception e) { log.AppendLine("ERROR: " + e); }
        finally
        {
            draws.Dispose(); pases.Dispose(); tris.Dispose(); sombras.Dispose();
            if (go != null) Object.Destroy(go);
            if (principal != null) principal.enabled = true;
            Directory.CreateDirectory("Logs");
            File.WriteAllText("Logs/draw_calls.txt", log.ToString());
            Debug.Log("[Draws] Logs/draw_calls.txt\n" + log);
            midiendo = false;
        }
    }

    // Primeros tres niveles de la jerarquia
    static string Grupo(Renderer r)
    {
        var l = new List<string>();
        for (var t = r.transform; t != null; t = t.parent) l.Insert(0, t.name);
        return string.Join("/", l.Take(3));
    }
}
#endif
