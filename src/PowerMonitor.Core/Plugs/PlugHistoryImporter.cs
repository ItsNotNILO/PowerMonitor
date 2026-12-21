using System.Globalization;
using System.Text.Json;
using PowerMonitor.Core.Abstractions;
using PowerMonitor.Core.Billing;
using PowerMonitor.Core.Models;

namespace PowerMonitor.Core.Plugs;

/// <summary>Resultado da recuperação do histórico de uma tomada: horas/dias completados, energia e, se não deu, o motivo.</summary>
public sealed record HistoryImportResult(
    string PlugName, int Hours, double Kwh, string? Problem, int Days = 0, string? PartialProblem = null)
{
    public bool Ok => Problem is null;
}

/// <summary>Resultado de uma rodada de recuperação, somando as tomadas.</summary>
public sealed record HistoryRecoveryResult(IReadOnlyList<HistoryImportResult> Plugs)
{
    public int Hours => Plugs.Sum(p => p.Hours);
    public int Days => Plugs.Sum(p => p.Days);
    public double Kwh => Plugs.Sum(p => p.Kwh);

    /// <summary>True quando alguma tomada Tapo não estava respondendo na hora (vale tentar de novo em pouco tempo).</summary>
    public bool AnyUnavailable => Plugs.Any(p => p.Problem == PlugHistoryImporter.UnavailableProblem);
}

/// <summary>
/// O que a detecção encontrou faltando no banco, sem gravar nada: horas dos últimos 7 dias e dias inteiros
/// anteriores, até 3 meses atrás. FirstMissing/LastMissing são os dias extremos com algo faltando.
/// </summary>
public sealed record HistoryDetectionResult(
    string PlugName, int Hours, int Days, double Kwh, DateTime? FirstMissing, DateTime? LastMissing,
    string? Problem, string? PartialProblem = null)
{
    public bool Ok => Problem is null;
    public bool HasMissing => Ok && (Hours > 0 || Days > 0) && Kwh > 0;
}

/// <summary>
/// Recuperação do histórico da Tapo (13.25): detecta e, depois do sim do usuário, importa os últimos 7 dias
/// hora a hora e os dias encerrados anteriores até 3 meses atrás pelo total diário guardado na tomada.
/// Regras:
/// - a detecção só lê a tomada e o banco; nada é gravado antes da confirmação;
/// - só entram horas e dias já encerrados (o dia atual não entra pela série diária);
/// - compara com o que o banco já tem daquela tomada e, se ela mede o PC, desconta a estimativa do PC no
///   mesmo período; grava só a diferença positiva, então rodar de novo não duplica nem apaga nada;
/// - hora quase inteira já gravada e diferenças de ruído são ignoradas;
/// - a série diária é pedida por trimestre. Se um trimestre falhar, o restante ainda pode entrar e o
///   resultado avisa que a recuperação foi parcial;
/// - resposta inválida, relógio da tomada mais de 10 minutos diferente do computador ou série horária
///   recusada impedem a gravação da parte afetada.
/// </summary>
public static class PlugHistoryImporter
{
    public const int Days = 7;
    public const int DailyMonths = 3;
    public const double MinMissingWh = 3;
    public const double MinUncoveredSeconds = 300;
    public const double MaxClockDifferenceMinutes = 10;

    /// <summary>Valor do campo Source dos registros hora a hora gravados por esta recuperação.</summary>
    public const string SourceName = "recuperado";

    /// <summary>
    /// Valor do campo Source do registro de um dia antigo recuperado só pelo total diário. Ele entra nos
    /// totais do dia/mês, mas não é distribuído pelas horas: a tomada não guardou esse detalhe.
    /// </summary>
    public const string DailySourceName = "recuperado-dia";

    public const string UnavailableProblem = "a tomada não está respondendo agora";

    private sealed record MissingHour(DateTimeOffset SlotEnd, double MissingWh, double IntervalSeconds);
    private sealed record MissingDay(DateTime Day, double MissingWh);
    private sealed record HistoryPlan(
        IReadOnlyList<MissingHour> Hours, IReadOnlyList<MissingDay> Days, string? Problem, string? PartialProblem)
    {
        public double Kwh => (Hours.Sum(h => h.MissingWh) + Days.Sum(d => d.MissingWh)) / 1000.0;
    }

