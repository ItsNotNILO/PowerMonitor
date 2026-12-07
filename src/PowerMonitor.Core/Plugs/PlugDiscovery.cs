using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;

namespace PowerMonitor.Core.Plugs;

public sealed record DiscoveredPlug(string Type, string Host, string Description);

/// <summary>Procura tomadas Shelly e Tasmota na rede local (varre os endereços da sua rede, porta 80).</summary>
public static class PlugDiscovery
{
    /// <summary>Endereços da rede local (/24 de cada adaptador ativo), exceto o próprio PC.</summary>
    public static IReadOnlyList<string> LocalHosts()
    {
        var set = new HashSet<string>();
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            foreach (var ua in ni.GetIPProperties().UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                var b = ua.Address.GetAddressBytes();
                if (b[0] == 169 && b[1] == 254) continue; // endereço sem rede
                for (var i = 1; i <= 254; i++)
                {
                    if (i != b[3]) set.Add($"{b[0]}.{b[1]}.{b[2]}.{i}");
                }
            }
        }
        return set.Take(1024).ToList();
    }

    public static async Task<IReadOnlyList<DiscoveredPlug>> ScanAsync(
        IProgress<string>? progress = null, CancellationToken ct = default,
        IEnumerable<string>? hosts = null, int port = 80)
    {
        var list = (hosts ?? LocalHosts()).ToList();
        var found = new List<DiscoveredPlug>();
        var done = 0;
        using var gate = new SemaphoreSlim(64);

        var tasks = list.Select(async host =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var plug = await ProbeAsync(host, port, ct);
                if (plug is not null) lock (found) found.Add(plug);
            }
            finally
            {
                gate.Release();
                var n = Interlocked.Increment(ref done);
                if (n % 32 == 0 || n == list.Count) progress?.Report($"Procurando na rede... {n} de {list.Count} endereços");
            }
        }).ToList();

        await Task.WhenAll(tasks);
        return found.OrderBy(p => p.Host, StringComparer.Ordinal).ToList();
    }

    /// <summary>Verifica se há uma tomada Shelly ou Tasmota neste endereço.</summary>
    public static async Task<DiscoveredPlug?> ProbeAsync(string host, int port = 80, CancellationToken ct = default)
    {
        var hostText = port == 80 ? host : host + ":" + port;
        var baseUrl = "http://" + hostText;
        var http = PlugHttp.ScanClient;
        try
        {
            using (var response = await http.GetAsync(baseUrl + "/shelly", ct))
            {
                if (response.IsSuccessStatusCode)
                {
                    var plug = ParseShelly(await response.Content.ReadAsStringAsync(ct), hostText);
                    if (plug is not null) return plug;
                }
            }

            using var tasmota = await http.GetAsync(baseUrl + "/cm?cmnd=Status%202", ct);
            if (tasmota.IsSuccessStatusCode)
            {
                var text = await tasmota.Content.ReadAsStringAsync(ct);
                if (text.Contains("StatusFWR", StringComparison.Ordinal))
                    return new DiscoveredPlug("tasmota", hostText, "Tasmota " + ReadTasmotaVersion(text));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { }
        return null;
    }

    private static DiscoveredPlug? ParseShelly(string text, string host)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("mac", out _)) return null;

            string? Get(string name) =>
                root.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

            // Gen2 e mais novos trazem "model" e "id"; Gen1 traz "type"
            var label = Get("model") ?? Get("type") ?? Get("id") ?? "dispositivo";
            return new DiscoveredPlug("shelly", host, "Shelly " + label);
        }
        catch
        {
            return null;
        }
    }

    private static string ReadTasmotaVersion(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.GetProperty("StatusFWR").GetProperty("Version").GetString() ?? "";
        }
        catch
        {
            return "";
        }
    }
}
