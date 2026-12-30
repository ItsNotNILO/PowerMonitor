using PowerMonitor.Core.Abstractions;
using PowerMonitor.Core.Estimation;
using PowerMonitor.Core.Models;
using PowerMonitor.Core.Plugs;

namespace PowerMonitor.Core.Collection;

public sealed record PlugStatus(PlugConfig Plug, double? Watts, bool Online);

/// <summary>
/// Uma leitura de todas as fontes: cada tomada e o total. TotalWatts é o consumo na tomada. No modo Notebook,
/// OnBattery diz que o PC estava na bateria e InternalWatts é o consumo interno (o que o notebook puxava),
/// para o painel mostrar a divisão tomada / bateria. EstimatedMonitorWatts é o monitor estimado neste ciclo
/// (13.8, valor fixo configurado; null quando não há monitor estimado ou o PC está na bateria).
/// </summary>
public sealed record EngineSnapshot(
    DateTime Timestamp,
    IReadOnlyList<PlugStatus> Plugs,
    double TotalWatts,
    PowerOrigin Origin,
    PowerBreakdown? Breakdown,
    string SourceName,
    bool OnBattery = false,
    double? InternalWatts = null,
    bool IsPartial = false,
    double? EstimatedMonitorWatts = null);

/// <summary>
/// Lê todas as tomadas cadastradas (em paralelo) e grava uma série de registros para cada uma, com o nome dela.
/// Cada tomada tem uma função: "Mede o PC" (padrão) ou "Outro aparelho". Total = PC + outros aparelhos, sem contar em dobro:
/// - alguma tomada "Mede o PC" responde: o PC é medido (soma dessas tomadas); o total NÃO é estimado, mas o estimador
///   roda no mesmo ciclo só para detalhar os componentes do PC, reescalados para o total medido (13.24), e o selo
///   continua Medido — é isso que alimenta a rosca "Para onde vão os watts" no desktop medido;
/// - nenhuma tomada "Mede o PC" responde (não existe, ou todas ficaram sem resposta): estima o PC escaneado, mesmo com
///   outros aparelhos medidos, e o total é o PC estimado mais os outros aparelhos que respondem.
/// Estimado e medido ficam sempre em registros separados.
/// Monitor estimado (13.8): com watts fixos configurados, o monitor soma ao total enquanto o PC estiver ligado
/// (há uma leitura dele), numa série própria ("Monitor (estimado)"); na bateria não conta.
/// </summary>
public sealed class MeasurementEngine
{
    private sealed class PlugRuntime
    {
        public PlugRuntime(PlugConfig config, IPowerSource source, SampleAggregator aggregator, string signature)
        {
            Config = config;
            Source = source;
            Aggregator = aggregator;
            Signature = signature;
        }

        public PlugConfig Config { get; set; }
        public IPowerSource Source { get; }
        public SampleAggregator Aggregator { get; }
        public string Signature { get; }
        public int Failures { get; set; }
        public bool Online { get; set; }
        public double? LastWatts { get; set; }
        public DateTime NextTryUtc { get; set; } = DateTime.MinValue;
    }

    private readonly IPowerSource _estimator;
    private readonly IPowerRepository _repository;
    private readonly TimeSpan _readEvery;
    private readonly TimeSpan _saveEvery;
    private readonly Func<IReadOnlyList<PlugConfig>> _plugsProvider;
    private readonly Func<double?>? _tariffProvider;
    private readonly Func<double?>? _estimatedMonitorWattsProvider;
    private readonly int _failuresBeforeOffline;
    private readonly TimeSpan _offlineRetry;
    private readonly double _maxGapSeconds;
    private readonly TimeSpan _readTimeout;
    private readonly SampleAggregator _estimateAggregator;
    private readonly SampleAggregator _monitorAggregator; // 13.8: série própria do monitor estimado
    private readonly Dictionary<string, PlugRuntime> _runtimes = new();
    private int _pcFailedLoops; // ciclos seguidos com tomada "Mede o PC" cadastrada e nenhuma respondendo
    private volatile Dictionary<string, PlugRuntime> _published = new(); // cópia das tomadas para quem consulta de fora do laço do motor

