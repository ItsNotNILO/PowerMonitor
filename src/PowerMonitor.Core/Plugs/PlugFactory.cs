using PowerMonitor.Core.Abstractions;

namespace PowerMonitor.Core.Plugs;

public static class PlugFactory
{
    /// <summary>
    /// Quem cria a fonte de leitura das tomadas Tapo. O programa registra aqui a leitura pela biblioteca KasaTapoClient
    /// (que fala o protocolo novo da TP-Link); sem registro, usa o protocolo interno.
    /// </summary>
    /// <summary>Argumentos: endereço já normalizado (IP privado), e-mail, senha e a permissão do protocolo antigo.</summary>
    public static Func<string, string, string, bool, IPowerSource?>? TapoSourceFactory { get; set; }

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
            // Tapo (13.26): só IP privado literal na porta 80 recebe o login da TP-Link. Cadastro antigo
            // com nome/endereço público/porta diferente não cria fonte (a tomada fica offline até corrigir
            // o endereço na edição) — a senha nunca é enviada para fora da rede de casa.
            "tapo" when !string.IsNullOrWhiteSpace(plug.Entity) && !string.IsNullOrEmpty(plug.Token)
                => TapoHost.NormalizeLocal(host) is { } tapoHost
                    ? TapoSourceFactory?.Invoke(tapoHost, plug.Entity!, plug.Token!, plug.AllowLegacyProtocol)
                      ?? new TapoPowerSource(tapoHost, plug.Entity!, plug.Token!, plug.AllowLegacyProtocol)
                    : null,
            _ => null
        };
    }
}
