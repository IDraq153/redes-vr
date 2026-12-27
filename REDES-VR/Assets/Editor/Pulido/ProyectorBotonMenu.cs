// =============================================================================
// ProyectorBotonMenu.cs  -  REDES-VR > Pulido > Boton del proyector
//   1. Montar   boton ENCENDER/APAGAR PROYECTOR en la pared del aula, junto a la puerta
//   2. Quitar
// Cuelga de Aula_Lab/Proyector_YouTube (asi "Montar proyector" y "Montar aula" lo vuelven a poner).
// Repetible: respalda la escena y deja informe en Logs/proyector_boton.txt. Nada estatico (no hornear).
// =============================================================================
#if UNITY_EDITOR
using System;
using System.IO;
using System.Text;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using Object = UnityEngine.Object;

public static class ProyectorBotonMenu
{
    const string Menu = "REDES-VR/Pulido/Boton del proyector/";
    const string Nombre = "BotonProyector";
    const float Ancho = 0.40f, Alto = 0.40f, ParedZ = -11.35f;

    // Puerta: x -0,51..0,51. Letrero "prohibido comer": x -1,25..-0,95, desde y 1,40. Reinicio: x -1,92..-1,48.
    static readonly Vector2[] Sitios =
    {
        new Vector2(-0.78f, 1.15f), new Vector2(-0.78f, 1.10f), new Vector2(-0.80f, 0.90f),
        new Vector2(-2.35f, 1.20f), new Vector2(-2.60f, 1.20f), new Vector2(-3.20f, 1.20f),
    };

    [MenuItem(Menu + "1. Montar", false, 320)]
    public static void Montar() => Cambiar(true);

    [MenuItem(Menu + "2. Quitar", false, 321)]
    public static void Quitar() => Cambiar(false);

    static void Cambiar(bool montar)
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        { EditorUtility.DisplayDialog("Proyector", "Deten el Play primero.", "OK"); return; }
        var log = new StringBuilder();
        log.AppendLine((montar ? "Montar" : "Quitar") + " boton del proyector  " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        try
        {
            var escena = EditorSceneManager.GetActiveScene();
            var proyector = Object.FindAnyObjectByType<ProyectorAula>(FindObjectsInactive.Include);
            if (proyector == null) { log.AppendLine("FALLO no hay proyector (abre DataCenter.unity; Pulido > Montar proyector)"); return; }

            SwitchSetup.EnsureFolder("Assets/Scenes/Respaldo");
            string respaldo = AssetDatabase.GenerateUniqueAssetPath("Assets/Scenes/Respaldo/DataCenter_pre-boton-proyector_" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".unity");
            if (!EditorSceneManager.SaveScene(escena) || !AssetDatabase.CopyAsset(escena.path, respaldo)) { log.AppendLine("FALLO no pude respaldar la escena"); return; }
            log.AppendLine("OK    respaldo: " + respaldo);

            if (montar) Construir(proyector.transform, proyector, log);
            else log.AppendLine(Borrar(proyector.transform) > 0 ? "OK    boton quitado" : "OK    no habia boton");

            EditorSceneManager.MarkSceneDirty(escena);
            log.AppendLine(EditorSceneManager.SaveScene(escena) ? "OK    escena guardada" : "FALLO no pude guardar la escena");
            AssetDatabase.SaveAssets();
        }
        catch (Exception e) { log.AppendLine("FALLO " + e); }
        finally { Informe(log); }
    }

    static void Informe(StringBuilder log)
    {
        bool mal = log.ToString().Contains("FALLO");
        log.AppendLine(mal ? "RESULTADO: FALLO" : "RESULTADO: OK");
        string carpeta = Path.Combine(Directory.GetParent(Application.dataPath).FullName, "Logs");
        Directory.CreateDirectory(carpeta);
        File.WriteAllText(Path.Combine(carpeta, "proyector_boton.txt"), log.ToString());
        if (mal) Debug.LogError("[Proyector] " + log); else Debug.Log("[Proyector] " + log);
    }

    static int Borrar(Transform raiz)
    {
        int n = 0;
        foreach (var b in Object.FindObjectsByType<BotonProyector>(FindObjectsInactive.Include))
        { Object.DestroyImmediate(b.gameObject); n++; }
        return n;
    }

    /// <summary>Tambien lo llama AulaProyectorBuilder.Setup.</summary>
    public static void Construir(Transform raiz, ProyectorAula proyector, StringBuilder log)
    {
        Borrar(raiz);
        Physics.SyncTransforms();
        var giro = Quaternion.Euler(0f, 180f, 0f);            // +Z local hacia el aula
        Vector3 frente = giro * Vector3.forward;
        foreach (var s in Sitios)
        {
            var punto = new Vector3(s.x, s.y, ParedZ);
            if (Physics.Raycast(punto + frente * 0.4f, -frente, out RaycastHit hit, 0.6f, ~0, QueryTriggerInteraction.Ignore))
            {
                var b = hit.collider.bounds.size;
                if (Mathf.Max(b.x, b.y) > 2f) punto.z = hit.point.z;
            }
            string estorbo = Ocupado(punto, giro);
            if (estorbo != null) { log.AppendLine("      " + s + " ocupado por " + estorbo); continue; }
            Crear(raiz, proyector, punto, giro);
            log.AppendLine("OK    " + Nombre + " en " + punto.ToString("F3"));
            return;
        }
        log.AppendLine("FALLO no encontre sitio libre en la pared del aula para el boton del proyector");
    }

