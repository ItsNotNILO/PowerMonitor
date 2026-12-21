using PowerMonitor.Core.Models;
using PowerMonitor.Core.Plugs;

namespace PowerMonitor.Core.Billing;

public sealed record UsageTotals(
    double EstimatedKwh, double MeasuredKwh, double CostRs, int DaysWithData, int Samples, double RecordedSeconds,
    double BatteryKwh = 0)
{
    public double TotalKwh => EstimatedKwh + MeasuredKwh;
}

/// <summary>Energia consumida da bateria num período (kWh internos, fora da conta de luz) e o tempo registrado nela.</summary>
public sealed record BatteryTotals(double InternalKwh, double RecordedSeconds, int Samples);

/// <summary>Uma hora do dia. RecoveredKwh é a parte de MeasuredKwh que veio da recuperação do histórico da tomada (não é somada de novo).</summary>
public sealed record HourBucket(double EstimatedKwh, double MeasuredKwh, double CostRs, double RecoveredKwh = 0)
{
    public double TotalKwh => EstimatedKwh + MeasuredKwh;
}

/// <summary>Consumo de uma fonte (o PC ou um outro aparelho) num período: kWh e custo com a tarifa gravada em cada registro.</summary>
public sealed record SourceTotal(string Name, bool IsPc, double Kwh, double CostRs);

/// <summary>Uma hora específica (dia + hora) do período: energia gravada nela e quantos segundos dela têm registro.</summary>
public sealed record HourSlot(double Kwh, double CoveredSeconds);

/// <summary>
/// Uma hora do dia no perfil por hora: energia e custo somados nos dias considerados, o tempo realmente coberto por registros
/// e em quantos dias a hora teve registro.
/// </summary>
public sealed record HourProfileBucket(double TotalKwh, double CostRs, double CoveredSeconds, int DaysWithData)
{
    /// <summary>Menos que isso de registro na hora (somando os dias) não forma uma média confiável.</summary>
    public const double MinCoveredSeconds = 60;

    public bool HasData => CoveredSeconds >= MinCoveredSeconds;

    /// <summary>kWh por hora cheia: energia dividida pelo tempo registrado, para uma hora só parcialmente registrada não puxar a média para baixo.</summary>
    public double AvgKwhPerHour => HasData ? TotalKwh / (CoveredSeconds / 3600.0) : 0;

    public double AvgCostPerHour => HasData ? CostRs / (CoveredSeconds / 3600.0) : 0;

    public double AvgWatts => AvgKwhPerHour * 1000.0;
}

/// <summary>Consumo e custo de um dia, com as origens que apareceram nele (estimado, medido pela tomada ou as duas).</summary>
public sealed record DayBucket(double EstimatedKwh, double MeasuredKwh, double CostRs, bool HasEstimated, bool HasMeasured, double RecoveredKwh = 0, double BatteryKwh = 0)
{
    public double TotalKwh => EstimatedKwh + MeasuredKwh;
    public bool HasData => HasEstimated || HasMeasured;

    /// <summary>True quando parte do medido do dia veio da recuperação do histórico da tomada (RecoveredKwh já está dentro de MeasuredKwh).</summary>
    public bool HasRecovered => RecoveredKwh > 0;
}

public static class UsageCalculator
{
    /// <summary>
    /// Um bloco por dia, a partir de <paramref name="firstDay"/>. Um registro que atravessa a meia-noite é dividido
    /// proporcionalmente entre os dois dias. Cada registro usa a tarifa gravada nele; sem tarifa, usa a atual.
    /// </summary>
    public static DayBucket[] Daily(IEnumerable<PowerSample> samples, DateTime firstDay, int days, double fallbackRate)
    {
        var est = new double[days];
        var mea = new double[days];
        var cost = new double[days];
        var hasEst = new bool[days];
        var hasMea = new bool[days];
        var rec = new double[days];
        var bat = new double[days];
        var first = firstDay.Date;

        foreach (var s in samples)
        {
            if (s.IntervalSeconds <= 0) continue;
            var end = s.Timestamp.LocalDateTime;
            var cursor = end.AddSeconds(-s.IntervalSeconds);
            var rate = s.TariffRsKwh ?? fallbackRate;
            var kwh = s.EnergyKwh;

            while (cursor < end)
            {
                var nextDay = cursor.Date.AddDays(1);
                var segEnd = nextDay < end ? nextDay : end;
                var segSeconds = (segEnd - cursor).TotalSeconds;
                var part = kwh * segSeconds / s.IntervalSeconds;
                var index = (cursor.Date - first).Days;
                if (index >= 0 && index < days)
                {
                    // Etapa B: intervalo na bateria não entra na conta (nem kWh, nem custo, nem "dia com dados").
                    // A energia interna dele vai para BatteryKwh, para o painel mostrar a divisão tomada/bateria.
                    if (s.OnBattery)
                    {
                        bat[index] += s.BatteryEnergyKwh * segSeconds / s.IntervalSeconds;
                    }
                    else
                    {
                        if (s.Origin == PowerOrigin.Measured)
                        {
                            mea[index] += part;
                            hasMea[index] = true;
                            if (s.Source == PlugHistoryImporter.SourceName || s.Source == PlugHistoryImporter.DailySourceName) rec[index] += part;
                        }
                        else
                        {
                            est[index] += part;
                            hasEst[index] = true;
                        }
                        cost[index] += part * rate;
                    }
                }
                cursor = segEnd;
            }
        }
        return Enumerable.Range(0, days).Select(d => new DayBucket(est[d], mea[d], cost[d], hasEst[d], hasMea[d], rec[d], bat[d])).ToArray();
    }

