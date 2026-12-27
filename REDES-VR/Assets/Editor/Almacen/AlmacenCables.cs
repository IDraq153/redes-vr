// =============================================================================
// AlmacenCables.cs  -  REDES-VR (hito 3): monta el tablero que da cables en /Almacen/Cables.
// Instalar / Quitar son idempotentes. ENERGIA llama a Instalar desde "4. Actualizar equipos y
// racks"; mientras tanto, menu REDES-VR > Almacen > 5. Tablero de cables.
// =============================================================================
#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using Object = UnityEngine.Object;

public static class AlmacenCables
{
    const string Dir = "Assets/Models/Almacen/";
    const string Generados = "Assets/Models/Generados/";
    const string LogPath = "Logs/almacen_cables.txt";
    const float RadioCorriente = 0.0042f;

    static readonly string[] Ganchos = { "Gancho_RedCorto", "Gancho_RedLargo", "Gancho_Troncal", "Gancho_Consola", "Gancho_Corriente" };

    static Transform Raiz()
    {
        var g = EditorSceneManager.GetActiveScene().GetRootGameObjects().FirstOrDefault(x => x.name == "Almacen");
        return g != null ? g.transform : null;
    }

    public static void Quitar(List<string> informe)
    {
        var raiz = Raiz();
        var viejo = raiz != null ? raiz.Find("Cables") : null;
        if (viejo == null) return;
        Object.DestroyImmediate(viejo.gameObject);
        informe.Add("OK     cables: tablero anterior retirado");
    }

