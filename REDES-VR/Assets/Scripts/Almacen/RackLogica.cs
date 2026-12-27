// =============================================================================
// RackLogica.cs  -  REDES-VR: cuentas puras de las U (sin UnityEngine, se prueban fuera del editor).
// Coordenadas del rack: x = ancho (centro 0), y = altura desde el piso, z = hacia fuera de la cara frontal.
// =============================================================================
using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

[Serializable]
public struct BloqueU
{
    public int u, h;          // primera U y alto en U
    public string nombre;     // lo que la ocupa
    public BloqueU(int u, int h, string nombre) { this.u = u; this.h = h; this.nombre = nombre; }
}

public struct RegistroMontaje
{
    public string id, rack;
    public int u;
    public bool on;           // interruptor puesto
    public RegistroMontaje(string id, string rack, int u, bool on = false) { this.id = id; this.rack = rack; this.u = u; this.on = on; }
}

public static class RackLogica
{
    public const float U = 0.04445f, BaseY = 0.1f;
    public const float MedioAncho = 0.2415f;
    public const int UMin = 2, UMax = 39;      // solo se monta en U2..U39, en los tres racks

    public const string MotivoOcupada = "U ocupada";
    public const string MotivoEspacio = "Falta espacio";
    public const string MotivoPractica = "El servidor va en el rack de práctica";
    public const string MotivoFuera = "Fuera del rack";

    public static float CentroY(int u, int h) => BaseY + (u + h * 0.5f) * U;

    /// <summary>U que ocupa una pieza de alto yMin..yMax (tolera 0,3 U de holgura o de solape).</summary>
    public static bool Rango(float yMin, float yMax, out int u, out int h)
    {
        u = (int)Math.Floor((yMin - BaseY) / U + 0.3f);
        int fin = (int)Math.Ceiling((yMax - BaseY) / U - 0.3f);
        h = fin - u;
        return h > 0;
    }

    public static bool Solapan(int u, int h, int u2, int h2) => u < u2 + h2 && u2 < u + h;

    /// <summary>null si vale; si no, el motivo corto.</summary>
    public static string Motivo(bool soloPractica, bool rackPractica, int u, int h, int total,
                                IReadOnlyList<BloqueU> fijos, IReadOnlyList<BloqueU> montados)
    {
        if (soloPractica && !rackPractica) return MotivoPractica;
        if (u < UMin || u > UMax) return MotivoFuera;
        if (u + h > Math.Min(total, UMax + 1)) return MotivoEspacio;
        if (Ocupa(fijos, u, 1) || Ocupa(montados, u, 1)) return MotivoOcupada;
        if (Ocupa(fijos, u, h) || Ocupa(montados, u, h)) return MotivoEspacio;
        return null;
    }

    static bool Ocupa(IReadOnlyList<BloqueU> lista, int u, int h)
    {
        if (lista == null) return false;
        for (int i = 0; i < lista.Count; i++)
            if (Solapan(u, h, lista[i].u, lista[i].h)) return true;
        return false;
    }

    /// <summary>U del iman para un equipo de h U cuyo centro frontal esta en (x,y,z) del rack; -1 si no esta en el rack.</summary>
    public static int UCercana(float x, float y, float z, int h, int total)
    {
        if (h < 1 || h > total) return -1;
        if (Math.Abs(x) > 0.30f || z > 0.45f || z < -0.45f) return -1;
        if (y < BaseY - U || y > BaseY + (total + 1) * U) return -1;
        int u = (int)Math.Round((y - BaseY) / U - h * 0.5f, MidpointRounding.AwayFromZero);
        return u < 0 ? 0 : u > total - h ? total - h : u;
    }

    /// <summary>El equipo (pivote en la cara frontal, fondo hacia -z) se mete en el hueco del rack.</summary>
    public static bool DentroDelHueco(float x, float y, float z, float fondo)
        => Math.Abs(x) < 0.45f && y > 0f && y < 2.05f && z < fondo + 0.02f && z > -0.95f;

    // ------------------------------------------------------------------ JSON
    public static string Serializar(IReadOnlyList<RegistroMontaje> lista)
    {
        var s = new StringBuilder("{\"version\":1,\"equipos\":[");
        for (int i = 0; i < lista.Count; i++)
        {
            if (i > 0) s.Append(',');
            s.Append("{\"id\":\"").Append(lista[i].id).Append("\",\"rack\":\"").Append(lista[i].rack).Append("\",\"u\":").Append(lista[i].u).Append(lista[i].on ? ",\"on\":true}" : "}");
        }
        return s.Append("]}").ToString();
    }

    static readonly Regex Entrada = new Regex("\\{\\s*\"id\"\\s*:\\s*\"(\\w+)\"\\s*,\\s*\"rack\"\\s*:\\s*\"(\\w+)\"\\s*,\\s*\"u\"\\s*:\\s*(\\d{1,3})(?:\\s*,\\s*\"on\"\\s*:\\s*(true|false))?\\s*\\}");

    /// <summary>null si el texto no es el formato esperado (roto o cortado). Ids repetidos: vale el primero.</summary>
    public static List<RegistroMontaje> Leer(string json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        var t = json.Trim();
        if (!t.StartsWith("{", StringComparison.Ordinal) || !t.EndsWith("]}", StringComparison.Ordinal) || t.IndexOf("\"equipos\"", StringComparison.Ordinal) < 0) return null;
        var r = new List<RegistroMontaje>();
        var vistos = new HashSet<string>();
        foreach (Match m in Entrada.Matches(t))
            if (vistos.Add(m.Groups[1].Value)) r.Add(new RegistroMontaje(m.Groups[1].Value, m.Groups[2].Value, int.Parse(m.Groups[3].Value), m.Groups[4].Value == "true"));
        return r;
    }

    // ------------------------------------------------------------------ archivo
    /// <summary>NoSeLeyo (bloqueado, sin permiso...) no dice nada del contenido: no se aparta ni se pisa.</summary>
    public enum Lectura { NoHay, Bien, Roto, NoSeLeyo }

    public static Lectura LeerArchivo(string ruta, out List<RegistroMontaje> lista, out string error)
    {
        lista = null; error = null;
        string texto;
        try { texto = System.IO.File.ReadAllText(ruta); }
        catch (System.IO.FileNotFoundException) { return Lectura.NoHay; }
        catch (System.IO.DirectoryNotFoundException) { return Lectura.NoHay; }
        catch (Exception e) { error = e.Message; return Lectura.NoSeLeyo; }
        lista = Leer(texto);
        return lista != null ? Lectura.Bien : Lectura.Roto;
    }

    // ------------------------------------------------------------------ salas (x0,x1,z0,z1): fuera de ellas no se alcanza
    static readonly float[] Salas =
    {
        -4.0f, 4.0f, -5.0f, 5.0f,         // data center
        -1.1f, 1.1f, -11.3f, -5.0f,       // pasillo
        -6.65f, 1.65f, -20.5f, -11.2f,    // aula
        -4.9f, -1.0f, -11.1f, -5.3f,      // almacen
    };

    public static bool Inalcanzable(float x, float y, float z)
    {
        if (y < -0.15f || y > 2.1f) return true;
        for (int i = 0; i < Salas.Length; i += 4)
            if (x >= Salas[i] && x <= Salas[i + 1] && z >= Salas[i + 2] && z <= Salas[i + 3]) return false;
        return true;
    }
}
