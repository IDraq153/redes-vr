// =============================================================================
// ModoPCControladorCarga.cs  -  REDES-VR (modo de escritorio, hito 2)
// Parte de ModoPCControlador: cargar equipos (EquipoMontable), montarlos en un rack (RackMontaje),
// apoyarlos en una superficie o devolverlos a la estanteria. SelectEnter/SelectExit reales de XRI.
// El equipo no lo empuja la fisica: cada fotograma se busca una forma de llevarlo que no atraviese nada
// (sin temblores); si no hay ninguna, el jugador no avanza.
// =============================================================================
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

public partial class ModoPCControlador
{
    enum Destino { Nada, Rack, Estante, Superficie }

    // ---- equipo en la mano
    EquipoMontable equipo;
    ModoPCCargaGrande datosCarga;
    Vector3 cajaCentro, cajaMitad;                  // en el espacio del equipo
    Vector3 asaPos; Quaternion asaRot;              // punto de agarre respecto del equipo
    Vector3 relPos; Quaternion relRot;              // equipo respecto del jugador (suavizado)
    Vector3 cargaPos; Quaternion cargaRot;          // pose en el mundo
    int postura;
    bool posturaLibre;
    Vector3 pieAntes; float rumboAntes;
    ModoPCCargaLogica.Libre hayHueco;
    static readonly Collider[] solapes = new Collider[32];

    // ---- destino apuntado
    Destino destino;
    RackMontaje rackGuia;
    readonly ModoPCCargaLogica.SelectorU selector = new ModoPCCargaLogica.SelectorU();
    int uApuntada, uDestino;
    bool destinoValido;
    string motivoDestino;
    Vector3 destinoPos; Quaternion destinoRot;
    Transform sitio;                                // hueco propio en la estanteria

    // ---- movimiento final y sacar
    bool colocando;
    float colocaT;
    Vector3 desdePos; Quaternion desdeRot;
    Destino accion;
    EquipoMontable sacando;
    float sacandoDesde;

    // ---- texto
    Destino textoDestino; Object textoObjeto; int textoU = -1, textoPaso = -1; bool textoValido; string textoMotivo;

    // =================================================================== tomar y soltar

    void TomarEquipo(EquipoMontable e)
    {
        var g = e != null ? e.GetComponent<XRGrabInteractable>() : null;
        if (g == null || enMano != null) return;
        datosCarga = e.GetComponent<ModoPCCargaGrande>();
        if (datosCarga == null)
        {
            datosCarga = e.gameObject.AddComponent<ModoPCCargaGrande>();   // solo en esta ejecucion
            datosCarga.distancia = ModoPCCargaLogica.Distancia;
            datosCarga.bajada = ModoPCCargaLogica.Bajada;
        }
        Transform t = e.transform;
        MedirCaja(t);
        Vector3 pos0 = t.position;
        Quaternion rot0 = t.rotation;
        Transform asa = g.GetAttachTransform(mano);
        mano.attachTransform.SetPositionAndRotation(asa.position, asa.rotation);   // sin salto al agarrar
        if (!mano.Tomar(g, XRBaseInteractable.MovementType.Instantaneous)) return;

        asa = g.GetAttachTransform(mano);
        Quaternion inv = Quaternion.Inverse(rot0);
        asaPos = inv * (asa.position - pos0);
        asaRot = inv * asa.rotation;
        Quaternion rumbo = Quaternion.Inverse(Quaternion.Euler(0f, origen.transform.eulerAngles.y, 0f));
        relPos = rumbo * (pos0 - origen.transform.position);                       // se levanta desde donde esta
        relRot = rumbo * rot0;
        cargaPos = pos0; cargaRot = rot0;

        enMano = g;
        equipo = e;
        collidersMano = g.GetComponentsInChildren<Collider>();
        IgnorarJugador(true);
        postura = 0;
        posturaLibre = false;
        colocando = false;
        selector.Limpiar();
        sitio = BuscarSitio(e.DeviceId);
        if (hayHueco == null) hayHueco = HayHueco;
    }