    /// <summary>
    /// Recupera automaticamente só as tomadas cuja restauração o usuário já aceitou. Tomada ainda não
    /// perguntada ou que recusou não é importada escondida.
    /// </summary>
    public static async Task<HistoryRecoveryResult> RecoverAsync(
        IPowerRepository repository, IReadOnlyList<PlugConfig> plugs, Func<string, IRawQuerySource?> sourceFor,
        DateTimeOffset now, double fallbackRate, CancellationToken ct = default)
    {
        var results = new List<HistoryImportResult>();
        foreach (var plug in plugs.Where(p => p.Type == "tapo" && p.HistoryRecoveryAccepted))
        {
            ct.ThrowIfCancellationRequested();
            var source = sourceFor(plug.Id);
            results.Add(source is null
                ? new HistoryImportResult(plug.Name, 0, 0, UnavailableProblem)
                : await ImportAsync(repository, plug, source, now, fallbackRate, ct));
        }
        return new HistoryRecoveryResult(results);
    }

    /// <summary>Detecta o histórico faltando sem gravar nada. É esta leitura que alimenta a pergunta ao usuário.</summary>
    public static async Task<HistoryDetectionResult> DetectAsync(
        IPowerRepository repository, PlugConfig plug, IRawQuerySource source, DateTimeOffset now, CancellationToken ct = default)
    {
        var plan = await BuildPlanAsync(repository, plug, source, now, ct);
        if (plan.Problem is not null)
            return new HistoryDetectionResult(plug.Name, 0, 0, 0, null, null, plan.Problem, plan.PartialProblem);

        var missingDays = plan.Hours.Select(h => h.SlotEnd.AddHours(-1).Date)
            .Concat(plan.Days.Select(d => d.Day.Date))
            .ToList();
        return new HistoryDetectionResult(
            plug.Name, plan.Hours.Count, plan.Days.Count, plan.Kwh,
            missingDays.Count == 0 ? null : missingDays.Min(),
            missingDays.Count == 0 ? null : missingDays.Max(),
            null, plan.PartialProblem);
    }

    /// <summary>
    /// Importa o histórico faltando de uma tomada. Quem chama é responsável pelo consentimento: a rodada
    /// automática só chama para tomadas aceitas; o menu chama depois da confirmação manual.
    /// </summary>
    public static async Task<HistoryImportResult> ImportAsync(
        IPowerRepository repository, PlugConfig plug, IRawQuerySource source, DateTimeOffset now, double fallbackRate, CancellationToken ct = default)
    {
        var plan = await BuildPlanAsync(repository, plug, source, now, ct);
        if (plan.Problem is not null)
            return new HistoryImportResult(plug.Name, 0, 0, plan.Problem, 0, plan.PartialProblem);

        foreach (var hour in plan.Hours)
        {
            ct.ThrowIfCancellationRequested();
            var watts = hour.MissingWh * 3600 / hour.IntervalSeconds;
            await repository.AddAsync(new PowerSample(hour.SlotEnd, watts, hour.IntervalSeconds, PowerOrigin.Measured, SourceName,
                TariffRsKwh: fallbackRate, PlugId: plug.Id, PlugName: plug.Name), ct);
        }

        foreach (var day in plan.Days)
        {
            ct.ThrowIfCancellationRequested();
            // Um único registro no fim do dia, com intervalo de 1 h e Watts = Wh faltantes: a energia fica
            // exata sem inventar uma distribuição pelas 24 horas. UsageCalculator reconhece a marca
            // "recuperado-dia" e não coloca esse valor em nenhuma hora do gráfico.
            var end = new DateTimeOffset(day.Day.AddDays(1).AddSeconds(-1), now.Offset);
            await repository.AddAsync(new PowerSample(end, day.MissingWh, 3600, PowerOrigin.Measured, DailySourceName,
                TariffRsKwh: fallbackRate, PlugId: plug.Id, PlugName: plug.Name), ct);
        }

        return new HistoryImportResult(plug.Name, plan.Hours.Count, plan.Kwh, null, plan.Days.Count, plan.PartialProblem);
    }

