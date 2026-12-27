// SillasMovibles.cs - REDES-VR. Crea tambien la sombra de contacto (Assets/Sillas). Menu REDES-VR > Aula > Sillas movibles > 1. Aplicar / 2. Revertir / 3. Ordenar sillas
// Idempotente. Respaldo en cada Aplicar que cambie algo: Scenes/Respaldo/DataCenter_pre-sillas[_fecha].unity. Informe: Logs/sillas.txt
// Las sillas unidas en /Combinado_Fijos se sacan desactivando SOLO las piezas formadas por sillas (no se
// borran ni se recombina nada, para no perder el lightmap del resto).
#if UNITY_EDITOR
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

public static class SillasMovibles
{
    const string Menu = "REDES-VR/Aula/Sillas movibles/";
    const string Respaldo = "Assets/Scenes/Respaldo/DataCenter_pre-sillas.unity";
    const string Raiz = "Sillas_Movibles";
    const string Carpeta = "Assets/Sillas";
    const string NombreSombra = "Sombra_Contacto";

    static bool Listo()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) { EditorUtility.DisplayDialog("Sillas", "Deten el Play primero.", "OK"); return false; }
        if (!EditorSceneManager.GetActiveScene().path.EndsWith("DataCenter.unity")) { EditorUtility.DisplayDialog("Sillas", "Abre Assets/Scenes/DataCenter.unity.", "OK"); return false; }
        return true;
    }

    static List<GameObject> Buscar()
    {
        var puestos = GameObject.Find("/Aula_Lab/Aula_Contenido/Puestos");
        var lista = new List<GameObject>();
        if (puestos == null) return lista;
        foreach (Transform t in puestos.transform)
            if (t.name.StartsWith("Silla_PC") && t.GetComponent<MeshRenderer>() != null) lista.Add(t.gameObject);
        return lista.OrderBy(g => g.name).ToList();
    }

    [MenuItem(Menu + "1. Aplicar", false, 130)]
    public static void Aplicar()
    {
        if (!Listo()) return;
        var scene = EditorSceneManager.GetActiveScene();
        var log = new StringBuilder("Sillas movibles  " + System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\n");
        var sillas = Buscar();
        if (sillas.Count == 0) { EditorUtility.DisplayDialog("Sillas", "No encontre /Aula_Lab/Aula_Contenido/Puestos/Silla_PCnn.", "OK"); return; }

        // 1) antes de cambiar nada: que piezas combinadas son solo de sillas
        var combinado = Object.FindObjectsByType<CombinadoEstado>(FindObjectsInactive.Include).FirstOrDefault();
        var piezas = new List<GameObject>();
        if (combinado != null && !PiezasDeSillas(combinado, sillas, piezas))
        {
            EditorUtility.DisplayDialog("Sillas", "Hay sillas unidas con otras piezas en /Combinado_Fijos. No se cambio nada.\n" +
                "Usa Modelos > Combinar piezas fijas > 2. Deshacer, luego este Aplicar y despues Combinar > 1. Aplicar.", "OK");
            return;
        }

        if (piezas.Count == 0 && YaAplicado(sillas))
        {
            Debug.Log("[Sillas] Ya estaba aplicado: no se cambio nada.");
            return;
        }

        // respaldo en cada Aplicar que cambie algo; nunca se pisa uno anterior
        if (!AssetDatabase.IsValidFolder("Assets/Scenes/Respaldo")) AssetDatabase.CreateFolder("Assets/Scenes", "Respaldo");
        string destino = Respaldo;
        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(destino) != null)
            destino = AssetDatabase.GenerateUniqueAssetPath(Respaldo.Replace(".unity", "_" + System.DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".unity"));
        EditorSceneManager.SaveScene(scene);
        if (!AssetDatabase.CopyAsset(scene.path, destino)) { Debug.LogError("[Sillas] No pude respaldar la escena. No se cambio nada."); return; }
        log.AppendLine("Respaldo: " + destino);

        var raiz = GameObject.Find("/" + Raiz);
        if (raiz == null) raiz = new GameObject(Raiz);
        var estado = Obtener<SillasEstado>(raiz);
        Obtener<CuerpoJugadorSillas>(raiz);

        var sombra = MaterialSombra();
        if (sombra == null) { Debug.LogError("[Sillas] FALLO: no encuentro el shader URP/Unlit; las sillas quedan sin sombra."); log.AppendLine("FALLO sombra: falta shader URP/Unlit"); }

        foreach (var go in sillas)
        {
            var r = go.GetComponent<MeshRenderer>();
            var malla = go.GetComponentInChildren<MeshCollider>(true);
            if (!estado.sillas.Any(x => x.silla == go))
            {
                var reg = new SillasEstado.Registro
                {
                    silla = go, pos = go.transform.position, rot = go.transform.rotation, renderEncendido = r.enabled,
                    receiveGI = (int)r.receiveGI, lightProbes = (int)r.lightProbeUsage, colisionMalla = malla != null && malla.enabled
                };
                foreach (var t in go.GetComponentsInChildren<Transform>(true)) reg.flags.Add((int)GameObjectUtility.GetStaticEditorFlags(t.gameObject));
                estado.sillas.Add(reg);
            }
            var casa = estado.sillas.First(x => x.silla == go);

            foreach (var t in go.GetComponentsInChildren<Transform>(true))
            {
                if (t.name == NombreSombra) continue;
                GameObjectUtility.SetStaticEditorFlags(t.gameObject, 0);
                Marcar(t.gameObject);
            }
            if (malla != null) { malla.enabled = false; Marcar(malla); }
            r.enabled = true;
            r.receiveGI = ReceiveGI.LightProbes;
            r.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.BlendProbes;
            Marcar(r);

            var rb = Obtener<Rigidbody>(go);
            rb.mass = SillaLogica.Masa;
            rb.useGravity = false;
            rb.isKinematic = false;
            rb.linearDamping = 4f;
            rb.angularDamping = 4f;
            rb.interpolation = RigidbodyInterpolation.Interpolate;
            rb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
            rb.constraints = RigidbodyConstraints.FreezePositionY | RigidbodyConstraints.FreezeRotationX | RigidbodyConstraints.FreezeRotationZ;

            // Formas (locales; el respaldo mira a -Z). Todas dentro de la caja de colision original.
            foreach (var c in go.GetComponents<Collider>()) Object.DestroyImmediate(c);
            var base_ = go.AddComponent<CapsuleCollider>();
            base_.center = new Vector3(0f, 0.36f, -0.04f); base_.radius = 0.27f; base_.height = 0.66f;
            var asiento = go.AddComponent<BoxCollider>();
            asiento.center = new Vector3(0f, 0.56f, -0.05f); asiento.size = new Vector3(0.56f, 0.20f, 0.34f);
            var respaldo = go.AddComponent<BoxCollider>();
            respaldo.center = new Vector3(0f, 0.80f, -0.20f); respaldo.size = new Vector3(0.44f, 0.40f, 0.08f);

            var grab = Obtener<XRGrabInteractable>(go);
            grab.movementType = XRBaseInteractable.MovementType.VelocityTracking;
            grab.selectMode = InteractableSelectMode.Multiple;
            grab.trackPosition = false;
            grab.trackRotation = false;
            grab.trackScale = false;
            grab.throwOnDetach = false;
            grab.forceGravityOnDetach = false;
            grab.retainTransformParent = true;
            grab.unparentTransformOnGrab = false;
            grab.colliders.Clear();
            grab.colliders.Add(base_); grab.colliders.Add(asiento); grab.colliders.Add(respaldo);

            var s = Obtener<SillaMovil>(go);
            s.posCasa = casa.pos;
            s.rotCasa = casa.rot;
            s.sombra = Sombra(go, sombra);
            foreach (var c in go.GetComponents<Component>()) Marcar(c);
            log.AppendLine($"  {go.name}: casa {casa.pos:F2}; combinada antes: {(casa.renderEncendido ? "no" : "si")}");
            Comprobar(go, casa.pos, s, log);
        }

        if (combinado != null)
        {
            foreach (var p in piezas)
            {
                p.SetActive(false);
                if (!estado.fijosApagados.Contains(p)) estado.fijosApagados.Add(p);
                EditorUtility.SetDirty(p);
            }
            combinado.renderersApagados.RemoveAll(r => r != null && sillas.Contains(r.gameObject));
            EditorUtility.SetDirty(combinado);
        }
        EditorUtility.SetDirty(estado);
        log.AppendLine($"Sillas: {sillas.Count}; piezas combinadas desactivadas: {piezas.Count}: {string.Join(", ", piezas.Select(p => p.name))}");
        log.AppendLine("Draw calls: peor caso (10 a la vista) 10 en vez de 6. Mismo material y malla (SRP Batcher).");
        Terminar(scene, log);
    }

    static bool YaAplicado(List<GameObject> sillas)
    {
        var raiz = GameObject.Find("/" + Raiz);
        if (raiz == null || raiz.GetComponent<SillasEstado>() == null || raiz.GetComponent<CuerpoJugadorSillas>() == null) return false;
        foreach (var go in sillas)
        {
            var rb = go.GetComponent<Rigidbody>();
            var grab = go.GetComponent<XRGrabInteractable>();
            var r = go.GetComponent<MeshRenderer>();
            var malla = go.GetComponentInChildren<MeshCollider>(true);
            if (rb == null || grab == null || go.GetComponent<SillaMovil>() == null || go.GetComponent<CapsuleCollider>() == null
                || go.GetComponents<BoxCollider>().Length != 2 || !r.enabled || (malla != null && malla.enabled)
                || r.receiveGI != ReceiveGI.LightProbes || rb.mass != SillaLogica.Masa || grab.trackPosition || grab.trackRotation) return false;
            var s = go.GetComponent<SillaMovil>().sombra;
            if (s == null || s.GetComponent<MeshRenderer>() == null || s.GetComponent<MeshRenderer>().sharedMaterial == null) return false;
            foreach (var t in go.GetComponentsInChildren<Transform>(true))
                if (GameObjectUtility.GetStaticEditorFlags(t.gameObject) != 0) return false;
        }
        return true;
    }

    // Una pieza combinada es "de sillas" si sus triangulos son exactamente los de las sillas que quedan dentro.
    static bool PiezasDeSillas(CombinadoEstado combinado, List<GameObject> sillas, List<GameObject> piezas)
    {
        var faltan = new HashSet<GameObject>(sillas.Where(g => combinado.renderersApagados.Contains(g.GetComponent<MeshRenderer>())));
        foreach (Transform hijo in combinado.transform)
        {
            var mf = hijo.GetComponent<MeshFilter>();
            var mr = hijo.GetComponent<MeshRenderer>();
            if (!hijo.gameObject.activeSelf || mf == null || mf.sharedMesh == null || mr == null) continue;
            var caja = mf.sharedMesh.bounds;          // la malla combinada esta en coordenadas de mundo
            caja.Expand(0.05f);
            var dentro = faltan.Where(g => g.GetComponent<MeshRenderer>().sharedMaterial == mr.sharedMaterial &&
                caja.Contains(g.transform.TransformPoint(g.GetComponent<MeshFilter>().sharedMesh.bounds.center))).ToList();
            if (dentro.Count == 0) continue;
            long suma = dentro.Sum(g => (long)g.GetComponent<MeshFilter>().sharedMesh.GetIndexCount(0));
            if (suma != mf.sharedMesh.GetIndexCount(0)) return false;
            piezas.Add(hijo.gameObject);
            faltan.ExceptWith(dentro);
        }
        return faltan.Count == 0;
    }

    [MenuItem(Menu + "2. Revertir", false, 131)]
    public static void Revertir()
    {
        if (!Listo()) return;
        var scene = EditorSceneManager.GetActiveScene();
        var raiz = GameObject.Find("/" + Raiz);
        var estado = raiz != null ? raiz.GetComponent<SillasEstado>() : null;
        if (estado == null) { Debug.Log("[Sillas] No hay nada que revertir."); return; }
        var combinado = Object.FindObjectsByType<CombinadoEstado>(FindObjectsInactive.Include).FirstOrDefault();
        var piezas = estado.fijosApagados.Where(p => p != null).ToList();   // null si se recombino despues
        bool recombinar = combinado != null && piezas.Count > 0;
        int n = 0;
        foreach (var reg in estado.sillas)
        {
            var go = reg.silla;
            if (go == null) continue;
            var hijoSombra = go.transform.Find(NombreSombra);
            if (hijoSombra != null) Object.DestroyImmediate(hijoSombra.gameObject);
            // el orden importa: SillaMovil depende del grab y este del Rigidbody
            foreach (var c in go.GetComponents<SillaMovil>()) Object.DestroyImmediate(c);
            foreach (var c in go.GetComponents<UnityEngine.XR.Interaction.Toolkit.Transformers.XRBaseGrabTransformer>()) Object.DestroyImmediate(c);
            foreach (var c in go.GetComponents<XRGrabInteractable>()) Object.DestroyImmediate(c);
            foreach (var c in go.GetComponents<Rigidbody>()) Object.DestroyImmediate(c);
            foreach (var c in go.GetComponents<Collider>()) Object.DestroyImmediate(c);
            go.transform.SetPositionAndRotation(reg.pos, reg.rot);
            Marcar(go.transform);
            var hijos = go.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < hijos.Length && i < reg.flags.Count; i++)
            {
                GameObjectUtility.SetStaticEditorFlags(hijos[i].gameObject, (StaticEditorFlags)reg.flags[i]);
                Marcar(hijos[i].gameObject);
            }
            var malla = go.GetComponentInChildren<MeshCollider>(true);
            if (malla != null) { malla.enabled = reg.colisionMalla; Marcar(malla); }
            var r = go.GetComponent<MeshRenderer>();
            r.receiveGI = (ReceiveGI)reg.receiveGI;
            r.lightProbeUsage = (UnityEngine.Rendering.LightProbeUsage)reg.lightProbes;
            r.enabled = reg.renderEncendido || !recombinar;
            Marcar(r);
            if (recombinar && !reg.renderEncendido && !combinado.renderersApagados.Contains(r)) combinado.renderersApagados.Add(r);
            n++;
        }
        foreach (var p in piezas) { p.SetActive(true); EditorUtility.SetDirty(p); }
        if (combinado != null) EditorUtility.SetDirty(combinado);
        Object.DestroyImmediate(raiz);
        Terminar(scene, new StringBuilder($"Revertido: {n} sillas como antes; {piezas.Count} piezas combinadas reactivadas.\n"));
    }

    [MenuItem(Menu + "3. Ordenar sillas", false, 132)]
    public static void Ordenar()
    {
        var sillas = Object.FindObjectsByType<SillaMovil>(FindObjectsInactive.Exclude);
        if (sillas.Length == 0) { Debug.Log("[Sillas] No hay sillas movibles (usa 1. Aplicar)."); return; }
        foreach (var s in sillas)
        {
            if (EditorApplication.isPlaying) { s.Volver(); continue; }
            Undo.RecordObject(s.transform, "Ordenar sillas");
            s.transform.SetPositionAndRotation(s.posCasa, s.rotCasa);
            Marcar(s.transform);
        }
        if (!EditorApplication.isPlaying) EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
        Debug.Log($"[Sillas] {sillas.Length} sillas en su sitio" + (EditorApplication.isPlaying ? "." : ". Guarda con Ctrl+S."));
    }

    // Ruedas contra el piso real (colliders de la escena) y piezas puestas: una linea OK/FALLO por silla.
    static void Comprobar(GameObject go, Vector3 casa, SillaMovil s, StringBuilder log)
    {
        Physics.SyncTransforms();
        float piso = float.NaN;
        foreach (var h in Physics.RaycastAll(casa + Vector3.up * 0.3f, Vector3.down, 0.8f, ~0, QueryTriggerInteraction.Ignore))
            if (h.collider.attachedRigidbody == null && (float.IsNaN(piso) || Mathf.Abs(h.point.y - casa.y) < Mathf.Abs(piso - casa.y))) piso = h.point.y;
        float rueda = go.GetComponent<MeshRenderer>().bounds.min.y;      // gira solo en Y: la caja es exacta en altura
        float hueco = (rueda - piso) * 1000f;
        bool ok = !float.IsNaN(piso) && Mathf.Abs(hueco) <= 3f && s.sombra != null;
        log.AppendLine($"    {(ok ? "OK" : "FALLO")} piso {piso:F3} m; hueco ruedas-piso {hueco:F1} mm; sombra {(s.sombra != null ? "si" : "no")}");
    }

    // Un quad por silla, todos con la misma malla y el mismo material (sin luz ni sombras).
    static Transform Sombra(GameObject silla, Material m)
    {
        var t = silla.transform.Find(NombreSombra);
        if (m == null) return t;
        if (t == null)
        {
            var go = new GameObject(NombreSombra, typeof(MeshFilter), typeof(MeshRenderer));
            t = go.transform;
            t.SetParent(silla.transform, false);
        }
        t.gameObject.layer = silla.layer;
        t.localPosition = new Vector3(0f, 0.004f, -0.02f);
        t.localRotation = Quaternion.Euler(90f, 0f, 0f);
        t.localScale = new Vector3(0.85f, 0.85f, 1f);
        t.GetComponent<MeshFilter>().sharedMesh = Resources.GetBuiltinResource<Mesh>("Quad.fbx");
        var r = t.GetComponent<MeshRenderer>();
        r.sharedMaterial = m;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        r.receiveShadows = false;
        r.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
        r.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
        foreach (var c in t.GetComponents<Component>()) Marcar(c);
        return t;
    }

    static Material MaterialSombra()
    {
        string rutaMat = Carpeta + "/SombraSilla.mat", rutaTex = Carpeta + "/SombraSilla.png";
        var m = AssetDatabase.LoadAssetAtPath<Material>(rutaMat);
        if (m != null) return m;
        var shader = Shader.Find("Universal Render Pipeline/Unlit");
        if (shader == null) return null;
        if (!AssetDatabase.IsValidFolder(Carpeta)) AssetDatabase.CreateFolder("Assets", "Sillas");

        const int n = 64;
        var tex = new Texture2D(n, n, TextureFormat.RGBA32, false);
        var px = new Color32[n * n];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float dx = (x + 0.5f) / n * 2f - 1f, dy = (y + 0.5f) / n * 2f - 1f;
                float k = Mathf.Clamp01(1f - Mathf.Sqrt(dx * dx + dy * dy));
                px[y * n + x] = new Color32(0, 0, 0, (byte)(150f * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(k * 1.6f))));
            }
        tex.SetPixels32(px);
        File.WriteAllBytes(rutaTex, tex.EncodeToPNG());
        Object.DestroyImmediate(tex);
        AssetDatabase.ImportAsset(rutaTex);
        var imp = (TextureImporter)AssetImporter.GetAtPath(rutaTex);
        imp.alphaIsTransparency = true;
        imp.wrapMode = TextureWrapMode.Clamp;
        imp.SaveAndReimport();

        m = new Material(shader) { name = "SombraSilla", enableInstancing = true };
        m.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>(rutaTex));
        m.SetColor("_BaseColor", Color.white);
        m.SetFloat("_Surface", 1f);
        m.SetFloat("_Blend", 0f);
        m.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
        m.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        m.SetFloat("_ZWrite", 0f);
        m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        m.SetOverrideTag("RenderType", "Transparent");
        m.SetShaderPassEnabled("DepthOnly", false);
        m.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
        AssetDatabase.CreateAsset(m, rutaMat);
        return m;
    }

    static T Obtener<T>(GameObject go) where T : Component
    {
        var c = go.GetComponent<T>();
        return c != null ? c : go.AddComponent<T>();
    }

    static void Marcar(Object o)
    {
        EditorUtility.SetDirty(o);
        if (PrefabUtility.IsPartOfPrefabInstance(o)) PrefabUtility.RecordPrefabInstancePropertyModifications(o);
    }

    static void Terminar(UnityEngine.SceneManagement.Scene scene, StringBuilder log)
    {
        EditorSceneManager.MarkSceneDirty(scene);
        OclusionSalas.Calcular();       // recalcula y guarda la escena
        Directory.CreateDirectory("Logs");
        File.WriteAllText("Logs/sillas.txt", log.ToString());
        Debug.Log("[Sillas] " + log);
    }
}
#endif
