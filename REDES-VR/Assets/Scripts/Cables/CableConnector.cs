// =============================================================================
// CableConnector.cs  -  REDES-VR (Fase 1)
// Va en el CONECTOR (plug RJ45) que el jugador agarra.
// Requiere en el mismo GameObject: Rigidbody + XRGrabInteractable + Collider (NO trigger).
//
// Feedback multisensorial:
//  - Clic mecánico 3D al encajar / sacar (clip procedural: no necesitas ningún audio).
//  - Vibración háptica en el control que lo soltó (Quest 3S). En el simulador no hace nada.
// =============================================================================
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

[RequireComponent(typeof(XRGrabInteractable))]
public class CableConnector : MonoBehaviour
{
    /// <summary>Tipo de conector (hito 5.4): los puertos CON solo aceptan Console; el resto, Network.</summary>
    public enum PlugKind { Auto, Network, Console }

    [Header("Identificación")]
    [Tooltip("Identificador del cable al que pertenece este extremo (ej. Cable_1).")]
    public string cableId = "Cable_1";
    [Tooltip("Extremo del cable: A o B.")]
    public string endpoint = "A";
    [Tooltip("Auto = se deduce del cableId (\"Consola...\", \"Console...\" o \"CON_...\" = consola; el resto = red RJ45).")]
    public PlugKind kind = PlugKind.Auto;

    /// <summary>true si es un conector de consola (cable celeste).</summary>
    public bool IsConsole => kind == PlugKind.Console ||
        (kind == PlugKind.Auto && cableId != null &&
         (cableId.StartsWith("Consola", System.StringComparison.OrdinalIgnoreCase) ||
          cableId.StartsWith("Console", System.StringComparison.OrdinalIgnoreCase) ||
          cableId.StartsWith("CON_", System.StringComparison.OrdinalIgnoreCase)));

    [Header("Feedback")]
    [Tooltip("Opcional: si se deja vacío se usa un clic generado por código.")]
    public AudioClip connectClip;
    public AudioClip disconnectClip;
    [Range(0f, 1f)] public float hapticAmplitude = 0.5f;
    public float hapticDuration = 0.10f;

    /// <summary>Puerto donde está encajado ahora mismo (null si está libre).</summary>
    public PortSocket ConnectedPort { get; set; }
    public bool IsConnected => ConnectedPort != null;

    [Header("Anti-caída")]
    [Tooltip("Si queda más de esta distancia (m) por debajo de su posición inicial, sin estar agarrado ni conectado, vuelve a su sitio.")]
    public float fallDistance = 0.35f;
    [Tooltip("Segundos que debe estar caído antes de volver a su sitio.")]
    public float respawnDelay = 1.0f;

    XRGrabInteractable grab;
    Rigidbody rb;
    Vector3 homePos;
    Quaternion homeRot;
    float fallenTime;
    AudioSource audioSrc;
    XRBaseInputInteractor lastHolder;   // último control que lo sostuvo
    float lastReleaseTime = -10f;

    static AudioClip defaultIn, defaultOut, defaultReject;
    float nextReject;

    void Awake()
    {
        grab = GetComponent<XRGrabInteractable>();
        rb = GetComponent<Rigidbody>();
        homePos = transform.position;
        homeRot = transform.rotation;
        if (rb != null)
        {
            rb.linearDamping = 0.4f;    // se frena antes al soltarlo
            rb.angularDamping = 4f;     // gira menos y se cae menos del borde
        }

        audioSrc = gameObject.AddComponent<AudioSource>();
        audioSrc.playOnAwake = false;
        audioSrc.spatialBlend = 1f;      // sonido 3D
        audioSrc.minDistance = 0.2f;
        audioSrc.maxDistance = 6f;
        audioSrc.rolloffMode = AudioRolloffMode.Linear;

        if (connectClip == null) connectClip = defaultIn ??= MakeClick(true);
        if (disconnectClip == null) disconnectClip = defaultOut ??= MakeClick(false);
    }

    void OnEnable()
    {
        grab.selectEntered.AddListener(OnGrabbed);
        grab.selectExited.AddListener(OnReleased);
    }

    void OnDisable()
    {
        grab.selectEntered.RemoveListener(OnGrabbed);
        grab.selectExited.RemoveListener(OnReleased);
    }

