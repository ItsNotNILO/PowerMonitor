using System.Globalization;
using System.Text;
using PowerMonitor.Core.Models;

namespace PowerMonitor.Core.Billing;

/// <summary>
/// Exportação das leituras em CSV (13.22): uma linha por registro do banco, no período escolhido.
/// Formato pensado para o Excel brasileiro: separador ";" e números com vírgula decimal (pt-BR),
/// datas "yyyy-MM-dd HH:mm:ss" (hora local), UTF-8. Campos de texto com ";", aspas ou quebra de
/// linha vão entre aspas (aspas duplicadas dentro). Nulo vira campo vazio. Lógica pura, sem banco nem tela.
/// </summary>
public static class CsvExport
{
    private static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");

    public const string Header =
        "data_hora;watts;intervalo_s;origem;fonte;cpu_w;gpu_w;resto_w;perdas_w;tarifa_rs_kwh;plug_id;plug_nome;na_bateria;tela_w;interno_w";

    /// <summary>Monta o CSV inteiro (cabeçalho + uma linha por amostra). Lista vazia devolve só o cabeçalho.</summary>
    public static string BuildCsv(IReadOnlyList<PowerSample> samples)
    {
        var sb = new StringBuilder();
        sb.Append(Header).Append("\r\n");
        foreach (var s in samples) sb.Append(Row(s)).Append("\r\n");
        return sb.ToString();
    }

    private static string Row(PowerSample s) => string.Join(";", new[]
    {
        s.Timestamp.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss", Pt),
        Num(s.Watts, "0.##"),
        Num(s.IntervalSeconds, "0.##"),
        s.Origin == PowerOrigin.Measured ? "medido" : "estimado",
        Text(s.Source),
        Opt(s.CpuW),
        Opt(s.GpuW),
        Opt(s.RestW),
        Opt(s.LossW),
        Opt(s.TariffRsKwh, "0.0000"),
        Text(s.PlugId),
        Text(s.PlugName),
        s.OnBattery ? "sim" : "não",
        Opt(s.ScreenW),
        Opt(s.InternalWatts),
    });

    private static string Num(double v, string format) => v.ToString(format, Pt);

    private static string Opt(double? v, string format = "0.##") => v is { } n ? Num(n, format) : "";

    private static string Text(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        // Fórmula de planilha (13.26): nome de tomada começando com = + - @ (mesmo depois de
        // espaços) viraria fórmula ao abrir no Excel. O apóstrofo na frente força texto.
        var first = value.TrimStart();
        if (first.Length > 0 && first[0] is '=' or '+' or '-' or '@') value = "'" + value;
        return value.Contains(';') || value.Contains('"') || value.Contains('\n') || value.Contains('\r')
            ? "\"" + value.Replace("\"", "\"\"") + "\""
            : value;
    }
}
