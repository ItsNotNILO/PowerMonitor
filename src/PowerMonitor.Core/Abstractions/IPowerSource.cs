using PowerMonitor.Core.Models;

namespace PowerMonitor.Core.Abstractions;

/// <summary>
/// Fonte de dados de potência. Hoje: estimativa por software. Depois: tomada inteligente
/// (Shelly, Tapo/Kasa, Tuya, Sonoff, Home Assistant), criando só uma nova implementação.
/// </summary>
public interface IPowerSource
{
    string Name { get; }
    PowerOrigin Origin { get; }
    Task<PowerReading?> ReadAsync(CancellationToken ct = default);
}
