using PowerMonitor.Core.Abstractions;

namespace PowerMonitor.Desktop;

public partial class MainWindow
{
    /// <summary>Tomada Tapo de mentira da recuperação do histórico: devolve 10 Wh em cada uma das 168 horas dos 7 dias pedidos.</summary>
    private sealed class HourlyRawSource : IRawQuerySource
    {
        private readonly DateTimeOffset _now;

        public HourlyRawSource(DateTimeOffset now) => _now = now;

        public Task<string> QueryAsync(string method, object? parameters, CancellationToken ct = default)
        {
            var start = (long)((Dictionary<string, object?>)parameters!)["start_timestamp"]!;
            var values = string.Join(",", Enumerable.Repeat("10", 168));
            return Task.FromResult("{\"error_code\":0,\"result\":{\"local_time\":\"" + _now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)
                + "\",\"data\":[" + values + "],\"start_timestamp\":" + start + ",\"interval\":60}}");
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
