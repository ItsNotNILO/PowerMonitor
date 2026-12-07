using System.Globalization;
using System.Text;
using System.Text.Json;
using PowerMonitor.Core.Abstractions;

namespace PowerMonitor.Core.Plugs;

/// <summary>Um pedido do diagnóstico: o comando, seus parâmetros e, nos pedidos de série, o início e o intervalo pedidos.</summary>
public sealed record HistoryQuery(string Title, string Method, object? Parameters, long StartTimestamp = 0, int IntervalMinutes = 0);

/// <summary>
/// Diagnóstico do histórico de energia de uma tomada (Etapa 4a): pede os contadores de hoje e do mês e o histórico por hora, por
/// dia e por mês (o comando "get_energy_data", o mesmo que o app Tapo usa) e escreve o que a tomada devolveu, ou o erro. Só leitura:
/// não grava nada no banco. A importação do que faltar só vem depois de ver este relatório.
/// </summary>
public static class PlugHistoryDiagnostic
{
    private static readonly CultureInfo Pt = new("pt-BR");
    private const int MaxLines = 31;

    /// <summary>
    /// Os pedidos feitos à tomada, sempre de meia-noite a meia-noite no fuso de <paramref name="now"/>: a tomada alinha as horas ao
    /// começo do dia pedido, então um pedido que começa no meio do dia devolve horas com o horário trocado.
    /// </summary>
    public static IReadOnlyList<HistoryQuery> BuildQueries(DateTimeOffset now)
    {
        DateTimeOffset At(int year, int month, int day, int hour = 0) => new(year, month, day, hour, 0, 0, now.Offset);
        var today = At(now.Year, now.Month, now.Day);
        var tomorrow = today.AddDays(1);
        var quarterStart = At(now.Year, (now.Month - 1) / 3 * 3 + 1, 1);
        var yearStart = At(now.Year, 1, 1);

        HistoryQuery Series(string title, DateTimeOffset start, DateTimeOffset end, int minutes) =>
            new(title, "get_energy_data", new Dictionary<string, object?>
            {
                ["start_timestamp"] = start.ToUnixTimeSeconds(),
                ["end_timestamp"] = end.ToUnixTimeSeconds(),
                ["interval"] = minutes
            }, start.ToUnixTimeSeconds(), minutes);

        return new[]
        {
            new HistoryQuery("Contadores de hoje e do mês", "get_energy_usage", null),
            Series("Por hora, últimos 7 dias (dias inteiros)", today.AddDays(-6), tomorrow, 60),
            Series("Por hora, ontem e hoje (2 dias inteiros)", today.AddDays(-1), tomorrow, 60),
            Series("Por dia, desde o início do trimestre", quarterStart, tomorrow, 1440),
            Series("Por mês, desde o início do ano", yearStart, tomorrow, 43200)
        };
    }

