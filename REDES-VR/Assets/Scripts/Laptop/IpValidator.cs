// =============================================================================
// IpValidator.cs  -  REDES-VR (Fase 6, hito 6.5)
// Validacion LOCAL de la ventana IP Configuration (antes de llamar a bridge_api), con los mismos
// textos que pc_cmd.validate_static (estilo Packet Tracer). El servidor vuelve a validar; esto solo
// da la respuesta al instante y marca el campo culpable.
// Estatico, sin asignaciones en el camino feliz salvo el resultado. Sin dependencias de Unity.
// =============================================================================
public static class IpValidator
{
    public const int FieldIp = 0, FieldMask = 1, FieldGateway = 2, FieldDns = 3;

    public struct Result
    {
        public bool Ok;
        public string Message;   // texto PT ("Invalid IP Address.") o null
        public int Field;        // campo a marcar en rojo (FieldIp..FieldDns), -1 si Ok
        public int Prefix;       // /N de la mascara (si Ok)
    }

    static Result Fail(string msg, int field) => new Result { Ok = false, Message = msg, Field = field };

    /// <summary>IPv4 con 4 octetos 0-255, sin ceros a la izquierda ("010" no vale, como Python).</summary>
    public static bool TryParse(string s, out uint value)
    {
        value = 0;
        if (string.IsNullOrEmpty(s)) return false;
        int octets = 0, cur = 0, digits = 0;
        bool leadingZero = false;
        for (int i = 0; i <= s.Length; i++)
        {
            char c = i < s.Length ? s[i] : '.';
            if (c == '.')
            {
                if (digits == 0 || cur > 255 || (leadingZero && digits > 1) || octets == 4) return false;
                value = (value << 8) | (uint)cur;
                octets++; cur = 0; digits = 0; leadingZero = false;
                continue;
            }
            if (c < '0' || c > '9' || digits >= 3) return false;
            if (digits == 0) leadingZero = c == '0';
            cur = cur * 10 + (c - '0');
            digits++;
        }
        return octets == 4;
    }

    /// <summary>"255.255.255.0", "/24" o "24" -> 24; -1 si no es una mascara contigua valida.</summary>
    public static int MaskToPrefix(string m)
    {
        if (string.IsNullOrEmpty(m)) return -1;
        m = m.Trim();
        if (m.StartsWith("/")) m = m.Substring(1);
        if (m.Length > 0 && m.Length <= 2 && int.TryParse(m, out int p)) return p > 0 && p <= 32 ? p : -1;
        if (!TryParse(m, out uint bits) || bits == 0) return -1;
        uint inv = ~bits;
        if ((inv & (inv + 1)) != 0) return -1;            // unos seguidos de ceros
        int n = 0;
        for (uint b = bits; b != 0; b <<= 1) n++;
        return n;
    }

    public static string PrefixToMask(int prefix)
    {
        uint bits = prefix <= 0 ? 0u : prefix >= 32 ? 0xFFFFFFFFu : ~((1u << (32 - prefix)) - 1u);
        return (bits >> 24) + "." + ((bits >> 16) & 255) + "." + ((bits >> 8) & 255) + "." + (bits & 255);
    }

    /// <summary>Mascara por clase (lo que Packet Tracer rellena al escribir la IP): A /8, B /16, C /24.</summary>
    public static string DefaultMask(string ip)
    {
        if (!TryParse(ip, out uint v)) return null;
        uint first = v >> 24;
        if (first >= 1 && first <= 126) return "255.0.0.0";
        if (first >= 128 && first <= 191) return "255.255.0.0";
        if (first >= 192 && first <= 223) return "255.255.255.0";
        return null;
    }

    static bool HostOk(uint v)
    {
        uint first = v >> 24;
        return first >= 1 && first <= 223 && first != 127;
    }

    /// <summary>Valida la configuracion estatica. gateway/dns vacios = sin valor.</summary>
    public static Result ValidateStatic(string ip, string mask, string gateway, string dns)
    {
        if (!TryParse(ip, out uint addr) || !HostOk(addr)) return Fail("Invalid IP Address.", FieldIp);
        int prefix = MaskToPrefix(mask);
        if (prefix < 0) return Fail("Invalid Subnet Mask.", FieldMask);
        uint maskBits = prefix >= 32 ? 0xFFFFFFFFu : ~((1u << (32 - prefix)) - 1u);
        uint net = addr & maskBits, bcast = net | ~maskBits;
        if (prefix < 31 && (addr == net || addr == bcast))
            return Fail("The combination of IP address and subnet mask is invalid.", FieldIp);
        if (!string.IsNullOrEmpty(gateway))
        {
            if (!TryParse(gateway, out uint gw) || !HostOk(gw)) return Fail("Invalid Default Gateway.", FieldGateway);
            if ((gw & maskBits) != net) return Fail("Default Gateway is not in the same network.", FieldGateway);
        }
        if (!string.IsNullOrEmpty(dns))
        {
            if (!TryParse(dns, out uint d) || !HostOk(d)) return Fail("Invalid DNS Server.", FieldDns);
        }
        return new Result { Ok = true, Field = -1, Prefix = prefix };
    }
}
