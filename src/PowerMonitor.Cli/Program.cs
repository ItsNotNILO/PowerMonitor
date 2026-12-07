using System.Globalization;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using PowerMonitor.Core.Abstractions;
using PowerMonitor.Core.Billing;
using PowerMonitor.Core.Collection;
using PowerMonitor.Core.Data;
using PowerMonitor.Core.Estimation;
using PowerMonitor.Core.Plugs;
using PowerMonitor.Core.Settings;
using PowerMonitor.Data;
using PowerMonitor.Sensors;

Console.OutputEncoding = Encoding.UTF8;

// processo filho da sonda de sensores (veja HardwareProbe): testa um grupo, sai e não imprime nada
if (HardwareProbe.IsWorkerCall(args, out var probeKind)) Environment.Exit(HardwareProbe.RunWorker(probeKind));

// --hw-probe [--force]: mostra quais sensores estão ativos neste PC (--force refaz a sonda)
if (args.Length >= 1 && args[0] == "--hw-probe")
{
    if (args.Contains("--force")) HardwareProbe.ForgetCache();
    var probeResult = HardwareProbe.Get();
    Console.WriteLine(probeResult.Summary);
    foreach (var detail in probeResult.Details) Console.WriteLine("  " + detail);
    return;
}
PowerMonitor.Tapo.TapoSupport.Register(); // leitura das tomadas Tapo pela biblioteca KasaTapoClient

// ===== Comandos de autoteste (sem banco e sem hardware), usados pelo testar-tudo =====
// --selftest-cycle yyyy-MM-dd diaInicio diaFim
if (args.Contains("--selftest-cycle"))
{
    var ci0 = Array.IndexOf(args, "--selftest-cycle");
    var day0 = DateTime.ParseExact(args[ci0 + 1], "yyyy-MM-dd", CultureInfo.InvariantCulture);
    var per0 = BillingCycle.Current(day0, int.Parse(args[ci0 + 2]), int.Parse(args[ci0 + 3]));
    Console.WriteLine(FormattableString.Invariant(
        $"CYCLE {day0:yyyy-MM-dd} -> {per0.Start:yyyy-MM-dd}..{per0.EndInclusive:yyyy-MM-dd} ({per0.TotalDays} dias)"));
    return;
}

// --selftest-reading hoje ultimaLeitura proximaLeitura   (todas yyyy-MM-dd)
if (args.Contains("--selftest-reading"))
{
    var ri0 = Array.IndexOf(args, "--selftest-reading");
    var rToday = DateTime.ParseExact(args[ri0 + 1], "yyyy-MM-dd", CultureInfo.InvariantCulture);
    var rSettings = new AppSettings
    {
        LastReadingDate = DateTime.ParseExact(args[ri0 + 2], "yyyy-MM-dd", CultureInfo.InvariantCulture),
        NextReadingDate = DateTime.ParseExact(args[ri0 + 3], "yyyy-MM-dd", CultureInfo.InvariantCulture)
    };
    var rPer = BillingCycle.Current(rToday, rSettings);
    Console.WriteLine(FormattableString.Invariant(
        $"READ {rToday:yyyy-MM-dd} -> {rPer.Start:yyyy-MM-dd}..{rPer.EndInclusive:yyyy-MM-dd} ({rPer.TotalDays} dias) est={(rPer.EndIsEstimate ? 1 : 0)}"));
    return;
}

// --selftest-plug   (tomadas de mentira locais: leitura, descoberta, troca automática e separação estimado/medido)
if (args.Contains("--selftest-plug"))
{
    Environment.ExitCode = await PlugSelfTest.RunAsync();
    return;
}

// --selftest-recovery    (recuperação do histórico da tomada: horas faltantes, hora parcial, sem duplicar, ruído, estimativa do PC e respostas ruins)
// --selftest-history     (diagnóstico do histórico da tomada: pedidos, leitura das respostas, erros e a biblioteca Tapo)
// --tapo-history ["nome"] (pergunta à tomada Tapo o histórico de energia por hora, dia e mês e mostra o que ela devolveu; só leitura)
// --selftest-roles       (função de cada tomada: PC em tomada, PC estimado com outro aparelho, queda e troca de função)
// --selftest-multiplug   (várias tomadas de mentira: totais, falhas, estimativa de reserva e migração do banco)
if (args.Contains("--selftest-recovery"))
{
    Environment.ExitCode = await RecoverySelfTest.RunAsync();
    return;
}
if (args.Contains("--selftest-history"))
{
    Environment.ExitCode = await HistorySelfTest.RunAsync();
    return;
}
if (args.Contains("--selftest-roles"))
{
    Environment.ExitCode = await RolesSelfTest.RunAsync();
    return;
}
if (args.Contains("--selftest-multiplug"))
{
    Environment.ExitCode = await MultiPlugSelfTest.RunAsync();
    return;
}

// --selftest-sources     (fontes do painel: tomada fixada/oculta, situação do dia, abas que aparecem, filtro e ordem dos botões)
if (args.Contains("--selftest-sources"))
{
    Environment.ExitCode = await SourcesSelfTest.RunAsync();
    return;
}

// --selftest-diagnostic  (diagnóstico do computador: chassi, bateria, brilho, CPU e placa de vídeo; sem hardware)
if (args.Contains("--selftest-diagnostic"))
{
    Environment.ExitCode = DiagnosticSelfTest.Run();
    return;
}

// --selftest-notebook    (modo Notebook, Etapa B: tela, carga, bateria, modo auto/desktop/notebook e conta sem a bateria; sem hardware)
if (args.Contains("--selftest-notebook"))
{
    Environment.ExitCode = NotebookSelfTest.Run();
    return;
}

