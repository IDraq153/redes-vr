// =============================================================================
// PizarraAula.cs  -  REDES-VR (Pulido P2: pizarra usable)
// Gestor de la pizarra del aula. Una sola RenderTexture (2048x1024 por defecto) compartida por
// las superficies (PizarraSuperficie): cada una usa su rectangulo de uv (p. ej. mitad izquierda /
// derecha = 1024x1024 por pizarra de 1,24 x 1,24 m).
//
// - Dibujo en GPU: Trazar() rasteriza solo el rectangulo del trazo con el shader REDES-VR/PizarraPincel
//   (CommandBuffer + Graphics.ExecuteCommandBuffer). Sin Update(): lo llaman los plumones mientras tocan.
// - La RT se limpia a blanco transparente; las superficies la muestran con Pizarra_Tinta.mat
//   (URP Lit transparente) a 2 mm delante de la pizarra del FBX, que conserva su horneado.
// - Limpiar(superficie) borra solo esa pizarra; LimpiarTodo() borra la RT.
// - GuardarPngAsync(): AsyncGPUReadback + codificacion PNG en hilo de fondo ->
//   <repositorio>\EVIDENCIA\pizarra_aaaammdd_hhmmss.png (Editor y app compilada).
// Inspector: lo monta REDES-VR > Pulido > Pizarra > 1. Montar pizarra usable (raiz "Pulido_Pizarra").
// Si los trazos salen invertidos arriba/abajo, marcar 'invertirV'.
// =============================================================================
using System.IO;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

public class PizarraAula : MonoBehaviour
{
    [Header("RenderTexture")]
    public int ancho = 2048;
    public int alto = 1024;
    [Tooltip("Marcar si los trazos aparecen invertidos arriba/abajo respecto del plumon.")]
    public bool invertirV = false;

    [Header("Materiales (los asigna el montador)")]
    [Tooltip("URP Lit transparente que muestra la RT (se instancia en ejecucion).")]
    public Material materialTinta;
    [Tooltip("REDES-VR/PizarraPincel con alfa One/OneMinusSrcAlpha.")]
    public Material pincel;
    [Tooltip("REDES-VR/PizarraPincel con alfa Zero/OneMinusSrcAlpha.")]
    public Material borrador;

    [Header("Guardar PNG")]
    [Tooltip("Carpeta relativa a la raiz del repositorio (dos niveles sobre Assets / REDES-VR_Data).")]
    public string carpetaEvidencia = "EVIDENCIA";

    public RenderTexture RT { get; private set; }
    public static PizarraAula Instancia { get; private set; }

    static readonly Color Vacio = new Color(1f, 1f, 1f, 0f);
    static readonly int IdColor = Shader.PropertyToID("_Color");
    static readonly int IdSeg = Shader.PropertyToID("_Seg");
    static readonly int IdParams = Shader.PropertyToID("_Params");

    CommandBuffer cb;
    Mesh quad;
    MaterialPropertyBlock mpb;
    Material tinta;
    bool guardando;

