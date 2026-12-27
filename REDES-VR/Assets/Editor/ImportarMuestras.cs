// =============================================================================
// ImportarMuestras.cs - REDES-VR
// La muestra "HandVisualizer" del paquete XR Hands no viene en el repositorio
// (su licencia no permite publicar el codigo fuente). Este script la importa al
// abrir el proyecto si falta. Menu: REDES-VR > Importar muestra de manos.
// Los prefabs de manos de XR Interaction Toolkit la referencian por GUID; la
// muestra trae sus propios .meta dentro del paquete.
// =============================================================================
#if UNITY_EDITOR
using System;
using System.IO;
using UnityEditor;
using UnityEditor.PackageManager.UI;
using UnityEngine;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

[InitializeOnLoad]
public static class ImportarMuestras
{
    const string Paquete = "com.unity.xr.hands";
    const string Muestra = "HandVisualizer";
    const string CarpetaMuestras = "Assets/Samples/XR Hands";
    const string ClaveSesion = "REDESVR.MuestraManos.Intentada";

    static ImportarMuestras()
    {
        // Un solo intento automatico por sesion del editor.
        if (!SessionState.GetBool(ClaveSesion, false))
            EditorApplication.delayCall += ImportarAlAbrir;
    }

    static void ImportarAlAbrir()
    {
        if (EditorApplication.isCompiling || EditorApplication.isUpdating)
        {
            EditorApplication.delayCall += ImportarAlAbrir;
            return;
        }
        if (EditorApplication.isPlayingOrWillChangePlaymode) return;

        SessionState.SetBool(ClaveSesion, true);
        if (!YaImportada()) Importar();
    }

    [MenuItem("REDES-VR/Importar muestra de manos")]
    static void ImportarDesdeMenu()
    {
        if (YaImportada())
        {
            Debug.Log("[REDES-VR] La muestra de manos ya esta en " + CarpetaMuestras +
                      ". Para reinstalarla, borra esa carpeta y repite.");
            return;
        }
        Importar();
    }

    // Vale cualquier version ya presente: dos copias tendrian GUID y ensamblado repetidos.
    static bool YaImportada()
    {
        if (!Directory.Exists(CarpetaMuestras)) return false;
        foreach (string version in Directory.GetDirectories(CarpetaMuestras))
            if (Directory.Exists(Path.Combine(version, Muestra))) return true;
        return false;
    }

    static void Importar()
    {
        const string ayuda = " Usa el menu REDES-VR > Importar muestra de manos, o Window > Package Manager > XR Hands > Samples > HandVisualizer > Import.";
        try
        {
            PackageInfo info = PackageInfo.FindForAssetPath("Packages/" + Paquete);
            if (info == null)
            {
                Debug.LogWarning("[REDES-VR] El paquete XR Hands aun no esta instalado." + ayuda);
                return;
            }

            foreach (Sample muestra in Sample.FindByPackage(Paquete, info.version))
            {
                if (muestra.displayName != Muestra) continue;

                if (muestra.Import(Sample.ImportOptions.OverridePreviousImports))
                    Debug.Log("[REDES-VR] Se importo la muestra de manos (XR Hands " + info.version +
                              "). Si las manos aparecen vacias, vuelve a abrir la escena DataCenter.");
                else
                    Debug.LogWarning("[REDES-VR] No se pudo importar la muestra de manos." + ayuda);
                return;
            }

            Debug.LogWarning("[REDES-VR] XR Hands " + info.version + " no ofrece la muestra " + Muestra + "." + ayuda);
        }
        catch (Exception e)
        {
            Debug.LogWarning("[REDES-VR] Error al importar la muestra de manos: " + e.Message + "." + ayuda);
        }
    }
}
#endif
