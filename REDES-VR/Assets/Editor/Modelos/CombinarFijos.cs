// CombinarFijos.cs - REDES-VR. Menu REDES-VR > Modelos > Combinar piezas fijas > 1. Aplicar / 2. Deshacer
// Une mallas estaticas opacas cercanas que comparten material (menos draw calls). Los originales NO se borran:
// solo se apaga su renderer (colliders, scripts y jerarquia intactos). Raiz creada: /Combinado_Fijos.
// Respaldo (1.a vez): Scenes/Respaldo/DataCenter_pre-combinar.unity. Informe: Logs/combinar_fijos.txt
#if UNITY_EDITOR
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

public static class CombinarFijos
{
    const string Menu = "REDES-VR/Modelos/Combinar piezas fijas/";
    const string Respaldo = "Assets/Scenes/Respaldo/DataCenter_pre-combinar.unity";
    const string Raiz = "Combinado_Fijos";
    const string Carpeta = "Assets/Models/Generados/Fijos";
    const float Celda = 3f;            // tamano maximo (m) de cada malla combinada
    const int MaxSubarbolRef = 12;     // referencia serializada a un objeto: hasta este tamano se excluye todo su subarbol

    // Misma regla de cascara que OclusionSalas (copiada)
    static readonly string[] Cascara = { "Techo", "Plenum", "Lamas", "Lumin", "Panel_Luz", "Luz", "Pared", "Piso", "Suelo", "Umbral",
        "Marcos", "Marco_DC", "Marco_Aula", "Ventanal", "Cerramiento", "Realismo_Sala", "Bandejas", "Zocalo", "Columna", "Pasillo_" };
    const float AlturaTecho = 2.2f;

    // Nombres (propios o de un padre) que indican piezas moviles, interactivas o que cambian en Play
    static readonly string[] Prohibidos = { "LED_", "Socket", "Puerto", "Port_", "Ports", "Attach", "Conector", "Cable", "Pantalla",
        "Puerta", "Teclado", "Monitor", "Laptop", "Aguja", "Boton", "Plumon", "Borrador", "Colision", "XR Origin" };

    class Pieza { public MeshRenderer r; public Mesh mesh; public int sub; public string clave; public int grupo; }

