using PowerMonitor.Core.Diagnostics;
using PowerMonitor.Core.Models;
using PowerMonitor.Core.Settings;

namespace PowerMonitor.Core.Estimation;

/// <summary>
/// Fatos da bateria e da tela no instante da leitura. Quem lê é o MainWindow (uma só leitura, a cada 5 s, via
/// ComputerFactsReader); a fonte de estimativa só recebe estes valores prontos, nunca lê o WMI uma segunda vez.
/// Nulo = não informado (nunca inventado).
/// </summary>
public sealed record NotebookFacts(
    bool? OnAc,
    double? ChargeW,
    double? DischargeW,
    int? BrightnessPercent,
    bool BatteryPresent,
    int? BatteryPercent = null);

/// <summary>
/// Cálculo do modo Notebook (Fase 3, Etapa B). Puro: não toca em Windows nem em sensores, por isso é testado sem hardware.
///
/// Fórmulas (parede = consumo na tomada, o que entra na conta de luz):
///   tela = TelaMax(tamanho) × (0,35 + 0,65 × brilho%)   — só se estimar a tela pelo brilho estiver ligado
///   DC interno = CPU + GPU + resto + tela
///   na tomada:  parede = (DC interno + carga da bateria) ÷ eficiência do carregador
///   na bateria: parede = 0 (se "não contar consumo na bateria" estiver ligado); o consumo interno continua em
///               InternalWatts e a taxa de descarga é a referência do consumo real naquele instante.
/// Sem brilho ou sem taxa de carga/descarga, a leitura fica parcial (IsPartial) e usa só o que foi informado.
/// Na bateria, a taxa de descarga é a verdade de campo do consumo total: se o DC estimado divergir dela além da
/// tolerância (5 W ou 25%), a leitura também fica parcial — somar a tela cheia por cima de uma CPU já superestimada
/// só piora o erro. Caso real (NOTEBOOK-TESTE, diagnóstico de 04/12/2026): descarga 45,5 W com CPU estimada em 39,2 W
/// deixa só 6,3 W para tela + resto; a Etapa C vai decidir o que fazer com essa divergência (ver RealRestWatts).
/// </summary>
public static class NotebookPowerCalculator
{
    /// <summary>
    /// Tolerância da divergência entre o DC estimado e a descarga medida, na bateria: 5 W ou 25% da descarga.
    /// Acima disso, a leitura é parcial (os componentes estimados não fecham com a medida).
    /// </summary>
    public const double DivergenceToleranceWatts = 5;
    public const double DivergenceToleranceFraction = 0.25;

    /// <summary>
    /// Resto real, para a calibração da Etapa C: descarga − CPU − GPU − tela. Quando dá negativo, as estimativas
    /// (CPU por uso × TDP ou tela) estão superestimadas naquele instante — a calibração deve descartar a amostra,
    /// nunca guardar um resto negativo. Ex.: NOTEBOOK-TESTE: 45,5 − 39,2 − 0 − 9 = −2,7 W.
    /// </summary>
    public static double RealRestWatts(double dischargeW, double cpuW, double gpuW, double screenW) =>
        dischargeW - cpuW - gpuW - screenW;
    /// <summary>Resolve o modo: "notebook" e "desktop" valem o que o usuário escolheu; "auto" usa a sugestão do diagnóstico.</summary>
    public static bool IsNotebookMode(AppSettings settings, ComputerFacts? facts) =>
        settings.NormalizedDeviceMode switch
        {
            "notebook" => true,
            "desktop" => false,
            _ => facts is not null && ComputerDiagnostics.SuggestNotebook(facts)
        };

    /// <summary>Resolve o modo sem fatos (antes da primeira leitura do diagnóstico): "auto" vale desktop até os fatos chegarem.</summary>
    public static bool IsNotebookMode(AppSettings settings) => settings.NormalizedDeviceMode == "notebook";