    // Caja del equipo en su propio espacio, a partir de sus colisionadores.
    void MedirCaja(Transform raiz)
    {
        Vector3 min = default, max = default;
        bool hay = false;
        foreach (var c in raiz.GetComponentsInChildren<Collider>())
        {
            if (c.isTrigger || !c.enabled) continue;
            Vector3 centro, tam;
            Transform espacio = null;
            if (c is BoxCollider b) { centro = b.center; tam = b.size; espacio = b.transform; }
            else if (c is MeshCollider m && m.sharedMesh != null) { centro = m.sharedMesh.bounds.center; tam = m.sharedMesh.bounds.size; espacio = m.transform; }
            else { centro = c.bounds.center; tam = c.bounds.size; }
            for (int i = 0; i < 8; i++)
            {
                Vector3 p = centro + new Vector3((i & 1) == 0 ? -tam.x : tam.x, (i & 2) == 0 ? -tam.y : tam.y, (i & 4) == 0 ? -tam.z : tam.z) * 0.5f;
                if (espacio != null) p = espacio.TransformPoint(p);
                p = raiz.InverseTransformPoint(p);
                min = hay ? Vector3.Min(min, p) : p;
                max = hay ? Vector3.Max(max, p) : p;
                hay = true;
            }
        }
        if (!hay) { min = new Vector3(-0.2415f, -0.022f, -0.28f); max = new Vector3(0.2415f, 0.022f, 0f); }
        cajaCentro = (min + max) * 0.5f;
        cajaMitad = (max - min) * 0.5f;
    }

    static Transform BuscarSitio(string id)
    {
        var estante = GameObject.Find("/Almacen/Muebles/Estanteria");
        if (estante == null) return null;
        string nombre = "Sitio_" + id;
        foreach (var t in estante.transform.GetComponentsInChildren<Transform>(true))
            if (t.name == nombre) return t;
        return null;
    }

    void LimpiarCarga()
    {
        if (rackGuia != null) rackGuia.OcultarGuia();
        rackGuia = null;
        equipo = null;
        destino = Destino.Nada;
        colocando = false;
        textoU = -1; textoObjeto = null;
    }

    // =================================================================== llevarlo

    // Se llama despues de mover al jugador.
    void ActualizarCarga(TerminalPanel enfocado)
    {
        if (equipo == null) return;
        if (colocando) { Colocando(); return; }

        postura = Mathf.Max(postura, 0);
        int nueva = ModoPCCargaLogica.Elegir(hayHueco, postura);
        if (nueva < 0 && posturaLibre && enfocado == null)
        {
            // No cabe de ninguna forma: se deshace el paso (y el giro) de este fotograma.
            // Sin apagar la capsula: apagarla borra los Physics.IgnoreCollision de sillas y equipos.
            origen.transform.position = pieAntes;
            origen.transform.rotation = Quaternion.Euler(0f, rumboAntes, 0f);
            Physics.SyncTransforms();
            nueva = ModoPCCargaLogica.Elegir(hayHueco, postura);
        }
        posturaLibre = nueva >= 0;
        if (nueva >= 0) postura = nueva;

        PoseRelativa(postura, out Vector3 meta, out Quaternion metaRot);
        float k = 1f - Mathf.Exp(-15f * Time.deltaTime);
        relPos = Vector3.Lerp(relPos, meta, k);
        relRot = Quaternion.Slerp(relRot, metaRot, k);
        Quaternion rumbo = Quaternion.Euler(0f, origen.transform.eulerAngles.y, 0f);
        cargaPos = origen.transform.position + rumbo * relPos;
        cargaRot = rumbo * relRot;
    }

    void PoseRelativa(int i, out Vector3 pos, out Quaternion rot)
    {
        var p = ModoPCCargaLogica.Posturas[i];
        // cara frontal hacia el jugador; de punta, hacia arriba
        rot = p.canto ? Quaternion.Euler(-90f, 180f + p.giro, 0f) : Quaternion.Euler(0f, 180f + p.giro, 0f);
        pos = ModoPCCargaLogica.Centro(p, datosCarga.distancia, datosCarga.bajada, ojos, pitch, cajaMitad) - rot * cajaCentro;
    }

