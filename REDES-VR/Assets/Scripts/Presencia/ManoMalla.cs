// =============================================================================
// ManoMalla.cs  -  REDES-VR
// Construye en memoria las dos manos (SkinnedMeshRenderer, 17 huesos) a partir de
// Resources/Presencia/mano.bytes (mano izquierda, generada con bpy); la derecha es su espejo.
// El reloj se genera aqui y va en la misma malla que la mano izquierda (sin draw call extra);
// solo la esfera con la hora es un segundo renderer.
// =============================================================================
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

public class ManoRig
{
    public const int Huesos = 17;
    public Transform raiz;                       // hija de la camara (espacio de camara)
    public SkinnedMeshRenderer malla;
    public MeshRenderer esfera;                  // solo la izquierda
    public readonly Transform[] hueso = new Transform[Huesos];
    public readonly Transform[] punta = new Transform[5];   // pulgar, indice, medio, anular, menique
    public readonly Vector3[] eje = new Vector3[Huesos];    // eje de flexion de cada falange
    public float lado;                           // +1 izquierda, -1 derecha
    public Transform estira;                     // alarga la manga (-z) cuando el equipo agarrado queda lejos
}

public static class ManoMalla
{
    enum C { Piel, Unas, Manga, Puno, Correa, Caja, Boton, Fondo }

