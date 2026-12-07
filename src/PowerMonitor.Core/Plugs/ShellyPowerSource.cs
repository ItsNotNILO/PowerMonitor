using PowerMonitor.Core.Abstractions;
using PowerMonitor.Core.Models;

namespace PowerMonitor.Core.Plugs;

/// <summary>
/// Tomadas Shelly pela API local (sem nuvem). Gen2/Gen3/Gen4: /rpc/Switch.GetStatus (campo apower).
/// Gen1: /status (meters[0].power). A senha da tomada precisa estar desativada.
/// </summary>
public sealed class ShellyPowerSource : IPowerSource
{
    private readonly string _baseUrl;
    private readonly HttpClient _http;
    private bool? _gen2;

    public ShellyPowerSource(string host, HttpClient? http = null)
    {
        _baseUrl = PlugHttp.BaseUrl(host);
        _http = http ?? PlugHttp.Client;
    }

    public string Name => "Tomada Shelly (" + _baseUrl.Replace("http://", "") + ")";
    public PowerOrigin Origin => PowerOrigin.Measured;

    public async Task<PowerReading?> ReadAsync(CancellationToken ct = default)
    {
        double? watts = null;

        if (_gen2 != false)
        {
            watts = await PlugHttp.GetNumberAsync(_http, _baseUrl + "/rpc/Switch.GetStatus?id=0",
                root => PlugHttp.Find(root, "apower"), ct);
            if (watts is not null) _gen2 = true;
        }

        if (watts is null && _gen2 != true)
        {
            watts = await PlugHttp.GetNumberAsync(_http, _baseUrl + "/status", root =>
                root.TryGetProperty("meters", out var meters)
                && meters.ValueKind == System.Text.Json.JsonValueKind.Array && meters.GetArrayLength() > 0
                    ? PlugHttp.Find(meters[0], "power") : null, ct);
            watts ??= await PlugHttp.GetNumberAsync(_http, _baseUrl + "/meter/0", root => PlugHttp.Find(root, "power"), ct);
            if (watts is not null) _gen2 = false;
        }

        return watts is { } w && PlugHttp.ValidWatts(w) ? new PowerReading(DateTime.Now, w, PowerOrigin.Measured) : null;
    }
}
