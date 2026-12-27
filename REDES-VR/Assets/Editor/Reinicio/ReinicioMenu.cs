// =============================================================================
// ReinicioMenu.cs  -  REDES-VR > Reinicio
//   1. Montar botones            dos botones "REINICIAR TODO" (data center y aula) en /REINICIO
//   2. Quitar                    borra /REINICIO
//   3. Reiniciar todo ahora      en Play, sin confirmacion
// Repetible: 1 y 2 respaldan la escena y dejan informe en Logs/reinicio.txt. Los botones no son
// estaticos: no cambian el horneado.
// =============================================================================
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using Object = UnityEngine.Object;

public static class ReinicioMenu
{
    const string Menu = "REDES-VR/Reinicio/";
    const string Raiz = "REINICIO";
    const float Ancho = 0.44f, Alto = 0.34f;

    static readonly StringBuilder log = new StringBuilder();
    static int fallos;

    static void Ok(string s) => log.AppendLine("OK    " + s);
    static void Fallo(string s) { fallos++; log.AppendLine("FALLO " + s); }

    // Pared de cada boton: punto en la cara interior, hacia donde mira y sitios a probar (x, y).
    struct Pared
    {
        public string nombre; public float z; public Quaternion giro; public Vector2[] sitios;
    }

    static readonly Pared[] Paredes =
    {
        new Pared { nombre = "BotonReinicio_DC", z = -5f, giro = Quaternion.identity, sitios = new[]
            { new Vector2(-1.65f, 1.2f), new Vector2(-1.9f, 1.2f), new Vector2(-2.4f, 1.2f), new Vector2(-1.65f, 1.5f), new Vector2(-3f, 1.2f), new Vector2(2.6f, 1.2f) } },
        new Pared { nombre = "BotonReinicio_Aula", z = -11.35f, giro = Quaternion.Euler(0f, 180f, 0f), sitios = new[]
            { new Vector2(-1.7f, 1.2f), new Vector2(-2f, 1.2f), new Vector2(-2.5f, 1.2f), new Vector2(-1.7f, 1.5f), new Vector2(-3.2f, 1.2f), new Vector2(-4f, 1.2f) } },
    };

    [MenuItem(Menu + "1. Montar botones")]
    public static void Montar() => Cambiar(true);

    [MenuItem(Menu + "2. Quitar")]
    public static void Quitar() => Cambiar(false);

    [MenuItem(Menu + "3. Reiniciar todo ahora (en Play)")]
    public static void Ahora()
    {
        if (!EditorApplication.isPlaying) { EditorUtility.DisplayDialog("Reinicio", "Primero pulsa Play.", "Vale"); return; }
        ReinicioTotal.Ahora();
    }

    static void Cambiar(bool montar)
    {
        log.Length = 0; fallos = 0;
        if (EditorApplication.isPlayingOrWillChangePlaymode) { EditorUtility.DisplayDialog("Reinicio", "Sal de Play primero.", "Vale"); return; }
        try
        {
            var escena = EditorSceneManager.GetActiveScene();
            if (GameObject.Find("/DataCenter") == null) { Fallo("abre Assets/Scenes/DataCenter.unity (no hay /DataCenter)"); return; }
            SwitchSetup.EnsureFolder("Assets/Scenes/Respaldo");
            string respaldo = AssetDatabase.GenerateUniqueAssetPath("Assets/Scenes/Respaldo/DataCenter_pre-reinicio_" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".unity");
            if (!EditorSceneManager.SaveScene(escena) || !AssetDatabase.CopyAsset(escena.path, respaldo)) { Fallo("no pude respaldar la escena"); return; }
            Ok("respaldo: " + respaldo);

            var viejo = GameObject.Find("/" + Raiz);
            if (viejo != null) Object.DestroyImmediate(viejo);

            if (montar)
            {
                var raiz = new GameObject(Raiz).transform;
                Physics.SyncTransforms();
                foreach (var p in Paredes) Boton(raiz, p);
                Comprobar(raiz, escena.path);
            }
            else Ok(viejo != null ? "/REINICIO quitado" : "no habia /REINICIO");

            EditorSceneManager.MarkSceneDirty(escena);
            if (EditorSceneManager.SaveScene(escena)) Ok("escena guardada"); else Fallo("no pude guardar la escena");
            AssetDatabase.SaveAssets();
        }
        catch (Exception e) { Fallo(e.ToString()); }
        finally { Informe(montar); }
    }

    static void Informe(bool montar)
    {
        log.AppendLine(fallos == 0 ? "RESULTADO: OK" : "RESULTADO: " + fallos + " FALLO(S)");
        string carpeta = Path.Combine(Directory.GetParent(Application.dataPath).FullName, "Logs");
        Directory.CreateDirectory(carpeta);
        string texto = (montar ? "Montar botones de reinicio\n" : "Quitar botones de reinicio\n") + log;
        File.WriteAllText(Path.Combine(carpeta, "reinicio.txt"), texto);
        if (fallos == 0) Debug.Log("[Reinicio] " + texto); else Debug.LogError("[Reinicio] " + texto);
    }

    static void Boton(Transform raiz, Pared p)
    {
        Vector3 frente = p.giro * Vector3.forward;
        foreach (var s in p.sitios)
        {
            var punto = new Vector3(s.x, s.y, p.z);
            // si la pared tiene colisionador se apoya en su cara real
            if (Physics.Raycast(punto + frente * 0.4f, -frente, out RaycastHit hit, 0.6f, ~0, QueryTriggerInteraction.Ignore))
            {
                var b = hit.collider.bounds.size;
                if (Mathf.Max(b.x, b.y) > 2f) punto = new Vector3(s.x, s.y, hit.point.z);
            }
            string estorbo = Ocupado(punto, p.giro, raiz);
            if (estorbo != null) { log.AppendLine("      " + p.nombre + ": " + s + " ocupado por " + estorbo); continue; }
            Construir(raiz, p.nombre, punto, p.giro);
            Ok(p.nombre + " en " + punto);
            return;
        }
        Fallo(p.nombre + ": no encontre sitio libre en la pared");
    }

