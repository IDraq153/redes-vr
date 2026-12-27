// =============================================================================
// AulaModelPostprocessor.cs  -  REDES-VR (Editor, hito 5.3)
// Se ejecuta solo al (re)importar los FBX del aula. En cada objeto *_Colision:
//   - quita MeshRenderer y MeshFilter (no se dibuja),
//   - pone un MeshCollider con su malla (convexo en el conector RJ45, que lleva Rigidbody).
// No toca Switch_1U, Router_1U ni Terminal_Consola (los usa DataCenter tal como estan).
// =============================================================================
#if UNITY_EDITOR
using System.IO;
using UnityEditor;
using UnityEngine;

public class AulaModelPostprocessor : AssetPostprocessor
{
    // FBX del aula (nombre sin extension) que reciben este tratamiento.
    public static readonly string[] AulaModels =
    {
        "Aula", "Pasillo", "Mesa_Aula", "Laptop", "Silla_Aula", "Raton", "Patch_Panel",
        "Organizador_1U", "Cables_Aula", "Conector_RJ45", "Cable_Tramo",
        "Servidor_1U", "Servidor_2U", "Teclado_Carcasa",
        // Rediseno del DC (paso 1 Blender, 2026-11-29)
        "Rack_Cerrado", "Pantalla_Monitoreo", "Panel_Ciego_1U", "Panel_Ciego_2U"
    };

    public static bool IsAulaModel(string assetPath)
    {
        if (!assetPath.StartsWith("Assets/Models/")) return false;
        string n = Path.GetFileNameWithoutExtension(assetPath);
        return System.Array.IndexOf(AulaModels, n) >= 0;
    }

    void OnPostprocessModel(GameObject root)
    {
        if (!IsAulaModel(assetPath)) return;
        bool convex = Path.GetFileNameWithoutExtension(assetPath) == "Conector_RJ45";

        foreach (var t in root.GetComponentsInChildren<Transform>(true))
        {
            if (!t.name.EndsWith("_Colision")) continue;
            var mf = t.GetComponent<MeshFilter>();
            if (mf == null || mf.sharedMesh == null) continue;

            var mesh = mf.sharedMesh;
            var mr = t.GetComponent<MeshRenderer>();
            if (mr != null) Object.DestroyImmediate(mr);
            Object.DestroyImmediate(mf);

            var mc = t.GetComponent<MeshCollider>();
            if (mc == null) mc = t.gameObject.AddComponent<MeshCollider>();
            mc.sharedMesh = mesh;
            mc.convex = convex;
        }
    }
}
#endif
