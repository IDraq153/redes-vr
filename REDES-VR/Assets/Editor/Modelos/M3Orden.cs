// =============================================================================
// M3Orden.cs  -  REDES-VR (M3: orden en los racks)
// Menu REDES-VR > Modelos > M3 Orden racks > 1. Aplicar / 2. Informe / 3. Revertir
// Aplicar es idempotente (primero revierte). No borra objetos de la escena: apaga lo que sustituye.
// Repetir despues de "Montar aula", "Montar DC" o "DC > Realismo > Colocar".
// Respaldo (1.a vez): Scenes/Respaldo/DataCenter_pre-M3.unity. Informe: Logs/m3_orden.txt
// =============================================================================
#if UNITY_EDITOR
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

public static class M3Orden
{
    const string Raiz = "M3_Orden";
    const string Dir = "Assets/Models/M3/";
    const string MatDir = "Assets/Models/Materials/";
    const string GenDir = "Assets/Models/Generados";
    const string Respaldo = "Assets/Scenes/Respaldo/DataCenter_pre-M3.unity";
    const float PuertaAvance = 0.065f;   // cara interior de la hoja a 95 mm de los equipos
    const float PuertaModelada = 0.045f;  // avance con el que se exporto M3_Puerta / M3_Marco_Puerta
    const float U = 0.04445f;
    static readonly Vector3 FrenteAula = new Vector3(0, 0, -1), FrenteDC = new Vector3(1, 0, 0);
    const float CaraAula = -12.320f, CaraDC = -0.674f;
    static readonly string[] Modelos = { "M3_Organizador_1U", "M3_Vertical_DC", "M3_Vertical_Aula", "M3_Ciego_1U", "M3_Mazos_Aula", "M3_Mazos_DC", "M3_Marco_Puerta", "M3_Puerta" };

    static StringBuilder log;

