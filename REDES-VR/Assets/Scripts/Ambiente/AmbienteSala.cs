// =============================================================================
// AmbienteSala.cs  -  REDES-VR
// Sonido ambiente del data center generado por codigo (sin archivos de audio): zumbido de sala
// o ventiladores de rack. El clip se crea una sola vez por tipo y se reproduce en bucle sin
// chasquidos (tonos con ciclos enteros y ruido con fundido cruzado). Sin Update().
// INSPECTOR (lo pone AmbienteBuilder): AudioSource + AmbienteSala.
// =============================================================================
using UnityEngine;

[RequireComponent(typeof(AudioSource))]
public class AmbienteSala : MonoBehaviour
{
    public enum Tipo { Zumbido, Ventiladores }

    public Tipo tipo = Tipo.Zumbido;
    [Range(0f, 1f)] public float volumen = 0.12f;
    public float distanciaMin = 1f;
    public float distanciaMax = 9f;
    [Tooltip("Desfase inicial (s) para que dos fuentes iguales no suenen en fase.")]
    public float desfase = 0f;

    static readonly AudioClip[] clips = new AudioClip[2];
    const int Rate = 22050;
    const int Segundos = 4;

    void Start()
    {
        var a = GetComponent<AudioSource>();
        int i = (int)tipo;
        if (clips[i] == null) clips[i] = Crear(tipo);
        a.clip = clips[i];
        a.loop = true;
        a.playOnAwake = false;
        a.volume = volumen;
        a.spatialBlend = 1f;
        a.dopplerLevel = 0f;
        a.rolloffMode = AudioRolloffMode.Linear;
        a.minDistance = distanciaMin;
        a.maxDistance = distanciaMax;
        a.time = Mathf.Repeat(desfase, Segundos);
        a.Play();
    }

    static AudioClip Crear(Tipo tipo)
    {
        int n = Rate * Segundos, fundido = Rate / 4;
        var ruido = new float[n + fundido];
        var rng = new System.Random(7 + (int)tipo);
        float corte = tipo == Tipo.Zumbido ? 0.03f : 0.22f;     // paso bajo: mas grave / mas soplido
        float y = 0f;
        for (int k = 0; k < ruido.Length; k++)
        {
            y += corte * ((float)(rng.NextDouble() * 2.0 - 1.0) - y);
            ruido[k] = y;
        }
        var d = new float[n];
        for (int k = 0; k < n; k++)
        {
            float r = ruido[k];
            if (k < fundido)    // el principio continua donde acaba el final
            {
                float w = k / (float)fundido;
                r = ruido[k] * Mathf.Sqrt(w) + ruido[n + k] * Mathf.Sqrt(1f - w);
            }
            float t = k / (float)Rate;
            float tono = tipo == Tipo.Zumbido
                ? 0.16f * Mathf.Sin(2f * Mathf.PI * 60f * t) + 0.09f * Mathf.Sin(2f * Mathf.PI * 120f * t) + 0.04f * Mathf.Sin(2f * Mathf.PI * 180f * t)
                : 0.05f * Mathf.Sin(2f * Mathf.PI * 215f * t) + 0.03f * Mathf.Sin(2f * Mathf.PI * 430f * t);
            d[k] = Mathf.Clamp(tono + r * (tipo == Tipo.Zumbido ? 2.2f : 0.9f), -1f, 1f);
        }
        var clip = AudioClip.Create("ambiente_" + tipo, n, 1, Rate, false);
        clip.SetData(d, 0);
        return clip;
    }
}