    bool HayHueco(int i, float margen)
    {
        PoseRelativa(i, out Vector3 pos, out Quaternion rot);
        Quaternion rumbo = Quaternion.Euler(0f, origen.transform.eulerAngles.y, 0f);
        Vector3 pie = origen.transform.position;
        Quaternion mundo = rumbo * rot;
        Vector3 centro = pie + rumbo * pos + mundo * cajaCentro;
        if (!Libre(centro, mundo, margen, true)) return false;
        // que no quede al otro lado de una pared fina
        Vector3 desde = new Vector3(pie.x, centro.y, pie.z);
        Vector3 v = centro - desde;
        float largo = v.magnitude;
        if (largo < 0.02f) return true;
        int n = Physics.RaycastNonAlloc(desde, v * (1f / largo), hits, largo, ~0, QueryTriggerInteraction.Ignore);
        for (int k = 0; k < n; k++)
            if (!SeIgnora(hits[k].collider, true)) return false;
        return true;
    }

    bool Libre(Vector3 centro, Quaternion rot, float margen, bool sinJugador)
    {
        Vector3 mitad = cajaMitad + Vector3.one * (margen - 0.004f);
        int n = Physics.OverlapBoxNonAlloc(centro, mitad, solapes, rot, ~0, QueryTriggerInteraction.Ignore);
        for (int k = 0; k < n; k++)
            if (!SeIgnora(solapes[k], sinJugador)) return false;
        return true;
    }

    // El propio equipo, los conectores sueltos y (al llevarlo) el jugador no estorban.
    bool SeIgnora(Collider c, bool sinJugador)
    {
        if (c == cc) return sinJugador;
        if (enMano != null && c.transform.IsChildOf(enMano.transform)) return true;
        return c.GetComponentInParent<CableConnector>() != null;
    }

    // =================================================================== destino

    // Donde quedaria si se hace clic ahora. 'obstaculo' = lo primero que corta la mira.
    void BuscarDestino(Ray r, float obstaculo)
    {
        var rackAntes = rackGuia;
        destino = Destino.Nada;
        destinoValido = false;
        motivoDestino = null;

        if (RackMontaje.BuscarPorRayo(r, ModoPCCargaLogica.AlcanceRack, equipo, out RackMontaje rack, out int u,
                                      out Pose pose, out bool valida, out string motivo) && rack != null &&
            obstaculo > Vector3.Distance(r.origin, pose.position) - 0.6f)
        {
            if (rack != rackAntes) selector.Limpiar();
            uApuntada = u;
            int elegida = ModoPCCargaLogica.LimitarU(selector.Actual(u), equipo.AlturaU);
            if (elegida != u) valida = rack.Evaluar(equipo, elegida, out pose, out motivo);
            destino = Destino.Rack;
            rackGuia = rack;
            uDestino = elegida;
            destinoValido = valida;
            motivoDestino = motivo;
            destinoPos = pose.position;
            destinoRot = pose.rotation;
            if (rackAntes != null && rackAntes != rack) rackAntes.OcultarGuia();
            rack.MostrarGuia(elegida, equipo.AlturaU, valida);
            return;
        }
        if (rackAntes != null) rackAntes.OcultarGuia();
        rackGuia = null;
        selector.Limpiar();

        if (sitio != null)
        {
            Quaternion rot = Quaternion.Euler(0f, 90f, 0f);           // como estan en la estanteria
            Vector3 centro = sitio.position + rot * cajaCentro;
            Quaternion inv = Quaternion.Inverse(rot);
            if (ModoPCCargaLogica.RayoCaja(inv * (r.origin - centro), inv * r.direction, cajaMitad + Vector3.one * 0.03f, out float t) &&
                t <= ModoPCCargaLogica.AlcanceRack && t <= obstaculo + 0.08f)
            {
                destino = Destino.Estante;
                destinoValido = true;
                destinoPos = sitio.position;
                destinoRot = rot;
                return;
            }
        }

        int n = Physics.RaycastNonAlloc(r.origin, r.direction, hits, ModoPCCargaLogica.AlcanceRack, ~0, QueryTriggerInteraction.Ignore);
        float cerca = float.MaxValue;
        Vector3 punto = default, normal = default;
        for (int i = 0; i < n; i++)
        {
            if (hits[i].distance >= cerca || SeIgnora(hits[i].collider, true)) continue;
            cerca = hits[i].distance;
            punto = hits[i].point;
            normal = hits[i].normal;
        }
        if (cerca == float.MaxValue || normal.y < 0.7f) return;
        destino = Destino.Superficie;
        destinoValido = Apoyo(punto);
        if (!destinoValido) motivoDestino = "No cabe ahí";
    }

