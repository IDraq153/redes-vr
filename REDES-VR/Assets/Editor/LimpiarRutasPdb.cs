// =============================================================================
// LimpiarRutasPdb.cs - REDES-VR
// Las DLL compiladas guardan la ruta completa de su .pdb (registro CodeView del directorio de
// depuracion del PE). Antes de publicar se deja solo el nombre del archivo, rellenando con ceros:
// el tamano del archivo y el resto de su contenido no cambian. Sin dependencias de Unity.
// =============================================================================
#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

public static class LimpiarRutasPdb
{
    public struct Resultado
    {
        public bool Administrado, NombreFuerte, FirmaAuthenticode;
        public int Cambios;
    }

    // Recorre las DLL y EXE de la app. Limpia las que estan en una carpeta Managed y cualquiera cuya
    // ruta contenga una de 'personales'. Devuelve false si alguna con ruta personal no se pudo limpiar.
    public static bool Carpeta(string app, string[] personales, StringBuilder informe)
    {
        var rutas = personales.Where(r => !string.IsNullOrEmpty(r) && r.Length > 3).Select(Normalizar).ToArray();
        int limpiadas = 0;
        bool bien = true;
        foreach (var f in Directory.GetFiles(app, "*", SearchOption.AllDirectories))
        {
            string ext = Path.GetExtension(f).ToLowerInvariant();
            if (ext != ".dll" && ext != ".exe") continue;
            byte[] original = File.ReadAllBytes(f), datos = (byte[])original.Clone();
            bool enManaged = Normalizar(f).Contains("/managed/");
            bool personal = false;
            Resultado r;
            try
            {
                r = Limpiar(datos, pdb =>
                {
                    bool es = rutas.Any(x => Normalizar(pdb).Contains(x));
                    personal |= es;
                    return es || enManaged;
                });
            }
            catch (Exception) { continue; }       // no es un PE que se pueda leer; lo revisa la busqueda de rutas
            if (r.Cambios == 0) continue;

            string nombre = Path.GetFileName(f);
            if (r.NombreFuerte || r.FirmaAuthenticode)
            {
                // cambiar un solo byte romperia la firma
                if (!personal) continue;
                informe.AppendLine("REVISAR: " + nombre + " esta firmada y guarda una ruta de tu PC: no se modifica.");
                bien = false;
                continue;
            }
            File.WriteAllBytes(f, datos);
            if (r.Administrado)
            {
                try { AssemblyName.GetAssemblyName(f); }
                catch (Exception e)
                {
                    File.WriteAllBytes(f, original);
                    informe.AppendLine("FALLO: " + nombre + " no carga despues de limpiarla (se deja como estaba): " + e.Message);
                    bien = false;
                    continue;
                }
            }
            limpiadas++;
        }
        informe.AppendLine("Rutas de .pdb recortadas en " + limpiadas + " archivo(s).");
        return bien;
    }

    static string Normalizar(string ruta) { return ruta.Replace('\\', '/').ToLowerInvariant(); }

    // Modifica 'datos' en memoria. 'debe' decide, segun la ruta guardada, si se recorta.
    public static Resultado Limpiar(byte[] datos, Func<string, bool> debe)
    {
        var res = new Resultado();
        if (datos.Length < 0x40 || datos[0] != 'M' || datos[1] != 'Z') return res;
        int pe = I32(datos, 0x3C);
        if (I32(datos, pe) != 0x00004550) return res;                 // "PE\0\0"
        int secciones = U16(datos, pe + 6), tamOpcional = U16(datos, pe + 20), opcional = pe + 24;
        int magia = U16(datos, opcional);
        if (magia != 0x10B && magia != 0x20B) return res;
        int directorios = opcional + (magia == 0x10B ? 96 : 112);
        int cuantos = I32(datos, directorios - 4);
        int tabla = opcional + tamOpcional;

        Func<int, int> posicion = rva =>
        {
            for (int i = 0; i < secciones; i++)
            {
                int s = tabla + 40 * i;
                int inicio = I32(datos, s + 12), largo = Math.Max(I32(datos, s + 8), I32(datos, s + 16));
                if (rva >= inicio && rva < inicio + largo) return I32(datos, s + 20) + (rva - inicio);
            }
            return -1;
        };

        if (cuantos > 4) res.FirmaAuthenticode = I32(datos, directorios + 8 * 4 + 4) != 0;
        if (cuantos > 14 && I32(datos, directorios + 8 * 14) != 0)
        {
            int cor = posicion(I32(datos, directorios + 8 * 14));
            if (cor >= 0)
            {
                res.Administrado = true;
                res.NombreFuerte = (I32(datos, cor + 16) & 0x8) != 0;    // COMIMAGE_FLAGS_STRONGNAMESIGNED
            }
        }
        if (cuantos <= 6) return res;
        int rvaDep = I32(datos, directorios + 8 * 6), tamDep = I32(datos, directorios + 8 * 6 + 4);
        if (rvaDep == 0) return res;
        int dep = posicion(rvaDep);
        if (dep < 0) return res;

        for (int e = dep; e + 28 <= dep + tamDep; e += 28)
        {
            if (I32(datos, e + 12) != 2) continue;                      // 2 = CodeView
            int tam = I32(datos, e + 16), ini = I32(datos, e + 24);
            if (tam <= 24 || ini <= 0 || ini + tam > datos.Length || I32(datos, ini) != 0x53445352) continue;   // "RSDS"
            int desde = ini + 24, tope = ini + tam, fin = desde;        // tras la firma, el GUID y la edad
            while (fin < tope && datos[fin] != 0) fin++;
            string ruta = Encoding.UTF8.GetString(datos, desde, fin - desde);
            int corte = ruta.LastIndexOfAny(new[] { '\\', '/' });
            if (corte < 0 || !debe(ruta)) continue;                     // ya es solo el nombre
            byte[] nombre = Encoding.UTF8.GetBytes(ruta.Substring(corte + 1));
            Array.Clear(datos, desde, fin - desde);
            Array.Copy(nombre, 0, datos, desde, nombre.Length);
            res.Cambios++;
        }
        return res;
    }

    static int U16(byte[] d, int i) { return BitConverter.ToUInt16(d, i); }
    static int I32(byte[] d, int i) { return BitConverter.ToInt32(d, i); }
}
#endif
