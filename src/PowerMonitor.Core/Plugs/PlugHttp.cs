using System.Globalization;
using System.Text.Json;

namespace PowerMonitor.Core.Plugs;

/// <summary>Utilitários HTTP das tomadas inteligentes (leitura local, sem nuvem).</summary>
internal static class PlugHttp
{
    public static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(4) };
    public static readonly HttpClient ScanClient = new() { Timeout = TimeSpan.FromMilliseconds(1200) };

    public static string BaseUrl(string host)
    {
        var h = host.Trim().TrimEnd('/');
        return h.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || h.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            ? h : "http://" + h;
    }

    public static bool ValidWatts(double v) => !double.IsNaN(v) && !double.IsInfinity(v) && v >= 0 && v < 100000;

    public static double? Number(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Number => e.GetDouble(),
        JsonValueKind.String when double.TryParse(e.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => d,
        _ => null
    };

    public static double? Find(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var p) ? Number(p) : null;

    /// <summary>GET que devolve um número extraído do JSON, ou null se a tomada não respondeu como esperado.</summary>
    public static async Task<double?> GetNumberAsync(
        HttpClient http, string url, Func<JsonElement, double?> pick, CancellationToken ct,
        Action<HttpRequestMessage>? configure = null)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.ConnectionClose = true; // conexão nova a cada leitura: uma tomada que caiu não fica presa numa conexão antiga
            configure?.Invoke(request);
            using var response = await http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode) return null;
            var text = await response.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(text);
            return pick(doc.RootElement);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return null; }
    }
}
