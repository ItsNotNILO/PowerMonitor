using System.Globalization;
using System.Text;

namespace PowerMonitor.Core.Diagnostics;

/// <summary>Se a leitura está disponível, só em parte (estimada ou sem todos os detalhes) ou indisponível.</summary>
public enum DiagStatus { Available, Partial, Unavailable }

/// <summary>Uma linha do diagnóstico: o que foi lido, em que estado está, o valor de agora e uma observação curta.</summary>
public sealed record DiagItem(string Name, DiagStatus Status, string Value, string? Note = null);

/// <summary>
/// O que foi lido do computador (valor nulo = não informado). Quem lê é o ComputerFactsReader (Sensors); quem interpreta é o
/// ComputerDiagnostics.Build, que não toca em Windows e por isso é testado sem hardware.
/// </summary>
public sealed record ComputerFacts(
    IReadOnlyList<int> ChassisTypes,
    bool BatteryPresent,
    bool? OnAc,
    int? BatteryPercent,
    double? ChargeW,
    double? DischargeW,
    int? BrightnessPercent,
    string? CpuSource,
    double? CpuW,
    string? GpuSource,
    double? GpuW,
    bool HasDedicatedGpu,
    bool HasIntegratedGpu,
    bool ProbeBoardOk,
    string ProbeSummary);

/// <summary>
/// Diagnóstico de leitura do computador (Etapa A do modo notebook): mostra o que este computador informa ao programa. Só lê e
/// descreve; não muda cálculo nem configuração.
/// </summary>
public static class ComputerDiagnostics
{
    private static readonly NumberFormatInfo Pt = new() { NumberDecimalSeparator = ",", NumberGroupSeparator = "." };

    private static string Watts(double w) => w.ToString("0.0", Pt) + " W";

    /// <summary>Nome do tipo de chassi, a partir dos códigos que o fabricante informa (Win32_SystemEnclosure).</summary>
    public static string ChassisName(IReadOnlyList<int> types)
    {
        foreach (var t in types)
        {
            var name = NameOf(t);
            if (name is not null) return name;
        }

        return types.Count == 0 ? "Não informado" : "Tipo " + string.Join(", ", types);
    }

    private static string? NameOf(int type) => type switch
    {
        3 or 4 or 5 or 6 or 7 or 15 or 16 or 24 => "Desktop",
        8 or 9 or 10 or 14 => "Notebook",
        11 => "Portátil de mão",
        13 => "Tudo-em-um",
        23 => "Servidor em rack",
        30 => "Tablet",
        31 => "Notebook conversível",
        32 => "Tablet destacável",
        35 or 36 => "Mini PC",
        _ => null
    };

    /// <summary>Chassi de computador portátil (notebook, conversível, tablet, portátil de mão).</summary>
    public static bool IsPortable(IReadOnlyList<int> types) => types.Any(t => t is 8 or 9 or 10 or 11 or 14 or 30 or 31 or 32);

    /// <summary>
    /// Sugerir o modo Notebook: chassi portátil. Sem chassi informado, vale a bateria. Com chassi de desktop, bateria não conta
    /// (um nobreak ligado por USB aparece como bateria).
    /// </summary>
    public static bool SuggestNotebook(ComputerFacts f) =>
        IsPortable(f.ChassisTypes) || (f.ChassisTypes.Count == 0 && f.BatteryPresent);

    /// <summary>
    /// Monta as linhas do diagnóstico. Sem <paramref name="calibrationLine"/>, são 9 linhas no notebook e 8 no
    /// desktop (o autoteste 4h conta essas); com a linha (Etapa C), acrescenta a 10ª (ou 9ª no desktop), "Calibração",
    /// com o texto "resto estimado X W → calibrado Y W (N amostras)" ou "sem calibração ainda" — Disponível quando
    /// há calibração, Parcial enquanto ainda coleta.
    /// </summary>
    public static IReadOnlyList<DiagItem> Build(ComputerFacts f, string? calibrationLine = null, bool hasCalibration = false)
    {
        var items = new List<DiagItem>
        {
            new("Tipo de computador (chassi)",
                f.ChassisTypes.Count == 0 ? DiagStatus.Partial : DiagStatus.Available,
                ChassisName(f.ChassisTypes),
                SuggestNotebook(f) ? "Sugestão: modo Notebook" : "Sugestão: modo Desktop"),
            CpuItem(f),
            f.HasIntegratedGpu
                ? new DiagItem("Placa de vídeo integrada", DiagStatus.Available, "Incluída na potência da CPU")
                : new DiagItem("Placa de vídeo integrada", DiagStatus.Unavailable, "Não encontrada"),
            GpuItem(f)
        };

        if (!f.BatteryPresent)
        {
            items.Add(new DiagItem("Bateria", DiagStatus.Unavailable, "Não encontrada", "Normal em desktop"));
        }
        else
        {
            items.Add(new DiagItem("Bateria: tomada ou bateria",
                f.OnAc is null ? DiagStatus.Partial : DiagStatus.Available,
                f.OnAc is null ? "Não informado" : f.OnAc.Value ? "Na tomada" : "Na bateria"));
            items.Add(BatteryLevelItem(f));
        }

        items.Add(f.BrightnessPercent is { } b
            ? new DiagItem("Brilho da tela", DiagStatus.Available, b + "%", "Base do cálculo da tela")
            : new DiagItem("Brilho da tela", DiagStatus.Unavailable, "Não informado", "Normal em desktop e monitor externo"));

        items.Add(f.ProbeBoardOk
            ? new DiagItem("Ventoinhas e tensões da placa-mãe", DiagStatus.Available, "Sensores liberados")
            : new DiagItem("Ventoinhas e tensões da placa-mãe", DiagStatus.Unavailable, "Indisponível", "Normal em notebook: usa valor fixo"));

        items.Add(new DiagItem("Sensores liberados pela sonda", DiagStatus.Available, f.ProbeSummary));

        // Etapa C: a linha da calibração, por último (só quando quem chama informa o texto; sem ele, nada muda).
        if (calibrationLine is not null)
            items.Add(new DiagItem("Calibração", hasCalibration ? DiagStatus.Available : DiagStatus.Partial, calibrationLine));

        return items;
    }