    // Nada (renderer o colisionador) delante del hueco. Lo de mas de 2 m son paredes, suelo y techo.
    static string Ocupado(Vector3 punto, Quaternion giro)
    {
        var hueco = new Bounds(punto + giro * new Vector3(0f, 0f, 0.045f), new Vector3(Ancho + 0.04f, Alto + 0.04f, 0.08f));
        foreach (var r in Object.FindObjectsByType<Renderer>(FindObjectsInactive.Exclude))
        {
            var b = r.bounds;
            if (r.enabled && Mathf.Max(b.size.x, Mathf.Max(b.size.y, b.size.z)) <= 2f && b.Intersects(hueco)) return r.name;
        }
        foreach (var c in Object.FindObjectsByType<Collider>(FindObjectsInactive.Exclude))
        {
            var b = c.bounds;
            if (c.enabled && Mathf.Max(b.size.x, Mathf.Max(b.size.y, b.size.z)) <= 2f && b.Intersects(hueco)) return c.name;
        }
        return null;
    }

    static void Crear(Transform raiz, ProyectorAula proyector, Vector3 punto, Quaternion giro)
    {
        var g = new GameObject(Nombre).transform;
        g.SetParent(raiz, false);
        g.SetPositionAndRotation(punto, giro);

        var placa = Plano("Boton_Placa", new Color(0.16f, 0.18f, 0.22f));
        var verde = Plano("Proy_Luz_Verde", new Color(0.1f, 0.9f, 0.25f));
        var ambar = Plano("Proy_Luz_Ambar", new Color(1f, 0.62f, 0.05f));
        var gris = Plano("Proy_Luz_Gris", new Color(0.42f, 0.44f, 0.48f));
        var rojo = Plano("Proy_Luz_Roja", new Color(0.9f, 0.08f, 0.05f));
        Cubo(g, "Placa", new Vector3(0f, 0f, 0.008f), new Vector3(Ancho, Alto, 0.016f), placa);
        var luz = Cubo(g, "Luz", new Vector3(0f, 0.095f, 0.02f), new Vector3(0.28f, 0.028f, 0.01f), gris);
        var tapa = Cubo(g, "Tapa", new Vector3(0f, -0.01f, 0.03f), new Vector3(0.20f, 0.14f, 0.028f),
                        Plano("Proy_Boton_Tapa", new Color(0.1f, 0.35f, 0.75f)));
        var rotulo = Texto(g, "Rotulo", "PROYECTOR", new Vector3(0f, 0.152f, 0.018f), 0.36f, new Vector2(0.38f, 0.065f));
        rotulo.fontStyle = FontStyles.Bold;
        var accion = Texto(g, "Accion", "ENCENDER", new Vector3(0f, -0.14f, 0.018f), 0.3f, new Vector2(0.37f, 0.08f));
        accion.fontStyle = FontStyles.Bold;
        accion.enableAutoSizing = true;
        accion.fontSizeMin = 0.12f;
        accion.fontSizeMax = 0.3f;

        var caja = g.gameObject.AddComponent<BoxCollider>();      // antes que el interactable
        caja.center = new Vector3(0f, 0f, 0.025f);
        caja.size = new Vector3(Ancho, Alto, 0.05f);
        g.gameObject.AddComponent<XRSimpleInteractable>();
        var boton = g.gameObject.AddComponent<BotonProyector>();
        boton.proyector = proyector;
        boton.accion = accion;
        boton.tapa = tapa.transform;
        boton.luz = luz.GetComponent<Renderer>();
        boton.verde = verde; boton.ambar = ambar; boton.gris = gris; boton.rojo = rojo;
    }

    static Material Plano(string nombre, Color c)
    {
        SwitchSetup.EnsureFolder("Assets/Models/Materials");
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

    static TextMeshPro Texto(Transform padre, string nombre, string texto, Vector3 pos, float tam, Vector2 caja)
    {
        var go = new GameObject(nombre, typeof(TextMeshPro));
        go.transform.SetParent(padre, false);
        var t = go.GetComponent<TextMeshPro>();
        t.text = texto; t.fontSize = tam; t.alignment = TextAlignmentOptions.Center;
        t.color = Color.white; t.rectTransform.sizeDelta = caja;
        t.transform.localPosition = pos;
        t.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);
        return t;
    }
}
#endif
