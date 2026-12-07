using PowerMonitor.Core.Abstractions;

namespace PowerMonitor.Core.Plugs;

public static class PlugFactory
{
    /// <summary>
    /// Quem cria a fonte de leitura das tomadas Tapo. O programa registra aqui a leitura pela biblioteca KasaTapoClient
    /// (que fala o protocolo novo da TP-Link); sem registro, usa o protocolo interno.
    /// </summary>
    public static Func<string, string, string, IPowerSource?>? TapoSourceFactory { get; set; }

    /// <summary>Cria a fonte de leitura de uma tomada, ou null se os dados estiverem incompletos.</summary>
    public static IPowerSource? Create(PlugConfig plug)
    {
        var host = plug.Host?.Trim();
        if (string.IsNullOrEmpty(host)) return null;

        return plug.Type?.ToLowerInvariant() switch
        {
            "shelly" => new ShellyPowerSource(host),
            "tasmota" => new TasmotaPowerSource(host),
            "homeassistant" when !string.IsNullOrWhiteSpace(plug.Token) && !string.IsNullOrWhiteSpace(plug.Entity)
                => new HomeAssistantPowerSource(host, plug.Token!, plug.Entity!),
            "tapo" when !string.IsNullOrWhiteSpace(plug.Entity) && !string.IsNullOrEmpty(plug.Token)
                => TapoSourceFactory?.Invoke(host, plug.Entity!, plug.Token!) ?? new TapoPowerSource(host, plug.Entity!, plug.Token!),
            _ => null
        };
    }
}
