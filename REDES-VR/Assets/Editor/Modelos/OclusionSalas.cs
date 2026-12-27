// OclusionSalas.cs - REDES-VR. Menu REDES-VR > Modelos > Oclusion de salas > 1. Calcular / 2. Quitar
// Las paredes opacas tapan equipos y muebles. La cascara (techo, paredes, pisos, luces) nunca se oculta:
// sus piezas son casi coplanares y parpadeaban. NO hornea luces ni cambia mallas o materiales.
// Respaldo (1.a vez): Scenes/Respaldo/DataCenter_pre-oclusion.unity. Informe: Logs/oclusion.txt
#if UNITY_EDITOR
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class OclusionSalas
{
    const string Menu = "REDES-VR/Modelos/Oclusion de salas/";
    const string Respaldo = "Assets/Scenes/Respaldo/DataCenter_pre-oclusion.unity";
    // Cascara de las salas: parte del nombre de renderers estaticos que nunca deben desaparecer
    static readonly string[] Cascara = { "Techo", "Plenum", "Lamas", "Lumin", "Panel_Luz", "Luz", "Pared", "Piso", "Suelo", "Umbral",
        "Marcos", "Marco_DC", "Marco_Aula", "Ventanal", "Cerramiento", "Realismo_Sala", "Bandejas", "Zocalo", "Columna", "Pasillo_" };
    const float AlturaTecho = 2.2f;

    static bool Listo()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) { EditorUtility.DisplayDialog("Oclusion", "Deten el Play primero.", "OK"); return false; }
        if (!EditorSceneManager.GetActiveScene().path.EndsWith("DataCenter.unity")) { EditorUtility.DisplayDialog("Oclusion", "Abre Assets/Scenes/DataCenter.unity.", "OK"); return false; }
        return true;
    }

    static bool Opaco(Material m)
        => m != null && m.renderQueue < 2450 && !m.IsKeywordEnabled("_ALPHATEST_ON") && !m.IsKeywordEnabled("_SURFACE_TYPE_TRANSPARENT");

    static bool Cuelga(Transform t, string prefijo)
    {
        for (; t != null; t = t.parent)
            if (t.name.StartsWith(prefijo, System.StringComparison.Ordinal)) return true;
        return false;
    }

    // Los racks tienen piezas llamadas "Techo": no son cascara y si se pueden ocultar
    static bool EsCascara(Renderer r)
        => r.bounds.min.y > AlturaTecho
        || (!Cuelga(r.transform.parent, "Rack") && Cascara.Any(x => r.name.IndexOf(x, System.StringComparison.OrdinalIgnoreCase) >= 0));

    static bool EsParedQueTapa(string nombre)
        => nombre.StartsWith("Pared_", System.StringComparison.Ordinal) || nombre == "Aula_Paredes" || nombre == "Pasillo_Paredes"
           || nombre == "PasilloH_Paredes" || nombre == "Sala_Paredes";   // almacen

    static void Ocultable(Renderer r, bool valor)
    {
        if (r.allowOcclusionWhenDynamic == valor) return;
        r.allowOcclusionWhenDynamic = valor;
        EditorUtility.SetDirty(r);
        if (PrefabUtility.IsPartOfPrefabInstance(r)) PrefabUtility.RecordPrefabInstancePropertyModifications(r);
    }

    [MenuItem(Menu + "1. Calcular", false, 250)]
    public static void Calcular()
    {
        if (!Listo()) return;
        var scene = EditorSceneManager.GetActiveScene();
        var log = new StringBuilder("Oclusion de salas  " + System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\n");
        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(Respaldo) == null)
        {
            if (!AssetDatabase.IsValidFolder("Assets/Scenes/Respaldo")) AssetDatabase.CreateFolder("Assets/Scenes", "Respaldo");
            EditorSceneManager.SaveScene(scene);
            AssetDatabase.CopyAsset(scene.path, Respaldo);
            log.AppendLine("Respaldo: " + Respaldo);
        }

        int tapan = 0, cascara = 0, ocultables = 0, techoDinamico = 0;
        foreach (var r in Object.FindObjectsByType<Renderer>(FindObjectsInactive.Exclude))
        {
            var go = r.gameObject;
            var f = GameObjectUtility.GetStaticEditorFlags(go);
            if (!(r is MeshRenderer) || (f & StaticEditorFlags.BatchingStatic) == 0)
            {
                // No estaticos del techo o del cerramiento (vidrios): tampoco se ocultan (el XR Origin no se toca)
                if (EsCascara(r) && !Cuelga(r.transform, "XR Origin")) { Ocultable(r, false); techoDinamico++; }
                continue;
            }
            if (!r.enabled) continue;
            var n = f & ~(StaticEditorFlags.OccluderStatic | StaticEditorFlags.OccludeeStatic);
            if (EsCascara(r)) { Ocultable(r, false); cascara++; }
            else { n |= StaticEditorFlags.OccludeeStatic; Ocultable(r, true); ocultables++; }
            if (EsParedQueTapa(go.name))
            {
                if (r.sharedMaterials.Length > 0 && r.sharedMaterials.All(Opaco))
                {
                    n |= StaticEditorFlags.OccluderStatic; tapan++; log.AppendLine($"  tapa: {go.name}  {r.bounds.size}");
                }
                else log.AppendLine($"  AVISO pared que NO tapa (material no opaco): {go.name}  {r.bounds.size}");
            }
            if (n != f)
            {
                GameObjectUtility.SetStaticEditorFlags(go, n);
                EditorUtility.SetDirty(go);
                if (PrefabUtility.IsPartOfPrefabInstance(go)) PrefabUtility.RecordPrefabInstancePropertyModifications(go);
            }
        }
        StaticOcclusionCulling.smallestOccluder = 0.5f;
        StaticOcclusionCulling.smallestHole = 0.1f;
        StaticOcclusionCulling.backfaceThreshold = 100f;
        bool ok = StaticOcclusionCulling.Compute();
        log.AppendLine($"Tapan: {tapan}; cascara (nunca se oculta): {cascara}; ocultables: {ocultables}; no estaticos protegidos: {techoDinamico}; calculo {(ok ? "OK" : "FALLO")}; datos {StaticOcclusionCulling.umbraDataSize} bytes");
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        Escribir(log);
    }

    [MenuItem(Menu + "2. Quitar", false, 251)]
    public static void Quitar()
    {
        if (!Listo()) return;
        StaticOcclusionCulling.Clear();
        foreach (var r in Object.FindObjectsByType<Renderer>(FindObjectsInactive.Include))
            if (!Cuelga(r.transform, "XR Origin")) Ocultable(r, true);
        var scene = EditorSceneManager.GetActiveScene();
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        Escribir(new StringBuilder("Oclusion quitada: se vuelve a dibujar todo.\n"));
    }

    static void Escribir(StringBuilder log)
    {
        Directory.CreateDirectory("Logs");
        File.WriteAllText("Logs/oclusion.txt", log.ToString());
        Debug.Log("[Oclusion] " + log);
    }
}
#endif