    static bool Listo()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) { EditorUtility.DisplayDialog("M3", "Deten el Play primero.", "OK"); return false; }
        if (!EditorSceneManager.GetActiveScene().path.EndsWith("DataCenter.unity")) { EditorUtility.DisplayDialog("M3", "Abre Assets/Scenes/DataCenter.unity.", "OK"); return false; }
        return true;
    }

    static void Escribir()
    {
        Directory.CreateDirectory("Logs");
        File.WriteAllText("Logs/m3_orden.txt", log.ToString());
        Debug.Log(log.ToString());
    }

    // ------------------------------------------------------------------ 1. aplicar
    [MenuItem("REDES-VR/Modelos/M3 Orden racks/1. Aplicar", false, 230)]
    public static void Aplicar()
    {
        if (!Listo()) return;
        log = new StringBuilder("M3 Aplicar  " + System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\n");
        var scene = EditorSceneManager.GetActiveScene();
        var mats = Importar();
        if (mats == null) { Escribir(); return; }

        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(Respaldo) == null)
        {
            if (!AssetDatabase.IsValidFolder("Assets/Scenes/Respaldo")) AssetDatabase.CreateFolder("Assets/Scenes", "Respaldo");
            EditorSceneManager.SaveScene(scene);
            AssetDatabase.CopyAsset(scene.path, Respaldo);
            log.AppendLine("Respaldo: " + Respaldo);
        }

        RevertirInterno();
        var root = new GameObject(Raiz).transform;
        var estado = root.gameObject.AddComponent<M3Estado>();
        var aula = Hijo(root, "Aula");
        var dc = Hijo(root, "DC");
        var aulaLab = GameObject.Find("/Aula_Lab");
        var red = GameObject.Find("/DC_Rediseno");

        // ---- aula
        if (aulaLab != null)
        {
            Puerta(estado, aulaLab.transform, root, mats);
            Apagar(estado, Buscar(aulaLab.transform, "Cables_Aula", true));
            var org = Buscar(aulaLab.transform, "Organizador_1U", false);
            if (org != null) Apagar(estado, org.GetComponentsInChildren<MeshRenderer>(true));
            Pieza("M3_Organizador_1U", aula, new Vector3(-4.5f, 1.5055f, CaraAula), FrenteAula);
            Pieza("M3_Vertical_Aula", aula, new Vector3(-4.235f, 0, CaraAula), FrenteAula);
            Pieza("M3_Vertical_Aula", aula, new Vector3(-4.765f, 0, CaraAula), FrenteAula);
            Mundo("M3_Mazos_Aula", aula);
            Pasacables(aula);
        }
        else log.AppendLine("AVISO: no existe /Aula_Lab (parte del aula omitida)");

        // ---- data center
        if (red != null)
        {
            var a1 = red.transform.Find("Rack_A1_Nucleo");
            foreach (var n in new[] { "Organizador_U28", "Organizador_U25" })
            {
                var t = a1 != null ? a1.Find(n) : null;
                if (t != null) Apagar(estado, t.GetComponentsInChildren<MeshRenderer>(true));
                else log.AppendLine("AVISO: no encuentro " + n);
            }
            Pieza("M3_Organizador_1U", dc, new Vector3(CaraDC, AlturaU(28), -2.1f), FrenteDC);
            Pieza("M3_Organizador_1U", dc, new Vector3(CaraDC, AlturaU(25), -2.1f), FrenteDC);
            // A2 (U22) y A3 (U25): organizador nuevo en el sitio de un ciego de 2U + ciego de 1U encima
            NuevoOrganizador(estado, dc, red.transform, "Rack_A2_Servidores/Paneles_Ciegos/Ciego_U22", 22, -1.5f);
            NuevoOrganizador(estado, dc, red.transform, "Rack_A3_Lab/Paneles_Ciegos/Ciego_U25", 25, -0.9f);
            foreach (var z in new[] { -2.362f, -1.838f, -1.238f, -0.638f })
                Pieza("M3_Vertical_DC", dc, new Vector3(CaraDC, 0, z), FrenteDC);
            Mundo("M3_Mazos_DC", dc);
        }
        else log.AppendLine("AVISO: no existe /DC_Rediseno (parte del DC omitida)");

        SinTiras(estado);
        Rutas(root);
        Combinar(aula, "M3_Combinado_Aula", new Vector3(-4.5f, 1.3f, -12.7f), mats);
        Combinar(dc, "M3_Combinado_DC", new Vector3(-0.3f, 1.3f, -1.5f), mats);

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        AssetDatabase.SaveAssets();
        InformeInterno();
        Escribir();
    }

    static float AlturaU(int u) => 0.1f + (u + 0.5f) * U;

    static Transform Hijo(Transform p, string n)
    {
        var t = new GameObject(n).transform;
        t.SetParent(p, false);
        return t;
    }

    static Transform Buscar(Transform r, string nombre, bool conMalla) =>
        r.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == nombre && (!conMalla || t.GetComponent<MeshRenderer>() != null));

    static void Apagar(M3Estado e, Transform t)
    {
        if (t == null) { log.AppendLine("AVISO: falta un original que sustituir"); return; }
        Apagar(e, t.GetComponents<MeshRenderer>());
    }
    static void Apagar(M3Estado e, MeshRenderer[] rs)
    {
        foreach (var r in rs)
        {
            if (!r.enabled) continue;
            r.enabled = false;
            e.renderersApagados.Add(r);
            log.AppendLine("  apagado: " + Ruta(r.transform));
        }
    }
    static string Ruta(Transform t) => t.parent == null ? t.name : Ruta(t.parent) + "/" + t.name;

    static void NuevoOrganizador(M3Estado e, Transform padre, Transform red, string ciego, int u, float z)
    {
        var c = red.Find(ciego);
        if (c == null) { log.AppendLine("AVISO: no encuentro DC_Rediseno/" + ciego + " (sin organizador nuevo en ese rack)"); return; }
        if (c.gameObject.activeSelf) { c.gameObject.SetActive(false); e.desactivados.Add(c.gameObject); }
        var org = Pieza("M3_Organizador_1U", padre, new Vector3(CaraDC, AlturaU(u), z), FrenteDC);
        var col = org != null ? Buscar(org.transform, "Org_Colision", false) : null;
        if (col != null && col.GetComponent<BoxCollider>() == null) col.gameObject.AddComponent<BoxCollider>();
        Pieza("M3_Ciego_1U", padre, new Vector3(CaraDC, AlturaU(u + 1), z), FrenteDC);
    }

    static GameObject Instanciar(string modelo, Transform padre)
    {
        var asset = AssetDatabase.LoadAssetAtPath<GameObject>(Dir + modelo + ".fbx");
        if (asset == null) { log.AppendLine("FALTA " + Dir + modelo + ".fbx"); return null; }
        var go = (GameObject)PrefabUtility.InstantiatePrefab(asset);
        go.transform.SetParent(padre, false);
        go.name = modelo;
        return go;
    }
    static GameObject Pieza(string modelo, Transform padre, Vector3 pos, Vector3 frente)
    {
        var go = Instanciar(modelo, padre);
        if (go != null) go.transform.SetPositionAndRotation(pos, Quaternion.LookRotation(frente) * go.transform.rotation);
        return go;
    }
    static GameObject Mundo(string modelo, Transform padre) => Instanciar(modelo, padre);    // vertices ya en mundo

    // ------------------------------------------------------------------ puerta
    static void Puerta(M3Estado e, Transform aulaLab, Transform root, Dictionary<string, Material> mats)
    {
        var p = Buscar(aulaLab, "Gabinete_Rack_Puerta", false);
        if (p == null) { log.AppendLine("AVISO: falta Gabinete_Rack_Puerta"); return; }
        e.puerta = p;
        e.puertaPosicion = p.localPosition;
        p.position += FrenteAula * PuertaAvance;               // RackDoor solo guarda la rotacion
        Apagar(e, p.GetComponents<MeshRenderer>());

        var nueva = Instanciar("M3_Puerta", root);
        if (nueva != null)
        {
            var go = new GameObject("M3_Puerta_Hoja");
            go.transform.SetParent(p, true);
            foreach (var mf in nueva.GetComponentsInChildren<MeshFilter>(true))
            {
                var pieza = new GameObject(mf.name, typeof(MeshFilter), typeof(MeshRenderer));
                pieza.layer = p.gameObject.layer;
                pieza.transform.SetPositionAndRotation(mf.transform.position, mf.transform.rotation);
                pieza.transform.localScale = mf.transform.lossyScale;
                pieza.transform.position += FrenteAula * (PuertaAvance - PuertaModelada);
                pieza.transform.SetParent(go.transform, true);
                pieza.GetComponent<MeshFilter>().sharedMesh = mf.sharedMesh;
                pieza.GetComponent<MeshRenderer>().sharedMaterials = mf.GetComponent<MeshRenderer>().sharedMaterials;
            }
            Object.DestroyImmediate(nueva);
            e.creadosFuera.Add(go);
        }

        // marco fijo que cierra el hueco que deja la puerta adelantada (malla + colliders)
        var marco = Instanciar("M3_Marco_Puerta", Hijo(root, "Aula_Marco"));
        const float fondoMarco = 0.045f + PuertaAvance - PuertaModelada;   // llega hasta la hoja sin hueco
        if (marco != null)
        {
            // el marco son 4 perfiles lisos: se estira en fondo desde su cara trasera (z = -12.350)
            var w = marco.transform.parent;
            marco.transform.SetParent(null, true);
            w.position = new Vector3(0f, 0f, -12.350f);
            marco.transform.SetParent(w, true);
            w.localScale = new Vector3(1f, 1f, fondoMarco / 0.045f);
            w.SetParent(root.Find("Aula"), true);
        }
        var cols = Hijo(root, "Marco_Colision");
        Caja(cols, "Lado_Izq", new Vector3(-4.792f, 1.042f, -12.350f - fondoMarco * 0.5f), new Vector3(0.016f, 1.884f, fondoMarco));
        Caja(cols, "Lado_Der", new Vector3(-4.208f, 1.042f, -12.350f - fondoMarco * 0.5f), new Vector3(0.016f, 1.884f, fondoMarco));
        Caja(cols, "Arriba", new Vector3(-4.5f, 1.992f, -12.350f - fondoMarco * 0.5f), new Vector3(0.6f, 0.016f, fondoMarco));
        Caja(cols, "Abajo", new Vector3(-4.5f, 0.05f, -12.350f - fondoMarco * 0.5f), new Vector3(0.6f, 0.1f, fondoMarco));
        log.AppendLine($"Puerta del rack del aula: adelantada {PuertaAvance * 1000:0} mm, malla perforada y marco fijo.");
    }

    static void Caja(Transform p, string n, Vector3 centro, Vector3 medida)
    {
        var t = Hijo(p, n);
        t.position = centro;
        t.gameObject.AddComponent<BoxCollider>().size = medida;
    }

    // ------------------------------------------------------------------ pasacables de la base
    // Dos por canal: boca encima del travesano inferior (y = 0.10) y manguito al frente (y = 0.03).
    // Va en la malla combinada (material M3_Orden, color PLASTICO de la paleta): sin draw calls extra.
    static void Pasacables(Transform padre)
    {
        var v = new List<Vector3>(); var tri = new List<int>();
        int[] caras = { 0,2,3, 0,3,1, 4,5,7, 4,7,6, 0,1,5, 0,5,4, 2,6,7, 2,7,3, 0,4,6, 0,6,2, 1,3,7, 1,7,5 };
        void Bloque(float x0, float x1, float y0, float y1, float z0, float z1)
        {
            // vertices propios por cara, para normales planas
            foreach (int i in caras)
            {
                tri.Add(v.Count);
                v.Add(new Vector3((i & 1) == 0 ? x0 : x1, (i & 2) == 0 ? y0 : y1, (i & 4) == 0 ? z0 : z1));
            }
        }
        const float h = 0.007f, g = 0.004f;                       // medio hueco y grosor
        foreach (float x in new[] { -4.765f, -4.235f })
        {
            // manguito: atraviesa el plano de la puerta cerrada
            float z0 = -12.465f, z1 = -12.415f, y = 0.030f;
            Bloque(x - h - g, x + h + g, y + h, y + h + g, z0, z1);
            Bloque(x - h - g, x + h + g, y - h - g, y - h, z0, z1);
            Bloque(x - h - g, x - h, y - h, y + h, z0, z1);
            Bloque(x + h, x + h + g, y - h, y + h, z0, z1);
            // boca superior por donde entra la bajada (z = -12.368)
            float zc = CaraAula - 0.048f;
            Bloque(x - h - g, x + h + g, 0.100f, 0.106f, zc - h - g, zc - h);
            Bloque(x - h - g, x + h + g, 0.100f, 0.106f, zc + h, zc + h + g);
            Bloque(x - h - g, x - h, 0.100f, 0.106f, zc - h, zc + h);
            Bloque(x + h, x + h + g, 0.100f, 0.106f, zc - h, zc + h);
        }
        var uv = new Vector2[v.Count];
        for (int i = 0; i < uv.Length; i++) uv[i] = new Vector2(0.5f / 8f, 0.5f);
        var mesh = new Mesh { name = "M3_Pasacables_Base" };
        mesh.SetVertices(v); mesh.uv = uv; mesh.SetTriangles(tri, 0);
        mesh.RecalculateNormals(); mesh.RecalculateTangents(); mesh.RecalculateBounds();
        var go = new GameObject("Pasacables_Base", typeof(MeshFilter), typeof(MeshRenderer));
        go.transform.SetParent(padre, true);
        go.GetComponent<MeshFilter>().sharedMesh = mesh;
    }

    // ------------------------------------------------------------------ tiras decorativas del realismo
    // Las tiras y los verticales viejos estan combinados en una sola malla: se guarda una copia sin ellos.
    static void SinTiras(M3Estado e)
    {
        var dc = GameObject.Find("/DC_Realismo");
        if (dc == null) { log.AppendLine("AVISO: no existe /DC_Realismo (no hay tiras que quitar)"); return; }
        float[] zs = { -2.362f, -1.838f, -1.238f, -0.638f };
        int total = 0;
        foreach (var mf in dc.GetComponentsInChildren<MeshFilter>(true))
        {
            var m = mf.sharedMesh;
            if (m == null || !mf.name.StartsWith("Realismo_Racks")) continue;
            var v = m.vertices;
            var w = v.Select(p => mf.transform.TransformPoint(p)).ToArray();
            var padre = Enumerable.Range(0, v.Length).ToArray();
            int Raiz_(int i) { while (padre[i] != i) i = padre[i] = padre[padre[i]]; return i; }
            var soldar = new Dictionary<Vector3Int, int>();
            for (int i = 0; i < v.Length; i++)
            {
                var k = Vector3Int.RoundToInt(w[i] * 20000f);
                if (soldar.TryGetValue(k, out var j)) padre[Raiz_(i)] = Raiz_(j); else soldar[k] = i;
            }
            var tris = m.triangles;
            for (int i = 0; i < tris.Length; i += 3) { padre[Raiz_(tris[i + 1])] = Raiz_(tris[i]); padre[Raiz_(tris[i + 2])] = Raiz_(tris[i]); }
            var min = new Dictionary<int, Vector3>(); var max = new Dictionary<int, Vector3>();
            for (int i = 0; i < v.Length; i++)
            {
                int r = Raiz_(i);
                if (!min.ContainsKey(r)) { min[r] = w[i]; max[r] = w[i]; }
                else { min[r] = Vector3.Min(min[r], w[i]); max[r] = Vector3.Max(max[r], w[i]); }
            }
            var fuera = new HashSet<int>(min.Keys.Where(r =>
                min[r].x >= -0.69f && max[r].x <= -0.56f && min[r].y >= 0.14f && max[r].y <= 1.92f &&
                zs.Any(z => min[r].z >= z - 0.022f && max[r].z <= z + 0.022f)));
            if (fuera.Count == 0) continue;
            var quedan = new List<int>(tris.Length);
            for (int i = 0; i < tris.Length; i += 3)
                if (!fuera.Contains(Raiz_(tris[i]))) { quedan.Add(tris[i]); quedan.Add(tris[i + 1]); quedan.Add(tris[i + 2]); }

            if (!AssetDatabase.IsValidFolder(GenDir)) AssetDatabase.CreateFolder("Assets/Models", "Generados");
            var copia = Object.Instantiate(m);
            copia.name = "M3_Realismo_Racks_SinTiras";
            copia.triangles = quedan.ToArray();
            string path = GenDir + "/" + copia.name + ".asset";
            var ex = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if (ex != null) { EditorUtility.CopySerialized(copia, ex); copia = ex; EditorUtility.SetDirty(ex); }
            else AssetDatabase.CreateAsset(copia, path);
            e.filtros.Add(mf); e.mallasOriginales.Add(m);
            mf.sharedMesh = copia;
            total += (tris.Length - quedan.Count) / 3;
        }
        log.AppendLine(total > 0 ? $"Tiras y verticales viejos quitados de la malla de realismo: {total} triangulos" : "AVISO: no encontre tiras en DC_Realismo (revisar)");
    }

    // ------------------------------------------------------------------ rutas
    static void Rutas(Transform root)
    {
        var p = Hijo(root, "Rutas");
        Rack(p, "Aula", new Vector3(-4.5f, 0, CaraAula), FrenteAula, new Vector3(-4.5f, 1.05f, -12.37f), new Vector3(0.6f, 1.9f, 0.22f), new[] { 1.505f }, new[] { -0.265f, 0.265f }, 1.4815f);
        p.Find("Aula").GetComponent<CableRuta>().puerta = true;   // cables largos: salen por la base del marco
        Rack(p, "DC_A1", new Vector3(CaraDC, 0, -2.1f), FrenteDC, new Vector3(-0.65f, 1.05f, -2.1f), new Vector3(0.2f, 1.9f, 0.6f), new[] { 1.367f, 1.233f }, new[] { -0.262f, 0.262f }, 0.1f);
        Rack(p, "DC_A2", new Vector3(CaraDC, 0, -1.5f), FrenteDC, new Vector3(-0.65f, 1.05f, -1.5f), new Vector3(0.2f, 1.9f, 0.6f), new[] { AlturaU(22) }, new[] { -0.262f }, 0.1f);
        Rack(p, "DC_A3", new Vector3(CaraDC, 0, -0.9f), FrenteDC, new Vector3(-0.65f, 1.05f, -0.9f), new Vector3(0.2f, 1.9f, 0.6f), new[] { AlturaU(25) }, new[] { -0.262f }, 0.1f);
    }
    static void Rack(Transform p, string n, Vector3 origen, Vector3 frente, Vector3 centro, Vector3 medida, float[] org, float[] vert, float baseU)
    {
        var r = Hijo(p, n).gameObject.AddComponent<CableRuta>();
        r.origen = origen; r.frente = frente; r.zonaCentro = centro; r.zonaMedida = medida;
        r.organizadores = org; r.verticales = vert; r.baseU = baseU;
    }

    // ------------------------------------------------------------------ combinar (un draw call por zona)
    static void Combinar(Transform zona, string nombre, Vector3 sonda, Dictionary<string, Material> mats)
    {
        var ci = new List<CombineInstance>();
        foreach (var mf in zona.GetComponentsInChildren<MeshFilter>(true))
        {
            var mr = mf.GetComponent<MeshRenderer>();
            if (mr == null || mf.sharedMesh == null) continue;
            mr.enabled = false;                                  // los objetos (y sus nombres) se conservan
            if (mf.name == "Org_Colision") continue;
            ci.Add(new CombineInstance { mesh = mf.sharedMesh, transform = mf.transform.localToWorldMatrix });
        }
        if (ci.Count == 0) return;
        var mesh = new Mesh { name = nombre, indexFormat = IndexFormat.UInt32 };
        mesh.CombineMeshes(ci.ToArray(), true, true);
        mesh.RecalculateBounds();
        if (!AssetDatabase.IsValidFolder(GenDir)) AssetDatabase.CreateFolder("Assets/Models", "Generados");
        string path = GenDir + "/" + nombre + ".asset";
        var ex = AssetDatabase.LoadAssetAtPath<Mesh>(path);
        if (ex != null) { ex.Clear(); EditorUtility.CopySerialized(mesh, ex); mesh = ex; EditorUtility.SetDirty(ex); }
        else AssetDatabase.CreateAsset(mesh, path);
        var go = new GameObject(nombre, typeof(MeshFilter), typeof(MeshRenderer));
        go.transform.SetParent(zona, false);
        go.GetComponent<MeshFilter>().sharedMesh = mesh;
        var r = go.GetComponent<MeshRenderer>();
        r.sharedMaterial = mats["M3_Orden"];
        r.shadowCastingMode = ShadowCastingMode.Off;
        var ancla = Hijo(zona, "Ancla_Probes");
        ancla.position = sonda;
        r.probeAnchor = ancla;
        GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.OccludeeStatic | StaticEditorFlags.ReflectionProbeStatic);
        log.AppendLine($"{nombre}: {mesh.GetIndexCount(0) / 3} triangulos (light probes)");
    }

    // ------------------------------------------------------------------ importar
    static Dictionary<string, Material> Importar()
    {
        var faltan = Modelos.Where(m => !File.Exists(Dir + m + ".fbx")).ToList();
        if (faltan.Count > 0) { log.AppendLine("FALTAN modelos: " + string.Join(", ", faltan)); return null; }
        var paleta = Textura("M3_Paleta.png", false);
        var chapa = Textura("M3_Perforado.png", true);
        if (paleta == null || chapa == null) return null;

        var a = Material_("M3_Orden");
        a.SetTexture("_BaseMap", paleta); a.SetColor("_BaseColor", Color.white);
        a.SetFloat("_Metallic", 0f); a.SetFloat("_Smoothness", 0.32f); a.enableInstancing = true;
        var g = Material_("M3_Malla");
        g.SetTexture("_BaseMap", chapa); g.SetColor("_BaseColor", Color.white);
        g.SetFloat("_Metallic", 0.3f); g.SetFloat("_Smoothness", 0.35f);
        g.SetFloat("_AlphaClip", 1f); g.SetFloat("_Cutoff", 0.5f); g.EnableKeyword("_ALPHATEST_ON");
        g.SetFloat("_Cull", 0f); g.doubleSidedGI = true;
        g.SetOverrideTag("RenderType", "TransparentCutout");
        g.renderQueue = (int)RenderQueue.AlphaTest;
        EditorUtility.SetDirty(a); EditorUtility.SetDirty(g);
        var mats = new Dictionary<string, Material> { { "M3_Orden", a }, { "M3_Malla", g } };

        foreach (var n in Modelos)
        {
            var mi = AssetImporter.GetAtPath(Dir + n + ".fbx") as ModelImporter;
            if (mi == null) { log.AppendLine("No es un modelo: " + n); return null; }
            mi.globalScale = 1f; mi.useFileScale = true;
            mi.importCameras = false; mi.importLights = false; mi.importAnimation = false;
            mi.materialImportMode = ModelImporterMaterialImportMode.ImportViaMaterialDescription;
            mi.isReadable = true;
            foreach (var kv in mats) mi.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), kv.Key), kv.Value);
            mi.SaveAndReimport();
        }
        AssetDatabase.SaveAssets();
        return mats;
    }

    static Texture2D Textura(string nombre, bool recorte)
    {
        var ti = AssetImporter.GetAtPath(Dir + nombre) as TextureImporter;
        if (ti == null) { log.AppendLine("FALTA textura " + nombre); return null; }
        ti.textureType = TextureImporterType.Default;
        ti.sRGBTexture = true;
        ti.maxTextureSize = 256;
        ti.mipmapEnabled = recorte;
        ti.filterMode = recorte ? FilterMode.Trilinear : FilterMode.Point;
        ti.wrapMode = recorte ? TextureWrapMode.Repeat : TextureWrapMode.Clamp;
        ti.alphaSource = recorte ? TextureImporterAlphaSource.FromInput : TextureImporterAlphaSource.None;
        ti.mipMapsPreserveCoverage = recorte;                 // los huecos no se "cierran" a distancia
        ti.alphaTestReferenceValue = 0.5f;
        ti.anisoLevel = 4;
        ti.textureCompression = recorte ? TextureImporterCompression.Compressed : TextureImporterCompression.Uncompressed;
        ti.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<Texture2D>(Dir + nombre);
    }

    static Material Material_(string nombre)
    {
        string p = MatDir + nombre + ".mat";
        var m = AssetDatabase.LoadAssetAtPath<Material>(p);
        if (m == null) { m = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = nombre }; AssetDatabase.CreateAsset(m, p); }
        return m;
    }

    // ------------------------------------------------------------------ 2. informe
    [MenuItem("REDES-VR/Modelos/M3 Orden racks/2. Informe", false, 231)]
    public static void Informe()
    {
        log = new StringBuilder("M3 Informe  " + System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\n");
        InformeInterno();
        Escribir();
    }

    static void InformeInterno()
    {
        var root = GameObject.Find("/" + Raiz);
        if (root == null) { log.AppendLine("M3 no esta aplicado."); return; }
        var e = root.GetComponent<M3Estado>();
        var rs = root.GetComponentsInChildren<MeshRenderer>(true).Where(r => r.enabled).ToList();
        if (e.puerta != null) rs.AddRange(e.puerta.GetComponentsInChildren<MeshRenderer>(true).Where(r => r.enabled));
        long tris = rs.Sum(r => (long)r.GetComponent<MeshFilter>().sharedMesh.GetIndexCount(0) / 3);
        log.AppendLine($"Renderers encendidos de M3: {rs.Count} ({tris:N0} triangulos); originales apagados: {e.renderersApagados.Count(r => r != null)}; objetos desactivados: {e.desactivados.Count(g => g != null)}");
        log.AppendLine($"Racks con rutas: {root.GetComponentsInChildren<CableRuta>(true).Length}");

        // puertos tapados: 9 rayos de 70 mm delante de cada puerto contra las mallas de M3
        var tri = new List<Vector3>();
        foreach (var r in rs)
        {
            var mf = r.GetComponent<MeshFilter>();
            var v = mf.sharedMesh.vertices.Select(p => mf.transform.TransformPoint(p)).ToArray();
            tri.AddRange(mf.sharedMesh.triangles.Select(i => v[i]));
        }
        int puertos = 0, tapados = 0;
        foreach (var s in Object.FindObjectsByType<PortSocket>(FindObjectsInactive.Exclude))
        {
            var p = s.transform.position;
            Vector3 f = Mathf.Abs(p.z - CaraAula) < 0.02f && p.x < -4f ? FrenteAula : Mathf.Abs(p.x - CaraDC) < 0.02f ? FrenteDC : Vector3.zero;
            if (f == Vector3.zero) continue;
            puertos++;
            Vector3 lat = Vector3.Cross(Vector3.up, f);
            bool hit = false;
            for (int i = -1; i <= 1 && !hit; i++)
                for (int j = -1; j <= 1 && !hit; j++)
                {
                    var o = p + f * 0.001f + lat * (0.006f * i) + Vector3.up * (0.005f * j);
                    for (int t = 0; t < tri.Count && !hit; t += 3) hit = Corta(o, f, 0.07f, tri[t], tri[t + 1], tri[t + 2]);
                }
            if (hit) { tapados++; log.AppendLine("  TAPADO: " + s.deviceId + "/" + s.portName); }
        }
        log.AppendLine($"Puertos de rack revisados: {puertos}; tapados por M3: {tapados}");
    }

    static bool Corta(Vector3 o, Vector3 d, float max, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 e1 = b - a, e2 = c - a, p = Vector3.Cross(d, e2);
        float det = Vector3.Dot(e1, p);
        if (Mathf.Abs(det) < 1e-12f) return false;
        Vector3 s = o - a;
        float u = Vector3.Dot(s, p) / det;
        if (u < 0f || u > 1f) return false;
        Vector3 q = Vector3.Cross(s, e1);
        float v = Vector3.Dot(d, q) / det;
        if (v < 0f || u + v > 1f) return false;
        float t = Vector3.Dot(e2, q) / det;
        return t > 0f && t < max;
    }

    // ------------------------------------------------------------------ 3. revertir
    [MenuItem("REDES-VR/Modelos/M3 Orden racks/3. Revertir", false, 232)]
    public static void Revertir()
    {
        if (!Listo()) return;
        log = new StringBuilder("M3 Revertir  " + System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\n");
        RevertirInterno();
        var scene = EditorSceneManager.GetActiveScene();
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        Escribir();
    }

    static void RevertirInterno()
    {
        var root = GameObject.Find("/" + Raiz);
        if (root == null) return;
        var e = root.GetComponent<M3Estado>();
        if (e != null)
        {
            foreach (var g in e.desactivados) if (g != null) g.SetActive(true);
            foreach (var r in e.renderersApagados) if (r != null) r.enabled = true;
            for (int i = 0; i < e.filtros.Count; i++) if (e.filtros[i] != null && e.mallasOriginales[i] != null) e.filtros[i].sharedMesh = e.mallasOriginales[i];
            if (e.puerta != null) e.puerta.localPosition = e.puertaPosicion;
            foreach (var g in e.creadosFuera) if (g != null) Object.DestroyImmediate(g);
        }
        Object.DestroyImmediate(root);          // solo objetos creados por M3
        log.AppendLine("Revertido el estado anterior de M3.");
    }
}
#endif
