// =============================================================================
// AlmacenFuncion.cs  -  REDES-VR (hito 2): equipos agarrables, racks por U, guia y boton.
// Menu REDES-VR > Almacen > 4. Actualizar equipos y racks: pone la funcion sobre la sala YA montada
// (no reimporta modelos, no toca la combinacion ni la iluminacion). "1. Montar" tambien lo llama.
// Todo cuelga de /Almacen, asi que "2. Quitar" lo retira.
// =============================================================================
#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using Object = UnityEngine.Object;

public static partial class AlmacenBuilder
{
    const string Sw1 = "/DataCenter/Switch_Real_SW1_Grupo/Switch_Real_SW1";

    static readonly Dictionary<string, (string nombre, float masa, bool practica)> Fichas = new Dictionary<string, (string, float, bool)>
    {
        { "SW3",  ("Switch 24 puertos", 4f,   false) },
        { "SW4",  ("Switch 24 puertos", 4f,   false) },
        { "MLS2", ("Switch capa 3",     4.5f, false) },
        { "R3",   ("Router",            3.5f, false) },
        { "R4",   ("Router",            3.5f, false) },
        { "SRV2", ("Servidor 1U",       11f,  true)  },     // decision: solo en el rack de practica
    };

    static readonly (string id, string rack)[] RacksMontaje = { ("A2", "Rack_A2"), ("A3", "Rack_A3"), ("PRACTICA", "Rack_A4") };

    [MenuItem(Menu + "4. Actualizar equipos y racks", false, 403)]
    public static void Actualizar()
    {
        if (!Listo()) return;
        Empezar("Actualizar equipos y racks");
        var scene = EditorSceneManager.GetActiveScene();
        string respaldo = null;
        try
        {
            var estado = Estado();
            var raiz = RaizEscena();
            if (estado == null || !raiz.activeSelf) { Fallo("el almacen no esta montado (o /Almacen desactivado): usa 1. Montar"); Terminar(true); return; }
            respaldo = Respaldar();
            if (respaldo == null) { Terminar(true); return; }
            Funcion(raiz.transform, estado);
            if (fallos > 0) { Abortar(scene.path, respaldo); return; }
            EditorUtility.SetDirty(estado);
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            AssetDatabase.SaveAssets();
            Ok("escena guardada");
            VerificarFuncion();
        }
        catch (Exception e)
        {
            Fallo(e.ToString());
            if (respaldo != null) { Abortar(scene.path, respaldo); return; }
        }
        Terminar(true);
    }

    static void Funcion(Transform raiz, AlmacenEstado estado)
    {
        var sw1 = GameObject.Find(Sw1);
        var racks = Racks();
        var equipos = raiz.Find("Equipos");
        var estanteria = raiz.Find("Muebles/Estanteria");
        if (sw1 == null || racks == null || equipos == null || estanteria == null) { Fallo("faltan SW1, /DataCenter/Racks o /Almacen (Equipos, Estanteria)"); return; }

        // A3 U26: el ciego sigue en la escena (ya no se dibuja: se quito de la malla M3); apagarlo deja libre la U
        var dc = GameObject.Find("/M3_Orden/DC");
        if (dc != null && estado.combinadoM3 != null)
            foreach (var t in dc.GetComponentsInChildren<Transform>(true))
                if (t.name.StartsWith("M3_Ciego_1U") && Mathf.Abs(t.position.y - Yc(26)) < 0.01f && Mathf.Abs(t.position.z + 0.9f) < 0.01f)
                    Apagar(estado, t.gameObject);

        foreach (var n in new[] { "Racks", "BotonDevolver" })
        {
            var viejo = raiz.Find(n);
            if (viejo != null) Object.DestroyImmediate(viejo.gameObject);
        }

        foreach (var (id, _, _) in Equipos)
        {
            var t = equipos.Find(id);
            var sitio = AulaImportSetup.Find(estanteria, "Sitio_" + id);
            if (t == null || sitio == null) { Fallo("falta el equipo o su sitio: " + id); continue; }
            Equipar(t.gameObject, id, sitio.position);
        }
        Ok("6 equipos agarrables (Rigidbody, BoxCollider, XRGrabInteractable con posicion y giro, EquipoMontable)");

        PonerRacks(raiz, racks, sw1.transform);
        Boton(raiz);
        Energia(raiz, estado);
        var cables = new List<string>();
        AlmacenCables.Instalar(cables);                 // tablero de cables (se puede repetir)
        foreach (var l in cables)
            if (l.StartsWith("FALLO")) Fallo(l.Substring(5).Trim());
            else log.AppendLine(l);
    }

