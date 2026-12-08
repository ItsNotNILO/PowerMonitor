using PowerMonitor.Core.Models;

namespace PowerMonitor.Core.Estimation;

/// <summary>
/// 13.24: reescala do breakdown estimado para o total medido do PC, para a rosca "Para onde vão os watts"
/// funcionar no desktop medido por tomada. O total continua sendo o medido — ele é a verdade. Os componentes
/// estimados (CPU, GPU, resto, tela, carga) são multiplicados pelo fator (total medido do PC ÷ parede
/// estimada) e o LossW vira o resíduo (medido − componentes reescalados), para as fatias somarem exatamente
/// o total medido. As fontes (CpuSource/GpuSource) são preservadas, então CPU/GPU continuam marcadas
/// "(estimativa)" pela regra existente. O monitor estimado (13.8) e outros aparelhos ficam fora: a rosca é
/// dos componentes do PC. Lógica pura, sem banco nem rede — testável sem Windows.
/// </summary>
public static class MeasuredBreakdown
{
    /// <summary>
    /// Reescala o breakdown da leitura estimada para o total medido do PC. Devolve null quando não há o que
    /// reescalar: sem breakdown, leitura na bateria (a estimativa é de descarga, não de parede), parede
    /// estimada sem valor positivo, medido negativo ou qualquer valor não finito — nesses casos o snapshot
    /// sai com Breakdown null, como antes (rosca vazia, sem regressão).
    /// </summary>
    public static PowerBreakdown? Rescale(double measuredPcWatts, PowerReading estimated)
    {
        var b = estimated.Breakdown;
        if (b is null) return null;
        if (estimated.OnBattery) return null;
        if (!double.IsFinite(measuredPcWatts) || !double.IsFinite(estimated.Watts)) return null;
        if (estimated.Watts <= 0 || measuredPcWatts < 0) return null;
        if (!double.IsFinite(b.CpuW) || !double.IsFinite(b.GpuW) || !double.IsFinite(b.RestW)
            || !double.IsFinite(b.ScreenW) || !double.IsFinite(b.ChargeW)) return null;
        var factor = measuredPcWatts / estimated.Watts;
        double Scale(double w) => Math.Max(0, w * factor);
        var cpu = Scale(b.CpuW);
        var gpu = Scale(b.GpuW);
        var rest = Scale(b.RestW);
        var screen = Scale(b.ScreenW);
        var charge = Scale(b.ChargeW);
        // LossW não é reescalado: é o resíduo, para as fatias fecharem exatamente com o total medido.
        var loss = Math.Max(0, measuredPcWatts - (cpu + gpu + rest + screen + charge));
        return new PowerBreakdown(cpu, b.CpuSource, gpu, b.GpuSource, rest, loss, screen, charge);
    }
}
