using System.Diagnostics;
using System.Globalization;
using System.Management;
using LibreHardwareMonitor.Hardware;
using PowerMonitor.Core.Abstractions;
using PowerMonitor.Core.Estimation;
using PowerMonitor.Core.Models;

namespace PowerMonitor.Sensors;

/// <summary>Fase 1: estimativa por software. CPU e GPU lidas dos sensores; resto estimado pelo inventário.</summary>
public sealed class SoftwarePowerSource : IPowerSource, IDisposable
{
    private readonly Computer _pc;
    private readonly List<IHardware> _all;
    private readonly HardwareInventory _inventory;
    private readonly EstimationConfig _config;
    private readonly ProbeResult _probe;
    private const double GpuNoSensorW = 10; // placa de vídeo dedicada sem sensor legível: estimativa fixa de repouso

    public SoftwarePowerSource(HardwareInventory inventory, EstimationConfig config, double efficiency = 0.85)
    {
        _inventory = inventory;
        _config = config;
        Efficiency = efficiency;
        RestW = RestEstimator.Estimate(inventory, config).TotalW;

        _probe = HardwareProbe.Get(); // só os sensores que a sonda mostrou serem seguros
        _pc = new Computer { IsCpuEnabled = _probe.CpuOk, IsGpuEnabled = _probe.GpuOk };
        _pc.Open();
        _all = _pc.Hardware.SelectMany(Flatten).ToList();
    }

    public string Name => "Estimativa por software (LibreHardwareMonitor)";
    public PowerOrigin Origin => PowerOrigin.Estimated;

    /// <summary>Eficiência da fonte (0,50 a 1,00). Ajustável nas configurações.</summary>
    public double Efficiency { get; set; }

    /// <summary>Se definido, a eficiência vem da curva da fonte (potência + certificação) e não do valor fixo.</summary>
    public PsuProfile? Psu { get; set; }

    /// <summary>Consumo estimado do "resto" (placa-mãe, RAM, discos, ventoinhas), em watts DC.</summary>
    public double RestW { get; }

    // ---------- Etapa B (modo Notebook): a MainWindow aplica as configurações e injeta os fatos atuais ----------
    /// <summary>True quando o modo resolvido é Notebook (o MainWindow resolve "auto" com o diagnóstico).</summary>
    public bool NotebookMode { get; set; }

    /// <summary>Eficiência do carregador (0,50 a 1,00). Só vale no modo Notebook; no desktop vale Efficiency/Psu.</summary>
    public double ChargerEfficiency { get; set; } = 0.85;

    /// <summary>Tamanho da tela em polegadas, para a estimativa da tela (null = 15,6", o mais comum).</summary>
    public double? ScreenSizeInches { get; set; }

    /// <summary>Estimar a tela pelo brilho (false = a tela fica fora do cálculo).</summary>
    public bool EstimateScreenByBrightness { get; set; } = true;

    /// <summary>Não contar o consumo na bateria na conta de luz (false = conta o consumo interno como se fosse da tomada).</summary>
    public bool ExcludeBatteryConsumption { get; set; } = true;

    /// <summary>
    /// Fatos atuais da bateria e da tela, lidos uma só vez pela MainWindow (ComputerFactsReader) e injetados aqui.
    /// Null = ainda sem leitura: o cálculo trata como tomada/bateria não informada (parcial), sem ler o WMI de novo.
    /// </summary>
    public NotebookFacts? CurrentFacts { get; set; }

