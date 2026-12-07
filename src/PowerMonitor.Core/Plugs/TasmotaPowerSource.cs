using System.Text.Json;
using PowerMonitor.Core.Abstractions;
using PowerMonitor.Core.Models;

namespace PowerMonitor.Core.Plugs;

/// <summary>Tomadas com firmware Tasmota e medição de energia: /cm?cmnd=Status 8 (StatusSNS.ENERGY.Power).</summary>
public sealed class TasmotaPowerSource : IPowerSource
{
    private readonly string _baseUrl;
    private readonly HttpClient _http;

    public TasmotaPowerSource(string host, HttpClient? http = null)
    {
        _baseUrl = PlugHttp.BaseUrl(host);
        _http = http ?? PlugHttp.Client;
    }

    public string Name => "Tomada Tasmota (" + _baseUrl.Replace("http://", "") + ")";
    public PowerOrigin Origin => PowerOrigin.Measured;

    public async Task<PowerReading?> ReadAsync(CancellationToken ct = default)
    {
        var watts = await PlugHttp.GetNumberAsync(_http, _baseUrl + "/cm?cmnd=Status%208", root =>
        {
            if (!root.TryGetProperty("StatusSNS", out var sns) || !sns.TryGetProperty("ENERGY", out var energy)
                || !energy.TryGetProperty("Power", out var power)) return null;
            if (power.ValueKind != JsonValueKind.Array) return PlugHttp.Number(power);
            double sum = 0;
            foreach (var item in power.EnumerateArray()) sum += PlugHttp.Number(item) ?? 0;
            return sum;
        }, ct);

        return watts is { } w && PlugHttp.ValidWatts(w) ? new PowerReading(DateTime.Now, w, PowerOrigin.Measured) : null;
    }
}
