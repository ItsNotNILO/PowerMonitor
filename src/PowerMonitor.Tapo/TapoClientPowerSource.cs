using System.Reflection;
using System.Text.Json;
using KasaTapoClient;
using PowerMonitor.Core.Abstractions;
using PowerMonitor.Core.Models;
using PowerMonitor.Core.Plugs;

namespace PowerMonitor.Tapo;

/// <summary>Liga o suporte à Tapo (biblioteca KasaTapoClient) ao PowerMonitor. Chamado uma vez na abertura do programa.</summary>
public static class TapoSupport
{
    public static void Register() =>
        PlugFactory.TapoSourceFactory = (host, email, password, allowLegacy) =>
            new TapoClientPowerSource(host, email, password, allowLegacy);
}

/// <summary>
/// Lê a potência de uma tomada TP-Link Tapo P110/P115 pela rede local usando a biblioteca KasaTapoClient, que fala o
/// protocolo TPAP (firmware 1.4 em diante, o que dava HTTP 403), sempre com transporte explícito: sem descoberta
/// automática e sem credenciais padrão (13.26, desenho do Mini). Se a biblioteca falhar, tenta o protocolo interno
/// KLAP. O protocolo antigo (securePassthrough) só entra com permissão explícita por tomada, nos dois caminhos.
/// A conexão fica aberta entre as leituras.
/// </summary>
public sealed class TapoClientPowerSource : IPowerSource, IPowerSourceDiagnostics, IRawQuerySource, IDisposable
{
    private readonly string _host;
    private readonly int _port;
    private readonly string _email;
    private readonly string _password;
    private readonly TapoPowerSource _builtIn;
    private readonly bool _allowLegacyProtocol;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Task<KasaDevice>? _connecting;

    public TapoClientPowerSource(string host, string email, string password, bool allowLegacyProtocol = false)
    {
        // defesa em profundidade: só IP privado literal, conferido de novo ao conectar,
        // mesmo se um cadastro antigo/importado tiver nome ou endereço público.
        // Cadastro antigo com ":80" é normalizado para o IP limpo.
        _host = TapoHost.NormalizeLocal(host)
            ?? throw new ArgumentException(TapoHost.ValidateLocal(host) ?? "Endereço da tomada inválido.");
        _port = 80;
        _email = email.Trim();
        _password = password;
        _allowLegacyProtocol = allowLegacyProtocol;
        _builtIn = new TapoPowerSource(_host, _email, password, allowLegacyProtocol);
    }

    public string Name => "Tomada Tapo (" + _host + ")";
    public PowerOrigin Origin => PowerOrigin.Measured;
    public string? LastError { get; private set; }

    public async Task<PowerReading?> ReadAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            string libraryError;
            try
            {
                var device = await EnsureConnected().WaitAsync(ct);
                await device.UpdateAsync(ct);
                var watts = device.EnergyUsage?.CurrentPowerWatts;
                if (watts is { } w && w is >= 0 and < 100000)
                {
                    LastError = null;
                    return new PowerReading(DateTime.Now, w, PowerOrigin.Measured);
                }
                // conectou, mas a tomada não mede energia: não adianta tentar outro protocolo
                LastError = "a tomada não informou a potência (só a P110 e a P115 medem energia)";
                return null;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                DropDevice();
                libraryError = ex.Message;
            }

            // a biblioteca não conseguiu: tenta o protocolo interno
            var fallback = await _builtIn.ReadAsync(ct);
            if (fallback is not null)
            {
                LastError = null;
                return fallback;
            }
            LastError = libraryError + (string.IsNullOrEmpty(_builtIn.LastError) ? "" : " | protocolo interno: " + _builtIn.LastError);
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    private const BindingFlags NonPublicInstance = BindingFlags.NonPublic | BindingFlags.Instance;

    /// <summary>
    /// A biblioteca KasaTapoClient não tem uma chamada pública para o histórico de energia (get_energy_data), mas o transporte
    /// interno dela manda qualquer comando. Este método chega a ele pelo campo privado _transport do KasaDevice (versão 2.2.1).
    /// Devolve null se o campo e o método SendAsync(string, CancellationToken) existem, ou o motivo de não existirem
    /// (por exemplo, depois de uma atualização da biblioteca).
    /// </summary>
    public static string? CheckRawQuerySupport()
    {
        var field = typeof(KasaDevice).GetField("_transport", NonPublicInstance);
        if (field is null) return "o campo _transport não existe em KasaDevice";
        var send = field.FieldType.GetMethod("SendAsync", new[] { typeof(string), typeof(CancellationToken) });
        if (send is null) return "o método SendAsync(string, CancellationToken) não existe em " + field.FieldType.Name;
        if (send.ReturnType != typeof(Task<string>)) return "SendAsync não devolve Task<string> (devolve " + send.ReturnType.Name + ")";
        return null;
    }

