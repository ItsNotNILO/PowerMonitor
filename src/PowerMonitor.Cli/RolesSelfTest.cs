using System.Text.Json;
using Microsoft.Data.Sqlite;
using PowerMonitor.Core.Abstractions;
using PowerMonitor.Core.Billing;
using PowerMonitor.Core.Collection;
using PowerMonitor.Core.Models;
using PowerMonitor.Core.Plugs;
using PowerMonitor.Core.Settings;
using PowerMonitor.Data;

/// <summary>
/// Autoteste da função de cada tomada ("Mede o PC" ou "Outro aparelho"), com tomadas de mentira (sem hardware e sem internet):
/// PC medido numa tomada, PC estimado com outro aparelho medido, queda da tomada do PC, troca de função com o programa aberto,
/// cadastro antigo sem função e divisão do consumo por fonte.
/// </summary>
internal static class RolesSelfTest
{
    private sealed class StubEstimator : IPowerSource
    {
        public string Name => "PC (estimado)";
        public PowerOrigin Origin => PowerOrigin.Estimated;
        public Task<PowerReading?> ReadAsync(CancellationToken ct = default) =>
            Task.FromResult<PowerReading?>(new PowerReading(DateTime.Now, 50, PowerOrigin.Estimated));
    }

    private sealed class Holder
    {
        public volatile EngineSnapshot? Last;
    }

    private static bool Near(double? a, double b, double tolerance = 0.5) => a is { } v && Math.Abs(v - b) < tolerance;

    private static MeasurementEngine NewEngine(SqlitePowerRepository repo, Func<IReadOnlyList<PlugConfig>> plugs, Holder holder)
    {
        var engine = new MeasurementEngine(
            new StubEstimator(), repo, TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(1),
            plugs, () => 1.0, failuresBeforeOffline: 2, offlineRetry: TimeSpan.FromSeconds(1));
        engine.Reading += s => holder.Last = s;
        engine.Error += ex => Console.WriteLine("ERRO do motor: " + ex.Message);
        return engine;
    }

    private static PowerSample Sample(double watts, double seconds, PowerOrigin origin, string? plugId = null, string? plugName = null) =>
        new(new DateTimeOffset(DateTime.Now), watts, seconds, origin, "teste", TariffRsKwh: 2.0, PlugId: plugId, PlugName: plugName);

