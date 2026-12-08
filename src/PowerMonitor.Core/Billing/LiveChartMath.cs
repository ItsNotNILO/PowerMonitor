using PowerMonitor.Core.Models;

namespace PowerMonitor.Core.Billing;

/// <summary>Média de cada componente num período (em W). Null = nenhum registro do período trouxe esse componente.</summary>
public sealed record ComponentAverages(double? CpuW, double? GpuW, double? ScreenW, double? RestW, double? LossW)
{
    public bool HasAny => CpuW is > 0 || GpuW is > 0 || ScreenW is > 0 || RestW is > 0 || LossW is > 0;
}

/// <summary>Uma fatia da rosca "Para onde vão os watts": nome (com "(estimativa)" quando estimado), média em W e %.</summary>
public sealed record ComponentSlice(string Name, double Watts, double Percent, bool IsEstimated);

/// <summary>Uma fatia da rosca por origem do gráfico em tempo real: nome ("Medido"/"Estimado"), energia em Wh e %.</summary>
public sealed record OriginSlice(string Name, double Wh, double Percent);

/// <summary>
/// Matemática dos gráficos da 13.18 (tempo real + para onde vão os watts): pura, sem depender de UI.
/// A rosca usa as colunas de componentes que o banco já grava por registro (cpu_w, gpu_w, screen_w, rest_w,
/// loss_w, internal_w); registros medidos de tomada não têm esses valores e ficam de fora das médias.
/// </summary>
public static class LiveChartMath
{
    public static readonly string[] Ranges = { "5m", "30m", "1h", "3h", "6h", "12h", "24h" };

    public static TimeSpan RangeSpan(string range) => range switch
    {
        "5m" => TimeSpan.FromMinutes(5),
        "30m" => TimeSpan.FromMinutes(30),
        "1h" => TimeSpan.FromHours(1),
        "3h" => TimeSpan.FromHours(3),
        "6h" => TimeSpan.FromHours(6),
        "12h" => TimeSpan.FromHours(12),
        "24h" => TimeSpan.FromHours(24),
        _ => TimeSpan.FromMinutes(5)
    };

    public static string RangeLabel(string range) => range switch
    {
        "5m" => "5 min",
        "30m" => "30 min",
        "1h" => "1 hora",
        "3h" => "3 horas",
        "6h" => "6 horas",
        "12h" => "12 horas",
        "24h" => "24 horas",
        _ => "5 min"
    };

    /// <summary>Faixas curtas (5 e 30 min) usam o buffer em memória (amostras a cada 2 s); as longas, o banco (1 registro/min).</summary>
    public static bool RangeUsesBuffer(string range) => range is "5m" or "30m";

    /// <summary>Máximo de pontos desenhados na linha (o banco tem 1440 pontos em 24 h; desenhar tudo é desperdício).</summary>
    public const int MaxDrawnPoints = 200;

    /// <summary>
    /// Reduz os pontos por média em baldes (mantém a ordem cronológica; o instante do balde é o da última amostra dele).
    /// Sem pontos suficientes, devolve como está. Os componentes também são mediados por balde, para a rosca poder
    /// usar a mesma lista quando vier do buffer.
    /// </summary>
    public static IReadOnlyList<PowerSample> Downsample(IReadOnlyList<PowerSample> samples, int maxPoints = MaxDrawnPoints)
    {
        if (samples.Count <= maxPoints || maxPoints < 2) return samples;
        var buckets = new List<PowerSample>(maxPoints);
        var perBucket = (double)samples.Count / maxPoints;
        for (var b = 0; b < maxPoints; b++)
        {
            var from = (int)Math.Floor(b * perBucket);
            var to = Math.Min(samples.Count, (int)Math.Floor((b + 1) * perBucket));
            if (to <= from) continue;
            var slice = samples.Skip(from).Take(to - from).ToArray();
            buckets.Add(new PowerSample(
                slice[^1].Timestamp,
                slice.Average(s => s.Watts), slice.Sum(s => s.IntervalSeconds), slice[0].Origin, slice[0].Source,
                Mean(slice, s => s.CpuW), Mean(slice, s => s.GpuW), Mean(slice, s => s.RestW), Mean(slice, s => s.LossW),
                null, null, null, false, Mean(slice, s => s.ScreenW), Mean(slice, s => s.InternalWatts)));
        }
        return buckets;
    }

    private static double? Mean(IEnumerable<PowerSample> samples, Func<PowerSample, double?> pick)
    {
        var values = samples.Select(pick).Where(v => v is not null).Select(v => v!.Value).ToArray();
        return values.Length == 0 ? null : values.Average();
    }

    /// <summary>
    /// Média de cada componente no período. Registros sem o componente não entram na média dele (não contam como zero).
    /// Restante = resto + consumo interno (notebook na bateria), somados em cada amostra que trouxer um dos dois.
    /// </summary>
    public static ComponentAverages Averages(IReadOnlyList<PowerSample> samples)
    {
        var restValues = samples
            .Where(s => s.RestW is not null || s.InternalWatts is not null)
            .Select(s => (s.RestW ?? 0) + (s.InternalWatts ?? 0))
            .ToArray();
        return new ComponentAverages(
            Mean(samples, s => s.CpuW),
            Mean(samples, s => s.GpuW),
            Mean(samples, s => s.ScreenW),
            restValues.Length == 0 ? null : restValues.Average(),
            Mean(samples, s => s.LossW));
    }

