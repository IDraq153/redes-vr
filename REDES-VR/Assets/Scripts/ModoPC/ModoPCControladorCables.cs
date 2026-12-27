// =============================================================================
// ModoPCControladorCables.cs  -  REDES-VR (modo de escritorio, hito 3)
// Parte del controlador: enchufes (puertos y tomas de corriente), cables del tablero y el segundo
// extremo, que viaja con el jugador (a la altura de la cintura) hasta que se enchufa el primero.
// Todo por el camino real de XRI. Nada que configurar en el Inspector.
// =============================================================================
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

public partial class ModoPCControlador
{
    const float LargoSinTiron = 3f;                  // m: los cables del tablero mas largos no tiran del extremo
    static readonly Vector3 SitioReserva = new Vector3(-0.2f, -0.6f, 0.16f);   // desde los ojos, sin cabeceo

    ConectorCorriente corrienteEnMano;
    ModoPCInteractor mano2;
    XRGrabInteractable reserva;                      // el otro extremo del cable que se lleva
    Collider[] collidersReserva;

    bool HayCable => cableEnMano != null || corrienteEnMano != null;

    // =================================================================== enchufes (PortSocket o TomaCorriente)

    static int NumEnchufes => PortSocket.All.Count + TomaCorriente.Todas.Count;

    static Component Enchufe(int i)
    {
        int n = PortSocket.All.Count;
        return i < n ? (Component)PortSocket.All[i] : TomaCorriente.Todas[i - n];
    }

    static XRSocketInteractor SocketDe(Component e)
        => e is TomaCorriente t ? t.Socket : e.GetComponent<XRSocketInteractor>();

    static Vector3 Ancla(Component e)
    {
        if (e is PortSocket p) return p.AnchorPosition;
        var s = ((TomaCorriente)e).Socket;
        return s.attachTransform != null ? s.attachTransform.position : s.transform.position;
    }

    static Vector3 Adentro(Component e)
    {
        var s = SocketDe(e);
        return s != null && s.attachTransform != null ? s.attachTransform.forward : e.transform.forward;
    }

    static bool Ocupado(Component e)
        => e is PortSocket p ? p.ConnectedPlug != null : ((TomaCorriente)e).Ocupada;

    // Lo que hay enchufado (null = libre).
    static XRGrabInteractable Puesto(Component e)
    {
        Component c = null;
        if (e is PortSocket p) c = p.ConnectedPlug;
        else if (e is TomaCorriente t) c = t.Conector;
        return c != null ? c.GetComponent<XRGrabInteractable>() : null;
    }

    static string Nombre(Component e)
        => e is PortSocket p ? p.deviceId + " / " + p.portName : ((TomaCorriente)e).Nombre;

    static bool EsConsola(Component e)
        => e is PortSocket p && string.Equals(p.portName, "CON", System.StringComparison.OrdinalIgnoreCase);

    static bool Vale(ConectorCorriente c, TomaCorriente t) => c != null && c.EsLadoPdu == t.EsPdu;

    // true si el clic sobre 'e' enchufaria (con la mano, o cambiando al otro extremo de corriente).
    bool Compatible(Component e)
    {
        if (e == null || Ocupado(e)) return false;
        if (e is TomaCorriente t)
            return corrienteEnMano != null &&
                   (Vale(corrienteEnMano, t) || (reserva != null && Vale(reserva.GetComponent<ConectorCorriente>(), t)));
        return cableEnMano != null && cableEnMano.IsConsole == EsConsola(e);
    }

