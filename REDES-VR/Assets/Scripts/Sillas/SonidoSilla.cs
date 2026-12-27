// SonidoSilla.cs - REDES-VR: rodadura y golpe de las sillas. Clips generados por codigo (una vez para todas);
// el AudioSource se crea la primera vez que la silla suena. Volumen bajo.
using UnityEngine;

public class SonidoSilla
{
    const float VolRodar = 0.10f, VolGolpe = 0.30f;
    const int Hz = 22050;
    static AudioClip rodar, golpe;

    readonly GameObject silla;
    AudioSource rueda, choque;

    public SonidoSilla(GameObject go) => silla = go;

    public void Rodar(float rapidez)
    {
        if (rapidez < 0.08f) { Callar(); return; }
        if (rueda == null)
        {
            if (rodar == null) rodar = CrearRodar();
            rueda = Fuente();
            rueda.clip = rodar;
            rueda.loop = true;
            rueda.volume = 0f;
        }
        float k = Mathf.Clamp01(rapidez / 1.5f);
        rueda.volume = VolRodar * k;
        rueda.pitch = 0.8f + 0.35f * k;
        if (!rueda.isPlaying) rueda.Play();
    }

    public void Callar()
    {
        if (rueda != null && rueda.isPlaying) rueda.Stop();
    }

    public void Golpe(float velocidad)
    {
        if (golpe == null) golpe = CrearGolpe();
        if (choque == null) choque = Fuente();
        choque.PlayOneShot(golpe, VolGolpe * Mathf.Clamp(velocidad / 4f, 0.2f, 1f));
    }

    AudioSource Fuente()
    {
        var a = silla.AddComponent<AudioSource>();
        a.playOnAwake = false;
        a.spatialBlend = 1f;
        a.minDistance = 0.8f;
        a.maxDistance = 8f;
        a.dopplerLevel = 0f;
        return a;
    }

    // ruido grave en bucle de 1 s, con los extremos fundidos para que no chasquee
    static AudioClip CrearRodar()
    {
        var azar = new System.Random(7);
        int cruce = Hz / 10;
        var bruto = new float[Hz + cruce];
        float a = 0f, b = 0f;
        for (int i = 0; i < bruto.Length; i++)
        {
            float r = (float)azar.NextDouble() * 2f - 1f;
            a += 0.12f * (r - a);
            b += 0.12f * (a - b);
            bruto[i] = Mathf.Clamp(b * 4f, -1f, 1f);
        }
        var m = new float[Hz];
        System.Array.Copy(bruto, m, Hz);
        for (int i = 0; i < cruce; i++)
        {
            float t = (float)i / cruce;
            m[i] = bruto[i] * t + bruto[Hz + i] * (1f - t);
        }
        var clip = AudioClip.Create("silla_rodar", Hz, 1, Hz, false);
        clip.SetData(m, 0);
        return clip;
    }

    static AudioClip CrearGolpe()
    {
        var azar = new System.Random(11);
        var m = new float[Hz / 4];
        float a = 0f;
        for (int i = 0; i < m.Length; i++)
        {
            float t = (float)i / Hz;
            a += 0.2f * ((float)azar.NextDouble() * 2f - 1f - a);
            float ataque = Mathf.Min(1f, i / 40f);
            m[i] = ataque * (0.7f * Mathf.Sin(2f * Mathf.PI * 85f * t) * Mathf.Exp(-22f * t) + a * Mathf.Exp(-45f * t));
        }
        var clip = AudioClip.Create("silla_golpe", m.Length, 1, Hz, false);
        clip.SetData(m, 0);
        return clip;
    }
}
