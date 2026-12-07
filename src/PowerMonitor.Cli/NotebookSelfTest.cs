using PowerMonitor.Core.Billing;
using PowerMonitor.Core.Collection;
using PowerMonitor.Core.Diagnostics;
using PowerMonitor.Core.Estimation;
using PowerMonitor.Core.Models;
using PowerMonitor.Core.Settings;

/// <summary>
/// Autoteste do modo Notebook (Fase 3, Etapa B), sem hardware e sem Windows: tabela da tela, estimativa pelo
/// brilho, fórmula na tomada (com carga) e na bateria (parede 0, consumo interno continua), degradação parcial
/// sem brilho ou sem taxa, limites de eficiência, resolução do modo (auto/desktop/notebook), exclusão da bateria
/// nos cálculos de conta e separação tomada/bateria no agregador de amostras.
/// </summary>
internal static class NotebookSelfTest
{
    private static AppSettings Settings(
        string mode = "notebook", double chargerEff = 85, double? screenInches = 15.6,
        bool estimateScreen = true, bool excludeBattery = true, double? chargerW = null) =>
        new()
        {
            DeviceMode = mode,
            ChargerEfficiencyPercent = chargerEff,
            ScreenSizeInches = screenInches,
            EstimateScreenByBrightness = estimateScreen,
            ExcludeBatteryConsumption = excludeBattery,
            ChargerRatedW = chargerW
        };

    private static NotebookFacts Facts(
        bool? ac = true, double? charge = null, double? discharge = null, int? brightness = 100,
        bool battery = true, int? percent = null) =>
        new(ac, charge, discharge, brightness, battery, percent);

    private static ComputerFacts DiagFacts(int[]? chassis = null, bool battery = false) =>
        new(chassis ?? Array.Empty<int>(), battery, null, null, null, null, null,
            null, null, null, null, false, false, false, "");

    private static PowerReading Compute(AppSettings s, NotebookFacts? facts, double cpu = 10, double gpu = 5, double rest = 20) =>
        NotebookPowerCalculator.Compute(DateTime.Now, cpu, "sensor", gpu, "sensor", rest, s, facts);

    private static bool Near(double a, double b, double tol = 0.001) => Math.Abs(a - b) <= tol;

