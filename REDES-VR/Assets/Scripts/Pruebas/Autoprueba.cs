// =============================================================================
// Autoprueba.cs  -  REDES-VR
// Recorre la escena en Play sin gafas y escribe Logs/autoprueba.txt con OK / FALLO / OMITIDO.
// La lanza REDES-VR > Pruebas > Autoprueba (en Play); crea un objeto temporal que se destruye.
// Todo async con tiempo limite por paso; los conectores vuelven a su sitio y los enlaces de
// prueba se sueltan. No configura los equipos (solo "show version" / "uname -a").
// =============================================================================
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

public class Autoprueba : MonoBehaviour
{
    static Autoprueba actual;
    readonly StringBuilder log = new StringBuilder();
    int oks, fallos, omitidos;
    LabBridge bridge;
    PortSocket[] puertos;
    bool hayBridge;

    class Omitir : Exception { public Omitir(string m) : base(m) { } }
    class Fallo : Exception { public Fallo(string m) : base(m) { } }

    public static void Lanzar()
    {
        if (actual != null) { Debug.LogWarning("[Autoprueba] ya esta en marcha."); return; }
        actual = new GameObject("Autoprueba_Temporal").AddComponent<Autoprueba>();
        _ = actual.Ejecutar();
    }

    string Ruta => Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Logs", "autoprueba.txt"));