    // Nivelado sobre 'punto', de frente al jugador; si no cabe asi, atravesado.
    bool Apoyo(Vector3 punto)
    {
        float rumbo = origen.transform.eulerAngles.y + 180f;
        for (int i = 0; i < 3; i++)
        {
            Quaternion rot = Quaternion.Euler(0f, rumbo + (i == 0 ? 0f : i == 1 ? 90f : -90f), 0f);
            Vector3 centro = punto + Vector3.up * (cajaMitad.y + 0.006f);
            if (!Libre(centro, rot, 0f, false)) continue;
            destinoPos = centro - rot * cajaCentro;
            destinoRot = rot;
            return true;
        }
        return false;
    }

    void ClicCargando()
    {
        if (colocando) return;
        if (destino == Destino.Nada) { Avisar("Apunta a un rack, mesa, balda o suelo  (G: soltar)"); return; }
        if (!destinoValido) { Avisar(motivoDestino ?? "Ahí no se puede"); return; }
        Empezar(destino);
    }

    // G: lo deja apoyado y nivelado debajo de donde esta.
    void SoltarEquipo()
    {
        if (colocando) return;
        Vector3 centro = cargaPos + cargaRot * cajaCentro;
        Vector3 frente = Quaternion.Euler(0f, origen.transform.eulerAngles.y, 0f) * Vector3.forward;
        for (int paso = 0; paso < 3; paso++)
        {
            Vector3 desde = centro + frente * (paso * 0.2f);
            int n = Physics.RaycastNonAlloc(desde, Vector3.down, hits, 3f, ~0, QueryTriggerInteraction.Ignore);
            float cerca = float.MaxValue;
            Vector3 punto = default;
            for (int i = 0; i < n; i++)
                if (hits[i].distance < cerca && !SeIgnora(hits[i].collider, true)) { cerca = hits[i].distance; punto = hits[i].point; }
            if (cerca == float.MaxValue || !Apoyo(punto)) continue;
            if (rackGuia != null) rackGuia.OcultarGuia();
            rackGuia = null;
            Empezar(Destino.Superficie);
            return;
        }
        Avisar("Aquí no cabe: apunta a una mesa o al suelo");
    }

    void Empezar(Destino que)
    {
        accion = que;
        colocando = true;
        colocaT = 0f;
        desdePos = cargaPos;
        desdeRot = cargaRot;
    }

