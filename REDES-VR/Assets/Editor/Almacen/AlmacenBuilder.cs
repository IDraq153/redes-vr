// =============================================================================
// AlmacenBuilder.cs  -  REDES-VR (hito 1 del almacen: sala montada, visible y transitable)
// Menus (DataCenter.unity abierta, Play apagado):
//   REDES-VR > Almacen > 1. Montar    idempotente; respaldo con fecha antes de tocar la escena
//   REDES-VR > Almacen > 2. Quitar    deja la escena como estaba
//   REDES-VR > Almacen > 3. Informe   solo lectura
// Informe: Logs/almacen.txt (OK / AVISO / FALLO por paso). Raiz creada: /Almacen.
// Agarre, racks y boton: AlmacenFuncion.cs. Puertos, corriente y consola (hito 3): AlmacenEnergia.cs.
// Nada que configurar a mano en el Inspector: el menu pone componentes, colliders y flags.
// =============================================================================
#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using Object = UnityEngine.Object;

public static partial class AlmacenBuilder
{
    public const string Raiz = "Almacen";
    public const string AnclaProvisional = "Ancla_Probes_Provisional";
    const string Menu = "REDES-VR/Almacen/";
    const string LogPath = "Logs/almacen.txt";
    const string Dir = AlmacenImportacion.Carpeta;
    const string M = "Assets/Models/";
    const string CrashCart = "Assets/Models/Realismo/Crash_Cart.fbx";
    const string EtiquetaSrv2 = "Assets/Models/Generados/Etiqueta_SRV2.asset";   // celda "SRV2" del atlas (la crea DC Rediseno)
    const string Organizador = "Assets/Models/M3/M3_Organizador_1U.fbx";
    const string MallaM3Sin = "Assets/Models/Generados/Almacen_M3_DC.asset";
    const float U = 0.04445f, CaraRack = -0.674f, RackZ = -0.3f, PuertaZ = -7.4f, Asoma = 0.08f;
    const StaticEditorFlags Fijo = StaticEditorFlags.BatchingStatic | StaticEditorFlags.ContributeGI |
                                   StaticEditorFlags.ReflectionProbeStatic | StaticEditorFlags.OccludeeStatic;

    // FBX del contrato -> nombres obligatorios
    static readonly Dictionary<string, string[]> Contrato = new Dictionary<string, string[]>
    {
        { "Sala_Almacen", new[] { "Sala_Paredes", "Sala_Techo", "Sala_Piso", "Sala_Zocalo", "Sala_Luminarias", "Sala_Colision" } },
        { "Pasillo_ConHueco", new[] { "PasilloH_Paredes", "PasilloH_Colision" } },
        { "Puerta_Almacen", new[] { "Hoja", "Marco", "Riel", "Hoja_Colision" } },
        { "Estanteria_Almacen", new[] { "Estructura", "Baldas", "Sitio_SW3", "Sitio_SW4", "Sitio_MLS2", "Sitio_R3", "Sitio_R4", "Sitio_SRV2",
                                        "Etiqueta_SW3", "Etiqueta_SW4", "Etiqueta_MLS2", "Etiqueta_R3", "Etiqueta_R4", "Etiqueta_SRV2", "Estanteria_Colision" } },
        { "Tablero_Cables", new[] { "Panel", "Gancho_RedCorto", "Gancho_RedLargo", "Gancho_Troncal", "Gancho_Consola", "Gancho_Corriente", "Etiquetas", "Tablero_Colision" } },
        { "Mesa_Almacen", new[] { "Mesa", "Mesa_Colision" } },
        { "PDU_1U", new[] { "PDU_Cuerpo", "Socket_PDU_01", "Socket_PDU_02", "Socket_PDU_03", "Socket_PDU_04", "Socket_PDU_05", "Socket_PDU_06",
                            "Socket_PDU_07", "Socket_PDU_08", "LED_PDU", "PDU_Colision" } },
        { "Conector_Corriente", new[] { "ConC_Equipo", "ConC_PDU" } },                 // hito 2: solo se importa
        { "Modulo_Energia", new[] { "ME_Cuerpo", "ME_Interruptor", "Socket_AC", "LED_PWR_ME" } },   // hito 2
        { "Letrero_Almacen", new[] { "Letrero" } },
    };

    static readonly (string id, string fbx, Vector3 cara)[] Equipos =
    {
        ("SW3",  "Switch_1U",    new Vector3(-4.12f, 1.222f, -10.625f)),
        ("SW4",  "Switch_1U",    new Vector3(-4.12f, 0.822f, -10.625f)),
        ("MLS2", "Switch_L3_1U", new Vector3(-4.12f, 1.222f,  -9.975f)),
        ("R3",   "Router_1U",    new Vector3(-4.12f, 1.222f,  -9.325f)),
        ("R4",   "Router_1U",    new Vector3(-4.12f, 0.822f,  -9.325f)),
        ("SRV2", "Servidor_1U",  new Vector3(-4.12f, 0.822f,  -8.675f)),
    };

    // Modulo_Energia sobre la cara frontal de cada modelo (coordenadas locales del equipo; tabla del modelador)
    static readonly Dictionary<string, Vector3> Modulos = new Dictionary<string, Vector3>
    {
        { "Switch_1U",    new Vector3(-0.1975f, 0f,      0.0008f) },
        { "Switch_L3_1U", new Vector3(-0.1975f, 0f,      0.0008f) },
        { "Router_1U",    new Vector3(-0.2005f, 0f,      0.0008f) },
        { "Servidor_1U",  new Vector3(-0.12f,   0.0117f, 0.0008f) },
    };

    // Paneles ciegos que se apartan. A2: solo U13-U17 (con SRV2_reservado queda un hueco limpio U13-U18).
    static readonly (string grupo, string[] quitar, int[] unaU)[] Ciegos =
    {
        ("Rack_A2_Servidores", new[] { "Ciego_U12", "Ciego_U14", "Ciego_U16" }, new[] { 12 }),
        ("Rack_A3_Lab", new[] { "Ciego_U12", "Ciego_U14", "Ciego_U16", "Ciego_U27", "Ciego_U29", "Ciego_U31" }, new[] { 12, 32 }),
    };

    static StringBuilder log;
    static int fallos, avisos;

    static void Ok(string s) => log.AppendLine("OK     " + s);
    static void Aviso(string s) { avisos++; log.AppendLine("AVISO  " + s); }
    static void Fallo(string s) { fallos++; log.AppendLine("FALLO  " + s); }

