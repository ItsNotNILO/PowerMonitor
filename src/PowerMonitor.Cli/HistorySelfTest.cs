using System.Text.Json;
using PowerMonitor.Core.Abstractions;
using PowerMonitor.Core.Plugs;
using PowerMonitor.Tapo;

/// <summary>
/// Autoteste do diagnóstico do histórico da tomada (sem hardware e sem internet): os pedidos que seriam feitos à tomada, a leitura
/// das respostas (valores por hora, erro da tomada, falha de rede) e a conferência de que a biblioteca KasaTapoClient instalada
/// ainda tem o campo e o método que o pedido bruto usa.
/// </summary>
internal static class HistorySelfTest
{
    private sealed class FakeSource : IRawQuerySource
    {
        public List<(string Method, Dictionary<string, object?>? Params)> Calls { get; } = new();
        public Func<string, Dictionary<string, object?>?, string> Respond { get; set; } = (_, _) => "{}";

        public Task<string> QueryAsync(string method, object? parameters, CancellationToken ct = default)
        {
            var dict = parameters as Dictionary<string, object?>;
            Calls.Add((method, dict));
            return Task.FromResult(Respond(method, dict));
        }
    }

    private static string UsageJson() =>
        "{\"error_code\":0,\"result\":{\"today_runtime\":300,\"month_runtime\":4000,\"today_energy\":1234,\"month_energy\":23456," +
        "\"local_time\":\"2026-11-23 21:40:00\",\"current_power\":81000}}";

    // valores de mentira: i % 5 Wh em cada intervalo pedido
    private static string SeriesJson(Dictionary<string, object?> p)
    {
        var start = (long)p["start_timestamp"]!;
        var end = (long)p["end_timestamp"]!;
        var interval = (int)p["interval"]!;
        var count = (int)((end - start) / (interval * 60L));
        var values = string.Join(",", Enumerable.Range(0, count).Select(i => (i % 5).ToString()));
        return "{\"error_code\":0,\"result\":{\"local_time\":\"2026-11-23 21:40:00\",\"data\":[" + values + "],\"start_timestamp\":" + start
            + ",\"end_timestamp\":" + end + ",\"interval\":" + interval + "}}";
    }