    /// <summary>Soma kWh por origem e o custo. Cada registro usa a tarifa gravada nele; sem tarifa, usa a atual.
    /// Intervalos na bateria (Etapa B) ficam fora da soma, do custo e da contagem; a energia interna deles vai para BatteryKwh.</summary>
    public static UsageTotals Totals(IEnumerable<PowerSample> samples, double fallbackRate)
    {
        double est = 0, mea = 0, cost = 0, secs = 0, bat = 0;
        var n = 0;
        var days = new HashSet<DateTime>();
        foreach (var s in samples)
        {
            if (s.OnBattery)
            {
                bat += s.BatteryEnergyKwh;
                continue;
            }
            var kwh = s.EnergyKwh;
            if (s.Origin == PowerOrigin.Measured) mea += kwh; else est += kwh;
            cost += kwh * (s.TariffRsKwh ?? fallbackRate);
            secs += s.IntervalSeconds;
            n++;
            days.Add(s.Timestamp.LocalDateTime.Date);
        }
        return new UsageTotals(est, mea, cost, days.Count, n, secs, bat);
    }

    /// <summary>Energia consumida da bateria (kWh internos, fora da conta) num conjunto de registros.</summary>
    public static BatteryTotals Battery(IEnumerable<PowerSample> samples)
    {
        double kwh = 0, secs = 0;
        var n = 0;
        foreach (var s in samples)
        {
            if (!s.OnBattery) continue;
            kwh += s.BatteryEnergyKwh;
            secs += s.IntervalSeconds;
            n++;
        }
        return new BatteryTotals(kwh, secs, n);
    }

    /// <summary>24 faixas de hora do dia informado. Um registro que atravessa a virada de hora é dividido proporcionalmente.</summary>
    public static HourBucket[] Hourly(IEnumerable<PowerSample> samples, DateTime day, double fallbackRate)
    {
        var est = new double[24];
        var mea = new double[24];
        var cost = new double[24];
        var rec = new double[24];

        foreach (var s in samples)
        {
            // Etapa B: na bateria não entra na conta. Dia recuperado só pelo total diário também não entra
            // em nenhuma hora: a tomada não guardou a distribuição, e inventar uma seria mentir no gráfico.
            if (s.OnBattery || s.IntervalSeconds <= 0 || s.Source == PlugHistoryImporter.DailySourceName) continue;
            var end = s.Timestamp.LocalDateTime;
            var cursor = end.AddSeconds(-s.IntervalSeconds);
            var rate = s.TariffRsKwh ?? fallbackRate;
            var kwh = s.EnergyKwh;

            while (cursor < end)
            {
                var hourStart = new DateTime(cursor.Year, cursor.Month, cursor.Day, cursor.Hour, 0, 0);
                var nextHour = hourStart.AddHours(1);
                var segEnd = nextHour < end ? nextHour : end;
                var part = kwh * (segEnd - cursor).TotalSeconds / s.IntervalSeconds;

                if (cursor.Date == day.Date)
                {
                    if (s.Origin == PowerOrigin.Measured)
                    {
                        mea[cursor.Hour] += part;
                        if (s.Source == PlugHistoryImporter.SourceName) rec[cursor.Hour] += part;
                    }
                    else est[cursor.Hour] += part;
                    cost[cursor.Hour] += part * rate;
                }
                cursor = segEnd;
            }
        }
        return Enumerable.Range(0, 24).Select(h => new HourBucket(est[h], mea[h], cost[h], rec[h])).ToArray();
    }