    private static async Task<HistoryPlan> BuildPlanAsync(
        IPowerRepository repository, PlugConfig plug, IRawQuerySource source, DateTimeOffset now, CancellationToken ct)
    {
        var today = new DateTimeOffset(now.Year, now.Month, now.Day, 0, 0, 0, now.Offset);
        var hourlyStart = today.AddDays(-(Days - 1));
        var dailyStartDate = today.Date.AddMonths(-DailyMonths);
        var dailyEndDate = hourlyStart.Date; // exclusivo: daqui para frente vale a série hora a hora

        var hourly = await QuerySeriesAsync(source, hourlyStart, today.AddDays(1), 60, Days * 24, Days * 24, now, ct);
        if (hourly.Values is null)
            return new HistoryPlan(Array.Empty<MissingHour>(), Array.Empty<MissingDay>(), hourly.Problem, null);

        var dailyByDate = new Dictionary<DateTime, double>();
        var partialProblems = new List<string>();
        foreach (var quarterStart in QuarterStarts(dailyStartDate, dailyEndDate))
        {
            var start = new DateTimeOffset(quarterStart, now.Offset);
            var end = start.AddMonths(3);
            var expectedDays = (end.Date - start.Date).Days;
            var daily = await QuerySeriesAsync(source, start, end, 1440, 1, expectedDays, now, ct);
            if (daily.Values is null)
            {
                partialProblems.Add("não foi possível ler o histórico diário de "
                    + quarterStart.ToString("MM/yyyy", CultureInfo.InvariantCulture) + ": " + daily.Problem);
                continue;
            }
            if (daily.Values.Length < expectedDays && end.Date <= today.Date)
                partialProblems.Add("a tomada devolveu só parte do histórico diário de "
                    + quarterStart.ToString("MM/yyyy", CultureInfo.InvariantCulture));

            for (var i = 0; i < daily.Values.Length; i++)
            {
                var day = quarterStart.AddDays(i);
                if (day >= dailyStartDate && day < dailyEndDate)
                    dailyByDate[day] = daily.Values[i];
            }
        }

        var rangeStart = dailyStartDate < hourlyStart.Date ? dailyStartDate : hourlyStart.Date;
        var rows = await repository.GetRangeAsync(rangeStart, today.Date.AddDays(1), ct);
        var ownRows = rows.Where(r => r.PlugId == plug.Id).ToList();
        var estimatedRows = plug.MeasuresPc
            ? rows.Where(r => r.PlugId is null && r.Origin == PowerOrigin.Estimated).ToList()
            : new List<PowerSample>();

        var missingHours = PlanMissingHours(hourly.Values, ownRows, estimatedRows, hourlyStart, now);
        var missingDays = PlanMissingDays(dailyByDate, ownRows, estimatedRows, plug.MeasuresPc, dailyStartDate, dailyEndDate);

        return new HistoryPlan(missingHours, missingDays, null,
            partialProblems.Count == 0 ? null : string.Join("; ", partialProblems));
    }

    private static List<MissingHour> PlanMissingHours(
        double[] hourly, IReadOnlyList<PowerSample> ownRows, IReadOnlyList<PowerSample> estimatedRows,
        DateTimeOffset hourlyStart, DateTimeOffset now)
    {
        var own = UsageCalculator.HourSlots(ownRows, hourlyStart.Date, Days);
        var estimated = estimatedRows.Count == 0 ? null : UsageCalculator.HourSlots(estimatedRows, hourlyStart.Date, Days);
        var result = new List<MissingHour>();

        for (var i = 0; i < hourly.Length; i++)
        {
            var slotEnd = hourlyStart.AddHours(i + 1);
            if (slotEnd > now) break; // só horas já encerradas

            var plugWh = hourly[i];
            if (plugWh <= 0) continue;
            var uncovered = 3600 - own[i].CoveredSeconds;
            if (uncovered < MinUncoveredSeconds) continue;
            var dbWh = (own[i].Kwh + (estimated?[i].Kwh ?? 0)) * 1000;
            var missingWh = plugWh - dbWh;
            if (missingWh < MinMissingWh) continue;

            var interval = Math.Clamp(uncovered, MinUncoveredSeconds, 3600);
            result.Add(new MissingHour(slotEnd, missingWh, interval));
        }
        return result;
    }

    private static List<MissingDay> PlanMissingDays(
        IReadOnlyDictionary<DateTime, double> dailyByDate, IReadOnlyList<PowerSample> ownRows,
        IReadOnlyList<PowerSample> estimatedRows, bool measuresPc, DateTime firstDay, DateTime endExclusive)
    {
        var dayCount = Math.Max(0, (endExclusive - firstDay).Days);
        if (dayCount == 0) return new List<MissingDay>();

        var ownDaily = UsageCalculator.Daily(ownRows, firstDay, dayCount, 0);
        var estimatedDaily = measuresPc
            ? UsageCalculator.Daily(estimatedRows, firstDay, dayCount, 0)
            : null;
        var ownHourSlots = UsageCalculator.HourSlots(ownRows, firstDay, dayCount);
        var result = new List<MissingDay>();

        for (var i = 0; i < dayCount; i++)
        {
            var day = firstDay.AddDays(i);
            if (!dailyByDate.TryGetValue(day, out var plugWh) || plugWh <= 0) continue;

            var dbWh = (ownDaily[i].MeasuredKwh + ownDaily[i].EstimatedKwh
                + (estimatedDaily is null ? 0 : estimatedDaily[i].EstimatedKwh + estimatedDaily[i].MeasuredKwh)) * 1000;
            var missingWh = plugWh - dbWh;
            if (missingWh < MinMissingWh) continue;

            // Dia quase inteiro já gravado: diferença pequena é ruído/clock, não um buraco de verdade.
            var coveredSeconds = ownHourSlots.Skip(i * 24).Take(24).Sum(s => s.CoveredSeconds);
            if (coveredSeconds >= 23.5 * 3600 && missingWh <= Math.Max(10, plugWh * 0.02)) continue;

            result.Add(new MissingDay(day, missingWh));
        }
        return result;
    }