    /// <summary>Aplica as configurações do modo Notebook de uma vez (chamado pelo MainWindow ao salvar as configurações).</summary>
    public void ApplyNotebookSettings(PowerMonitor.Core.Settings.AppSettings settings, bool notebookMode)
    {
        NotebookMode = notebookMode;
        ChargerEfficiency = settings.ChargerEfficiency;
        ScreenSizeInches = settings.ScreenSizeInches;
        EstimateScreenByBrightness = settings.EstimateScreenByBrightness;
        ExcludeBatteryConsumption = settings.ExcludeBatteryConsumption;
        // Etapa C: o valor calibrado guardado vale até o coletor aprender um novo (≥ 20 amostras válidas).
        _calibratedFromSettings = settings.RestCalibratedW;
        // A base persistida só é inicializada uma vez: ApplyNotebookSettings é chamado a cada SaveSettingsAsync,
        // e re-inicializar aqui dobraria a contagem (a base guardada já inclui as amostras em memória). Um reset
        // (0 amostras, sem valor) nas configurações recomeça a base — o botão "Redefinir calibração" já limpa
        // o coletor antes de salvar, então este ramo só vale se as configurações forem zeradas por outro caminho.
        if (!_calibrationBaseSet)
        {
            Calibration.InitializePersisted(settings.RestCalibrationSamples, settings.RestCalibratedW);
            _calibrationBaseSet = true;
        }
        else if (settings.RestCalibrationSamples == 0 && settings.RestCalibratedW is null && Calibration.TotalSamples > 0)
        {
            Calibration.Reset();
        }
    }

    // ---------- Etapa C (calibração do resto pela bateria): o coletor aprende com a descarga ----------
    /// <summary>Coletor da calibração (amostras válidas na bateria, mediana, clamp). Uma instância por fonte.</summary>
    public RestCalibration Calibration { get; } = new();

    private double? _calibratedFromSettings; // resto calibrado guardado nas configurações (vale entre execuções)
    private bool _calibrationBaseSet;        // a base persistida já foi inicializada no coletor

    /// <summary>
    /// Resto calibrado em vigor: o que o coletor aprendeu nesta execução (mediana de ≥ 20 amostras válidas) ou,
    /// sem ele, o valor guardado nas configurações. Null = sem calibração (vale o resto estimado RestW).
    /// </summary>
    public double? CalibratedRestW => Calibration.CalibratedRestW(RestW) ?? _calibratedFromSettings;

    /// <summary>Zera a calibração aprendida (valor guardado e amostras): a calibração recomeça do zero.</summary>
    public void ResetCalibration()
    {
        Calibration.Reset();
        _calibratedFromSettings = null;
        _calibrationBaseSet = false;
    }

    public async Task<PowerReading?> ReadAsync(CancellationToken ct = default)
    {
        foreach (var h in _all) h.Update();

        var (cpuW, cpuSrc) = ReadCpu();
        var (gpuW, gpuSrc) = await ReadGpuAsync(ct);

        if (NotebookMode)
        {
            // O cálculo do notebook precisa das mesmas configurações que ApplyNotebookSettings aplica; se a MainWindow
            // ainda não as aplicou (fonte criada antes das configurações), usa os padrões do AppSettings.
            var settings = new PowerMonitor.Core.Settings.AppSettings
            {
                ChargerEfficiencyPercent = ChargerEfficiency * 100,
                ScreenSizeInches = ScreenSizeInches,
                EstimateScreenByBrightness = EstimateScreenByBrightness,
                ExcludeBatteryConsumption = ExcludeBatteryConsumption
            };
            // Etapa C: no modo Notebook o resto calibrado substitui o estimado; no Desktop o resto continua RestW sempre.
            var effectiveRest = RestCalibration.EffectiveRestW(true, RestW, CalibratedRestW);
            var reading = NotebookPowerCalculator.Compute(DateTime.Now, cpuW, cpuSrc, gpuW, gpuSrc, effectiveRest, settings, CurrentFacts);
            // Na bateria, a descarga é a verdade de campo: alimenta o coletor para ele aprender o resto real. A
            // leitura parcial por divergência também alimenta — a divergência é justamente o sinal que a calibração
            // deve aprender. A validade é decidida dentro de Observe (amostra inválida é descartada, sem travar).
            if (CurrentFacts?.OnAc == false && CurrentFacts.DischargeW is { } dischargeW)
            {
                var brightnessKnown = EstimateScreenByBrightness && CurrentFacts.BrightnessPercent is not null;
                Calibration.Observe(reading.Timestamp, dischargeW, cpuW, cpuSrc, gpuW, gpuSrc,
                    reading.Breakdown?.ScreenW ?? 0, brightnessKnown, RestW);
            }
            return reading;
        }

        var dc = cpuW + gpuW + RestW;
        var eff = Psu is { } psu ? PsuCurve.Efficiency(dc, psu) : Efficiency;
        return WallPowerCalculator.Compute(DateTime.Now, cpuW, cpuSrc, gpuW, gpuSrc, RestW, eff);
    }