    /// <summary>
    /// Total recuperado só pelo fechamento diário da tomada num dia (kWh e custo), sem detalhe por hora.
    /// A janela do dia soma isso ao total e avisa o usuário, em vez de espalhar o valor pelas 24 horas.
    /// </summary>
    public static (double Kwh, double CostRs) DailyRecovered(IEnumerable<PowerSample> samples, DateTime day, double fallbackRate)
    {
        double kwh = 0, cost = 0;
        foreach (var s in samples)
        {
            if (s.OnBattery || s.Source != PlugHistoryImporter.DailySourceName) continue;
            if (s.Timestamp.LocalDateTime.Date != day.Date) continue;
            kwh += s.EnergyKwh;
            cost += s.EnergyKwh * (s.TariffRsKwh ?? fallbackRate);
        }
        return (kwh, cost);
    }

    /// <summary>
    /// Perfil por hora do dia: para cada hora (0 a 23), soma a energia e o custo dos <paramref name="days"/> dias a partir de
    /// <paramref name="firstDay"/> e o tempo coberto por registros. Várias séries (tomadas) que cobrem o mesmo instante contam o
    /// tempo uma vez só (união dos intervalos); a energia de todas as séries é somada. Registro que atravessa a virada de hora é dividido.
    /// </summary>
    public static HourProfileBucket[] HourProfile(IEnumerable<PowerSample> samples, DateTime firstDay, int days, double fallbackRate)
    {
        var kwh = new double[24];
        var cost = new double[24];
        var covered = new double[24];
        var daysWithData = new int[24];
        var first = firstDay.Date;
        var lastExclusive = first.AddDays(days);
        var spans = new Dictionary<DateTime, List<(double Start, double End)>>(); // por hora cheia (dia + hora)

        foreach (var s in samples)
        {
            // Na bateria e dia recuperado só pelo total diário não entram no perfil por hora.
            if (s.OnBattery || s.IntervalSeconds <= 0 || s.Source == PlugHistoryImporter.DailySourceName) continue;
            var end = s.Timestamp.LocalDateTime;
            var cursor = end.AddSeconds(-s.IntervalSeconds);
            var rate = s.TariffRsKwh ?? fallbackRate;
            var energy = s.EnergyKwh;

            while (cursor < end)
            {
                var hourStart = new DateTime(cursor.Year, cursor.Month, cursor.Day, cursor.Hour, 0, 0);
                var nextHour = hourStart.AddHours(1);
                var segEnd = nextHour < end ? nextHour : end;
                if (cursor >= first && cursor < lastExclusive)
                {
                    var part = energy * (segEnd - cursor).TotalSeconds / s.IntervalSeconds;
                    kwh[cursor.Hour] += part;
                    cost[cursor.Hour] += part * rate;
                    if (!spans.TryGetValue(hourStart, out var list)) spans[hourStart] = list = new List<(double, double)>();
                    list.Add(((cursor - hourStart).TotalSeconds, (segEnd - hourStart).TotalSeconds));
                }
                cursor = segEnd;
            }
        }

        foreach (var (hourStart, list) in spans)
        {
            list.Sort((a, b) => a.Start.CompareTo(b.Start));
            double total = 0, curStart = list[0].Start, curEnd = list[0].End;
            for (var i = 1; i < list.Count; i++)
            {
                if (list[i].Start <= curEnd) curEnd = Math.Max(curEnd, list[i].End);
                else
                {
                    total += curEnd - curStart;
                    curStart = list[i].Start;
                    curEnd = list[i].End;
                }
            }
            total += curEnd - curStart;
            covered[hourStart.Hour] += total;
            if (total > 0) daysWithData[hourStart.Hour]++;
        }
        return Enumerable.Range(0, 24).Select(h => new HourProfileBucket(kwh[h], cost[h], covered[h], daysWithData[h])).ToArray();
    }