    async Awaitable Ejecutar()
    {
        bool fondo = Application.runInBackground;
        Application.runInBackground = true;
        try
        {
            log.AppendLine("Autoprueba REDES-VR  " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            await Espera(2f);
            bridge = FindAnyObjectByType<LabBridge>();
            puertos = FindObjectsByType<PortSocket>(FindObjectsInactive.Exclude);

            await Paso("Puertos unicos y mapeados en LabBridge", Puertos);
            await Paso("Cables tubulares", Cables);
            await Paso("Bridge /health", Salud);
            await Paso("Bridge /status (nodos en marcha)", Estado);
            await Paso("Cable PC01 -> toma, PP01 -> SW2 (LED)", CablePc);
            await Paso("Cable SW2/P21 <-> MLS1/P21 (LED)", CableMls);
            foreach (var n in new[] { "sw2", "mls1", "ra1", "r1", "r2", "srv1" })
                await Paso("Consola " + n, () => Consola(n));
            await Paso("Almacen (montar, encender, cablear, consola, devolver)", Almacen);
            await Paso("Pizarra (trazo y limpiar)", Pizarra);
            await Paso("Pantalla NOC conectada", Noc);
            await Paso("Puertas correderas", Puertas);
            await Paso("Ambiente sonoro", Ambiente);
            await Paso("Rendimiento (5 s, sin visor)", Rendimiento);

            log.AppendLine().AppendLine($"TOTAL: {oks} OK, {fallos} FALLO, {omitidos} OMITIDO");
            Escribir();
            Debug.Log("[Autoprueba] " + Ruta + "\n" + log);
        }
        catch (OperationCanceledException) { }
        finally
        {
            Application.runInBackground = fondo;
            actual = null;
            if (this != null) Destroy(gameObject);
        }
    }

    async Awaitable Paso(string nombre, Func<Awaitable<string>> accion)
    {
        string linea;
        try { linea = "[OK]      " + nombre + ": " + await accion(); oks++; }
        catch (OperationCanceledException) when (destroyCancellationToken.IsCancellationRequested) { throw; }
        catch (Omitir e) { linea = "[OMITIDO] " + nombre + ": " + e.Message; omitidos++; }
        catch (TimeoutException e) { linea = "[FALLO]   " + nombre + ": tiempo agotado (" + e.Message + ")"; fallos++; }
        catch (Exception e) { linea = "[FALLO]   " + nombre + ": " + e.Message; fallos++; }
        log.AppendLine(linea);
        Escribir();           // si algo se cuelga, queda lo hecho
    }

    void Escribir()
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(Ruta)); File.WriteAllText(Ruta, log.ToString()); }
        catch (IOException) { }
    }

    // ------------------------------------------------------------------ esperas
    async Awaitable Espera(float s) => await Awaitable.WaitForSecondsAsync(s, destroyCancellationToken);

    async Awaitable Hasta(Func<bool> cond, float segundos, string que)
    {
        float fin = Time.realtimeSinceStartup + segundos;
        while (!cond())
        {
            if (Time.realtimeSinceStartup > fin) throw new TimeoutException(que);
            await Awaitable.NextFrameAsync(destroyCancellationToken);
        }
    }

    // ------------------------------------------------------------------ puertos
    async Awaitable<string> Puertos()
    {
        await Awaitable.NextFrameAsync(destroyCancellationToken);
        if (bridge == null) throw new Fallo("no hay LabBridge en la escena");
        var malos = puertos.GroupBy(p => p.deviceId + "/" + p.portName).Where(g => g.Count() > 1)
                           .Select(g => "duplicado " + g.Key).ToList();
        var usados = new Dictionary<string, string>();
        int mapeados = 0, pasivos = 0, consolas = 0;
        foreach (var p in puertos)
        {
            string id = p.deviceId + "/" + p.portName;
            if (p.portName == "CON")
            {
                consolas++;
                if (!p.deviceId.StartsWith("TERM") && !bridge.devices.Any(d => d.deviceId == p.deviceId))
                    malos.Add("consola sin mapeo " + id);
            }
            else if (p.deviceId == "PP" || p.deviceId == "PPD" || p.deviceId == "TOMA") pasivos++;
            else if (!bridge.TryGetEndpoint(p, out var ep)) malos.Add("sin mapeo " + id);
            else if (usados.TryGetValue(ep.ToString(), out var otro)) malos.Add($"{id} y {otro} -> {ep}");
            else { usados[ep.ToString()] = id; mapeados++; }
        }
        foreach (var d in new[] { "SW1", "SW2", "MLS1", "R1", "R2", "RA1", "SRV1" })
            if (!puertos.Any(p => p.deviceId == d)) malos.Add("no hay puertos de " + d);
        if (malos.Count > 0) throw new Fallo(string.Join("; ", malos.Take(12)));
        return $"{puertos.Length} puertos: {mapeados} activos, {pasivos} pasivos, {consolas} consolas";
    }

    async Awaitable<string> Cables()
    {
        var cs = FindObjectsByType<CableLineRenderer>(FindObjectsInactive.Exclude);
        if (cs.Length == 0) throw new Fallo("no hay cables");
        bool Bien(CableLineRenderer c) => c.TryGetComponent<CableTubular>(out var t) && t.enabled && !c.enabled && t.Triangulos > 0;
        float fin = Time.realtimeSinceStartup + 8f;
        while (!cs.All(Bien) && Time.realtimeSinceStartup < fin) await Awaitable.NextFrameAsync(destroyCancellationToken);
        var malos = cs.Where(c => !Bien(c)).Select(c => c.name).ToList();
        if (malos.Count > 0) throw new Fallo("sin tubo: " + string.Join(", ", malos.Take(8)));
        return cs.Length + " cables con tubo generado";
    }

    // ------------------------------------------------------------------ bridge
    async Awaitable<string> Get(string ruta)
    {
        if (bridge == null) throw new Fallo("no hay LabBridge");
        using var http = new HttpClient { BaseAddress = new Uri(bridge.baseUrl.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(8) };
        var t = http.GetStringAsync(ruta);
        await Hasta(() => t.IsCompleted, 10f, "GET /" + ruta);
        return await t;
    }

    async Awaitable<string> Salud()
    {
        string s = await Get("health");
        if (!s.Replace(" ", "").Contains("\"ok\":true")) throw new Fallo(s);
        hayBridge = true;
        return s.Trim();
    }

    async Awaitable<string> Estado()
    {
        if (!hayBridge) throw new Omitir("sin bridge_api.py");
        var s = JsonUtility.FromJson<MonSnapshot>(await Get("status"));
        if (s == null || !s.ok || s.nodes == null) throw new Fallo("respuesta no valida: " + s?.error);
        var faltan = bridge.devices.Select(d => d.node).Distinct().Where(n => !LabBridge.EsReserva(n))
                           .Where(n => !s.nodes.Any(x => x.node == n && x.running)).ToList();
        if (faltan.Count > 0) throw new Fallo("nodos ausentes o parados: " + string.Join(", ", faltan));
        return s.nodes.Length + " nodos en marcha";
    }

    // ------------------------------------------------------------------ cables
    struct Usado { public CableConnector plug; public PortSocket puerto; public Vector3 pos; public Quaternion rot; }

    PortSocket Puerto(string dev, string port)
    {
        var p = puertos.FirstOrDefault(x => x.deviceId == dev && x.portName == port);
        if (p == null) throw new Fallo($"no existe {dev}/{port}");
        if (p.ConnectedPlug != null) throw new Omitir($"{dev}/{port} ya esta ocupado; liberalo para probar");
        return p;
    }

    List<CableConnector[]> CablesLibres()
    {
        return FindObjectsByType<CableConnector>(FindObjectsInactive.Exclude)
            .Where(c => !c.IsConsole).GroupBy(c => c.cableId)
            .Where(g => g.Count() == 2 && g.All(c => !c.IsConnected && !c.GetComponent<XRGrabInteractable>().isSelected))
            .OrderBy(g => g.Key).Select(g => g.ToArray()).ToList();
    }

    async Awaitable Conectar(CableConnector plug, PortSocket puerto, List<Usado> usados)
    {
        usados.Add(new Usado { plug = plug, puerto = puerto, pos = plug.transform.position, rot = plug.transform.rotation });
        var socket = puerto.GetComponent<XRSocketInteractor>();
        var grab = plug.GetComponent<XRGrabInteractable>();
        Transform destino = socket.attachTransform != null ? socket.attachTransform : puerto.transform;
        Transform punta = grab.attachTransform != null ? grab.attachTransform : plug.transform;
        Quaternion relRot = Quaternion.Inverse(plug.transform.rotation) * punta.rotation;
        Vector3 relPos = Quaternion.Inverse(plug.transform.rotation) * (punta.position - plug.transform.position);
        Quaternion rot = destino.rotation * Quaternion.Inverse(relRot);
        Mover(plug, destino.position - rot * relPos, rot);
        // Sin esperar un frame: suelto en el aire caeria y podria encajar en el puerto de abajo (P21 -> P22)
        if (puerto.ConnectedPlug != plug)
            socket.interactionManager.SelectEnter((IXRSelectInteractor)socket, (IXRSelectInteractable)grab);
        try { await Hasta(() => puerto.ConnectedPlug == plug, 3f, "no encajo"); }
        catch (TimeoutException)
        {
            var otro = plug.ConnectedPort;
            throw new Fallo($"{plug.cableId} no encajo en {puerto.deviceId}/{puerto.portName}" +
                            (otro != null ? $"; entro en {otro.deviceId}/{otro.portName}" : "; quedo suelto"));
        }
    }

    static void Mover(CableConnector plug, Vector3 pos, Quaternion rot)
    {
        ColisionConectores.PermitirEnchufe(plug.transform);   // la prueba lo coloca a proposito
        var rb = plug.GetComponent<Rigidbody>();
        if (rb != null && !rb.isKinematic) { rb.linearVelocity = Vector3.zero; rb.angularVelocity = Vector3.zero; }
        plug.transform.SetPositionAndRotation(pos, rot);
        if (rb != null) { rb.position = pos; rb.rotation = rot; }
        Physics.SyncTransforms();
    }

    async Awaitable Soltar(List<Usado> usados)
    {
        foreach (var u in usados)
        {
            var socket = u.puerto.GetComponent<XRSocketInteractor>();
            var grab = u.plug.GetComponent<XRGrabInteractable>();
            socket.socketActive = false;
            if (socket.IsSelecting((IXRSelectInteractable)grab))
                socket.interactionManager.SelectExit((IXRSelectInteractor)socket, (IXRSelectInteractable)grab);
            await Awaitable.NextFrameAsync(destroyCancellationToken);
            Mover(u.plug, u.pos, u.rot);
        }
        await Espera(1.5f);
        foreach (var u in usados) u.puerto.GetComponent<XRSocketInteractor>().socketActive = true;
    }

    async Awaitable<string> CablePc()
    {
        if (!hayBridge) throw new Omitir("sin bridge_api.py");
        var pc = Puerto("PC1", "P01"); var toma = Puerto("TOMA", "PC01");
        var pp = Puerto("PP", "PP01"); var sw = Puerto("SW2", "P01");
        var libres = CablesLibres();
        if (libres.Count < 2) throw new Omitir("no hay 2 cables de red libres");
        var usados = new List<Usado>();
        try
        {
            await Conectar(libres[0][0], pc, usados);
            await Conectar(libres[0][1], toma, usados);
            await Conectar(libres[1][0], pp, usados);
            await Conectar(libres[1][1], sw, usados);
            await Led(pc, sw);
        }
        finally { await Soltar(usados); }
        await Hasta(() => !sw.LinkLed && !pc.LinkLed, 5f, "el LED no se apago al soltar");
        return $"enlace arriba con {libres[0][0].cableId} y {libres[1][0].cableId}; soltados y devueltos";
    }

    async Awaitable<string> CableMls()
    {
        if (!hayBridge) throw new Omitir("sin bridge_api.py");
        var a = Puerto("SW2", "P21"); var b = Puerto("MLS1", "P21");
        var libres = CablesLibres();
        if (libres.Count < 1) throw new Omitir("no hay cables de red libres");
        var usados = new List<Usado>();
        try
        {
            await Conectar(libres[0][0], a, usados);
            await Conectar(libres[0][1], b, usados);
            await Led(a, b);
        }
        finally { await Soltar(usados); }
        await Hasta(() => !a.LinkLed && !b.LinkLed, 5f, "el LED no se apago al soltar");
        return $"enlace arriba con {libres[0][0].cableId}; soltado y devuelto";
    }

    async Awaitable Led(PortSocket a, PortSocket b)
    {
        await Hasta(() => a.LinkLed && b.LinkLed, 40f, "sin enlace real (mira la consola de Unity y bridge_api.py)");
        if (b.led != null) await Hasta(() => b.led.sharedMaterial != b.ledOff, 40f, "enlace creado pero LED apagado");
    }

    // ------------------------------------------------------------------ consolas
    static readonly Regex Ansi = new Regex(@"\x1B\[[0-9;?]*[A-Za-z]");

    async Awaitable<string> Consola(string nodo)
    {
        var c = gameObject.AddComponent<ConsoleClient>();
        var rx = new StringBuilder();
        string cierre = null;
        c.OnText += t => rx.Append(t);
        c.OnClosed += m => cierre = m;
        try
        {
            var con = c.ConnectAsync(nodo, 100, 30);
            await Hasta(() => con.IsCompleted, 6f, "conectar con console_server.py");
            if (!await con) throw new Fallo(cierre ?? "no conecta");
            await Espera(2f);
            c.Send("\r");
            await Espera(1.5f);
            if (Ansi.Replace(rx.ToString(), "").TrimEnd().EndsWith(")#")) { c.Send("end\r"); await Espera(1f); }
            bool linux = nodo.StartsWith("srv");
            string esperado = linux ? "Linux" : "Cisco";
            int desde = rx.Length;
            c.Send(linux ? "uname -a\r" : "show version\r");
            float fin = Time.realtimeSinceStartup + 10f;
            while (Time.realtimeSinceStartup < fin && cierre == null && !rx.ToString(desde, rx.Length - desde).Contains(esperado))
                await Awaitable.NextFrameAsync(destroyCancellationToken);
            string resp = Ansi.Replace(rx.ToString(desde, rx.Length - desde), "");
            if (resp.Contains("--More--")) c.Send("q");
            if (!resp.Contains(esperado))
            {
                string cola = Ansi.Replace(rx.ToString(), "").Replace("\r", "").Trim().Replace("\n", " | ");
                if (cola.Length > 160) cola = cola.Substring(cola.Length - 160);
                throw new Fallo($"no aparece '{esperado}'. Recibido: {cola}{(cierre != null ? " (" + cierre + ")" : "")}");
            }
            return $"responde ({resp.Length} caracteres)";
        }
        finally { c.Disconnect(); Destroy(c); }
    }

    // ------------------------------------------------------------------ almacen (hito 3)
    async Awaitable<string> Almacen()
    {
        var e = EquipoMontable.Todos.FirstOrDefault(x => x.DeviceId == "SW3");
        var en = e != null ? e.GetComponent<EnergiaEquipo>() : null;
        var rack = FindObjectsByType<RackMontaje>(FindObjectsInactive.Exclude).OrderByDescending(r => r.RackId == "PRACTICA").FirstOrDefault();
        if (en == null || rack == null) throw new Omitir("sin almacen con energia (Almacen > 4. Actualizar equipos y racks)");
        if (e.Montado || e.EnMano) throw new Omitir("SW3 no esta en su estante; devuelvelo para probar");
        var tablero = DispensadorCentral.Actual;
        if (tablero == null) throw new Omitir("sin tablero de cables");
        if (!hayBridge) throw new Omitir("sin bridge_api.py");
        try { await Get("devices/sw3/power"); }
        catch (HttpRequestException) { throw new Omitir("el laboratorio no tiene equipos de reserva (instala el nuevo)"); }

        var usados = new List<Usado>();
        var sacados = new List<DispensadorCentral.Cable>();   // cables reales del tablero
        var antes = puertos;
        try
        {
            int u = RackLogica.UMin;
            while (u <= RackLogica.UMax && !e.Montar(rack, u)) u++;
            if (!e.Montado) throw new Fallo("no hay U libre en " + rack.RackId);
            await Espera(0.5f);
            puertos = FindObjectsByType<PortSocket>(FindObjectsInactive.Exclude);

            var pdu = TomaCorriente.Todas.FirstOrDefault(t => t.EsPdu && !t.Ocupada)
                      ?? throw new Omitir("la PDU no tiene tomas libres");
            var poder = Sacar(tablero, TipoDispensado.Corriente, sacados);
            var extremos = new[] { poder.a.GetComponent<ConectorCorriente>(), poder.b.GetComponent<ConectorCorriente>() };
            var alEquipo = extremos.First(c => !c.EsLadoPdu);
            await Enchufar(alEquipo.OtroExtremo, pdu);
            await Enchufar(alEquipo, en.toma);

            en.PonerInterruptor(true);
            await Hasta(() => en.Actual == EnergiaEquipo.Estado.Encendido || en.Actual == EnergiaEquipo.Estado.Error, 60f, "SW3 no enciende");
            if (en.Actual != EnergiaEquipo.Estado.Encendido) throw new Fallo("el laboratorio no encendio sw3");

            var a = Puerto("SW3", "P23");
            var b = puertos.FirstOrDefault(p => p.deviceId == "SW2" && p.portName.StartsWith("P") && p.ConnectedPlug == null)
                    ?? throw new Omitir("SW2 sin puertos libres");
            var red = Sacar(tablero, TipoDispensado.RedLargo, sacados);
            await Conectar(red.a.GetComponent<CableConnector>(), a, usados);
            await Conectar(red.b.GetComponent<CableConnector>(), b, usados);
            await Led(a, b);
            string consola = await Consola("sw3");
            if (e.PuedeSacarse(out string motivo) || motivo.Length == 0) throw new Fallo("encendido y cableado se dejaria sacar");

            en.PonerInterruptor(false);
            await Hasta(() => !a.LinkLed, 30f, "apagado y el enlace sigue arriba");
            return $"U{u} de {rack.RackId}, cables del tablero, enlace SW3/P23-SW2/{b.portName}, consola {consola}, apagado";
        }
        finally
        {
            foreach (var c in sacados) tablero.Devolver(c);      // los saca de puertos y tomas
            e.DevolverAlEstante();
            puertos = antes;
        }
    }

    static DispensadorCentral.Cable Sacar(DispensadorCentral tablero, TipoDispensado tipo, List<DispensadorCentral.Cable> sacados)
    {
        var gancho = tablero.ganchos.FirstOrDefault(g => g != null && g.tipo == tipo);
        var extremo = gancho != null ? tablero.Crear(tipo, gancho.transform.position) : null;
        if (extremo == null) throw new Omitir("el tablero no tiene cables " + tipo);
        var cable = tablero.De(extremo);
        sacados.Add(cable);
        return cable;
    }

    async Awaitable Enchufar(ConectorCorriente c, TomaCorriente toma)
    {
        var grab = c.GetComponent<XRGrabInteractable>();
        var socket = toma.Socket;
        var destino = socket.attachTransform != null ? socket.attachTransform : toma.transform;
        c.transform.SetPositionAndRotation(destino.position, destino.rotation);
        Physics.SyncTransforms();
        socket.interactionManager.SelectEnter((IXRSelectInteractor)socket, (IXRSelectInteractable)grab);
        await Hasta(() => toma.Conector == c, 3f, "el conector de corriente no encajo en " + toma.Nombre);
    }

    // ------------------------------------------------------------------ pizarra / NOC / puertas / sonido
    async Awaitable<int> Tinta(PizarraAula p, PizarraSuperficie s)
    {
        var req = AsyncGPUReadback.Request(p.RT, 0, TextureFormat.RGBA32);
        await Hasta(() => req.done, 5f, "lectura de la textura");
        if (req.hasError) throw new Fallo("no se pudo leer la textura de la pizarra");
        var d = req.GetData<Color32>();
        int x0 = Mathf.RoundToInt(s.uvRect.xMin * p.ancho), x1 = Mathf.RoundToInt(s.uvRect.xMax * p.ancho), n = 0;
        for (int y = 0; y < p.alto; y++)
            for (int x = x0; x < x1; x++)
                if (d[y * p.ancho + x].a > 16) n++;
        return n;
    }

    async Awaitable<string> Pizarra()
    {
        var p = PizarraAula.Instancia;
        var s = p != null ? p.GetComponentInChildren<PizarraSuperficie>() : null;
        if (s == null) throw new Fallo("no hay pizarra usable en la escena");
        if (await Tinta(p, s) > 0) throw new Omitir("la pizarra tiene dibujo; no se borra");
        p.Trazar(s, new Vector2(0.3f, 0.5f), new Vector2(0.7f, 0.5f), Color.black, 6f, false);
        await Awaitable.NextFrameAsync(destroyCancellationToken);
        int trazo = await Tinta(p, s);
        p.Limpiar(s);
        await Awaitable.NextFrameAsync(destroyCancellationToken);
        int resto = await Tinta(p, s);
        if (trazo == 0) throw new Fallo("el trazo no pinta");
        if (resto > 0) throw new Fallo("limpiar deja " + resto + " px");
        return $"trazo de {trazo} px y borrado completo";
    }

    async Awaitable<string> Noc()
    {
        var m = FindAnyObjectByType<MonitorClient>();
        if (m == null) throw new Fallo("no hay MonitorClient (Montar monitoreo)");
        if (FindAnyObjectByType<MonitorPanel>() == null) throw new Fallo("no hay MonitorPanel");
        if (!hayBridge) throw new Omitir("sin bridge_api.py");
        await Hasta(() => m.Conectado, 12f, "MonitorClient sin /status");
        return "conectada";
    }

    async Awaitable<string> Puertas()
    {
        var ps = FindObjectsByType<PuertaCorredera>(FindObjectsInactive.Exclude);
        if (ps.Length == 0) throw new Fallo("no hay puertas correderas (Montar TODO)");
        foreach (var p in ps)
        {
            bool antes = p.Abierta;
            p.Alternar();
            await Hasta(() => !p.Moviendose, 5f, "la hoja no termina de moverse");
            bool bien = Vector3.Distance(p.transform.localPosition, antes ? p.cerrada : p.abierta) < 0.01f;
            p.Alternar();
            await Hasta(() => !p.Moviendose, 5f, "la hoja no vuelve");
            if (!bien) throw new Fallo("la hoja no llego a su posicion");
        }
        return ps.Length + " puertas abren, cierran y vuelven a su estado";
    }

    async Awaitable<string> Ambiente()
    {
        await Awaitable.NextFrameAsync(destroyCancellationToken);
        var a = FindObjectsByType<AmbienteSala>(FindObjectsInactive.Exclude);
        int suenan = a.Count(x => x.GetComponent<AudioSource>().isPlaying);
        if (a.Length == 0 || suenan < a.Length) throw new Fallo($"{suenan}/{a.Length} fuentes sonando");
        return suenan + " fuentes sonando";
    }

    async Awaitable<string> Rendimiento()
    {
        using var draws = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count");
        await Espera(1f);
        float t = 0f; int frames = 0; long suma = 0;
        while (t < 5f)
        {
            await Awaitable.NextFrameAsync(destroyCancellationToken);
            t += Time.unscaledDeltaTime; frames++;
            if (draws.Valid) suma += draws.LastValue;
        }
        float fps = frames / t;
        string s = $"{fps:0} FPS medios en la ventana Game, draw calls {(draws.Valid ? (suma / frames).ToString() : "no disponible")} " +
                   "(no equivale al visor)";
        if (fps < 72f) throw new Fallo(s);
        return s;
    }
}