// --selftest-calibration (calibração do resto pela bateria, Etapa C: amostras válidas/inválidas, mediana, clamp, reset e persistência; sem hardware)
if (args.Contains("--selftest-calibration"))
{
    Environment.ExitCode = CalibrationSelfTest.Run();
    return;
}

// --selftest-billimport  (importação da conta de luz em PDF: parser EDP, detecção da distribuidora, leitura do texto e lembrete de fim de ciclo; sem hardware)
if (args.Contains("--selftest-billimport"))
{
    Environment.ExitCode = await BillImportSelfTest.RunAsync();
    return;
}

// --selftest-monitor     (monitor estimado, 13.8: sugestão por tamanho, faixa, pergunta, persistência, visões, motor e bateria; sem hardware)
if (args.Contains("--selftest-monitor"))
{
    Environment.ExitCode = await MonitorSelfTest.RunAsync();
    return;
}

// --selftest-flag tarifa icms pis cor [patamar]   (cor: green, yellow, red)
if (args.Contains("--selftest-flag"))
{
    var fi = Array.IndexOf(args, "--selftest-flag");
    var fs = new AppSettings
    {
        TariffRsKwh = Num(args[fi + 1]) ?? 0,
        IcmsPercent = Num(args[fi + 2]) ?? 0,
        PisCofinsPercent = Num(args[fi + 3]) ?? 0,
        ActiveFlag = args[fi + 4],
        RedFlagLevel = args.Length > fi + 5 && args[fi + 5] == "2" ? 2 : 1
    };
    Console.WriteLine(FormattableString.Invariant($"FLAG rate={fs.EffectiveRateRsKwh:0.0000} flag={fs.FlagInUseRsKwh:0.00000}"));
    return;
}

// --selftest-flagsim tarifa icms pis kwhProjetados [patamar]   (conta projetada em cada bandeira)
if (args.Contains("--selftest-flagsim"))
{
    var fsi = Array.IndexOf(args, "--selftest-flagsim");
    var simSettings = new AppSettings
    {
        TariffRsKwh = Num(args[fsi + 1]) ?? 0,
        IcmsPercent = Num(args[fsi + 2]) ?? 0,
        PisCofinsPercent = Num(args[fsi + 3]) ?? 0,
        RedFlagLevel = args.Length > fsi + 5 && args[fsi + 5] == "2" ? 2 : 1
    };
    var simRows = InsightMath.FlagSimulation(simSettings, Num(args[fsi + 4]) ?? 0);
    Console.WriteLine(simRows.Count == 0
        ? "FLAGSIM nenhuma"
        : "FLAGSIM " + string.Join(" ", simRows.Select(r => FormattableString.Invariant($"{r.Key}={r.RateRsKwh:0.0000}/{r.CostRs:0.00}"))));
    return;
}

// --selftest-prevcycle hoje ultimaLeitura proximaLeitura [inicioGuardado fimGuardado]   (todas yyyy-MM-dd)
if (args.Contains("--selftest-prevcycle"))
{
    var pci = Array.IndexOf(args, "--selftest-prevcycle");
    DateTime PcDay(int offset) => DateTime.ParseExact(args[pci + offset], "yyyy-MM-dd", CultureInfo.InvariantCulture);
    var prevSettings = new AppSettings
    {
        LastReadingDate = PcDay(2),
        NextReadingDate = PcDay(3),
        CycleHistory = args.Length > pci + 5 ? new[] { new CycleRange(PcDay(4), PcDay(5)) } : Array.Empty<CycleRange>()
    };
    var pcCurrent = BillingCycle.Current(PcDay(1), prevSettings);
    var pcPrevious = InsightMath.PreviousCycle(pcCurrent, prevSettings);
    Console.WriteLine(FormattableString.Invariant(
        $"PREV {pcPrevious.Start:yyyy-MM-dd}..{pcPrevious.EndInclusive:yyyy-MM-dd} ({pcPrevious.TotalDays} dias)"));
    return;
}

// --selftest-percent atual anterior   (variação percentual; sem base, "none")
if (args.Contains("--selftest-percent"))
{
    var pri = Array.IndexOf(args, "--selftest-percent");
    var pcChange = InsightMath.PercentChange(Num(args[pri + 1]) ?? 0, Num(args[pri + 2]) ?? 0);
    Console.WriteLine(pcChange is null ? "PCT none" : FormattableString.Invariant($"PCT {pcChange.Value:0.0}"));
    return;
}

// --selftest-psu potenciaNominal certificacao cargaDC
if (args.Contains("--selftest-psu"))
{
    var pi0 = Array.IndexOf(args, "--selftest-psu");
    var rated0 = Num(args[pi0 + 1]) ?? 0;
    var dc0 = Num(args[pi0 + 3]) ?? 0;
    var eff0 = PsuCurve.Efficiency(dc0, new PsuProfile(rated0, args[pi0 + 2]));
    Console.WriteLine(FormattableString.Invariant($"PSU eff={eff0 * 100:0.0}"));
    return;
}