    // Suelta de la mano, lleva la punta al enchufe y deja que lo tome el socket (mismo camino que con visor:
    // PortSocket / TomaCorriente, LED, LabBridge, energia). Si no va ahi o lo rechaza, sigue en la mano.
    void Enchufar(Component e)
    {
        if (!HayCable || enMano == null || e == null) return;
        if (Ocupado(e)) { Avisar(Nombre(e) + " esta ocupado"); return; }
        var toma = e as TomaCorriente;
        if (toma != null)
        {
            if (cableEnMano != null) { cableEnMano.PlayReject(); Avisar(Nombre(e) + " es de corriente"); return; }
            if (!Vale(corrienteEnMano, toma))
            {
                // Si el extremo bueno es el que viaja con uno, se cambian solos.
                if (reserva != null && Vale(reserva.GetComponent<ConectorCorriente>(), toma)) CambiarExtremo();
                if (!Vale(corrienteEnMano, toma))
                {
                    if (corrienteEnMano != null) corrienteEnMano.PlayReject();
                    Avisar(toma.EsPdu ? "A la PDU va el otro extremo (el del equipo no)" : "Al equipo va el otro extremo (el de la PDU no)");
                    return;
                }
            }
        }
        else if (corrienteEnMano != null) { corrienteEnMano.PlayReject(); Avisar(Nombre(e) + " no es de corriente"); return; }

        var g = enMano;
        if (!Llega(g, Ancla(e))) { Avisar("El cable no llega hasta " + Nombre(e)); return; }
        var socket = SocketDe(e);
        if (socket == null) return;

        Transform t = g.transform;
        Vector3 posAntes = t.position;
        Quaternion rotAntes = t.rotation;
        float dist = distMano;
        Quaternion giroAntes = giro;
        Soltar();

        Transform destino = socket.attachTransform != null ? socket.attachTransform : e.transform;
        Transform punta = g.attachTransform != null ? g.attachTransform : t;
        Quaternion relRot = Quaternion.Inverse(t.rotation) * punta.rotation;
        Vector3 relPos = Quaternion.Inverse(t.rotation) * (punta.position - t.position);
        Quaternion rot = destino.rotation * Quaternion.Inverse(relRot);
        Trasladar(t, destino.position - rot * relPos, rot);

        var grab = (IXRSelectInteractable)g;
        if (gestor.CanSelect((IXRSelectInteractor)socket, grab))
            socket.interactionManager.SelectEnter((IXRSelectInteractor)socket, grab);

        if (Puesto(e) == g)
        {
            avisoTexto = null;
            PasarSegundo(g);
            // Que se vea en que equipo quedo (sin perder el aviso del otro extremo).
            if (toma == null) Avisar("Enchufado en " + Nombre(e) + (avisoTexto != null ? "   \u00b7   " + avisoTexto : ""));
            return;
        }

        if (toma == null) socket.CanHover((IXRHoverInteractable)g);       // zumbido y destello rojo si es de otro tipo
        Trasladar(t, posAntes, rotAntes);
        Agarrar(g, dist);
        giro = giroAntes;
        if (corrienteEnMano != null) { corrienteEnMano.PlayReject(); Avisar("No encaja en " + Nombre(e)); return; }
        bool consola = EsConsola(e);
        Avisar(cableEnMano != null && cableEnMano.IsConsole != consola
            ? (cableEnMano.IsConsole ? "Un cable de consola no va en " : "Ese puerto es de consola: ") + Nombre(e)
            : "No encaja en " + Nombre(e));
    }

    static void Trasladar(Transform t, Vector3 pos, Quaternion rot)
    {
        var rb = t.GetComponent<Rigidbody>();
        t.SetPositionAndRotation(pos, rot);
        if (rb != null)
        {
            if (!rb.isKinematic) { rb.linearVelocity = Vector3.zero; rb.angularVelocity = Vector3.zero; }
            rb.position = pos;
            rb.rotation = rot;
        }
        Physics.SyncTransforms();
    }

    static bool Conectado(Component conector)
    {
        if (conector == null) return false;
        if (conector.TryGetComponent<CableConnector>(out var c)) return c.IsConnected;
        return conector.TryGetComponent<ConectorCorriente>(out var a) && a.TomaActual != null;
    }

    static XRGrabInteractable Otro(DispensadorCentral.Cable c, XRGrabInteractable g) => c.a == g ? c.b : c.a;

