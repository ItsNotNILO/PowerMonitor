using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PowerMonitor.Core.Abstractions;
using PowerMonitor.Core.Collection;
using PowerMonitor.Core.Models;
using PowerMonitor.Core.Plugs;

/// <summary>Autoteste da tomada inteligente com "tomadas de mentira" locais (sem hardware e sem internet).</summary>
internal static class PlugSelfTest
{
    public static async Task<int> RunAsync()
    {
        var failures = 0;
        void Check(string name, bool ok, string? detail = null)
        {
            if (!ok) failures++;
            Console.WriteLine($"{(ok ? "OK" : "FAIL")} {name} {detail ?? string.Empty}".TrimEnd());
        }
        static bool Near(double? a, double b) => a is { } v && Math.Abs(v - b) < 0.01;

        using var dev = new FakeDevice(FakeDevice.FreePort());
        dev.Start();

        // leitura de cada tipo de tomada
        dev.Mode = "gen2";
        var shelly2 = await new ShellyPowerSource(dev.Host).ReadAsync();
        Check("Shelly Gen2/Gen3 (apower)", shelly2 is { Origin: PowerOrigin.Measured } && Near(shelly2.Watts, 123.4), shelly2?.Watts.ToString("0.0"));

        dev.Mode = "gen1";
        var shelly1 = await new ShellyPowerSource(dev.Host).ReadAsync();
        Check("Shelly Gen1 (meters[0].power)", shelly1 is { Origin: PowerOrigin.Measured } && Near(shelly1.Watts, 45.6), shelly1?.Watts.ToString("0.0"));

        dev.Mode = "tasmota";
        var tas = await new TasmotaPowerSource(dev.Host).ReadAsync();
        Check("Tasmota (StatusSNS.ENERGY.Power)", tas is { Origin: PowerOrigin.Measured } && Near(tas.Watts, 88), tas?.Watts.ToString("0.0"));

        dev.Mode = "ha";
        var ha = await new HomeAssistantPowerSource(dev.Host, "abc123", "sensor.pc_power").ReadAsync();
        Check("Home Assistant (W)", ha is { Origin: PowerOrigin.Measured } && Near(ha.Watts, 88.8), ha?.Watts.ToString("0.0"));
        var haKw = await new HomeAssistantPowerSource(dev.Host, "abc123", "sensor.pc_kw").ReadAsync();
        Check("Home Assistant converte kW para W", Near(haKw?.Watts, 250));
        var haOff = await new HomeAssistantPowerSource(dev.Host, "abc123", "sensor.off").ReadAsync();
        Check("Home Assistant 'unavailable' nao vira leitura", haOff is null);
        var haBad = await new HomeAssistantPowerSource(dev.Host, "token-errado", "sensor.pc_power").ReadAsync();
        Check("Home Assistant com token errado nao vira leitura", haBad is null);

        // tomada TP-Link Tapo (protocolo KLAP, com uma tomada de mentira)
        using var tapoDevice = new FakeTapoDevice(FakeDevice.FreePort(), "conta@exemplo.com", "senha-123");
        tapoDevice.Start();
        // construtor interno do autoteste: a tomada de mentira mora em loopback, porta livre;
        // cadastro de verdade só aceita IP privado na porta 80 (13.26)
        var tapo = new TapoPowerSource("http://" + tapoDevice.Host, "conta@exemplo.com", "senha-123", allowLegacyProtocol: false, testEndpoint: true);
        var tapo1 = await tapo.ReadAsync();
        Check("Tapo (KLAP): le a potencia", tapo1 is { Origin: PowerOrigin.Measured } && Near(tapo1.Watts, 87.5), (tapo1?.Watts.ToString("0.0") ?? "sem leitura") + " " + tapo.LastError);
        tapoDevice.Watts = 150.25;
        var tapo2 = await tapo.ReadAsync();
        Check("Tapo (KLAP): segunda leitura na mesma sessao", Near(tapo2?.Watts, 150.25), tapo2?.Watts.ToString("0.00"));
        var tapoBad = new TapoPowerSource("http://" + tapoDevice.Host, "conta@exemplo.com", "senha-errada", allowLegacyProtocol: false, testEndpoint: true);
        Check("Tapo com senha errada nao vira leitura", await tapoBad.ReadAsync() is null && tapoBad.LastError is { Length: > 0 }, tapoBad.LastError);
        var tapoFactory = PlugFactory.Create(PlugConfig.Create("Tapo", "tapo", "192.168.1.50", "senha-123", "conta@exemplo.com"));
        Check("Cadastro de tomada Tapo cria a fonte de leitura", tapoFactory is IPowerSource);

        // ----- 13.26: segurança da Tapo (IP privado, protocolo antigo só com permissão) -----
        Check("13.26 Tapo: IP privado aceito e cadastro antigo com :80/http:// normalizado",
            TapoHost.NormalizeLocal("192.168.1.50") == "192.168.1.50"
            && TapoHost.NormalizeLocal("192.168.1.50:80") == "192.168.1.50"
            && TapoHost.NormalizeLocal("http://10.0.0.7") == "10.0.0.7"
            && TapoHost.NormalizeLocal("172.16.0.9") == "172.16.0.9");
        Check("13.26 Tapo: IP publico, nome e .local recusados (login nao sai da rede de casa)",
            TapoHost.NormalizeLocal("8.8.8.8") is null
            && TapoHost.NormalizeLocal("tomada.local") is null
            && TapoHost.NormalizeLocal("minha-tomada") is null
            && PlugFactory.Create(PlugConfig.Create("Tapo", "tapo", "8.8.8.8", "senha-123", "conta@exemplo.com")) is null);
        Check("13.26 Tapo: loopback, CGNAT, link-local e porta diferente de 80 recusados",
            TapoHost.NormalizeLocal("127.0.0.1") is null
            && TapoHost.NormalizeLocal("100.64.0.1") is null
            && TapoHost.NormalizeLocal("169.254.1.1") is null
            && TapoHost.NormalizeLocal("192.168.1.50:8080") is null);
        var oldPlugJson = "{\"Id\":\"abc\",\"Name\":\"Tapo\",\"Type\":\"tapo\",\"Host\":\"192.168.1.50\",\"Token\":\"x\",\"Entity\":\"a@b.com\"}";
        var oldPlug = JsonSerializer.Deserialize<PlugConfig>(oldPlugJson);
        var legacyPlug = PlugConfig.Create("Tapo", "tapo", "192.168.1.50", "senha-123", "conta@exemplo.com", allowLegacyProtocol: true);
        var legacyRoundTrip = JsonSerializer.Deserialize<PlugConfig>(JsonSerializer.Serialize(legacyPlug));
        Check("13.26 Tapo: cadastro antigo sem o campo le protocolo antigo desligado; ligado persiste",
            oldPlug is { AllowLegacyProtocol: false } && legacyRoundTrip is { AllowLegacyProtocol: true });
        // tomada antiga de mentira em memoria (sem rede): KLAP responde 404, so o securePassthrough
        var legacyHandler = new LegacyTapoHandler("senha-123");
        using var legacyClient = new HttpClient(legacyHandler);
        var legacyOff = new TapoPowerSource("http://192.168.1.50", "conta@exemplo.com", "senha-123",
            allowLegacyProtocol: false, testEndpoint: true, http: legacyClient);
        var legacyOffReading = await legacyOff.ReadAsync();
        Check("13.26 Tapo: sem permissao, protocolo antigo nao recebe a senha e o erro diz onde ligar",
            legacyOffReading is null
            && legacyHandler.LoginAttempts == 0
            && legacyOff.LastError is not null && legacyOff.LastError.Contains("Permitir protocolo antigo"),
            legacyOff.LastError);
        var legacyOn = new TapoPowerSource("http://192.168.1.50", "conta@exemplo.com", "senha-123",
            allowLegacyProtocol: true, testEndpoint: true, http: legacyClient);
        var legacyOnReading = await legacyOn.ReadAsync();
        Check("13.26 Tapo: com permissao explicita, o protocolo antigo le a potencia",
            Near(legacyOnReading?.Watts, 87.5) && legacyHandler.LoginAttempts >= 1,
            (legacyOnReading?.Watts.ToString("0.0") ?? "sem leitura") + " " + legacyOn.LastError);

        // descoberta na rede
        dev.Mode = "gen2";
        var d2 = await PlugDiscovery.ProbeAsync("127.0.0.1", dev.Port);
        Check("Descoberta reconhece Shelly Gen2+", d2 is { Type: "shelly" } && d2.Host == dev.Host, d2?.Description);
        dev.Mode = "gen1";
        var d1 = await PlugDiscovery.ProbeAsync("127.0.0.1", dev.Port);
        Check("Descoberta reconhece Shelly Gen1", d1 is { Type: "shelly" }, d1?.Description);
        dev.Mode = "tasmota";
        var dt = await PlugDiscovery.ProbeAsync("127.0.0.1", dev.Port);
        Check("Descoberta reconhece Tasmota", dt is { Type: "tasmota" }, dt?.Description);
        dev.Mode = "ha";
        var dn = await PlugDiscovery.ProbeAsync("127.0.0.1", dev.Port);
        Check("Descoberta ignora aparelho que nao e tomada", dn is null);
        dev.Mode = "gen2";
        var scan = await PlugDiscovery.ScanAsync(null, CancellationToken.None, new[] { "127.0.0.1", "127.0.0.9" }, dev.Port);
        Check("Varredura encontra so a tomada que responde", scan.Count == 1 && scan[0].Type == "shelly", scan.Count + " encontrada(s)");

        // estimado e medido nunca no mesmo registro
        var agg = new SampleAggregator(10);
        var t0 = new DateTime(2026, 11, 7, 10, 0, 0);
        var early = new List<PowerSample?>();
        for (var i = 0; i < 4; i++) early.Add(agg.Add(new PowerReading(t0.AddSeconds(i * 2), 50, PowerOrigin.Estimated), "pc"));
        var closed = agg.Add(new PowerReading(t0.AddSeconds(8), 120, PowerOrigin.Measured), "tomada");
        agg.Add(new PowerReading(t0.AddSeconds(10), 120, PowerOrigin.Measured), "tomada");
        agg.Add(new PowerReading(t0.AddSeconds(12), 120, PowerOrigin.Measured), "tomada");
        var rest = agg.Flush();
        Check("Mudar de origem fecha o registro estimado", early.All(x => x is null) && closed is { Origin: PowerOrigin.Estimated } && Near(closed.Watts, 50) && Math.Abs(closed.IntervalSeconds - 6) < 0.01);
        Check("O registro seguinte e so MEDIDO", rest is { Origin: PowerOrigin.Measured } && Near(rest.Watts, 120) && Math.Abs(rest.IntervalSeconds - 4) < 0.01);

        Console.WriteLine(failures == 0 ? "RESULTADO: TUDO OK" : $"RESULTADO: {failures} falha(s)");
        return failures == 0 ? 0 : 1;
    }