    public static Material MaterialPaleta()
    {
        var t = new Texture2D(8, 1, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
        t.SetPixels32(new[] { PresenciaAjustes.Piel, PresenciaAjustes.Unas, PresenciaAjustes.Manga, PresenciaAjustes.Puno,
                              PresenciaAjustes.RelojCorrea, PresenciaAjustes.RelojCaja, PresenciaAjustes.RelojBoton, PresenciaAjustes.RelojFondo });
        t.Apply(false, true);
        // luz propia (ManoPiel.shader): el tono no depende de la luz de la sala. Respaldo: URP Lit.
        var propio = Resources.Load<Shader>("Presencia/ManoPiel");
        var m = new Material(propio != null && propio.isSupported ? propio : Buscar("Universal Render Pipeline/Lit"));
        m.name = "Manos_Paleta";
        m.mainTexture = t;
        if (m.HasProperty("_BaseMap")) m.SetTexture("_BaseMap", t);
        if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", 0.25f);
        return m;
    }

    public static Shader Buscar(string nombre)
    {
        var s = Shader.Find(nombre);
        return s != null ? s : Shader.Find("Sprites/Default");
    }

    class Datos
    {
        public readonly List<Vector3> v = new List<Vector3>(2600), n = new List<Vector3>(2600);
        public readonly List<Vector2> uv = new List<Vector2>(2600);
        public readonly List<BoneWeight> w = new List<BoneWeight>(2600);
        public readonly List<int> t = new List<int>(12000);

        public int Vert(Vector3 p, Vector3 normal, C color, int b0, int b1, float peso)
        {
            v.Add(p); n.Add(normal);
            uv.Add(new Vector2(((int)color + 0.5f) / 8f, 0.5f));
            w.Add(new BoneWeight { boneIndex0 = b0, weight0 = peso, boneIndex1 = b1, weight1 = 1f - peso });
            return v.Count - 1;
        }

        // cara plana (reloj): a-b-c-d con la normal hacia fuera, pegada al antebrazo
        public void Cara(Vector3 a, Vector3 b, Vector3 c, Vector3 d, C color)
        {
            Vector3 nn = Vector3.Cross(b - a, c - a).normalized;
            int i = Vert(a, nn, color, 0, 0, 1f); Vert(b, nn, color, 0, 0, 1f); Vert(c, nn, color, 0, 0, 1f); Vert(d, nn, color, 0, 0, 1f);
            t.Add(i); t.Add(i + 1); t.Add(i + 2); t.Add(i); t.Add(i + 2); t.Add(i + 3);
        }
    }

    public static ManoRig Crear(byte[] bytes, Transform camara, float lado, Material material, Material materialEsfera)
    {
        var rig = new ManoRig { lado = lado };
        var raiz = new GameObject(lado > 0f ? "Mano_Izq" : "Mano_Der").transform;
        raiz.SetParent(camara, false);
        rig.raiz = raiz;
        var d = new Datos();
        var padre = new int[ManoRig.Huesos];
        var sitio = new Vector3[ManoRig.Huesos];
        var espejo = new Vector3(lado, 1f, 1f);

        using (var r = new BinaryReader(new MemoryStream(bytes)))
        {
            int nh = r.ReadInt32();
            if (nh != ManoRig.Huesos) throw new InvalidDataException("mano.bytes: huesos " + nh);
            for (int i = 0; i < nh; i++)
            {
                padre[i] = r.ReadInt32();
                sitio[i] = Vector3.Scale(Leer(r), espejo);
                Vector3 e = Leer(r);
                rig.eje[i] = lado > 0f ? e : new Vector3(e.x, -e.y, -e.z);
            }
            var puntas = new Vector3[5];
            for (int i = 0; i < 5; i++) puntas[i] = Vector3.Scale(Leer(r), espejo);
            int nv = r.ReadInt32();
            for (int i = 0; i < nv; i++)
            {
                Vector3 p = Vector3.Scale(Leer(r), espejo), n = Vector3.Scale(Leer(r), espejo);
                var color = (C)r.ReadByte();
                int b0 = r.ReadByte(), b1 = r.ReadByte();
                float peso = r.ReadSingle();
                if (p.z < -0.27f) { b0 = b1 = ManoRig.Huesos; }     // final de la manga: hueso "estira"
                d.Vert(p, n, color, b0, b1, peso);
            }
            int nt = r.ReadInt32();
            for (int i = 0; i < nt; i++)
            {
                int a = r.ReadUInt16(), b = r.ReadUInt16(), c = r.ReadUInt16();
                d.t.Add(a);
                d.t.Add(lado > 0f ? b : c);
                d.t.Add(lado > 0f ? c : b);
            }

            // huesos (sin rotacion en reposo)
            for (int i = 0; i < nh; i++)
            {
                var h = new GameObject("h" + i).transform;
                h.SetParent(padre[i] < 0 ? raiz : rig.hueso[padre[i]], false);
                h.localPosition = padre[i] < 0 ? sitio[i] : sitio[i] - (padre[i] >= 2 ? sitio[padre[i]] : Vector3.zero);
                rig.hueso[i] = h;
            }
            for (int i = 0; i < 5; i++)
            {
                var h = new GameObject("punta" + i).transform;
                h.SetParent(rig.hueso[4 + 3 * i], false);
                h.localPosition = puntas[i] - sitio[4 + 3 * i];
                rig.punta[i] = h;
            }
        }

        float cara = 0f;
        if (lado > 0f) cara = Reloj(d);

        var mesh = new Mesh { name = raiz.name };
        mesh.SetVertices(d.v); mesh.SetNormals(d.n); mesh.SetUVs(0, d.uv);
        mesh.SetTriangles(d.t, 0);
        mesh.boneWeights = d.w.ToArray();
        rig.estira = new GameObject("estira").transform;
        rig.estira.SetParent(rig.hueso[0], false);
        var huesos = new Transform[ManoRig.Huesos + 1];
        var poses = new Matrix4x4[ManoRig.Huesos + 1];
        for (int i = 0; i < ManoRig.Huesos; i++) { huesos[i] = rig.hueso[i]; poses[i] = Matrix4x4.Translate(-sitio[i]); }
        huesos[ManoRig.Huesos] = rig.estira;
        poses[ManoRig.Huesos] = Matrix4x4.identity;
        mesh.bindposes = poses;

        var go = new GameObject("Malla");
        go.transform.SetParent(raiz, false);
        var s = go.AddComponent<SkinnedMeshRenderer>();
        s.sharedMesh = mesh;
        s.bones = huesos;
        s.rootBone = raiz;
        s.localBounds = new Bounds(new Vector3(0f, -0.2f, 0.4f), new Vector3(2.6f, 2.6f, 2.6f));
        s.sharedMaterial = material;
        Barata(s, camara);
        rig.malla = s;

        if (lado > 0f) rig.esfera = Esfera(rig.hueso[0], cara, materialEsfera, camara);
        return rig;
    }

    static void Barata(Renderer r, Transform camara)
    {
        r.shadowCastingMode = ShadowCastingMode.Off;
        r.receiveShadows = false;
        r.probeAnchor = camara;
        r.lightProbeUsage = LightProbeUsage.Off;          // sin probes ni reflejos: con ellos la piel salia quemada
        r.reflectionProbeUsage = ReflectionProbeUsage.Off;
        r.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
    }

    static Vector3 Leer(BinaryReader r) => new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());

