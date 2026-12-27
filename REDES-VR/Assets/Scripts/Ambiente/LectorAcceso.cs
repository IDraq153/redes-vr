// =============================================================================
// LectorAcceso.cs  -  REDES-VR
// Lector de tarjeta junto a la puerta de la sala: al tocarlo (mano / poke) o seleccionarlo,
// LED verde y pitido corto. Solo es respuesta visual y sonora: NO controla ninguna cerradura.
// INSPECTOR (lo pone PuertasBuilder): BoxCollider + XRSimpleInteractable + XRPokeFilter +
// AudioSource; 'led' = cubo LED_Lector.
// =============================================================================
using System;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

[RequireComponent(typeof(XRSimpleInteractable))]
[RequireComponent(typeof(AudioSource))]
public class LectorAcceso : MonoBehaviour
{
    public Renderer led;
    public Material ledOn;
    public Material ledOff;
    public float segundos = 0.8f;

    XRSimpleInteractable inter;
    AudioSource audioSrc;
    static AudioClip pitido;
    bool activo;

    void Awake()
    {
        inter = GetComponent<XRSimpleInteractable>();
        audioSrc = GetComponent<AudioSource>();
        audioSrc.playOnAwake = false;
        audioSrc.spatialBlend = 1f;
        audioSrc.minDistance = 0.3f;
        audioSrc.maxDistance = 6f;
        if (pitido == null) pitido = CrearPitido();
        if (led != null) led.sharedMaterial = ledOff;
    }

    void OnEnable()
    {
        inter.selectEntered.AddListener(OnSelect);
        inter.hoverEntered.AddListener(OnHover);
    }

    void OnDisable()
    {
        inter.selectEntered.RemoveListener(OnSelect);
        inter.hoverEntered.RemoveListener(OnHover);
    }

    void OnSelect(SelectEnterEventArgs a) => _ = Leer();

    // El rayo que solo apunta no cuenta: hace falta tocar
    void OnHover(HoverEnterEventArgs a)
    {
        if (a.interactorObject is XRDirectInteractor || a.interactorObject is XRPokeInteractor) _ = Leer();
    }

    public async Awaitable Leer()
    {
        if (activo) return;
        activo = true;
        try
        {
            if (led != null) led.sharedMaterial = ledOn;
            audioSrc.PlayOneShot(pitido, 0.5f);
            await Awaitable.WaitForSecondsAsync(segundos, destroyCancellationToken);
            if (led != null) led.sharedMaterial = ledOff;
        }
        catch (OperationCanceledException) { }
        finally { activo = false; }
    }

    static AudioClip CrearPitido()
    {
        const int rate = 22050;
        int n = (int)(rate * 0.12f);
        var d = new float[n];
        for (int i = 0; i < n; i++)
        {
            float env = Mathf.Min(1f, Mathf.Min(i, n - 1 - i) / (rate * 0.008f));   // sin chasquido
            d[i] = Mathf.Sin(2f * Mathf.PI * 1760f * i / rate) * env * 0.5f;
        }
        var clip = AudioClip.Create("pitido_lector", n, 1, rate, false);
        clip.SetData(d, 0);
        return clip;
    }
}