    /// <summary>Faz todos os pedidos e devolve o relatório em texto. Um pedido que falha não impede os seguintes.</summary>
    public static async Task<string> RunAsync(IRawQuerySource source, DateTimeOffset now, CancellationToken ct = default)
    {
        var report = new StringBuilder();
        var summary = new List<string>();
        report.AppendLine("DIAGNÓSTICO DO HISTÓRICO DA TOMADA");
        report.AppendLine("Gerado em " + now.ToString("dd/MM/yyyy HH:mm:ss", Pt) + " (fuso UTC" + (now.Offset < TimeSpan.Zero ? "-" : "+")
            + now.Offset.ToString("hh\\:mm", CultureInfo.InvariantCulture) + "). Só leitura: nada é gravado no banco.");

        foreach (var query in BuildQueries(now))
        {
            ct.ThrowIfCancellationRequested();
            report.AppendLine();
            report.AppendLine("== " + query.Title + " ==");
            report.AppendLine("Comando: " + query.Method + (query.Parameters is null ? "" : " " + JsonSerializer.Serialize(query.Parameters)));
            string response;
            try
            {
                response = await source.QueryAsync(query.Method, query.Parameters, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                report.AppendLine("A tomada não respondeu: " + ex.Message);
                summary.Add(query.Title + ": sem resposta");
                continue;
            }
            summary.Add(query.Title + ": " + Describe(report, query, response, now));
        }

        report.AppendLine();
        report.AppendLine("== RESUMO ==");
        foreach (var line in summary) report.AppendLine("  " + line);
        return report.ToString();
    }

    private static string Describe(StringBuilder report, HistoryQuery query, string response, DateTimeOffset now)
    {
        report.AppendLine("Resposta crua: " + Shorten(response, 700));
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(response);
        }
        catch (JsonException)
        {
            report.AppendLine("Resultado: a resposta não é JSON.");
            return "resposta inválida";
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                report.AppendLine("Resultado: a resposta não é um objeto JSON.");
                return "resposta inválida";
            }

            if (root.TryGetProperty("error_code", out var errorElement) && errorElement.ValueKind == JsonValueKind.Number
                && errorElement.TryGetInt32(out var code) && code != 0)
            {
                report.AppendLine("Resultado: a tomada recusou o comando (error_code " + code.ToString(CultureInfo.InvariantCulture) + ").");
                return "recusado (error_code " + code.ToString(CultureInfo.InvariantCulture) + ")";
            }

            if (!root.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object)
            {
                report.AppendLine("Resultado: a resposta não traz o campo result.");
                return "sem campo result";
            }

            return query.Method == "get_energy_usage" ? DescribeUsage(report, result) : DescribeSeries(report, result, query, now);
        }
    }

    private static string DescribeUsage(StringBuilder report, JsonElement result)
    {
        var found = 0;
        foreach (var key in new[] { "today_energy", "month_energy", "today_runtime", "month_runtime", "current_power", "local_time" })
        {
            if (!result.TryGetProperty(key, out var value)) continue;
            report.AppendLine("  " + key + ": " + value);
            found++;
        }
        if (result.TryGetProperty("today_energy", out var today) && today.ValueKind == JsonValueKind.Number
            && result.TryGetProperty("month_energy", out var month) && month.ValueKind == JsonValueKind.Number)
        {
            report.AppendLine("Resultado: hoje " + (today.GetDouble() / 1000).ToString("0.000", Pt) + " kWh, no mês "
                + (month.GetDouble() / 1000).ToString("0.000", Pt) + " kWh (a tomada informa em Wh).");
            return "ok (hoje " + (today.GetDouble() / 1000).ToString("0.000", Pt) + " kWh, mês " + (month.GetDouble() / 1000).ToString("0.000", Pt) + " kWh)";
        }
        report.AppendLine(found == 0 ? "Resultado: a tomada não informou os contadores." : "Resultado: faltam os contadores de energia de hoje e do mês.");
        return found == 0 ? "sem contadores" : "contadores incompletos";
    }

    private static string DescribeSeries(StringBuilder report, JsonElement result, HistoryQuery query, DateTimeOffset now)
    {
        if (!result.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
        {
            report.AppendLine("Resultado: a tomada respondeu sem a lista \"data\".");
            return "sem lista de valores";
        }

        var values = data.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.Number ? e.GetDouble() : 0.0).ToList();
        var interval = result.TryGetProperty("interval", out var intervalElement) && intervalElement.ValueKind == JsonValueKind.Number
            && intervalElement.TryGetInt32(out var echoedInterval) && echoedInterval > 0 ? echoedInterval : query.IntervalMinutes;
        var start = result.TryGetProperty("start_timestamp", out var startElement) && startElement.ValueKind == JsonValueKind.Number
            && startElement.TryGetInt64(out var echoedStart) ? echoedStart : query.StartTimestamp;

        if (values.Count == 0 || interval <= 0)
        {
            report.AppendLine("Resultado: a lista de valores veio vazia.");
            return "lista vazia";
        }

        string Label(int index) => BucketTime(start, interval, index, now.Offset).ToString(
            interval >= 43200 ? "MM/yyyy" : interval >= 1440 ? "dd/MM/yyyy" : "dd/MM HH:mm", CultureInfo.InvariantCulture);

        var nonZero = values.Select((v, i) => (Value: v, Index: i)).Where(t => t.Value > 0).ToList();
        var totalWh = values.Sum();
        report.AppendLine("Resultado: " + values.Count.ToString(CultureInfo.InvariantCulture) + " valores (intervalo de "
            + interval.ToString(CultureInfo.InvariantCulture) + " min), de " + Label(0) + " a " + Label(values.Count - 1)
            + "; " + nonZero.Count.ToString(CultureInfo.InvariantCulture) + " com consumo; total "
            + totalWh.ToString("0", Pt) + " Wh (" + (totalWh / 1000).ToString("0.000", Pt) + " kWh).");
        if (nonZero.Count > 0)
            report.AppendLine("Primeiro valor acima de zero: " + Label(nonZero[0].Index) + "; último: " + Label(nonZero[^1].Index) + ".");

        var from = Math.Max(0, values.Count - MaxLines);
        report.AppendLine(from > 0 ? "Últimos " + MaxLines.ToString(CultureInfo.InvariantCulture) + " valores:" : "Valores:");
        for (var i = from; i < values.Count; i++)
            report.AppendLine("  " + Label(i) + "  " + values[i].ToString("0", Pt) + " Wh");

        return values.Count.ToString(CultureInfo.InvariantCulture) + " valores, " + (totalWh / 1000).ToString("0.000", Pt) + " kWh";
    }

    /// <summary>Instante em que começa o intervalo número <paramref name="index"/> (do mês, no caso do intervalo mensal).</summary>
    private static DateTimeOffset BucketTime(long start, int intervalMinutes, int index, TimeSpan offset)
    {
        var first = DateTimeOffset.FromUnixTimeSeconds(start).ToOffset(offset);
        return intervalMinutes >= 43200 ? first.AddMonths(index) : first.AddMinutes((double)intervalMinutes * index);
    }

    private static string Shorten(string text, int max) =>
        text.Length <= max ? text : text[..max] + "… (" + (text.Length - max).ToString(CultureInfo.InvariantCulture) + " caracteres a mais)";
}
