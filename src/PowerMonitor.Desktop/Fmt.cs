using System.Globalization;

namespace PowerMonitor.Desktop;

internal static class Fmt
{
    public static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");

    public static string F(double v, string format) => v.ToString(format, Pt);

    public static string Money(double v) => v >= 0.01 || v == 0 ? "R$ " + F(v, "0.00") : "R$ " + F(v, "0.0000");
}
