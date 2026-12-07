using PowerMonitor.Core.Models;

namespace PowerMonitor.Core.Abstractions;

public interface IPowerRepository
{
    Task InitializeAsync(CancellationToken ct = default);
    Task AddAsync(PowerSample sample, CancellationToken ct = default);
    Task<IReadOnlyList<PowerSample>> GetLastAsync(int count, CancellationToken ct = default);

    /// <summary>Registros entre dois instantes locais (fim exclusivo), do mais antigo ao mais recente.</summary>
    Task<IReadOnlyList<PowerSample>> GetRangeAsync(DateTime fromLocal, DateTime toLocal, CancellationToken ct = default);

    /// <summary>Energia (kWh) entre dois instantes locais, separada por origem. Fim exclusivo.</summary>
    Task<EnergySummary> GetEnergyAsync(DateTime fromLocal, DateTime toLocal, CancellationToken ct = default);

    /// <summary>Consumo e custo de cada um dos 12 meses do ano. Registro sem tarifa gravada usa <paramref name="fallbackRate"/>.</summary>
    Task<MonthTotal[]> GetMonthlyAsync(int year, double fallbackRate, CancellationToken ct = default);

    /// <summary>Primeiro e último registro do banco, ou nulo se ainda não há nenhum.</summary>
    Task<DataBounds?> GetDataBoundsAsync(CancellationToken ct = default);
}
