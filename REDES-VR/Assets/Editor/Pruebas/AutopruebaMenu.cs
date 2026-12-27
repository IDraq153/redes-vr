// Menu: REDES-VR > Pruebas > Autoprueba (en Play). Informe: Logs/autoprueba.txt
#if UNITY_EDITOR
using UnityEditor;

public static class AutopruebaMenu
{
    [MenuItem("REDES-VR/Pruebas/Autoprueba (en Play)", false, 200)]
    public static void Lanzar()
    {
        if (!EditorApplication.isPlaying)
        {
            EditorUtility.DisplayDialog("Autoprueba", "Pulsa Play y vuelve a elegir este menu.", "OK");
            return;
        }
        Autoprueba.Lanzar();
    }
}
#endif