// ===== Comandos que só usam o banco =====
// --history [n] [--db caminho]
if (args.Contains("--history"))
{
    var nRows = int.TryParse(Arg(args, "--history"), out var nv) ? Math.Clamp(nv, 1, 200) : 10;
    var histRepo = new SqlitePowerRepository(Arg(args, "--db"));
    await histRepo.InitializeAsync();
    Console.WriteLine($"Banco: {histRepo.DbPath}");

    var rows = await histRepo.GetLastAsync(nRows);
    Console.WriteLine(rows.Count == 0 ? "Nenhum registro ainda." : $"\nÚltimos {rows.Count} registros:");
    foreach (var row in rows)
    {
        var tar = row.TariffRsKwh is { } tv ? $"  tarifa {tv:0.0000}" : "";
        Console.WriteLine($"  {row.Timestamp:dd/MM HH:mm:ss}  {row.Watts,7:0.0} W  {row.IntervalSeconds,5:0} s  {row.EnergyKwh,8:0.00000} kWh  [{row.Origin}]{tar}");
    }

    var today = DateTime.Today;
    var en = await histRepo.GetEnergyAsync(today, today.AddDays(1));
    Console.WriteLine($"\nHoje: estimado {en.EstimatedKwh:0.0000} kWh | medido {en.MeasuredKwh:0.0000} kWh ({en.Samples} registros)");
    return;
}

// --dbstats [--db caminho]: resumo do histórico por série (usado pelo relatório do teste geral)
if (args.Contains("--dbstats"))
{
    var statsRepo = new SqlitePowerRepository(Arg(args, "--db"));
    await statsRepo.InitializeAsync();
    var stats = await statsRepo.GetStatsAsync();
    Console.WriteLine(FormattableString.Invariant($"TOTAL|{stats.TotalRows}|invalidos={stats.InvalidRows}"));
    foreach (var item in stats.Series)
    {
        Console.WriteLine(FormattableString.Invariant(
            $"SERIE|{item.Series}|{item.Origin}|linhas={item.Rows}|de={item.First:yyyy-MM-dd HH:mm:ss}|ate={item.Last:yyyy-MM-dd HH:mm:ss}|kWh={item.Kwh:0.0000}|maxW={item.MaxWatts:0.0}|intervalo={item.MinIntervalSeconds:0}-{item.MaxIntervalSeconds:0}s"));
    }
    return;
}

// --config
if (args.Contains("--config"))
{
    var cfgRepo = new SqlitePowerRepository(Arg(args, "--db"));
    await cfgRepo.InitializeAsync();
    PrintConfig(await cfgRepo.LoadAsync());
    return;
}