    public static async Task<int> RunAsync()
    {
        var failures = 0;
        void Check(string name, bool ok, string? detail = null)
        {
            if (!ok) failures++;
            Console.WriteLine($"{(ok ? "OK" : "FAIL")} {name} {detail ?? string.Empty}".TrimEnd());
        }

        var offset = TimeSpan.FromHours(-3);
        var now = new DateTimeOffset(2026, 11, 23, 21, 40, 0, offset);
        long Unix(int year, int month, int day, int hour = 0) => new DateTimeOffset(year, month, day, hour, 0, 0, offset).ToUnixTimeSeconds();

        // ---------- os pedidos ----------
        var source = new FakeSource
        {
            Respond = (method, p) => method == "get_energy_usage" ? UsageJson() : SeriesJson(p!)
        };
        var report = await PlugHistoryDiagnostic.RunAsync(source, now);
        var calls = source.Calls;

        Check("pedidos: contadores, por hora (7 dias e ontem+hoje), por dia e por mes, nessa ordem",
            calls.Count == 5 && calls[0].Method == "get_energy_usage" && calls[0].Params is null
            && calls.Skip(1).All(c => c.Method == "get_energy_data" && c.Params is not null)
            && calls.Skip(1).Select(c => (int)c.Params!["interval"]!).SequenceEqual(new[] { 60, 60, 1440, 43200 }),
            string.Join(", ", calls.Select(c => c.Method)));

        var hourly7 = calls[1].Params!;
        Check("pedido por hora de 7 dias: de meia-noite a meia-noite, 168 horas",
            (long)hourly7["start_timestamp"]! == Unix(2026, 11, 17) && (long)hourly7["end_timestamp"]! == Unix(2026, 11, 24)
            && ((long)hourly7["end_timestamp"]! - (long)hourly7["start_timestamp"]!) == 7 * 86400);

        var hourly48 = calls[2].Params!;
        Check("pedido por hora de ontem e hoje: de meia-noite a meia-noite, 48 horas",
            (long)hourly48["start_timestamp"]! == Unix(2026, 11, 22) && (long)hourly48["end_timestamp"]! == Unix(2026, 11, 24)
            && ((long)hourly48["end_timestamp"]! - (long)hourly48["start_timestamp"]!) == 2 * 86400);

        var daily = calls[3].Params!;
        var monthly = calls[4].Params!;
        Check("pedidos por dia e por mes: comecam no inicio do trimestre (1/10) e do ano (1/1) e nao passam de amanha",
            (long)daily["start_timestamp"]! == Unix(2026, 10, 1) && (long)monthly["start_timestamp"]! == Unix(2026, 1, 1)
            && (long)daily["end_timestamp"]! == Unix(2026, 11, 24) && (long)monthly["end_timestamp"]! == Unix(2026, 11, 24));

        // ---------- a leitura das respostas ----------
        var expectedTotal168 = Enumerable.Range(0, 168).Sum(i => i % 5);
        Check("relatorio: mostra os contadores de hoje e do mes (1,234 e 23,456 kWh)",
            report.Contains("today_energy: 1234", StringComparison.Ordinal) && report.Contains("hoje 1,234 kWh", StringComparison.Ordinal)
            && report.Contains("23,456 kWh", StringComparison.Ordinal));
        Check("relatorio: por hora de 7 dias mostra 168 valores, de 17/11 00:00 a 23/11 23:00, e o total",
            report.Contains("168 valores", StringComparison.Ordinal) && report.Contains("17/11 00:00", StringComparison.Ordinal)
            && report.Contains("23/11 23:00", StringComparison.Ordinal) && report.Contains(expectedTotal168 + " Wh", StringComparison.Ordinal),
            "total esperado " + expectedTotal168 + " Wh");
        Check("relatorio: por hora de ontem e hoje mostra 48 valores, de 22/11 00:00 a 23/11 23:00",
            report.Contains("48 valores", StringComparison.Ordinal) && report.Contains("22/11 00:00", StringComparison.Ordinal)
            && report.Contains("23/11 23:00", StringComparison.Ordinal));
        Check("relatorio: por dia e por mes aparecem com as datas certas (01/10/2026 e 01/2026) e ha um resumo no fim",
            report.Contains("01/10/2026", StringComparison.Ordinal) && report.Contains("01/2026", StringComparison.Ordinal)
            && report.Contains("== RESUMO ==", StringComparison.Ordinal) && report.Contains("Por mês, desde o início do ano: 10 valores", StringComparison.Ordinal));

        // ---------- erro da tomada e falha de rede: o relatorio continua ----------
        var refusing = new FakeSource
        {
            Respond = (method, p) => method == "get_energy_data" && (int)p!["interval"]! >= 1440 ? "{\"error_code\":-1008}" : method == "get_energy_usage" ? UsageJson() : SeriesJson(p!)
        };
        var refusedReport = await PlugHistoryDiagnostic.RunAsync(refusing, now);
        Check("a tomada recusa o historico por dia e por mes (error_code -1008): o relatorio diz isso e mostra o resto",
            refusedReport.Contains("error_code -1008", StringComparison.Ordinal) && refusedReport.Contains("recusado (error_code -1008)", StringComparison.Ordinal)
            && refusedReport.Contains("168 valores", StringComparison.Ordinal) && refusing.Calls.Count == 5);

        var throwing = new ThrowingSource();
        var throwingReport = await PlugHistoryDiagnostic.RunAsync(throwing, now);
        Check("falha de rede em um pedido: o relatorio diz que a tomada nao respondeu e tenta os demais",
            throwingReport.Contains("A tomada não respondeu: sem rede de mentira", StringComparison.Ordinal) && throwing.Calls == 5
            && throwingReport.Contains("sem resposta", StringComparison.Ordinal));

        var garbage = new FakeSource { Respond = (_, _) => "isto nao e json" };
        var garbageReport = await PlugHistoryDiagnostic.RunAsync(garbage, now);
        Check("resposta que nao e JSON: o relatorio avisa e nao quebra",
            garbageReport.Contains("a resposta não é JSON", StringComparison.Ordinal) && garbage.Calls.Count == 5);

        // ---------- a biblioteca Tapo instalada ----------
        var support = TapoClientPowerSource.CheckRawQuerySupport();
        Check("biblioteca KasaTapoClient: o campo _transport e o metodo SendAsync(string, CancellationToken) existem na versao instalada",
            support is null, support);

        Console.WriteLine(failures == 0 ? "RESULTADO: TUDO OK" : $"RESULTADO: {failures} falha(s)");
        return failures == 0 ? 0 : 1;
    }

    private sealed class ThrowingSource : IRawQuerySource
    {
        public int Calls { get; private set; }

        public Task<string> QueryAsync(string method, object? parameters, CancellationToken ct = default)
        {
            Calls++;
            throw new InvalidOperationException("sem rede de mentira");
        }
    }
}
