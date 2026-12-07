namespace PowerMonitor.Core.Estimation;

/// <summary>
/// Calibração do "resto" pela bateria (Fase 3, Etapa C). Pura: não toca em Windows nem em sensores, por isso é
/// testada sem hardware.
///
/// Ideia: na bateria, a taxa de descarga é a verdade de campo do consumo total em DC — descarga ≈ CPU + GPU +
/// tela + resto. Logo, resto_real = descarga − CPU − GPU − tela (NotebookPowerCalculator.RealRestWatts). Quando
/// amostras válidas bastantes concordam, a mediana delas vira o resto calibrado e substitui o resto estimado no
/// modo Notebook (nunca no Desktop).
///
/// Só entram amostras válidas: na bateria (quem chama garante), descarga &gt; 0, CPU lida do sensor (nunca
/// estimada por uso × TDP), GPU lida do sensor ou do nvidia-smi (ou sem GPU, com 0 W), brilho informado e tela
/// estimada pelo brilho, descarga estável (±10% por ≥ 60 s) e resto_real &gt; 0. Amostra inválida é descartada
/// silenciosamente (Observe devolve false), sem exceção. Ex.: NOTEBOOK-TESTE, 45,5 − 39,2 − 0 − 9 = −2,7 W, é
/// rejeitado duas vezes — CPU por TDP e resto negativo.
///
/// ATENÇÃO: a tela entra na conta antes do resto, com a tabela da Etapa B. Se a tabela da tela mudar no futuro,
/// o erro da tela que hoje vai parar no resto muda junto — a calibração deve ser invalidada (redefinida) nessa
/// hora, ou o resto calibrado passa a carregar o erro da tabela nova.
/// </summary>
public sealed class RestCalibration
{
    /// <summary>Amostras válidas em memória para aplicar a calibração.</summary>
    public const int MinSamples = 20;

    /// <summary>Ajuste máximo: o calibrado fica entre 50% e 150% do resto estimado (nunca zera nem negativiza).</summary>
    public const double MaxAdjustmentFraction = 0.5;

    /// <summary>Estabilidade da descarga: desvio máximo de 10% da referência da corrida estável.</summary>
    public const double StabilityFraction = 0.10;

    /// <summary>Estabilidade da descarga: a corrida estável precisa durar pelo menos 60 s.</summary>
    public const double StabilitySeconds = 60;

    /// <summary>Amostras guardadas em memória (as mais antigas são descartadas quando passa daqui).</summary>
    public const int MaxSamples = 200;

    private readonly List<double> _samples = new();
    private int _acceptedSamples;           // válidas aceitas nesta execução (não diminui quando o limite descarta as mais antigas da memória)
    private int _persistedSamples;          // base guardada no banco (amostras de execuções anteriores)
    private double? _persistedCalibratedW;  // valor calibrado guardado no banco (vale até haver mediana nova)
    private double? _stableReferenceW;      // descarga de referência da corrida estável atual
    private DateTime _stableSince;          // quando a corrida estável atual começou
    private double? _lastRestEstimatedW;    // resto estimado da última amostra válida (base do clamp)
    private int _savedTotalSamples;         // total na última vez que a calibração foi guardada
    private double? _savedCalibratedW;      // calibrado na última vez que a calibração foi guardada

    /// <summary>Amostras válidas em memória (nesta execução).</summary>
    public int ValidSamples => _samples.Count;

    /// <summary>
    /// Amostras no total: base persistida + válidas aceitas nesta execução. Não diminui quando o limite de
    /// memória descarta as mais antigas (a janela da mediana é que fica em 200); é o contador de progresso
    /// que o painel e o diagnóstico mostram e que vai para o banco.
    /// </summary>
    public int TotalSamples => _persistedSamples + _acceptedSamples;

    /// <summary>True quando há amostras bastantes em memória para aplicar a calibração.</summary>
    public bool HasCalibration => _samples.Count >= MinSamples;

    /// <summary>
    /// Calibrado em vigor: a mediana nova quando há ≥ 20 amostras válidas em memória; sem ela, o valor guardado
    /// (o que sobreviveu a reiniciar o programa). É o que a fonte usa e o que vai para o banco.
    /// </summary>
    public double? CurrentCalibratedW =>
        _lastRestEstimatedW is { } r ? CalibratedRestW(r) ?? _persistedCalibratedW : _persistedCalibratedW;

    /// <summary>
    /// True quando há algo novo para guardar no banco (amostras ou valor calibrado diferentes do que foi
    /// guardado por último). Quem persiste compara, salva e chama MarkSaved().
    /// </summary>
    public bool Changed => TotalSamples != _savedTotalSamples || CurrentCalibratedW != _savedCalibratedW;

