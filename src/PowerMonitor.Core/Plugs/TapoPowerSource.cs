using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PowerMonitor.Core.Abstractions;
using PowerMonitor.Core.Models;

namespace PowerMonitor.Core.Plugs;

/// <summary>
/// Criptografia do protocolo KLAP das tomadas TP-Link Tapo (firmware novo): chave, vetor e assinatura saem das duas
/// sementes trocadas no aperto de mãos e do hash da conta TP-Link. Cada pedido usa um número de sequência.
/// </summary>
public sealed class KlapCipher
{
    private readonly byte[] _key;
    private readonly byte[] _iv;
    private readonly byte[] _sig;
    private readonly bool _v2;
    private int _seq;

    public KlapCipher(byte[] localSeed, byte[] remoteSeed, byte[] authHash, bool v2)
    {
        var material = Concat(localSeed, remoteSeed, authHash);
        _key = SHA256.HashData(Concat(Encoding.ASCII.GetBytes("lsk"), material))[..16];
        var ivFull = SHA256.HashData(Concat(Encoding.ASCII.GetBytes("iv"), material));
        _iv = ivFull[..12];
        _seq = BinaryPrimitives.ReadInt32BigEndian(ivFull.AsSpan(ivFull.Length - 4));
        _sig = SHA256.HashData(Concat(Encoding.ASCII.GetBytes("ldk"), material))[..28];
        _v2 = v2;
    }

    public static byte[] Concat(params byte[][] parts)
    {
        var result = new byte[parts.Sum(p => p.Length)];
        var offset = 0;
        foreach (var part in parts)
        {
            Buffer.BlockCopy(part, 0, result, offset, part.Length);
            offset += part.Length;
        }
        return result;
    }

    /// <summary>Hash da conta nas tomadas Tapo com login versão 2: SHA256(SHA1(e-mail) + SHA1(senha)).</summary>
    public static byte[] AuthHashV2(string user, string password) =>
        SHA256.HashData(Concat(SHA1.HashData(Encoding.UTF8.GetBytes(user)), SHA1.HashData(Encoding.UTF8.GetBytes(password))));

    /// <summary>Hash da conta na versão 1: MD5(MD5(e-mail) + MD5(senha)).</summary>
    public static byte[] AuthHashV1(string user, string password) =>
        MD5.HashData(Concat(MD5.HashData(Encoding.UTF8.GetBytes(user)), MD5.HashData(Encoding.UTF8.GetBytes(password))));

    /// <summary>O que a tomada devolve no primeiro aperto de mãos (prova que ela conhece a conta).</summary>
    public static byte[] ServerHash(byte[] localSeed, byte[] remoteSeed, byte[] authHash, bool v2) =>
        SHA256.HashData(v2 ? Concat(localSeed, remoteSeed, authHash) : Concat(localSeed, authHash));

    /// <summary>O que o programa envia no segundo aperto de mãos (prova que ele conhece a conta).</summary>
    public static byte[] ClientHash(byte[] localSeed, byte[] remoteSeed, byte[] authHash, bool v2) =>
        SHA256.HashData(v2 ? Concat(remoteSeed, localSeed, authHash) : Concat(remoteSeed, authHash));

    private byte[] IvFor(int seq)
    {
        var iv = new byte[16];
        Buffer.BlockCopy(_iv, 0, iv, 0, 12);
        BinaryPrimitives.WriteInt32BigEndian(iv.AsSpan(12), seq);
        return iv;
    }

    /// <summary>Criptografa um pedido, avançando o número de sequência (que vai na URL do pedido).</summary>
    public byte[] Encrypt(byte[] message, out int seq)
    {
        seq = unchecked(_seq + 1);
        _seq = seq;
        return EncryptWithSequence(message, seq);
    }

    public byte[] EncryptWithSequence(byte[] message, int seq)
    {
        using var aes = Aes.Create();
        aes.Key = _key;
        var cipher = aes.EncryptCbc(message, IvFor(seq), PaddingMode.PKCS7);
        var seqBytes = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(seqBytes, seq);
        var signature = SHA256.HashData(_v2 ? Concat(_sig, seqBytes, cipher) : Concat(_sig, cipher));
        return Concat(signature, cipher);
    }

