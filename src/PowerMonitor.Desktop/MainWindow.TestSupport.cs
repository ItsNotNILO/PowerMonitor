using PowerMonitor.Core.Abstractions;

namespace PowerMonitor.Desktop;

public partial class MainWindow
{
    /// <summary>
    /// Tomada Tapo de mentira da recuperação do histórico: devolve 10 Wh em cada uma das 168 horas dos 7 dias
    /// pedidos e zero nos dias antigos dos trimestres pedidos (13.25).
    /// </summary>
    private sealed class HourlyRawSource : IRawQuerySource
    {
        private readonly DateTimeOffset _now;

        public HourlyRawSource(DateTimeOffset now) => _now = now;

        public Task<string> QueryAsync(string method, object? parameters, CancellationToken ct = default)
        {
            var args = (Dictionary<string, object?>)parameters!;
            var start = (long)args["start_timestamp"]!;
            var end = (long)args["end_timestamp"]!;
            var interval = (int)args["interval"]!;
            var count = interval == 1440
                ? (DateTimeOffset.FromUnixTimeSeconds(end).LocalDateTime.Date
                    - DateTimeOffset.FromUnixTimeSeconds(start).LocalDateTime.Date).Days
                : 168;
            var values = string.Join(",", Enumerable.Repeat(interval == 1440 ? "0" : "10", count));
            return Task.FromResult("{\"error_code\":0,\"result\":{\"local_time\":\"" + _now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)
                + "\",\"data\":[" + values + "],\"start_timestamp\":" + start + ",\"interval\":" + interval + "}}");
        }
    }

    /// <summary>Tomada de mentira para o teste da janela do diagnóstico do histórico: responde sem rede, com respostas prontas.</summary>
    private sealed class CannedRawSource : IRawQuerySource
    {
        public int Calls { get; private set; }

        public Task<string> QueryAsync(string method, object? parameters, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(method == "get_energy_usage"
                ? "{\"error_code\":0,\"result\":{\"today_energy\":1234,\"month_energy\":23456,\"local_time\":\"2026-11-23 21:40:00\"}}"
                : "{\"error_code\":-1002}");
        }
    }
}