    public static void Instalar(List<string> informe)
    {
        var raiz = Raiz();
        if (raiz == null) { informe.Add("FALLO  cables: no hay /Almacen (usa 1. Montar)"); return; }

        // ---- todo lo necesario antes de tocar nada
        var ganchos = new Transform[Ganchos.Length];
        var hijos = raiz.GetComponentsInChildren<Transform>(true);
        for (int i = 0; i < Ganchos.Length; i++)
        {
            ganchos[i] = hijos.FirstOrDefault(t => t.name == Ganchos[i]);
            if (ganchos[i] == null) { informe.Add("FALLO  cables: el tablero no tiene " + Ganchos[i]); return; }
        }
        var cat = ConectoresCatalogo.Cargar();
        var plugs = Object.FindObjectsByType<CableConnector>(FindObjectsInactive.Include)
                          .Where(c => !c.transform.IsChildOf(raiz) && c.transform.Find("CableAnchor") != null &&
                                      c.GetComponent<Rigidbody>() != null && c.GetComponent<XRGrabInteractable>() != null)
                          .OrderByDescending(c => c.gameObject.activeInHierarchy).ThenBy(c => c.cableId, StringComparer.Ordinal).ThenBy(c => c.endpoint, StringComparer.Ordinal).ToList();
        var troncales = cat != null && cat.troncales != null ? cat.troncales : ConectoresCatalogo.TroncalesDefecto;
        var red = plugs.FirstOrDefault(c => !c.IsConsole && !troncales.Contains(c.cableId) && !c.cableId.Contains("_RK")) ??
                  plugs.FirstOrDefault(c => !c.IsConsole);
        var conA = plugs.FirstOrDefault(c => c.IsConsole && c.endpoint == "A");
        var conB = conA != null ? plugs.FirstOrDefault(c => c.IsConsole && c.cableId == conA.cableId && c.endpoint == "B") : null;
        if (red == null || conA == null || conB == null) { informe.Add("FALLO  cables: no encuentro en la escena un conector de red y los dos de consola para copiar"); return; }
        var matCable = Object.FindObjectsByType<CableTubular>(FindObjectsInactive.Include).Select(t => t.material).FirstOrDefault(m => m != null) ??
                       AssetDatabase.LoadAssetAtPath<Material>("Assets/Models/Materials/Cable_Tubular.mat");
        if (matCable == null) { informe.Add("FALLO  cables: falta Cable_Tubular.mat (menu Modelos > M2 Cables)"); return; }
        var fbx = AssetDatabase.LoadAssetAtPath<GameObject>(Dir + "Conector_Corriente.fbx");
        if (fbx == null) { informe.Add("FALLO  cables: falta " + Dir + "Conector_Corriente.fbx"); return; }
        if (TMP_Settings.defaultFontAsset == null) { informe.Add("FALLO  cables: TextMeshPro sin fuente por defecto"); return; }

        Quitar(informe);
        var grupo = Grupo(raiz, "Cables");
        var central = grupo.gameObject.AddComponent<DispensadorCentral>();
        var plantillas = Grupo(grupo, "Plantillas");
        plantillas.gameObject.SetActive(false);
        central.activos = Grupo(grupo, "Activos");
        central.centroTablero = (ganchos[0].position + ganchos[2].position) * 0.5f;
        central.centroTablero.y = (ganchos[0].position.y + ganchos[3].position.y) * 0.5f;
        central.centroTablero.z = ganchos[0].position.z - 0.055f;

        // ---- plantillas
        Material azul = cat != null ? cat.botaAzul : null, morada = cat != null ? cat.botaMorada : null;
        var negro = Mat("Cable_Corriente", new Color(0.035f, 0.035f, 0.04f), 0.35f);
        var redA = Copia(red, plantillas, "Red_A", "A", azul, cat);
        var redB = Copia(red, plantillas, "Red_B", "B", azul, cat);
        var tA = Copia(red, plantillas, "Troncal_A", "A", morada, cat);
        var tB = Copia(red, plantillas, "Troncal_B", "B", morada, cat);
        var cA = Copia(conA, plantillas, "Consola_A", "A", null, cat);
        var cB = Copia(conB, plantillas, "Consola_B", "B", null, cat);
        var movimiento = red.GetComponent<XRGrabInteractable>().movementType;
        var pA = Corriente(fbx, "ConC_Equipo", false, plantillas, movimiento);
        var pB = Corriente(fbx, "ConC_PDU", true, plantillas, movimiento);
        if (pA == null || pB == null) { informe.Add("FALLO  cables: Conector_Corriente.fbx sin ConC_Equipo / ConC_PDU"); return; }

        central.plantillas = new[]
        {
            P(redA, redB, matCable, CableTubular.TipoCable.Red),
            P(redA, redB, matCable, CableTubular.TipoCable.Red),
            P(tA, tB, matCable, CableTubular.TipoCable.Troncal),
            P(cA, cB, matCable, CableTubular.TipoCable.Consola),
            P(pA, pB, negro, CableTubular.TipoCable.Red, RadioCorriente, false),
        };

        // ---- ganchos: rollo colgado + rotulo
        Material[] colores =
        {
            Mat("Rollo_Azul", CableTubular.ColorRed, 0.45f), Mat("Rollo_Azul", CableTubular.ColorRed, 0.45f),
            Mat("Rollo_Morado", CableTubular.ColorTroncal, 0.45f), Mat("Rollo_Celeste", CableTubular.ColorConsola, 0.45f), negro
        };
        Mesh fino = Rollo("Rollo_Cable_Fino", 0.0032f), grueso = Rollo("Rollo_Cable_Grueso", RadioCorriente);
        central.ganchos = new DispensadorCable[Ganchos.Length];
        for (int i = 0; i < Ganchos.Length; i++)
        {
            var tipo = (TipoDispensado)i;
            var go = Grupo(grupo, "Dispensador_" + tipo).gameObject;
            go.transform.position = ganchos[i].position + new Vector3(0f, -0.085f, 0f);

            var rollo = new GameObject("Rollo");
            rollo.transform.SetParent(go.transform, false);
            rollo.AddComponent<MeshFilter>().sharedMesh = tipo == TipoDispensado.Corriente ? grueso : fino;
            var mr = rollo.AddComponent<MeshRenderer>();
            mr.sharedMaterial = colores[i];
            mr.shadowCastingMode = ShadowCastingMode.Off;

            var texto = new GameObject("Rotulo");
            texto.transform.SetParent(go.transform, false);
            texto.transform.localPosition = new Vector3(0f, 0f, 0.006f);
            texto.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);       // TMP se lee mirando hacia su +Z
            var tmp = texto.AddComponent<TextMeshPro>();
            tmp.font = TMP_Settings.defaultFontAsset;
            tmp.rectTransform.sizeDelta = new Vector2(0.16f, 0.06f);
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.fontSize = 0.22f;
            tmp.color = Color.black;
            tmp.text = DispensadorLogica.Rotulo(DispensadorLogica.Limite(tipo));

            var col = go.AddComponent<BoxCollider>();
            col.size = new Vector3(0.20f, 0.20f, 0.03f);
            var inter = go.AddComponent<XRSimpleInteractable>();
            inter.colliders.Clear();
            inter.colliders.Add(col);
            var d = go.AddComponent<DispensadorCable>();
            d.tipo = tipo; d.central = central; d.rotulo = tmp; d.rollo = mr;
            central.ganchos[i] = d;
        }