    static bool Listo()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) { EditorUtility.DisplayDialog("Combinar", "Deten el Play primero.", "OK"); return false; }
        if (!EditorSceneManager.GetActiveScene().path.EndsWith("DataCenter.unity")) { EditorUtility.DisplayDialog("Combinar", "Abre Assets/Scenes/DataCenter.unity.", "OK"); return false; }
        return true;
    }

    [MenuItem(Menu + "1. Aplicar", false, 260)]
    public static void Aplicar()
    {
        if (!Listo()) return;
        var scene = EditorSceneManager.GetActiveScene();
        var log = new StringBuilder("Combinar piezas fijas  " + System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\n");
        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(Respaldo) == null)
        {
            CrearCarpeta("Assets/Scenes/Respaldo");
            EditorSceneManager.SaveScene(scene);
            AssetDatabase.CopyAsset(scene.path, Respaldo);
            log.AppendLine("Respaldo: " + Respaldo);
        }
        Revertir();   // idempotente

        var motivos = new SortedDictionary<string, int>();
        var referidos = Referidos(log);
        var piezas = new List<Pieza>();
        foreach (var r in Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Exclude))
        {
            if (r.gameObject.scene != scene) continue;
            string motivo = Motivo(r, referidos);
            if (motivo != null) { motivos.TryGetValue(motivo, out int n); motivos[motivo] = n + 1; continue; }
            var mesh = r.GetComponent<MeshFilter>().sharedMesh;
            var mats = r.sharedMaterials;
            var f = GameObjectUtility.GetStaticEditorFlags(r.gameObject) & (StaticEditorFlags.ContributeGI | StaticEditorFlags.ReflectionProbeStatic);
            string comun = string.Join("|", Zona(r.transform), r.gameObject.layer, (int)f, r.shadowCastingMode, r.receiveShadows,
                r.lightProbeUsage, r.reflectionProbeUsage, r.receiveGI, r.renderingLayerMask,
                r.probeAnchor != null ? r.probeAnchor.GetHashCode() : 0, mesh.HasVertexAttribute(VertexAttribute.Color));
            for (int s = 0; s < mats.Length; s++)
                piezas.Add(new Pieza { r = r, mesh = mesh, sub = s, clave = comun + "|" + AssetDatabase.GetAssetPath(mats[s]) + "|" + mats[s].name + "|" + mats[s].GetHashCode() });
        }

        // Agrupar por clave y cercania
        int grupos = 0;
        foreach (var g in piezas.GroupBy(p => p.clave).OrderBy(g => g.Key, System.StringComparer.Ordinal))
        {
            var cajas = new List<(int id, Bounds b)>();
            foreach (var p in g.OrderBy(p => p.r.bounds.center.x).ThenBy(p => p.r.bounds.center.z).ThenBy(p => p.r.bounds.center.y))
            {
                int hallado = -1;
                for (int i = 0; i < cajas.Count && hallado < 0; i++)
                {
                    var b = cajas[i].b; b.Encapsulate(p.r.bounds);
                    if (b.size.x <= Celda && b.size.y <= Celda && b.size.z <= Celda) { cajas[i] = (cajas[i].id, b); hallado = cajas[i].id; }
                }
                if (hallado < 0) { hallado = grupos++; cajas.Add((hallado, p.r.bounds)); }
                p.grupo = hallado;
            }
        }

        // Quitar los renderers que no ahorran nada (todas sus submallas quedarian solas)
        bool cambio = true;
        while (cambio)
        {
            var tam = piezas.GroupBy(p => p.grupo).ToDictionary(g => g.Key, g => g.Count());
            var inutiles = new HashSet<MeshRenderer>(piezas.GroupBy(p => p.r)
                .Where(g => g.Count() <= g.Count(p => tam[p.grupo] == 1)).Select(g => g.Key));
            cambio = inutiles.Count > 0;
            if (cambio)
            {
                piezas.RemoveAll(p => inutiles.Contains(p.r));
                motivos.TryGetValue("sin companero para combinar", out int n); motivos["sin companero para combinar"] = n + inutiles.Count;
            }
        }

        int mallas = 0;
        // Seguridad: si una malla no se puede leer, su renderer se queda como estaba (nunca se apaga sin sustituto)
        var ilegibles = new HashSet<Mesh>(piezas.Select(p => p.mesh).Distinct().Where(m => !Legible(m)));
        if (ilegibles.Count > 0)
        {
            foreach (var m in ilegibles) log.AppendLine("  AVISO: malla no legible, no se combina: " + m.name);
            var fuera = new HashSet<MeshRenderer>(piezas.Where(p => ilegibles.Contains(p.mesh)).Select(p => p.r));
            piezas.RemoveAll(p => fuera.Contains(p.r));
            motivos["malla no legible"] = fuera.Count;
        }
        var originales = piezas.Select(p => p.r).Distinct().ToList();
        if (originales.Count > 0)
        {
            CrearCarpeta(Carpeta);
            var raiz = new GameObject(Raiz);
            var estado = raiz.AddComponent<CombinadoEstado>();
            foreach (var g in piezas.GroupBy(p => p.grupo).OrderBy(g => g.Key))
                Crear(raiz.transform, g.ToList(), mallas++, log);
            AssetDatabase.SaveAssets();
            long antes = piezas.Sum(p => (long)p.mesh.GetIndexCount(p.sub));
            long despues = raiz.GetComponentsInChildren<MeshFilter>().Sum(f => (long)f.sharedMesh.GetIndexCount(0));
            log.AppendLine($"\nTriangulos: originales {antes / 3}, combinados {despues / 3}");
            if (antes != despues)
            {
                Object.DestroyImmediate(raiz);
                log.AppendLine("ERROR: los triangulos no coinciden. No se apago nada; la escena queda como estaba.");
                EditorSceneManager.MarkSceneDirty(scene);
                Escribir(log);
                return;
            }
            foreach (var r in originales) { Encender(r, false); estado.renderersApagados.Add(r); }
            EditorUtility.SetDirty(estado);
        }

        log.AppendLine($"\nRenderers originales apagados: {originales.Count}; submallas originales: {piezas.Count}; mallas creadas: {mallas}; reduccion neta: {piezas.Count - mallas}");
        log.AppendLine("\nPor grupo de jerarquia (renderers apagados / submallas):");
        foreach (var g in piezas.GroupBy(p => Jerarquia(p.r.transform)).OrderByDescending(g => g.Count()))
            log.AppendLine($"  {g.Select(p => p.r).Distinct().Count(),4} / {g.Count(),4}  {g.Key}");
        log.AppendLine("\nExclusiones (renderers activos):");
        foreach (var m in motivos.OrderByDescending(m => m.Value)) log.AppendLine($"  {m.Value,5}  {m.Key}");

        EditorSceneManager.MarkSceneDirty(scene);
        OclusionSalas.Calcular();   // recalcula y guarda la escena
        Escribir(log);
    }

    [MenuItem(Menu + "2. Deshacer", false, 261)]
    public static void Deshacer()
    {
        if (!Listo()) return;
        int n = Revertir();
        if (n < 0) { Debug.Log("[CombinarFijos] No hay nada que deshacer."); return; }
        EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
        OclusionSalas.Calcular();
        Escribir(new StringBuilder($"Deshecho: {n} renderers originales reactivados. Las mallas quedan en {Carpeta}.\n"));
    }

    // Reactiva los originales y borra la raiz. Devuelve -1 si no habia nada.
    static int Revertir()
    {
        var scene = EditorSceneManager.GetActiveScene();
        var estados = scene.GetRootGameObjects().Select(g => g.GetComponent<CombinadoEstado>()).Where(e => e != null).ToList();
        if (estados.Count == 0) return -1;
        int n = 0;
        foreach (var e in estados)
        {
            foreach (var r in e.renderersApagados) if (r != null) { Encender(r, true); n++; }
            Object.DestroyImmediate(e.gameObject);
        }
        return n;
    }

    static bool Legible(Mesh m)
    {
        try
        {
            var prueba = new Mesh();
            prueba.CombineMeshes(new[] { new CombineInstance { mesh = m, subMeshIndex = 0, transform = Matrix4x4.identity } }, true, true);
            bool ok = prueba.GetIndexCount(0) == m.GetIndexCount(0);
            Object.DestroyImmediate(prueba);
            return ok;
        }
        catch (System.Exception) { return false; }
    }

    static void Encender(Renderer r, bool valor)
    {
        r.enabled = valor;
        EditorUtility.SetDirty(r);
        if (PrefabUtility.IsPartOfPrefabInstance(r)) PrefabUtility.RecordPrefabInstancePropertyModifications(r);
    }

    static void Crear(Transform raiz, List<Pieza> piezas, int indice, StringBuilder log)
    {
        var modelo = piezas[0].r;
        var material = modelo.sharedMaterials[piezas[0].sub];
        var combine = piezas.Select(p => new CombineInstance { mesh = p.mesh, subMeshIndex = p.sub, transform = p.r.transform.localToWorldMatrix }).ToArray();
        string nombre = "Fijos_" + indice.ToString("000");   // nombre neutro: OclusionSalas decide la cascara por nombre
        var mesh = new Mesh { name = nombre };
        if (piezas.Sum(p => (long)p.mesh.GetSubMesh(p.sub).vertexCount) > 60000) mesh.indexFormat = IndexFormat.UInt32;
        mesh.CombineMeshes(combine, true, true);
        mesh.RecalculateBounds();
        if (modelo.receiveGI == ReceiveGI.Lightmaps) Unwrapping.GenerateSecondaryUVSet(mesh);

        string ruta = Carpeta + "/" + nombre + ".asset";
        var existente = AssetDatabase.LoadAssetAtPath<Mesh>(ruta);
        if (existente != null) { EditorUtility.CopySerialized(mesh, existente); Object.DestroyImmediate(mesh); mesh = existente; EditorUtility.SetDirty(mesh); }
        else AssetDatabase.CreateAsset(mesh, ruta);

        var go = new GameObject(nombre) { layer = modelo.gameObject.layer };
        go.transform.SetParent(raiz, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var r = go.AddComponent<MeshRenderer>();
        r.sharedMaterial = material;
        r.shadowCastingMode = modelo.shadowCastingMode;
        r.receiveShadows = modelo.receiveShadows;
        r.lightProbeUsage = modelo.lightProbeUsage;
        r.reflectionProbeUsage = modelo.reflectionProbeUsage;
        r.probeAnchor = modelo.probeAnchor;
        r.renderingLayerMask = modelo.renderingLayerMask;
        r.receiveGI = modelo.receiveGI;
        r.scaleInLightmap = piezas.Average(p => p.r.scaleInLightmap);
        r.allowOcclusionWhenDynamic = true;
        var gi = GameObjectUtility.GetStaticEditorFlags(modelo.gameObject) & (StaticEditorFlags.ContributeGI | StaticEditorFlags.ReflectionProbeStatic);
        GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.BatchingStatic | StaticEditorFlags.OccludeeStatic | gi);
        log.AppendLine($"  {nombre}: {piezas.Count} piezas, {material.name}, {r.bounds.size}  <- {string.Join(", ", piezas.Select(p => p.r.name).Distinct().Take(6))}");
    }

    // null = candidato; si no, el motivo de exclusion
    static string Motivo(MeshRenderer r, HashSet<Renderer> referidos)
    {
        var go = r.gameObject;
        if (!r.enabled) return "renderer apagado";
        if ((GameObjectUtility.GetStaticEditorFlags(go) & StaticEditorFlags.BatchingStatic) == 0) return "no es BatchingStatic";
        var mf = r.GetComponent<MeshFilter>();
        if (mf == null || mf.sharedMesh == null) return "sin malla";
        var mesh = mf.sharedMesh;
        var mats = r.sharedMaterials;
        if (mats.Length == 0 || mats.Length != mesh.subMeshCount) return "materiales y submallas no coinciden";
        if (!mats.All(Opaco)) return "material nulo o no opaco";
        for (int s = 0; s < mesh.subMeshCount; s++) if (mesh.GetTopology(s) != MeshTopology.Triangles) return "no son triangulos";
        if (r.localToWorldMatrix.determinant <= 0f) return "escala negativa";
        if (r.HasPropertyBlock() || r.additionalVertexStreams != null) return "propiedades o vertices por instancia";
        if (EsCascara(r)) return "cascara de sala";
        if (referidos.Contains(r)) return "referenciado por un script";
        for (var t = r.transform; t != null; t = t.parent)
        {
            var mal = Prohibidos.FirstOrDefault(x => t.name.IndexOf(x, System.StringComparison.OrdinalIgnoreCase) >= 0);
            if (mal != null) return "nombre " + mal;
            if (TieneDinamico(t.GetComponents<Component>())) return t == r.transform ? "componente dinamico propio" : "componente dinamico en un padre";
        }
        if (TieneDinamico(r.GetComponentsInChildren<Component>(true))) return "componente dinamico en un hijo";
        return null;
    }

    static bool TieneDinamico(Component[] componentes)
    {
        foreach (var c in componentes)
        {
            if (c == null) return true;   // script perdido: ante la duda, excluir
            if (c is Rigidbody || c is Animator || c is Animation || c is LODGroup || c is Canvas) return true;
            // gestores raiz que solo guardan datos o la textura de la pizarra: no mueven ni apagan sus hijos
            if (c is MonoBehaviour && !(c is PizarraAula || c is M3Estado || c is CombinadoEstado)) return true;
        }
        return false;
    }

    static HashSet<Renderer> Referidos(StringBuilder log)
    {
        var set = new HashSet<Renderer>();
        var avisados = new HashSet<GameObject>();
        foreach (var mb in Object.FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Include))
        {
            if (mb == null || mb is M3Estado || mb is CombinadoEstado || mb is AlmacenEstado) continue;
            var p = new SerializedObject(mb).GetIterator();
            bool entrar = true;
            while (p.Next(entrar))
            {
                entrar = p.propertyType != SerializedPropertyType.String;
                if (p.propertyType != SerializedPropertyType.ObjectReference || p.name == "m_Script" || p.name == "m_GameObject") continue;
                var o = p.objectReferenceValue;
                if (o is Renderer rend) { set.Add(rend); continue; }
                GameObject go = o is GameObject g ? g : o is Component c ? c.gameObject : null;
                if (go == null || !go.scene.IsValid()) continue;
                var hijos = go.GetComponentsInChildren<Renderer>(true);
                if (hijos.Length <= MaxSubarbolRef) set.UnionWith(hijos);
                else
                {
                    set.UnionWith(go.GetComponents<Renderer>());
                    if (avisados.Add(go)) log.AppendLine($"  AVISO: {mb.GetType().Name}.{p.propertyPath} apunta a '{go.name}' ({hijos.Length} renderers): solo se excluye el propio objeto");
                }
            }
        }
        return set;
    }

    static bool Opaco(Material m)
        => m != null && m.renderQueue < 2450 && !m.IsKeywordEnabled("_ALPHATEST_ON") && !m.IsKeywordEnabled("_SURFACE_TYPE_TRANSPARENT");

    static bool Cuelga(Transform t, string prefijo)
    {
        for (; t != null; t = t.parent)
            if (t.name.StartsWith(prefijo, System.StringComparison.Ordinal)) return true;
        return false;
    }

    static bool EsCascara(Renderer r)
        => r.bounds.min.y > AlturaTecho
        || (!Cuelga(r.transform.parent, "Rack") && Cascara.Any(x => r.name.IndexOf(x, System.StringComparison.OrdinalIgnoreCase) >= 0));

    static string Ruta(Transform t) => t.parent == null ? t.name : Ruta(t.parent) + "/" + t.name;

    // Sala segun la jerarquia: nunca se unen piezas de salas distintas
    static string Zona(Transform t)
    {
        string ruta = Ruta(t);
        if (ruta.Contains("Pasillo")) return "pasillo";
        if (ruta.Contains("DataCenter") || ruta.Contains("DC_")) return "dc";
        if (ruta.Contains("Aula") || ruta.Contains("Pizarra")) return "aula";
        return t.root.name;
    }

    static string Jerarquia(Transform t) => string.Join("/", Ruta(t).Split('/').Take(3));

    static void CrearCarpeta(string ruta)
    {
        if (AssetDatabase.IsValidFolder(ruta)) return;
        string padre = Path.GetDirectoryName(ruta).Replace('\\', '/');
        CrearCarpeta(padre);
        AssetDatabase.CreateFolder(padre, Path.GetFileName(ruta));
    }

    static void Escribir(StringBuilder log)
    {
        Directory.CreateDirectory("Logs");
        File.WriteAllText("Logs/combinar_fijos.txt", log.ToString());
        Debug.Log("[CombinarFijos] " + log);
    }
}
#endif
