namespace PowerMonitor.Core.Estimation;

/// <summary>Constantes da estimativa por software. Valores médios aproximados; ajustáveis aqui no código.</summary>
public sealed record EstimationConfig
{
    public double BoardW { get; init; } = 12;        // placa-mãe + chipset
    public double RamDdr3W { get; init; } = 4;       // por pente
    public double RamDdr4W { get; init; } = 3;
    public double RamDdr5W { get; init; } = 4;
    public double NvmeW { get; init; } = 4;          // por disco, média de uso
    public double SataSsdW { get; init; } = 2;
    public double HddW { get; init; } = 6;
    public double UsbDiskW { get; init; } = 2;
    public double FanW { get; init; } = 1.5;         // por ventoinha lida pela placa
    public double FixedW { get; init; } = 5;         // USB, LEDs, periféricos, etc.

    public double CpuIdleW { get; init; } = 5;       // piso quando a CPU é estimada por uso
    public double CpuPptFactor { get; init; } = 1.35; // consumo real de pico costuma passar do TDP nominal
    public double DefaultCpuTdpW { get; init; } = 65; // se a CPU não estiver na tabela
}
