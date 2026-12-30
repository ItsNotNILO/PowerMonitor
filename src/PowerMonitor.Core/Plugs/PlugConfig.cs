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

/// <summary>Escolha do usuário sobre restaurar o histórico guardado numa tomada Tapo.</summary>
public static class PlugHistoryChoices
{
    /// <summary>O usuário aceitou restaurar e liberou as recuperações automáticas futuras.</summary>
    public const string Accepted = "accepted";

    /// <summary>O usuário recusou a pergunta inicial; só restaura se pedir no menu da tomada.</summary>
    public const string Declined = "declined";

    /// <summary>Null = ainda não perguntado (tomada nova ou cadastrada antes da 13.25).</summary>
    public static string? Normalize(string? choice) => choice?.Trim().ToLowerInvariant() switch
    {
        Accepted => Accepted,
        Declined => Declined,
        _ => null
    };
}

/// <summary>
/// Uma tomada inteligente cadastrada, com o nome que o usuário escolheu. Home Assistant usa Token (token de acesso) e Entity
/// (sensor). Tapo usa Entity para o e-mail e Token para a senha da conta TP-Link.
/// Pinned = fixada: aparece primeiro na linha de tomadas. Hidden = oculta: some da linha, mas continua medindo e somando no Geral.
/// Os dois só mudam a exibição: não entram na assinatura de conexão do motor, então mudá-los não reinicia a leitura da tomada.
/// HistoryRecoveryChoice guarda a resposta sobre restaurar o histórico da Tapo (null = ainda não perguntado).
/// AllowLegacyProtocol (13.26): permissão explícita, por tomada Tapo, para o protocolo antigo
/// (securePassthrough) — padrão desligado; cadastro antigo sem o campo lê desligado.
/// </summary>
public sealed record PlugConfig(string Id, string Name, string Type, string Host, string? Token = null, string? Entity = null, string Role = PlugRoles.Pc,
    bool Pinned = false, bool Hidden = false, string? HistoryRecoveryChoice = null, bool AllowLegacyProtocol = false)
{
    public static PlugConfig Create(string name, string type, string host, string? token = null, string? entity = null, string role = PlugRoles.Pc,
        bool allowLegacyProtocol = false) =>
        new(Guid.NewGuid().ToString("N")[..8], name.Trim(), type.Trim().ToLowerInvariant(), host.Trim(), token?.Trim(), entity?.Trim(), PlugRoles.Normalize(role),
            AllowLegacyProtocol: allowLegacyProtocol);

    /// <summary>True quando a tomada mede o PC (qualquer valor que não seja "Outro aparelho").</summary>
    [JsonIgnore]
    public bool MeasuresPc => PlugRoles.Normalize(Role) == PlugRoles.Pc;

    [JsonIgnore]
    public string RoleLabel => PlugRoles.Label(Role);

    /// <summary>Escolha normalizada sobre o histórico da Tapo: accepted, declined ou null (ainda não perguntado).</summary>
    [JsonIgnore]
    public string? NormalizedHistoryRecoveryChoice => PlugHistoryChoices.Normalize(HistoryRecoveryChoice);

    /// <summary>True quando o usuário já aceitou restaurar o histórico desta tomada.</summary>
    [JsonIgnore]
    public bool HistoryRecoveryAccepted => NormalizedHistoryRecoveryChoice == PlugHistoryChoices.Accepted;

    /// <summary>True quando o usuário recusou a pergunta inicial e só quer restaurar pelo menu da tomada.</summary>
    [JsonIgnore]
    public bool HistoryRecoveryDeclined => NormalizedHistoryRecoveryChoice == PlugHistoryChoices.Declined;

    /// <summary>Cópia com a escolha sobre o histórico atualizada, preservando todo o resto do cadastro.</summary>
    public PlugConfig WithHistoryRecoveryChoice(string? choice) =>
        this with { HistoryRecoveryChoice = PlugHistoryChoices.Normalize(choice) };

    // ToString do registro (logs, depuração) nunca mostra a senha, o token nem o e-mail da conta
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        static string Hide(string? value) => string.IsNullOrEmpty(value) ? "(vazio)" : "***";
        builder.Append("Id = ").Append(Id).Append(", Name = ").Append(Name).Append(", Type = ").Append(Type).Append(", Host = ").Append(Host).Append(", Role = ").Append(Role)
               .Append(", AllowLegacyProtocol = ").Append(AllowLegacyProtocol)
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
