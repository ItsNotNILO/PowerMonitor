using Microsoft.Data.Sqlite;
using PowerMonitor.Core.Abstractions;
using PowerMonitor.Core.Billing;
using PowerMonitor.Core.Collection;
using PowerMonitor.Core.Estimation;
using PowerMonitor.Core.Models;
using PowerMonitor.Core.Plugs;
using PowerMonitor.Core.Settings;
using PowerMonitor.Data;

/// <summary>
/// Autoteste do monitor estimado (13.8), com tomadas de mentira (sem hardware e sem internet): sugestão de watts
/// pelo tamanho, faixa, escolha do usuário e quando a pergunta aparece, persistência no banco, visões do painel
/// (dia híbrido, aba Estimado, filtro e consumo por fonte), motor com o PC medido e com o PC estimado, sem monitor
/// configurado e na bateria (o monitor não conta).
/// </summary>
internal static class MonitorSelfTest
{
    private sealed class StubEstimator : IPowerSource
    {
        public string Name => "PC (estimado)";
        public PowerOrigin Origin => PowerOrigin.Estimated;
        public Task<PowerReading?> ReadAsync(CancellationToken ct = default) =>
            Task.FromResult<PowerReading?>(new PowerReading(DateTime.Now, 50, PowerOrigin.Estimated));
    }

    private sealed class BatteryStubEstimator : IPowerSource
    {
        public string Name => "PC (estimado)";
        public PowerOrigin Origin => PowerOrigin.Estimated;
        public Task<PowerReading?> ReadAsync(CancellationToken ct = default) =>
            Task.FromResult<PowerReading?>(new PowerReading(DateTime.Now, 0, PowerOrigin.Estimated, null, true, 40));
    }

    private sealed class Holder
    {
        public volatile EngineSnapshot? Last;
    }

    private static bool Near(double? a, double b, double tolerance = 0.5) => a is { } v && Math.Abs(v - b) < tolerance;

    private static MeasurementEngine NewEngine(SqlitePowerRepository repo, Func<IReadOnlyList<PlugConfig>> plugs,
        Holder holder, Func<double?> monitor, IPowerSource? estimator = null)
    {
        var engine = new MeasurementEngine(
            estimator ?? new StubEstimator(), repo, TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(1),
            plugs, () => 1.0, failuresBeforeOffline: 2, offlineRetry: TimeSpan.FromSeconds(1),
            estimatedMonitorWattsProvider: monitor);
        engine.Reading += s => holder.Last = s;
        engine.Error += ex => Console.WriteLine("ERRO do motor: " + ex.Message);
        return engine;
    }

    private static PowerSample Sample(double watts, double seconds, PowerOrigin origin, string source, string? plugId = null, string? plugName = null) =>
        new(new DateTimeOffset(DateTime.Now), watts, seconds, origin, source, TariffRsKwh: 1.0, PlugId: plugId, PlugName: plugName);