    // Si se cae al suelo (o atraviesa algo), vuelve a su posición inicial.
    void Update()
    {
        if (rb == null || grab.isSelected) { fallenTime = 0f; return; }

        if (homePos.y - transform.position.y > fallDistance)
        {
            fallenTime += Time.deltaTime;
            if (fallenTime > respawnDelay) Respawn();
        }
        else fallenTime = 0f;
    }

    /// <summary>Posicion inicial (RetornoCables).</summary>
    public Vector3 Casa => homePos;
    public void VolverASitio() => Respawn();

    void Respawn()
    {
        fallenTime = 0f;
        ColisionConectores.PermitirEnchufe(transform);     // vuelve a su sitio: su puerto lo puede tomar
        rb.linearVelocity = Vector3.zero;
        rb.angularVelocity = Vector3.zero;
        transform.SetPositionAndRotation(homePos, homeRot);
    }

    void OnGrabbed(SelectEnterEventArgs args)
    {
        if (args.interactorObject is XRSocketInteractor) return;   // lo tomó un puerto, no una mano
        lastHolder = args.interactorObject as XRBaseInputInteractor;
    }

    void OnReleased(SelectExitEventArgs args)
    {
        if (args.interactorObject is XRSocketInteractor) return;
        lastReleaseTime = Time.time;
    }

    /// <summary>Llamado por PortSocket al encajar (true) o sacar (false) el conector.</summary>
    public void PlayFeedback(bool connected)
    {
        audioSrc.PlayOneShot(connected ? connectClip : disconnectClip);

        // Háptica solo si acaba de soltarlo una mano (encaje); no al sacarlo.
        if (connected && lastHolder != null && Time.time - lastReleaseTime < 0.5f)
            lastHolder.SendHapticImpulse(hapticAmplitude, hapticDuration);
    }

    /// <summary>
    /// Aviso de "este conector no va en este puerto" (hito 5.4): zumbido grave + vibracion en el control
    /// que lo sostiene. Lo llama SmartSocketInteractor; como mucho una vez cada 1,2 s.
    /// Devuelve true si se emitio (para que el puerto muestre tambien su aviso visual).
    /// </summary>
    public bool PlayReject()
    {
        if (Time.time < nextReject) return false;
        nextReject = Time.time + 1.2f;
        if (defaultReject == null) defaultReject = MakeBuzz();
        if (audioSrc != null) audioSrc.PlayOneShot(defaultReject);
        foreach (var i in grab.interactorsSelecting)
            if (i is XRBaseInputInteractor hand) hand.SendHapticImpulse(0.8f, 0.18f);
        return true;
    }

    public override string ToString() => $"{cableId}.{endpoint}";

    // Los mismos sonidos para los conectores de corriente (ConectorCorriente).
    public static AudioClip ClipEncajar => defaultIn != null ? defaultIn : defaultIn = MakeClick(true);
    public static AudioClip ClipSacar => defaultOut != null ? defaultOut : defaultOut = MakeClick(false);
    public static AudioClip ClipRechazo => defaultReject != null ? defaultReject : defaultReject = MakeBuzz();

    // Zumbido de error: dos pulsos graves (0,25 s).
    static AudioClip MakeBuzz()
    {
        const int rate = 44100;
        int n = (int)(rate * 0.25f);
        var data = new float[n];
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)rate;
            bool on = t < 0.10f || (t > 0.14f && t < 0.24f);
            float w = Mathf.Sign(Mathf.Sin(2f * Mathf.PI * 180f * t)) * 0.5f + Mathf.Sin(2f * Mathf.PI * 360f * t) * 0.3f;
            data[i] = on ? w * 0.35f : 0f;
        }
        var clip = AudioClip.Create("buzz_reject", n, 1, rate, false);
        clip.SetData(data, 0);
        return clip;
    }

    // Clic corto: tono + ruido con decaimiento rápido.
    static AudioClip MakeClick(bool connect)
    {
        const int rate = 44100;
        int n = (int)(rate * 0.07f);
        var data = new float[n];
        var rng = new System.Random(connect ? 1 : 2);
        float freq = connect ? 2400f : 1500f;
        float decay = connect ? 70f : 90f;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)rate;
            float env = Mathf.Exp(-t * decay);
            float tone = Mathf.Sin(2f * Mathf.PI * freq * t);
            float noise = (float)(rng.NextDouble() * 2.0 - 1.0);
            data[i] = (tone * 0.6f + noise * 0.4f) * env * 0.6f;
        }
        var clip = AudioClip.Create(connect ? "click_in" : "click_out", n, 1, rate, false);
        clip.SetData(data, 0);
        return clip;
    }
}