    static T Uno<T>(GameObject go) where T : Component
    {
        var c = go.GetComponent<T>();
        return c != null ? c : go.AddComponent<T>();
    }

    static void Equipar(GameObject go, string id, Vector3 sitio)
    {
        var ficha = Fichas[id];
        go.transform.SetPositionAndRotation(sitio, Quaternion.Euler(0f, 90f, 0f));
        Flags(go, 0);
        // los colisionadores del FBX (mallas no convexas) no sirven con Rigidbody: se usa una caja
        foreach (var c in go.GetComponentsInChildren<Collider>(true))
            if (c.gameObject != go && c.enabled) { c.enabled = false; Marcar(c); }

        var b = CajaLocal(go.transform);
        var caja = Uno<BoxCollider>(go);
        // 1 mm menos que la U: no roza con el vecino al entrar o salir
        var tam = b.size; tam.y = Mathf.Min(tam.y, RackLogica.U - 0.0015f);
        caja.center = new Vector3(b.center.x, 0f, b.center.z);
        caja.size = tam;

        var rb = Uno<Rigidbody>(go);
        rb.mass = ficha.masa;
        rb.useGravity = true;
        rb.isKinematic = false;
        rb.linearDamping = 0.2f;
        rb.angularDamping = 1f;
        rb.interpolation = RigidbodyInterpolation.Interpolate;
        rb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;

        var grab = Uno<XRGrabInteractable>(go);
        grab.movementType = XRBaseInteractable.MovementType.VelocityTracking;
        grab.selectMode = InteractableSelectMode.Multiple;
        grab.useDynamicAttach = true;
        grab.throwOnDetach = false;
        grab.trackPosition = true;                      // el modo PC lo lleva moviendo su "mano"
        grab.trackRotation = true;
        grab.trackScale = false;
        grab.attachEaseInTime = 0f;
        grab.forceGravityOnDetach = true;
        grab.colliders.Clear();
        grab.colliders.Add(caja);

        var e = Uno<EquipoMontable>(go);
        e.Configurar(id, ficha.nombre, 1, ficha.practica);
        e.fondo = -b.min.z;
        e.posCasa = sitio;
        e.rotCasa = go.transform.rotation;
        var hijos = go.GetComponentsInChildren<Transform>(true);
        e.puntosPuerto = hijos.Where(t => t.name.StartsWith("Socket_P")).OrderBy(t => t.name, StringComparer.Ordinal).ToArray();
        e.puntoConsola = hijos.FirstOrDefault(t => t.name == "Socket_CON");
        e.puntoCorriente = hijos.FirstOrDefault(t => t.name == "Socket_AC");
        e.leds = go.GetComponentsInChildren<Renderer>(true).Where(r => r.name.StartsWith("LED")).ToArray();
        Marcar(go.transform); Marcar(caja); Marcar(rb); Marcar(grab); Marcar(e);
    }

    // ------------------------------------------------------------------ racks
    static void PonerRacks(Transform raiz, Transform racks, Transform sw1)
    {
        var a1 = racks.Find("Rack_A1");
        Vector3 cara = a1.InverseTransformPoint(sw1.position);            // plano frontal de los equipos, como SW1
        Quaternion giro = Quaternion.Inverse(a1.rotation) * sw1.rotation;

        var g = Grupo(raiz, "Racks");
        g.gameObject.AddComponent<AlmacenArranque>();
        var guia = Guia(g, out Material verde, out Material rojo);

        foreach (var (id, nombre) in RacksMontaje)
        {
            var rack = racks.Find(nombre);
            if (rack == null) { Fallo("no existe " + nombre); continue; }
            var t = Grupo(g, id);
            t.SetPositionAndRotation(rack.TransformPoint(new Vector3(cara.x, 0f, cara.z)), rack.rotation * giro);
            var rm = t.gameObject.AddComponent<RackMontaje>();
            rm.Configurar(id);
            rm.totalU = TotalU(rack);
            rm.fijos = Ocupadas(t, raiz, rm.totalU);
            rm.guia = guia; rm.verde = verde; rm.rojo = rojo;
            EditorUtility.SetDirty(rm);
            Ok($"rack {id}: {rm.totalU} U, libres {Libres(rm.fijos, rm.totalU)}");
            log.AppendLine("         ocupadas: " + string.Join(", ", rm.fijos.OrderBy(f => f.u).Select(f => $"U{f.u}{(f.h > 1 ? "-" + (f.u + f.h - 1) : "")} {f.nombre}")));
        }
    }