    // Movimiento corto hasta el sitio; al llegar se suelta.
    void Colocando()
    {
        colocaT += Time.deltaTime / ModoPCCargaLogica.TiempoColocar;
        float s = Mathf.Clamp01(colocaT);
        s = s * s * (3f - 2f * s);
        if (accion == Destino.Rack)
        {
            Vector3 antes = destinoPos + destinoRot * Vector3.forward * 0.2f;      // primero enfrente, luego entra
            cargaPos = s < 0.6f ? Vector3.Lerp(desdePos, antes, s / 0.6f) : Vector3.Lerp(antes, destinoPos, (s - 0.6f) / 0.4f);
            cargaRot = Quaternion.Slerp(desdeRot, destinoRot, Mathf.Clamp01(s / 0.6f));
        }
        else
        {
            cargaPos = Vector3.Lerp(desdePos, destinoPos, s);
            cargaRot = Quaternion.Slerp(desdeRot, destinoRot, s);
        }
        if (colocaT < 1.05f) return;                    // un fotograma mas: XRI ya lo llevo al sitio

        var e = equipo;
        var rack = rackGuia;
        var que = accion;
        int u = uDestino;
        Vector3 pos = destinoPos;
        Quaternion rot = destinoRot;
        Soltar();
        Trasladar(e.transform, pos, rot);
        if (que == Destino.Rack)
        {
            if (e.Montar(rack, u)) Avisar(e.Nombre + " montado en U" + u);
            else { TomarEquipo(e); Avisar("No se pudo montar"); }
        }
        else if (que == Destino.Estante) e.DevolverAlEstante();
    }

    // =================================================================== sacar un equipo montado

    void EmpezarASacar(EquipoMontable e)
    {
        if (!e.PuedeSacarse(out string motivo)) { Avisar(motivo); return; }
        sacando = e;
        sacandoDesde = Time.unscaledTime;
    }

    void ActualizarSacar(Mouse mouse)
    {
        if (sacando == null) return;
        if (!mouse.leftButton.isPressed || blanco.que != Que.Equipo || blanco.equipo != sacando)
        {
            sacando = null;
            Avisar("Mantén el clic en el chasis para sacarlo");
            return;
        }
        if (Time.unscaledTime - sacandoDesde < ModoPCCargaLogica.MantenerSacar) return;
        var e = sacando;
        sacando = null;
        e.Desmontar();
        TomarEquipo(e);
    }

    // =================================================================== texto junto a la mira

    bool TextoDeCarga()
    {
        bool llevando = equipo != null && blanco.que != Que.Simple && blanco.que != Que.BotonUI;
        if (!llevando && blanco.que != Que.Equipo) return false;
        var e = llevando ? equipo : blanco.equipo;
        Object objeto = llevando && destino == Destino.Rack ? (Object)rackGuia : e;
        Destino d = llevando ? destino : Destino.Nada;
        int u = d == Destino.Rack ? uDestino : e.Montado ? e.U : 0;
        int paso = sacando != null ? (int)((Time.unscaledTime - sacandoDesde) / ModoPCCargaLogica.MantenerSacar * 5f) : -1;
        if (claveQue == (Que)(-4) && d == textoDestino && objeto == textoObjeto && u == textoU && paso == textoPaso &&
            destinoValido == textoValido && motivoDestino == textoMotivo) return true;
        claveQue = (Que)(-4);
        textoDestino = d; textoObjeto = objeto; textoU = u; textoPaso = paso; textoValido = destinoValido; textoMotivo = motivoDestino;

        string s;
        switch (d)
        {
            case Destino.Rack:
                s = NombreRack(rackGuia) + " · U" + u + (destinoValido ? " — clic para montar   (rueda: otra U)" : " — " + motivoDestino);
                break;
            case Destino.Estante:
                s = e.DeviceId + " · su sitio en la estantería — clic para devolverlo";
                break;
            case Destino.Superficie:
                s = destinoValido ? "Clic: dejarlo aquí" : motivoDestino;
                break;
            default:
                if (llevando) s = e.DeviceId + " en la mano — apunta a un rack, mesa, balda o suelo   G: soltar";
                else if (!e.Montado) s = e.DeviceId + " · " + e.Nombre + " — clic para cargar";
                else s = e.DeviceId + " · " + NombreRack(e.Rack) + " U" + u +
                         (paso >= 0 ? " — sacando " + Mathf.Min(paso * 20, 100) + " %" : " — mantén el clic para sacar");
                break;
        }
        hud.Texto(s);
        return true;
    }

    static string NombreRack(RackMontaje r)
        => r == null ? "Rack" : r.RackId == "PRACTICA" ? "Rack de práctica" : "Rack " + r.RackId;
}