    public MeasurementEngine(
        IPowerSource estimator, IPowerRepository repository, TimeSpan readEvery, TimeSpan saveEvery,
        Func<IReadOnlyList<PlugConfig>> plugsProvider, Func<double?>? tariffProvider = null,
        int failuresBeforeOffline = 3, TimeSpan? offlineRetry = null, Func<double?>? estimatedMonitorWattsProvider = null)
    {
        _estimator = estimator;
        _repository = repository;
        _readEvery = readEvery;
        _saveEvery = saveEvery;
        _plugsProvider = plugsProvider;
        _tariffProvider = tariffProvider;
        _estimatedMonitorWattsProvider = estimatedMonitorWattsProvider;
        _failuresBeforeOffline = Math.Max(1, failuresBeforeOffline);
        _offlineRetry = offlineRetry ?? TimeSpan.FromSeconds(10);
        _maxGapSeconds = Math.Max(10, readEvery.TotalSeconds * 3);
        // uma tomada que não responde não pode segurar a leitura das outras (nem o total) por mais que isso
        _readTimeout = TimeSpan.FromSeconds(Math.Clamp(readEvery.TotalSeconds * 2, 1, 3));
        _estimateAggregator = new SampleAggregator(_maxGapSeconds);
        _monitorAggregator = new SampleAggregator(_maxGapSeconds);
    }

    public event Action<EngineSnapshot>? Reading;   // leitura ao vivo (para o painel)
    public event Action<PowerSample>? Saved;        // registro gravado
    public event Action<Exception>? Error;