    static DispensadorCentral.Cable CableDelTablero(Component conector)
        => DispensadorCentral.Actual != null && conector != null ? DispensadorCentral.Actual.De(conector) : null;

    // Con el otro extremo enchufado, no se puede enchufar mas lejos de lo que da el cable (igual que con
    // el visor, donde el conector se escapa de la mano).
    bool Llega(XRGrabInteractable plug, Vector3 destino)
    {
        var del = CableDelTablero(plug);
        if (del != null)
        {
            var o = Otro(del, plug);
            return !Conectado(o) || Vector3.Distance(o.transform.position, destino) <= del.largo + 0.3f;
        }
        foreach (var c in cables)
        {
            if (c == null || c.anchorA == null || c.anchorB == null) continue;
            Transform otro = c.anchorA.IsChildOf(plug.transform) ? c.anchorB
                           : c.anchorB.IsChildOf(plug.transform) ? c.anchorA : null;
            if (otro == null) continue;
            var con = otro.GetComponentInParent<CableConnector>();
            return con == null || !con.IsConnected || Vector3.Distance(otro.position, destino) <= c.cableLength + 0.3f;
        }
        return true;
    }

    // =================================================================== tablero y segundo extremo

    static bool EnTablero(Vector3 p)
    {
        var central = DispensadorCentral.Actual;
        if (central == null) return false;
        Vector3 d = p - central.centroTablero;
        return DispensadorLogica.EnTablero(d.x, d.y, d.z);
    }

    // Clic en un rollo: un extremo a la mano y el otro a la cintura.
    void TomarDelTablero(DispensadorCable d)
    {
        if (d == null) return;
        if (enMano != null) { Avisar("Suelta primero lo que llevas (G)"); return; }
        var g = d.Sacar();
        if (g == null)
        {
            if (d.central != null && d.central.Quedan(d.tipo) <= 0) Avisar("No quedan cables de ese tipo");
            return;
        }
        var del = CableDelTablero(g);
        Agarrar(g, 0.55f);
        if (enMano != g || del == null) return;
        // los largos no tiran del extremo ni se escapan de la mano; el largo lo sigue limitando Llega()
        if (del.largo > LargoSinTiron && del.raiz != null)
        {
            var tubo = del.raiz.GetComponentInChildren<CableTubular>();
            if (tubo != null) tubo.tirar = false;
        }
        del.a.throwOnDetach = false;
        del.b.throwOnDetach = false;
        Reservar(Otro(del, g));
        Avisar("El otro extremo va contigo" + (reserva != null ? "   (X: cambiar de extremo)" : ""));
    }

    void Reservar(XRGrabInteractable g)
    {
        if (g == null || g.isSelected) return;
        if (mano2 == null) mano2 = NuevoInteractor("Mano2_PC");
        PoseReserva();
        if (!mano2.Tomar(g, XRBaseInteractable.MovementType.Instantaneous)) return;
        reserva = g;
        collidersReserva = g.GetComponentsInChildren<Collider>();
        Ignorar(collidersReserva, true);
    }

    void SoltarReserva()
    {
        if (ReferenceEquals(reserva, null)) return;
        var g = reserva;
        reserva = null;
        mano2.Soltar();
        collidersReserva = null;
        if (g == null) return;
        var rb = g.GetComponent<Rigidbody>();
        if (rb != null && !rb.isKinematic) { rb.linearVelocity = Vector3.zero; rb.angularVelocity = Vector3.zero; }
    }

    // Cada fotograma: si la mano se queda libre, el extremo que viajaba pasa a ella.
    void RevisarReserva()
    {
        if (ReferenceEquals(reserva, null)) return;
        if (reserva == null || mano2.Tomado == null) { reserva = null; collidersReserva = null; return; }
        if (enMano != null) return;
        var g = reserva;
        SoltarReserva();
        Agarrar(g, 0.55f);
    }