    public static async Task<int> RunAsync()
    {
        var failures = 0;
        void Check(string name, bool ok, string? detail = null)
        {
            if (!ok) failures++;
            Console.WriteLine($"{(ok ? "OK" : "FAIL")} {name} {detail ?? string.Empty}".TrimEnd());
        }

        var dir = Path.Combine(Path.GetTempPath(), "powermonitor-monitor-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);

        try
        {
            // ---------- sugestão de watts e faixa ----------
            Check("sugestão: 27 polegadas dá 20 W; sem tamanho também 20 W; 24 dá 15 W; 32 dá 28 W",
                EstimatedMonitor.SuggestWatts(27) == 20 && EstimatedMonitor.SuggestWatts(null) == 20
                && EstimatedMonitor.SuggestWatts(24) == 15 && EstimatedMonitor.SuggestWatts(32) == 28,
                $"{EstimatedMonitor.SuggestWatts(27)}, {EstimatedMonitor.SuggestWatts(null)}, {EstimatedMonitor.SuggestWatts(24)}, {EstimatedMonitor.SuggestWatts(32)}");
            Check("faixa: 1 e 150 W valem; 0, 151 e sem valor não valem",
                EstimatedMonitor.IsValidWatts(1) && EstimatedMonitor.IsValidWatts(150) && EstimatedMonitor.IsValidWatts(19.7)
                && !EstimatedMonitor.IsValidWatts(0) && !EstimatedMonitor.IsValidWatts(151) && !EstimatedMonitor.IsValidWatts(null));
            Check("valor fora da faixa é limitado (200 vira 150; 0,5 vira 1)",
                EstimatedMonitor.ClampWatts(200) == 150 && EstimatedMonitor.ClampWatts(0.5) == 1 && EstimatedMonitor.ClampWatts(19.7) == 19.7);

            // ---------- escolha do usuário e quando a pergunta aparece ----------
            Check("escolha: na tomada, estimado e não medir normalizam; valor desconhecido ou vazio vale não escolhido",
                EstimatedMonitor.NormalizeChoice("plug") == EstimatedMonitor.ChoicePlug
                && EstimatedMonitor.NormalizeChoice("ESTIMATED") == EstimatedMonitor.ChoiceEstimated
                && EstimatedMonitor.NormalizeChoice("none") == EstimatedMonitor.ChoiceNone
                && EstimatedMonitor.NormalizeChoice("qualquer coisa") is null && EstimatedMonitor.NormalizeChoice(null) is null);
            var pcPlug = PlugConfig.Create("Computador", "shelly", "10.0.0.1");
            var otherPlug = PlugConfig.Create("Monitor", "shelly", "10.0.0.2", role: PlugRoles.Other);
            var pcPlug2 = PlugConfig.Create("Computador 2", "shelly", "10.0.0.3");
            Check("pergunta: 1 tomada do PC, nenhuma outra, sem escolha",
                EstimatedMonitor.ShouldPrompt(new AppSettings { Plugs = new List<PlugConfig> { pcPlug } }));
            Check("pergunta: com outra tomada (Outro aparelho) não aparece",
                !EstimatedMonitor.ShouldPrompt(new AppSettings { Plugs = new List<PlugConfig> { pcPlug, otherPlug } }));
            Check("pergunta: com 2 tomadas do PC não aparece",
                !EstimatedMonitor.ShouldPrompt(new AppSettings { Plugs = new List<PlugConfig> { pcPlug, pcPlug2 } }));
            Check("pergunta: sem tomada não aparece",
                !EstimatedMonitor.ShouldPrompt(new AppSettings()));
            Check("pergunta: com a escolha já feita (na tomada, estimado ou não medir) não aparece",
                !EstimatedMonitor.ShouldPrompt(new AppSettings { Plugs = new List<PlugConfig> { pcPlug }, MonitorChoice = "plug" })
                && !EstimatedMonitor.ShouldPrompt(new AppSettings { Plugs = new List<PlugConfig> { pcPlug }, MonitorChoice = "estimated", EstimatedMonitorWatts = 19.7 })
                && !EstimatedMonitor.ShouldPrompt(new AppSettings { Plugs = new List<PlugConfig> { pcPlug }, MonitorChoice = "none" }));

            // ---------- persistência no banco ----------
            var cfgRepo = new SqlitePowerRepository(Path.Combine(dir, "config.db"));
            await cfgRepo.InitializeAsync();
            await cfgRepo.SaveAsync(new AppSettings { Plugs = new List<PlugConfig> { pcPlug }, EstimatedMonitorWatts = 19.7, MonitorChoice = "estimated" });
            var loaded = await cfgRepo.LoadAsync();
            Check("no banco: watts e escolha do monitor sobrevivem a gravar e ler",
                loaded.EstimatedMonitorWatts == 19.7 && loaded.MonitorChoice == "estimated" && loaded.HasEstimatedMonitor);
            var emptyRepo = new SqlitePowerRepository(Path.Combine(dir, "vazio.db"));
            await emptyRepo.InitializeAsync();
            var emptyLoaded = await emptyRepo.LoadAsync();
            Check("no banco: sem as chaves (banco antigo), watts e escolha voltam vazios",
                emptyLoaded.EstimatedMonitorWatts is null && emptyLoaded.MonitorChoice is null && !emptyLoaded.HasEstimatedMonitor);

            // ---------- visões do painel ----------
            var fridge = PlugConfig.Create("Geladeira", "shelly", "10.0.0.3", role: PlugRoles.Other);
            var pcAnswering = new List<PlugStatus> { new PlugStatus(pcPlug, 123.4, true) };
            Check("PC medido + monitor estimado: dia híbrido",
                SourceViews.ModeOf(PowerOrigin.Measured, pcAnswering, estimatedMonitorActive: true) == SourceMode.Hybrid);
            Check("PC medido sem monitor: continua só medido",
                SourceViews.ModeOf(PowerOrigin.Measured, pcAnswering) == SourceMode.Measured);
            var layoutWithMonitor = SourceViews.LayoutOf(PowerOrigin.Measured, pcAnswering, new List<PlugConfig> { pcPlug }, estimatedMonitorActive: true);
            var layoutWithoutMonitor = SourceViews.LayoutOf(PowerOrigin.Measured, pcAnswering, new List<PlugConfig> { pcPlug });
            Check("aba Estimado aparece com o PC medido quando há monitor estimado; sem ele, some",
                layoutWithMonitor is { Mode: SourceMode.Hybrid, ShowEstimatedTab: true, ShowMeasuredTab: true }
                && layoutWithoutMonitor is { Mode: SourceMode.Measured, ShowEstimatedTab: false, ShowMeasuredTab: true });

            var rows = new List<PowerSample>
            {
                Sample(50, 3600, PowerOrigin.Estimated, "PC (estimado)"),                    // PC estimado: 0,05 kWh
                Sample(19.7, 3600, PowerOrigin.Estimated, EstimatedMonitor.SourceName),      // monitor estimado: 0,0197 kWh
                Sample(100, 3600, PowerOrigin.Measured, "teste", fridge.Id, fridge.Name)     // Geladeira: 0,10 kWh
            };
            var estimatedRows = SourceViews.Filter(rows, SourceViews.Estimated);
            Check("filtro Estimado traz o PC estimado e o monitor estimado, sem as tomadas",
                estimatedRows.Count == 2 && estimatedRows.All(r => r.Origin == PowerOrigin.Estimated)
                && estimatedRows.Any(r => r.Source == EstimatedMonitor.SourceName),
                $"{estimatedRows.Count} registros");
            var bySource = UsageCalculator.BySource(rows, new[] { pcPlug, fridge }, 1.0);
            var totals = UsageCalculator.Totals(rows, 1.0);
            Check("por fonte: o monitor estimado é fonte própria, não se mistura com o PC, e a soma bate com o total",
                bySource.Count == 3 && bySource.Any(s => s.Name == EstimatedMonitor.SourceName && !s.IsPc && Math.Abs(s.Kwh - 0.0197) < 1e-9)
                && bySource.Any(s => s is { Name: "PC", IsPc: true } && Math.Abs(s.Kwh - 0.05) < 1e-9)
                && Math.Abs(bySource.Sum(s => s.Kwh) - totals.TotalKwh) < 1e-9,
                string.Join("; ", bySource.Select(s => $"{s.Name} {s.Kwh:0.0000}")));

            // ---------- cenário 1: PC numa tomada + monitor estimado ----------
            // IPv6 local: o IPv4 local (127.0.0.1) é bloqueado no ambiente de validação em Linux; [::1] funciona
            // nos dois (no Windows do testar-tudo também). O comportamento do programa não muda: é só a tomada de mentira.
            using var devPc = new FakeDevice(FakeDevice.FreePort()) { Mode = "gen2", UseIPv6 = true }; // 123,4 W
            devPc.Start();
            var plugPc = PlugConfig.Create("Computador", "shelly", devPc.Host); // padrão: Mede o PC

            var repo1 = new SqlitePowerRepository(Path.Combine(dir, "pc-medido.db"));
            await repo1.InitializeAsync();
            IReadOnlyList<PlugConfig> configured1 = new List<PlugConfig> { plugPc };
            var holder1 = new Holder();
            var engine1 = NewEngine(repo1, () => configured1, holder1, () => 19.7);
            using var cts1 = new CancellationTokenSource();
            var run1 = engine1.RunAsync(cts1.Token);
            await Task.Delay(3500);
            var snap1 = holder1.Last;
            cts1.Cancel();
            await run1;
            Check("PC medido + monitor 19,7 W: total 143,1, medido, e o snapshot traz o monitor",
                snap1 is { Origin: PowerOrigin.Measured, EstimatedMonitorWatts: 19.7 } && Near(snap1.TotalWatts, 143.1),
                snap1?.TotalWatts.ToString("0.0"));
            var rows1 = await repo1.GetRangeAsync(DateTime.Now.AddMinutes(-10), DateTime.Now.AddMinutes(10));
            var monRows1 = rows1.Where(r => r.Source == EstimatedMonitor.SourceName).ToList();
            var pcRows1 = rows1.Where(r => r.PlugId == plugPc.Id).ToList();
            var src1 = UsageCalculator.BySource(rows1, configured1, 1.0);
            Check("PC medido + monitor: o histórico guarda a série do monitor (estimada, ~19,7 W, sem tomada) e a do PC, sem contar em dobro",
                monRows1.Count > 0 && monRows1.All(r => r.Origin == PowerOrigin.Estimated && r.PlugId is null && Near(r.Watts, 19.7))
                && pcRows1.Count > 0 && pcRows1.All(r => r.Origin == PowerOrigin.Measured && Near(r.Watts, 123.4))
                && src1.Any(s => s.Name == EstimatedMonitor.SourceName)
                && Math.Abs(src1.Sum(s => s.Kwh) - UsageCalculator.Totals(rows1, 1.0).TotalKwh) < 1e-9,
                $"{monRows1.Count} do monitor, {pcRows1.Count} do PC");

            // ---------- cenário 2: PC estimado (sem tomadas) + monitor estimado ----------
            var repo2 = new SqlitePowerRepository(Path.Combine(dir, "pc-estimado.db"));
            await repo2.InitializeAsync();
            var holder2 = new Holder();
            var engine2 = NewEngine(repo2, () => Array.Empty<PlugConfig>(), holder2, () => 19.7);
            using var cts2 = new CancellationTokenSource();
            var run2 = engine2.RunAsync(cts2.Token);
            await Task.Delay(3500);
            var snap2 = holder2.Last;
            cts2.Cancel();
            await run2;
            Check("PC estimado + monitor 19,7 W: total 69,7, estimado, e o snapshot traz o monitor",
                snap2 is { Origin: PowerOrigin.Estimated, EstimatedMonitorWatts: 19.7 } && Near(snap2.TotalWatts, 69.7),
                snap2?.TotalWatts.ToString("0.0"));
            var rows2 = await repo2.GetRangeAsync(DateTime.Now.AddMinutes(-10), DateTime.Now.AddMinutes(10));
            var monRows2 = rows2.Where(r => r.Source == EstimatedMonitor.SourceName).ToList();
            Check("PC estimado + monitor: a série do monitor existe no histórico, com ~19,7 W",
                monRows2.Count > 0 && monRows2.All(r => r.Origin == PowerOrigin.Estimated && Near(r.Watts, 19.7)),
                $"{monRows2.Count} registros");

            // ---------- cenário 3: sem monitor configurado ----------
            var repo3 = new SqlitePowerRepository(Path.Combine(dir, "sem-monitor.db"));
            await repo3.InitializeAsync();
            IReadOnlyList<PlugConfig> configured3 = new List<PlugConfig> { plugPc };
            var holder3 = new Holder();
            var engine3 = NewEngine(repo3, () => configured3, holder3, () => null);
            using var cts3 = new CancellationTokenSource();
            var run3 = engine3.RunAsync(cts3.Token);
            await Task.Delay(3500);
            var snap3 = holder3.Last;
            cts3.Cancel();
            await run3;
            Check("sem monitor configurado: total 123,4 (só a tomada) e o snapshot não traz monitor",
                snap3 is { Origin: PowerOrigin.Measured, EstimatedMonitorWatts: null } && Near(snap3.TotalWatts, 123.4),
                snap3?.TotalWatts.ToString("0.0"));
            var rows3 = await repo3.GetRangeAsync(DateTime.Now.AddMinutes(-10), DateTime.Now.AddMinutes(10));
            Check("sem monitor configurado: nenhuma série do monitor no histórico",
                rows3.Count > 0 && rows3.All(r => r.Source != EstimatedMonitor.SourceName), $"{rows3.Count} registros");

            // ---------- cenário 4: na bateria, o monitor não conta ----------
            var repo4 = new SqlitePowerRepository(Path.Combine(dir, "bateria.db"));
            await repo4.InitializeAsync();
            var holder4 = new Holder();
            var engine4 = NewEngine(repo4, () => Array.Empty<PlugConfig>(), holder4, () => 19.7, new BatteryStubEstimator());
            using var cts4 = new CancellationTokenSource();
            var run4 = engine4.RunAsync(cts4.Token);
            await Task.Delay(3500);
            var snap4 = holder4.Last;
            cts4.Cancel();
            await run4;
            Check("na bateria: o monitor não conta (total 0 na tomada) e o snapshot não traz monitor",
                snap4 is { Origin: PowerOrigin.Estimated, OnBattery: true, EstimatedMonitorWatts: null } && Near(snap4.TotalWatts, 0),
                snap4?.TotalWatts.ToString("0.0"));
            var rows4 = await repo4.GetRangeAsync(DateTime.Now.AddMinutes(-10), DateTime.Now.AddMinutes(10));
            Check("na bateria: nenhuma série do monitor no histórico",
                rows4.All(r => r.Source != EstimatedMonitor.SourceName), $"{rows4.Count} registros");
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