    /// <summary>
    /// Fatias da rosca, na ordem fixa Processador, Placa gráfica, Monitor, Restante, Perdas da fonte.
    /// Só entra o componente com média acima de 0,05 W; os percentuais são sobre a soma das fatias e somam 100.
    /// Memória e armazenamento não têm fatia própria: ficam dentro de Restante.
    /// </summary>
    public static IReadOnlyList<ComponentSlice> MakeSlices(ComponentAverages averages, bool cpuEstimated, bool gpuEstimated)
    {
        var parts = new List<(string Name, double Watts, bool Estimated)>();
        void Add(string name, double? watts, bool estimated)
        {
            if (watts is not { } w || w <= 0.05) return;
            parts.Add((name + (estimated ? " (estimativa)" : ""), w, estimated));
        }
        Add("Processador", averages.CpuW, cpuEstimated);
        Add("Placa gráfica", averages.GpuW, gpuEstimated);
        Add("Monitor", averages.ScreenW, false);
        Add("Restante", averages.RestW, false);
        Add("Perdas da fonte", averages.LossW, false);
        var total = parts.Sum(p => p.Watts);
        if (total <= 0) return Array.Empty<ComponentSlice>();
        return parts.Select(p => new ComponentSlice(p.Name, p.Watts, p.Watts / total * 100, p.Estimated)).ToArray();
    }

    /// <summary>Teto "bonito" para o eixo Y (1, 1.2, 1.5, 2, 2.5, 3, 4, 5, 6, 8 ou 10 × 10^n): 63 W vira 80, 117 W vira 120.</summary>
    public static double NiceMax(double max)
    {
        if (max <= 0) return 10;
        var pow = Math.Pow(10, Math.Floor(Math.Log10(max)));
        var norm = max / pow;
        var nice = norm <= 1 ? 1 : norm <= 1.2 ? 1.2 : norm <= 1.5 ? 1.5 : norm <= 2 ? 2 : norm <= 2.5 ? 2.5
            : norm <= 3 ? 3 : norm <= 4 ? 4 : norm <= 5 ? 5 : norm <= 6 ? 6 : norm <= 8 ? 8 : 10;
        return nice * pow;
    }

    /// <summary>Marcas do eixo Y (0 até o teto, em 4 passos).</summary>
    public static double[] YTicks(double max)
    {
        var top = NiceMax(max);
        return new[] { 0, top / 4, top / 2, top * 3 / 4, top };
    }

    /// <summary>
    /// Participação por origem no período (13.20, para a rosca "Circular" do gráfico em tempo real):
    /// energia em Wh de cada origem — Wh = soma(Watts × IntervalSeconds) / 3600 — e % sobre o total.
    /// Medido primeiro, Estimado depois; uma origem só é 100%. Sem energia no período (lista vazia, watts
    /// zero ou intervalos zero), devolve vazio — nunca fatias zeradas. Amostras com energia não positiva
    /// não entram na soma (não há watts negativos no motor, mas dado estranho não pode corromper a rosca).
    /// </summary>
    public static IReadOnlyList<OriginSlice> OriginShares(IReadOnlyList<PowerSample> samples)
    {
        var measuredWh = 0.0;
        var estimatedWh = 0.0;
        foreach (var s in samples)
        {
            var wh = s.Watts * s.IntervalSeconds / 3600.0;
            if (wh <= 0) continue;
            if (s.Origin == PowerOrigin.Measured) measuredWh += wh;
            else estimatedWh += wh;
        }
        var total = measuredWh + estimatedWh;
        if (total <= 0) return Array.Empty<OriginSlice>();
        var slices = new List<OriginSlice>();
        if (measuredWh > 0) slices.Add(new OriginSlice("Medido", measuredWh, measuredWh / total * 100));
        if (estimatedWh > 0) slices.Add(new OriginSlice("Estimado", estimatedWh, estimatedWh / total * 100));
        return slices;
    }

    /// <summary>
    /// Geometria das barras do gráfico em tempo real (13.20): passo (largura do lote de cada ponto) e largura
    /// da coluna, a partir da quantidade de pontos e da largura útil do desenho. Sem sobreposição (largura
    /// nunca maior que o passo) e sem valores negativos. Com 1 ponto só, a coluna tem largura fixa de 24 px
    /// (o chamador a centraliza no instante do ponto) em vez de ocupar o canvas inteiro; sem pontos ou sem
    /// largura útil, devolve zero nos dois. Com muitos pontos o respiro some (colunas lado a lado).
    /// </summary>
    public static (double Step, double BarWidth) BarLayout(int count, double plotWidth)
    {
        if (count <= 0 || plotWidth <= 0) return (0, 0);
        var step = plotWidth / count;
        if (count == 1) return (step, Math.Min(24, plotWidth));
        var barWidth = Math.Min(step, Math.Max(2, step - 2));
        return (step, barWidth);
    }

    /// <summary>Rótulo do eixo X (tempo relativo): "-300s", "-100s", "-20min", "-2h", "0s". Janelas curtas usam segundos.</summary>
    public static string RelativeLabel(TimeSpan ago)
    {
        if (ago <= TimeSpan.Zero) return "0s";
        if (ago < TimeSpan.FromMinutes(10)) return "-" + ((int)Math.Round(ago.TotalSeconds)) + "s";
        if (ago < TimeSpan.FromHours(1)) return "-" + ((int)Math.Round(ago.TotalMinutes)) + "min";
        return "-" + ((int)Math.Round(ago.TotalHours)) + "h";
    }
}