    /// <summary>Tomada Tapo antiga de mentira, em memória (sem rede): o KLAP responde 404 e só o
    /// securePassthrough funciona, com RSA/AES de verdade. Conta os logins recebidos para provar
    /// que, sem a permissão do protocolo antigo, a senha nem é enviada (13.26).</summary>
    private sealed class LegacyTapoHandler : HttpMessageHandler
    {
        private readonly string _password;
        private byte[]? _key;
        private byte[]? _iv;

        public LegacyTapoHandler(string password) => _password = password;

        public int LoginAttempts { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/app/handshake1")
                return new HttpResponseMessage(HttpStatusCode.NotFound); // firmware antigo: KLAP não suportado
            if (path != "/app")
                return new HttpResponseMessage(HttpStatusCode.NotFound);

            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);
            var method = doc.RootElement.GetProperty("method").GetString();
            if (method == "handshake")
            {
                var pem = doc.RootElement.GetProperty("params").GetProperty("key").GetString()!;
                using var rsa = RSA.Create();
                rsa.ImportFromPem(pem);
                var secret = RandomNumberGenerator.GetBytes(32);
                _key = secret[..16];
                _iv = secret[16..];
                var encrypted = rsa.Encrypt(secret, RSAEncryptionPadding.Pkcs1);
                var handshakeReply = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        "{\"error_code\":0,\"result\":{\"key\":\"" + Convert.ToBase64String(encrypted) + "\"}}",
                        Encoding.UTF8, "application/json")
                };
                handshakeReply.Headers.TryAddWithoutValidation("Set-Cookie", "TP_SESSIONID=ABC123TESTE;TIMEOUT=86400");
                return handshakeReply;
            }
            if (method == "securePassthrough" && _key is not null && _iv is not null)
            {
                using var aes = Aes.Create();
                aes.Key = _key;
                var inner = Encoding.UTF8.GetString(aes.DecryptCbc(
                    Convert.FromBase64String(doc.RootElement.GetProperty("params").GetProperty("request").GetString()!),
                    _iv, PaddingMode.PKCS7));
                string innerReply;
                if (inner.Contains("login_device"))
                {
                    LoginAttempts++;
                    innerReply = inner.Contains(Convert.ToBase64String(Encoding.UTF8.GetBytes(_password)))
                        ? "{\"error_code\":0,\"result\":{\"token\":\"TOKEN123\"}}"
                        : "{\"error_code\":-1501}";
                }
                else if (inner.Contains("get_energy_usage"))
                {
                    innerReply = "{\"error_code\":0,\"result\":{\"current_power\":87500}}";
                }
                else innerReply = "{\"error_code\":-1}";
                var encryptedReply = aes.EncryptCbc(Encoding.UTF8.GetBytes(innerReply), _iv, PaddingMode.PKCS7);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        "{\"error_code\":0,\"result\":{\"response\":\"" + Convert.ToBase64String(encryptedReply) + "\"}}",
                        Encoding.UTF8, "application/json")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"error_code\":-1}", Encoding.UTF8, "application/json")
            };
        }
    }
}
