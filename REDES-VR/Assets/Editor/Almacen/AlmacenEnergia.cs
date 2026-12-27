// =============================================================================
// AlmacenEnergia.cs  -  REDES-VR (hito 3): puertos, tomas de corriente e interruptor.
// Lo llama AlmacenFuncion (menu REDES-VR > Almacen > 4. Actualizar equipos y racks y "1. Montar").
// Se puede repetir. Todo cuelga de /Almacen, asi que "2. Quitar" lo retira. Los cables de consola de
// T1/T2 no se tocan (el largo de 10 m lo da el tablero).
// Puertos con el mismo metodo que SwitchSetup.SetupPorts (trigger + SmartSocketInteractor + Attach
// con +Z hacia dentro + PortSocket); no se llama a aquel porque tomaria Socket_AC como puerto.
// =============================================================================
#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using Object = UnityEngine.Object;

public static partial class AlmacenBuilder
{
    const float RadioToma = 0.025f;

    static void Energia(Transform raiz, AlmacenEstado estado)
    {
        var on = AssetDatabase.LoadAssetAtPath<Material>("Assets/ConectorTest/Materials/LED_On.mat")
                 ?? SwitchSetup.Emissive("LED_On", new Color(0.1f, 1f, 0.2f), 3f);
        var off = AssetDatabase.LoadAssetAtPath<Material>("Assets/ConectorTest/Materials/LED_Off.mat")
                  ?? SwitchSetup.Mat("LED_Off", new Color(0.05f, 0.06f, 0.05f), 0f, 0.2f);

        int puertos = 0, ledsEquipos = 0;
        foreach (var (id, _, _) in Equipos)
        {
            var t = raiz.Find("Equipos/" + id);
            if (t == null) { Fallo("energia: falta " + id); continue; }
            var lista = PuertosDe(t, id, on, off);
            puertos += lista.Count;

            var ac = AulaImportSetup.Find(t, "Socket_AC");
            var modulo = t.Find("Modulo_Energia");
            var palanca = AulaImportSetup.Find(t, "ME_Interruptor");
            if (ac == null || modulo == null || palanca == null) { Fallo(id + " sin Socket_AC / ME_Interruptor"); continue; }
            var equipo = t.GetComponent<EquipoMontable>();
            var toma = Toma(ac, t.forward, false, 0, equipo);
            var boton = BotonInterruptor(t, palanca);

            var en = Uno<EnergiaEquipo>(t.gameObject);
            en.toma = toma;
            en.boton = boton;
            en.palanca = palanca;
            en.ledModulo = Pieza(t, "LED_PWR_ME");
            en.ledPwr = Pieza(t, "LED_PWR");
            en.ledSys = Pieza(t, "LED_SYS");
            en.puertos = lista.ToArray();
            en.ledOn = on; en.ledOff = off;
            var activos = lista.Select(p => p.gameObject).ToList();
            activos.Add(ac.gameObject);
            activos.Add(boton.gameObject);
            en.alMontar = activos.ToArray();
            foreach (var g in activos) { g.SetActive(false); Marcar(g); }

            // En el estante no hay corriente: ningun LED se dibuja
            foreach (var r in t.GetComponentsInChildren<Renderer>(true))
                if (r.name.StartsWith("LED")) { r.enabled = false; Marcar(r); ledsEquipos++; }
            Marcar(en);
        }
        Ok($"{puertos} puertos, 6 tomas de equipo, 6 interruptores (activos solo con el equipo montado)");
        Ok($"draw calls (en papel): {ledsEquipos} renderers de LED no se dibujan en el estante; encendido dibuja PWR, SYS, modulo y solo los puertos con cable");

        Pdu(raiz);

        var lb = Object.FindAnyObjectByType<LabBridge>();
        if (lb == null) Fallo("no hay LabBridge en la escena");
        else
        {
            if (lb.statusPollSeconds <= 0f) { lb.statusPollSeconds = 3f; EditorUtility.SetDirty(lb); Aviso("LabBridge.statusPollSeconds era 0: se pone 3 (si no, el enlace no sube al encender)"); }
            else Ok($"LabBridge.statusPollSeconds = {lb.statusPollSeconds:0.#} (SW3, SW4, MLS2, R3, R4, SRV2 se anaden en Play; la lista de la escena no cambia)");
        }
    }

    static Renderer Pieza(Transform t, string nombre)
    {
        var x = AulaImportSetup.Find(t, nombre);
        return x != null ? x.GetComponent<Renderer>() : null;
    }

    static Transform Enganche(Transform punto, Vector3 frente, float radio)
    {
        var col = Uno<SphereCollider>(punto.gameObject);
        col.isTrigger = true;
        col.radius = radio / Mathf.Max(0.0001f, punto.lossyScale.x);
        col.enabled = true;                         // AlmacenFuncion apaga los colisionadores hijos
        var a = punto.Find("Attach");
        if (a == null) { a = new GameObject("Attach").transform; a.SetParent(punto, false); }
        a.position = punto.position;
        a.rotation = Quaternion.LookRotation(-frente, Vector3.up);        // +Z hacia dentro
        Marcar(col); Marcar(a);
        return a;
    }

