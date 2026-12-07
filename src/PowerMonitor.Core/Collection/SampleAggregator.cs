using PowerMonitor.Core.Models;

namespace PowerMonitor.Core.Collection;

/// <summary>
/// Junta as leituras rápidas (a cada 1 a 5 s) em uma média ponderada pelo tempo real decorrido.
/// Lacunas grandes (PC suspenso, programa parado) não são contadas como consumo.
/// </summary>
public sealed class SampleAggregator
{
    private readonly double _maxGapSeconds;
    private DateTime? _lastTime;
    private double _wattSeconds, _seconds;
    private double _cpuWs, _gpuWs, _restWs, _lossWs, _screenWs, _internalWs, _breakdownSeconds;
    private bool _hasInternal; // alguma leitura trouxe consumo interno (modo Notebook); no desktop fica null
    private PowerOrigin _origin = PowerOrigin.Estimated;
    private bool _onBattery;
    private string _source = "";

    public SampleAggregator(double maxGapSeconds = 10) => _maxGapSeconds = maxGapSeconds;

    public double PendingSeconds => _seconds;

    /// <summary>
    /// Soma a leitura ao intervalo atual. Se a origem mudou (estimado para medido, ou o contrário) ou o notebook
    /// passou da tomada para a bateria (ou o contrário), fecha o intervalo anterior e o devolve, para que os dois
    /// tipos de dado nunca se misturem no mesmo registro.
    /// </summary>
    public PowerSample? Add(PowerReading r, string source)
    {
        PowerSample? closed = null;
        if (_seconds > 0 && (r.Origin != _origin || r.OnBattery != _onBattery))
        {
            closed = Flush();
            _lastTime = r.Timestamp; // o instante entre as duas situações não é contado
        }

        if (_lastTime is { } last)
        {
            var dt = Math.Min((r.Timestamp - last).TotalSeconds, _maxGapSeconds);
            if (dt > 0)
            {
                _seconds += dt;
                _wattSeconds += r.Watts * dt;
                if (r.InternalWatts is { } internalW) { _internalWs += internalW * dt; _hasInternal = true; }
                if (r.Breakdown is { } b)
                {
                    _cpuWs += b.CpuW * dt;
                    _gpuWs += b.GpuW * dt;
                    _restWs += b.RestW * dt;
                    _lossWs += b.LossW * dt;
                    _screenWs += b.ScreenW * dt;
                    _breakdownSeconds += dt;
                }
            }
        }
        _lastTime = r.Timestamp;
        _origin = r.Origin;
        _onBattery = r.OnBattery;
        _source = source;
        return closed;
    }

    /// <summary>Fecha o intervalo atual e devolve a amostra (ou null se não há nada acumulado).</summary>
    public PowerSample? Flush()
    {
        if (_seconds <= 0 || _lastTime is null) return null;
        var end = _lastTime.Value;

        double? Mean(double ws) => _breakdownSeconds > 0 ? ws / _breakdownSeconds : null;

        var sample = new PowerSample(
            new DateTimeOffset(end), _wattSeconds / _seconds, _seconds, _origin, _source,
            Mean(_cpuWs), Mean(_gpuWs), Mean(_restWs), Mean(_lossWs),
            null, null, null, _onBattery, Mean(_screenWs),
            _hasInternal && _seconds > 0 ? _internalWs / _seconds : null);

        _wattSeconds = _seconds = 0;
        _cpuWs = _gpuWs = _restWs = _lossWs = _screenWs = _internalWs = _breakdownSeconds = 0;
        _hasInternal = false;
        return sample;
    }
}