    // Nada (renderer o colisionador) delante del hueco. Lo de mas de 2 m son paredes, suelo y techo.
    static string Ocupado(Vector3 punto, Quaternion giro, Transform propio)
    {
        var centro = punto + giro * new Vector3(0f, 0f, 0.045f);
        var tam = new Vector3(Ancho + 0.04f, Alto + 0.04f, 0.08f);
        var hueco = new Bounds(centro, tam);
        foreach (var r in Object.FindObjectsByType<Renderer>(FindObjectsInactive.Exclude))
        {
            if (!r.enabled || r.transform.IsChildOf(propio)) continue;
            var b = r.bounds;
            if (Mathf.Max(b.size.x, Mathf.Max(b.size.y, b.size.z)) <= 2f && b.Intersects(hueco)) return r.name;
        }
        foreach (var c in Object.FindObjectsByType<Collider>(FindObjectsInactive.Exclude))
        {
            if (!c.enabled || c.transform.IsChildOf(propio)) continue;
            var b = c.bounds;
            if (Mathf.Max(b.size.x, Mathf.Max(b.size.y, b.size.z)) <= 2f && b.Intersects(hueco)) return c.name;
        }
        return null;
    }

    static void Construir(Transform raiz, string nombre, Vector3 punto, Quaternion giro)
    {
        var g = new GameObject(nombre).transform;
        g.SetParent(raiz, false);
        g.SetPositionAndRotation(punto, giro);      // +Z hacia la sala
        var placa = Plano("Boton_Placa", new Color(0.16f, 0.18f, 0.22f));
        var rojo = Plano("Boton_Rojo", new Color(0.8f, 0.08f, 0.05f));
        Cubo(g, "Placa", new Vector3(0f, 0f, 0.008f), new Vector3(Ancho, Alto, 0.016f), placa);
        var tapa = Cubo(g, "Tapa", new Vector3(0f, 0.015f, 0.03f), new Vector3(0.11f, 0.09f, 0.028f), rojo);
        var rotulo = Texto(g, "Rotulo", "REINICIAR TODO", new Vector3(0f, 0.115f, 0.018f), 0.32f, new Vector2(0.42f, 0.07f));
        rotulo.fontStyle = FontStyles.Bold;
        var estado = Texto(g, "Estado", "", new Vector3(0f, -0.098f, 0.018f), 0.2f, new Vector2(0.42f, 0.125f));
        estado.enableAutoSizing = true;
        estado.fontSizeMin = 0.1f;
        estado.fontSizeMax = 0.2f;

        var caja = g.gameObject.AddComponent<BoxCollider>();
        caja.center = new Vector3(0f, 0f, 0.025f);
        caja.size = new Vector3(Ancho, Alto, 0.05f);
        g.gameObject.AddComponent<XRSimpleInteractable>();
        var boton = g.gameObject.AddComponent<BotonReinicio>();
        boton.estado = estado;
        boton.tapa = tapa.transform;
    }

    static void Comprobar(Transform raiz, string rutaEscena)
    {
        var botones = raiz.GetComponentsInChildren<BotonReinicio>(true);
        if (botones.Length == 2) Ok("2 botones"); else Fallo("hay " + botones.Length + " botones (esperaba 2)");
        int estaticos = 0;
        foreach (var t in raiz.GetComponentsInChildren<Transform>(true))
            if (GameObjectUtility.GetStaticEditorFlags(t.gameObject) != 0) estaticos++;
        if (estaticos == 0) Ok("ningun objeto estatico (no hace falta hornear)"); else Fallo(estaticos + " objetos estaticos");
        if (Object.FindAnyObjectByType<LabBridge>() != null) Ok("LabBridge en la escena"); else Fallo("no hay LabBridge en la escena");
        bool enBuild = false;
        foreach (var s in EditorBuildSettings.scenes) if (s.enabled && s.path == rutaEscena) enBuild = true;
        if (enBuild) Ok("la escena esta en Build Settings"); else Fallo("la escena no esta en Build Settings (la app no podria recargarla)");

        // ReinicioTotal llama a estos metodos al recargar la escena
        var faltan = new List<string>();
        foreach (var t in new[] { typeof(ObstaculosCables), typeof(EnergiaEquipo), typeof(EquipoMontable), typeof(RackMontaje),
                                  typeof(TomaCorriente), typeof(DispensadorCentral), typeof(AlmacenPersistencia),
                                  typeof(ColisionConectores) })
            Metodo(t, "Reiniciar", faltan);
        Metodo(typeof(CableTubular), "AutoInstalar", faltan);
        Metodo(typeof(ConectorVisual), "AlArrancar", faltan);
        Metodo(typeof(RetornoCables), "Instalar", faltan);
        Metodo(typeof(ModoPCArranque), "TrasLaEscena", faltan);
        Metodo(typeof(PresenciaArranque), "TrasLaEscena", faltan);
        if (faltan.Count == 0) Ok("metodos de arranque encontrados"); else Fallo("faltan " + string.Join(", ", faltan));
    }

    static void Metodo(Type t, string nombre, List<string> faltan)
    {
        if (t.GetMethod(nombre, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null) == null)
            faltan.Add(t.Name + "." + nombre);
    }

    // ------------------------------------------------------------------ piezas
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