// --set tariff 0,85 | flag 0,02 | tax 9 | cycle 12 11 | eff 85 | psu 650 bronze | psu off
if (args.Contains("--set"))
{
    var setIdx = Array.IndexOf(args, "--set");
    var setKey = setIdx + 1 < args.Length ? args[setIdx + 1].ToLowerInvariant() : "";
    var setVals = args.Skip(setIdx + 2).TakeWhile(a => !a.StartsWith("--")).ToArray();
    var setRepo = new SqlitePowerRepository(Arg(args, "--db"));
    await setRepo.InitializeAsync();
    var current = await setRepo.LoadAsync();
    AppSettings? updated = null;
    var usage = "";

    switch (setKey)
    {
        case "tariff":
            usage = "--set tariff 0,85   (valor do kWh em R$)";
            if (setVals.Length == 1 && Num(setVals[0]) is { } vTariff && vTariff >= 0)
                updated = current with { TariffRsKwh = vTariff, RateIncludesAll = false };
            break;
        case "flag":
            usage = "--set flag 0,02   (adicional da bandeira em R$/kWh)";
            if (setVals.Length == 1 && Num(setVals[0]) is { } vFlag && vFlag >= 0)
                updated = current with { FlagSurchargeRsKwh = vFlag, ActiveFlag = null, RateIncludesAll = false };
            break;
        case "icms":
            usage = "--set icms 18   (ICMS em %, de 0 a 90)";
            if (setVals.Length == 1 && Num(setVals[0]) is { } vIcms && vIcms is >= 0 and < 90)
                updated = current with { IcmsPercent = vIcms, RateIncludesAll = false };
            break;
        case "piscofins":
            usage = "--set piscofins 5,95   (PIS + COFINS somados, em %, de 0 a 30)";
            if (setVals.Length == 1 && Num(setVals[0]) is { } vPis && vPis is >= 0 and <= 30)
                updated = current with { PisCofinsPercent = vPis, RateIncludesAll = false };
            break;
        case "rate":
            usage = "--set rate 1,02   (valor final do kWh com tudo incluso, em R$; zera bandeira, ICMS e PIS/COFINS)";
            if (setVals.Length == 1 && Num(setVals[0]) is { } vRate && vRate >= 0)
                updated = current with { TariffRsKwh = vRate, FlagSurchargeRsKwh = 0, IcmsPercent = 0, PisCofinsPercent = 0, RateIncludesAll = true };
            break;
        case "reading":
            usage = "--set reading 20/10/2026 17/11/2026   (leitura atual e próxima leitura prevista, como na conta)   ou   --set reading off";
            if (setVals.Length == 1 && setVals[0].Equals("off", StringComparison.OrdinalIgnoreCase))
                updated = current with { LastReadingDate = null, NextReadingDate = null };
            else if (setVals.Length == 2 && ParseDate(setVals[0]) is { } rLast && ParseDate(setVals[1]) is { } rNext && rNext > rLast)
                updated = current with { LastReadingDate = rLast, NextReadingDate = rNext };
            break;
        case "eff":
            usage = "--set eff 85   (eficiência fixa da fonte em %, de 50 a 100)";
            if (setVals.Length == 1 && Num(setVals[0]) is { } vEff && vEff is >= 50 and <= 100)
                updated = current with { FixedEfficiencyPercent = vEff };
            break;
        case "cycle":
            usage = "--set cycle 12 11   (dia de início e dia de fim, de 1 a 31)";
            if (setVals.Length == 2 && int.TryParse(setVals[0], out var cStart) && int.TryParse(setVals[1], out var cEnd)
                && cStart is >= 1 and <= 31 && cEnd is >= 1 and <= 31)
                updated = current with { CycleStartDay = cStart, CycleEndDay = cEnd };
            break;
        case "psu":
            usage = "--set psu 650 bronze   (certificações: " + string.Join(", ", PsuCurve.Names) + ")   ou   --set psu off";
            if (setVals.Length == 1 && setVals[0].Equals("off", StringComparison.OrdinalIgnoreCase))
                updated = current with { PsuRatedW = null, PsuCertification = null };
            else if (setVals.Length == 2 && Num(setVals[0]) is { } vWatts && vWatts > 0 && PsuCurve.IsKnown(setVals[1]))
                updated = current with { PsuRatedW = vWatts, PsuCertification = setVals[1].ToLowerInvariant() };
            break;
        case "modo":
            usage = "--set modo auto   |   --set modo desktop   |   --set modo notebook   (Etapa B: auto sugere pelo diagnóstico)";
            if (setVals.Length == 1 && setVals[0].ToLowerInvariant() is "auto" or "desktop" or "notebook")
                updated = current with { DeviceMode = setVals[0].ToLowerInvariant() };
            break;
        case "carregador":
            usage = "--set carregador 85   (eficiência do carregador em %, de 50 a 100; só vale no modo Notebook)";
            if (setVals.Length == 1 && Num(setVals[0]) is { } vChargerEff && vChargerEff is >= 50 and <= 100)
                updated = current with { ChargerEfficiencyPercent = vChargerEff };
            break;
        case "carregador-w":
            usage = "--set carregador-w 65   (potência do carregador em W; só informação)   ou   --set carregador-w off";
            if (setVals.Length == 1 && setVals[0].Equals("off", StringComparison.OrdinalIgnoreCase))
                updated = current with { ChargerRatedW = null };
            else if (setVals.Length == 1 && Num(setVals[0]) is { } vChargerW && vChargerW > 0)
                updated = current with { ChargerRatedW = vChargerW };
            break;
        case "tela":
            usage = "--set tela 15,6   (tamanho da tela em polegadas, de 10 a 19)   ou   --set tela off   (usa 15,6\")";
            if (setVals.Length == 1 && setVals[0].Equals("off", StringComparison.OrdinalIgnoreCase))
                updated = current with { ScreenSizeInches = null };
            else if (setVals.Length == 1 && Num(setVals[0]) is { } vScreen && vScreen is >= 10 and <= 19)
                updated = current with { ScreenSizeInches = vScreen };
            break;
        case "tela-brilho":
            usage = "--set tela-brilho on   |   --set tela-brilho off   (estimar a tela pelo brilho)";
            if (setVals.Length == 1 && setVals[0].ToLowerInvariant() is "on" or "off")
                updated = current with { EstimateScreenByBrightness = setVals[0].Equals("on", StringComparison.OrdinalIgnoreCase) };
            break;
        case "bateria":
            usage = "--set bateria fora   (na bateria, não conta na conta de luz)   |   --set bateria conta   (conta o consumo interno)";
            if (setVals.Length == 1 && setVals[0].Equals("fora", StringComparison.OrdinalIgnoreCase))
                updated = current with { ExcludeBatteryConsumption = true };
            else if (setVals.Length == 1 && setVals[0].Equals("conta", StringComparison.OrdinalIgnoreCase))
                updated = current with { ExcludeBatteryConsumption = false };
            break;
        case "bandeira":
            usage = "--set bandeira verde   |   --set bandeira amarela   |   --set bandeira vermelha 1   |   --set bandeira vermelha 2";
            if (setVals.Length == 1 && setVals[0].Equals("verde", StringComparison.OrdinalIgnoreCase))
                updated = current with { ActiveFlag = "green", RateIncludesAll = false };
            else if (setVals.Length == 1 && setVals[0].Equals("amarela", StringComparison.OrdinalIgnoreCase))
                updated = current with { ActiveFlag = "yellow", RateIncludesAll = false };
            else if (setVals.Length == 2 && setVals[0].Equals("vermelha", StringComparison.OrdinalIgnoreCase) && (setVals[1] == "1" || setVals[1] == "2"))
                updated = current with { ActiveFlag = "red", RedFlagLevel = setVals[1] == "2" ? 2 : 1, RateIncludesAll = false };
            break;
        case "bandeira-valor":
            usage = "--set bandeira-valor amarela 0,01885   |   vermelha1 0,04463   |   vermelha2 0,07877   (R$/kWh, sem tributos)";
            if (setVals.Length == 2 && Num(setVals[1]) is { } vBand && vBand is >= 0 and <= 1)
            {
                var which = setVals[0].ToLowerInvariant();
                if (which == "amarela") updated = current with { YellowFlagRsKwh = vBand };
                else if (which == "vermelha1") updated = current with { RedFlag1RsKwh = vBand };
                else if (which == "vermelha2") updated = current with { RedFlag2RsKwh = vBand };
            }
            break;
        case "plug":
            usage = "--set plug shelly 192.168.1.50   |   --set plug tasmota 192.168.1.51   |   --set plug ha http://192.168.1.10:8123 TOKEN sensor.pc_potencia   |   --set plug off   (adiciona uma tomada; para dar nome use plug-add)";
            if (setVals.Length == 1 && setVals[0].Equals("off", StringComparison.OrdinalIgnoreCase))
                updated = current with { Plugs = Array.Empty<PlugConfig>() };
            else if (ParsePlug($"Tomada {current.Plugs.Count + 1}", setVals) is { } newPlug)
                updated = current with { Plugs = current.Plugs.Append(newPlug).ToList() };
            break;
        case "plug-add":
            usage = "--set plug-add \"Computador\" shelly 192.168.1.50   |   --set plug-add \"Monitor\" ha http://192.168.1.10:8123 TOKEN sensor.monitor_potencia";
            if (setVals.Length >= 3 && ParsePlug(setVals[0], setVals[1..]) is { } namedPlug
                && !current.Plugs.Any(p => p.Name.Equals(namedPlug.Name, StringComparison.OrdinalIgnoreCase)))
                updated = current with { Plugs = current.Plugs.Append(namedPlug).ToList() };
            break;
        case "plug-role":
            usage = "--set plug-role \"Monitor\" outro   |   --set plug-role \"Computador\" pc   (pc = Mede o PC, outro = Outro aparelho)";
            if (setVals.Length == 2 && setVals[1].ToLowerInvariant() is "pc" or "outro" or "other"
                && current.Plugs.Any(p => p.Name.Equals(setVals[0], StringComparison.OrdinalIgnoreCase)))
            {
                var newRole = setVals[1].Equals("pc", StringComparison.OrdinalIgnoreCase) ? PlugRoles.Pc : PlugRoles.Other;
                updated = current with
                {
                    Plugs = current.Plugs.Select(p => p.Name.Equals(setVals[0], StringComparison.OrdinalIgnoreCase) ? p with { Role = newRole } : p).ToList()
                };
            }
            break;
        case "plug-remove":
            usage = "--set plug-remove \"Monitor\"";
            if (setVals.Length == 1 && current.Plugs.Any(p => p.Name.Equals(setVals[0], StringComparison.OrdinalIgnoreCase)))
                updated = current with { Plugs = current.Plugs.Where(p => !p.Name.Equals(setVals[0], StringComparison.OrdinalIgnoreCase)).ToList() };
            break;
        default:
            usage = "chaves: tariff, flag, bandeira, bandeira-valor, icms, piscofins, rate, eff, cycle, reading, psu, plug, plug-add, plug-role, plug-remove, modo, carregador, carregador-w, tela, tela-brilho, bateria";
            break;
    }

    if (updated is null)
    {
        Console.WriteLine($"Valor inválido ou chave desconhecida. Uso: {usage}");
        return;
    }
    await setRepo.SaveAsync(updated);
    Console.WriteLine("Configuração salva.");
    PrintConfig(updated);
    return;
}