    void Awake()
    {
        Instancia = this;
        RT = new RenderTexture(ancho, alto, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
        { name = "Pizarra_RT", useMipMap = false, autoGenerateMips = false, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, antiAliasing = 1 };
        RT.Create();
        cb = new CommandBuffer { name = "Pizarra" };
        mpb = new MaterialPropertyBlock();
        quad = new Mesh { name = "Pizarra_QuadUV" };
        quad.SetVertices(new[] { new Vector3(0, 0, 0), new Vector3(0, 1, 0), new Vector3(1, 1, 0), new Vector3(1, 0, 0) });
        quad.SetTriangles(new[] { 0, 1, 2, 0, 2, 3 }, 0);
        quad.bounds = new Bounds(new Vector3(0.5f, 0.5f, 0f), new Vector3(1f, 1f, 1f));

        tinta = materialTinta != null ? new Material(materialTinta) { name = "Pizarra_Tinta (RT)" } : null;
        if (tinta != null) { tinta.SetTexture("_BaseMap", RT); tinta.mainTexture = RT; }
        foreach (var s in GetComponentsInChildren<PizarraSuperficie>(true)) s.Init(this, tinta);
        LimpiarTodo();
    }

    void OnDestroy()
    {
        if (Instancia == this) Instancia = null;
        cb?.Release();
        if (RT != null) { RT.Release(); Destroy(RT); }
        if (quad != null) Destroy(quad);
        if (tinta != null) Destroy(tinta);
    }

    // ------------------------------------------------------------------ dibujo
    /// <summary>Traza un segmento entre dos puntos uv (0..1) de la superficie. radioPx en pixeles de la RT.</summary>
    public void Trazar(PizarraSuperficie s, Vector2 a01, Vector2 b01, Color c, float radioPx, bool borrar)
    {
        if (s == null || RT == null) return;
        Vector2 a = s.ARt(a01), b = s.ARt(b01);
        float rx = (radioPx + 2f) / ancho, ry = (radioPx + 2f) / alto;
        Rect r = s.uvRect;
        float x0 = Mathf.Max(Mathf.Min(a.x, b.x) - rx, r.xMin), x1 = Mathf.Min(Mathf.Max(a.x, b.x) + rx, r.xMax);
        float y0 = Mathf.Max(Mathf.Min(a.y, b.y) - ry, r.yMin), y1 = Mathf.Min(Mathf.Max(a.y, b.y) + ry, r.yMax);
        if (x1 <= x0 || y1 <= y0) return;
        Dibujar(x0, y0, x1, y1, a, b, radioPx, borrar ? Color.white : c, borrar ? borrador : pincel);
    }

    /// <summary>Borra solo el rectangulo de esa superficie.</summary>
    public void Limpiar(PizarraSuperficie s)
    {
        if (s == null) return;
        Rect r = s.uvRect;
        Dibujar(r.xMin, r.yMin, r.xMax, r.yMax, r.center, r.center, 1e6f, Color.white, borrador);
    }

    public void LimpiarTodo()
    {
        if (RT == null) return;
        cb.Clear();
        cb.SetRenderTarget(RT);
        cb.ClearRenderTarget(false, true, Vacio);
        Graphics.ExecuteCommandBuffer(cb);
    }

    void Dibujar(float x0, float y0, float x1, float y1, Vector2 a, Vector2 b, float radioPx, Color c, Material m)
    {
        if (m == null) return;
        if (invertirV) { float t0 = 1f - y1, t1 = 1f - y0; y0 = t0; y1 = t1; a.y = 1f - a.y; b.y = 1f - b.y; }
        mpb.SetColor(IdColor, c);
        mpb.SetVector(IdSeg, new Vector4(a.x, a.y, b.x, b.y));
        mpb.SetVector(IdParams, new Vector4(radioPx, ancho, alto, 0f));
        cb.Clear();
        cb.SetRenderTarget(RT);
        cb.SetViewProjectionMatrices(Matrix4x4.identity, Matrix4x4.Ortho(0f, 1f, 0f, 1f, -1f, 1f));
        cb.DrawMesh(quad, Matrix4x4.TRS(new Vector3(x0, y0, 0f), Quaternion.identity, new Vector3(x1 - x0, y1 - y0, 1f)), m, 0, 0, mpb);
        Graphics.ExecuteCommandBuffer(cb);
    }

    // ------------------------------------------------------------------ guardar
    // En la app instalada no se escribe junto al programa, sino en los datos del usuario.
    public string CarpetaEvidencia => Path.GetFullPath(Application.isEditor
        ? Path.Combine(Application.dataPath, "..", "..", carpetaEvidencia)
        : Path.Combine(Application.persistentDataPath, carpetaEvidencia));

    /// <summary>Guarda la RT completa (las dos pizarras, sobre blanco) como PNG. Devuelve la ruta o null.</summary>
    public async Awaitable<string> GuardarPngAsync()
    {
        if (RT == null || guardando) return null;
        guardando = true;
        try
        {
            var req = await AsyncGPUReadback.RequestAsync(RT, 0, TextureFormat.RGBA32);
            if (req.hasError) { Debug.LogWarning("[Pizarra] Error leyendo la RT."); return null; }
            byte[] px = req.GetData<byte>().ToArray();
            int w = ancho, h = alto;
            bool flip = invertirV;
            string dir = CarpetaEvidencia;
            string ruta = Path.Combine(dir, "pizarra_" + System.DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".png");

            await Awaitable.BackgroundThreadAsync();
            for (int i = 3; i < px.Length; i += 4) px[i] = 255;          // RGB ya esta fundido sobre blanco
            if (flip)
            {
                int row = w * 4; var tmp = new byte[row];
                for (int y = 0; y < h / 2; y++)
                {
                    System.Buffer.BlockCopy(px, y * row, tmp, 0, row);
                    System.Buffer.BlockCopy(px, (h - 1 - y) * row, px, y * row, row);
                    System.Buffer.BlockCopy(tmp, 0, px, (h - 1 - y) * row, row);
                }
            }
            byte[] png = ImageConversion.EncodeArrayToPNG(px, GraphicsFormat.R8G8B8A8_SRGB, (uint)w, (uint)h);
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(ruta, png);
            await Awaitable.MainThreadAsync();
            Debug.Log("[Pizarra] Guardada: " + ruta);
            return ruta;
        }
        catch (System.Exception e)
        {
            await Awaitable.MainThreadAsync();
            Debug.LogWarning("[Pizarra] No se pudo guardar: " + e.Message);
            return null;
        }
        finally { guardando = false; }
    }
}