    /// <summary>
    /// Potência máxima da tela a 100% de brilho, pela tabela inicial da Etapa B (valores de partida, a validar no
    /// notebook real; a Etapa C existe para corrigir o "resto", não a tela). Sem tamanho informado, usa 15,6" (9 W).
    /// </summary>
    public static double ScreenMaxWatts(double? screenSizeInches) => screenSizeInches switch
    {
        null => 9,
        <= 13.5 => 6,   // 13,3"
        <= 14.5 => 7,   // 14"
        <= 16.0 => 9,   // 15,6"
        _ => 12         // 17,3" ou maior
    };

    /// <summary>
    /// Estima a tela pelo brilho: TelaMax × (0,35 + 0,65 × brilho%). O piso de 35% é o backlight e a eletrônica da
    /// tela, que nunca zeram. Sem brilho informado, devolve null (parcial) em vez de inventar um brilho.
    /// </summary>
    public static double? EstimateScreenWatts(double? screenSizeInches, int? brightnessPercent)
    {
        if (brightnessPercent is null) return null;
        var brightness = Math.Clamp(brightnessPercent.Value, 0, 100) / 100.0;
        return ScreenMaxWatts(screenSizeInches) * (0.35 + 0.65 * brightness);
    }

    /// <summary>
    /// Calcula a leitura do notebook a partir de CPU, GPU e resto já lidos/estimados (os mesmos do modo Desktop).
    /// <paramref name="facts"/> pode ser null (antes da primeira leitura): trata como tomada/bateria não informada.
    /// </summary>
    public static PowerReading Compute(
        DateTime timestamp,
        double cpuW, string cpuSource,
        double gpuW, string gpuSource,
        double restW,
        AppSettings settings,
        NotebookFacts? facts)
    {
        var estimateScreen = settings.EstimateScreenByBrightness;
        var screen = estimateScreen ? EstimateScreenWatts(settings.ScreenSizeInches, facts?.BrightnessPercent) : 0;
        var partial = estimateScreen && screen is null; // brilho não informado: a tela fica fora, sem inventar
        var screenW = screen ?? 0;
        var dc = cpuW + gpuW + restW + screenW;
        var eff = settings.ChargerEfficiency;

        // Na bateria: a parede é 0 para a conta (se a opção estiver ligada); o consumo interno continua calculado.
        if (facts?.OnAc == false)
        {
            if (facts.DischargeW is null) partial = true; // sem a taxa, não há referência do consumo real
            // Com a taxa informada, ela é a verdade de campo: divergência além da tolerância marca a leitura
            // como parcial (não se corrige o valor aqui; a Etapa C decide o que aprender com a divergência).
            else if (Math.Abs(dc - facts.DischargeW.Value) > Math.Max(DivergenceToleranceWatts, DivergenceToleranceFraction * facts.DischargeW.Value))
                partial = true;
            var wall = settings.ExcludeBatteryConsumption ? 0 : dc / eff;
            var breakdown = new PowerBreakdown(cpuW, cpuSource, gpuW, gpuSource, restW, 0, screenW, 0);
            return new PowerReading(timestamp, wall, PowerOrigin.Estimated, breakdown, true, dc, partial);
        }

        // Na tomada (ou tomada/bateria não informada): a carga da bateria entra na conta, porque sai da tomada.
        var charge = facts?.ChargeW ?? 0;
        if (facts?.OnAc == true && facts.BatteryPresent && facts.ChargeW is null && facts.BatteryPercent is not >= 99)
            partial = true; // sem taxa e sem saber que a bateria está cheia: pode estar carregando; a carga fica fora, sem inventar
        if (facts?.OnAc is null) partial = true; // não se sabe se está na tomada ou na bateria
        var reading = WallPowerCalculator.Compute(timestamp, cpuW, cpuSource, gpuW, gpuSource, restW, eff, screenW, charge);
        return reading with { OnBattery = false, InternalWatts = dc, IsPartial = partial };
    }
}