// --report [--raw] [--db caminho]
if (args.Contains("--report"))
{
    var repRepo = new SqlitePowerRepository(Arg(args, "--db"));
    await repRepo.InitializeAsync();
    var repCfg = await repRepo.LoadAsync();
    var now = DateTime.Now;
    var period = BillingCycle.Current(now, repCfg);
    var rate = repCfg.EffectiveRateRsKwh;

    var monthSamples = await repRepo.GetRangeAsync(period.Start, period.EndExclusive);
    var daySamples = await repRepo.GetRangeAsync(now.Date, now.Date.AddDays(1));
    var dayTot = UsageCalculator.Totals(daySamples, rate);
    var monthTot = UsageCalculator.Totals(monthSamples, rate);
    var hours = UsageCalculator.Hourly(daySamples, now.Date, rate);
    var thisHour = hours[now.Hour];

    Console.WriteLine($"Período: {period.Start:dd/MM/yyyy} a {period.EndInclusive:dd/MM/yyyy} (dia {period.DayNumber(now)} de {period.TotalDays}){(period.EndIsEstimate ? " [fim estimado: atualize com --set reading]" : "")}");
    Console.WriteLine(rate > 0
        ? $"Valor do kWh usado: R$ {rate:0.0000}"
        : "ATENÇÃO: valor do kWh não definido, os custos aparecem zerados. Use: --set tariff 0,85");
    Console.WriteLine($"Fonte: {PsuText(repCfg)}");
    Console.WriteLine();
    Console.WriteLine($"Esta hora ({now.Hour:00}h): {thisHour.TotalKwh:0.00000} kWh | {Money(thisHour.CostRs)}");
    Console.WriteLine($"Hoje: {dayTot.TotalKwh:0.0000} kWh | {Money(dayTot.CostRs)}");
    Console.WriteLine($"Mês:  {monthTot.TotalKwh:0.000} kWh | {Money(monthTot.CostRs)}");
    if (monthTot.MeasuredKwh > 0)
        Console.WriteLine($"      (estimado {monthTot.EstimatedKwh:0.000} kWh | medido {monthTot.MeasuredKwh:0.000} kWh)");

    double projKwh = 0, projCost = 0;
    if (monthTot.DaysWithData > 0)
    {
        projKwh = monthTot.TotalKwh / monthTot.DaysWithData * period.TotalDays;
        projCost = monthTot.CostRs / monthTot.DaysWithData * period.TotalDays;
        Console.WriteLine($"Projeção do período: {projKwh:0.0} kWh | {Money(projCost)}  (aproximada, com base em {monthTot.DaysWithData} dia(s) com dados)");
    }

    Console.WriteLine("\nConsumo por hora, hoje (Wh):");
    var maxWh = Math.Max(1, hours.Max(h => h.TotalKwh) * 1000);
    for (var h = 0; h <= now.Hour; h++)
    {
        var wh = hours[h].TotalKwh * 1000;
        Console.WriteLine($"  {h:00}h {new string('#', (int)Math.Round(wh / maxWh * 30)),-30} {wh,7:0.0} Wh  {Money(hours[h].CostRs)}");
    }

    if (args.Contains("--raw"))
    {
        Console.WriteLine(FormattableString.Invariant(
            $"RAW|period_start={period.Start:yyyy-MM-dd}|period_end={period.EndInclusive:yyyy-MM-dd}|rate={rate:R}|day_kwh={dayTot.TotalKwh:R}|day_cost={dayTot.CostRs:R}|month_kwh={monthTot.TotalKwh:R}|month_cost={monthTot.CostRs:R}|days_with_data={monthTot.DaysWithData}"));
    }
    return;
}