    void PoseReserva()
    {
        if (mano2 == null || mano2.attachTransform == null) return;
        Quaternion rumbo = Quaternion.Euler(0f, origen.transform.eulerAngles.y, 0f);
        mano2.attachTransform.SetPositionAndRotation(
            origen.transform.position + Vector3.up * ojos + rumbo * SitioReserva, rumbo * Quaternion.Euler(90f, 0f, 0f));
    }

    // Tras enchufar un extremo de un cable del tablero, el otro (si esta libre) pasa a la mano.
    void PasarSegundo(XRGrabInteractable enchufado)
    {
        var del = CableDelTablero(enchufado);
        if (del == null) return;
        var otro = Otro(del, enchufado);
        if (otro == null) return;
        if (reserva == otro) SoltarReserva();
        if (!otro.isSelected) Agarrar(otro, 0.55f);
    }

    void CambiarExtremo()
    {
        if (reserva == null || enMano == null) return;
        var a = enMano;
        var b = reserva;
        SoltarReserva();
        Soltar();
        Agarrar(b, 0.55f);
        Reservar(a);
    }

    // G, o clic al aire: suelta el cable entero. Delante del tablero vuelve a su gancho.
    void SoltarTodo()
    {
        var del = CableDelTablero(enMano);
        bool devolver = del != null && EnTablero(enMano.transform.position);
        SoltarReserva();
        Soltar();
        if (devolver) Devolver(del);
    }

    void Devolver(DispensadorCentral.Cable del)
    {
        if (del == null || DispensadorCentral.Actual == null) return;
        DispensadorCentral.Actual.Devolver(del);
        Avisar("Cable devuelto al tablero");
    }

    // Clic en el tablero con uno de sus cables en la mano.
    void DevolverAlTablero()
    {
        var del = CableDelTablero(enMano);
        SoltarReserva();
        Soltar();
        Devolver(del);
    }

    // =================================================================== textos

    static string NombreTipo(TipoDispensado t)
        => t == TipoDispensado.RedCorto ? "Cable de red corto" : t == TipoDispensado.RedLargo ? "Cable de red largo"
         : t == TipoDispensado.Troncal ? "Cable troncal" : t == TipoDispensado.Consola ? "Cable de consola" : "Cable de corriente";

    static string NombreExtremo(ConectorCorriente c)
        => c.EsLadoPdu ? "Corriente (extremo PDU)" : "Corriente (extremo equipo)";

    // Interruptor de un equipo (null si 'c' es otra cosa).
    static EnergiaEquipo Interruptor(Component c)
    {
        var e = c != null ? c.GetComponentInParent<EnergiaEquipo>() : null;
        return e != null && e.boton != null && (Component)e.boton == c ? e : null;
    }

    static string TextoInterruptor(EnergiaEquipo e)
    {
        var m = e.GetComponent<EquipoMontable>();
        string id = m != null ? m.DeviceId : e.name;
        if (!e.TieneCorriente) return id + " \u2014 conecta la corriente";
        if (e.Actual == EnergiaEquipo.Estado.Error) return id + " \u2014 error: clic para reintentar";
        return id + (e.Interruptor ? " \u2014 clic para apagar" : " \u2014 clic para encender");
    }

    // Lo que puede cambiar el texto sin que cambie lo apuntado.
    int EstadoDelTexto()
    {
        if (blanco.que == Que.Simple)
        {
            var e = Interruptor(blanco.interactuable as Component);
            return e == null ? 0 : 1 + (e.TieneCorriente ? 2 : 0) + (e.Interruptor ? 4 : 0) + 8 * (int)e.Actual;
        }
        if (blanco.que == Que.Rollo && blanco.gancho != null && blanco.gancho.central != null)
            return blanco.gancho.central.Quedan(blanco.gancho.tipo);
        if (blanco.puerto != null) return (Ocupado(blanco.puerto) ? 1 : 0) + (Compatible(blanco.puerto) ? 2 : 0);
        return reserva != null ? 1 : 0;
    }
}
