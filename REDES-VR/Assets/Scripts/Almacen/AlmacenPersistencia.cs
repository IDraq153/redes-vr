// =============================================================================
// AlmacenPersistencia.cs  -  REDES-VR (hito 2): que equipo esta en que rack y U, en JSON.
// Archivo: Application.persistentDataPath/almacen_montaje.json. Lee y escribe en segundo plano;
// Solo un archivo leido y no entendido se renombra a .roto. Si no se puede leer, se reintenta cada 2 s
// y mientras tanto no se escribe encima.
// =============================================================================
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

public static class AlmacenPersistencia
{
    const string Archivo = "almacen_montaje.json";
    public static bool Cargando { get; private set; }
    static bool enLote, escribiendo, leyendo, leido, cambios;
    static int sesion;
    static string pendiente;

    public static void Guardar()
    {
        if (Cargando || enLote || !Application.isPlaying) return;
        // sin haber leido el guardado no se escribe: se pisaria con un estado incompleto
        if (!leido) { cambios = true; Cargar(); return; }
        cambios = false;
        var lista = new List<RegistroMontaje>();
        var todos = EquipoMontable.Todos;
        for (int i = 0; i < todos.Count; i++)
        {
            if (!todos[i].Montado) continue;
            var en = todos[i].GetComponent<EnergiaEquipo>();
            lista.Add(new RegistroMontaje(todos[i].DeviceId, todos[i].Rack.RackId, todos[i].U, en != null && en.Interruptor));
        }
        pendiente = RackLogica.Serializar(lista);
        if (!escribiendo) _ = Escribir(Path.Combine(Application.persistentDataPath, Archivo));
    }

    static async Awaitable Escribir(string ruta)
    {
        escribiendo = true;
        try
        {
            while (pendiente != null)                    // si cambio mientras escribia, gana lo ultimo
            {
                string texto = pendiente;
                pendiente = null;
                await Awaitable.BackgroundThreadAsync();
                File.WriteAllText(ruta + ".tmp", texto);
                File.Copy(ruta + ".tmp", ruta, true);
                File.Delete(ruta + ".tmp");
                await Awaitable.MainThreadAsync();
            }
        }
        catch (Exception e) { Debug.LogWarning("[Almacen] no se pudo guardar el montaje: " + e.Message); }
        finally { escribiendo = false; }
    }

    public static void Cargar()
    {
        if (!leyendo) _ = Leer(Path.Combine(Application.persistentDataPath, Archivo));
    }

    static async Awaitable Leer(string ruta)
    {
        leyendo = true;
        int mia = sesion;
        try
        {
            List<RegistroMontaje> lista;
            bool avisado = false;
            while (true)
            {
                await Awaitable.BackgroundThreadAsync();
                var r = RackLogica.LeerArchivo(ruta, out lista, out string error);
                if (r == RackLogica.Lectura.Roto)
                {
                    File.Copy(ruta, ruta + ".roto", true);
                    File.Delete(ruta);
                }
                await Awaitable.MainThreadAsync();
                if (mia != sesion || !Application.isPlaying) return;
                if (r == RackLogica.Lectura.Roto) Debug.LogWarning("[Almacen] montaje guardado ilegible: se aparta como .roto");
                if (r != RackLogica.Lectura.NoSeLeyo) break;
                if (!avisado) Debug.LogWarning("[Almacen] no se pudo leer el montaje, se reintenta sin tocarlo: " + error);
                avisado = true;
                await Awaitable.WaitForSecondsAsync(2f);
                if (mia != sesion || !Application.isPlaying) return;
            }
            if (lista != null) Aplicar(lista);
            leido = true;
            if (cambios) Guardar();                      // lo que se hizo mientras no se podia leer
        }
        catch (Exception e) { Debug.LogWarning("[Almacen] no se pudo cargar el montaje: " + e.Message); }
        finally { if (mia == sesion) leyendo = false; }
    }

    static void Aplicar(List<RegistroMontaje> lista)
    {
        Cargando = true;
        try
        {
            var racks = UnityEngine.Object.FindObjectsByType<RackMontaje>(FindObjectsInactive.Exclude);
            foreach (var reg in lista)
            {
                EquipoMontable equipo = null;
                RackMontaje rack = null;
                for (int i = 0; i < EquipoMontable.Todos.Count; i++)
                    if (EquipoMontable.Todos[i].DeviceId == reg.id) equipo = EquipoMontable.Todos[i];
                foreach (var r in racks) if (r.RackId == reg.rack) rack = r;
                // si ya se monto o esta en la mano (lectura tardia), manda lo que hizo el usuario
                if (equipo == null || rack == null || equipo.EnMano || equipo.Montado) continue;
                if (!equipo.Montar(rack, reg.u)) Debug.LogWarning($"[Almacen] {reg.id} no cabe en {reg.rack} U{reg.u}: se queda en el estante");
                else if (reg.on && equipo.TryGetComponent<EnergiaEquipo>(out var en)) en.PonerInterruptor(true);
            }
        }
        finally { Cargando = false; }
    }

    public static void DevolverTodo()
    {
        enLote = true;
        try
        {
            var todos = EquipoMontable.Todos;
            for (int i = 0; i < todos.Count; i++) todos[i].DevolverAlEstante();
        }
        finally { enLote = false; }
        // el boton es una orden expresa de vaciar: vale aunque aun no se haya podido leer
        sesion++; leyendo = false; leido = true;
        Guardar();
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void Reiniciar() { sesion++; Cargando = false; enLote = escribiendo = leyendo = leido = cambios = false; pendiente = null; }
}