    private (double Watts, string Source) ReadCpu()
    {
        var cpu = _all.FirstOrDefault(h => h.HardwareType == HardwareType.Cpu);

        var pkg = cpu?.Sensors.FirstOrDefault(s =>
            s.SensorType == SensorType.Power &&
            s.Name.Contains("Package", StringComparison.OrdinalIgnoreCase));
        if (pkg?.Value is float w && w > 0) return (w, "sensor");

        // Plano B: uso da CPU × TDP × fator.
        var load = cpu is null
            ? CpuLoadFromWindows() // sensores da CPU desativados pela sonda: uso da CPU pelo contador do Windows
            : (double)(cpu.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Load && s.Name == "CPU Total")?.Value ?? 0f);
        var tdp = _inventory.Cpu.TdpWatts ?? _config.DefaultCpuTdpW;
        var est = Math.Max(_config.CpuIdleW, tdp * _config.CpuPptFactor * load / 100.0);
        return (est, cpu is null ? "estimado (uso x TDP, via Windows)" : "estimado (uso x TDP)");
    }

    private static double CpuLoadFromWindows()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\cimv2",
                "SELECT PercentProcessorTime FROM Win32_PerfFormattedData_PerfOS_Processor WHERE Name='_Total'");
            foreach (ManagementBaseObject item in searcher.Get())
            {
                using (item) return Convert.ToDouble(item["PercentProcessorTime"], CultureInfo.InvariantCulture);
            }
        }
        catch
        {
            // contador indisponível: considera a CPU em repouso
        }
        return 0;
    }

    private async Task<(double Watts, string Source)> ReadGpuAsync(CancellationToken ct)
    {
        if (!_probe.GpuOk)
        {
            // sensores da placa de vídeo desativados pela sonda: com placa dedicada, usa uma estimativa fixa de repouso
            return _inventory.Gpus.Any(g => g.Kind == "Dedicada") ? (GpuNoSensorW, "estimado (GPU sem sensor)") : (0, "sem GPU");
        }

        var gpus = _all.Where(h => h.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel).ToList();
        if (gpus.Count == 0) return (0, "sem GPU");

        double total = 0;
        var missingNvidia = false;
        foreach (var g in gpus)
        {
            var power = g.Sensors
                .Where(s => s.SensorType == SensorType.Power && s.Value is > 0)
                .OrderByDescending(s => s.Name.Contains("Package", StringComparison.OrdinalIgnoreCase))
                .FirstOrDefault();

            if (power?.Value is float w) total += w;
            else if (g.HardwareType == HardwareType.GpuNvidia) missingNvidia = true;
        }

        // Plano B para Nvidia: nvidia-smi (vem com o driver).
        if (missingNvidia && await NvidiaSmiWattsAsync(ct) is { } smi) return (total + smi, "nvidia-smi");

        return total > 0 ? (total, "sensor") : (0, "indisponível");
    }

    private static async Task<double?> NvidiaSmiWattsAsync(CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo("nvidia-smi", "--query-gpu=power.draw --format=csv,noheader,nounits")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p is null) return null;

            var text = await p.StandardOutput.ReadToEndAsync(ct);
            await p.WaitForExitAsync(ct);

            var values = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(l => double.TryParse(l, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : (double?)null)
                .Where(v => v.HasValue)
                .Select(v => v!.Value)
                .ToList();
            return values.Count > 0 ? values.Sum() : null;
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    private static IEnumerable<IHardware> Flatten(IHardware h)
    {
        yield return h;
        foreach (var sub in h.SubHardware)
            foreach (var x in Flatten(sub))
                yield return x;
    }

    public void Dispose() => _pc.Close();
}