        foreach (var c in grupo.GetComponentsInChildren<Component>(true)) if (c != null) EditorUtility.SetDirty(c);
        informe.Add("OK     cables: 5 ganchos (" + string.Join(", ", Enumerable.Range(0, DispensadorLogica.Tipos).Select(i =>
                    $"{(TipoDispensado)i} {DispensadorLogica.Largo((TipoDispensado)i):0.0} m x{DispensadorLogica.Limite((TipoDispensado)i)}")) +
                    $"; a la vez {DispensadorLogica.MaxTotal}); copiados de {red.cableId} y {conA.cableId}");
    }

    static Transform Grupo(Transform padre, string nombre)
    {
        var g = new GameObject(nombre).transform;
        g.SetParent(padre, false);
        return g;
    }

    static DispensadorCentral.Plantilla P(GameObject a, GameObject b, Material m, CableTubular.TipoCable aspecto,
                                          float radio = 0.0029f, bool etiquetas = true)
        => new DispensadorCentral.Plantilla { extremoA = a, extremoB = b, material = m, aspecto = aspecto, radio = radio, etiquetas = etiquetas };

    // Copia de un conector de la escena: mismo cuerpo, collider, agarre y aspecto.
    static GameObject Copia(CableConnector origen, Transform padre, string nombre, string extremo, Material bota, ConectoresCatalogo cat)
    {
        var go = Object.Instantiate(origen.gameObject, padre);      // el padre esta apagado: no corre nada
        go.name = nombre;
        go.SetActive(false);
        foreach (var t in go.GetComponentsInChildren<Transform>(true)) GameObjectUtility.SetStaticEditorFlags(t.gameObject, 0);
        var cc = go.GetComponent<CableConnector>();
        cc.cableId = (cc.IsConsole ? "Consola_ALM_" : "ALM_") + "plantilla";
        cc.endpoint = extremo;
        cc.ConnectedPort = null;
        if (cat != null && cat.activo) ConectorVisual.Instalar(cc, cat);
        if (bota != null)
        {
            var b = go.transform.Find(ConectorVisual.NombreRj45 + "/M1_Bota") ?? go.transform.Find("Bota");
            var r = b != null ? b.GetComponent<Renderer>() : null;
            if (r != null) r.sharedMaterial = bota;
        }
        var rb = go.GetComponent<Rigidbody>();
        rb.isKinematic = false;
        rb.useGravity = true;
        return go;
    }

    // Origen = punta que entra en la toma (+Z hacia dentro); el cable sale por -Z.
    static GameObject Corriente(GameObject fbx, string pieza, bool pdu, Transform padre, XRBaseInteractable.MovementType movimiento)
    {
        var inst = Object.Instantiate(fbx);
        inst.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        try
        {
            var p = inst.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == pieza);
            var mf = p != null ? p.GetComponent<MeshFilter>() : null;
            if (mf == null) return null;

            var go = new GameObject(pdu ? "Corriente_PDU" : "Corriente_Equipo");
            go.SetActive(false);
            var malla = new GameObject("Malla");
            malla.transform.SetParent(go.transform, false);
            malla.transform.SetPositionAndRotation(p.position, p.rotation);
            malla.transform.localScale = p.lossyScale;
            malla.AddComponent<MeshFilter>().sharedMesh = mf.sharedMesh;
            var mr = malla.AddComponent<MeshRenderer>();
            mr.sharedMaterials = p.GetComponent<MeshRenderer>().sharedMaterials;
            mr.shadowCastingMode = ShadowCastingMode.Off;

            var attach = Grupo(go.transform, "AttachPoint");
            Grupo(go.transform, "CableAnchor").localPosition = new Vector3(0f, 0f, -0.045f);

            var rb = go.AddComponent<Rigidbody>();
            rb.mass = 0.03f;
            rb.linearDamping = 0.6f;
            rb.angularDamping = 6f;
            rb.interpolation = RigidbodyInterpolation.Interpolate;
            rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            var caja = go.AddComponent<BoxCollider>();
            caja.center = new Vector3(0f, 0f, -0.0225f);
            caja.size = new Vector3(0.026f, 0.0184f, 0.045f);

            var grab = go.AddComponent<XRGrabInteractable>();
            grab.attachTransform = attach;
            grab.useDynamicAttach = false;
            grab.movementType = movimiento;
            grab.throwOnDetach = false;
            go.AddComponent<ConectorCorriente>().EsLadoPdu = pdu;
            go.transform.SetParent(padre, false);
            return go;
        }
        finally { Object.DestroyImmediate(inst); }
    }

    static Material Mat(string nombre, Color color, float brillo)
    {
        SwitchSetup.EnsureFolder("Assets/Models/Generados");
        string ruta = Generados + nombre + ".mat";
        var m = AssetDatabase.LoadAssetAtPath<Material>(ruta);
        if (m != null) return m;
        m = new Material(Shader.Find("Universal Render Pipeline/Lit")) { enableInstancing = true };
        m.SetColor("_BaseColor", color);
        m.SetFloat("_Metallic", 0f);
        m.SetFloat("_Smoothness", brillo);
        AssetDatabase.CreateAsset(m, ruta);
        return m;
    }

    // Cuatro vueltas colgadas (plano XY), unos 1.300 triangulos.
    static Mesh Rollo(string nombre, float radio)
    {
        string ruta = Generados + nombre + ".asset";
        var hecho = AssetDatabase.LoadAssetAtPath<Mesh>(ruta);
        if (hecho != null) return hecho;
        const int Vueltas = 4, PorVuelta = 28, Lados = 6, N = Vueltas * PorVuelta + 1;
        var v = new Vector3[N * Lados];
        var n = new Vector3[N * Lados];
        var tris = new List<int>((N - 1) * Lados * 6);
        Vector3 Eje(float t)
        {
            float a = t * Vueltas * 2f * Mathf.PI + Mathf.PI * 0.5f, k = t * Vueltas;
            float r = 0.078f + 0.006f * Mathf.Sin(k * 2.3f);
            return new Vector3(Mathf.Cos(a) * r, Mathf.Sin(a) * r, -0.012f + 0.006f * k);
        }
        for (int i = 0; i < N; i++)
        {
            float t = i / (float)(N - 1);
            Vector3 p = Eje(t), tan = (Eje(t + 0.002f) - Eje(t - 0.002f)).normalized;
            Vector3 u = Vector3.Cross(Vector3.forward, tan).normalized, w = Vector3.Cross(tan, u);
            for (int s = 0; s < Lados; s++)
            {
                float a = s * 2f * Mathf.PI / Lados;
                Vector3 d = u * Mathf.Cos(a) + w * Mathf.Sin(a);
                v[i * Lados + s] = p + d * radio;
                n[i * Lados + s] = d;
            }
        }
        for (int i = 0; i < N - 1; i++)
            for (int s = 0; s < Lados; s++)
            {
                int a = i * Lados + s, b = i * Lados + (s + 1) % Lados, c = a + Lados, d = b + Lados;
                tris.Add(a); tris.Add(b); tris.Add(c);
                tris.Add(b); tris.Add(d); tris.Add(c);
            }
        var m = new Mesh { name = nombre, vertices = v, normals = n, triangles = tris.ToArray() };
        m.RecalculateBounds();
        AssetDatabase.CreateAsset(m, ruta);
        return m;
    }
}
#endif