    static List<PortSocket> PuertosDe(Transform t, string id, Material on, Material off)
    {
        var lista = new List<PortSocket>();
        foreach (var s in t.GetComponentsInChildren<Transform>(true).Where(x => x.name.StartsWith("Socket_") && x.name != "Socket_AC")
                           .OrderBy(x => x.name, StringComparer.Ordinal).ToList())
        {
            string puerto = s.name.Substring("Socket_".Length);
            // srv2 solo tiene eth1 (P01): el segundo RJ45 del frente, sin uso, es su consola (como SRV1/CON)
            bool consolaSrv = id == "SRV2" && puerto == "P02";
            if (consolaSrv) puerto = "CON";
            if (id == "MLS2" && (puerto == "SFP3" || puerto == "SFP4")) continue;   // 3560: como MLS1
            var go = s.gameObject;
            var attach = Enganche(s, t.forward, SwitchSetup.SocketRadius);
            var xs = SwitchSetup.EnsureSmartSocket(go);
            xs.attachTransform = attach;
            xs.showInteractableHoverMeshes = false;
            var ps = Uno<PortSocket>(go);
            ps.portName = puerto;
            ps.deviceId = id;
            ps.ledOn = on; ps.ledOff = off;
            ps.led = Pieza(t, "LED_" + puerto);                  // CON: sin LED
            if (consolaSrv) RotuloConsola(t, s);
            Marcar(xs); Marcar(ps);
            lista.Add(ps);
        }
        return lista;
    }

    // Debajo del puerto, mirando hacia el frente del equipo.
    static void RotuloConsola(Transform t, Transform socket)
    {
        var viejo = t.Find("Rotulo_CONSOLA");
        if (viejo != null) Object.DestroyImmediate(viejo.gameObject);
        var r = Texto(t, "Rotulo_CONSOLA", "CONSOLA", 0.045f, new Vector2(0.03f, 0.007f));
        r.transform.localPosition = t.InverseTransformPoint(socket.position) + new Vector3(0f, -0.0085f, 0.0015f);
        r.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);       // TMP se lee mirando hacia su +Z
        Marcar(r);
    }

    static TomaCorriente Toma(Transform punto, Vector3 frente, bool pdu, int n, EquipoMontable equipo)
    {
        var attach = Enganche(punto, frente, RadioToma);
        var s = Uno<TomaSocket>(punto.gameObject);
        s.attachTransform = attach;
        s.showInteractableHoverMeshes = false;
        var toma = Uno<TomaCorriente>(punto.gameObject);
        toma.Configurar(pdu, n, equipo);
        Marcar(s); Marcar(toma);
        return toma;
    }

    // Boton sobre la palanca: sobresale de la caja del equipo para que rayo, clic y mano le den antes.
    static XRSimpleInteractable BotonInterruptor(Transform t, Transform palanca)
    {
        var viejo = t.Find("Interruptor_Boton");
        if (viejo != null) Object.DestroyImmediate(viejo.gameObject);
        var b = CajaLocal(palanca);
        Vector3 centro = t.InverseTransformPoint(palanca.TransformPoint(b.center));
        var caja = t.GetComponent<BoxCollider>();
        float frente = caja.center.z + caja.size.z * 0.5f + 0.006f, fondo = centro.z - 0.004f;
        var go = new GameObject("Interruptor_Boton");
        go.transform.SetParent(t, false);
        // zona ancha y corrida 5,5 mm hacia el lado contrario del enchufe C13
        float lado = centro.x >= t.InverseTransformPoint(AulaImportSetup.Find(t, "Socket_AC").position).x ? 1f : -1f;
        go.transform.localPosition = new Vector3(centro.x + lado * 0.0055f, centro.y, (frente + fondo) * 0.5f);
        var col = go.AddComponent<BoxCollider>();
        col.size = new Vector3(0.022f, 0.016f, frente - fondo);
        var s = go.AddComponent<XRSimpleInteractable>();
        s.colliders.Clear();
        s.colliders.Add(col);
        return s;
    }

    static void Pdu(Transform raiz)
    {
        var pdu = raiz.Find("DC_Practica/PDU_Practica");
        if (pdu == null) { Fallo("falta /Almacen/DC_Practica/PDU_Practica"); return; }
        int n = 0;
        for (int i = 1; i <= 8; i++)
        {
            var s = AulaImportSetup.Find(pdu, "Socket_PDU_0" + i);
            if (s == null) { Fallo("PDU sin Socket_PDU_0" + i); continue; }
            Toma(s, pdu.forward, true, i, null);
            n++;
        }
        Ok($"PDU del rack de practica: {n} tomas");
    }

    static void VerificarEnergia(Transform raiz)
    {
        foreach (var (id, _, _) in Equipos)
        {
            var t = raiz.Find("Equipos/" + id);
            var en = t != null ? t.GetComponent<EnergiaEquipo>() : null;
            if (en == null || en.toma == null || en.boton == null || en.palanca == null) { Fallo(id + " sin energia completa"); continue; }
            var malos = en.puertos.Where(p => p == null || p.deviceId != id || p.GetComponent<SmartSocketInteractor>() == null ||
                                              Vector3.Angle(p.transform.Find("Attach").forward, -t.forward) > 1f).Count();
            int esperados = id == "SRV2" ? 2 : id.StartsWith("R") ? 5 : id == "MLS2" ? 27 : 29;
            if (malos > 0 || en.puertos.Length != esperados) Fallo($"{id}: {en.puertos.Length}/{esperados} puertos, {malos} mal");
            else Ok($"{id}: {en.puertos.Length} puertos ({string.Join(" ", en.puertos.Select(p => p.portName))})");
        }
        int pdu = raiz.GetComponentsInChildren<TomaCorriente>(true).Count(x => x.EsPdu);
        if (pdu != 8) Fallo($"PDU: {pdu}/8 tomas");
    }
}
#endif