    // U totales segun el alto de los rieles del rack (40 si no se encuentran).
    static int TotalU(Transform rack)
    {
        var riel = rack.Find("Riel_Izq");
        var mf = riel != null ? riel.GetComponent<MeshFilter>() : null;
        if (mf == null || mf.sharedMesh == null) { Aviso(rack.name + " sin Riel_Izq: se toman 40 U"); return 40; }
        int n = Mathf.FloorToInt((CajaMalla(mf.sharedMesh, riel).max.y - RackLogica.BaseY) / RackLogica.U + 0.2f);
        return Mathf.Clamp(n, 1, 45);
    }

    // Lo instalado se lee de la escena: toda malla activa de ancho 19" con la cara en el plano frontal del rack.
    // (Vale tambien lo combinado: el original sigue en la escena con el renderer apagado.)
    static List<BloqueU> Ocupadas(Transform marco, Transform raiz, int total)
    {
        var lista = new List<BloqueU>();
        var equipos = raiz.Find("Equipos");
        foreach (var f in Object.FindObjectsByType<MeshFilter>(FindObjectsInactive.Exclude))
        {
            var m = f.sharedMesh;
            if (m == null || f.transform.IsChildOf(equipos) || f.transform.root.name == "Combinado_Fijos" || f.name.Contains("Combinado")) continue;
            Vector3 min = default, max = default;
            bool hay = false;
            foreach (var c in Esquinas(m.bounds))
            {
                var p = marco.InverseTransformPoint(f.transform.TransformPoint(c));
                min = hay ? Vector3.Min(min, p) : p;
                max = hay ? Vector3.Max(max, p) : p;
                hay = true;
            }
            float ancho = max.x - min.x;
            if (ancho < 0.40f || ancho > 0.53f || Mathf.Abs(min.x + max.x) > 0.1f || max.y - min.y > 0.2f) continue;
            if (max.z < -0.04f || max.z > 0.06f) continue;
            if (!RackLogica.Rango(min.y, max.y, out int u, out int h) || u >= total || u + h <= 0) continue;
            var dueno = f.transform;
            while (dueno.parent != null && !(dueno.parent.name.StartsWith("Rack_") || dueno.parent.name.StartsWith("DC") || dueno.parent.name == "Racks" || dueno.parent.name == "Paneles_Ciegos"))
                dueno = dueno.parent;
            var b = new BloqueU(u, h, dueno.name);
            if (!lista.Any(x => x.u == b.u && x.h == b.h)) lista.Add(b);
        }
        // El UPS de 2U ya no tiene malla propia (esta fundido en el atlas de racks): queda su transform,
        // con el pivote en la cara frontal y a media altura.
        foreach (var t in Object.FindObjectsByType<Transform>(FindObjectsInactive.Exclude))
        {
            if (!t.name.StartsWith("UPS_Rack_2U")) continue;
            var p = marco.InverseTransformPoint(t.position);
            if (Mathf.Abs(p.x) > 0.05f || p.z < -0.04f || p.z > 0.06f) continue;
            if (RackLogica.Rango(p.y - RackLogica.U, p.y + RackLogica.U, out int u, out int h) && u >= 0 && u < total)
                lista.Add(new BloqueU(u, h, t.name));
        }
        return lista.OrderBy(x => x.u).ToList();
    }

    static string Libres(List<BloqueU> fijos, int total)
    {
        var tramos = new List<string>();
        int ini = -1;
        int tope = Math.Min(total, RackLogica.UMax + 1);
        for (int u = RackLogica.UMin; u <= tope; u++)
        {
            bool libre = u < tope && !fijos.Any(f => RackLogica.Solapan(u, 1, f.u, f.h));
            if (libre && ini < 0) ini = u;
            if (!libre && ini >= 0) { tramos.Add(ini == u - 1 ? "U" + ini : $"U{ini}-U{u - 1}"); ini = -1; }
        }
        return tramos.Count == 0 ? "ninguna" : string.Join(", ", tramos);
    }

