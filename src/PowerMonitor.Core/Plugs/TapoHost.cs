using System.Net;
using System.Net.Sockets;

namespace PowerMonitor.Core.Plugs;

/// <summary>
/// A tomada Tapo mora na rede de casa: só aceita IP privado literal (RFC 1918), na porta 80.
/// Auditoria 30/12/2026 (13.26), portado do PowerMonitor Mini: nome/.local era aceito sem conferir
/// para onde resolvia, e loopback/CGNAT/link-local/qualquer porta passavam — o e-mail e a senha da
/// conta TP-Link podiam ir para outro aparelho. Agora são recusados com motivo claro.
/// Cadastro antigo com ":80" explícito (ou prefixo http://) continua valendo:
/// <see cref="NormalizeLocal"/> devolve só o IP. Loopback só existe no autoteste, por um construtor
/// interno da fonte de leitura — nunca por cadastro.
/// </summary>
public static class TapoHost
{
    private const string Example = "192.168.1.50";

    /// <summary>Null se o endereço é IP privado aceitável; senão o motivo, pronto para a tela.</summary>
    public static string? ValidateLocal(string? input) =>
        NormalizeLocal(input) is not null ? null : Problem(input);

    /// <summary>
    /// IP privado canônico ("192.168.1.50") ou null se não for IP privado literal.
    /// Aceita e normaliza as formas salvas por versões anteriores: "192.168.1.50:80"
    /// e "http://192.168.1.50" viram "192.168.1.50". Porta diferente de 80, não.
    /// </summary>
    public static string? NormalizeLocal(string? input)
    {
        var text = (input ?? "").Trim();
        if (text.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) text = text[7..];
        if (text.EndsWith('/')) text = text[..^1];
        if (text.Length == 0 || text.Contains('/') || text.Contains('@')
            || text.Contains(' ') || text.Contains('[') || text.Contains(']'))
            return null;
        var host = text;
        var colon = text.LastIndexOf(':');
        if (colon >= 0)
        {
            // só a porta padrão da tomada, e só para normalizar cadastro antigo
            if (text[(colon + 1)..] != "80") return null;
            host = text[..colon];
            if (host.Contains(':')) return null;
        }
        if (!IsCanonicalIpv4(host, out var ip)) return null;
        var b = ip.GetAddressBytes();
        var isPrivate = b[0] == 10
            || (b[0] == 172 && b[1] is >= 16 and <= 31)
            || (b[0] == 192 && b[1] == 168);
        return isPrivate ? ip.ToString() : null;
    }

    /// <summary>Motivo da recusa, específico para o erro cometido (nome, loopback, porta...).</summary>
    private static string Problem(string? input)
    {
        var text = (input ?? "").Trim();
        if (text.Length == 0)
            return $"Informe só o IP da tomada na rede de casa (ex.: {Example}). Veja no app Tapo, em Informações do dispositivo.";
        if (text.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return $"Não use https:// — informe só o IP da tomada (ex.: {Example}).";
        var host = text;
        if (host.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) host = host[7..];
        if (host.EndsWith('/')) host = host[..^1];
        if (host.Contains('@'))
            return "Informe só o IP da tomada, sem usuário/senha no endereço.";
        if (host.Contains('[') || host.Count(c => c == ':') > 1)
            return $"Use o IPv4 da tomada na rede de casa (ex.: {Example}), não IPv6.";
        var colon = host.LastIndexOf(':');
        if (colon >= 0)
        {
            var port = host[(colon + 1)..];
            if (port != "80")
                return "Não informe porta: a tomada responde na porta padrão. Informe só o IP (ex.: " + Example + ").";
            host = host[..colon];
        }
        if (IsCanonicalIpv4(host, out var ip))
        {
            var b = ip.GetAddressBytes();
            if (b[0] == 127)
                return "Esse é o endereço do próprio PC (loopback), não o da tomada. Informe o IP dela na rede de casa (ex.: " + Example + ").";
            if (b[0] == 169 && b[1] == 254)
                return "Esse IP é link-local (aparelho sem endereço do roteador), não serve para a tomada. Confira o IP no app Tapo.";
            if (b[0] == 100 && b[1] is >= 64 and <= 127)
                return "Esse IP é da faixa da operadora (CGNAT), não da sua rede de casa. Confira o IP da tomada no app Tapo.";
            return "Esse IP não é da rede de casa. Por segurança, o login da TP-Link só é enviado para IP privado de casa (192.168.x.x, 10.x.x.x ou 172.16–31.x.x). Confira o IP no app Tapo.";
        }
        return "Informe só o IP da tomada, com números (ex.: " + Example + "). Nome de aparelho, endereço .local e domínio não são aceitos, porque podem apontar para outro aparelho.";
    }

    /// <summary>IPv4 decimal canônico: 4 partes 0–255, sem zero à esquerda (forma octal/hex/curta não entra).</summary>
    private static bool IsCanonicalIpv4(string host, out IPAddress ip)
    {
        ip = IPAddress.None;
        var parts = host.Split('.');
        if (parts.Length != 4) return false;
        var bytes = new byte[4];
        for (var i = 0; i < 4; i++)
        {
            var part = parts[i];
            if (part.Length is 0 or > 3) return false;
            if (part.Length > 1 && part[0] == '0') return false;
            if (!part.All(char.IsAsciiDigit)) return false;
            if (!int.TryParse(part, out var value) || value > 255) return false;
            bytes[i] = (byte)value;
        }
        ip = new IPAddress(bytes);
        return ip.AddressFamily == AddressFamily.InterNetwork;
    }
}