    /// <summary>
    /// Divide o consumo do período por fonte. Fonte "PC" = o PC estimado (registros sem tomada) somado às tomadas que medem o PC;
    /// cada tomada de "Outro aparelho" é uma fonte com o nome atual dela. O monitor estimado é uma fonte própria ("Monitor (estimado)"),
    /// para não se misturar com o PC. Registros de uma tomada que não existe mais ficam numa
    /// fonte própria "nome (removida)", para não serem atribuídos ao PC sem saber. A função vale a de hoje: trocar a função de uma
    /// tomada reclassifica também o histórico dela. Fontes sem consumo não aparecem; a lista vem da maior para a menor.
    /// </summary>
    public static IReadOnlyList<SourceTotal> BySource(IEnumerable<PowerSample> samples, IReadOnlyList<PlugConfig> plugs, double fallbackRate, string pcName = "PC")
    {
        var byId = plugs.ToDictionary(p => p.Id, p => p);
        var kwh = new Dictionary<string, double>();
        var cost = new Dictionary<string, double>();
        var isPc = new Dictionary<string, bool>();
        foreach (var s in samples)
        {
            if (s.OnBattery) continue; // Etapa B: na bateria não entra na conta (nem por fonte)
            string key;
            bool pc;
            if (s.PlugId is null && s.Source == PowerMonitor.Core.Estimation.EstimatedMonitor.SourceName)
            {
                // 13.8: o monitor estimado é uma fonte própria, não o PC (mesmo sem tomada, como o PC estimado).
                key = PowerMonitor.Core.Estimation.EstimatedMonitor.SourceName; pc = false;
            }
            else if (s.PlugId is null) { key = pcName; pc = true; }
            else if (byId.TryGetValue(s.PlugId, out var plug))
            {
                pc = plug.MeasuresPc;
                key = pc ? pcName : plug.Name;
            }
            else { key = (string.IsNullOrWhiteSpace(s.PlugName) ? "Tomada" : s.PlugName) + " (removida)"; pc = false; }

            var rate = s.TariffRsKwh ?? fallbackRate;
            kwh[key] = kwh.GetValueOrDefault(key) + s.EnergyKwh;
            cost[key] = cost.GetValueOrDefault(key) + s.EnergyKwh * rate;
            isPc[key] = pc;
        }
        return kwh.Where(k => k.Value > 0)
            .Select(k => new SourceTotal(k.Key, isPc[k.Key], k.Value, cost[k.Key]))
            .OrderByDescending(t => t.Kwh)
            .ToList();
    }

    /// <summary>
    /// Energia e tempo coberto por registros em cada hora de <paramref name="days"/> dias inteiros a partir de <paramref name="firstDay"/>
    /// (posição = dia * 24 + hora). Um registro que atravessa a virada de hora é dividido; registros que cobrem o mesmo instante
    /// contam o tempo uma vez só. Serve para comparar o que o banco já tem de cada hora com o que a tomada guardou.
    /// </summary>
    public static HourSlot[] HourSlots(IEnumerable<PowerSample> samples, DateTime firstDay, int days)
    {
        var slots = Math.Max(0, days) * 24;
        var kwh = new double[slots];
        var covered = new double[slots];
        var spans = new Dictionary<int, List<(double Start, double End)>>();
        var first = firstDay.Date;

        foreach (var s in samples)
        {
            // Hora na bateria não conta como coberta; dia recuperado só pelo total também não cobre hora nenhuma.
            if (s.OnBattery || s.IntervalSeconds <= 0 || s.Source == PlugHistoryImporter.DailySourceName) continue;
            var end = s.Timestamp.LocalDateTime;
            var cursor = end.AddSeconds(-s.IntervalSeconds);
            while (cursor < end)
            {
                var hourStart = new DateTime(cursor.Year, cursor.Month, cursor.Day, cursor.Hour, 0, 0);
                var nextHour = hourStart.AddHours(1);
                var segEnd = nextHour < end ? nextHour : end;
                var index = (int)Math.Round((hourStart - first).TotalHours);
                if (index >= 0 && index < slots)
                {
                    kwh[index] += s.EnergyKwh * (segEnd - cursor).TotalSeconds / s.IntervalSeconds;
                    if (!spans.TryGetValue(index, out var list)) spans[index] = list = new List<(double, double)>();
                    list.Add(((cursor - hourStart).TotalSeconds, (segEnd - hourStart).TotalSeconds));
                }
                cursor = segEnd;
            }
        }

        foreach (var (index, list) in spans)
        {
            list.Sort((a, b) => a.Start.CompareTo(b.Start));
            double total = 0, curStart = list[0].Start, curEnd = list[0].End;
            for (var i = 1; i < list.Count; i++)
            {
                if (list[i].Start <= curEnd) curEnd = Math.Max(curEnd, list[i].End);
                else
                {
                    total += curEnd - curStart;
                    curStart = list[i].Start;
                    curEnd = list[i].End;
                }
            }
            covered[index] = total + (curEnd - curStart);
        }
        return Enumerable.Range(0, slots).Select(i => new HourSlot(kwh[i], covered[i])).ToArray();
    }
}