// --detect-plugs: procura tomadas Shelly e Tasmota na rede local
if (args.Contains("--detect-plugs"))
{
    Console.WriteLine("Procurando tomadas Shelly e Tasmota na rede (pode levar até 20 segundos)...");
    var plugsFound = await PlugDiscovery.ScanAsync();
    Console.WriteLine(plugsFound.Count == 0
        ? "Nenhuma tomada encontrada. Confira se ela está no mesmo Wi-Fi do PC e use --set plug shelly <IP> se souber o endereço."
        : $"Encontradas: {plugsFound.Count}");
    foreach (var found in plugsFound) Console.WriteLine($"  {found.Type,-8} {found.Host,-18} {found.Description}");
    return;
}

// --plug-read: lê cada tomada cadastrada 3 vezes
if (args.Contains("--plug-read"))
{
    var plugRepo = new SqlitePowerRepository(Arg(args, "--db"));
    await plugRepo.InitializeAsync();
    var plugList = (await plugRepo.LoadAsync()).Plugs;
    if (plugList.Count == 0)
    {
        Console.WriteLine("Nenhuma tomada configurada. Use: --set plug-add \"Computador\" shelly 192.168.1.50");
        return;
    }
    foreach (var plugCfg in plugList)
    {
        var plugSrc = PlugFactory.Create(plugCfg);
        if (plugSrc is null)
        {
            Console.WriteLine($"{plugCfg.Name}: configuração incompleta.");
            continue;
        }
        for (var n = 0; n < 3; n++)
        {
            var rd = await plugSrc.ReadAsync();
            Console.WriteLine(rd is null ? $"{plugCfg.Name}: sem resposta da tomada." : $"{plugCfg.Name}: {rd.Watts:0.0} W (medido)");
            await Task.Delay(1000);
        }
    }
    return;
}

// --tapo-history ["nome"]: pergunta à tomada Tapo o histórico de energia (por hora, dia e mês) e mostra o que ela devolveu
if (args.Contains("--tapo-history"))
{
    var histRepo = new SqlitePowerRepository(Arg(args, "--db"));
    await histRepo.InitializeAsync();
    var histPlugs = (await histRepo.LoadAsync()).Plugs.Where(p => p.Type == "tapo").ToList();
    var histIndex = Array.IndexOf(args, "--tapo-history");
    var histName = histIndex + 1 < args.Length && !args[histIndex + 1].StartsWith("--", StringComparison.Ordinal) ? args[histIndex + 1] : null;
    var histPlug = histName is null ? histPlugs.FirstOrDefault() : histPlugs.FirstOrDefault(p => p.Name.Equals(histName, StringComparison.OrdinalIgnoreCase));
    if (histPlug is null)
    {
        Console.WriteLine(histPlugs.Count == 0
            ? "Nenhuma tomada Tapo cadastrada. O histórico só existe nas Tapo P110/P115."
            : "Tomada Tapo não encontrada. Cadastradas: " + string.Join(", ", histPlugs.Select(p => p.Name)));
        Environment.ExitCode = 1;
        return;
    }
    var histSource = PlugFactory.Create(histPlug);
    if (histSource is not IRawQuerySource histQuery)
    {
        Console.WriteLine($"{histPlug.Name}: configuração incompleta (falta o e-mail ou a senha da conta TP-Link).");
        Environment.ExitCode = 1;
        return;
    }
    Console.WriteLine($"Consultando a tomada \"{histPlug.Name}\" ({histPlug.Host})... pode levar alguns segundos.");
    try
    {
        Console.WriteLine(await PlugHistoryDiagnostic.RunAsync(histQuery, DateTimeOffset.Now));
    }
    finally
    {
        (histSource as IDisposable)?.Dispose();
    }
    return;
}

// ===== Daqui para baixo: tabela de CPUs e varredura do hardware =====
var table = CpuTdpTable.LoadFromDirectory(Path.Combine(AppContext.BaseDirectory, "data"));
Console.WriteLine($"Tabela interna de CPUs: {table.Count} modelos carregados.");
if (table.Count == 0)
{
    Console.WriteLine("AVISO: nenhum arquivo cpus_*.json encontrado na pasta 'data' ao lado do executável.");
}

// --cpu "AMD Ryzen 5 5600 6-Core Processor": testa a tabela sem varrer o hardware
if (args.Length >= 2 && args[0] == "--cpu")
{
    var e = table.Find(args[1]);
    Console.WriteLine($"Chave normalizada: '{CpuTdpTable.Normalize(args[1])}'");
    Console.WriteLine(e is null ? "Não encontrada." : $"{e.Nome} ({e.Familia}): TDP {e.Tdp:0.#} W");
    return;
}

var isAdmin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
if (!isAdmin)
{
    Console.WriteLine("AVISO: fora do modo administrador a varredura funciona, mas a leitura de potência (etapa 2) não.");
}

var inv = new HardwareScanner(table).Scan();
Console.WriteLine("\n" + HardwareProbe.Get().Summary);

Console.WriteLine($"\nVarredura de {inv.ScannedAt:dd/MM/yyyy HH:mm:ss}");

Console.WriteLine("\n[CPU]");
Console.WriteLine($"  {inv.Cpu.Name}");
Console.WriteLine($"  {inv.Cpu.Cores} núcleos / {inv.Cpu.Threads} threads");
Console.WriteLine(inv.Cpu.TdpWatts is { } w
    ? $"  TDP: {w:0.#} W (fonte: {inv.Cpu.TdpSource})"
    : "  TDP: não encontrado na tabela interna");