    static Transform Guia(Transform padre, out Material verde, out Material rojo)
    {
        verde = Plano("Guia_Verde", new Color(0.1f, 1f, 0.25f));
        rojo = Plano("Guia_Roja", new Color(1f, 0.15f, 0.1f));
        var g = Grupo(padre, "Guia");
        for (int i = 0; i < 4; i++) Cubo(g, "Barra_" + i, Vector3.zero, Vector3.one * 0.004f, verde);
        var t = Texto(g, "Texto", "", 0.22f, new Vector2(0.5f, 0.04f));
        t.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);      // se lee desde delante del rack
        g.gameObject.SetActive(false);
        return g;
    }

    static Material Plano(string nombre, Color c)
    {
        string ruta = "Assets/Models/Materials/" + nombre + ".mat";
        var m = AssetDatabase.LoadAssetAtPath<Material>(ruta);
        if (m == null)
        {
            m = new Material(Shader.Find("Universal Render Pipeline/Unlit")) { name = nombre };
            m.SetColor("_BaseColor", c);
            AssetDatabase.CreateAsset(m, ruta);
        }
        return m;
    }

    static GameObject Cubo(Transform padre, string nombre, Vector3 pos, Vector3 escala, Material mat)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.name = nombre;
        go.transform.SetParent(padre, false);
        go.transform.localPosition = pos;
        go.transform.localScale = escala;
        Object.DestroyImmediate(go.GetComponent<Collider>());
        var r = go.GetComponent<MeshRenderer>();
        r.sharedMaterial = mat;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        r.receiveShadows = false;
        return go;
    }

    static TextMeshPro Texto(Transform padre, string nombre, string texto, float tam, Vector2 caja)
    {
        var go = new GameObject(nombre, typeof(TextMeshPro));
        go.transform.SetParent(padre, false);
        var t = go.GetComponent<TextMeshPro>();
        t.text = texto; t.fontSize = tam; t.alignment = TextAlignmentOptions.Center;
        t.color = Color.white; t.rectTransform.sizeDelta = caja;
        return t;
    }

    // Boton en la pared este del almacen, al sur de la puerta (la hoja se abre hacia el norte).
    static void Boton(Transform raiz)
    {
        var g = Grupo(raiz, "BotonDevolver");
        g.SetPositionAndRotation(new Vector3(-1.1f, 1.15f, -8.2f), Quaternion.Euler(0f, -90f, 0f));   // +Z hacia la sala
        Cubo(g, "Placa", new Vector3(0f, 0f, 0.008f), new Vector3(0.26f, 0.2f, 0.016f), Plano("Boton_Placa", new Color(0.16f, 0.18f, 0.22f)));
        var tapa = Cubo(g, "Tapa", new Vector3(0f, -0.035f, 0.028f), new Vector3(0.09f, 0.07f, 0.024f), Plano("Boton_Rojo", new Color(0.8f, 0.08f, 0.05f)));
        var t = Texto(g, "Rotulo", BotonDevolver.Normal, 0.22f, new Vector2(0.25f, 0.08f));
        t.transform.localPosition = new Vector3(0f, 0.05f, 0.018f);
        t.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);
        var caja = g.gameObject.AddComponent<BoxCollider>();
        caja.center = new Vector3(0f, 0f, 0.022f);
        caja.size = new Vector3(0.26f, 0.2f, 0.044f);
        g.gameObject.AddComponent<XRSimpleInteractable>();
        var boton = g.gameObject.AddComponent<BotonDevolver>();
        boton.texto = t; boton.tapa = tapa.transform;
        Ok("boton 'Devolver todo al almacen' en la pared este, junto a la puerta");
    }

    // ------------------------------------------------------------------ comprobacion (solo lectura)
    static void VerificarFuncion()
    {
        var raiz = RaizEscena().transform;
        var g = raiz.Find("Racks");
        if (g == null) { Aviso("equipos y racks sin funcion: usa 4. Actualizar equipos y racks"); return; }
        foreach (var (id, _, _) in Equipos)
        {
            var t = raiz.Find("Equipos/" + id);
            var e = t != null ? t.GetComponent<EquipoMontable>() : null;
            if (e == null || t.GetComponent<Rigidbody>() == null || t.GetComponent<XRGrabInteractable>() == null) Fallo(id + " sin EquipoMontable / Rigidbody / agarre");
            else Ok($"{id}: agarrable, {e.puntosPuerto.Length} puertos previstos, fondo {e.fondo:0.00} m");
            if (AulaImportSetup.Find(raiz.Find("Muebles/Estanteria"), "Sitio_" + id) == null) Fallo("falta /Almacen/Muebles/Estanteria/Sitio_" + id);
        }
        foreach (var (id, _) in RacksMontaje)
        {
            var t = g.Find(id);
            var r = t != null ? t.GetComponent<RackMontaje>() : null;
            if (r == null || r.guia == null) Fallo("rack " + id + " sin RackMontaje o sin guia");
            else Ok($"rack {id}: libres {Libres(r.fijos, r.totalU)}");
        }
        VerificarEnergia(raiz);
    }
}
#endif
