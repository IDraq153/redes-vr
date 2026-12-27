// =============================================================================
// RealismoDCBuilder.cs  -  REDES-VR (ambientacion realista del Data Center)
// Menu: REDES-VR > DC > Realismo >
//   1. Importar modelos   (Assets/Models/Realismo/*.fbx + texturas T_DCRealismo_*; materiales compartidos)
//   2. Colocar            (DataCenter.unity abierta, sin Play; idempotente: recrea SOLO la raiz "DC_Realismo")
//   3. Quitar             (borra DC_Realismo y reactiva lo que Colocar desactivo)
// No mueve nada existente. Desactiva (reversible) solo dos cosas que sustituye:
//   - DataCenter/Techo_Instalaciones/Bandeja_* (cajas de relleno)  -> bandejas escalerilla
//   - Ciego_U2 de Rack_A1 y Rack_A2 (DC_Rediseno)                  -> UPS de rack 2U
// Colocacion: tabla Plano (mundo), generada por src/plano.py. 'W' = pegado a la pared por raycast,
// 'T' = apoyado sobre los racks (altura medida). Las piezas estaticas se combinan por zona y material.
// Colisiones: cada hijo *_Colision pasa a BoxCollider (sin malla visible).
// Respaldo (1.a vez): Scenes/Respaldo/DataCenter_pre-realismo.unity. Informe: Logs/realismo_dc.txt
// Despues: Pulido > Iluminacion > 1. Preparar y 2. Hornear (antes wsl --shutdown).
// Si se vuelve a ejecutar "Montar DC", repetir "2. Colocar".
// =============================================================================
#if UNITY_EDITOR
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

public static class RealismoDCBuilder
{
    const string Raiz = "DC_Realismo";
    const string ModelDir = "Assets/Models/Realismo/";
    const string MatDir = "Assets/Models/Materials/";
    const string GenDir = "Assets/Models/Generados";
    const string BackupScene = "Assets/Scenes/Respaldo/DataCenter_pre-realismo.unity";
    const string Atlas = "DC_Realismo_Atlas", Poli = "DC_Policarbonato", Luz = "Luz_LED";