Console.WriteLine("\n[GPU]");
if (inv.Gpus.Count == 0) Console.WriteLine("  Nenhuma GPU detectada.");
foreach (var g in inv.Gpus)
{
    var vram = g.VramMb is { } v ? $", {v / 1024:0.#} GB de VRAM" : "";
    Console.WriteLine($"  {g.Name} ({g.Vendor}, {g.Kind}{vram})");
}

Console.WriteLine("\n[Placa-mãe]");
Console.WriteLine($"  {inv.Board.Manufacturer} {inv.Board.Model}".TrimEnd());
Console.WriteLine($"  Ventoinhas lidas pela placa: {inv.Board.FanCount}");

Console.WriteLine("\n[RAM]");
Console.WriteLine($"  {inv.Ram.ModuleCount} pente(s), {inv.Ram.TotalGb:0.#} GB no total, {inv.Ram.Type}");
foreach (var m in inv.Ram.Modules)
{
    var speed = m.SpeedMhz is { } s ? $" @ {s} MHz" : "";
    Console.WriteLine($"  - {m.CapacityGb:0.#} GB {m.Type}{speed} {m.Manufacturer} {m.PartNumber}".TrimEnd());
}

Console.WriteLine("\n[Discos]");
if (inv.Disks.Count == 0) Console.WriteLine("  Nenhum disco detectado.");
foreach (var d in inv.Disks)
{
    Console.WriteLine($"  {d.Model}: {d.Kind}, {d.SizeGb:0} GB");
}

if (args.Contains("--json"))
{
    Console.WriteLine("\n[JSON]");
    Console.WriteLine(JsonSerializer.Serialize(inv, new JsonSerializerOptions { WriteIndented = true }));
}

// ---------- Leitura contínua de watts ----------
// Uso:  --watch [segundos 1 a 5]  [--eff 85]
if (args.Contains("--watch"))
{
    var secs = Num(Arg(args, "--watch")) is { } sv ? Math.Clamp(sv, 1, 5) : 2;

    var watchRepo = new SqlitePowerRepository(Arg(args, "--db"));
    await watchRepo.InitializeAsync();
    var watchCfg = await watchRepo.LoadAsync();
    var effPct = Num(Arg(args, "--eff")) ?? watchCfg.FixedEfficiencyPercent;

    var cfg = new EstimationConfig();
    var rest = RestEstimator.Estimate(inv, cfg);
    Console.WriteLine("\n[Estimativa do resto]");
    Console.WriteLine($"  placa {rest.BoardW:0.#} + RAM {rest.RamW:0.#} + discos {rest.DisksW:0.#} + ventoinhas {rest.FansW:0.#} + fixo {rest.FixedW:0.#} = {rest.TotalW:0.#} W");
    Console.WriteLine($"  Fonte: {PsuText(watchCfg)}   |   Intervalo: {secs:0.#} s   |   Ctrl+C para sair");
    Console.WriteLine("  ESTIMATIVA POR SOFTWARE: valor aproximado. Só a tomada inteligente dá o valor exato.\n");

    using var cts = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

    using var source = new SoftwarePowerSource(inv, cfg, effPct / 100.0) { Psu = watchCfg.Psu };
    Console.WriteLine("Hora      CPU(W)  GPU(W)  Resto(W)  Perdas(W)  TOMADA(W)  Efic.   fontes");

    while (!cts.IsCancellationRequested)
    {
        try
        {
            var r = await source.ReadAsync(cts.Token);
            if (r?.Breakdown is { } b)
            {
                var effUsed = (b.CpuW + b.GpuW + b.RestW) / r.Watts * 100;
                Console.WriteLine($"{r.Timestamp:HH:mm:ss}  {b.CpuW,6:0.0}  {b.GpuW,6:0.0}  {b.RestW,8:0.0}  {b.LossW,9:0.0}  {r.Watts,9:0.0}  {effUsed,4:0}%   CPU: {b.CpuSource} | GPU: {b.GpuSource}");
            }
            await Task.Delay(TimeSpan.FromSeconds(secs), cts.Token);
        }
        catch (OperationCanceledException) { }
    }
    Console.WriteLine("\nEncerrado.");
}

