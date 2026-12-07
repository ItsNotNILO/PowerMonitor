using PowerMonitor.Core.Models;
using PowerMonitor.Core.Plugs;

namespace PowerMonitor.Core.Collection;

/// <summary>Situação das fontes de consumo agora: só estimado, só medido, ou as duas misturadas (híbrido).</summary>
public enum SourceMode { Estimated, Measured, Hybrid }

/// <summary>Quais abas existem agora e qual é a situação do dia (o selo ao lado da engrenagem usa o Mode).</summary>
public sealed record SourceLayout(SourceMode Mode, bool ShowEstimatedTab, bool ShowMeasuredTab);

/// <summary>
/// Regras das visões do painel: Geral (tudo), Estimado (o PC estimado e o monitor estimado), Medido (soma das tomadas, "Todas") e uma por tomada.
/// Esta classe só decide; ela não mexe em tela, banco nem tomadas.
/// </summary>
public static class SourceViews
{
    /// <summary>Visão Geral: tudo somado (estimado + medido).</summary>
    public const string General = "general";

    /// <summary>Visão Estimado: só o consumo do PC calculado por software (registros sem tomada).</summary>
    public const string Estimated = "estimated";

    /// <summary>Visão Medido ("Todas"): a soma de todas as tomadas.</summary>
    public const string Measured = "measured";

    /// <summary>
    /// Situação do momento. Origem medida: o PC está numa tomada e tudo é medido — salvo quando há um monitor
    /// estimado configurado: aí parte do total é estimada e o dia é híbrido. Origem estimada: o PC é estimado;
    /// se alguma tomada de outro aparelho responde, o total mistura estimado e medido (híbrido); senão é só estimado.
    /// </summary>
    public static SourceMode ModeOf(PowerOrigin origin, IReadOnlyList<PlugStatus> plugs, bool estimatedMonitorActive = false)
    {
        if (origin == PowerOrigin.Measured) return estimatedMonitorActive ? SourceMode.Hybrid : SourceMode.Measured;
        var answering = plugs.Any(p => p.Online && p.Watts is not null);
        return answering ? SourceMode.Hybrid : SourceMode.Estimated;
    }

    /// <summary>
    /// Abas que aparecem. "Estimado" existe enquanto o PC está sendo estimado agora, ou enquanto há um monitor
    /// estimado configurado (a visão mostra o que é estimado: o PC e/ou o monitor). "Medido" existe quando há
    /// alguma tomada que não está oculta. "Geral" existe sempre.
    /// </summary>
    public static SourceLayout LayoutOf(PowerOrigin origin, IReadOnlyList<PlugStatus> plugs, IReadOnlyList<PlugConfig> configured, bool estimatedMonitorActive = false) =>
        new(ModeOf(origin, plugs, estimatedMonitorActive), origin == PowerOrigin.Estimated || estimatedMonitorActive, configured.Any(p => !p.Hidden));

    /// <summary>
    /// A visão que deve ficar selecionada depois que as abas mudaram: se a escolhida deixou de existir (aba sumiu, tomada removida
    /// ou oculta), volta para uma que existe. Tomada oculta cai em "Medido"; o resto cai em "Geral".
    /// </summary>
    public static string ResolveSelection(string? selected, SourceLayout layout, IReadOnlyList<PlugConfig> configured)
    {
        if (string.IsNullOrEmpty(selected) || selected == General) return General;
        if (selected == Estimated) return layout.ShowEstimatedTab ? Estimated : General;
        if (selected == Measured) return layout.ShowMeasuredTab ? Measured : General;

        var plug = configured.FirstOrDefault(p => p.Id == selected);
        if (plug is null) return General;
        if (plug.Hidden) return layout.ShowMeasuredTab ? Measured : General;
        return selected;
    }

    /// <summary>
    /// Os registros de uma visão. Geral = todos; Estimado = os de origem estimada (sem tomada: o PC estimado e o
    /// monitor estimado); Medido = os de origem medida (inclusive o que foi recuperado da tomada e o de tomadas
    /// já removidas); tomada = os dela.
    /// Estimado + Medido sempre dá o Geral.
    /// </summary>
    public static IReadOnlyList<PowerSample> Filter(IReadOnlyList<PowerSample> rows, string viewId)
    {
        if (viewId == General) return rows;
        if (viewId == Estimated) return rows.Where(r => r.Origin == PowerOrigin.Estimated).ToList();
        if (viewId == Measured) return rows.Where(r => r.Origin == PowerOrigin.Measured).ToList();
        return rows.Where(r => r.PlugId == viewId).ToList();
    }

    /// <summary>
    /// O selo de uma visão. No Geral vale a situação do dia (estimado, medido ou híbrido). Estimado mostra "estimado"; Medido e
    /// cada tomada mostram "medido".
    /// </summary>
    public static SourceMode BadgeFor(string viewId, SourceMode dayMode) =>
        viewId == General ? dayMode
        : viewId == Estimated ? SourceMode.Estimated
        : SourceMode.Measured;

    /// <summary>Ordem dos botões de tomada: as fixadas primeiro, depois as outras, cada grupo na ordem do cadastro. Ocultas ficam de fora.</summary>
    public static IReadOnlyList<PlugConfig> ChipOrder(IReadOnlyList<PlugConfig> configured) =>
        configured.Where(p => !p.Hidden).OrderByDescending(p => p.Pinned).ToList();

    /// <summary>As tomadas ocultas, na ordem do cadastro (para a lista com opção de mostrar de novo).</summary>
    public static IReadOnlyList<PlugConfig> HiddenPlugs(IReadOnlyList<PlugConfig> configured) =>
        configured.Where(p => p.Hidden).ToList();

    /// <summary>O botão "Todas" só aparece com duas ou mais tomadas visíveis; com uma só seria igual a ela.</summary>
    public static bool ShowAllChip(IReadOnlyList<PlugConfig> configured) => configured.Count(p => !p.Hidden) >= 2;
}
