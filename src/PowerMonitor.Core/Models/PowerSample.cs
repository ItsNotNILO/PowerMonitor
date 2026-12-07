namespace PowerMonitor.Core.Models;

/// <summary>
/// Registro gravado no banco: potência média de um intervalo (normalmente 60 s).
/// Origin separa dados estimados de dados medidos, para nunca se misturarem no histórico.
/// </summary>
public sealed record PowerSample(
    DateTimeOffset Timestamp,
    double Watts,
    double IntervalSeconds,
    PowerOrigin Origin,
    string Source,
    double? CpuW = null,
    double? GpuW = null,
    double? RestW = null,
    double? LossW = null,
    double? TariffRsKwh = null,
    string? PlugId = null,
    string? PlugName = null,
    // Etapa B (modo Notebook): intervalo gravado com o notebook na bateria. Watts é o consumo na tomada (0
    // quando o consumo na bateria não entra na conta); InternalWatts é o consumo interno médio do intervalo.
    // Os cálculos de conta (UsageCalculator, GetEnergyAsync, GetMonthlyAsync) ignoram esses intervalos.
    bool OnBattery = false,
    double? ScreenW = null,
    double? InternalWatts = null)
{
    public double EnergyKwh => Watts * IntervalSeconds / 3_600_000.0;

    /// <summary>Energia consumida da bateria no intervalo (kWh), a partir do consumo interno. Só vale com OnBattery.</summary>
    public double BatteryEnergyKwh => OnBattery && InternalWatts is { } w ? w * IntervalSeconds / 3_600_000.0 : 0;
}

/// <summary>Consumo e custo de um mês (kWh por origem e R$ com a tarifa gravada em cada registro).</summary>
public sealed record MonthTotal(int Month, double EstimatedKwh, double MeasuredKwh, double CostRs, int Samples)
{
    public double TotalKwh => EstimatedKwh + MeasuredKwh;
    public bool HasData => Samples > 0;
}

/// <summary>Primeiro e último instante com registro no banco (hora local).</summary>
public sealed record DataBounds(DateTime FirstLocal, DateTime LastLocal);

public sealed record EnergySummary(double EstimatedKwh, double MeasuredKwh, int Samples)
{
    public double TotalKwh => EstimatedKwh + MeasuredKwh;
}