// ---------- Coletor que grava no banco ----------
// Uso:  --collect [--read 2] [--save 60] [--eff 85] [--duration segundos] [--db caminho]
if (args.Contains("--collect"))
{
    var readSecs = Num(Arg(args, "--read")) is { } rv ? Math.Clamp(rv, 1, 5) : 2;
    var saveSecs = Num(Arg(args, "--save")) is { } sv2 ? Math.Clamp(sv2, 5, 600) : 60;

    var collRepo = new SqlitePowerRepository(Arg(args, "--db"));
    await collRepo.InitializeAsync();
    var collCfg = await collRepo.LoadAsync();
    var collEff = Num(Arg(args, "--eff")) ?? collCfg.FixedEfficiencyPercent;

    using var collCts = new CancellationTokenSource();
    Console.CancelKeyPress += (_, ce) => { ce.Cancel = true; collCts.Cancel(); };

    using var collSource = new SoftwarePowerSource(inv, new EstimationConfig(), collEff / 100.0) { Psu = collCfg.Psu };
    var collector = new MeasurementEngine(
        collSource, collRepo, TimeSpan.FromSeconds(readSecs), TimeSpan.FromSeconds(saveSecs),
        () => collCfg.Plugs, () => collCfg.EffectiveRateRsKwh);
    collector.Saved += smp => Console.WriteLine(
        $"{smp.Timestamp:HH:mm:ss}  gravado: média {smp.Watts,6:0.0} W em {smp.IntervalSeconds,4:0} s  [{smp.Origin}]{(smp.PlugName is { } pn ? "  " + pn : "")}");
    collector.Error += exc => Console.WriteLine($"ERRO: {exc.Message}");

    Console.WriteLine($"\nColetando: lê a cada {readSecs:0.#} s e grava a média a cada {saveSecs:0.#} s.");
    Console.WriteLine($"Banco: {collRepo.DbPath}");
    Console.WriteLine($"Fonte: {PsuText(collCfg)}");
    Console.WriteLine(collCfg.EffectiveRateRsKwh > 0
        ? $"Valor do kWh gravado em cada registro: R$ {collCfg.EffectiveRateRsKwh:0.0000}"
        : "Valor do kWh não definido (use --set tariff 0,85); os registros ficam sem tarifa.");
    Console.WriteLine("Ctrl+C para encerrar (o que estiver pendente é gravado antes de sair).\n");

    if (Num(Arg(args, "--duration")) is { } durSecs && durSecs > 0)
    {
        collCts.CancelAfter(TimeSpan.FromSeconds(durSecs)); // encerra sozinho (usado pelos testes automáticos)
    }

    await collector.RunAsync(collCts.Token);
    Console.WriteLine("\nEncerrado.");
}

// ---------- Funções auxiliares ----------
static string? Arg(string[] a, string name)
{
    var i = Array.IndexOf(a, name);
    return i >= 0 && i + 1 < a.Length ? a[i + 1] : null;
}

static double? Num(string? text) =>
    text is not null && double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
        ? n : null;

static DateTime? ParseDate(string text) =>
    DateTime.TryParseExact(text, new[] { "yyyy-MM-dd", "dd/MM/yyyy" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
        ? d.Date : null;

static string Money(double v) => v >= 0.01 || v == 0 ? $"R$ {v:0.00}" : $"R$ {v:0.0000}";

static string FlagText(AppSettings s) => s.ActiveFlag switch
{
    "green" => "verde",
    "yellow" => "amarela",
    "red" => s.RedFlagLevel == 2 ? "vermelha patamar 2" : "vermelha patamar 1",
    _ => "manual"
};

static string PlugText(AppSettings s) =>
    s.Plugs.Count == 0
        ? "estimada pelo PC (sem tomada inteligente)"
        : $"{s.Plugs.Count} tomada(s): " + string.Join(", ", s.Plugs.Select(p => p.MeasuresPc ? $"{p.Name} ({p.TypeLabel})" : $"{p.Name} ({p.TypeLabel}, {p.RoleLabel})"))
          + (s.Plugs.Any(p => p.MeasuresPc) ? " (valor medido)" : " (outros aparelhos medidos; o PC continua estimado)");

static PlugConfig? ParsePlug(string name, string[] v)
{
    if (v.Length == 2 && (v[0].Equals("shelly", StringComparison.OrdinalIgnoreCase) || v[0].Equals("tasmota", StringComparison.OrdinalIgnoreCase)))
        return PlugConfig.Create(name, v[0], v[1]);
    if (v.Length == 4 && v[0].Equals("ha", StringComparison.OrdinalIgnoreCase))
        return PlugConfig.Create(name, "homeassistant", v[1], v[2], v[3]);
    return null;
}

static string PsuText(AppSettings s) => s.Psu is { } p
    ? $"{p.RatedW:0} W, {p.Certification} (curva de eficiência estimada)"
    : $"eficiência fixa de {s.FixedEfficiencyPercent:0.#}%";

static void PrintConfig(AppSettings s)
{
    var per = BillingCycle.Current(DateTime.Now, s);
    var ciclo = s.LastReadingDate is { } lastR && s.NextReadingDate is { } nextR
        ? $"por datas de leitura (última {lastR:dd/MM/yyyy}, próxima {nextR:dd/MM/yyyy})"
        : $"dia {s.CycleStartDay} ao dia {s.CycleEndDay}";
    Console.WriteLine("\nConfigurações atuais:");
    Console.WriteLine($"  Valor do kWh (sem tributos): R$ {s.TariffRsKwh:0.0000} | bandeira {FlagText(s)}: R$ {s.FlagInUseRsKwh:0.0000} | ICMS: {s.IcmsPercent:0.##} % | PIS/COFINS: {s.PisCofinsPercent:0.##} %");
    Console.WriteLine($"  Valor final usado nos cálculos: R$ {s.EffectiveRateRsKwh:0.0000} por kWh");
    Console.WriteLine($"  Ciclo do mês: {ciclo} | período atual: {per.Start:dd/MM/yyyy} a {per.EndInclusive:dd/MM/yyyy}{(per.EndIsEstimate ? " (fim estimado)" : "")}");
    Console.WriteLine($"  Fonte: {PsuText(s)}");
    Console.WriteLine($"  Tipo de computador: {s.NormalizedDeviceMode}"
        + (s.NormalizedDeviceMode == "desktop"
            ? ""
            : $" | carregador {s.ChargerEfficiencyPercent:0.#}%{(s.ChargerRatedW is { } crw ? $" ({crw:0} W)" : "")} | tela {(s.ScreenSizeInches is { } si ? si.ToString("0.#", CultureInfo.InvariantCulture) + "\"" : "15,6\" (padrão)")}{(s.EstimateScreenByBrightness ? " pelo brilho" : " sem estimar")} | na bateria: {(s.ExcludeBatteryConsumption ? "não conta na conta" : "conta")}"));
    Console.WriteLine($"  Medição: {PlugText(s)}");
}