    // Devuelve la altura (y) de la esfera.
    static float Reloj(Datos d)
    {
        const int N = 24;
        const float a = 0.0302f, b = 0.0231f;       // seccion de la muneca en ese punto
        float zc = PresenciaAjustes.RelojPosZ, w = PresenciaAjustes.CorreaAncho, g = PresenciaAjustes.CorreaGrosor;
        var perfil = new[] { new Vector3(a, b, -w / 2), new Vector3(a + g, b + g, -w / 2 + 0.001f),
                             new Vector3(a + g, b + g, w / 2 - 0.001f), new Vector3(a, b, w / 2) };
        for (int f = 0; f < 3; f++)
            for (int i = 0; i < N; i++)
            {
                Vector3 p0 = Anillo(perfil[f], i, N, zc), p1 = Anillo(perfil[f], i + 1, N, zc);
                Vector3 q0 = Anillo(perfil[f + 1], i, N, zc), q1 = Anillo(perfil[f + 1], i + 1, N, zc);
                d.Cara(p0, p1, q1, q0, C.Correa);
            }
        float alto = PresenciaAjustes.CajaAlto, y = b + g + 0.0038f;
        Caja(d, new Vector3(0f, y, zc), PresenciaAjustes.CajaAncho, alto, PresenciaAjustes.CajaLargo, PresenciaAjustes.CajaRadio, C.Caja);
        Caja(d, new Vector3(PresenciaAjustes.CajaAncho / 2 + 0.0012f, y, zc + 0.004f), 0.004f, 0.004f, 0.010f, 0.0012f, C.Boton);
        float cara = y + alto / 2 + 0.00015f, m = PresenciaAjustes.PantallaLado / 2;
        d.Cara(new Vector3(-m, cara, zc - m), new Vector3(-m, cara, zc + m), new Vector3(m, cara, zc + m), new Vector3(m, cara, zc - m), C.Fondo);
        return cara + 0.0002f;
    }

    static Vector3 Anillo(Vector3 p, int i, int n, float zc)
    {
        float t = 2f * Mathf.PI * i / n;
        return new Vector3(p.x * Mathf.Cos(t), p.y * Mathf.Sin(t), zc + p.z);
    }

    // caja de esquinas redondeadas con un bisel arriba
    static void Caja(Datos d, Vector3 c, float sx, float sy, float sz, float radio, C color)
    {
        int k = PresenciaAjustes.PuntosEsquina, n = 4 * k;
        var pts = new Vector2[n];
        for (int q = 0; q < 4; q++)
        {
            float qx = q == 0 || q == 3 ? 1f : -1f, qz = q < 2 ? 1f : -1f;
            for (int i = 0; i < k; i++)
            {
                float t = (q * 90f + i * 90f / (k - 1)) * Mathf.Deg2Rad;
                pts[q * k + i] = new Vector2(qx * (sx / 2 - radio) + radio * Mathf.Cos(t), qz * (sz / 2 - radio) + radio * Mathf.Sin(t));
            }
        }
        var h = new[] { -sy / 2, sy / 2 - 0.0015f, sy / 2 };
        var s = new[] { 1f, 1f, 0.93f };
        for (int f = 0; f < 2; f++)
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                d.Cara(P(c, pts[i], h[f], s[f]), P(c, pts[i], h[f + 1], s[f + 1]), P(c, pts[j], h[f + 1], s[f + 1]), P(c, pts[j], h[f], s[f]), color);
            }
        Vector3 centro = c + new Vector3(0f, sy / 2, 0f);
        for (int i = 0; i < n; i++)
        {
            Vector3 a = P(c, pts[i], h[2], s[2]), b = P(c, pts[(i + 1) % n], h[2], s[2]);
            d.Cara(centro, b, a, a, color);
        }
    }

    static Vector3 P(Vector3 c, Vector2 p, float h, float s) => c + new Vector3(p.x * s, h, p.y * s);

    static MeshRenderer Esfera(Transform antebrazo, float y, Material material, Transform camara)
    {
        float m = PresenciaAjustes.PantallaLado / 2, zc = PresenciaAjustes.RelojPosZ;
        var mesh = new Mesh { name = "Reloj_Esfera" };
        mesh.vertices = new[] { new Vector3(-m, y, zc - m), new Vector3(-m, y, zc + m), new Vector3(m, y, zc + m), new Vector3(m, y, zc - m) };
        mesh.uv = new[] { new Vector2(0, 0), new Vector2(0, 1), new Vector2(1, 1), new Vector2(1, 0) };
        mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
        mesh.RecalculateNormals();
        var go = new GameObject("Reloj_Esfera", typeof(MeshFilter), typeof(MeshRenderer));
        go.transform.SetParent(antebrazo, false);
        go.GetComponent<MeshFilter>().sharedMesh = mesh;
        var r = go.GetComponent<MeshRenderer>();
        r.sharedMaterial = material;
        Barata(r, camara);
        return r;
    }
}