    // PLANO-INICIO
    const string Plano = @"
        Bandeja_Recta;Bandejas;-1.1;2.55;-3.5;0;1;-
        Bandeja_Recta;Bandejas;-1.1;2.55;-2.5;0;1;-
        Bandeja_Recta;Bandejas;-1.1;2.55;-1.5;0;1;-
        Bandeja_Recta;Bandejas;-1.1;2.55;-0.5;0;1;-
        Bandeja_Recta;Bandejas;-1.1;2.55;0.5;0;1;-
        Bandeja_Recta;Bandejas;-1.1;2.55;1.5;0;1;-
        Bandeja_Recta;Bandejas;-1.1;2.55;2.5;0;1;-
        Bandeja_Soporte;Bandejas;-1.1;2.55;-3.5;0;1;-
        Bandeja_Soporte;Bandejas;-1.1;2.55;-2;0;1;-
        Bandeja_Soporte;Bandejas;-1.1;2.55;-0.5;0;1;-
        Bandeja_Soporte;Bandejas;-1.1;2.55;1;0;1;-
        Bandeja_Soporte;Bandejas;-1.1;2.55;2.5;0;1;-
        Bandeja_Recta;Bandejas;1.1;2.55;-3.5;0;1;-
        Bandeja_Recta;Bandejas;1.1;2.55;-2.5;0;1;-
        Bandeja_Recta;Bandejas;1.1;2.55;-1.5;0;1;-
        Bandeja_Recta;Bandejas;1.1;2.55;-0.5;0;1;-
        Bandeja_Recta;Bandejas;1.1;2.55;0.5;0;1;-
        Bandeja_Recta;Bandejas;1.1;2.55;1.5;0;1;-
        Bandeja_Recta;Bandejas;1.1;2.55;2.5;0;1;-
        Bandeja_Soporte;Bandejas;1.1;2.55;-3.5;0;1;-
        Bandeja_Soporte;Bandejas;1.1;2.55;-2;0;1;-
        Bandeja_Soporte;Bandejas;1.1;2.55;-0.5;0;1;-
        Bandeja_Soporte;Bandejas;1.1;2.55;1;0;1;-
        Bandeja_Soporte;Bandejas;1.1;2.55;2.5;0;1;-
        Bandeja_Curva;Bandejas;-1.1;2.55;3;0;1;-
        Bandeja_Curva;Bandejas;0.8;2.55;3.3;90;1;-
        Bandeja_Recta;Bandejas;-0.4;2.55;3.3;90;0.8;-
        Bandeja_Recta;Bandejas;0.4;2.55;3.3;90;0.8;-
        Bandeja_Soporte;Bandejas;0;2.55;3.3;90;1;-
        Bandeja_Bajante;Bandejas;-1.25;2.549;-2.1;-90;1;-
        Bandeja_Bajante;Bandejas;-1.25;2.549;-1.5;-90;1;-
        Bandeja_Bajante;Bandejas;-1.25;2.549;-0.9;-90;1;-
        Bandeja_Bajante;Bandejas;1.25;2.549;-2.1;90;1;-
        Bandeja_Bajante;Bandejas;1.25;2.549;-0.9;90;1;-
        Bandeja_Bajante;Bandejas;1.25;2.549;0.3;90;1;-
        UPS_Rack_2U;Racks;-0.674;0.2333;-2.1;90;1;-
        UPS_Rack_2U;Racks;-0.674;0.2333;-1.5;90;1;-
        PDU_0U;Racks;-1.6;0.3;-1.92;-90;1;-
        PDU_0U;Racks;-1.6;0.3;-1.32;-90;1;-
        PDU_0U;Racks;-1.6;0.3;-0.72;-90;1;-
        Organizador_Vertical;Racks;-0.64;0.15;-2.362;90;1;-
        Organizador_Vertical;Racks;-0.64;0.15;-1.838;90;1;-
        Organizador_Vertical;Racks;-0.64;0.15;-1.238;90;1;-
        Organizador_Vertical;Racks;-0.64;0.15;-0.638;90;1;-
        Etiqueta_Bandera_1;Racks;-0.64;1.3;-2.362;0;1;-
        Etiqueta_Bandera_2;Racks;-0.64;1.02;-1.838;0;1;-
        Etiqueta_Bandera_3;Racks;-0.64;1.12;-1.238;0;1;-
        Etiqueta_Bandera_4;Racks;-0.64;1.24;-0.638;0;1;-
        Etiqueta_Bandera_5;Racks;-1.35;2.3;-2.055;-90;1;-
        Etiqueta_Bandera_6;Racks;-1.35;2.26;-1.455;-90;1;-
        Etiqueta_Bandera_7;Racks;-1.35;2.22;-0.855;-90;1;-
        Etiqueta_Bandera_8;Racks;-0.64;0.62;-2.362;0;1;-
        Baldosa_Perforada;Suelo;-0.3;0.009;-2.1;0;1;-
        Baldosa_Perforada;Suelo;0.3;0.009;-2.1;0;1;-
        Cerramiento_Techo;Cerramiento;0;2;-2.1;0;1;T
        Baldosa_Perforada;Suelo;-0.3;0.009;-1.5;0;1;-
        Baldosa_Perforada;Suelo;0.3;0.009;-1.5;0;1;-
        Cerramiento_Techo;Cerramiento;0;2;-1.5;0;1;T
        Baldosa_Perforada;Suelo;-0.3;0.009;-0.9;0;1;-
        Baldosa_Perforada;Suelo;0.3;0.009;-0.9;0;1;-
        Cerramiento_Techo;Cerramiento;0;2;-0.9;0;1;T
        Baldosa_Perforada;Suelo;-0.3;0.009;-0.3;0;1;-
        Baldosa_Perforada;Suelo;0.3;0.009;-0.3;0;1;-
        Cerramiento_Techo;Cerramiento;0;2;-0.3;0;1;T
        Baldosa_Perforada;Suelo;-0.3;0.009;0.3;0;1;-
        Baldosa_Perforada;Suelo;0.3;0.009;0.3;0;1;-
        Cerramiento_Techo;Cerramiento;0;2;0.3;0;1;T
        Baldosa_Perforada;Suelo;-0.3;0.009;0.9;0;1;-
        Baldosa_Perforada;Suelo;0.3;0.009;0.9;0;1;-
        Cerramiento_Techo;Cerramiento;0;2;0.9;0;1;T
        Baldosa_Perforada;Suelo;-0.3;0.009;1.5;0;1;-
        Baldosa_Perforada;Suelo;0.3;0.009;1.5;0;1;-
        Cerramiento_Techo;Cerramiento;0;2;1.5;0;1;T
        Baldosa_Perforada;Suelo;-0.3;0.009;2.1;0;1;-
        Baldosa_Perforada;Suelo;0.3;0.009;2.1;0;1;-
        Cerramiento_Techo;Cerramiento;0;2;2.1;0;1;T
        Cerramiento_Puerta;Cerramiento;0;0;-2.43;180;1;-
        Cerramiento_Puerta;Cerramiento;0;0;2.43;0;1;-
        Luminaria_LED;Techo;-2.25;3.2;-1.2;0;1;-
        Luminaria_LED;Techo;-2.25;3.2;1.2;0;1;-
        Luminaria_LED;Techo;2.25;3.2;-1.2;0;1;-
        Luminaria_LED;Techo;2.25;3.2;1.2;0;1;-
        Camara_Domo;Techo;-3.7;3.2;-4.7;45;1;-
        Camara_Domo;Techo;3.7;3.2;4.7;225;1;-
        Camara_Domo;Techo;0;3.2;-4.4;0;1;-
        Detector_Humo;Techo;-1.9;3.2;-2.5;0;1;-
        Detector_Humo;Techo;-1.9;3.2;2.5;0;1;-
        Detector_Humo;Techo;1.9;3.2;-2.5;0;1;-
        Detector_Humo;Techo;1.9;3.2;2.5;0;1;-
        Boquilla_Gas;Techo;-1.9;3.2;0;0;1;-
        Boquilla_Gas;Techo;1.9;3.2;0;0;1;-
        Boquilla_Gas;Techo;0;3.2;-3;0;1;-
        Boquilla_Gas;Techo;0;3.2;3;0;1;-
        Lector_Acceso;Sala;0.66;1.15;-5;0;1;W
        Lector_Acceso;Sala;-0.72;1.2;-5.2;180;1;W
        Pulsador_Extincion;Sala;0.66;1.4;-5;0;1;W
        Letrero_Gas;Sala;0.66;1.52;-5;0;1;W
        Sensor_TH;Sala;-4;1.5;0;90;1;W
        Sensor_TH;Sala;4;1.5;-2;-90;1;W
        Tablero_Electrico;Sala;4;0;1.6;-90;1;W
        UPS_Pie;Sala;3.55;0;0.3;-90;1;-
        Crash_Cart;Sala;-2.5;0;0.7;-90;1;-
        Caja_Herramientas;Sala;-2.5;0.2625;0.7;-90;1;-
        Escalera_Pequena;Sala;-3.6;0;2.4;90;1;-";
    // PLANO-FIN