    private static IEnumerable<DateTime> QuarterStarts(DateTime firstDay, DateTime endExclusive)
    {
        if (endExclusive <= firstDay) yield break;
        var quarter = new DateTime(firstDay.Year, (firstDay.Month - 1) / 3 * 3 + 1, 1);
        var lastDay = endExclusive.AddDays(-1);
        var lastQuarter = new DateTime(lastDay.Year, (lastDay.Month - 1) / 3 * 3 + 1, 1);
        while (quarter <= lastQuarter)
        {
            yield return quarter;
            quarter = quarter.AddMonths(3);
        }
    }

    private sealed record SeriesResult(double[]? Values, string? Problem);

    private static async Task<SeriesResult> QuerySeriesAsync(
        IRawQuerySource source, DateTimeOffset start, DateTimeOffset end, int intervalMinutes,
        int minValues, int maxValues, DateTimeOffset now, CancellationToken ct)
    {
        var parameters = new Dictionary<string, object?>
        {
            ["start_timestamp"] = start.ToUnixTimeSeconds(),
            ["end_timestamp"] = end.ToUnixTimeSeconds(),
            ["interval"] = intervalMinutes
        };

        string response;
        try
        {
            response = await source.QueryAsync("get_energy_data", parameters, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new SeriesResult(null, "a tomada não respondeu: " + ex.Message);
        }

        var values = Parse(response, start.ToUnixTimeSeconds(), intervalMinutes, minValues, maxValues, now, out var problem);
        return new SeriesResult(values, problem);
    }

    /// <summary>Lê uma série da tomada: devolve os valores (Wh) ou null com o motivo em <paramref name="problem"/>.</summary>
    private static double[]? Parse(
        string response, long expectedStart, int expectedInterval, int minValues, int maxValues,
        DateTimeOffset now, out string? problem)
    {
        problem = null;
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(response);
        }
        catch (JsonException)
        {
            problem = "a resposta da tomada não é JSON";
            return null;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                problem = "a resposta da tomada não é um objeto JSON";
                return null;
            }
            if (root.TryGetProperty("error_code", out var errorElement) && errorElement.ValueKind == JsonValueKind.Number
                && errorElement.TryGetInt32(out var code) && code != 0)
            {
                problem = "a tomada recusou o histórico (error_code " + code.ToString(CultureInfo.InvariantCulture) + ")";
                return null;
            }
            if (!root.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object
                || !result.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            {
                problem = "a tomada respondeu sem a lista de valores";
                return null;
            }
            if (result.TryGetProperty("start_timestamp", out var startElement) && startElement.ValueKind == JsonValueKind.Number
                && startElement.TryGetInt64(out var echoedStart) && echoedStart != expectedStart)
            {
                problem = "a tomada devolveu outro intervalo do que o pedido";
                return null;
            }
            if (result.TryGetProperty("interval", out var intervalElement) && intervalElement.ValueKind == JsonValueKind.Number
                && intervalElement.TryGetInt32(out var echoedInterval) && echoedInterval != expectedInterval)
            {
                problem = expectedInterval == 60
                    ? "a tomada devolveu valores que não são de hora em hora"
                    : "a tomada devolveu valores que não são por dia";
                return null;
            }

            var values = new List<double>();
            foreach (var element in data.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Number || !element.TryGetDouble(out var value)
                    || !double.IsFinite(value) || value < 0)
                {
                    problem = "a tomada devolveu um valor de consumo inválido";
                    return null;
                }
                values.Add(value);
            }

            if (values.Count < minValues || values.Count > maxValues)
            {
                problem = expectedInterval == 60
                    ? "a tomada devolveu " + values.Count.ToString(CultureInfo.InvariantCulture)
                        + " horas em vez de " + maxValues.ToString(CultureInfo.InvariantCulture)
                    : "a tomada devolveu " + values.Count.ToString(CultureInfo.InvariantCulture)
                        + " dias, fora do esperado para o trimestre";
                return null;
            }

            if (result.TryGetProperty("local_time", out var timeElement) && timeElement.ValueKind == JsonValueKind.String
                && DateTime.TryParseExact(timeElement.GetString(), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var plugClock))
            {
                var difference = Math.Abs((plugClock - now.DateTime).TotalMinutes);
                if (difference > MaxClockDifferenceMinutes)
                {
                    problem = "o relógio da tomada difere do computador em " + difference.ToString("0", CultureInfo.InvariantCulture) + " minutos";
                    return null;
                }
            }
            return values.ToArray();
        }
    }
}
