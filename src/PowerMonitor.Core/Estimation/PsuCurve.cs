namespace PowerMonitor.Core.Estimation;

public sealed record PsuProfile(double RatedW, string Certification);

/// <summary>
/// Eficiência da fonte em função da carga. Usa os mínimos exigidos pelo 80 PLUS (115 V) a 20%, 50% e 100%
/// de carga. Abaixo de 20% o 80 PLUS não mede: a queda é uma ESTIMATIVA (aproximação), não um dado medido.
/// </summary>
public static class PsuCurve
{
    private static readonly Dictionary<string, (double E20, double E50, double E100)> Minimums =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["white"] = (0.80, 0.80, 0.80),
            ["bronze"] = (0.82, 0.85, 0.82),
            ["silver"] = (0.85, 0.88, 0.85),
            ["gold"] = (0.87, 0.90, 0.87),
            ["platinum"] = (0.90, 0.92, 0.89),
            ["titanium"] = (0.92, 0.94, 0.90)
        };

    public static IEnumerable<string> Names => Minimums.Keys;

    public static bool IsKnown(string certification) => Minimums.ContainsKey(certification);

    public static double Efficiency(double dcWatts, PsuProfile psu)
    {
        var (e20, e50, e100) = Minimums[psu.Certification];
        var titanium = psu.Certification.Equals("titanium", StringComparison.OrdinalIgnoreCase);
        var e10 = titanium ? 0.90 : e20 - 0.05;   // titânio exige 90% a 10% de carga
        var e05 = titanium ? 0.80 : e20 - 0.17;   // estimativa

        double[] x = { 0.05, 0.10, 0.20, 0.50, 1.00 };
        double[] y = { e05, e10, e20, e50, e100 };

        var load = psu.RatedW > 0 ? dcWatts / psu.RatedW : 0;
        if (load <= x[0]) return y[0];
        if (load >= x[^1]) return y[^1];
        for (var i = 1; i < x.Length; i++)
        {
            if (load <= x[i])
                return y[i - 1] + (y[i] - y[i - 1]) * (load - x[i - 1]) / (x[i] - x[i - 1]);
        }
        return y[^1];
    }
}
