using System.Net;
using System.Net.Sockets;
using System.Text;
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
        var tapo = new TapoPowerSource(tapoDevice.Host, "conta@exemplo.com", "senha-123");
        var tapo1 = await tapo.ReadAsync();
        Check("Tapo (KLAP): le a potencia", tapo1 is { Origin: PowerOrigin.Measured } && Near(tapo1.Watts, 87.5), (tapo1?.Watts.ToString("0.0") ?? "sem leitura") + " " + tapo.LastError);
        tapoDevice.Watts = 150.25;
        var tapo2 = await tapo.ReadAsync();
        Check("Tapo (KLAP): segunda leitura na mesma sessao", Near(tapo2?.Watts, 150.25), tapo2?.Watts.ToString("0.00"));
        var tapoBad = new TapoPowerSource(tapoDevice.Host, "conta@exemplo.com", "senha-errada");
        Check("Tapo com senha errada nao vira leitura", await tapoBad.ReadAsync() is null && tapoBad.LastError is { Length: > 0 }, tapoBad.LastError);
        var tapoFactory = PlugFactory.Create(PlugConfig.Create("Tapo", "tapo", tapoDevice.Host, "senha-123", "conta@exemplo.com"));
        Check("Cadastro de tomada Tapo cria a fonte de leitura", tapoFactory is IPowerSource);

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
}
