// =============================================================================
// AulaRouterBuilder.cs  -  REDES-VR (Fase 6, hito 6.4)
// Lo llama AulaBuilder ("REDES-VR > Montar aula (escena abierta)", paso 3b) justo despues de
// colocar SW2. Como AulaBuilder borra y recrea Aula_Lab, es idempotente.
//
//   Rack_Aula/Router_RA1/Router_1U   Router_1U.fbx reutilizado (el mismo modelo que R1 del data
//                              center), frente hacia el frente del rack, alineado con SW2 y con su
//                              cara superior 2 mm por debajo de la inferior de SW2 (la altura sale de
//                              las medidas reales de las mallas, no de un numero a mano).
//   Puertos                    SwitchSetup.SetupPorts(router, "RA1"): RA1/P01..P04 (+ LED_P0n) y
//                              RA1/CON. LabBridge: RA1 -> ra1, P0n -> ra1:ethN = Gi0/(n-1).
//                              bridge_api.py traduce ethN -> nicN (cable) + bridge ethN persistente.
//   Router_RA1/Router_Colision BoxCollider del cuerpo (sin los 12 mm del frente), en su propio
//                              contenedor para no pisar el Switch_Colision de SW2.
// Consola: RA1/CON con el cable celeste Consola_PC01 de la laptop PC01 (LaptopConsoleLink ya es
// generico: CON del equipo -> nodo segun LabBridge.devices, aqui "ra1").
// Inspector (si se monta a mano): PortSocket de cada Socket_* con deviceId = RA1.
// =============================================================================
#if UNITY_EDITOR
using System.Text;
using UnityEditor;
using UnityEngine;

public static class AulaRouterBuilder
{
    const string ModelPath = "Assets/Models/Router_1U.fbx";
    public const string HolderName = "Router_RA1";
    public const string DeviceId = "RA1";
    const float Gap = 0.002f;              // separacion vertical con SW2

    public static Transform Setup(Transform rackGroup, GameObject sw, Vector3 rackFront, Vector3 swFrontPoint,
                                  StringBuilder log)
    {
        log.AppendLine("--- 6.4 Router RA1 en el rack del aula ---");
        var model = AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath);
        if (model == null || sw == null)
        {
            log.AppendLine("FALTA " + ModelPath + " o Switch_SW2: no se monta RA1.");
            return null;
        }

        var holder = new GameObject(HolderName).transform;
        holder.SetParent(rackGroup, false);
        var router = (GameObject)PrefabUtility.InstantiatePrefab(model);
        router.name = "Router_1U";
        router.transform.SetParent(holder, false);

        // Mismo plano frontal que SW2; luego se baja hasta quedar debajo de SW2.
        SwitchSetup.OrientAndPlace(router, rackFront, swFrontPoint);
        Bounds swB = SwitchSetup.RenderBounds(sw);
        Bounds rB = SwitchSetup.RenderBounds(router);
        float dy = (swB.min.y - Gap) - rB.max.y;
        router.transform.position += Vector3.up * dy;
        rB = SwitchSetup.RenderBounds(router);

        SwitchSetup.SetupPorts(router, DeviceId);
        SwitchSetup.AddBodyCollider(router, holder, rackFront);
        var col = holder.Find("Switch_Colision");
        if (col != null) col.name = "Router_Colision";

        int ports = 0;
        PortSocket con = null;
        foreach (var p in router.GetComponentsInChildren<PortSocket>(true))
        {
            ports++;
            if (p.portName == "CON") con = p;
        }
        log.AppendLine($"RA1: Router_1U frente {V(swFrontPoint + Vector3.up * dy)}, alto {rB.size.y * 1000f:0.0} mm, " +
                       $"techo {V(new Vector3(0, rB.max.y, 0))} bajo SW2 (piso {swB.min.y:0.000}); base a {rB.min.y:0.000} m.");
        log.AppendLine($"RA1: {ports} puertos (deviceId {DeviceId})" +
                       (con != null ? $", CON en {V(con.transform.position)}" : ", AVISO: sin Socket_CON") +
                       ". Troncal: patch cord naranja Aula_RK05 SW2/P24 <-> RA1/P01.");
        if (ports < 5) log.AppendLine("AVISO: Router_1U deberia tener Socket_P01..P04 y Socket_CON.");
        return holder;
    }

    static string V(Vector3 v) => $"({v.x:0.000}; {v.y:0.000}; {v.z:0.000})";
}
#endif