    public static async Task<int> RunAsync()
    {
        var failures = 0;
        void Check(string name, bool ok, string? detail = null)
        {
            if (!ok) failures++;
            Console.WriteLine($"{(ok ? "OK" : "FAIL")} {name} {detail ?? string.Empty}".TrimEnd());
        }

        var dir = Path.Combine(Path.GetTempPath(), "powermonitor-roles-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);

        try
        {
            // ---------- cadastro: função padrão, cadastro antigo e gravação ----------
            var legacyJson = "[{\"Id\":\"abc\",\"Name\":\"Antiga\",\"Type\":\"shelly\",\"Host\":\"192.168.0.9\"}]";
            var legacyPlugs = JsonSerializer.Deserialize<List<PlugConfig>>(legacyJson);
            Check("cadastro antigo sem funcao vira \"Mede o PC\"",
                legacyPlugs is { Count: 1 } && legacyPlugs[0].Role == PlugRoles.Pc && legacyPlugs[0].MeasuresPc && legacyPlugs[0].RoleLabel == "Mede o PC");
            Check("tomada nova nasce como \"Mede o PC\" e valor desconhecido tambem",
                PlugConfig.Create("A", "shelly", "h").MeasuresPc && PlugRoles.Normalize("qualquer coisa") == PlugRoles.Pc && PlugRoles.Normalize(null) == PlugRoles.Pc);

            var other = PlugConfig.Create("Monitor", "tasmota", "10.0.0.2", role: PlugRoles.Other);
            var roundTrip = JsonSerializer.Deserialize<List<PlugConfig>>(JsonSerializer.Serialize(new List<PlugConfig> { other }));
            Check("a funcao \"Outro aparelho\" sobrevive a gravar e ler",
                roundTrip is { Count: 1 } && roundTrip[0].Role == PlugRoles.Other && !roundTrip[0].MeasuresPc && roundTrip[0].RoleLabel == "Outro aparelho");

            var cfgRepo = new SqlitePowerRepository(Path.Combine(dir, "config.db"));
            await cfgRepo.InitializeAsync();
            var pcPlugCfg = PlugConfig.Create("Computador", "shelly", "10.0.0.1");
            await cfgRepo.SaveAsync(new AppSettings { Plugs = new List<PlugConfig> { pcPlugCfg, other } });
            var loaded = await cfgRepo.LoadAsync();
            Check("a funcao de cada tomada volta igual do banco",
                loaded.Plugs.Count == 2 && loaded.Plugs[0].MeasuresPc && !loaded.Plugs[1].MeasuresPc && loaded.Plugs[1] == other);

            // ---------- divisão do consumo por fonte ----------
            var removedPlugSamples = new List<PowerSample>
            {
                Sample(1000, 3600, PowerOrigin.Estimated),                                       // PC estimado: 1,0 kWh
                Sample(1000, 7200, PowerOrigin.Measured, pcPlugCfg.Id, "Computador"),            // tomada que mede o PC: 2,0 kWh
                Sample(500, 3600, PowerOrigin.Measured, other.Id, "Monitor"),                    // outro aparelho: 0,5 kWh
                Sample(250, 3600, PowerOrigin.Measured, "sumiu", "Antiga")                       // tomada que nao existe mais: 0,25 kWh
            };
            var sources = UsageCalculator.BySource(removedPlugSamples, new[] { pcPlugCfg, other }, 1.0);
            Check("por fonte: PC (estimado + tomada do PC), cada outro aparelho e tomada removida em fontes separadas, da maior para a menor",
                sources.Count == 3 && sources[0].IsPc && sources[0].Name == "PC" && Near(sources[0].Kwh, 3.0, 1e-9) && Near(sources[0].CostRs, 6.0, 1e-9)
                && sources[1].Name == "Monitor" && !sources[1].IsPc && Near(sources[1].Kwh, 0.5, 1e-9)
                && sources[2].Name == "Antiga (removida)" && Near(sources[2].Kwh, 0.25, 1e-9),
                string.Join("; ", sources.Select(s => $"{s.Name} {s.Kwh:0.00}")));
            Check("por fonte: a soma das fontes e o total do periodo (nada some nem conta em dobro)",
                Math.Abs(sources.Sum(s => s.Kwh) - UsageCalculator.Totals(removedPlugSamples, 1.0).TotalKwh) < 1e-9);

            var onlyPc = UsageCalculator.BySource(new[]
            {
                Sample(1000, 3600, PowerOrigin.Estimated), Sample(1000, 3600, PowerOrigin.Measured, pcPlugCfg.Id, "Computador")
            }, new[] { pcPlugCfg }, 1.0);
            Check("por fonte: so o PC (estimado e medido pela tomada do PC) e uma fonte so, entao a rosca fica escondida",
                onlyPc.Count == 1 && onlyPc[0].IsPc && Near(onlyPc[0].Kwh, 2.0, 1e-9));

            var swapped = UsageCalculator.BySource(removedPlugSamples, new[] { pcPlugCfg with { Role = PlugRoles.Other }, other }, 1.0);
            Check("por fonte: trocar a funcao da tomada reclassifica o historico dela (Computador deixa de ser o PC)",
                swapped.Any(s => s.Name == "Computador" && !s.IsPc && Near(s.Kwh, 2.0, 1e-9)) && swapped.Any(s => s.IsPc && Near(s.Kwh, 1.0, 1e-9)));

            // ---------- cenário 1: PC numa tomada + outro aparelho (o PC não é estimado) ----------
            using var devPc = new FakeDevice(FakeDevice.FreePort()) { Mode = "gen2" };      // 123,4 W
            using var devOther = new FakeDevice(FakeDevice.FreePort()) { Mode = "tasmota" }; // 88 W
            devPc.Start();
            devOther.Start();
            var plugPc = PlugConfig.Create("Computador", "shelly", devPc.Host);                                  // padrão: Mede o PC
            var plugMonitor = PlugConfig.Create("Monitor", "tasmota", devOther.Host, role: PlugRoles.Other);

            var repo1 = new SqlitePowerRepository(Path.Combine(dir, "pc-e-outro.db"));
            await repo1.InitializeAsync();
            IReadOnlyList<PlugConfig> configured1 = new List<PlugConfig> { plugPc, plugMonitor };
            var holder1 = new Holder();
            var engine1 = NewEngine(repo1, () => configured1, holder1);
            using var cts1 = new CancellationTokenSource();
            var run1 = engine1.RunAsync(cts1.Token);
            await Task.Delay(3500);
            var snap1 = holder1.Last;
            cts1.Cancel();
            await run1;
            Check("PC numa tomada + outro aparelho: total = PC medido + outro aparelho (123,4 + 88), medido",
                snap1 is { Origin: PowerOrigin.Measured } && snap1.Plugs.Count == 2 && Near(snap1.TotalWatts, 211.4), snap1?.TotalWatts.ToString("0.0"));
            var rows1 = await repo1.GetRangeAsync(DateTime.Now.AddMinutes(-10), DateTime.Now.AddMinutes(10));
            Check("PC numa tomada: o PC nao e estimado (nenhum registro sem tomada) e cada aparelho tem a sua serie",
                rows1.Count > 0 && rows1.All(r => r.PlugId is not null) && rows1.Any(r => r.PlugId == plugPc.Id) && rows1.Any(r => r.PlugId == plugMonitor.Id),
                $"{rows1.Count} registros");

            // ---------- cenário 2: só outro aparelho na tomada -> PC estimado + outro aparelho medido ----------
            var repo2 = new SqlitePowerRepository(Path.Combine(dir, "pc-estimado.db"));
            await repo2.InitializeAsync();
            IReadOnlyList<PlugConfig> configured2 = new List<PlugConfig> { plugMonitor };
            var holder2 = new Holder();
            var engine2 = NewEngine(repo2, () => configured2, holder2);
            using var cts2 = new CancellationTokenSource();
            var run2 = engine2.RunAsync(cts2.Token);
            await Task.Delay(3500);
            var snap2 = holder2.Last;
            cts2.Cancel();
            await run2;
            Check("so outro aparelho na tomada: o PC e estimado e o total soma o aparelho medido (50 + 88), marcado como estimado",
                snap2 is { Origin: PowerOrigin.Estimated } && Near(snap2.TotalWatts, 138) && snap2.Plugs.Count == 1 && snap2.Plugs[0].Online,
                snap2?.TotalWatts.ToString("0.0"));
            var rows2 = await repo2.GetRangeAsync(DateTime.Now.AddMinutes(-10), DateTime.Now.AddMinutes(10));
            var estRows2 = rows2.Where(r => r.PlugId is null).ToList();
            var monRows2 = rows2.Where(r => r.PlugId == plugMonitor.Id).ToList();
            Check("PC estimado + outro aparelho: o historico guarda as duas series, cada uma com a sua potencia",
                estRows2.Count > 0 && estRows2.All(r => r.Origin == PowerOrigin.Estimated && Near(r.Watts, 50))
                && monRows2.Count > 0 && monRows2.All(r => r.Origin == PowerOrigin.Measured && Near(r.Watts, 88)),
                $"{estRows2.Count} do PC, {monRows2.Count} do Monitor");
            var src2 = UsageCalculator.BySource(rows2, configured2, 1.0);
            Check("PC estimado + outro aparelho: a rosca teria duas fontes e a soma bate com o total",
                src2.Count == 2 && src2.Any(s => s.IsPc) && src2.Any(s => s.Name == "Monitor")
                && Math.Abs(src2.Sum(s => s.Kwh) - UsageCalculator.Totals(rows2, 1.0).TotalKwh) < 1e-9);

            // ---------- cenário 3: troca de função com o programa aberto e queda da tomada do PC ----------
            var repo3 = new SqlitePowerRepository(Path.Combine(dir, "troca.db"));
            await repo3.InitializeAsync();
            IReadOnlyList<PlugConfig> configured3 = new List<PlugConfig> { plugPc, plugMonitor };
            var holder3 = new Holder();
            var engine3 = NewEngine(repo3, () => configured3, holder3);
            using var cts3 = new CancellationTokenSource();
            var run3 = engine3.RunAsync(cts3.Token);
            await Task.Delay(2500);
            Check("antes da troca: o PC e medido pela tomada (211,4)",
                holder3.Last is { Origin: PowerOrigin.Measured } s3a && Near(s3a.TotalWatts, 211.4), holder3.Last?.TotalWatts.ToString("0.0"));

            configured3 = new List<PlugConfig> { plugPc with { Role = PlugRoles.Other }, plugMonitor };
            await Task.Delay(2500);
            var snap3b = holder3.Last;
            Check("troca de funcao: sem tomada que meca o PC, ele passa a ser estimado e os dois aparelhos somam (50 + 123,4 + 88)",
                snap3b is { Origin: PowerOrigin.Estimated } && Near(snap3b.TotalWatts, 261.4), snap3b?.TotalWatts.ToString("0.0"));

            configured3 = new List<PlugConfig> { plugPc, plugMonitor };
            await Task.Delay(2500);
            var snap3c = holder3.Last;
            Check("troca de funcao de volta: o PC volta a ser medido pela tomada (211,4), sem estimativa",
                snap3c is { Origin: PowerOrigin.Measured } && Near(snap3c.TotalWatts, 211.4), snap3c?.TotalWatts.ToString("0.0"));

            devPc.Stop();
            await Task.Delay(6500); // 2 falhas para a tomada do PC ficar offline + 2 ciclos sem nenhuma tomada do PC para voltar a estimar
            var snap3d = holder3.Last;
            Check("queda da tomada do PC: o PC volta a ser estimado e o outro aparelho continua somando (50 + 88)",
                snap3d is { Origin: PowerOrigin.Estimated } && Near(snap3d.TotalWatts, 138)
                && snap3d.Plugs.Any(p => p.Plug.Name == "Computador" && !p.Online) && snap3d.Plugs.Any(p => p.Plug.Name == "Monitor" && p.Online),
                snap3d?.TotalWatts.ToString("0.0"));

            cts3.Cancel();
            await run3;
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch { }
        }

        Console.WriteLine(failures == 0 ? "RESULTADO: TUDO OK" : $"RESULTADO: {failures} falha(s)");
        return failures == 0 ? 0 : 1;
    }
}
