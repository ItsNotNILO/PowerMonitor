using System.Security.Cryptography;
using System.Text;

namespace PowerMonitor.Data;

/// <summary>
/// Protege senhas e tokens guardados no banco com o DPAPI do Windows (escopo do usuário atual): o valor só abre para o
/// mesmo usuário do Windows no mesmo PC. Quem copiar o arquivo powermonitor.db vê apenas texto embaralhado.
/// Formato gravado: "enc1:" + Base64 do bloco protegido.
/// </summary>
public static class SecretProtector
{
    private const string Prefix = "enc1:";
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("PowerMonitor/segredos/v1");

    /// <summary>Verdadeiro se o valor já está protegido (começa com "enc1:").</summary>
    public static bool IsProtected(string? value) => value is not null && value.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>Protege o texto. Vazio, nulo ou já protegido volta como está.</summary>
    public static string? Protect(string? plain)
    {
        if (string.IsNullOrEmpty(plain) || IsProtected(plain)) return plain;
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("A proteção de senhas usa o Windows (DPAPI).");
        var blob = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), Entropy, DataProtectionScope.CurrentUser);
        return Prefix + Convert.ToBase64String(blob);
    }

    /// <summary>
    /// Abre o valor. Texto puro (de versões antigas) passa direto. Devolve falso quando o valor foi protegido por outro usuário
    /// ou outro PC e não dá para abrir; nesse caso <paramref name="plain"/> fica nulo.
    /// </summary>
    public static bool TryUnprotect(string? stored, out string? plain)
    {
        plain = stored;
        if (!IsProtected(stored)) return true;
        if (!OperatingSystem.IsWindows())
        {
            plain = null;
            return false;
        }
        try
        {
            var blob = Convert.FromBase64String(stored![Prefix.Length..]);
            plain = Encoding.UTF8.GetString(ProtectedData.Unprotect(blob, Entropy, DataProtectionScope.CurrentUser));
            return true;
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            plain = null;
            return false;
        }
    }
}