    public async Task RunAsync(CancellationToken ct)
    {
        await _repository.InitializeAsync(ct);
        var lastSave = DateTime.Now;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var snapshot = await ReadOnceAsync(ct);
                    if (snapshot is not null) Reading?.Invoke(snapshot);
                    if (DateTime.Now - lastSave >= _saveEvery)
                    {
                        await SaveAllAsync();
                        lastSave = DateTime.Now;
                    }
                    await Task.Delay(_readEvery, ct);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    Error?.Invoke(ex);
                    try { await Task.Delay(_readEvery, ct); }
                    catch (OperationCanceledException) { break; }
                }
            }
        }
        finally
        {
            await SaveAllAsync(); // grava o que sobrou ao encerrar
        }
    }

    private async Task<EngineSnapshot?> ReadOnceAsync(CancellationToken ct)
    {
        await SyncRuntimesAsync(_plugsProvider());
        var now = DateTime.Now;

        if (_runtimes.Count == 0)
        {
            _pcFailedLoops = 0;
            return await EstimateAsync(now, Array.Empty<PlugStatus>(), ct); // sem tomadas: só estima o PC escaneado
        }

        var due = _runtimes.Values.Where(r => DateTime.UtcNow >= r.NextTryUtc).ToList();
        var results = await Task.WhenAll(due.Select(async r => (Runtime: r, Reading: await SafeReadAsync(r.Source, ct))));

        // Atualiza o estado das tomadas e guarda as leituras que responderam; a gravação nos agregadores
        // acontece depois de decidir o ramo, porque no ramo medido a leitura da tomada do PC ganha o
        // breakdown reescalado (13.24) antes de entrar no agregador.
        var successful = new List<(PlugRuntime Runtime, PowerReading Reading)>();
        foreach (var (runtime, reading) in results)
        {
            if (reading is not null)
            {
                runtime.Failures = 0;
                runtime.Online = true;
                runtime.LastWatts = reading.Watts;
                successful.Add((runtime, reading));
            }
            else
            {
                runtime.Failures++;
                if (runtime.Failures >= _failuresBeforeOffline)
                {
                    runtime.Online = false;
                    runtime.LastWatts = null;
                    runtime.NextTryUtc = DateTime.UtcNow + _offlineRetry;
                }
            }
        }

        var statuses = _runtimes.Values
            .Select(r => new PlugStatus(r.Config, r.Online ? r.LastWatts : null, r.Online))
            .ToList();

        var answering = statuses.Where(s => s.Online && s.Watts is not null).ToList();
        var pcMeasured = answering.Any(s => s.Plug.MeasuresPc);
        PowerBreakdown? breakdown = null;
        PlugRuntime? firstPcRuntime = null;
        double? monitorWatts = null;
        if (pcMeasured)
        {
            // o PC está numa tomada: o total é a soma das tomadas do PC + outros aparelhos que respondem.
            // O total continua sendo o medido; o estimador roda só para detalhar os componentes do PC.
            _pcFailedLoops = 0;
            var measuredPcWatts = answering.Where(s => s.Plug.MeasuresPc).Sum(s => s.Watts!.Value);
            breakdown = await ReadMeasuredBreakdownAsync(measuredPcWatts, ct);
            monitorWatts = await AddMonitorAsync(now, onBattery: false);
            firstPcRuntime = successful.FirstOrDefault(x => x.Runtime.Config.MeasuresPc).Runtime;
        }

        foreach (var (runtime, reading) in successful)
        {
            // 13.24: o breakdown do PC inteiro vai só para a primeira tomada do PC que respondeu (na ordem
            // das tomadas cadastradas) — anexar a cada uma contaria os componentes em dobro nas médias da
            // rosca. As outras tomadas do PC e os outros aparelhos entram sem breakdown, como antes.
            var withBreakdown = runtime == firstPcRuntime && breakdown is not null
                ? reading with { Timestamp = now, Breakdown = breakdown }
                : reading with { Timestamp = now };
            var closed = runtime.Aggregator.Add(withBreakdown, runtime.Config.Name);
            if (closed is not null) await PersistAsync(closed with { PlugId = runtime.Config.Id, PlugName = runtime.Config.Name });
        }

        if (pcMeasured)
        {
            var total = answering.Sum(s => s.Watts!.Value) + (monitorWatts ?? 0);
            return new EngineSnapshot(now, statuses, total, PowerOrigin.Measured, breakdown, "Tomadas",
                EstimatedMonitorWatts: monitorWatts);
        }

        if (!_runtimes.Values.Any(r => r.Config.MeasuresPc))
        {
            _pcFailedLoops = 0; // só há tomadas de outros aparelhos: o PC é estimado desde já
            return await EstimateAsync(now, statuses, ct);
        }

        // há tomada do PC, mas nenhuma responde: espera algumas falhas seguidas antes de passar a estimar o PC
        _pcFailedLoops++;
        return _pcFailedLoops >= _failuresBeforeOffline ? await EstimateAsync(now, statuses, ct) : null;
    }

    /// <summary>
    /// 13.24: no ramo medido, roda o estimador no mesmo ciclo e reescala o breakdown estimado para o total
    /// medido do PC (o total continua sendo o medido; o selo continua Medido). Null = o estimador falhou,
    /// devolveu null ou não há o que reescalar — o snapshot sai com Breakdown null, como antes (rosca vazia,
    /// sem regressão). O monitor estimado (13.8) fica fora do reescalonamento: a rosca é dos componentes do PC.
    /// </summary>
    private async Task<PowerBreakdown?> ReadMeasuredBreakdownAsync(double measuredPcWatts, CancellationToken ct)
    {
        PowerReading? estimated;
        try { estimated = await _estimator.ReadAsync(ct); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; } // estourou o tempo: sem breakdown neste ciclo
        catch (OperationCanceledException) { throw; }
        catch { return null; } // o estimador falhou: o medido continua valendo, sem componentes
        if (estimated is null) return null;
        return MeasuredBreakdown.Rescale(measuredPcWatts, estimated);
    }

    private async Task<PowerReading?> SafeReadAsync(IPowerSource source, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(_readTimeout);
        try { return await source.ReadAsync(limit.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; } // estourou o tempo: conta como falha
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    private async Task<EngineSnapshot?> EstimateAsync(DateTime now, IReadOnlyList<PlugStatus> statuses, CancellationToken ct)
    {
        var reading = await _estimator.ReadAsync(ct);
        if (reading is null) return null;

        var closed = _estimateAggregator.Add(reading with { Timestamp = now }, _estimator.Name);
        if (closed is not null) await PersistAsync(closed);
        // outros aparelhos medidos somam ao PC estimado (as tomadas do PC que não respondem ficam de fora)
        var others = statuses.Where(s => s.Online && s.Watts is not null && !s.Plug.MeasuresPc).Sum(s => s.Watts!.Value);
        // 13.8: o monitor estimado soma ao PC estimado (na bateria não conta: o PC não está na tomada)
        var monitorWatts = await AddMonitorAsync(now, reading.OnBattery);
        return new EngineSnapshot(now, statuses, reading.Watts + others + (monitorWatts ?? 0), PowerOrigin.Estimated, reading.Breakdown, _estimator.Name,
            reading.OnBattery, reading.InternalWatts, reading.IsPartial, monitorWatts);
    }

    /// <summary>
    /// Monitor estimado (13.8): o valor fixo configurado, somado enquanto o PC estiver ligado (há uma leitura
    /// dele neste ciclo, medida ou estimada). Na bateria não conta: o PC não está na tomada. A amostra vai para
    /// uma série própria ("Monitor (estimado)", origem estimada, sem tomada), para nunca se misturar com o PC
    /// nem contar em dobro. Null = sem monitor estimado configurado, ou PC na bateria.
    /// </summary>
    private async Task<double?> AddMonitorAsync(DateTime now, bool onBattery)
    {
        if (onBattery) return null;
        var watts = _estimatedMonitorWattsProvider?.Invoke();
        if (watts is not > 0) return null;
        var fixedWatts = EstimatedMonitor.ClampWatts(watts.Value);
        var closed = _monitorAggregator.Add(new PowerReading(now, fixedWatts, PowerOrigin.Estimated), EstimatedMonitor.SourceName);
        if (closed is not null) await PersistAsync(closed);
        return fixedWatts;
    }

    /// <summary>Acompanha a lista de tomadas: novas entram, removidas saem (gravando o que faltava) e alteradas recomeçam.</summary>
    private async Task SyncRuntimesAsync(IReadOnlyList<PlugConfig> configured)
    {
        var ids = configured.Select(c => c.Id).ToHashSet();
        foreach (var gone in _runtimes.Keys.Where(k => !ids.Contains(k)).ToList())
        {
            await FlushRuntimeAsync(_runtimes[gone]);
            _runtimes.Remove(gone);
        }

        foreach (var config in configured)
        {
            // AllowLegacyProtocol entra na assinatura: ligar/desligar a permissão do protocolo antigo
            // (13.26) reinicia a leitura com a regra nova, sem precisar fechar o programa.
            var signature = $"{config.Type}|{config.Host}|{config.Token}|{config.Entity}|{config.AllowLegacyProtocol}";
            if (_runtimes.TryGetValue(config.Id, out var existing))
            {
                if (existing.Signature == signature)
                {
                    existing.Config = config; // só o nome pode ter mudado
                    continue;
                }
                await FlushRuntimeAsync(existing);
                _runtimes.Remove(config.Id);
            }

            var source = PlugFactory.Create(config);
            if (source is null) continue;
            _runtimes[config.Id] = new PlugRuntime(config, source, new SampleAggregator(_maxGapSeconds), signature);
        }
        _published = new Dictionary<string, PlugRuntime>(_runtimes);
    }

    /// <summary>
    /// A fonte de comando bruto da tomada (só a Tapo tem), se ela existe e está respondendo agora. É a mesma conexão das leituras
    /// (os pedidos esperam a vez), então a recuperação do histórico não abre uma segunda sessão com a tomada.
    /// </summary>
    public IRawQuerySource? GetRawSource(string plugId) =>
        _published.TryGetValue(plugId, out var runtime) && runtime.Online ? runtime.Source as IRawQuerySource : null;

    private async Task FlushRuntimeAsync(PlugRuntime runtime)
    {
        var sample = runtime.Aggregator.Flush();
        if (sample is null) return;
        await PersistAsync(sample with { PlugId = runtime.Config.Id, PlugName = runtime.Config.Name });
    }

    private async Task SaveAllAsync()
    {
        foreach (var runtime in _runtimes.Values.ToList()) await FlushRuntimeAsync(runtime);
        var estimated = _estimateAggregator.Flush();
        if (estimated is not null) await PersistAsync(estimated);
        var monitor = _monitorAggregator.Flush();
        if (monitor is not null) await PersistAsync(monitor);
    }

    private async Task PersistAsync(PowerSample sample)
    {
        // grava a tarifa vigente neste momento: mudar o valor do kWh depois não altera o custo do passado
        if (_tariffProvider?.Invoke() is > 0 and var rate) sample = sample with { TariffRsKwh = rate };
        try
        {
            await _repository.AddAsync(sample, CancellationToken.None);
            Saved?.Invoke(sample);
        }
        catch (Exception ex) { Error?.Invoke(ex); }
    }
}
