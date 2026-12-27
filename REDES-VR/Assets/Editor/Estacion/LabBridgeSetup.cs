// =============================================================================
// LabBridgeSetup.cs - REDES-VR
// Menu: REDES-VR > Anadir LabBridge (escena abierta)
// Crea (si falta) el objeto LabBridge y deja la configuracion de la maqueta actual:
//   devices:   SW1 -> sw1, R1 -> r1, R2 -> r2, SW2 -> sw2, RA1 -> ra1 (6.4), SRV1 -> srv1 (servicios), PC1..PC10 -> pc1..pc10
//   overrides: PCn/P01 -> pcn:nic1 (sin IP)
// Hito 6.4: se QUITAN las excepciones viejas SW1/P01 (10.0.0.1/24) y R1/P01 (10.0.0.2/24):
// switches y routers usan la regla P0n -> ethN y su IP la pone el emulador IOS (unica fuente).
// Idempotente.
// =============================================================================
#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class LabBridgeSetup
{
    public static void Menu()
    {
        Ensure();
        var scene = EditorSceneManager.GetActiveScene();
        EditorSceneManager.MarkSceneDirty(scene);
        if (!string.IsNullOrEmpty(scene.path)) EditorSceneManager.SaveScene(scene);
    }

    public static LabBridge Ensure()
    {
        var lb = Object.FindAnyObjectByType<LabBridge>(FindObjectsInactive.Include);
        if (lb == null)
        {
            var go = new GameObject("LabBridge");
            Undo.RegisterCreatedObjectUndo(go, "Crear LabBridge");
            lb = go.AddComponent<LabBridge>();
            Debug.Log("[REDES-VR] Objeto LabBridge creado.");
        }
        lb.gameObject.SetActive(true);
        lb.enabled = true;

        AddDevice(lb, "SW1", "sw1");
        AddDevice(lb, "R1", "r1");
        AddDevice(lb, "R2", "r2");
        AddDevice(lb, "SW2", "sw2");
        AddDevice(lb, "RA1", "ra1");                       // hito 6.4: router del rack del aula
        AddDevice(lb, "MLS1", "mls1");                     // switch capa 3 del rack del aula
        AddDevice(lb, "SRV1", "srv1");                     // servicios S1: SRV1/P01 -> srv1:eth1 (bridge_api lo pasa a nic1), sin IP
        for (int n = 1; n <= LabBridge.PcCount; n++)
        {
            AddDevice(lb, "PC" + n, "pc" + n);
            AddOverride(lb, "PC" + n, "P01", "pc" + n, "nic1", "");
        }

        lb.overrides.RemoveAll(o => o.deviceId == "SW1" && o.portName == "P02");   // atajo viejo sin router real
        // Hito 6.4: fuera las IPs fijas de SW1/P01 y R1/P01 (las pone ios_sim / ios_router)
        int quitadas = lb.overrides.RemoveAll(o => (o.deviceId == "SW1" || o.deviceId == "R1") && o.portName == "P01");
        if (quitadas > 0) Debug.Log("[REDES-VR] LabBridge: quitadas " + quitadas + " excepciones con IP fija (SW1/P01, R1/P01).");

        EditorUtility.SetDirty(lb);
        if (lb.timeoutSeconds < 25f) lb.timeoutSeconds = 25f;                // servicios S1: DHCP por relay tarda mas
        Debug.Log("[REDES-VR] LabBridge listo: SW1, R1, R2, SW2, RA1, MLS1, SRV1 y PC1..PC10 (PCn/P01 = pcn:nic1 sin IP).");
        return lb;
    }

    static void AddDevice(LabBridge lb, string id, string node)
    {
        foreach (var d in lb.devices) if (d.deviceId == id) { d.node = node; return; }
        lb.devices.Add(new LabBridge.DeviceMap { deviceId = id, node = node });
    }

    static void AddOverride(LabBridge lb, string id, string port, string node, string iface, string ip)
    {
        foreach (var o in lb.overrides)
            if (o.deviceId == id && o.portName == port) { o.node = node; o.iface = iface; o.ip = ip; return; }
        lb.overrides.Add(new LabBridge.PortOverride { deviceId = id, portName = port, node = node, iface = iface, ip = ip });
    }
}
#endif