    private static DiagItem CpuItem(ComputerFacts f)
    {
        const string name = "Potência da CPU";
        if (f.CpuW is not { } w || f.CpuSource is null)
            return new DiagItem(name, DiagStatus.Unavailable, "Sem leitura agora", "O cálculo por software não leu (uma tomada pode estar medindo o PC)");

        return f.CpuSource.StartsWith("estimado", StringComparison.OrdinalIgnoreCase)
            ? new DiagItem(name, DiagStatus.Partial, Watts(w) + " (estimada)", "Sem sensor de potência: estimada por uso x TDP")
            : new DiagItem(name, DiagStatus.Available, Watts(w), "Lida do sensor do processador");
    }

    private static DiagItem GpuItem(ComputerFacts f)
    {
        const string name = "Placa de vídeo dedicada";
        if (!f.HasDedicatedGpu) return new DiagItem(name, DiagStatus.Unavailable, "Não encontrada");
        if (f.GpuW is not { } w || f.GpuSource is null) return new DiagItem(name, DiagStatus.Unavailable, "Sem leitura agora");
        if (f.GpuSource.StartsWith("estimado", StringComparison.OrdinalIgnoreCase))
            return new DiagItem(name, DiagStatus.Partial, Watts(w) + " (estimada)", "Sem sensor: valor fixo de repouso");
        if (f.GpuSource.StartsWith("indispon", StringComparison.OrdinalIgnoreCase))
            return new DiagItem(name, DiagStatus.Unavailable, "Sem leitura", "A placa não informa a potência");
        return new DiagItem(name, DiagStatus.Available, Watts(w), f.GpuSource == "nvidia-smi" ? "Lida pelo nvidia-smi" : "Lida do sensor da placa");
    }

    private static DiagItem BatteryLevelItem(ComputerFacts f)
    {
        const string name = "Bateria: nível e taxa de carga";
        var pct = f.BatteryPercent is { } p ? p + "%" : "nível não informado";
        if (f.OnAc == true)
        {
            if (f.ChargeW is > 0) return new DiagItem(name, DiagStatus.Available, $"{pct}, carregando a {Watts(f.ChargeW.Value)}", "Entra na conta quando carrega");
            if (f.BatteryPercent is >= 99) return new DiagItem(name, DiagStatus.Available, pct + ", carregada");
            return new DiagItem(name, DiagStatus.Partial, pct + " (a taxa de carga não é informada)");
        }

        if (f.OnAc == false)
        {
            if (f.DischargeW is > 0) return new DiagItem(name, DiagStatus.Available, $"{pct}, descarregando a {Watts(f.DischargeW.Value)}", "Quanto o notebook puxa da bateria");
            return new DiagItem(name, DiagStatus.Partial, pct + " (a taxa de descarga não é informada)");
        }

        return new DiagItem(name, DiagStatus.Partial, pct);
    }

    public static string StatusLabel(DiagStatus status) => status switch
    {
        DiagStatus.Available => "Disponivel",
        DiagStatus.Partial => "Parcial",
        _ => "Indisponivel"
    };

    /// <summary>O relatório em texto, para o usuário copiar e mandar.</summary>
    public static string ToText(string machine, DateTime when, IReadOnlyList<DiagItem> items)
    {
        var sb = new StringBuilder();
        sb.AppendLine("DIAGNOSTICO DO COMPUTADOR - PowerMonitor");
        sb.AppendLine("Gerado em " + when.ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture));
        sb.AppendLine("Computador: " + machine);
        sb.AppendLine();
        foreach (var item in items)
        {
            sb.Append(StatusLabel(item.Status)).Append("  ").Append(item.Name).Append(": ").Append(item.Value);
            if (!string.IsNullOrEmpty(item.Note)) sb.Append(" (").Append(item.Note).Append(')');
            sb.AppendLine();
        }

        return sb.ToString();
    }
}