    static void Empezar(string titulo)
    {
        log = new StringBuilder("Almacen - " + titulo + "  " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\n");
        fallos = avisos = 0;
    }

    static void Terminar(bool dialogo)
    {
        log.AppendLine($"RESUMEN: {fallos} FALLO(S), {avisos} AVISO(S)");
        Directory.CreateDirectory("Logs");
        File.WriteAllText(LogPath, log.ToString());
        Debug.Log("[Almacen]\n" + log);
        if (dialogo) EditorUtility.DisplayDialog("Almacen", (fallos == 0 ? "Listo" : "Con FALLOS") + $": {fallos} fallo(s), {avisos} aviso(s).\nRevisa " + LogPath, "OK");
    }

    static bool Listo()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) { EditorUtility.DisplayDialog("Almacen", "Deten el Play primero.", "OK"); return false; }
        if (!EditorSceneManager.GetActiveScene().path.EndsWith("DataCenter.unity")) { EditorUtility.DisplayDialog("Almacen", "Abre Assets/Scenes/DataCenter.unity.", "OK"); return false; }
        if (Lightmapping.isRunning) { EditorUtility.DisplayDialog("Almacen", "Hay un horneado en marcha.", "OK"); return false; }
        return true;
    }

    // ==================================================================== 1. montar
    [MenuItem(Menu + "1. Montar", false, 400)]
    public static void Montar()
    {
        if (!Listo()) return;
        Empezar("Montar");
        var scene = EditorSceneManager.GetActiveScene();
        string respaldo = null;
        bool guardado = false;
        try
        {
            if (!Comprobar()) { log.AppendLine("No se cambio la escena."); Terminar(true); return; }
            AlmacenImportacion.Preparar(Contrato.Keys, log);
            if (!ComprobarModelos()) { log.AppendLine("No se cambio la escena."); Terminar(true); return; }

            respaldo = Respaldar();
            if (respaldo == null) { log.AppendLine("No se cambio la escena."); Terminar(true); return; }

            // retirar el montaje anterior antes de volver a montar
            var previo = Estado();
            if (previo != null)
            {
                bool rehecho = Rehecho(previo);
                Restaurar(previo);
                if (rehecho) CombinarFijos.Aplicar();   // se recombino con el almacen puesto: esas mallas ya no valen
                Ok("montaje anterior retirado (se rehace)");
            }
            else if (RaizEscena() != null) Fallo("hay un /Almacen sin _Estado (no es de este menu): renombralo o borralo");

            // que mallas combinadas hay que separar (se calcula antes de tocar nada)
            var plan = fallos == 0 ? PlanFijos(Cambios()) : null;
            if (plan != null)
            {
                var raiz = new GameObject(Raiz).transform;
                var estado = Grupo(raiz, "_Estado").gameObject.AddComponent<AlmacenEstado>();
                Separar(plan, estado);
                Construir(raiz, estado);
                Funcion(raiz, estado);                  // hito 2: equipos agarrables, racks, guia y boton
                EditorUtility.SetDirty(estado);
            }
            if (fallos > 0) { Abortar(scene.path, respaldo); return; }

            EditorSceneManager.MarkSceneDirty(scene);
            OclusionSalas.Calcular();                   // recalcula y GUARDA la escena: solo si todo fue bien
            EditorSceneManager.SaveScene(scene);
            AssetDatabase.SaveAssets();
            guardado = true;
            Ok("oclusion recalculada y escena guardada");
            Verificar();
            VerificarFuncion();
            if (LightmapSettings.lightmaps.Length > 0)
                Aviso("hay un horneado previo: la sala, el rack A4 y las piezas sueltas no tienen lightmap hasta hornear otra vez (no se lanza)");
        }
        catch (Exception e)
        {
            Fallo(e.ToString());
            if (!guardado && respaldo != null) { Abortar(scene.path, respaldo); return; }
        }
        Terminar(true);
    }

    // Un paso fallo: no se guarda. La escena en memoria esta a medias; la del disco, como antes de Montar.
    static void Abortar(string escena, string respaldo)
    {
        string como = "La escena NO se guardo. Para volver: recargala sin guardar (File > Open Scene > " + escena + " > Don't Save).\n" +
                      "Si ya la guardaste a mano: cierra la escena y copia el archivo " + respaldo + " encima de " + escena +
                      " (solo el .unity, no el .meta, para no perder el horneado).";
        log.AppendLine(como);
        Terminar(false);
        if (EditorUtility.DisplayDialog("Almacen: montaje interrumpido", como + "\n\nDetalle en " + LogPath, "Recargar sin guardar", "Dejar como esta"))
            EditorSceneManager.OpenScene(escena);
    }

    // ==================================================================== 2. quitar
    [MenuItem(Menu + "2. Quitar", false, 401)]
    public static void Quitar()
    {
        if (!Listo()) return;
        Empezar("Quitar");
        var estado = Estado();
        if (estado == null) { Aviso("no hay almacen montado (/Almacen/_Estado)"); Terminar(true); return; }
        var scene = EditorSceneManager.GetActiveScene();
        try
        {
            bool rehecho = Rehecho(estado);
            var cables = new System.Collections.Generic.List<string>();
            AlmacenCables.Quitar(cables);
            foreach (var l in cables) log.AppendLine(l);
            Restaurar(estado);
            EditorSceneManager.MarkSceneDirty(scene);
            if (rehecho) { CombinarFijos.Aplicar(); Aviso("se habia vuelto a combinar con el almacen puesto: se combino de nuevo (hay que hornear otra vez)"); }
            else OclusionSalas.Calcular();
            EditorSceneManager.SaveScene(scene);
            Ok("escena restaurada: pasillo, racks A2/A3/A4, SRV2_reservado y mallas combinadas como antes; /Almacen borrado");
        }
        catch (Exception e)
        {
            Fallo(e.ToString());
            log.AppendLine("No se guardo: recarga la escena sin guardar (File > Open Scene > Don't Save).");
        }
        Terminar(true);
    }

    // ==================================================================== 3. informe
    [MenuItem(Menu + "3. Informe", false, 402)]
    public static void Informe()
    {
        if (!Listo()) return;
        Empezar("Informe");
        var raizInforme = RaizEscena();
        if (Estado() == null) Aviso("el almacen no esta montado");
        else if (!raizInforme.activeSelf) Aviso("/Almacen esta montado pero desactivado: activalo para verificarlo");
        else { Verificar(); VerificarFuncion(); }
        Terminar(true);
    }

    // ==================================================================== comprobaciones previas
    static bool Comprobar()
    {
        foreach (var kv in Contrato)
        {
            var go = AssetDatabase.LoadAssetAtPath<GameObject>(Dir + kv.Key + ".fbx");
            if (go == null) { Fallo("falta " + Dir + kv.Key + ".fbx"); continue; }
            foreach (var n in kv.Value)
            {
                // un FBX de un solo objeto se importa sin hijo: la raiz toma el nombre del archivo
                if (AulaImportSetup.Find(go.transform, n) == null && !(kv.Value.Length == 1 && go.GetComponent<MeshFilter>() != null))
                    Fallo($"{kv.Key}.fbx sin '{n}'");
            }
        }
        foreach (var p in new[] { M + "Switch_1U.fbx", M + "Switch_L3_1U.fbx", M + "Router_1U.fbx", M + "Servidor_1U.fbx", M + "Panel_Ciego_1U.fbx", CrashCart, Organizador })
            if (AssetDatabase.LoadAssetAtPath<GameObject>(p) == null) Fallo("falta " + p);
        if (AssetDatabase.LoadAssetAtPath<Mesh>(EtiquetaSrv2) == null) Fallo("falta " + EtiquetaSrv2 + " (la etiqueta de SRV2 diria DNS)");

        var pas = GameObject.Find("/Aula_Lab/Pasillo");
        if (pas == null) Fallo("no existe /Aula_Lab/Pasillo");
        else
        {
            var pp = AulaImportSetup.Find(pas.transform, "Pasillo_Paredes");
            var pc = AulaImportSetup.Find(pas.transform, "Pasillo_Colision");
            if (pp == null || pp.GetComponent<MeshRenderer>() == null) Fallo("sin Pasillo_Paredes con MeshRenderer");
            if (pc == null || pc.GetComponent<MeshCollider>() == null) Fallo("sin Pasillo_Colision con MeshCollider");
        }
        var racks = Racks();
        if (racks == null) Fallo("no existe /DataCenter/Racks");
        else
        {
            foreach (var n in new[] { "Rack_A1", "Rack_A4" })
                if (racks.Find(n) == null || racks.Find(n).GetComponent<BoxCollider>() == null) Fallo($"{n} sin BoxCollider o inexistente");
        }
        var red = GameObject.Find("/DC_Rediseno");
        if (red == null) Fallo("no existe /DC_Rediseno");
        else
        {
            foreach (var n in new[] { "Rack_A4_Cerrado", "Rack_A2_Servidores/SRV2_reservado", "Rack_A2_Servidores/Paneles_Ciegos/Ciego_U19" })
                if (red.transform.Find(n) == null) Fallo("no existe /DC_Rediseno/" + n);
            foreach (var c in Ciegos)
                foreach (var n in c.quitar)
                    if (red.transform.Find(c.grupo + "/Paneles_Ciegos/" + n) == null) Fallo($"no existe /DC_Rediseno/{c.grupo}/Paneles_Ciegos/{n}");
        }
        if (fallos == 0) Ok("FBX, nombres del contrato y objetos de la escena presentes");
        return fallos == 0;
    }

    // Que la sala y el pasillo con hueco caigan donde dice el plano (se prueba con copias temporales).
    static bool ComprobarModelos()
    {
        var pas = GameObject.Find("/Aula_Lab/Pasillo").transform;
        var orig = AulaImportSetup.Find(pas, "Pasillo_Paredes");
        GameObject h = null, s = null;
        try
        {
            h = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(Dir + "Pasillo_ConHueco.fbx"));
            h.hideFlags = HideFlags.HideAndDontSave;
            h.transform.SetPositionAndRotation(pas.position, pas.rotation * h.transform.rotation);
            var par = AulaImportSetup.Find(h.transform, "PasilloH_Paredes").GetComponent<MeshFilter>();
            var col = AulaImportSetup.Find(h.transform, "PasilloH_Colision").GetComponent<MeshCollider>();
            Bounds a = CajaMalla(orig.GetComponent<MeshFilter>().sharedMesh, orig), b = CajaMalla(par.sharedMesh, par.transform);
            if ((a.center - b.center).magnitude > 0.03f || (a.size - b.size).magnitude > 0.06f)
                Fallo($"PasilloH_Paredes no coincide con Pasillo_Paredes: {V(b.center)} {V(b.size)} contra {V(a.center)} {V(a.size)}");
            var hueco = new Vector3(-0.5f, 1.0f, PuertaZ);
            var lleno = new Vector3(-0.5f, 1.0f, -9.2f);
            if (col == null) Fallo("PasilloH_Colision sin MeshCollider (el importador no corrio)");
            else
            {
                if (Corta(par.sharedMesh, par.transform, hueco, Vector3.left, 1f)) Fallo("PasilloH_Paredes no tiene el hueco en z=-7,4 (pared oeste)");
                if (!Corta(par.sharedMesh, par.transform, lleno, Vector3.left, 1f)) Fallo("PasilloH_Paredes sin pared oeste en z=-9,2 (modelo girado o en espejo)");
                if (Corta(col.sharedMesh, col.transform, hueco, Vector3.left, 1f)) Fallo("PasilloH_Colision tapa el hueco");
                if (!Corta(col.sharedMesh, col.transform, lleno, Vector3.left, 1f)) Fallo("PasilloH_Colision sin pared oeste en z=-9,2");
            }

            s = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(Dir + "Sala_Almacen.fbx"));
            s.hideFlags = HideFlags.HideAndDontSave;
            s.transform.position = Vector3.zero;
            var sp = AulaImportSetup.Find(s.transform, "Sala_Paredes").GetComponent<MeshFilter>();
            var caja = CajaMalla(sp.sharedMesh, sp.transform);
            if (Mathf.Abs(caja.min.x + 4.9f) > 0.11f || Mathf.Abs(caja.max.x + 1.1f) > 0.11f || Mathf.Abs(caja.min.z + 11.1f) > 0.11f || Mathf.Abs(caja.max.z + 5.3f) > 0.11f)
                Fallo($"Sala_Paredes fuera de sitio: x {caja.min.x:0.00}..{caja.max.x:0.00}, z {caja.min.z:0.00}..{caja.max.z:0.00} (interior -4,9..-1,1 y -11,1..-5,3)");
            var sc = AulaImportSetup.Find(s.transform, "Sala_Colision").GetComponent<MeshCollider>();
            if (sc == null) Fallo("Sala_Colision sin MeshCollider");
            else if (Corta(sc.sharedMesh, sc.transform, hueco, Vector3.left, 1f)) Fallo("Sala_Colision tapa el hueco de la puerta");
            if (Corta(sp.sharedMesh, sp.transform, hueco, Vector3.left, 1f)) Fallo("Sala_Paredes tapa el hueco de la puerta");
        }
        finally
        {
            if (h != null) Object.DestroyImmediate(h);
            if (s != null) Object.DestroyImmediate(s);
        }
        if (fallos == 0) Ok("sala y pasillo con hueco alineados con el plano");
        return fallos == 0;
    }

    static string Respaldar()
    {
        var scene = EditorSceneManager.GetActiveScene();
        SwitchSetup.EnsureFolder("Assets/Scenes/Respaldo");
        string destino = AssetDatabase.GenerateUniqueAssetPath("Assets/Scenes/Respaldo/DataCenter_pre-almacen_" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".unity");
        if (!EditorSceneManager.SaveScene(scene) || !AssetDatabase.CopyAsset(scene.path, destino)) { Fallo("no pude respaldar la escena"); return null; }
        Ok("respaldo: " + destino);
        return destino;
    }

    // ==================================================================== construccion
    static void Construir(Transform raiz, AlmacenEstado estado)
    {
        var pas = GameObject.Find("/Aula_Lab/Pasillo").transform;
        var ancla = Grupo(raiz, AnclaProvisional);
        ancla.position = new Vector3(0f, 1.4f, PuertaZ);   // hasta el horneado, la sala toma la luz de los probes del pasillo

        // ---- sala
        var sala = Poner(Dir + "Sala_Almacen.fbx", raiz, "Sala", Vector3.zero, Quaternion.identity);
        Flags(sala, Fijo);

        // ---- pasillo con hueco (reversible)
        var grupoPas = Grupo(raiz, "Pasillo_Hueco");
        var paredes = AulaImportSetup.Find(pas, "Pasillo_Paredes").gameObject;
        var colision = AulaImportSetup.Find(pas, "Pasillo_Colision").gameObject;
        var hueco = Poner(Dir + "Pasillo_ConHueco.fbx", grupoPas, "Pasillo_ConHueco", pas.position, pas.rotation);
        var parH = AulaImportSetup.Find(hueco.transform, "PasilloH_Paredes").gameObject;
        var colH = AulaImportSetup.Find(hueco.transform, "PasilloH_Colision").gameObject;
        var rOrig = paredes.GetComponent<MeshRenderer>();
        var rH = parH.GetComponent<MeshRenderer>();
        rH.shadowCastingMode = rOrig.shadowCastingMode;
        parH.layer = paredes.layer;
        colH.layer = colision.layer;
        AulaImportSetup.Find(sala.transform, "Sala_Colision").gameObject.layer = colision.layer;
        GameObjectUtility.SetStaticEditorFlags(parH, GameObjectUtility.GetStaticEditorFlags(paredes) | Fijo);
        ApagarRenderer(estado, rOrig);
        ApagarCollider(estado, colision.GetComponent<MeshCollider>());
        GuardarFlags(estado, paredes);       // apagada no debe seguir tapando en la oclusion
        GameObjectUtility.SetStaticEditorFlags(paredes, GameObjectUtility.GetStaticEditorFlags(paredes) & ~(StaticEditorFlags.OccluderStatic | StaticEditorFlags.OccludeeStatic));
        Marcar(paredes);
        Ok("Pasillo_Paredes / Pasillo_Colision apagados; copia con hueco puesta (Pasillo.fbx intacto)");

        Puerta(raiz);
        Muebles(raiz);

        // ---- letrero sobre la puerta, por el pasillo
        var letrero = Poner(Dir + "Letrero_Almacen.fbx", grupoPas, "Letrero_Almacen", new Vector3(-0.998f, 2.38f, PuertaZ), Quaternion.Euler(0f, 90f, 0f));
        Flags(letrero, Fijo);

        RackPractica(raiz, estado);
        CiegosA2A3(raiz, estado);
        EquiposEstanteria(raiz);
        Luces(raiz);

        foreach (var r in raiz.GetComponentsInChildren<MeshRenderer>(true))
        {
            if (r.transform.IsChildOf(raiz.Find("DC_Practica"))) continue;
            r.probeAnchor = ancla;
            r.lightProbeUsage = LightProbeUsage.BlendProbes;
        }
        Ok("luz provisional: probes del pasillo como ancla, luminarias emisivas; no se hornea nada");
    }

    static void Puerta(Transform raiz)
    {
        var rot = Quaternion.Euler(0f, 90f, 0f);                  // frente +Z del modelo hacia el pasillo
        var p = Poner(Dir + "Puerta_Almacen.fbx", raiz, "Puerta_Almacen", new Vector3(-1.05f, 0f, PuertaZ), rot);
        PrefabUtility.UnpackPrefabInstance(p, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
        var hoja = AulaImportSetup.Find(p.transform, "Hoja");
        if (CajaDe(hoja).center.x > -1.1f)                        // la hoja va colgada por dentro del almacen
        {
            p.transform.rotation = Quaternion.Euler(0f, 180f, 0f) * p.transform.rotation;
            Aviso("puerta girada 180 para que la hoja quede del lado del almacen");
        }
        Flags(p, 0);
        var colHoja = AulaImportSetup.Find(p.transform, "Hoja_Colision");
        if (colHoja != null) Object.DestroyImmediate(colHoja.gameObject);

        var local = CajaLocal(hoja);
        var box = hoja.gameObject.AddComponent<BoxCollider>();
        box.center = local.center; box.size = local.size;
        hoja.gameObject.AddComponent<XRSimpleInteractable>();
        var puerta = hoja.gameObject.AddComponent<PuertaCorredera>();

        var caja = CajaDe(hoja);
        float desliza = (-6.9f - Asoma + caja.size.z * 0.5f) - caja.center.z;   // abierta: asoma el borde con la placa
        puerta.cerrada = hoja.localPosition;
        puerta.abierta = hoja.parent.InverseTransformPoint(hoja.position + Vector3.forward * desliza);
        puerta.empiezaAbierta = false;
        EditorUtility.SetDirty(puerta);
        if (desliza < 0.8f || desliza > 1.3f || Mathf.Abs(caja.center.z - PuertaZ) > 0.08f)
            Aviso($"hoja cerrada en z={caja.center.z:0.00}, ancho {caja.size.z:0.00}, recorrido {desliza:0.00} m: revisar");
        else Ok($"puerta corredera: cerrada al empezar, desliza {desliza:0.00} m al norte y asoma {Asoma * 100:0} cm (placa para cerrarla desde el pasillo); grip o clic en la hoja");
    }

    static void Muebles(Transform raiz)
    {
        var g = Grupo(raiz, "Muebles");
        var est = Poner(Dir + "Estanteria_Almacen.fbx", g, "Estanteria", new Vector3(-4.5f, 0f, -9.65f), Quaternion.Euler(0f, 90f, 0f));
        if (AulaImportSetup.Find(est.transform, "Sitio_SW3").position.x < -4.5f)
        {
            est.transform.rotation = Quaternion.Euler(0f, 180f, 0f) * est.transform.rotation;
            Aviso("estanteria girada 180 (los sitios miraban a la pared)");
        }
        var tab = Poner(Dir + "Tablero_Cables.fbx", g, "Tablero", new Vector3(-3.0f, 1.175f, -11.1f), Quaternion.identity);
        var mesa = Poner(Dir + "Mesa_Almacen.fbx", g, "Mesa", new Vector3(-3.3f, 0f, -5.65f), Quaternion.Euler(0f, 180f, 0f));
        var carro = Poner(CrashCart, g, "Carrito", new Vector3(-2.03f, 0f, -5.58f), Quaternion.Euler(0f, 180f, 0f));
        PrefabUtility.UnpackPrefabInstance(carro, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
        foreach (var t in carro.GetComponentsInChildren<Transform>(true))      // como hace el realismo del DC
        {
            var mf = t.GetComponent<MeshFilter>();
            if (!t.name.EndsWith("_Colision") || mf == null) continue;
            var b = mf.sharedMesh.bounds;
            Object.DestroyImmediate(t.GetComponent<MeshRenderer>());
            Object.DestroyImmediate(mf);
            var bc = t.gameObject.AddComponent<BoxCollider>();
            bc.center = b.center; bc.size = b.size;
        }
        foreach (var go in new[] { est, tab, mesa, carro }) Flags(go, Fijo);

        Encaja(est, "estanteria", -4.9f, -4.1f, -10.95f, -8.35f);
        Encaja(tab, "tablero", -3.9f, -2.1f, -11.1f, -11.02f);
        Encaja(mesa, "mesa", -4.0f, -2.6f, -6.0f, -5.3f);
        Encaja(carro, "carrito", -2.35f, -1.71f, -5.86f, -5.3f);
    }

    static void Encaja(GameObject go, string nombre, float x0, float x1, float z0, float z1)
    {
        var b = CajaDe(go.transform);
        const float t = 0.06f;
        if (b.min.x < x0 - t || b.max.x > x1 + t || b.min.z < z0 - t || b.max.z > z1 + t || b.min.y < -0.02f)
            Aviso($"{nombre} fuera del plano: x {b.min.x:0.00}..{b.max.x:0.00} z {b.min.z:0.00}..{b.max.z:0.00} y>={b.min.y:0.00}");
        else Ok($"{nombre} en su sitio");
    }

    static float Yc(int u) => 0.1f + (u + 0.5f) * U;

    static void RackPractica(Transform raiz, AlmacenEstado e)
    {
        var racks = Racks();
        var a4 = racks.Find("Rack_A4");
        var red = GameObject.Find("/DC_Rediseno").transform;
        Apagar(e, red.Find("Rack_A4_Cerrado").gameObject);
        if (!a4.gameObject.activeSelf) { a4.gameObject.SetActive(true); e.activados.Add(a4.gameObject); Marcar(a4.gameObject); }
        int k = 0;
        foreach (Transform c in a4)
            if (c.name.StartsWith("Equipo_") || c.name.StartsWith("Switch_1U_") || c.name == "LED") { if (c.gameObject.activeSelf) k++; Apagar(e, c.gameObject); }
        var a1 = racks.Find("Rack_A1").GetComponent<BoxCollider>();
        var col = a4.GetComponent<BoxCollider>();
        e.rackPractica = col; e.rackCentro = col.center; e.rackMedida = col.size;
        col.center = a1.center; col.size = a1.size;
        Marcar(col);

        var g = Grupo(raiz, "DC_Practica");          // "DC_" en la ruta: Combinar lo agrupa con el data center
        var frente = Quaternion.Euler(0f, 90f, 0f);
        var pdu = Poner(Dir + "PDU_1U.fbx", g, "PDU_Practica", new Vector3(CaraRack, Yc(14), RackZ), frente);
        Apagados(pdu);
        Flags(pdu, Fijo);
        var org = Poner(Organizador, g, "Organizador_Practica", new Vector3(CaraRack, Yc(23), RackZ), frente);
        var oc = AulaImportSetup.Find(org.transform, "Org_Colision");
        if (oc != null)
        {
            var r = oc.GetComponent<Renderer>(); if (r != null) r.enabled = false;
            if (oc.GetComponent<Collider>() == null) oc.gameObject.AddComponent<BoxCollider>();
        }
        Flags(org, Fijo);

        var rot = new GameObject("Rotulo_Practica", typeof(TextMeshPro));
        rot.transform.SetParent(g, false);
        rot.transform.SetPositionAndRotation(new Vector3(a4.TransformPoint(a1.center + Vector3.forward * a1.size.z * 0.5f).x + 0.004f, 2.035f, RackZ),
                                             Quaternion.LookRotation(Vector3.left, Vector3.up));
        var t = rot.GetComponent<TextMeshPro>();
        t.text = "RACK DE PRÁCTICA"; t.fontSize = 0.45f; t.alignment = TextAlignmentOptions.Center;
        t.color = Color.white; t.rectTransform.sizeDelta = new Vector2(0.58f, 0.06f);
        Ok($"rack de practica A4: relleno apagado ({k}), colisionador como A1, PDU U14, organizador U23, rotulo");
    }

    static void CiegosA2A3(Transform raiz, AlmacenEstado e)
    {
        var red = GameObject.Find("/DC_Rediseno").transform;
        var practica = raiz.Find("DC_Practica");
        var plantilla = red.Find("Rack_A2_Servidores/Paneles_Ciegos/Ciego_U19").gameObject;
        Apagar(e, red.Find("Rack_A2_Servidores/SRV2_reservado").gameObject);
        foreach (var (grupo, quitar, unaU) in Ciegos)
        {
            float z = grupo.StartsWith("Rack_A2") ? -1.5f : -0.9f;
            foreach (var n in quitar) Apagar(e, red.Find(grupo + "/Paneles_Ciegos/" + n).gameObject);
            foreach (var u in unaU)
            {
                var c = Object.Instantiate(plantilla, practica);
                c.name = $"Ciego_{grupo.Substring(5, 2)}_U{u}";
                c.SetActive(true);
                c.transform.SetPositionAndRotation(new Vector3(plantilla.transform.position.x, Yc(u), z), plantilla.transform.rotation);
                foreach (var r in c.GetComponentsInChildren<MeshRenderer>(true)) r.enabled = true;
            }
        }
        CiegoM3(e);
        Ok("A2: SRV2_reservado oculto y U13-U18 libres (U26-U31 siguen tapadas para no dejar dos huecos en servidores); A3: libres U13-U17 y U26-U31");
    }

    // El ciego de 1U de A3 U26 esta fundido en la malla M3_Combinado_DC: se rehace esa malla sin el.
    static void CiegoM3(AlmacenEstado e)
    {
        var dc = GameObject.Find("/M3_Orden/DC");
        var comb = dc != null ? dc.transform.Find("M3_Combinado_DC") : null;
        if (comb == null) { Aviso("sin M3_Combinado_DC: si hay un ciego en A3 U26, se queda"); return; }
        var mf = comb.GetComponent<MeshFilter>();
        var todas = new List<CombineInstance>(); var sin = new List<CombineInstance>();
        long total = 0; int quitados = 0;
        foreach (var f in dc.GetComponentsInChildren<MeshFilter>(true))
        {
            if (f == mf || f.sharedMesh == null || f.GetComponent<MeshRenderer>() == null || f.name == "Org_Colision") continue;
            var ci = new CombineInstance { mesh = f.sharedMesh, transform = f.transform.localToWorldMatrix };
            total += f.sharedMesh.GetIndexCount(0);
            todas.Add(ci);
            var p = f.transform.position;
            bool es = Mathf.Abs(p.y - Yc(26)) < 0.01f && Mathf.Abs(p.z + 0.9f) < 0.01f && RutaDe(f.transform).Contains("M3_Ciego_1U");
            if (es) quitados++; else sin.Add(ci);
        }
        if (quitados == 0 || total != mf.sharedMesh.GetIndexCount(0)) { Aviso($"A3 U26 se queda con su ciego (la malla M3 no cuadra: {quitados} piezas, {total} / {mf.sharedMesh.GetIndexCount(0)} indices)"); return; }
        var malla = new Mesh { name = "Almacen_M3_DC", indexFormat = IndexFormat.UInt32 };
        malla.CombineMeshes(sin.ToArray(), true, true);
        malla.RecalculateBounds();
        var existente = AssetDatabase.LoadAssetAtPath<Mesh>(MallaM3Sin);
        if (existente != null) { EditorUtility.CopySerialized(malla, existente); Object.DestroyImmediate(malla); malla = existente; EditorUtility.SetDirty(malla); }
        else AssetDatabase.CreateAsset(malla, MallaM3Sin);
        e.combinadoM3 = mf; e.mallaM3Original = mf.sharedMesh;
        mf.sharedMesh = malla;
        Marcar(mf);
        Ok("A3 U26: ciego quitado de la malla M3 del DC (reversible)");
    }

    static void EquiposEstanteria(Transform raiz)
    {
        var est = raiz.Find("Muebles/Estanteria");
        var g = Grupo(raiz, "Equipos");
        foreach (var (id, fbx, cara) in Equipos)
        {
            var sitio = AulaImportSetup.Find(est, "Sitio_" + id);
            if (Vector3.Distance(sitio.position, cara) > 0.05f) Aviso($"Sitio_{id} en {V(sitio.position)}, el plano dice {V(cara)} (manda el modelo)");
            var giro = Quaternion.Euler(0f, 90f, 0f);
            var go = Poner(M + fbx + ".fbx", g, id, sitio.position, giro);
            Poner(Dir + "Modulo_Energia.fbx", go.transform, "Modulo_Energia", sitio.position + giro * Modulos[fbx], giro);
            Apagados(go);
            if (id == "SRV2")                                // el FBX del servidor trae "DNS": misma celda que SRV2_reservado
            {
                var t = AulaImportSetup.Find(go.transform, "Srv_Etiqueta");
                var mf = t != null ? t.GetComponent<MeshFilter>() : null;
                if (mf == null) Fallo("SRV2 sin Srv_Etiqueta: la etiqueta quedaria mal");
                else { mf.sharedMesh = AssetDatabase.LoadAssetAtPath<Mesh>(EtiquetaSrv2); Marcar(mf); Ok("etiqueta de SRV2 puesta (no DNS)"); }
            }
            Flags(go, 0);                                    // no estatico: el hito 2 lo hace agarrable
            foreach (var r in go.GetComponentsInChildren<Renderer>(true)) { if (r.name.EndsWith("Colision")) r.enabled = false; Marcar(r); }
        }
        Ok("6 equipos en la estanteria con su Modulo_Energia, apagados");
    }

    static void Apagados(GameObject go)
    {
        // se usa el material que ya existe, sin reescribir sus colores
        var off = AssetDatabase.LoadAssetAtPath<Material>("Assets/ConectorTest/Materials/LED_Off.mat");
        if (off == null) off = SwitchSetup.Mat("LED_Off", new Color(0.05f, 0.06f, 0.05f), 0f, 0.2f);
        foreach (var r in go.GetComponentsInChildren<Renderer>(true))
        {
            var ms = r.sharedMaterials; bool cambio = false;
            for (int i = 0; i < ms.Length; i++)
                if (ms[i] != null && ms[i] != off && (ms[i].name == "LED_On" || r.name.StartsWith("LED"))) { ms[i] = off; cambio = true; }
            if (cambio) { r.sharedMaterials = ms; Marcar(r); }
        }
    }

    static void Luces(Transform raiz)
    {
        var g = Grupo(raiz, "Luces");
        var refGo = GameObject.Find("/Aula_Lab/Luz_Pasillo");
        var luz = refGo != null ? refGo.GetComponent<Light>() : null;
        int n = 0;
        foreach (var z in new[] { -6.75f, -9.65f })
        {
            var go = new GameObject("Luz_Almacen_" + ++n);
            go.transform.SetParent(g, false);
            go.transform.position = new Vector3(-3f, 2.65f, z);
            var l = go.AddComponent<Light>();
            l.type = LightType.Point; l.range = 5f;
            l.intensity = luz != null ? luz.intensity : 1.2f;
            l.color = luz != null ? luz.color : new Color(1f, 0.97f, 0.92f);
            l.shadows = LightShadows.Soft;
            l.lightmapBakeType = LightmapBakeType.Baked;
        }
        LuzCalida.ReaplicarSiActiva();   // si esta aplicada la luz calida, no volver a los valores frios
    }

    // ==================================================================== restaurar
    // Raiz /Almacen aunque este desactivada (GameObject.Find no la veria).
    static GameObject RaizEscena()
        => EditorSceneManager.GetActiveScene().GetRootGameObjects().FirstOrDefault(g => g.name == Raiz);

    static AlmacenEstado Estado()
    {
        var raiz = RaizEscena();
        var t = raiz != null ? raiz.transform.Find("_Estado") : null;
        return t != null ? t.GetComponent<AlmacenEstado>() : null;
    }

    static void Restaurar(AlmacenEstado e)
    {
        foreach (var r in e.renderersApagados) if (r != null) { r.enabled = true; Marcar(r); }
        foreach (var c in e.collidersApagados) if (c != null) { c.enabled = true; Marcar(c); }
        for (int i = 0; i < e.objetosConFlags.Count; i++)
            if (e.objetosConFlags[i] != null) { GameObjectUtility.SetStaticEditorFlags(e.objetosConFlags[i], (StaticEditorFlags)e.flagsOriginales[i]); Marcar(e.objetosConFlags[i]); }
        foreach (var g in e.desactivados) if (g != null) { g.SetActive(true); Marcar(g); }
        foreach (var g in e.activados) if (g != null) { g.SetActive(false); Marcar(g); }
        if (e.rackPractica != null) { e.rackPractica.center = e.rackCentro; e.rackPractica.size = e.rackMedida; Marcar(e.rackPractica); }
        if (e.combinadoM3 != null && e.mallaM3Original != null) { e.combinadoM3.sharedMesh = e.mallaM3Original; Marcar(e.combinadoM3); }
        ReponerFijos(e);
        for (int i = 0; i < e.consolas.Count; i++)
            if (e.consolas[i] != null) { e.consolas[i].cableLength = e.consolasLargo[i]; e.consolas[i].useFloor = e.consolasPiso[i]; Marcar(e.consolas[i]); }
        var raiz = e.transform.parent;
        if (raiz != null) Object.DestroyImmediate(raiz.gameObject);
    }

    // ==================================================================== mallas combinadas
    // Solo se separan los Fijos_* que contienen algo que se cambia (como SillasMovibles): no se rehace la
    // combinacion, asi que el resto conserva su lightmap.
    static CombinadoEstado Combinado()
        => EditorSceneManager.GetActiveScene().GetRootGameObjects().Select(g => g.GetComponent<CombinadoEstado>()).FirstOrDefault(c => c != null);

    // Alguien volvio a combinar despues de montar: las piezas separadas ya no existen.
    static bool Rehecho(AlmacenEstado e)
        => Combinado() != null && (!e.habiaCombinado || (e.fijosApagados.Count > 0 && e.fijosApagados.All(p => p == null)));

    // Renderers que el montaje quita o sustituye
    static List<Renderer> Cambios()
    {
        var red = GameObject.Find("/DC_Rediseno").transform;
        var lista = new List<Renderer>();
        void Sumar(Transform t) { if (t != null && t.gameObject.activeInHierarchy) lista.AddRange(t.GetComponentsInChildren<MeshRenderer>()); }
        Sumar(red.Find("Rack_A4_Cerrado"));
        Sumar(red.Find("Rack_A2_Servidores/SRV2_reservado"));
        foreach (var c in Ciegos)
            foreach (var n in c.quitar) Sumar(red.Find(c.grupo + "/Paneles_Ciegos/" + n));
        var dc = GameObject.Find("/M3_Orden/DC");
        if (dc != null) Sumar(dc.transform.Find("M3_Combinado_DC"));
        return lista;
    }

    class PlanSeparar
    {
        public CombinadoEstado combinado;
        public List<GameObject> piezas = new List<GameObject>();
        public List<Renderer> originales = new List<Renderer>();
    }

    static Vector3Int Clave(Vector3 a, Vector3 b, Vector3 c)
    {
        var m = (a + b + c) * (1000f / 3f);             // centro del triangulo, en mm
        return new Vector3Int(Mathf.RoundToInt(m.x), Mathf.RoundToInt(m.y), Mathf.RoundToInt(m.z));
    }

    // Quita de 'libres' los triangulos de la submalla; false (sin quitar nada) si no estan todos.
    static bool Consumir(Dictionary<Vector3Int, int> libres, Vector3[] v, int[] tri, Matrix4x4 m)
    {
        var usados = new List<Vector3Int>();
        for (int i = 0; i + 2 < tri.Length; i += 3)
        {
            var k = Clave(m.MultiplyPoint3x4(v[tri[i]]), m.MultiplyPoint3x4(v[tri[i + 1]]), m.MultiplyPoint3x4(v[tri[i + 2]]));
            bool hay = false;
            for (int d = 0; d < 27 && !hay; d++)         // tolerancia de 1 mm
            {
                var q = new Vector3Int(k.x + (d % 3 + 1) % 3 - 1, k.y + (d / 3 % 3 + 1) % 3 - 1, k.z + (d / 9 + 1) % 3 - 1);
                if (libres.TryGetValue(q, out int n) && n > 0) { libres[q] = n - 1; usados.Add(q); hay = true; }
            }
            if (!hay) { foreach (var q in usados) libres[q]++; return false; }
        }
        return true;
    }

    // null = no se puede separar con seguridad (ya se anoto el FALLO; no se ha cambiado nada).
    static PlanSeparar PlanFijos(List<Renderer> cambios)
    {
        var plan = new PlanSeparar { combinado = Combinado() };
        if (plan.combinado == null) return plan;
        var apagados = plan.combinado.renderersApagados.Where(r => r != null && r.GetComponent<MeshFilter>() != null && r.GetComponent<MeshFilter>().sharedMesh != null).ToList();
        var objetivo = new HashSet<Renderer>(cambios.Where(r => apagados.Contains(r)));
        if (objetivo.Count == 0) return plan;

        var miembros = new Dictionary<GameObject, List<Renderer>>();
        var completas = new HashSet<GameObject>();
        foreach (Transform pieza in plan.combinado.transform)
        {
            var mf = pieza.GetComponent<MeshFilter>();
            var mr = pieza.GetComponent<MeshRenderer>();
            if (!pieza.gameObject.activeSelf || mf == null || mf.sharedMesh == null || mr == null) continue;
            var v = mf.sharedMesh.vertices;
            var t = mf.sharedMesh.triangles;
            var libres = new Dictionary<Vector3Int, int>();
            for (int i = 0; i + 2 < t.Length; i += 3)
            {
                var k = Clave(pieza.TransformPoint(v[t[i]]), pieza.TransformPoint(v[t[i + 1]]), pieza.TransformPoint(v[t[i + 2]]));
                libres.TryGetValue(k, out int n); libres[k] = n + 1;
            }
            var caja = CajaMalla(mf.sharedMesh, pieza);
            caja.Expand(0.05f);
            var lista = new List<Renderer>();
            long suma = 0;
            foreach (var r in apagados)
            {
                var mesh = r.GetComponent<MeshFilter>().sharedMesh;
                if (!caja.Contains(r.transform.TransformPoint(mesh.bounds.center))) continue;
                var mats = r.sharedMaterials;
                for (int sm = 0; sm < mats.Length && sm < mesh.subMeshCount; sm++)
                {
                    if (mats[sm] != mr.sharedMaterial || !Consumir(libres, mesh.vertices, mesh.GetTriangles(sm), r.transform.localToWorldMatrix)) continue;
                    lista.Add(r);
                    suma += mesh.GetIndexCount(sm);
                }
            }
            miembros[pieza.gameObject] = lista;
            if (suma == mf.sharedMesh.GetIndexCount(0)) completas.Add(pieza.gameObject);
        }

        var sinPieza = objetivo.Where(r => !miembros.Values.Any(l => l.Contains(r))).ToList();
        if (sinPieza.Count > 0)
        {
            Fallo("no encuentro en que Fijos_* esta: " + string.Join(", ", sinPieza.Select(r => RutaDe(r.transform))) +
                  ". Haz REDES-VR > Modelos > Combinar piezas fijas > 1. Aplicar y vuelve a montar");
            return null;
        }

        // cierre: un renderer con varias submallas puede estar repartido en varios Fijos_*
        var fuera = new HashSet<Renderer>(objetivo);
        var piezas = new HashSet<GameObject>();
        bool mas = true;
        while (mas)
        {
            mas = false;
            foreach (var kv in miembros)
                if (!piezas.Contains(kv.Key) && kv.Value.Any(fuera.Contains)) { piezas.Add(kv.Key); fuera.UnionWith(kv.Value); mas = true; }
        }
        var rotas = piezas.Where(p => !completas.Contains(p)).Select(p => p.name).ToList();
        if (rotas.Count > 0)
        {
            Fallo("los originales no cuadran con " + string.Join(", ", rotas) +
                  ". Haz REDES-VR > Modelos > Combinar piezas fijas > 1. Aplicar y vuelve a montar");
            return null;
        }
        plan.piezas.AddRange(piezas);
        plan.originales.AddRange(fuera);
        return plan;
    }

    static void Separar(PlanSeparar plan, AlmacenEstado e)
    {
        e.habiaCombinado = plan.combinado != null;
        if (plan.piezas.Count == 0) { Ok("ninguna malla combinada que separar"); return; }
        var cambios = new HashSet<Renderer>(Cambios());
        foreach (var p in plan.piezas) { p.SetActive(false); Marcar(p); e.fijosApagados.Add(p); }
        foreach (var r in plan.originales) { r.enabled = true; Marcar(r); e.originalesSueltos.Add(r); }
        plan.combinado.renderersApagados.RemoveAll(plan.originales.Contains);
        Marcar(plan.combinado);
        Ok($"mallas separadas: {string.Join(", ", plan.piezas.Select(p => p.name).OrderBy(n => n))}; {plan.originales.Count} originales sueltos (el resto de Fijos no se toca)");

        // cuales se siguen viendo y no tienen lightmap propio
        var sin = plan.originales.Where(r => !cambios.Contains(r) && (r.lightmapIndex < 0 || r.lightmapIndex >= 0xFFFE)).ToList();
        if (sin.Count == 0) return;
        Aviso($"{sin.Count} piezas sueltas SIN lightmap hasta hornear:");
        foreach (var r in sin.Select(r => RutaDe(r.transform)).OrderBy(n => n)) log.AppendLine("         " + r);
    }

    static void ReponerFijos(AlmacenEstado e)
    {
        var piezas = e.fijosApagados.Where(p => p != null).ToList();   // vacio si se deshizo o recombino despues
        var combinado = Combinado();
        if (combinado == null || piezas.Count == 0) return;
        foreach (var r in e.originalesSueltos)
        {
            if (r == null) continue;
            r.enabled = false; Marcar(r);
            if (!combinado.renderersApagados.Contains(r)) combinado.renderersApagados.Add(r);
        }
        foreach (var p in piezas) { p.SetActive(true); Marcar(p); }
        Marcar(combinado);
    }

    // ==================================================================== verificacion (solo lectura)
    static void Verificar()
    {
        var raiz = RaizEscena().transform;
        var eq = raiz.Find("Equipos");
        foreach (var (id, _, _) in Equipos)
        {
            var t = eq != null ? eq.Find(id) : null;
            if (t == null) Fallo("falta /Almacen/Equipos/" + id);
            else if (id == "SRV2" && AulaImportSetup.Find(t, "Srv_Etiqueta")?.GetComponent<MeshFilter>().sharedMesh != AssetDatabase.LoadAssetAtPath<Mesh>(EtiquetaSrv2)) Fallo("SRV2 sin su etiqueta");
            else if (t.Find("Modulo_Energia") == null) Fallo(id + " sin Modulo_Energia");
            else if (t.GetComponent<EnergiaEquipo>() == null && t.GetComponentsInChildren<PortSocket>(true).Length > 0) Fallo(id + " tiene PortSocket sin energia instalada");
            else if (t.GetComponentsInChildren<Transform>(true).Any(x => GameObjectUtility.GetStaticEditorFlags(x.gameObject) != 0)) Fallo(id + " es estatico");
            else Ok($"{id} presente, no estatico (cara frontal {V(t.position)})");
        }

        // nada visible cruzando el hueco de la puerta
        var puerta = raiz.Find("Puerta_Almacen");
        var cruzan = new HashSet<string>();
        var zona = new Bounds(new Vector3(-1.05f, 1.05f, PuertaZ), new Vector3(0.3f, 2.0f, 0.9f));
        foreach (var r in Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Exclude))
        {
            var mf = r.GetComponent<MeshFilter>();
            if (!r.enabled || mf == null || mf.sharedMesh == null || !r.bounds.Intersects(zona) || (puerta != null && r.transform.IsChildOf(puerta))) continue;
            bool toca = false;
            for (float y = 0.04f; y < 2.0f && !toca; y += 0.098f)
                for (float z = PuertaZ - 0.44f; z <= PuertaZ + 0.45f && !toca; z += 0.11f)
                    toca = Corta(mf.sharedMesh, r.transform, new Vector3(-0.9f, y, z), Vector3.left, 0.4f);
            if (toca) cruzan.Add(RutaDe(r.transform));
        }
        if (cruzan.Count == 0) Ok("nada cruza el hueco de la puerta (zocalo y detalles)");
        else Aviso("cruzan el hueco (revisar, puede ser el marco o el riel del pasillo): " + string.Join(", ", cruzan));

        Paso();

        int solo = raiz.GetComponentsInChildren<MeshRenderer>(true).Count(r => r.enabled);
        log.AppendLine($"Renderers propios encendidos en /Almacen: {solo}; datos de oclusion: {StaticOcclusionCulling.umbraDataSize} bytes; lightmaps en la escena: {LightmapSettings.lightmaps.Length}");
        if (StaticOcclusionCulling.umbraDataSize == 0) Aviso("el editor informa 0 bytes de oclusion: comprobar en Window > Rendering > Occlusion Culling");
    }

    // Capsula r 0,2 desde el pasillo (puerta abierta solo durante la prueba) hasta cada destino.
    static void Paso()
    {
        var p = GameObject.Find("/" + Raiz).GetComponentInChildren<PuertaCorredera>(true);
        if (p == null) { Fallo("la puerta no tiene PuertaCorredera"); return; }
        var hoja = p.transform;
        Vector3 guardada = hoja.localPosition;
        Vector3 pasillo = new Vector3(0f, 0f, PuertaZ), dentro = new Vector3(-1.7f, 0f, PuertaZ), medio = new Vector3(-3f, 0f, -8f);
        try
        {
            hoja.localPosition = p.cerrada; Physics.SyncTransforms();
            if (Choques(new[] { pasillo, dentro }).Count == 0) Fallo("la puerta cerrada no bloquea el paso");
            else Ok("puerta cerrada: bloquea el paso");
            hoja.localPosition = p.abierta; Physics.SyncTransforms();
            Ruta("estanteria", pasillo, dentro, new Vector3(-3f, 0f, -8f), new Vector3(-3.85f, 0f, -9.65f));
            Ruta("tablero", pasillo, dentro, medio, new Vector3(-3f, 0f, -10.75f));
            Ruta("mesa", pasillo, dentro, new Vector3(-3.3f, 0f, -6.3f));
            Ruta("rack de practica", new Vector3(-3f, 0f, -8f), dentro, pasillo, new Vector3(0f, 0f, -5.6f), new Vector3(0f, 0f, -4.4f),
                 new Vector3(0f, 0f, -2.9f), new Vector3(0f, 0f, -0.3f), new Vector3(-0.45f, 0f, -0.3f));
        }
        finally { hoja.localPosition = guardada; Physics.SyncTransforms(); }
    }

    static void Ruta(string destino, params Vector3[] puntos)
    {
        var ch = Choques(puntos);
        var sinSuelo = puntos.Where(q => !Physics.Raycast(q + Vector3.up * 0.3f, Vector3.down, 0.5f, ~0, QueryTriggerInteraction.Ignore)).Select(V).ToList();
        if (ch.Count > 0) Fallo($"paso a {destino}: CHOCA con {string.Join(", ", ch)}");
        else if (sinSuelo.Count > 0) Aviso($"paso a {destino}: libre, pero sin suelo con colisionador en {string.Join(" ", sinSuelo)}");
        else Ok($"paso a {destino}: libre (capsula r 0,2)");
    }

    static HashSet<string> Choques(Vector3[] puntos)
    {
        var ch = new HashSet<string>();
        for (int i = 0; i + 1 < puntos.Length; i++)
        {
            int n = Mathf.Max(1, Mathf.CeilToInt(Vector3.Distance(puntos[i], puntos[i + 1]) / 0.1f));
            for (int k = 0; k <= n; k++)
            {
                var q = Vector3.Lerp(puntos[i], puntos[i + 1], k / (float)n);
                foreach (var c in Physics.OverlapCapsule(q + Vector3.up * 0.25f, q + Vector3.up * 1.55f, 0.2f, ~0, QueryTriggerInteraction.Ignore))
                    if (c.attachedRigidbody == null && c.GetComponentInParent<Unity.XR.CoreUtils.XROrigin>() == null &&
                        !c.name.StartsWith("Piso") && !c.name.StartsWith("Umbral")) ch.Add($"{c.name} en {V(q)}");
            }
            if (ch.Count > 4) break;
        }
        return ch;
    }

    // ==================================================================== utilidades
    static Transform Racks()
    {
        var dc = GameObject.Find("/DataCenter");
        return dc != null ? dc.transform.Find("Racks") : null;
    }

    static Transform Grupo(Transform padre, string n)
    {
        var t = new GameObject(n).transform;
        t.SetParent(padre, false);
        return t;
    }

    static GameObject Poner(string ruta, Transform padre, string nombre, Vector3 pos, Quaternion rot)
    {
        var asset = AssetDatabase.LoadAssetAtPath<GameObject>(ruta);
        if (asset == null) throw new FileNotFoundException("falta " + ruta);
        var go = (GameObject)PrefabUtility.InstantiatePrefab(asset, padre);
        go.name = nombre;
        go.transform.SetPositionAndRotation(pos, rot * asset.transform.rotation);
        Marcar(go.transform);
        return go;
    }

    static void Flags(GameObject go, StaticEditorFlags f)
    {
        foreach (var t in go.GetComponentsInChildren<Transform>(true)) { GameObjectUtility.SetStaticEditorFlags(t.gameObject, f); Marcar(t.gameObject); }
    }

    static void Apagar(AlmacenEstado e, GameObject go)
    {
        if (!go.activeSelf) return;
        go.SetActive(false);
        e.desactivados.Add(go);
        Marcar(go);
    }

    static void ApagarRenderer(AlmacenEstado e, Renderer r)
    {
        if (!r.enabled) return;
        r.enabled = false; e.renderersApagados.Add(r); Marcar(r);
    }

    static void ApagarCollider(AlmacenEstado e, Collider c)
    {
        if (!c.enabled) return;
        c.enabled = false; e.collidersApagados.Add(c); Marcar(c);
    }

    static void GuardarFlags(AlmacenEstado e, GameObject go)
    {
        e.objetosConFlags.Add(go);
        e.flagsOriginales.Add((int)GameObjectUtility.GetStaticEditorFlags(go));
    }

    static void Marcar(Object o)
    {
        EditorUtility.SetDirty(o);
        if (PrefabUtility.IsPartOfPrefabInstance(o)) PrefabUtility.RecordPrefabInstancePropertyModifications(o);
    }

    static IEnumerable<Vector3> Esquinas(Bounds b)
    {
        for (int i = 0; i < 8; i++)
            yield return b.center + Vector3.Scale(b.extents, new Vector3((i & 1) * 2 - 1, (i & 2) - 1, (i & 4) / 2 - 1));
    }

    static Bounds CajaMalla(Mesh m, Transform t)
    {
        var b = new Bounds(t.TransformPoint(m.bounds.center), Vector3.zero);
        foreach (var c in Esquinas(m.bounds)) b.Encapsulate(t.TransformPoint(c));
        return b;
    }

    static Bounds CajaDe(Transform raiz)
    {
        var mfs = raiz.GetComponentsInChildren<MeshFilter>(true).Where(f => f.sharedMesh != null).ToArray();
        if (mfs.Length == 0) return new Bounds(raiz.position, Vector3.zero);
        var b = CajaMalla(mfs[0].sharedMesh, mfs[0].transform);
        foreach (var f in mfs) b.Encapsulate(CajaMalla(f.sharedMesh, f.transform));
        return b;
    }

    // Caja de las mallas de 't' y sus hijos, en coordenadas locales de 't' (para el BoxCollider).
    static Bounds CajaLocal(Transform t)
    {
        var r = new Bounds(); bool primero = true;
        foreach (var f in t.GetComponentsInChildren<MeshFilter>(true))
        {
            if (f.sharedMesh == null) continue;
            foreach (var c in Esquinas(f.sharedMesh.bounds))
            {
                var q = t.InverseTransformPoint(f.transform.TransformPoint(c));
                if (primero) { r = new Bounds(q, Vector3.zero); primero = false; } else r.Encapsulate(q);
            }
        }
        return r;
    }

    // Rayo contra los triangulos de una malla (dos caras), en mundo.
    static bool Corta(Mesh m, Transform tr, Vector3 o, Vector3 d, float max)
    {
        var v = m.vertices;
        for (int i = 0; i < v.Length; i++) v[i] = tr.TransformPoint(v[i]);
        var t = m.triangles;
        for (int i = 0; i + 2 < t.Length; i += 3)
        {
            Vector3 a = v[t[i]], e1 = v[t[i + 1]] - a, e2 = v[t[i + 2]] - a;
            Vector3 h = Vector3.Cross(d, e2);
            float det = Vector3.Dot(e1, h);
            if (det > -1e-9f && det < 1e-9f) continue;
            Vector3 s = o - a, q = Vector3.Cross(s, e1);
            float u = Vector3.Dot(s, h) / det, w = Vector3.Dot(d, q) / det, k = Vector3.Dot(e2, q) / det;
            if (u >= -1e-4f && w >= -1e-4f && u + w <= 1.0001f && k >= 0f && k <= max) return true;
        }
        return false;
    }

    static string RutaDe(Transform t) => t.parent == null ? t.name : RutaDe(t.parent) + "/" + t.name;
    static string V(Vector3 v) => $"({v.x:0.00}; {v.y:0.00}; {v.z:0.00})";
}
#endif