    public byte[] Decrypt(byte[] message, int seq)
    {
        if (message.Length <= 32) throw new CryptographicException("resposta curta demais");
        using var aes = Aes.Create();
        aes.Key = _key;
        return aes.DecryptCbc(message.AsSpan(32), IvFor(seq), PaddingMode.PKCS7);
    }
}

/// <summary>
/// Lê a potência de uma tomada TP-Link Tapo com medição de energia (P110, P115) pela rede local, sem nuvem.
/// A TP-Link não tem API oficial nem token: a tomada autentica com o e-mail e a senha da conta TP-Link do app Tapo.
/// Firmware novo usa o protocolo KLAP. O protocolo antigo (securePassthrough, RSA + AES) só entra com
/// permissão explícita por tomada (13.26): sem ela, um aparelho falso no IP da tomada respondendo
/// "não suportado" ao KLAP forçava a descida e colhia e-mail/senha no login antigo.
/// O endereço é conferido de novo aqui (só IP privado literal, porta 80), mesmo se o cadastro
/// antigo tiver nome ou endereço público — nesse caso a fonte nem é criada.
/// </summary>
public sealed class TapoPowerSource : IPowerSource, IPowerSourceDiagnostics
{
    // Redirect e proxy do sistema desligados: a tomada é local e não redireciona; um 3xx é outro
    // aparelho respondendo no IP dela, e o login nunca deve passar por um proxy configurado no PC.
    private static readonly HttpClient Http = new(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false, UseProxy = false })
    { Timeout = TimeSpan.FromSeconds(4) };

    /// <summary>Teto de qualquer resposta da tomada: acima disso não é uma Tapo, é lixo/ataque na rede.</summary>
    private const int MaxResponseBytes = 256 * 1024;

    private sealed class SessionExpiredException : Exception { }

    private sealed class LegacySession
    {
        public LegacySession(byte[] key, byte[] iv, string cookie)
        {
            Key = key;
            Iv = iv;
            Cookie = cookie;
        }

        public byte[] Key { get; }
        public byte[] Iv { get; }
        public string Cookie { get; }
        public string Token { get; set; } = "";
    }

    private enum HandshakeStatus { Ok, NotSupported, Failed }

    private readonly record struct Attempt(double? Watts, bool SessionExpired);

    private readonly HttpClient _http;
    private readonly string _baseUrl;
    private readonly string _email;
    private readonly string _password;
    private readonly bool _allowLegacyProtocol;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _legacyProtocol;
    private bool _badCredentials;
    private KlapCipher? _klap;
    private string _klapCookie = "";
    private LegacySession? _legacy;

    public TapoPowerSource(string host, string email, string password, bool allowLegacyProtocol = false)
    {
        var normalized = TapoHost.NormalizeLocal(host)
            ?? throw new ArgumentException(TapoHost.ValidateLocal(host) ?? "Endereço da tomada inválido.");
        _http = Http;
        _baseUrl = "http://" + normalized;
        _email = email.Trim();
        _password = password;
        _allowLegacyProtocol = allowLegacyProtocol;
    }

    /// <summary>Só para o autoteste (tomada de mentira em loopback, porta livre). Cadastro de verdade
    /// nunca chega aqui: a janela e a fábrica só aceitam IP privado na porta 80.</summary>
    internal TapoPowerSource(string baseUrl, string email, string password, bool allowLegacyProtocol, bool testEndpoint,
        HttpClient? http = null)
    {
        if (!testEndpoint) throw new ArgumentException("uso interno do autoteste");
        _http = http ?? Http;
        _baseUrl = baseUrl.TrimEnd('/');
        _email = email.Trim();
        _password = password;
        _allowLegacyProtocol = allowLegacyProtocol;
    }

    public string Name => "Tomada Tapo (" + _baseUrl.Replace("http://", "") + ")";
    public PowerOrigin Origin => PowerOrigin.Measured;

    /// <summary>Motivo da última leitura que falhou (aparece no botão Testar leitura).</summary>
    public string? LastError { get; private set; }

    public async Task<PowerReading?> ReadAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            // senha recusada: não insiste, para a tomada não bloquear a conta por tentativas repetidas
            if (_badCredentials) return null;

            for (var attempt = 0; attempt < 2; attempt++)
            {
                var result = await TryReadOnceAsync(ct);
                if (result.Watts is { } watts)
                {
                    LastError = null;
                    return PlugHttp.ValidWatts(watts) ? new PowerReading(DateTime.Now, watts, PowerOrigin.Measured) : null;
                }
                if (!result.SessionExpired) return null;
                // sessão expirou: abre outra e tenta de novo uma vez
            }
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    private void ResetSession()
    {
        _klap = null;
        _klapCookie = "";
        _legacy = null;
    }

    private async Task<Attempt> TryReadOnceAsync(CancellationToken ct)
    {
        try
        {
            if (!_legacyProtocol && _klap is null)
            {
                var status = await KlapHandshakeAsync(ct);
                if (status == HandshakeStatus.NotSupported)
                {
                    if (!_allowLegacyProtocol)
                    {
                        // Sem permissão explícita, a senha NÃO desce para o protocolo antigo:
                        // quem respondeu "não suportado" pode ser um aparelho falso no IP da tomada.
                        LastError = "a tomada só respondeu pelo protocolo antigo (securePassthrough) "
                            + "e ele está desligado por segurança — a senha da TP-Link não foi enviada. "
                            + "Se a tomada é antiga mesmo (firmware sem KLAP) e você confia na sua rede, "
                            + "ative a opção \"Permitir protocolo antigo\" ao editar a tomada.";
                        return new Attempt(null, false);
                    }
                    _legacyProtocol = true;
                }
                else if (status != HandshakeStatus.Ok) return new Attempt(null, false);
            }
            if (_legacyProtocol && _legacy is null && !await LegacyLoginAsync(ct)) return new Attempt(null, false);

            var json = _legacyProtocol ? await LegacyRequestAsync(ct) : await KlapRequestAsync(ct);
            if (json is null) return new Attempt(null, false);

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var code = ErrorCode(root);
            if (code == 9999) throw new SessionExpiredException();
            if (code != 0)
            {
                LastError = "a tomada respondeu com o erro " + code;
                ResetSession();
                return new Attempt(null, false);
            }
            if (root.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.Object
                && result.TryGetProperty("current_power", out var power) && power.ValueKind == JsonValueKind.Number)
                return new Attempt(power.GetDouble() / 1000.0, false); // a Tapo informa em miliwatts

            LastError = "a tomada não informou a potência (só a P110 e a P115 medem energia)";
            return new Attempt(null, false);
        }
        catch (SessionExpiredException)
        {
            ResetSession();
            return new Attempt(null, true);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            LastError = "a tomada não respondeu a tempo (confira o endereço IP)";
            ResetSession();
            return new Attempt(null, false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            ResetSession();
            return new Attempt(null, false);
        }
    }


    /// <summary>Lê o corpo com teto de tamanho: resposta gigante não é uma Tapo e não entra no parser.</summary>
    private static async Task<byte[]> ReadBodyCappedAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength is > MaxResponseBytes)
            throw new InvalidOperationException("a tomada respondeu com dados demais — não parece uma Tapo");
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var memory = new MemoryStream();
        var buffer = new byte[8192];
        int n;
        while ((n = await stream.ReadAsync(buffer, ct)) > 0)
        {
            if (memory.Length + n > MaxResponseBytes)
                throw new InvalidOperationException("a tomada respondeu com dados demais — não parece uma Tapo");
            memory.Write(buffer, 0, n);
        }
        return memory.ToArray();
    }

    private static string RequestJson() =>
        "{\"method\":\"get_energy_usage\",\"requestTimeMils\":" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + "}";

    private static int ErrorCode(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error_code", out var c) && c.ValueKind == JsonValueKind.Number
            ? c.GetInt32() : 0;

    private static string SessionCookie(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Set-Cookie", out var values)) return "";
        foreach (var value in values)
        {
            var match = Regex.Match(value, @"TP_SESSIONID=([^;]+)");
            if (match.Success) return "TP_SESSIONID=" + match.Groups[1].Value;
        }
        return "";
    }

    private static ByteArrayContent BinaryContent(byte[] data)
    {
        var content = new ByteArrayContent(data);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return content;
    }

    private IEnumerable<string> UserVariants()
    {
        yield return _email;
        var lower = _email.ToLowerInvariant();
        if (lower != _email) yield return lower;
    }

    // ---------------------------------------------------------------- KLAP (firmware novo)

    private async Task<HandshakeStatus> KlapHandshakeAsync(CancellationToken ct)
    {
        var localSeed = RandomNumberGenerator.GetBytes(16);
        using var first = new HttpRequestMessage(HttpMethod.Post, _baseUrl + "/app/handshake1") { Content = BinaryContent(localSeed) };
        using var firstResponse = await _http.SendAsync(first, ct);
        if (firstResponse.StatusCode == HttpStatusCode.NotFound) return HandshakeStatus.NotSupported; // firmware antigo
        if (!firstResponse.IsSuccessStatusCode)
        {
            LastError = "a tomada recusou a conexão (HTTP " + (int)firstResponse.StatusCode + ")";
            return HandshakeStatus.Failed;
        }

        var body = await ReadBodyCappedAsync(firstResponse, ct);
        if (body.Length != 48)
        {
            LastError = "resposta inesperada da tomada (não parece uma Tapo)";
            return HandshakeStatus.Failed;
        }
        var cookie = SessionCookie(firstResponse);
        var remoteSeed = body[..16];
        var serverHash = body[16..];

        foreach (var user in UserVariants())
        {
            foreach (var v2 in new[] { true, false })
            {
                var auth = v2 ? KlapCipher.AuthHashV2(user, _password) : KlapCipher.AuthHashV1(user, _password);
                if (!CryptographicOperations.FixedTimeEquals(KlapCipher.ServerHash(localSeed, remoteSeed, auth, v2), serverHash)) continue;

                using var second = new HttpRequestMessage(HttpMethod.Post, _baseUrl + "/app/handshake2")
                {
                    Content = BinaryContent(KlapCipher.ClientHash(localSeed, remoteSeed, auth, v2))
                };
                if (cookie.Length > 0) second.Headers.TryAddWithoutValidation("Cookie", cookie);
                using var secondResponse = await _http.SendAsync(second, ct);
                if (!secondResponse.IsSuccessStatusCode)
                {
                    LastError = "a tomada recusou o login (HTTP " + (int)secondResponse.StatusCode + ")";
                    return HandshakeStatus.Failed;
                }
                _klap = new KlapCipher(localSeed, remoteSeed, auth, v2);
                _klapCookie = cookie;
                return HandshakeStatus.Ok;
            }
        }

        _badCredentials = true;
        LastError = "o e-mail ou a senha da conta TP-Link não conferem com os da tomada";
        return HandshakeStatus.Failed;
    }

    private async Task<string?> KlapRequestAsync(CancellationToken ct)
    {
        var klap = _klap!;
        var payload = klap.Encrypt(Encoding.UTF8.GetBytes(RequestJson()), out var seq);
        using var request = new HttpRequestMessage(HttpMethod.Post, _baseUrl + "/app/request?seq=" + seq) { Content = BinaryContent(payload) };
        if (_klapCookie.Length > 0) request.Headers.TryAddWithoutValidation("Cookie", _klapCookie);
        using var response = await _http.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.Forbidden) throw new SessionExpiredException();
        if (!response.IsSuccessStatusCode)
        {
            LastError = "a tomada recusou o pedido (HTTP " + (int)response.StatusCode + ")";
            ResetSession();
            return null;
        }

        var body = await ReadBodyCappedAsync(response, ct);
        try
        {
            return Encoding.UTF8.GetString(klap.Decrypt(body, seq));
        }
        catch (CryptographicException)
        {
            throw new SessionExpiredException();
        }
    }

    // ---------------------------------------------------------------- securePassthrough (firmware antigo)

    private async Task<bool> LegacyLoginAsync(CancellationToken ct)
    {
        using var rsa = RSA.Create(1024);
        var base64 = Convert.ToBase64String(rsa.ExportSubjectPublicKeyInfo());
        var pem = new StringBuilder("-----BEGIN PUBLIC KEY-----\n");
        for (var i = 0; i < base64.Length; i += 64) pem.Append(base64, i, Math.Min(64, base64.Length - i)).Append('\n');
        pem.Append("-----END PUBLIC KEY-----\n");

        var handshake = JsonSerializer.Serialize(new { method = "handshake", @params = new { key = pem.ToString() }, requestTimeMils = 0 });
        using var request = new HttpRequestMessage(HttpMethod.Post, _baseUrl + "/app") { Content = new StringContent(handshake, Encoding.UTF8, "application/json") };
        using var response = await _http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            LastError = "a tomada recusou a conexão (HTTP " + (int)response.StatusCode + ")";
            return false;
        }

        var cookie = SessionCookie(response);
        using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(await ReadBodyCappedAsync(response, ct)));
        var root = doc.RootElement;
        if (ErrorCode(root) != 0 || !root.TryGetProperty("result", out var result) || !result.TryGetProperty("key", out var keyElement)
            || keyElement.ValueKind != JsonValueKind.String)
        {
            LastError = "a tomada não aceitou o aperto de mãos (erro " + ErrorCode(root) + ")";
            return false;
        }

        var secret = rsa.Decrypt(Convert.FromBase64String(keyElement.GetString()!), RSAEncryptionPadding.Pkcs1);
        if (secret.Length != 32)
        {
            LastError = "chave da tomada com tamanho inesperado";
            return false;
        }
        var session = new LegacySession(secret[..16], secret[16..], cookie);

        var lastCode = 0;
        foreach (var user in UserVariants())
        {
            var userHex = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(user))).ToLowerInvariant();
            var login = JsonSerializer.Serialize(new
            {
                method = "login_device",
                @params = new
                {
                    username = Convert.ToBase64String(Encoding.UTF8.GetBytes(userHex)),
                    password = Convert.ToBase64String(Encoding.UTF8.GetBytes(_password))
                },
                requestTimeMils = 0
            });
            var reply = await LegacyPassthroughAsync(session, login, "/app", ct);
            if (reply is null) return false;

            using var replyDoc = JsonDocument.Parse(reply);
            lastCode = ErrorCode(replyDoc.RootElement);
            if (lastCode == 0 && replyDoc.RootElement.TryGetProperty("result", out var loginResult)
                && loginResult.TryGetProperty("token", out var tokenElement) && tokenElement.GetString() is { Length: > 0 } token)
            {
                session.Token = token;
                _legacy = session;
                return true;
            }
            if (lastCode != -1501) break;
        }

        if (lastCode == -1501)
        {
            _badCredentials = true;
            LastError = "o e-mail ou a senha da conta TP-Link não conferem com os da tomada";
        }
        else
        {
            LastError = "a tomada recusou o login (erro " + lastCode + ")";
        }
        return false;
    }

    private async Task<string?> LegacyRequestAsync(CancellationToken ct)
    {
        var session = _legacy!;
        return await LegacyPassthroughAsync(session, RequestJson(), "/app?token=" + session.Token, ct);
    }

    private async Task<string?> LegacyPassthroughAsync(LegacySession session, string innerJson, string path, CancellationToken ct)
    {
        using var aes = Aes.Create();
        aes.Key = session.Key;
        var encrypted = aes.EncryptCbc(Encoding.UTF8.GetBytes(innerJson), session.Iv, PaddingMode.PKCS7);
        var outer = JsonSerializer.Serialize(new { method = "securePassthrough", @params = new { request = Convert.ToBase64String(encrypted) } });

        using var request = new HttpRequestMessage(HttpMethod.Post, _baseUrl + path) { Content = new StringContent(outer, Encoding.UTF8, "application/json") };
        if (session.Cookie.Length > 0) request.Headers.TryAddWithoutValidation("Cookie", session.Cookie);
        using var response = await _http.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.Forbidden) throw new SessionExpiredException();
        if (!response.IsSuccessStatusCode)
        {
            LastError = "a tomada recusou o pedido (HTTP " + (int)response.StatusCode + ")";
            ResetSession();
            return null;
        }

        using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(await ReadBodyCappedAsync(response, ct)));
        var root = doc.RootElement;
        var code = ErrorCode(root);
        if (code == 9999) throw new SessionExpiredException();
        if (code != 0 || !root.TryGetProperty("result", out var result) || !result.TryGetProperty("response", out var reply)
            || reply.ValueKind != JsonValueKind.String)
        {
            LastError = "a tomada respondeu com o erro " + code;
            ResetSession();
            return null;
        }

        var plain = aes.DecryptCbc(Convert.FromBase64String(reply.GetString()!), session.Iv, PaddingMode.PKCS7);
        return Encoding.UTF8.GetString(plain);
    }
}
