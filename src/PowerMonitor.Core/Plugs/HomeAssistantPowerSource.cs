using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using PowerMonitor.Core.Abstractions;
using PowerMonitor.Core.Models;

namespace PowerMonitor.Core.Plugs;

/// <summary>
/// Lê o sensor de potência de uma tomada que já esteja no Home Assistant (Tapo, Tuya, Sonoff e outras),
/// pela API REST: /api/states/{entidade}, com token de acesso de longa duração.
/// </summary>
public sealed class HomeAssistantPowerSource : IPowerSource
{
    private readonly string _baseUrl;
    private readonly string _token;
    private readonly string _entity;
    private readonly HttpClient _http;

    public HomeAssistantPowerSource(string baseUrl, string token, string entity, HttpClient? http = null)
    {
        _baseUrl = PlugHttp.BaseUrl(baseUrl);
        _token = token.Trim();
        _entity = entity.Trim();
        _http = http ?? PlugHttp.Client;
    }

    public string Name => "Home Assistant (" + _entity + ")";
    public PowerOrigin Origin => PowerOrigin.Measured;

    public async Task<PowerReading?> ReadAsync(CancellationToken ct = default)
    {
        var url = _baseUrl + "/api/states/" + Uri.EscapeDataString(_entity);
        var watts = await PlugHttp.GetNumberAsync(_http, url, ParseState, ct,
            request => request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token));
        return watts is { } w && PlugHttp.ValidWatts(w) ? new PowerReading(DateTime.Now, w, PowerOrigin.Measured) : null;
    }

    private static double? ParseState(JsonElement root)
    {
        if (!root.TryGetProperty("state", out var state) || state.ValueKind != JsonValueKind.String) return null;
        // "unavailable" e "unknown" não são números: a leitura é descartada
        if (!double.TryParse(state.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)) return null;

        string? unit = null;
        if (root.TryGetProperty("attributes", out var attrs) && attrs.ValueKind == JsonValueKind.Object
            && attrs.TryGetProperty("unit_of_measurement", out var u) && u.ValueKind == JsonValueKind.String)
            unit = u.GetString();

        return unit switch
        {
            "kW" => value * 1000,
            "mW" => value / 1000,
            _ => value
        };
    }
}
