using PowerMonitor.Core.Settings;

namespace PowerMonitor.Core.Estimation;

/// <summary>
/// Monitor estimado (13.8): quando o monitor não está numa tomada inteligente, o usuário pode cadastrar
/// o consumo dele em watts (valor fixo, "pinado") e o programa soma esse valor enquanto o PC estiver ligado.
/// É medição híbrida: o total mistura fontes medidas (tomadas) e estimadas (monitor com watts fixos) — o
/// programa já faz híbrido no sentido contrário (PC estimado por software + outros aparelhos medidos).
/// Esta classe só decide; ela não mexe em tela, banco nem tomadas.
/// </summary>
public static class EstimatedMonitor
{
    /// <summary>Nome da série do monitor estimado nos registros (PowerSample.Source).</summary>
    public const string SourceName = "Monitor (estimado)";

    /// <summary>Faixa aceita no campo de watts (1 a 150 W).</summary>
    public const double MinWatts = 1;

    /// <summary>Faixa aceita no campo de watts (1 a 150 W).</summary>
    public const double MaxWatts = 150;

    /// <summary>Escolha do usuário: o monitor está na tomada do PC (já medido junto com ele).</summary>
    public const string ChoicePlug = "plug";

    /// <summary>Escolha do usuário: o monitor não está na tomada — consumo estimado com watts fixos.</summary>
    public const string ChoiceEstimated = "estimated";

    /// <summary>Escolha do usuário: não medir o monitor.</summary>
    public const string ChoiceNone = "none";

    /// <summary>Qualquer valor desconhecido (ou ausente, como nos cadastros antigos) vale "ainda não escolheu".</summary>
    public static string? NormalizeChoice(string? choice) => choice?.Trim().ToLowerInvariant() switch
    {
        ChoicePlug => ChoicePlug,
        ChoiceEstimated => ChoiceEstimated,
        ChoiceNone => ChoiceNone,
        _ => null
    };

    /// <summary>True quando o valor cabe na faixa do campo (1 a 150 W).</summary>
    public static bool IsValidWatts(double? watts) => watts is >= MinWatts and <= MaxWatts;

    /// <summary>Força o valor para dentro da faixa (1 a 150 W), para um valor gravado fora dela não quebrar o cálculo.</summary>
    public static double ClampWatts(double watts) => Math.Clamp(watts, MinWatts, MaxWatts);

    /// <summary>
    /// Sugestão de consumo típico pelo tamanho do monitor. Sem tamanho informado, vale o de um monitor comum de 27".
    /// São valores típicos (em operação), nunca o máximo da etiqueta — ex.: Dell SE2726HG, 27": 19,7 W típico, 40 W máximo.
    /// </summary>
    public static double SuggestWatts(double? screenSizeInches) => screenSizeInches switch
    {
        null => 20,      // sem tamanho: típico de um monitor comum de 27"
        <= 21.5 => 12,   // até 22"
        <= 24.5 => 15,   // 24"
        <= 27.5 => 20,   // 27"
        <= 32.5 => 28,   // 32"
        _ => 32          // 34" ou maior
    };

    /// <summary>
    /// A pergunta aparece quando há exatamente 1 tomada medindo o PC e nenhuma tomada de outro aparelho, e o
    /// usuário ainda não escolheu (nem "na tomada", nem "estimado", nem "não medir"). O programa não distingue
    /// monitor de geladeira: qualquer tomada "Outro aparelho" já responde a pergunta, então a pergunta não aparece.
    /// </summary>
    public static bool ShouldPrompt(AppSettings settings) =>
        NormalizeChoice(settings.MonitorChoice) is null
        && settings.Plugs is { Count: 1 } && settings.Plugs[0].MeasuresPc;
}