    /// <summary>Manda um comando bruto à tomada (só o diagnóstico do histórico usa) e devolve a resposta JSON crua.</summary>
    public async Task<string> QueryAsync(string method, object? parameters, CancellationToken ct = default)
    {
        var unsupported = CheckRawQuerySupport();
        if (unsupported is not null) throw new InvalidOperationException("a biblioteca da Tapo mudou: " + unsupported);

        await _gate.WaitAsync(ct);
        try
        {
            var device = await EnsureConnected().WaitAsync(ct);
            await device.UpdateAsync(ct); // garante a sessão aberta, como nas leituras

            var field = typeof(KasaDevice).GetField("_transport", NonPublicInstance)!;
            var transport = field.GetValue(device) ?? throw new InvalidOperationException("a conexão com a tomada ainda não foi aberta");
            var send = field.FieldType.GetMethod("SendAsync", new[] { typeof(string), typeof(CancellationToken) })!;

            var request = new Dictionary<string, object?> { ["method"] = method };
            if (parameters is not null) request["params"] = parameters;
            request["request_time_milis"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            request["terminal_uuid"] = Convert.ToBase64String(Guid.NewGuid().ToByteArray());

            var task = (Task<string>)send.Invoke(transport, new object[] { JsonSerializer.Serialize(request), ct })!;
            var response = await task;
            // A biblioteca já bufferizou a resposta, mas nada gigante segue para o parser:
            // teto antes de qualquer JSON (13.26).
            if (response.Length > 256 * 1024)
                throw new InvalidOperationException("a tomada respondeu com dados demais — não parece uma Tapo");
            return response;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            DropDevice();
            throw new InvalidOperationException(ex.InnerException.Message, ex.InnerException);
        }
        catch
        {
            DropDevice(); // a próxima leitura abre a conexão de novo
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    // A conexão roda sozinha, sem o limite de tempo de cada leitura: o aperto de mãos do TPAP pode demorar mais que uma
    // leitura, e se cancelássemos junto a tomada nunca chegaria a conectar.
    private Task<KasaDevice> EnsureConnected() => _connecting ??= ConnectAsync();

    private async Task<KasaDevice> ConnectAsync()
    {
        var credentials = new DeviceCredentials(_email, _password);
        // Transporte explícito TPAP/HTTP na porta 80: é o que a P110 com firmware novo usa, e o
        // transporte explícito impede a descoberta automática da biblioteca — ela podia escolher
        // outro protocolo sozinha, inclusive o antigo sem permissão (13.26). Credenciais padrão
        // desligadas explicitamente. Limite honesto: a API da biblioteca não expõe redirect/teto
        // de resposta internos dela; o que dá para fechar por aqui está fechado.
        var parameters = new DeviceConnectionParameters(
            deviceFamily: DeviceFamilyKind.SmartTapoPlug,
            encryptionKind: DeviceEncryptionKind.Tpap,
            loginVersion: null,
            useHttps: false,
            httpPort: _port);
        var options = new DeviceConnectionOptions(
            transportKind: DeviceTransportKind.HttpToken,
            connectionParameters: parameters,
            useSsl: false,
            useDefaultCredentials: false,
            defaultCredentialProfile: DefaultCredentialProfile.None,
            applicationPath: "/",
            useSecurePassthrough: _allowLegacyProtocol,
            tpapKeepAliveInterval: null);
        var configuration = new DeviceConfiguration(
            host: _host,
            port: _port,
            credentials: credentials,
            connectionOptions: options,
            timeout: TimeSpan.FromSeconds(10));
        return await Discover.ConnectAsync(configuration);
    }

    private void DropDevice()
    {
        var task = _connecting;
        _connecting = null;
        if (task is { IsCompletedSuccessfully: true })
        {
            try { task.Result.Dispose(); } catch { /* já estava fechada */ }
        }
    }

    public void Dispose()
    {
        DropDevice();
        _gate.Dispose();
    }
}
