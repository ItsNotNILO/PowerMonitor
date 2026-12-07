using System.Globalization;
using System.Text.Json;
using PowerMonitor.Core.Abstractions;
using PowerMonitor.Core.Billing;
using PowerMonitor.Core.Models;

namespace PowerMonitor.Core.Plugs;

/// <summary>Resultado da recuperação do histórico de uma tomada: quantas horas receberam registro, quanta energia e, se não deu, o motivo.</summary>
public sealed record HistoryImportResult(string PlugName, int Hours, double Kwh, string? Problem)
{
    public bool Ok => Problem is null;
}

/// <summary>Resultado de uma rodada de recuperação, somando as tomadas.</summary>
public sealed record HistoryRecoveryResult(IReadOnlyList<HistoryImportResult> Plugs)
{
    public int Hours => Plugs.Sum(p => p.Hours);
    public double Kwh => Plugs.Sum(p => p.Kwh);

    /// <summary>True quando alguma tomada Tapo não estava respondendo na hora (vale tentar de novo em pouco tempo).</summary>
    public bool AnyUnavailable => Plugs.Any(p => p.Problem == PlugHistoryImporter.UnavailableProblem);
}

/// <summary>
/// Recuperação do histórico (Etapa 4b): pede à tomada Tapo o consumo hora a hora dos últimos 7 dias inteiros e completa no banco só o que
/// faltou (por exemplo, enquanto o programa estava fechado), com a marca "recuperado". Regras:
/// - só horas já encerradas (a hora em andamento fica para depois);
/// - compara hora a hora com o que o banco já tem daquela tomada (e, se a tomada mede o PC, com a estimativa do PC naquela hora) e
///   grava só a diferença positiva: nada é duplicado e nada é apagado, então rodar de novo não muda mais nada;
/// - hora que o programa cobriu quase inteira (faltando menos de 5 minutos) é ignorada: a diferença é ruído de medição;
/// - diferença menor que 3 Wh é ignorada (a tomada informa Wh inteiros);
/// - se a tomada recusar, devolver outro intervalo, vier com a quantidade errada de horas ou tiver o relógio diferente do
///   computador em mais de 10 minutos, nada é gravado.
/// </summary>
public static class PlugHistoryImporter
{
    public const int Days = 7;
    public const double MinMissingWh = 3;
    public const double MinUncoveredSeconds = 300;
    public const double MaxClockDifferenceMinutes = 10;

    /// <summary>Valor do campo Source dos registros gravados por esta recuperação.</summary>
    public const string SourceName = "recuperado";

    public const string UnavailableProblem = "a tomada não está respondendo agora";

    /// <summary>Recupera o histórico de todas as tomadas Tapo da lista. <paramref name="sourceFor"/> devolve a conexão da tomada, ou null se ela não responde.</summary>
    public static async Task<HistoryRecoveryResult> RecoverAsync(
        IPowerRepository repository, IReadOnlyList<PlugConfig> plugs, Func<string, IRawQuerySource?> sourceFor,
        DateTimeOffset now, double fallbackRate, CancellationToken ct = default)
    {
        var results = new List<HistoryImportResult>();
        foreach (var plug in plugs.Where(p => p.Type == "tapo"))
        {
            ct.ThrowIfCancellationRequested();
            var source = sourceFor(plug.Id);
            results.Add(source is null
                ? new HistoryImportResult(plug.Name, 0, 0, UnavailableProblem)
                : await ImportAsync(repository, plug, source, now, fallbackRate, ct));
        }
        return new HistoryRecoveryResult(results);
    }

    /// <summary>Recupera o histórico de uma tomada (veja as regras na descrição da classe).</summary>
    public static async Task<HistoryImportResult> ImportAsync(
        IPowerRepository repository, PlugConfig plug, IRawQuerySource source, DateTimeOffset now, double fallbackRate, CancellationToken ct = default)
    {
        HistoryImportResult Failed(string reason) => new(plug.Name, 0, 0, reason);

        var today = new DateTimeOffset(now.Year, now.Month, now.Day, 0, 0, 0, now.Offset);
        var start = today.AddDays(-(Days - 1));
        var end = today.AddDays(1);
        var parameters = new Dictionary<string, object?>
        {
            ["start_timestamp"] = start.ToUnixTimeSeconds(),
            ["end_timestamp"] = end.ToUnixTimeSeconds(),
            ["interval"] = 60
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
            return Failed("a tomada não respondeu: " + ex.Message);
        }

        var hourly = Parse(response, start.ToUnixTimeSeconds(), now, out var problem);
        if (hourly is null) return Failed(problem!);

        var rows = await repository.GetRangeAsync(start.DateTime, end.DateTime, ct);
        var own = UsageCalculator.HourSlots(rows.Where(r => r.PlugId == plug.Id), start.DateTime, Days);
        // a tomada que mede o PC também cobre o que o programa estimou para o PC naquela hora: não se conta duas vezes
        var estimated = plug.MeasuresPc
            ? UsageCalculator.HourSlots(rows.Where(r => r.PlugId is null && r.Origin == PowerOrigin.Estimated), start.DateTime, Days)
            : null;

        var hours = 0;
        var kwh = 0.0;
        for (var i = 0; i < hourly.Length; i++)
        {
            var slotEnd = start.AddHours(i + 1);
            if (slotEnd > now) break; // só horas já encerradas

            var plugWh = hourly[i];
            if (plugWh <= 0) continue;
            var uncovered = 3600 - own[i].CoveredSeconds;
            if (uncovered < MinUncoveredSeconds) continue;
            var dbWh = (own[i].Kwh + (estimated?[i].Kwh ?? 0)) * 1000;
            var missingWh = plugWh - dbWh;
            if (missingWh < MinMissingWh) continue;

            var interval = Math.Clamp(uncovered, MinUncoveredSeconds, 3600);
            var watts = missingWh * 3600 / interval;
            await repository.AddAsync(new PowerSample(slotEnd, watts, interval, PowerOrigin.Measured, SourceName,
                TariffRsKwh: fallbackRate, PlugId: plug.Id, PlugName: plug.Name), ct);
            hours++;
            kwh += missingWh / 1000;
        }
        return new HistoryImportResult(plug.Name, hours, kwh, null);
    }

    /// <summary>Lê a resposta da tomada: devolve as horas (Wh) ou null com o motivo em <paramref name="problem"/>.</summary>
    private static double[]? Parse(string response, long expectedStart, DateTimeOffset now, out string? problem)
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
                problem = "a tomada respondeu sem a lista de horas";
                return null;
            }
            if (result.TryGetProperty("start_timestamp", out var startElement) && startElement.ValueKind == JsonValueKind.Number
                && startElement.TryGetInt64(out var echoedStart) && echoedStart != expectedStart)
            {
                problem = "a tomada devolveu outro intervalo do que o pedido";
                return null;
            }
            if (result.TryGetProperty("interval", out var intervalElement) && intervalElement.ValueKind == JsonValueKind.Number
                && intervalElement.TryGetInt32(out var echoedInterval) && echoedInterval != 60)
            {
                problem = "a tomada devolveu valores que não são de hora em hora";
                return null;
            }

            var values = data.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.Number ? e.GetDouble() : 0.0).ToArray();
            if (values.Length != Days * 24)
            {
                problem = "a tomada devolveu " + values.Length.ToString(CultureInfo.InvariantCulture) + " horas em vez de " + (Days * 24).ToString(CultureInfo.InvariantCulture);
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
            return values;
        }
    }
}