    public static int Run()
    {
        var failures = 0;
        void Check(string name, bool ok, string? detail = null)
        {
            if (!ok) failures++;
            Console.WriteLine($"{(ok ? "OK" : "FAIL")} {name} {detail ?? string.Empty}".TrimEnd());
        }

        var s = Settings();

        // ---------- tabela da tela ----------
        Check("tela: maxima por tamanho (13,3=6; 14=7; 15,6=9; 17,3=12; sem tamanho=9)",
            Near(NotebookPowerCalculator.ScreenMaxWatts(13.3), 6)
            && Near(NotebookPowerCalculator.ScreenMaxWatts(14), 7)
            && Near(NotebookPowerCalculator.ScreenMaxWatts(15.6), 9)
            && Near(NotebookPowerCalculator.ScreenMaxWatts(17.3), 12)
            && Near(NotebookPowerCalculator.ScreenMaxWatts(null), 9)
            && Near(NotebookPowerCalculator.ScreenMaxWatts(11), 6)
            && Near(NotebookPowerCalculator.ScreenMaxWatts(18), 12));
        Check("tela: pelo brilho (100%=max; 50%=67,5% do max; 0%=35% do max; sem brilho=null)",
            Near(NotebookPowerCalculator.EstimateScreenWatts(15.6, 100)!.Value, 9)
            && Near(NotebookPowerCalculator.EstimateScreenWatts(15.6, 50)!.Value, 6.075)
            && Near(NotebookPowerCalculator.EstimateScreenWatts(15.6, 0)!.Value, 3.15)
            && Near(NotebookPowerCalculator.EstimateScreenWatts(14, 100)!.Value, 7)
            && NotebookPowerCalculator.EstimateScreenWatts(15.6, null) is null);

        // ---------- na tomada, carregando ----------
        var charging = Compute(s, Facts(ac: true, charge: 10, brightness: 100, percent: 60));
        Check("na tomada carregando: parede=(CPU+GPU+resto+tela+carga)/eficiencia",
            Near(charging.Watts, 54 / 0.85) && !charging.OnBattery && !charging.IsPartial
            && Near(charging.InternalWatts!.Value, 44) && Near(charging.Breakdown!.ScreenW, 9) && charging.Breakdown!.ChargeW == 10
            && Near(charging.Breakdown!.LossW, 54 / 0.85 - 54),
            $"parede {charging.Watts:0.00} W, interno {charging.InternalWatts:0.0} W");
        var full = Compute(s, Facts(ac: true, charge: 0, brightness: 100, percent: 100));
        Check("na tomada com a bateria cheia: carga 0, sem parcial",
            Near(full.Watts, 44 / 0.85) && !full.IsPartial && full.Breakdown is { ChargeW: 0 });

        // ---------- na bateria ----------
        var onBattery = Compute(s, Facts(ac: false, discharge: 45.5, brightness: 100, percent: 55));
        Check("na bateria (fora da conta): parede 0, interno continua, sem parcial com descarga coerente com o DC",
            Near(onBattery.Watts, 0) && onBattery.OnBattery && Near(onBattery.InternalWatts!.Value, 44)
            && !onBattery.IsPartial && onBattery.Breakdown is { LossW: 0 } && Near(onBattery.Breakdown!.ScreenW, 9));
        var counted = Compute(Settings(excludeBattery: false), Facts(ac: false, discharge: 45.5, brightness: 100));
        Check("na bateria com a opcao de contar ligada: parede=DC/eficiencia, mas continua marcado como bateria",
            Near(counted.Watts, 44 / 0.85) && counted.OnBattery && Near(counted.InternalWatts!.Value, 44));

        // ---------- parcial: sem brilho, sem taxa, sem saber tomada/bateria ----------
        var noBrightness = Compute(s, Facts(ac: true, charge: 0, brightness: null));
        Check("sem brilho: tela fora do calculo, leitura parcial, sem inventar brilho",
            noBrightness.IsPartial && noBrightness.Breakdown is { ScreenW: 0 } && Near(noBrightness.Watts, 35 / 0.85));
        var noChargeRate = Compute(s, Facts(ac: true, charge: null, brightness: 100, percent: 40));
        Check("carregando sem taxa de carga: carga 0, leitura parcial",
            noChargeRate.IsPartial && noChargeRate.Breakdown is { ChargeW: 0 });
        var unknownAc = Compute(s, Facts(ac: null, brightness: 100));
        Check("tomada ou bateria nao informado: parcial, calcula como se estivesse na tomada",
            unknownAc.IsPartial && !unknownAc.OnBattery && Near(unknownAc.Watts, 44 / 0.85));
        var noDischarge = Compute(s, Facts(ac: false, discharge: null, brightness: 100));
        Check("na bateria sem taxa de descarga: parcial (sem referencia do consumo real)",
            noDischarge.IsPartial && Near(noDischarge.Watts, 0));

        // ---------- caso real: NOTEBOOK-TESTE (diagnostico de 04/12/2026, 16:16:40) ----------
        // Na bateria, 81%, descarregando a 45,5 W; brilho 100%; CPU 39,2 W estimada (sem sensor, por uso x TDP);
        // sem GPU dedicada nem integrada encontrada. Sobram 45,5 − 39,2 = 6,3 W para tela (100% de brilho) + resto.
        var notebook = Compute(s, Facts(ac: false, discharge: 45.5, brightness: 100, percent: 81), cpu: 39.2, gpu: 0, rest: 20);
        Check("NOTEBOOK-TESTE: DC estimado (39,2 CPU + 0 GPU + 20 resto + 9 tela) = 68,2 W, mas a descarga mede 45,5 W",
            Near(notebook.InternalWatts!.Value, 68.2) && Near(notebook.Watts, 0) && notebook.OnBattery,
            $"interno {notebook.InternalWatts:0.0} W, descarga 45,5 W");
        Check("NOTEBOOK-TESTE: a divergencia de 22,7 W marca a leitura como parcial (nao some a tela cheia sem checar)",
            notebook.IsPartial, "divergencia 22,7 W > tolerancia de 11,4 W");
        Check("NOTEBOOK-TESTE: resto real pela formula da Etapa C = 45,5 - 39,2 - 0 - 9 = -2,7 W (negativo: estimativa superestimada)",
            Near(NotebookPowerCalculator.RealRestWatts(45.5, 39.2, 0, 9), -2.7)
            && Near(NotebookPowerCalculator.RealRestWatts(45.5, 39.2, 0, 7), -0.7),
            "nem com tela de 14\" (7 W) o resto fecha: a CPU estimada de 39,2 W e a principal suspeita");
        Check("NOTEBOOK-TESTE: quando as estimativas fecham, o resto real bate com o resto usado (44 - 10 - 5 - 9 = 20)",
            Near(NotebookPowerCalculator.RealRestWatts(44, 10, 5, 9), 20));

        // ---------- tela desligada e eficiencia nos limites ----------
        var screenOff = Compute(Settings(estimateScreen: false), Facts(ac: true, charge: 0, brightness: null));
        Check("estimar tela desligado: tela 0 e sem parcial mesmo sem brilho",
            !screenOff.IsPartial && screenOff.Breakdown is { ScreenW: 0 } && Near(screenOff.Watts, 35 / 0.85));
        var eff50 = Compute(Settings(chargerEff: 50), Facts(ac: true, charge: 0, brightness: 100));
        var eff120 = Compute(Settings(chargerEff: 120), Facts(ac: true, charge: 0, brightness: 100));
        Check("eficiencia do carregador: 50% dobra a parede; acima de 100% trava em 100%",
            Near(eff50.Watts, 44 / 0.5) && Near(eff120.Watts, 44 / 1.0));

        // ---------- resolucao do modo ----------
        Check("modo: notebook e desktop valem a escolha; auto usa o diagnostico (portatil sim, desktop com nobreak nao)",
            NotebookPowerCalculator.IsNotebookMode(Settings("notebook"), null)
            && !NotebookPowerCalculator.IsNotebookMode(Settings("desktop"), DiagFacts(new[] { 10 }, true))
            && NotebookPowerCalculator.IsNotebookMode(Settings("auto"), DiagFacts(new[] { 10 }, true))
            && !NotebookPowerCalculator.IsNotebookMode(Settings("auto"), DiagFacts(new[] { 3 }, true))
            && NotebookPowerCalculator.IsNotebookMode(Settings("auto"), DiagFacts(null, true))
            && !NotebookPowerCalculator.IsNotebookMode(Settings("auto"), DiagFacts())
            && !NotebookPowerCalculator.IsNotebookMode(Settings("auto")) // sem fatos, auto vale desktop ate a primeira leitura
            && NotebookPowerCalculator.IsNotebookMode(Settings("AUTO"), DiagFacts(new[] { 31 }, true))
            && NotebookPowerCalculator.IsNotebookMode(Settings("invalido"), DiagFacts(new[] { 9 }, true)));
        Check("modo: normalizacao (maiuscula, espaco e valor desconhecido viram auto)",
            Settings("AUTO").NormalizedDeviceMode == "auto" && Settings(" notebook ").NormalizedDeviceMode == "notebook"
            && Settings("qualquer").NormalizedDeviceMode == "auto" && Settings().NormalizedDeviceMode == "notebook");
        Check("modo: padroes do AppSettings (auto, carregador 85%, tela ligada, bateria fora da conta)",
            new AppSettings().DeviceMode == "auto" && new AppSettings().ChargerEfficiencyPercent == 85
            && new AppSettings().EstimateScreenByBrightness && new AppSettings().ExcludeBatteryConsumption);

        // ---------- conta de luz: bateria fora ----------
        var acSample = new PowerSample(new DateTimeOffset(new DateTime(2026, 12, 4, 10, 0, 0)), 100, 3600, PowerOrigin.Estimated, "teste", TariffRsKwh: 2.0);
        var batSample = new PowerSample(new DateTimeOffset(new DateTime(2026, 12, 4, 11, 0, 0)), 0, 3600, PowerOrigin.Estimated, "teste",
            TariffRsKwh: 2.0, OnBattery: true, ScreenW: 9, InternalWatts: 40);
        var totals = UsageCalculator.Totals(new[] { acSample, batSample }, 2.0);
        Check("conta: intervalo na bateria nao soma kWh, custo, amostras nem dias; vai para BatteryKwh",
            Near(totals.TotalKwh, 0.1) && Near(totals.CostRs, 0.2) && totals.Samples == 1 && totals.DaysWithData == 1
            && Near(totals.BatteryKwh, 0.04), $"total {totals.TotalKwh:0.000} kWh, bateria {totals.BatteryKwh:0.000} kWh");
        var bat = UsageCalculator.Battery(new[] { acSample, batSample });
        Check("conta: Battery() soma so a energia interna da bateria",
            Near(bat.InternalKwh, 0.04) && Near(bat.RecordedSeconds, 3600) && bat.Samples == 1);
        var daily = UsageCalculator.Daily(new[] { acSample, batSample }, new DateTime(2026, 12, 4), 1, 2.0)[0];
        Check("conta: no dia, a bateria vai para BatteryKwh e nao marca o dia como estimado por ela",
            Near(daily.TotalKwh, 0.1) && Near(daily.BatteryKwh, 0.04) && daily.HasEstimated);
        var hourly = UsageCalculator.Hourly(new[] { acSample, batSample }, new DateTime(2026, 12, 4), 2.0);
        Check("conta: na hora da bateria nao entra kWh nem custo",
            Near(hourly[9].TotalKwh, 0.1) && Near(hourly[10].TotalKwh, 0) && Near(hourly[10].CostRs, 0),
            "a amostra das 10h cobre 9h-10h; a da bateria cobre 10h-11h");
        var bySource = UsageCalculator.BySource(new[] { acSample, batSample }, Array.Empty<PowerMonitor.Core.Plugs.PlugConfig>(), 2.0);
        Check("conta: por fonte, a bateria nao aparece como consumo do PC",
            bySource.Count == 1 && Near(bySource[0].Kwh, 0.1));

        // ---------- agregador: tomada e bateria nunca se misturam no mesmo registro ----------
        // maxGap de 3600 s: sem ele, cada intervalo seria limitado a 10 s e as médias de 60 s não fechariam.
        var agg = new SampleAggregator(3600);
        var t0 = new DateTime(2026, 12, 4, 10, 0, 0);
        agg.Add(new PowerReading(t0, 50, PowerOrigin.Estimated, new PowerBreakdown(10, "sensor", 5, "sensor", 20, 6, 9, 0), false, 44), "teste");
        agg.Add(new PowerReading(t0.AddSeconds(60), 50, PowerOrigin.Estimated, new PowerBreakdown(10, "sensor", 5, "sensor", 20, 6, 9, 0), false, 44), "teste");
        var closed = agg.Add(new PowerReading(t0.AddSeconds(120), 0, PowerOrigin.Estimated, new PowerBreakdown(10, "sensor", 5, "sensor", 20, 0, 9, 0), true, 44), "teste");
        Check("agregador: trocar para a bateria fecha o intervalo da tomada (50 W, sem flag)",
            closed is { Watts: 50, OnBattery: false, IntervalSeconds: 60 });
        agg.Add(new PowerReading(t0.AddSeconds(180), 0, PowerOrigin.Estimated, new PowerBreakdown(10, "sensor", 5, "sensor", 20, 0, 9, 0), true, 44), "teste");
        var batClosed = agg.Flush();
        Check("agregador: o intervalo da bateria sai com 0 W na tomada, 44 W internos e a tela",
            batClosed is { Watts: 0, OnBattery: true, IntervalSeconds: 60, ScreenW: 9 }
            && Near(batClosed!.InternalWatts!.Value, 44)
            && Near(batClosed.BatteryEnergyKwh, 44 * 60 / 3_600_000.0),
            batClosed is null ? "sem amostra" : $"0 W, interno {batClosed.InternalWatts:0.0} W, tela {batClosed.ScreenW:0.0} W");

        Console.WriteLine(failures == 0 ? "RESULTADO: TUDO OK" : $"RESULTADO: {failures} falha(s)");
        return failures == 0 ? 0 : 1;
    }
}
