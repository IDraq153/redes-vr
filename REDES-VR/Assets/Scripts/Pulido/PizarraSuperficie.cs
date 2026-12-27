// =============================================================================
// PizarraSuperficie.cs  -  REDES-VR (Pulido P2)
// Zona dibujable de una pizarra: quad (generado en ejecucion) 2 mm delante de la pizarra del FBX,
// con BoxCollider de 2 cm hacia la pared (los plumones chocan y el raycast de la punta lo detecta).
// Convencion: el +Z local apunta HACIA la pared; +X = derecha y +Y = arriba vistos desde el aula.
// 'uvRect' = porcion de la RenderTexture de PizarraAula que usa esta pizarra.
// La crea el montador (Pulido > Pizarra > 1). No tiene Update().
// =============================================================================
using UnityEngine;
using UnityEngine.Rendering;

[RequireComponent(typeof(BoxCollider))]
public class PizarraSuperficie : MonoBehaviour
{
    [Tooltip("Ancho x alto de la zona dibujable (m).")]
    public Vector2 tamano = new Vector2(1.2f, 1.2f);
    [Tooltip("Porcion de la RenderTexture (0..1).")]
    public Rect uvRect = new Rect(0f, 0f, 0.5f, 1f);

    public PizarraAula Pizarra { get; private set; }
    Mesh mesh;

    public void Init(PizarraAula p, Material tinta)
    {
        Pizarra = p;
        var mf = GetComponent<MeshFilter>(); if (mf == null) mf = gameObject.AddComponent<MeshFilter>();
        var mr = GetComponent<MeshRenderer>(); if (mr == null) mr = gameObject.AddComponent<MeshRenderer>();
        float w = tamano.x * 0.5f, h = tamano.y * 0.5f;
        mesh = new Mesh { name = "Pizarra_Superficie_" + name };
        mesh.SetVertices(new[] { new Vector3(-w, -h, 0), new Vector3(-w, h, 0), new Vector3(w, h, 0), new Vector3(w, -h, 0) });
        mesh.SetNormals(new[] { Vector3.back, Vector3.back, Vector3.back, Vector3.back });
        mesh.SetUVs(0, new[] { new Vector2(uvRect.xMin, uvRect.yMin), new Vector2(uvRect.xMin, uvRect.yMax),
                                new Vector2(uvRect.xMax, uvRect.yMax), new Vector2(uvRect.xMax, uvRect.yMin) });
        mesh.SetTriangles(new[] { 0, 1, 2, 0, 2, 3 }, 0);       // cara visible hacia -Z (el aula)
        mesh.RecalculateBounds();
        mf.sharedMesh = mesh;
        mr.sharedMaterial = tinta;
        mr.shadowCastingMode = ShadowCastingMode.Off;
        mr.receiveShadows = false;
        mr.lightProbeUsage = LightProbeUsage.BlendProbes;
        mr.enabled = tinta != null;
    }

    void OnDestroy() { if (mesh != null) Destroy(mesh); }

    /// <summary>Punto del mundo -> uv 0..1 de esta superficie. false si cae fuera.</summary>
    public bool UvDesdeMundo(Vector3 mundo, out Vector2 uv01)
    {
        Vector3 l = transform.InverseTransformPoint(mundo);
        uv01 = new Vector2(l.x / tamano.x + 0.5f, l.y / tamano.y + 0.5f);
        return uv01.x >= 0f && uv01.x <= 1f && uv01.y >= 0f && uv01.y <= 1f;
    }

    /// <summary>uv 0..1 de la superficie -> uv de la RenderTexture.</summary>
    public Vector2 ARt(Vector2 uv01) =>
        new Vector2(Mathf.Lerp(uvRect.xMin, uvRect.xMax, uv01.x), Mathf.Lerp(uvRect.yMin, uvRect.yMax, uv01.y));

    /// <summary>Pixeles de la RT por metro (para convertir mm del plumon a px).</summary>
    public float PxPorMetro(int anchoRT) => uvRect.width * anchoRT / Mathf.Max(0.01f, tamano.x);
}
