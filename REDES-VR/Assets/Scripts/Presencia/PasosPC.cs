// =============================================================================
// PasosPC.cs  -  REDES-VR (modo de escritorio)
// Pasos por distancia recorrida de verdad (contra una pared no suenan). 6 variantes por piso, sin
// repetir la anterior; caminar, correr y agachado (casi mudo); roce al frenar despues de correr.
// Clips en Resources/Presencia/Pasos (la acustica de cada sala ya va dentro). Sin asignaciones por fotograma.
// =============================================================================
using System.Collections.Generic;
using Unity.XR.CoreUtils;
using UnityEngine;

[DefaultExecutionOrder(500)]
public class PasosPC : MonoBehaviour
{
    enum Piso { Tecnico, Perforada, Pasillo, Aula, Almacen }
    static readonly string[] Nombres = { "tecnico", "perforada", "pasillo", "aula", "almacen" };
    const int Variantes = 6;
    const float ZancadaCaminar = 1.0f, ZancadaCorrer = 1.55f, ZancadaAgachado = 0.65f;

    readonly AudioClip[][] andar = new AudioClip[5][], correr = new AudioClip[5][];
    readonly AudioClip[] roce = new AudioClip[5];
    readonly AudioSource[] fuentes = new AudioSource[2];    // alternas: el cambio de tono no toca la cola anterior
    readonly List<Vector3> baldosas = new List<Vector3>(32);
    XROrigin origen;
    Vector3 antes;
    float acumulado, velocidad, maxima, proximaBusqueda;
    int ultimo = -1, turno;

    void Start()
    {
        for (int p = 0; p < 5; p++)
        {
            andar[p] = new AudioClip[Variantes];
            correr[p] = new AudioClip[Variantes];
            for (int i = 0; i < Variantes; i++)
            {
                andar[p][i] = Resources.Load<AudioClip>("Presencia/Pasos/" + Nombres[p] + "_andar_" + i);
                correr[p][i] = Resources.Load<AudioClip>("Presencia/Pasos/" + Nombres[p] + "_correr_" + i);
            }
            roce[p] = Resources.Load<AudioClip>("Presencia/Pasos/" + Nombres[p] + "_roce");
        }
        for (int i = 0; i < 2; i++)
        {
            var a = gameObject.AddComponent<AudioSource>();
            a.playOnAwake = false;
            a.spatialBlend = 0f;
            fuentes[i] = a;
        }
        var suelo = GameObject.Find("/DC_Realismo/Suelo");
        if (suelo != null)
            foreach (Transform h in suelo.transform)
                if (h.name.StartsWith("Baldosa_Perforada", System.StringComparison.Ordinal)) baldosas.Add(h.position);
    }

    void LateUpdate()
    {
        if (origen == null)
        {
            if (Time.unscaledTime < proximaBusqueda) return;
            proximaBusqueda = Time.unscaledTime + 0.25f;
            origen = FindAnyObjectByType<XROrigin>();
            if (origen == null || origen.Camera == null) { origen = null; return; }
            antes = origen.transform.position;
            return;
        }
        float dt = Time.deltaTime;
        Vector3 pie = origen.transform.position, d = pie - antes;
        antes = pie;
        d.y = 0f;
        float metros = d.magnitude;
        if (dt <= 0f || metros > 0.4f || TerminalPanel.Focused != null) { velocidad = maxima = 0f; return; }

        velocidad = Mathf.Lerp(velocidad, metros / dt, 1f - Mathf.Exp(-12f * dt));
        bool agachado = origen.Camera.transform.position.y - pie.y < ModoPCLogica.OjosDePie - 0.15f;
        bool corriendo = !agachado && velocidad > 3f;
        float zancada = agachado ? ZancadaAgachado : corriendo ? ZancadaCorrer : ZancadaCaminar;

        maxima = Mathf.Max(velocidad, maxima - 8f * dt);
        if (velocidad < 0.3f)
        {
            if (maxima > 2.5f) { var r = roce[(int)PisoEn(pie)]; Tocar(r, PresenciaAjustes.VolRoce); maxima = 0f; }
            acumulado = zancada * 0.6f;         // el primer paso llega pronto
            return;
        }
        acumulado += metros;
        if (acumulado < zancada) return;
        acumulado = Mathf.Min(acumulado - zancada, zancada * 0.5f);

        int i = Random.Range(0, ultimo < 0 ? Variantes : Variantes - 1);
        if (ultimo >= 0 && i >= ultimo) i++;    // nunca la misma dos veces seguidas
        ultimo = i;
        var juego = (corriendo ? correr : andar)[(int)PisoEn(pie)];
        float vol = agachado ? PresenciaAjustes.VolAgachado : corriendo ? PresenciaAjustes.VolCorrer : PresenciaAjustes.VolCaminar;
        Tocar(juego[i], vol * Random.Range(0.85f, 1.1f));
    }

    void Tocar(AudioClip clip, float volumen)
    {
        if (clip == null) return;
        var a = fuentes[turno];
        turno = 1 - turno;
        a.pitch = Random.Range(0.94f, 1.06f);
        a.PlayOneShot(clip, volumen);
    }

    // Data center |x|<=4, |z|<=5. Al sur: almacen (x < -1), pasillo (hasta z -11.25) y aula.
    Piso PisoEn(Vector3 p)
    {
        if (p.z > -5.05f)
        {
            for (int i = 0; i < baldosas.Count; i++)
                if (Mathf.Abs(p.x - baldosas[i].x) <= 0.3f && Mathf.Abs(p.z - baldosas[i].z) <= 0.3f) return Piso.Perforada;
            return Piso.Tecnico;
        }
        if (p.z > -11.25f) return p.x < -1.03f ? Piso.Almacen : Piso.Pasillo;
        return Piso.Aula;
    }
}