    /// <summary>
    /// Base persistida (amostras e valor calibrado guardados no banco). Chamado uma vez, quando as configurações
    /// são aplicadas pela primeira vez — a lista em memória não é zerada nas aplicações seguintes, para a
    /// contagem não dobrar. Um reset (0 amostras, sem valor) volta a base para zero.
    /// </summary>
    public void InitializePersisted(int samples, double? calibratedW = null)
    {
        _persistedSamples = Math.Max(0, samples);
        _persistedCalibratedW = calibratedW;
        _savedTotalSamples = _persistedSamples;
        _savedCalibratedW = calibratedW;
    }

    /// <summary>
    /// Observa uma leitura na bateria e, se ela for válida, guarda o resto_real. Amostra inválida é descartada
    /// silenciosamente (devolve false). Quem chama garante que o notebook está na bateria.
    /// </summary>
    public bool Observe(
        DateTime timestamp, double dischargeW,
        double cpuW, string cpuSource,
        double gpuW, string gpuSource,
        double screenW, bool brightnessKnown,
        double restEstimatedW)
    {
        if (dischargeW <= 0) return false; // sem descarga não há verdade de campo

        // Estabilidade: acompanha uma "corrida estável" — referência = primeira descarga da corrida. Se a descarga
        // nova desviar mais de 10% da referência, a corrida recomeça com ela (e a amostra é descartada: a corrida
        // nova tem 0 s). A amostra só é estável quando a corrida dura ≥ 60 s e o valor atual está dentro de ±10%.
        if (_stableReferenceW is null
            || Math.Abs(dischargeW - _stableReferenceW.Value) > StabilityFraction * _stableReferenceW.Value)
        {
            _stableReferenceW = dischargeW;
            _stableSince = timestamp;
            return false;
        }
        if ((timestamp - _stableSince).TotalSeconds < StabilitySeconds) return false;

        // Só entram amostras em que cada parcela é medida (ou a tela é estimada pelo brilho informado): uma
        // parcela estimada por cima entraria no resto_real e falsearia a calibração.
        if (cpuSource != "sensor") return false; // CPU por uso × TDP: superestima e já falseou o NOTEBOOK-TESTE
        var gpuOk = gpuSource is "sensor" or "nvidia-smi" || (gpuSource == "sem GPU" && gpuW == 0);
        if (!gpuOk) return false; // GPU estimada, sem sensor ou indisponível
        if (!brightnessKnown) return false; // sem brilho (ou sem estimar a tela pelo brilho), a tela real entraria no resto

        var restReal = NotebookPowerCalculator.RealRestWatts(dischargeW, cpuW, gpuW, screenW);
        if (restReal <= 0) return false; // resto negativo ou zero: as estimativas estão superestimadas; nunca guardar

        _samples.Add(restReal);
        _acceptedSamples++; // conta mesmo quando o limite abaixo descarta a amostra da memória
        if (_samples.Count > MaxSamples) _samples.RemoveAt(0); // descarta as mais antigas (só da janela da mediana)
        _lastRestEstimatedW = restEstimatedW;
        return true;
    }

    /// <summary>
    /// Resto calibrado: a mediana dos resto_real válidos (robusta a picos), limitada a ±50% do resto estimado.
    /// Null quando há menos de 20 amostras válidas em memória ou o resto estimado não é positivo.
    /// </summary>
    public double? CalibratedRestW(double restEstimatedW)
    {
        if (_samples.Count < MinSamples || restEstimatedW <= 0) return null;
        var median = Median(_samples);
        return Math.Clamp(median, (1 - MaxAdjustmentFraction) * restEstimatedW, (1 + MaxAdjustmentFraction) * restEstimatedW);
    }

    /// <summary>
    /// Resto efetivo no cálculo: no modo Notebook vale o calibrado (quando há); no Desktop, sempre o estimado.
    /// É a regra que a fonte de estimativa usa — e a que o autoteste confere sem hardware.
    /// </summary>
    public static double EffectiveRestW(bool notebookMode, double restEstimated, double? calibrated) =>
        notebookMode && calibrated is { } c ? c : restEstimated;

    /// <summary>Marca a calibração atual como guardada (depois de persistir): Changed volta a false.</summary>
    public void MarkSaved()
    {
        _savedTotalSamples = TotalSamples;
        _savedCalibratedW = CurrentCalibratedW;
    }

    /// <summary>Limpa a lista em memória, a base persistida e a corrida estável: a calibração recomeça do zero.</summary>
    public void Reset()
    {
        _samples.Clear();
        _acceptedSamples = 0;
        _persistedSamples = 0;
        _persistedCalibratedW = null;
        _stableReferenceW = null;
        _lastRestEstimatedW = null;
        _savedTotalSamples = 0;
        _savedCalibratedW = null;
    }

    private static double Median(List<double> values)
    {
        var sorted = values.OrderBy(v => v).ToList();
        var mid = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2.0;
    }
}
