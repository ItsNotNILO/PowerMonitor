using System.Text.Json.Serialization;

namespace PowerMonitor.Core.Plugs;

/// <summary>Função de uma tomada: mede o PC ou mede outro aparelho (monitor, roteador, geladeira...).</summary>
public static class PlugRoles
{
    /// <summary>A tomada mede o PC (padrão). Quando alguma delas responde, o PC não é estimado.</summary>
    public const string Pc = "pc";

    /// <summary>A tomada mede outro aparelho: o consumo dele soma ao do PC (medido ou estimado), sem contar em dobro.</summary>
    public const string Other = "other";

    /// <summary>Qualquer valor desconhecido (ou ausente, como nos cadastros antigos) vale "Mede o PC".</summary>
    public static string Normalize(string? role) =>
        string.Equals(role?.Trim(), Other, StringComparison.OrdinalIgnoreCase) ? Other : Pc;

    public static string Label(string? role) => Normalize(role) == Other ? "Outro aparelho" : "Mede o PC";
}

/// <summary>
/// Uma tomada inteligente cadastrada, com o nome que o usuário escolheu. Home Assistant usa Token (token de acesso) e Entity
/// (sensor). Tapo usa Entity para o e-mail e Token para a senha da conta TP-Link.
/// Pinned = fixada: aparece primeiro na linha de tomadas. Hidden = oculta: some da linha, mas continua medindo e somando no Geral.
/// Os dois só mudam a exibição: não entram na assinatura de conexão do motor, então mudá-los não reinicia a leitura da tomada.
/// </summary>
public sealed record PlugConfig(string Id, string Name, string Type, string Host, string? Token = null, string? Entity = null, string Role = PlugRoles.Pc,
    bool Pinned = false, bool Hidden = false)
{
    public static PlugConfig Create(string name, string type, string host, string? token = null, string? entity = null, string role = PlugRoles.Pc) =>
        new(Guid.NewGuid().ToString("N")[..8], name.Trim(), type.Trim().ToLowerInvariant(), host.Trim(), token?.Trim(), entity?.Trim(), PlugRoles.Normalize(role));

    /// <summary>True quando a tomada mede o PC (qualquer valor que não seja "Outro aparelho").</summary>
    [JsonIgnore]
    public bool MeasuresPc => PlugRoles.Normalize(Role) == PlugRoles.Pc;

    [JsonIgnore]
    public string RoleLabel => PlugRoles.Label(Role);

    // ToString do registro (logs, depuração) nunca mostra a senha, o token nem o e-mail da conta
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        static string Hide(string? value) => string.IsNullOrEmpty(value) ? "(vazio)" : "***";
        builder.Append("Id = ").Append(Id).Append(", Name = ").Append(Name).Append(", Type = ").Append(Type).Append(", Host = ").Append(Host).Append(", Role = ").Append(Role)
               .Append(", Token = ").Append(Hide(Token)).Append(", Entity = ").Append(Type == "tapo" ? Hide(Entity) : Entity);
        return true;
    }

    [JsonIgnore]
    public string TypeLabel => Type switch
    {
        "shelly" => "Shelly",
        "tasmota" => "Tasmota",
        "homeassistant" => "Home Assistant",
        "tapo" => "TP-Link Tapo",
        _ => Type
    };
}
