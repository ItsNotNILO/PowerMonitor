using PowerMonitor.Core.Settings;

namespace PowerMonitor.Core.Billing;

/// <summary>Conta projetada do ciclo com uma bandeira específica (preço do kWh já com ICMS e PIS/COFINS embutidos).</summary>
public sealed record FlagCost(string Key, string Label, double RateRsKwh, double CostRs);

/// <summary>Contas dos cartões extras da janela larga: variação entre períodos, ciclo anterior e simulação por bandeira.</summary>
public static class InsightMath
{
    /// <summary>Variação percentual do atual sobre o anterior. Sem base (anterior zero) não há como comparar: nulo.</summary>
    public static double? PercentChange(double current, double previous) =>
        previous > 0.0001 ? (current / previous - 1) * 100 : null;

    /// <summary>
    /// Quanto o consumo projetado custaria em cada bandeira (verde, amarela e vermelha no patamar configurado), com a mesma
    /// conta do preço final do kWh do programa. Sem tarifa, com valor final já fechado (que embute a bandeira) ou sem
    /// consumo projetado, não há simulação.
    /// </summary>
    public static IReadOnlyList<FlagCost> FlagSimulation(AppSettings s, double projectedKwh)
    {
        if (s.RateIncludesAll || s.TariffRsKwh <= 0 || projectedKwh <= 0) return Array.Empty<FlagCost>();
        var list = new List<FlagCost>();
        foreach (var (key, label) in new[] { ("green", "Verde"), ("yellow", "Amarela"), ("red", "Vermelha (patamar " + s.RedFlagLevel + ")") })
        {
            var rate = (s with { ActiveFlag = key }).EffectiveRateRsKwh;
            list.Add(new FlagCost(key, label, rate, rate * projectedKwh));
        }
        return list;
    }

    /// <summary>
    /// Ciclo imediatamente anterior ao atual: o guardado que termina na véspera, se houver; senão, um período do mesmo
    /// tamanho do atual terminando na véspera.
    /// </summary>
    public static CycleRange PreviousCycle(BillingPeriod current, AppSettings s)
    {
        var end = current.Start.Date.AddDays(-1);
        foreach (var range in CycleBook.Known(s))
        {
            if (range.EndInclusive.Date == end) return range;
        }
        return new CycleRange(end.AddDays(-(current.TotalDays - 1)), end);
    }
}
