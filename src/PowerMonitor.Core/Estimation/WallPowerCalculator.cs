using PowerMonitor.Core.Models;

namespace PowerMonitor.Core.Estimation;

public static class WallPowerCalculator
{
    /// <summary>consumo na tomada = (CPU + GPU + resto) ÷ eficiência da fonte.</summary>
    public static PowerReading Compute(
        DateTime timestamp,
        double cpuW, string cpuSource,
        double gpuW, string gpuSource,
        double restW, double efficiency)
        => Compute(timestamp, cpuW, cpuSource, gpuW, gpuSource, restW, efficiency, 0, 0);

    /// <summary>
    /// Consumo na tomada no modo Notebook: (CPU + GPU + resto + tela + carga da bateria) ÷ eficiência do carregador.
    /// A perda é o que sobra: parede − (CPU + GPU + resto + tela + carga). Sem tela e sem carga, é a fórmula do desktop.
    /// </summary>
    public static PowerReading Compute(
        DateTime timestamp,
        double cpuW, string cpuSource,
        double gpuW, string gpuSource,
        double restW, double efficiency,
        double screenW, double chargeW)
    {
        var eff = Math.Clamp(efficiency, 0.5, 1.0);
        var dc = cpuW + gpuW + restW + screenW + chargeW;
        var wall = dc / eff;
        var breakdown = new PowerBreakdown(cpuW, cpuSource, gpuW, gpuSource, restW, wall - dc, screenW, chargeW);
        return new PowerReading(timestamp, wall, PowerOrigin.Estimated, breakdown);
    }
}