    struct Fila { public string modelo, zona, modo; public Vector3 pos; public float yaw, sz; }

    static StringBuilder log;

    static List<Fila> Filas()
    {
        var c = CultureInfo.InvariantCulture;
        return Plano.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Select(l => l.Split(';'))
            .Select(a => new Fila
            {
                modelo = a[0], zona = a[1],
                pos = new Vector3(float.Parse(a[2], c), float.Parse(a[3], c), float.Parse(a[4], c)),
                yaw = float.Parse(a[5], c), sz = float.Parse(a[6], c), modo = a[7]
            }).ToList();
    }

    // ------------------------------------------------------------------ 1. importar
    [MenuItem("REDES-VR/DC/Realismo/1. Importar modelos", false, 140)]
    public static void Importar()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) { EditorUtility.DisplayDialog("Realismo", "Deten el Play primero.", "OK"); return; }
        log = new StringBuilder("Importar realismo DC  " + System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\n");
        ImportarInterno();
        Escribir();
    }

    static bool ImportarInterno()
    {
        var modelos = Filas().Select(f => f.modelo).Distinct().ToList();
        var faltan = modelos.Where(m => !File.Exists(ModelDir + m + ".fbx")).ToList();
        if (faltan.Count > 0) { log.AppendLine("FALTAN en " + ModelDir + ": " + string.Join(", ", faltan)); return false; }

        var color = Textura("T_DCRealismo_Atlas_1K.png", TextureImporterType.Default, true);
        var normal = Textura("T_DCRealismo_N_1K.png", TextureImporterType.NormalMap, false);
        var mask = Textura("T_DCRealismo_Mask_1K.png", TextureImporterType.Default, false);
        var emis = Textura("T_DCRealismo_Emis_1K.png", TextureImporterType.Default, true);
        if (color == null || normal == null || mask == null || emis == null) return false;

        var mats = Materiales(color, normal, mask, emis);
        foreach (var n in modelos)
        {
            string p = ModelDir + n + ".fbx";
            var mi = AssetImporter.GetAtPath(p) as ModelImporter;
            if (mi == null) { log.AppendLine("No es un modelo: " + p); return false; }
            mi.globalScale = 1f; mi.useFileScale = true;
            mi.importCameras = false; mi.importLights = false; mi.importAnimation = false;
            mi.materialImportMode = ModelImporterMaterialImportMode.ImportViaMaterialDescription;
            mi.generateSecondaryUV = false;              // traen UV2 de Blender
            mi.isReadable = true;                        // necesario para combinar mallas
            mi.SaveAndReimport();
            var map = mi.GetExternalObjectMap();
            bool cambiado = false;
            foreach (var src in AssetDatabase.LoadAllAssetRepresentationsAtPath(p).OfType<Material>())
            {
                if (!mats.TryGetValue(src.name, out var destino)) { log.AppendLine($"AVISO: {n} trae el material inesperado {src.name}"); continue; }
                var id = new AssetImporter.SourceAssetIdentifier(typeof(Material), src.name);
                if (!map.TryGetValue(id, out var cur) || cur != destino) { mi.AddRemap(id, destino); cambiado = true; }
            }
            if (cambiado) mi.SaveAndReimport();
            log.AppendLine($"{n}: importado{(cambiado ? " + remap" : "")}");
        }
        AssetDatabase.SaveAssets();
        return true;
    }

    static Texture2D Textura(string nombre, TextureImporterType tipo, bool srgb)
    {
        string p = ModelDir + nombre;
        var ti = AssetImporter.GetAtPath(p) as TextureImporter;
        if (ti == null) { log.AppendLine("FALTA textura " + p); return null; }
        ti.textureType = tipo;
        if (tipo == TextureImporterType.Default) ti.sRGBTexture = srgb;
        ti.alphaSource = TextureImporterAlphaSource.FromInput;
        ti.alphaIsTransparency = false;
        ti.maxTextureSize = 1024;
        ti.mipmapEnabled = true;
        ti.anisoLevel = 4;
        ti.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<Texture2D>(p);
    }

    static Material Cargar(string nombre, out bool nuevo)
    {
        string p = MatDir + nombre + ".mat";
        var m = AssetDatabase.LoadAssetAtPath<Material>(p);
        nuevo = m == null;
        if (nuevo)
        {
            m = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = nombre };
            AssetDatabase.CreateAsset(m, p);
            log.AppendLine("Material creado: " + nombre);
        }
        return m;
    }

    static Dictionary<string, Material> Materiales(Texture2D color, Texture2D normal, Texture2D mask, Texture2D emis)
    {
        var a = Cargar(Atlas, out _);
        a.SetTexture("_BaseMap", color);
        a.SetColor("_BaseColor", Color.white);
        a.SetTexture("_BumpMap", normal); a.EnableKeyword("_NORMALMAP");
        a.SetTexture("_MetallicGlossMap", mask); a.EnableKeyword("_METALLICSPECGLOSSMAP");
        a.SetFloat("_Smoothness", 1f);
        a.SetTexture("_EmissionMap", emis); a.SetColor("_EmissionColor", Color.white * 1.3f); a.EnableKeyword("_EMISSION");
        a.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None;   // las pantallas no iluminan el horneado
        EditorUtility.SetDirty(a);

        var v = Cargar(Poli, out _);
        v.SetFloat("_Surface", 1f); v.SetFloat("_Blend", 0f); v.SetFloat("_ZWrite", 0f);
        v.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha); v.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
        v.SetOverrideTag("RenderType", "Transparent");
        v.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        v.renderQueue = (int)RenderQueue.Transparent;
        v.SetColor("_BaseColor", new Color(0.62f, 0.78f, 0.88f, 0.16f));
        v.SetFloat("_Smoothness", 0.85f); v.SetFloat("_Metallic", 0f);
        v.SetShaderPassEnabled("ShadowCaster", false);
        v.SetShaderPassEnabled("DepthOnly", false);
        EditorUtility.SetDirty(v);

        var l = Cargar(Luz, out bool nuevaLuz);          // si ya existe (aula), no se toca
        if (nuevaLuz)
        {
            l.SetColor("_BaseColor", new Color(0.95f, 0.95f, 0.92f));
            l.EnableKeyword("_EMISSION"); l.SetColor("_EmissionColor", new Color(3f, 2.9f, 2.75f));
            l.globalIlluminationFlags = MaterialGlobalIlluminationFlags.BakedEmissive;
            EditorUtility.SetDirty(l);
        }
        return new Dictionary<string, Material> { { Atlas, a }, { Poli, v }, { Luz, l } };
    }

    // ------------------------------------------------------------------ 2. colocar
    [MenuItem("REDES-VR/DC/Realismo/2. Colocar", false, 141)]
    public static void Colocar()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) { EditorUtility.DisplayDialog("Realismo", "Deten el Play primero.", "OK"); return; }
        var scene = EditorSceneManager.GetActiveScene();
        if (!scene.path.EndsWith("DataCenter.unity")) { EditorUtility.DisplayDialog("Realismo", "Abre Assets/Scenes/DataCenter.unity.", "OK"); return; }
        log = new StringBuilder("Colocar realismo DC  " + System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + scene.path + "\n");
        var dc = GameObject.Find("/DataCenter");
        var racks = dc != null ? dc.transform.Find("Racks") : null;
        if (racks == null) { log.AppendLine("ERROR: no encuentro DataCenter/Racks (no se toca nada)"); Escribir(); return; }
        if (!ImportarInterno()) { Escribir(); return; }

        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(BackupScene) == null)
        {
            if (!AssetDatabase.IsValidFolder("Assets/Scenes/Respaldo")) AssetDatabase.CreateFolder("Assets/Scenes", "Respaldo");
            EditorSceneManager.SaveScene(scene);
            AssetDatabase.CopyAsset(scene.path, BackupScene);
            log.AppendLine("Respaldo: " + BackupScene);
        }

        var vieja = GameObject.Find(Raiz);
        if (vieja != null) Object.DestroyImmediate(vieja);
        Sustituidos(true);                  // estado original antes de volver a sustituir
        Sustituidos(false);
        Comprobar(racks);
        Physics.SyncTransforms();

        var root = new GameObject(Raiz).transform;
        var zonas = new Dictionary<string, Transform>();
        float techoRacks = AlturaRacks(racks);
        var piezas = new List<(Fila f, GameObject go)>();
        foreach (var f in Filas())
        {
            if (!zonas.TryGetValue(f.zona, out var z)) { z = new GameObject(f.zona).transform; z.SetParent(root, false); zonas[f.zona] = z; }
            var go = Instanciar(f, z, techoRacks);
            if (go != null) piezas.Add((f, go));
        }
        log.AppendLine($"Piezas colocadas: {piezas.Count} (techo de racks a y = {techoRacks:0.000})");

        Physics.SyncTransforms();
        ProbarPuertos(piezas.Select(p => p.go));
        ProbarPaso();
        Combinar(zonas);

        var rs = root.GetComponentsInChildren<MeshRenderer>(true);
        long tris = 0; int lotes = 0;
        foreach (var r in rs)
        {
            var m = r.GetComponent<MeshFilter>().sharedMesh;
            for (int s = 0; s < m.subMeshCount; s++) { tris += (long)m.GetIndexCount(s) / 3; lotes++; }
        }
        log.AppendLine($"Resultado: {rs.Length} renderers, {lotes} submallas (draw calls base, sin sombras; presupuesto +40), {tris:N0} tris (presupuesto 25.000)");
        PuertasBuilder.Configurar(log);
        log.AppendLine("Repetir Pulido > Iluminacion > 1. Preparar y 2. Hornear.");

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        AssetDatabase.SaveAssets();
        Selection.activeTransform = root;
        Escribir();
    }

    [MenuItem("REDES-VR/DC/Realismo/3. Quitar", false, 142)]
    public static void Quitar()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) { EditorUtility.DisplayDialog("Realismo", "Deten el Play primero.", "OK"); return; }
        log = new StringBuilder("Quitar realismo DC  " + System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\n");
        var r = GameObject.Find(Raiz);
        if (r != null) Object.DestroyImmediate(r);
        Sustituidos(true);
        var scene = EditorSceneManager.GetActiveScene();
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        log.AppendLine("DC_Realismo borrado y originales reactivados (re-hornear).");
        Escribir();
    }

    // ------------------------------------------------------------------ piezas
    /// <summary>activo = false oculta lo que se sustituye; true lo restaura.</summary>
    static void Sustituidos(bool activo)
    {
        var dc = GameObject.Find("/DataCenter");
        var techo = dc != null ? dc.transform.Find("Techo_Instalaciones") : null;
        int n = 0;
        if (techo != null)
            foreach (Transform c in techo)
                if (c.name.StartsWith("Bandeja_")) { c.gameObject.SetActive(activo); n++; }
        var red = GameObject.Find("DC_Rediseno");
        foreach (var ruta in new[] { "Rack_A1_Nucleo/Paneles_Ciegos/Ciego_U2", "Rack_A2_Servidores/Paneles_Ciegos/Ciego_U2" })
        {
            var t = red != null ? red.transform.Find(ruta) : null;
            if (t != null) { t.gameObject.SetActive(activo); n++; }
            else log.AppendLine("AVISO: no encuentro DC_Rediseno/" + ruta);
        }
        log.AppendLine($"Originales {(activo ? "reactivados" : "sustituidos (desactivados)")}: {n}");
    }

    static void Comprobar(Transform racks)
    {
        for (int i = 1; i <= 3; i++)
        {
            var r = racks.Find("Rack_A" + i);
            var esperado = new Vector3(-1.1f, 0f, -2.1f + (i - 1) * 0.6f);
            if (r == null || (r.position - esperado).magnitude > 0.02f || Vector3.Angle(r.forward, Vector3.right) > 1f)
                log.AppendLine($"AVISO: Rack_A{i} no esta donde dice el plano ({esperado}, frente +X): revisar PDU/UPS/organizadores");
        }
    }

    static float AlturaRacks(Transform racks)
    {
        float y = 2.0f;
        var red = GameObject.Find("DC_Rediseno");
        if (red != null)
            foreach (Transform c in red.transform)
                if (c.name.EndsWith("_Cerrado"))
                    foreach (var r in c.GetComponentsInChildren<MeshRenderer>())
                        y = Mathf.Max(y, r.bounds.max.y);
        if (y > 2.1f) { log.AppendLine($"AVISO: racks de {y:0.00} m, mas altos que las puertas del cerramiento (2,04 m)"); }
        return y;
    }

    static GameObject Instanciar(Fila f, Transform parent, float techoRacks)
    {
        var asset = AssetDatabase.LoadAssetAtPath<GameObject>(ModelDir + f.modelo + ".fbx");
        if (asset == null) { log.AppendLine("FALTA " + f.modelo); return null; }
        var go = (GameObject)PrefabUtility.InstantiatePrefab(asset, parent);
        PrefabUtility.UnpackPrefabInstance(go, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
        go.name = f.modelo;
        var rot = Quaternion.Euler(0f, f.yaw, 0f);
        Vector3 p = f.pos;
        if (f.modo == "T") p.y = techoRacks;
        if (f.modo == "W") p = Ajustar(p, rot * Vector3.forward, f.modelo == "Tablero_Electrico" ? 1.0f : 0f, f.modelo);
        go.transform.SetPositionAndRotation(p, rot);
        go.transform.localScale = new Vector3(1f, 1f, f.sz);

        // Convencion de ejes: Ref_Frente tiene que quedar en +Z local
        var refT = go.transform.Find("Ref_Frente");
        if (refT != null && Vector3.Dot(refT.position - p, rot * Vector3.forward) < 0f)
        {
            go.transform.rotation = rot * Quaternion.Euler(0f, 180f, 0f);
            log.AppendLine($"AVISO: {f.modelo} importado mirando a -Z; girado 180 (revisar ejes del FBX)");
        }

        var hoja = go.transform.Find("Puerta_Hoja");
        var abierta = go.transform.Find("Hoja_Abierta");
        if (hoja != null && abierta != null) hoja.position = abierta.position;   // puerta abierta: paso libre 1,08 m

        foreach (var t in go.GetComponentsInChildren<Transform>(true))
        {
            if (!t.name.EndsWith("_Colision")) continue;
            var mf = t.GetComponent<MeshFilter>();
            if (mf == null || mf.sharedMesh == null) continue;
            var b = mf.sharedMesh.bounds;
            Object.DestroyImmediate(t.GetComponent<MeshRenderer>());
            Object.DestroyImmediate(mf);
            var bc = t.gameObject.AddComponent<BoxCollider>();
            bc.center = b.center; bc.size = b.size;
        }
        return go;
    }

    /// <summary>Pega el punto a la pared: raycast desde 'p + n*0,15' hacia -n (mismo metodo que DetallesBuilder).</summary>
    static Vector3 Ajustar(Vector3 p, Vector3 n, float alto, string nombre)
    {
        Vector3 o = p + n * 0.15f + Vector3.up * alto;
        var hits = Physics.RaycastAll(o, -n, 0.45f, ~0, QueryTriggerInteraction.Ignore)
                          .Where(h => h.collider.attachedRigidbody == null && Vector3.Angle(h.normal, n) < 30f &&
                                      h.collider.name.StartsWith("Pared"))
                          .OrderBy(h => h.distance).ToArray();
        if (hits.Length == 0) { log.AppendLine($"  {nombre}: SIN PARED en {p} (posicion del plano)"); return p; }
        float delta = hits[0].distance - 0.15f;
        log.AppendLine($"  {nombre}: pegado a {hits[0].collider.name} ({delta * 100f:+0.0;-0.0} cm)");
        return p - n * delta;
    }

    // ------------------------------------------------------------------ combinar
    static void Combinar(Dictionary<string, Transform> zonas)
    {
        if (!AssetDatabase.IsValidFolder(GenDir)) AssetDatabase.CreateFolder("Assets/Models", "Generados");
        var estatico = StaticEditorFlags.BatchingStatic | StaticEditorFlags.ContributeGI |
                       StaticEditorFlags.ReflectionProbeStatic | StaticEditorFlags.OccludeeStatic;
        foreach (var kv in zonas)
        {
            bool conUv2 = kv.Key == "Sala" || kv.Key == "Suelo" || kv.Key == "Cerramiento";
            var porMat = new Dictionary<Material, List<CombineInstance>>();
            foreach (var mf in kv.Value.GetComponentsInChildren<MeshFilter>(true).ToArray())
            {
                if (mf.name == "Puerta_Hoja") continue;                // queda suelta (se puede animar despues)
                var mr = mf.GetComponent<MeshRenderer>();
                if (mr == null || mf.sharedMesh == null) continue;
                var ms = mr.sharedMaterials;
                for (int s = 0; s < mf.sharedMesh.subMeshCount && s < ms.Length; s++)
                {
                    if (!porMat.TryGetValue(ms[s], out var l)) porMat[ms[s]] = l = new List<CombineInstance>();
                    l.Add(new CombineInstance { mesh = mf.sharedMesh, subMeshIndex = s, transform = mf.transform.localToWorldMatrix });
                }
                Object.DestroyImmediate(mr);
                Object.DestroyImmediate(mf);
            }

            Vector3 ancla = kv.Key == "Racks" ? new Vector3(-2.0f, 1.2f, -1.5f)
                          : kv.Key == "Sala" ? new Vector3(-2.5f, 1.5f, 0f)
                          : kv.Key == "Cerramiento" ? new Vector3(0f, 1.5f, 0f) : new Vector3(0f, 2.8f, 0f);
            var anchor = new GameObject("Ancla_Probes").transform;
            anchor.SetParent(kv.Value, false); anchor.position = ancla;

            foreach (var pm in porMat)
            {
                string nombre = $"Realismo_{kv.Key}_{pm.Key.name}";
                var mesh = new Mesh { name = nombre, indexFormat = IndexFormat.UInt32 };
                mesh.CombineMeshes(pm.Value.ToArray(), true, true);
                bool vidrio = pm.Key.name == Poli;
                if (conUv2 && !vidrio) Unwrapping.GenerateSecondaryUVSet(mesh);
                else mesh.uv2 = null;
                mesh.RecalculateBounds();

                string path = $"{GenDir}/{nombre}.asset";
                var ex = AssetDatabase.LoadAssetAtPath<Mesh>(path);
                if (ex != null) { ex.Clear(); EditorUtility.CopySerialized(mesh, ex); mesh = ex; EditorUtility.SetDirty(ex); }
                else AssetDatabase.CreateAsset(mesh, path);

                var go = new GameObject(nombre, typeof(MeshFilter), typeof(MeshRenderer));
                go.transform.SetParent(kv.Value, false);
                go.GetComponent<MeshFilter>().sharedMesh = mesh;
                var r = go.GetComponent<MeshRenderer>();
                r.sharedMaterial = pm.Key;
                r.shadowCastingMode = vidrio || kv.Key == "Techo" || kv.Key == "Bandejas" ? ShadowCastingMode.Off : ShadowCastingMode.On;
                r.probeAnchor = anchor;
                if (!vidrio) GameObjectUtility.SetStaticEditorFlags(go, estatico);
                log.AppendLine($"  {nombre}: {mesh.GetIndexCount(0) / 3} tris{(conUv2 && !vidrio ? " (UV2)" : " (light probes)")}");
            }
        }
    }

    // ------------------------------------------------------------------ validacion
    // Ningun renderer nuevo dentro de la caja 4 x 4 x 25 cm delante de cada puerto de los racks del DC.
    static void ProbarPuertos(IEnumerable<GameObject> piezas)
    {
        var nuevos = piezas.SelectMany(g => g.GetComponentsInChildren<MeshRenderer>(true)).ToArray();
        int probados = 0; var tapados = new List<string>();
        foreach (var p in Object.FindObjectsByType<PortSocket>(FindObjectsInactive.Exclude))
        {
            var pos = p.transform.position;
            if (Mathf.Abs(pos.x + 0.67f) > 0.08f || pos.z < -2.45f || pos.z > -0.55f) continue;   // frente de A1..A3
            probados++;
            var caja = new Bounds(pos + Vector3.right * 0.15f, new Vector3(0.25f, 0.04f, 0.04f));
            foreach (var r in nuevos)
                if (r.bounds.Intersects(caja)) tapados.Add($"{p.deviceId}/{p.portName} por {r.transform.root.name}/{r.name}");
        }
        log.AppendLine($"Puertos de A1..A3: {probados} probados, " + (tapados.Count == 0 ? "ninguno tapado" : "TAPADOS: " + string.Join(", ", tapados)));
    }

    // Capsula r 0,2 (como DCRedisenoBuilder.PruebaPaso), de la entrada al fondo cruzando las dos puertas.
    static void ProbarPaso()
    {
        foreach (float x in new[] { 0f, -0.3f, 0.3f })
        {
            var ch = new HashSet<string>();
            for (float z = -2.9f; z <= 2.9f; z += 0.1f)
                foreach (var c in Physics.OverlapCapsule(new Vector3(x, 0.25f, z), new Vector3(x, 1.55f, z), 0.2f, ~0, QueryTriggerInteraction.Ignore))
                    if (c.attachedRigidbody == null && c.GetComponentInParent<Unity.XR.CoreUtils.XROrigin>() == null &&
                        !c.name.StartsWith("Piso")) ch.Add(c.name);
            log.AppendLine($"Paso pasillo frio x={x:+0.0;-0.0;0}: " + (ch.Count == 0 ? "LIBRE" : "CHOCA con " + string.Join(", ", ch)));
        }
    }

    static void Escribir()
    {
        string f = Path.GetFullPath(Path.Combine(Application.dataPath, "../Logs/realismo_dc.txt"));
        Directory.CreateDirectory(Path.GetDirectoryName(f));
        File.WriteAllText(f, log.ToString());
        Debug.Log("[Realismo] " + log);
    }
}
#endif
