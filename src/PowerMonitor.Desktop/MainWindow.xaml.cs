using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using PowerMonitor.Core.Billing;
using PowerMonitor.Core.Collection;
using PowerMonitor.Core.Data;
using PowerMonitor.Core.Diagnostics;
using PowerMonitor.Core.Estimation;
using PowerMonitor.Core.Models;
using PowerMonitor.Core.Plugs;
using PowerMonitor.Core.Settings;
using PowerMonitor.Core.Update;
using PowerMonitor.Data;
using PowerMonitor.Sensors;

namespace PowerMonitor.Desktop;

public partial class MainWindow : Window
{
    private const string GeneralId = SourceViews.General;
    private static readonly CultureInfo Pt = Fmt.Pt;

    private readonly SqlitePowerRepository _repo;
    private readonly string? _smokeFile;
    private readonly bool _simulateWinD;
    private readonly double _saveSecs;
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private readonly Dictionary<string, UsageView> _views = new();
    private readonly Dictionary<string, double?> _liveWatts = new();
    private readonly DispatcherTimer _redMenuTimer = new();

    private AppSettings _settings = new();
    private HardwareInventory? _inventory;
    private ComputerFacts? _lastFacts; // última leitura do diagnóstico (chassi, bateria, brilho); resolve o modo "auto"
    private bool _factsRefreshing;
    private bool _notebookMode; // modo resolvido no momento (auto usa _lastFacts; desktop/notebook valem a escolha)
    private SoftwarePowerSource? _source;
    private MeasurementEngine? _engine;
    private Task? _engineTask;
    private DispatcherTimer? _timer;
    private TrayController? _tray;
    private WidgetWindow? _widget;
    private EngineSnapshot? _snapshot;

    private PowerOrigin _lastOrigin = PowerOrigin.Estimated;
    private double _lastWatts;
    private double _dayCost;
    private int _readings;
    private bool _loadingUi;
    private bool _exiting;
    private bool _hintShown;
    private bool _bannerDismissed;
    private bool _periodEstimated;
    private string? _settingsError;
    private string _iconName = "";

    public MainWindow(string? dbPath, string? smokeFile, double saveSecs, bool simulateWinD = false)
    {
        InitializeComponent();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height); // em telas baixas a janela não passa da área útil
        SizeChanged += (_, _) =>
        {
            UpdateLayoutMode();
            UpdateDensity();
        };
        _repo = new SqlitePowerRepository(dbPath);
        _smokeFile = smokeFile;
        _saveSecs = saveSecs;
        _simulateWinD = simulateWinD;

        // clique simples na bandeira vermelha abre o menu de patamares; o duplo clique cancela o menu e abre os valores
        _redMenuTimer.Interval = TimeSpan.FromMilliseconds(Math.Min(System.Windows.Forms.SystemInformation.DoubleClickTime, 450));
        _redMenuTimer.Tick += (_, _) =>
        {
            _redMenuTimer.Stop();
            ShowRedMenu();
        };
    }

    // ---------- formatação ----------
    private static string F(double v, string format) => Fmt.F(v, format);

    private static string Money(double v) => Fmt.Money(v);

    private static double? Num(string? text) =>
        text is not null && double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
            ? n : null;

    private static DateTime? ParseDate(string? text) =>
        DateTime.TryParseExact(text?.Trim(), new[] { "dd/MM/yyyy", "yyyy-MM-dd" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d.Date : null;

    // ---------- inicialização ----------
    /// <summary>Inicia a leitura e a gravação. Funciona mesmo com a janela escondida (início em segundo plano).</summary>
    public async Task StartAsync()
    {
        try
        {
            CreateTray();
            await _repo.InitializeAsync();
            _settings = await _repo.LoadAsync();
            if (_repo.SecretProblems.Count > 0)
            {
                ShowError("Não foi possível abrir a senha ou o token de: " + string.Join(", ", _repo.SecretProblems)
                          + ". Isso acontece quando o banco veio de outro PC ou de outro usuário do Windows; informe de novo em Tomadas.");
            }
            RebuildTabs();
            ApplySettingsToUi();
            ApplyTheme(_settings.NormalizedTheme, false);
            ApplyFontScale(_settings.NormalizedFontScalePercent);
            await RefreshAsync();
            if (_settings.WidgetEnabled) SetWidgetEnabled(true, false);

            StatusText.Text = "Detectando o hardware do PC...";
            var table = CpuTdpTable.LoadFromDirectory(Path.Combine(AppContext.BaseDirectory, "data"));
            _inventory = await Task.Run(() => new HardwareScanner(table).Scan());
            var settings = _settings;
            // Etapa B: uma leitura do diagnóstico antes de criar a fonte resolve o modo "auto" já na primeira leitura.
            _lastFacts = await ReadFactsAsync();
            _notebookMode = NotebookPowerCalculator.IsNotebookMode(settings, _lastFacts);
            _source = await Task.Run(() => new SoftwarePowerSource(
                _inventory, new EstimationConfig(), settings.FixedEfficiencyPercent / 100.0) { Psu = settings.Psu });
            _source.ApplyNotebookSettings(settings, _notebookMode);
            _source.CurrentFacts = NotebookFactsOf(_lastFacts);

            _engine = new MeasurementEngine(
                _source, _repo, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(_saveSecs),
                () => _settings.Plugs, () => _settings.EffectiveRateRsKwh,
                estimatedMonitorWattsProvider: () => _settings.EstimatedMonitorWatts);
            _engine.Reading += OnSnapshot;
            _engine.Error += ex => Dispatcher.InvokeAsync(() => ShowError("Erro: " + ex.Message));
            var engine = _engine;
            _engineTask = Task.Run(() => engine.RunAsync(_cts.Token));

            // essa linha não fica mais no rodapé: vai para o painel da engrenagem (a linha de status só aparece em caso de erro)
            SystemInfoText.Text = $"{_inventory.Cpu.Name}, {_inventory.Gpus.FirstOrDefault()?.Name ?? "sem GPU dedicada"}. " +
                                  $"Lendo a cada 2 s e gravando a média a cada {_saveSecs:0} s em {_repo.DbPath}. " +
                                  PowerMonitor.Sensors.HardwareProbe.Get().Summary + ".";

            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _timer.Tick += async (_, _) => await RefreshAsync();
            _timer.Start();

            // Atualizador automático (13.19): além da verificação na abertura, verifica a cada 4 h com o app
            // rodando (o timer dispara e a regra decide — ver UpdateSchedule). Não roda no modo de teste.
            if (_smokeFile is null)
            {
                _updateTimer = new DispatcherTimer { Interval = UpdateSchedule.PeriodicInterval };
                _updateTimer.Tick += async (_, _) => await CheckForUpdateAsync(isStartup: false);
                _updateTimer.Start();
            }

            _ = RecoverHistoryLoopAsync(); // completa o histórico das tomadas Tapo (o que o programa não gravou)

            // Janela de boas-vindas e tour guiado: só na primeira abertura de verdade (no modo de teste abririam por cima do autoteste).
            // O tour vem depois da janela, sobre o painel já aberto. O critério é o mesmo para os dois — quem já configurou
            // tarifa ou ciclo não vê nem a janela nem o tour — e é capturado antes da janela, porque ela pode mudar as
            // configurações (e marcá-las como vistas) antes de o tour decidir.
            var showTourAfterWelcome = _smokeFile is null && GuidedTour.ShouldShowTour(_settings);
            if (_smokeFile is null && WelcomeWindow.ShouldShowWelcome(_settings))
                _ = Dispatcher.InvokeAsync(async () => await ShowWelcomeAsync(showTourAfterWelcome), DispatcherPriority.Background);
            else if (showTourAfterWelcome)
                _ = Dispatcher.InvokeAsync(() => StartTour(), DispatcherPriority.Background);

            // Atualizador automático (13.19): verifica em toda abertura + a cada 4 h rodando, em segundo plano,
            // sem travar a abertura. Sem internet ou sem o repositório no GitHub ainda, falha em silêncio e tenta
            // de novo na próxima abertura ou no próximo ciclo de 4 h.
            if (_smokeFile is null) _ = CheckForUpdateAsync(isStartup: true);

            if (_smokeFile is not null) _ = RunSmokeAsync();
        }
        catch (Exception ex)
        {
            ShowError("Erro ao iniciar: " + ex.Message);
            if (_smokeFile is not null)
            {
                File.WriteAllLines(_smokeFile, new[] { "FAIL inicializacao: " + ex.Message });
                Application.Current.Shutdown(1);
            }
        }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        // Fechar com o tour aberto é pular: marca visto (e salva) para não mostrar de novo.
        if (_tour is { IsActive: true })
        {
            _tour.Skip();
            _ = EndTourAsync();
        }

        // Fechar a janela só esconde na bandeja: a medição continua. "Sair" no menu da bandeja encerra de verdade.
        if (!_exiting && _smokeFile is null)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }

        _timer?.Stop();
        _cts.Cancel();
        try { _engineTask?.Wait(TimeSpan.FromSeconds(5)); } catch { }
        _widget?.Close();
        _source?.Dispose();
        _tray?.Dispose();
    }

    // ---------- bandeja do sistema e segundo plano ----------
    private void CreateTray()
    {
        _tray ??= new TrayController(ShowFromTray, ExitApp, () => StartupTask.IsInstalled(), SetStartup,
            () => _settings.WidgetEnabled, on => SetWidgetEnabled(on),
            () => _settings.TrayBlink, SetTrayBlink);
        _tray.SetText("PowerMonitor: iniciando...");
    }

    public void HideToTray()
    {
        Hide();
        if (_hintShown) return;
        _hintShown = true;
        _tray?.Balloon("PowerMonitor", "Continua medindo em segundo plano. Clique no ícone da bandeja para abrir.");
    }

    public void ShowFromTray()
    {
        _bannerDismissed = false;
        UpdateBanner();
        UpdateBillBanner();
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    public void ExitApp()
    {
        _exiting = true;
        Close();
    }

    /// <summary>Chamado quando o Windows está desligando ou encerrando a sessão, para não bloquear o desligamento.</summary>
    public void PrepareExit() => _exiting = true;

    private static string? SetStartup(bool enable)
    {
        var exe = Environment.ProcessPath;
        if (exe is null || Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            return "Abra o PowerMonitor.exe diretamente (e não por 'dotnet run') para ativar o início com o Windows.";
        var (ok, message) = enable ? StartupTask.Install(exe) : StartupTask.Remove();
        return ok ? null : "Não foi possível alterar o início com o Windows: " + message.Trim();
    }

    private void SetTrayBlink(bool on)
    {
        _settings = _settings with { TrayBlink = on };
        _tray?.SetBlink(on);
        _ = SaveSettingsAsync();
    }

    // ---------- leitura ao vivo ----------
    private void OnSnapshot(EngineSnapshot snapshot)
    {
        Interlocked.Increment(ref _readings);
        Dispatcher.InvokeAsync(() => ApplySnapshot(snapshot));
    }

    private void ApplySnapshot(EngineSnapshot s)
    {
        _snapshot = s;
        _lastOrigin = s.Origin;
        _lastWatts = s.TotalWatts;
        // 13.18: amostras ao vivo para o gráfico em tempo real (faixas curtas) e a rosca por componente
        var liveBreakdown = s.Breakdown;
        _liveBuffer.Add(new PowerSample(new DateTimeOffset(s.Timestamp), s.TotalWatts, 2, s.Origin, s.SourceName,
            liveBreakdown?.CpuW, liveBreakdown?.GpuW, liveBreakdown?.RestW, liveBreakdown?.LossW,
            null, null, null, s.OnBattery, liveBreakdown?.ScreenW, s.InternalWatts));
        if (_liveBuffer.Count > 1500) _liveBuffer.RemoveRange(0, _liveBuffer.Count - 1500);
        _liveWatts[GeneralId] = s.TotalWatts;
        foreach (var status in s.Plugs) _liveWatts[status.Plug.Id] = status.Watts;

        // as abas dependem da situação do momento (o Estimado some quando o PC passa a ser medido e volta se a tomada cair;
        // com monitor estimado, o Estimado fica, porque há algo estimado para mostrar)
        if (LayoutKey(SourceViews.LayoutOf(s.Origin, s.Plugs, _settings.Plugs, _settings.HasEstimatedMonitor)) != _layoutKey)
        {
            RebuildTabs(); // monta as abas certas e chama ApplySnapshot de novo
            _ = RefreshAsync(); // as visões novas nascem vazias: preenche já, sem esperar o próximo ciclo de 5 s
            return;
        }

        if (_views.TryGetValue(GeneralId, out var general))
        {
            // 13.8: o monitor estimado soma ao total e aparece na linha do "Agora", com o selo de estimado
            var monitorText = s.EstimatedMonitorWatts is { } mw ? $" + Monitor (estimado) {F(mw, "0")} W" : "";
            string detail;
            if (s.Origin == PowerOrigin.Measured)
            {
                detail = "Soma das tomadas: " + string.Join(" + ", s.Plugs.Select(p =>
                    p.Online && p.Watts is { } w ? $"{p.Plug.Name} {F(w, "0")} W" : $"{p.Plug.Name} (sem resposta)")) + monitorText;
            }
            else if (s.Breakdown is { } b)
            {
                var intro = s.Plugs.Any(p => p.Plug.MeasuresPc) ? "Tomada do PC sem resposta: estimando o PC escaneado. " : "Estimativa do PC escaneado. ";
                var answeringOthers = s.Plugs.Where(p => !p.Plug.MeasuresPc && p.Online && p.Watts is not null).ToList();
                var othersText = answeringOthers.Count == 0 ? "" :
                    ". Outros aparelhos: " + string.Join(" + ", answeringOthers.Select(p => $"{p.Plug.Name} {F(p.Watts!.Value, "0")} W"));
                // Etapa B: tela e carga entram no detalhe; na bateria o texto diz que não entra na conta.
                var screenText = b.ScreenW > 0 ? $", tela {F(b.ScreenW, "0")} W" : "";
                var chargeText = b.ChargeW > 0 ? $", carregando a bateria {F(b.ChargeW, "0")} W" : "";
                var batteryText = s.OnBattery ? " Na bateria: sem consumo da tomada." : "";
                var partialText = s.IsPartial ? " (parcial: dados incompletos ou divergentes da descarga — veja o diagnóstico)" : "";
                detail = intro + $"CPU {F(b.CpuW, "0")} W, GPU {F(b.GpuW, "0")} W, resto {F(b.RestW, "0")} W{screenText}, perdas {F(b.LossW, "0")} W{chargeText}" + othersText + monitorText + batteryText + partialText;
            }
            else
            {
                detail = "Estimativa do PC escaneado" + monitorText;
            }
            general.SetLive(s.TotalWatts, detail);
            if (s.OnBattery && s.InternalWatts is { } internalW) general.SetBattery(internalW);
            else general.ClearBattery();
        }

        var answering = s.Plugs.Where(p => p.Online && p.Watts is not null).ToList();
        if (_views.TryGetValue(GeneralId, out var generalSplitView))
        {
            // dia híbrido: a barra de "Agora" mostra quanto vem das tomadas e quanto é estimado (o rótulo diz o quê)
            if (SourceViews.ModeOf(s.Origin, s.Plugs, _settings.HasEstimatedMonitor) == SourceMode.Hybrid)
            {
                var othersWatts = answering.Sum(p => p.Watts!.Value);
                var estimatedLabel = s.Origin == PowerOrigin.Estimated
                    ? (s.EstimatedMonitorWatts is not null ? "PC + monitor estimados" : "PC estimado")
                    : "Monitor (estimado)";
                generalSplitView.SetSplit(othersWatts, Math.Max(0, s.TotalWatts - othersWatts), estimatedLabel);
            }
            else
            {
                generalSplitView.ClearSplit();
            }
        }

        if (_views.TryGetValue(SourceViews.Estimated, out var estimatedView))
        {
            // o que é estimado: o PC estimado (o total menos o que as tomadas estão medindo) mais o monitor
            // estimado; com o PC medido, só o monitor. Sem monitor e com o PC medido, a aba nem existe.
            var estimatedWatts = s.Origin == PowerOrigin.Estimated
                ? Math.Max(0, s.TotalWatts - answering.Sum(p => p.Watts!.Value))
                : s.EstimatedMonitorWatts;
            var monitorDetail = s.EstimatedMonitorWatts is { } mw2 ? $" + Monitor (estimado) {F(mw2, "0")} W" : "";
            var estimatedDetail = s.Origin == PowerOrigin.Measured
                ? (s.EstimatedMonitorWatts is { } mwOnly ? $"Monitor (estimado): {F(mwOnly, "0")} W (valor fixo)" : "Estimativa do PC escaneado")
                : s.Breakdown is { } eb
                    ? $"PC estimado: CPU {F(eb.CpuW, "0")} W, GPU {F(eb.GpuW, "0")} W, resto {F(eb.RestW, "0")} W"
                        + (eb.ScreenW > 0 ? $", tela {F(eb.ScreenW, "0")} W" : "")
                        + $", perdas {F(eb.LossW, "0")} W"
                        + (eb.ChargeW > 0 ? $", carregando {F(eb.ChargeW, "0")} W" : "")
                        + (s.OnBattery ? " Na bateria: sem consumo da tomada." : "")
                        + monitorDetail
                    : "Estimativa do PC escaneado" + monitorDetail;
            estimatedView.SetLive(estimatedWatts, estimatedDetail);
            if (s.OnBattery && s.InternalWatts is { } estimatedInternal) estimatedView.SetBattery(estimatedInternal);
            else estimatedView.ClearBattery();
            _liveWatts[SourceViews.Estimated] = estimatedWatts;
        }

        if (_views.TryGetValue(SourceViews.Measured, out var measuredView))
        {
            var measuredWatts = answering.Count > 0 ? answering.Sum(p => p.Watts!.Value) : (double?)null;
            var measuredDetail = s.Plugs.Count == 0
                ? "Nenhuma tomada"
                : "Soma das tomadas: " + string.Join(" + ", s.Plugs.Select(p =>
                    p.Online && p.Watts is { } w ? $"{p.Plug.Name} {F(w, "0")} W" : $"{p.Plug.Name} (sem resposta)"));
            measuredView.SetLive(measuredWatts, measuredDetail);
            _liveWatts[SourceViews.Measured] = measuredWatts;
        }

        foreach (var status in s.Plugs)
        {
            if (_views.TryGetValue(status.Plug.Id, out var view))
                view.SetLive(status.Watts, status.Online ? status.Plug.TypeLabel : "Sem resposta da tomada",
                    $"{status.Plug.TypeLabel} em {status.Plug.Host}"); // o endereço só aparece na dica (e na tela Tomadas), para não vazar em prints
        }

        _chipBar?.UpdateStatus(s.Plugs);
        // Etapa B: na bateria a bandeja mostra o consumo interno (a tomada está em 0 W); nunca como custo da conta.
        var trayWatts = s.OnBattery && s.InternalWatts is { } trayInternal ? trayInternal : s.TotalWatts;
        _tray?.SetText($"PowerMonitor: {F(trayWatts, "0")} W" + (s.Origin == PowerOrigin.Measured ? " (medido)" : s.OnBattery ? " (na bateria)" : ""));
        UpdateOriginUi();
        UpdateWidget();
    }

    /// <summary>
    /// O selo ao lado da engrenagem e a cor do cartão do ciclo seguem a visão escolhida: no Geral valem a situação do dia (estimado,
    /// medido ou híbrido); Estimado mostra "Estimado"; Medido e cada tomada mostram "Medido".
    /// </summary>
    private void UpdateOriginUi()
    {
        _dayMode = _snapshot is { } snap
            ? SourceViews.ModeOf(snap.Origin, snap.Plugs, _settings.HasEstimatedMonitor)
            : (_lastOrigin == PowerOrigin.Measured ? SourceMode.Measured : SourceMode.Estimated);
        var badge = SourceViews.BadgeFor(SelectedViewId, _dayMode);
        var (text, background, foreground) = badge switch
        {
            SourceMode.Measured => ("Medido", "OkBg", "OkText"),
            SourceMode.Hybrid => ("Híbrido", "HybridBg", "HybridText"),
            _ => ("Estimado", "WarnBg", "WarnText")
        };
        BadgeText.Text = text;
        BadgeBorder.SetResourceReference(Border.BackgroundProperty, background);
        BadgeText.SetResourceReference(TextBlock.ForegroundProperty, foreground);
        foreach (var (id, view) in _views) view.SetTone(SourceViews.BadgeFor(id, _dayMode));
        UpdateSourceBar();
        UpdateChipBar();
        UpdateBanner();
        UpdateBillBanner();
    }

    private const string BannerEstimated =
        "Os valores mostrados aqui são estimados por software e podem diferir do consumo real. Para uma medição mais precisa, use uma tomada inteligente com medição de energia.";

    private const string BannerHybrid =
        "O PC ainda é estimado por software e pode diferir do consumo real. As tomadas já medem os outros aparelhos. Para medir também o PC, use uma tomada com medição de energia.";

    private void UpdateBanner()
    {
        EstimateBanner.Visibility = !_bannerDismissed && _lastOrigin != PowerOrigin.Measured
            ? Visibility.Visible : Visibility.Collapsed;
        // no dia híbrido só o PC é estimado: o aviso diz isso, em vez de dizer que tudo é estimado
        BannerText.Text = _dayMode == SourceMode.Hybrid ? BannerHybrid : BannerEstimated;
    }

    private void OnDismissBanner(object sender, RoutedEventArgs e)
    {
        _bannerDismissed = true;
        UpdateBanner();
        UpdateBillBanner();
    }

    /// <summary>
    /// Lembrete de fim de ciclo: quando um ciclo fechou e a conta nova ainda não foi importada (nem o
    /// aviso foi dispensado para aquele ciclo), pede a conta nova. Discreto como o aviso de valores
    /// estimados: nunca bloqueia o programa. Dispensar some até o próximo ciclo fechar — aí o aviso
    /// volta, mesmo sem importar nada. A data mostrada é o fim do último ciclo fechado (avança de 30
    /// em 30 dias a partir da última conta importada), não a próxima leitura guardada.
    /// </summary>
    private void UpdateBillBanner()
    {
        var show = BillReminder.ShouldShow(_settings, DateTime.Today);
        BillBanner.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show && BillReminder.LastEndedCycleEnd(_settings, DateTime.Today) is { } end)
            BillBannerText.Text = $"O ciclo fechou em {end:dd/MM/yyyy} e a tarifa pode estar desatualizada. Importe a conta nova para atualizar a tarifa, a bandeira e as datas do ciclo.";
    }

    private async void OnImportBillClick(object sender, RoutedEventArgs e)
    {
        if (!BillImportFlow.TryImport(this, _settings, out var imported, out _) || imported is null) return;
        _settings = imported.ApplyTo(_settings);
        await SaveSettingsAsync();
        ApplySettingsToUi();
        await RefreshAsync();
        UpdateBillBanner();
    }

    private async void OnDismissBillBanner(object sender, RoutedEventArgs e)
    {
        // Registra o fim do ciclo que foi dispensado: o aviso só volta quando o próximo fechar.
        if (BillReminder.LastEndedCycleEnd(_settings, DateTime.Today) is not { } end) return;
        _settings = _settings with { BillReminderDismissedFor = end.Date };
        await SaveSettingsAsync();
        UpdateBillBanner();
    }

    // ---------- números do banco, por aba ----------
    private async Task RefreshAsync()
    {
        try
        {
            _ = RefreshFactsAsync(); // Etapa B: bateria e brilho atualizados a cada 5 s, sem bloquear o painel
            var now = DateTime.Now;
            var rate = _settings.EffectiveRateRsKwh;
            var period = BillingCycle.Current(now, _settings);
            _periodEstimated = period.EndIsEstimate;

            var month = await _repo.GetRangeAsync(period.Start, period.EndExclusive);
            var day = await _repo.GetRangeAsync(now.Date, now.Date.AddDays(1));

            foreach (var (id, view) in _views.ToList())
            {
                var monthRows = SourceViews.Filter(month, id);
                var dayRows = SourceViews.Filter(day, id);
                _liveWatts.TryGetValue(id, out var live);
                var snapshot = BuildSnapshot(dayRows, monthRows, rate, now, period, live);
                view.SetUsage(snapshot);
                if (id == GeneralId) _dayCost = snapshot.DayCost;
            }

            UpdateWidget();
            UpdateNote();
            await RefreshHistoryAsync();
            // 13.18: o gráfico em tempo real acompanha o tick de 5 s do painel (só no modo "live")
            if (_wideLayout && _chartPeriod == "live") _ = RefreshLiveChartsAsync();
        }
        catch (Exception ex)
        {
            ShowError("Erro ao atualizar: " + ex.Message);
        }
    }

    private static UsageSnapshot BuildSnapshot(
        IReadOnlyList<PowerSample> dayRows, IReadOnlyList<PowerSample> monthRows, double rate,
        DateTime now, BillingPeriod period, double? liveWatts)
    {
        var dayTot = UsageCalculator.Totals(dayRows, rate);
        var monthTot = UsageCalculator.Totals(monthRows, rate);
        var hours = UsageCalculator.Hourly(dayRows, now.Date, rate);
        var thisHour = hours[now.Hour];

        var projection = "";
        if (monthTot.DaysWithData > 0)
        {
            var projKwh = monthTot.TotalKwh / monthTot.DaysWithData * period.TotalDays;
            var projCost = monthTot.CostRs / monthTot.DaysWithData * period.TotalDays;
            projection = $"Projeção do período: {F(projKwh, "0.0")} kWh, {Money(projCost)} (aproximada, com base em {monthTot.DaysWithData} dia(s) com dados).";
        }

        return new UsageSnapshot(
            thisHour.TotalKwh, thisHour.CostRs,
            dayTot.TotalKwh, dayTot.CostRs,
            $"Ciclo (dia {period.DayNumber(now)} de {period.TotalDays})", monthTot.TotalKwh, monthTot.CostRs,
            projection, hours, now.Hour,
            dayTot.MeasuredKwh, dayTot.EstimatedKwh);
    }

    private void UpdateNote()
    {
        var rate = _settings.EffectiveRateRsKwh;
        var text = rate > 0
            ? $"Valor do kWh em uso: R$ {F(rate, "0.0000")}."
            : "Valor do kWh não definido: clique em Impostos para informar a tarifa.";
        if (_periodEstimated) text += " Fim do período estimado: atualize as datas de leitura com a próxima conta.";
        if (_settingsError is not null) text += " " + _settingsError;
        NoteText.Text = text;
    }

    // ---------- visões: Geral, Estimado, Medido (a barra do topo) + uma por tomada ----------
    private void RebuildTabs()
    {
        _rebuildingTabs = true;
        var layout = CurrentLayout();
        var selectedId = SelectedViewId;
        ViewTabs.Items.Clear();
        _views.Clear();

        // os três primeiros só aparecem na barra do topo (o cabeçalho deles no TabControl fica escondido)
        AddTab(GeneralId, "Geral", false);
        if (layout.ShowEstimatedTab) AddTab(SourceViews.Estimated, "Estimado", false);
        if (layout.ShowMeasuredTab) AddTab(SourceViews.Measured, "Medido", false);
        var visiblePlugs = _settings.Plugs.Where(p => !p.Hidden).ToList();
        foreach (var plug in visiblePlugs) AddTab(plug.Id, plug.Name, true);

        var target = SourceViews.ResolveSelection(selectedId, layout, _settings.Plugs);
        ViewTabs.SelectedIndex = 0;
        for (var i = 0; i < ViewTabs.Items.Count; i++)
        {
            if (ViewTabs.Items[i] is TabItem { Tag: string tag } && tag == target) ViewTabs.SelectedIndex = i;
        }

        // os cabeçalhos das abas ficam sempre escondidos: a barra do topo e a linha de botões de tomada fazem o papel deles
        ViewTabs.ApplyTemplate();
        if (ViewTabs.Template.FindName("HeaderPanel", ViewTabs) is FrameworkElement header)
            header.Visibility = Visibility.Collapsed;

        _layoutKey = LayoutKey(layout);
        _rebuildingTabs = false;
        RebuildChipBar();
        RebuildSourceBar();
        UpdateOriginUi();

        if (_snapshot is { } snapshot) ApplySnapshot(snapshot);
    }

    private void AddTab(string id, string title, bool headerVisible)
    {
        var view = new UsageView { ShowDayMix = id == GeneralId };
        _views[id] = view;
        ViewTabs.Items.Add(new TabItem
        {
            Header = title,
            Tag = id,
            Content = view,
            Style = (Style)FindResource("PmTabItem"),
            Visibility = headerVisible ? Visibility.Visible : Visibility.Collapsed
        });
    }

    private async void OnPlugClick(object sender, RoutedEventArgs e)
    {
        var dialog = new PlugsDialog(_settings.Plugs, RestorePlugHistoryManuallyAsync) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.Result is { } list)
        {
            _settings = _settings with { Plugs = list };
            await SaveSettingsAsync();
            RebuildTabs();
            await RefreshAsync();
            await MaybeAskEstimatedMonitorAsync();
            RequestHistoryCheck(); // tomada nova online: detecta o histórico e pergunta uma única vez
        }
    }

    /// <summary>
    /// Monitor estimado (13.8): com uma só tomada medindo o PC e nenhuma outra, pergunta se o monitor está
    /// nessa tomada — medido (nada muda), estimado (watts fixos) ou não medir. Só pergunta uma vez: a escolha
    /// fica guardada (MonitorChoice) para não perguntar de novo. Cancelar deixa sem escolher (pergunta na próxima).
    /// No modo Notebook não pergunta nunca (13.14 Corrigido): a tela embutida já entra na estimativa do PC.
    /// Quem usa monitor externo no notebook muda a escolha pelo botão "Monitor estimado" da engrenagem.
    /// </summary>
    private async Task MaybeAskEstimatedMonitorAsync()
    {
        if (_notebookMode) return;
        if (!EstimatedMonitor.ShouldPrompt(_settings)) return;
        var dialog = new MonitorDialog(_settings) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Result is not { } result) return;
        await ApplyMonitorChoiceAsync(result);
    }

    /// <summary>Guarda a escolha do monitor (tomada, estimado com os watts, ou não medir) e refaz o painel.</summary>
    private async Task ApplyMonitorChoiceAsync((string Choice, double? Watts) result)
    {
        _settings = _settings with
        {
            MonitorChoice = result.Choice,
            EstimatedMonitorWatts = result.Choice == EstimatedMonitor.ChoiceEstimated ? result.Watts : null
        };
        await SaveSettingsAsync();
        RebuildTabs();
        await RefreshAsync();
    }

    /// <summary>Botão "Monitor estimado" no painel da engrenagem: reabre a pergunta para editar a escolha depois.</summary>
    private async void OnMonitorClick(object sender, RoutedEventArgs e)
    {
        var dialog = new MonitorDialog(_settings) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Result is not { } result) return;
        await ApplyMonitorChoiceAsync(result);
    }

    // ---------- tema ----------
    private static bool SystemUsesLightTheme()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 1;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Aplica o tema do painel. A escolha é "light", "dark", "contrast" ou null (Automático — segue o
    /// Windows neste momento). Com save, grava a escolha (null apaga a chave: banco antigo e Automático são o mesmo).
    /// </summary>
    private void ApplyTheme(string? choice, bool save)
    {
        var contrast = choice == "contrast";
        var light = !contrast && (choice ?? (SystemUsesLightTheme() ? "light" : "dark")) == "light";
        var themeName = contrast ? "HighContrast" : light ? "Light" : "Dark";
        var uri = new Uri($"pack://application:,,,/Themes/{themeName}.xaml", UriKind.Absolute);
        Application.Current.Resources.MergedDictionaries[0] = new ResourceDictionary { Source = uri };

        StyleThemeButtons(choice);

        // logo do painel e ícone da barra de título/barra de tarefas acompanham o tema
        // (no contraste o fundo é preto: usa a variante de fundo escuro, como no tema escuro)
        var logo = AppLogo.Load(!light);
        LogoImage.Source = logo;
        LogoImage.Visibility = logo is null ? Visibility.Collapsed : Visibility.Visible;
        LogoFallback.Visibility = logo is null ? Visibility.Visible : Visibility.Collapsed;
        var windowIcon = AppLogo.LoadWindowIcon(!light);
        if (windowIcon is not null)
        {
            Icon = windowIcon;
            _iconName = contrast ? "Contraste" : light ? "Claro" : "Escuro";
        }
        TitleBarTheme.ApplyToAll();

        foreach (var view in _views.Values) view.Redraw();
        // O fundo do widget é um pincel explícito com alfa (não DynamicResource): ao trocar o tema,
        // reaplica com a cor BgCard nova, senão o fundo ficaria com a cor do tema antigo.
        _widget?.RefreshBackgroundOpacity();
        if (save)
        {
            _settings = _settings with { Theme = choice };
            _ = SaveSettingsAsync();
        }
    }

    /// <summary>13.22: marca o botão da escolha atual (Automático/Claro/Escuro/Alto Contraste) com o estilo de destaque.</summary>
    private void StyleThemeButtons(string? choice)
    {
        var active = (Style)FindResource("AccentButton");
        var idle = (Style)FindResource("SoftButton");
        ThemeAutoButton.Style = choice is null ? active : idle;
        ThemeLightButton.Style = choice == "light" ? active : idle;
        ThemeDarkButton.Style = choice == "dark" ? active : idle;
        ThemeContrastButton.Style = choice == "contrast" ? active : idle;
    }

    /// <summary>13.22: clique num dos botões de tema — "auto" grava null (segue o Windows).</summary>
    private void OnThemeButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b) return;
        var choice = (string)b.Tag == "auto" ? null : (string)b.Tag;
        ApplyTheme(choice, true);
    }

    /// <summary>
    /// 13.22: ouve a mudança de tema do Windows com o app rodando. Só reage no modo Automático
    /// (escolha salva null); com Claro/Escuro fixos, o tema do Windows não manda em nada.
    /// </summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(OnWmSettingChange);
    }

    private IntPtr OnWmSettingChange(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_SETTINGCHANGE && _settings.NormalizedTheme is null)
            ApplyTheme(null, false);
        return IntPtr.Zero;
    }

    // ---------- impostos e configurações ----------
    private async void OnTaxClick(object sender, RoutedEventArgs e)
    {
        var dialog = new TaxDialog(_settings) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.Result is { } updated)
        {
            _settings = updated;
            await SaveSettingsAsync();
            await RefreshAsync();
        }
    }

    /// <summary>
    /// Janela de boas-vindas: abre sozinha na primeira abertura, ou pelo botão "Primeiros passos" da engrenagem.
    /// Ao fechar — concluir, pular ou no X — salva as escolhas feitas (mesmo parciais) e marca o tutorial como visto.
    /// Se o usuário escolheu tomada inteligente e concluiu, abre a janela Tomadas para cadastrar.
    /// Na primeira abertura (showTourAfter), o tour guiado começa depois que tudo fechou, sobre o painel já aberto.
    /// </summary>
    private async Task ShowWelcomeAsync(bool showTourAfter = false)
    {
        try
        {
            var welcome = new WelcomeWindow(_settings, _notebookMode) { Owner = this };
            welcome.ShowDialog();
            // Se as datas avançaram para o ciclo seguinte (ex.: a próxima leitura já tinha passado),
            // o ciclo antigo entra no histórico — igual ao salvamento das configurações.
            var themeBefore = _settings.NormalizedTheme;
            _settings = welcome.Result with { CycleHistory = CycleBook.Remember(_settings, welcome.Result) };
            await SaveSettingsAsync();
            ApplySettingsToUi();
            // 13.23: a janela pode ter trocado o tema (sugestão de alto contraste) — reaplica se mudou.
            if (_settings.NormalizedTheme != themeBefore) ApplyTheme(_settings.NormalizedTheme, false);
            await RefreshAsync();
            if (welcome.OpenPlugDialog)
            {
                var dialog = new PlugsDialog(_settings.Plugs, RestorePlugHistoryManuallyAsync) { Owner = this };
                if (dialog.ShowDialog() == true && dialog.Result is { } list)
                {
                    _settings = _settings with { Plugs = list };
                    await SaveSettingsAsync();
                    RebuildTabs();
                    await RefreshAsync();
                    await MaybeAskEstimatedMonitorAsync();
                    RequestHistoryCheck(); // tomada nova online: detecta o histórico e pergunta uma única vez
                }
            }
            if (showTourAfter) StartTour();
        }
        catch (Exception ex)
        {
            ShowError("Erro ao abrir a janela de boas-vindas: " + ex.Message);
        }
    }

    private async void OnWelcomeClick(object sender, RoutedEventArgs e) => await ShowWelcomeAsync(false);

    // ---------- tour guiado (primeira abertura, depois da janela de boas-vindas) ----------
    private GuidedTour? _tour;

    /// <summary>Os passos do tour, com o elemento que cada um destaca no painel. Textos curtos, uma ideia por passo (do guia de primeiro uso).</summary>
    private GuidedTour BuildTour() => new(new[]
    {
        new GuidedTour.TourStep("now", "Agora",
            "O consumo neste instante, em watts. Sem tomada medindo o PC, é uma estimativa por software — aproximada, mas boa para acompanhar.",
            () => _views.TryGetValue(GeneralId, out var general) ? general.NowCardElement : null),
        new GuidedTour.TourStep("summary", "Esta hora, Hoje e Mês",
            "Quanto já gastou nesta hora, hoje e no período (mês ou ciclo da conta), em kWh e em reais.",
            () => _views.TryGetValue(GeneralId, out var general) ? general.SummaryCardsElement : null),
        new GuidedTour.TourStep("flags", "Bandeira tarifária",
            "A bandeira do mês soma um adicional no kWh. Clique numa bandeirinha para ativar; duplo clique na amarela ou na vermelha define o valor.",
            () => FlagRow),
        new GuidedTour.TourStep("history", "Histórico",
            "O calendário do mês: cada dia mostra kWh e custo, com a cor da origem — laranja estimado, verde medido, azul recuperado. Clique num dia para ver hora a hora.",
            () => HistoryCard),
        new GuidedTour.TourStep("chips", "Linha de tomadas",
            _notebookMode
                ? "Cada tomada cadastrada aparece aqui, com uma bolinha verde se responde e cinza se não responde. Clique numa para abrir só ela."
                : "Cada tomada cadastrada aparece aqui, com uma bolinha verde se responde e cinza se não responde. Clique numa para abrir só ela. Se só uma tomada medir o PC, o programa pergunta sobre o monitor: medido numa tomada, estimado em watts (veja o valor típico na etiqueta, no manual ou no site do fabricante) ou sem medir.",
            () => _chipHost),
        new GuidedTour.TourStep("monitor", "O monitor",
            "O monitor também consome — e ele aparece aqui, no Agora. Escolha abaixo como ele entra na conta (dá para mudar depois em Configurações).",
            // 13.14 Corrigido: no Notebook não há pergunta sobre o monitor — a tela embutida já entra
            // na estimativa. Alvo nulo = passo pulado sozinho pelo mecanismo do GuidedTour.Refresh().
            () => _notebookMode ? null : _views.TryGetValue(GeneralId, out var general) ? general.NowCardElement : null),
        new GuidedTour.TourStep("gear", "Configurações",
            "Aqui ficam widget, tomadas, impostos, tarifa, ciclo e o tipo de computador — e o botão para ver este tour de novo.",
            () => SettingsButton),
    });

    /// <summary>
    /// Começa o tour: fecha o painel da engrenagem (o tour é sobre o painel em si), volta para a visão Geral
    /// e mostra o overlay no primeiro passo visível. Sem passo visível, não mostra nada. Não reseta nada:
    /// reabrir pelo botão "Ver o tour de novo" mostra do começo, com as configurações como estão.
    /// </summary>
    private void StartTour()
    {
        try
        {
            SetSettingsOpen(false);
            SelectSourceView(GeneralId);
            _tour = BuildTour();
            if (!_tour.Start()) return;
            TourOverlay.Visibility = Visibility.Visible;
            ShowTourStep();
        }
        catch (Exception ex)
        {
            // o tour nunca trava o programa: se algo falhar na abertura, some com ele
            TourOverlay.Visibility = Visibility.Collapsed;
            ShowError("Erro ao abrir o tour guiado: " + ex.Message);
        }
    }

    /// <summary>
    /// Mostra o passo atual do tour: volta para a visão Geral, rola até o elemento, mede onde ele está na
    /// janela e posiciona o escurecimento, o destaque e o cartão. Passo sem medida (elemento sem tamanho)
    /// é pulado; sem passo visível, o tour encerra como concluído.
    /// </summary>
    private void ShowTourStep()
    {
        if (_tour is not { IsActive: true })
        {
            TourOverlay.Visibility = Visibility.Collapsed;
            return;
        }
        SelectSourceView(GeneralId);
        _tour.Refresh();
        while (_tour.CurrentStep is { } step)
        {
            var target = step.Target();
            if (target is null)
            {
                if (!_tour.Next()) break;
                continue;
            }
            Rect rect;
            try
            {
                target.BringIntoView();
                UpdateLayout();
                // O TourOverlay é irmão do conteúdo (Canvas por cima do ScrollViewer), não ancestral dele:
                // a referência da medida tem que ser a janela, que é ancestral de tudo (o Canvas fica na
                // origem do Grid raiz, então a coordenada na janela é a mesma no overlay).
                rect = target.TransformToAncestor(this).TransformBounds(new Rect(target.RenderSize));
            }
            catch
            {
                // o tour nunca trava o painel: passo sem medida é pulado como os demais inválidos
                if (!_tour.Next()) break;
                continue;
            }
            if (rect.Width <= 0 || rect.Height <= 0)
            {
                if (!_tour.Next()) break;
                continue;
            }
            PositionTourOverlay(rect, step);
            return;
        }
        _ = EndTourAsync(); // nenhum passo visível: encerra como concluído (e marca visto, como o Pular)
    }

    /// <summary>
    /// Posiciona o overlay num passo: os 4 retângulos escurecem tudo ao redor do destaque, o destaque fica
    /// sobre o elemento (com uma folga) e o cartão fica perto dele — embaixo se couber, senão em cima —
    /// sempre dentro dos limites da janela.
    /// </summary>
    private void PositionTourOverlay(Rect rect, GuidedTour.TourStep step)
    {
        var overlayW = TourOverlay.ActualWidth;
        var overlayH = TourOverlay.ActualHeight;
        if (overlayW <= 0 || overlayH <= 0) return;

        var pad = 4.0;
        var hlLeft = Math.Max(0, rect.Left - pad);
        var hlTop = Math.Max(0, rect.Top - pad);
        var hlRight = Math.Min(overlayW, rect.Right + pad);
        var hlBottom = Math.Min(overlayH, rect.Bottom + pad);
        var highlight = new Rect(hlLeft, hlTop, Math.Max(0, hlRight - hlLeft), Math.Max(0, hlBottom - hlTop));

        SetDimRect(TourDimTop, 0, 0, overlayW, highlight.Top);
        SetDimRect(TourDimBottom, 0, highlight.Bottom, overlayW, overlayH - highlight.Bottom);
        SetDimRect(TourDimLeft, 0, highlight.Top, highlight.Left, highlight.Height);
        SetDimRect(TourDimRight, highlight.Right, highlight.Top, overlayW - highlight.Right, highlight.Height);
        SetDimRect(TourBlocker, highlight.Left, highlight.Top, highlight.Width, highlight.Height);
        Canvas.SetLeft(TourHighlight, highlight.Left);
        Canvas.SetTop(TourHighlight, highlight.Top);
        TourHighlight.Width = highlight.Width;
        TourHighlight.Height = highlight.Height;

        TourTitleText.Text = step.Title;
        TourBodyText.Text = step.Body;
        // Passo do monitor (13.11): mostra as 3 opções dentro do cartão; nos outros passos, esconde.
        var isMonitorStep = step.Id == "monitor";
        TourMonitorPanel.Visibility = isMonitorStep ? Visibility.Visible : Visibility.Collapsed;
        if (isMonitorStep) SyncTourMonitorPanel();
        TourCounterText.Text = $"Passo {_tour!.Step} de {_tour.TotalSteps}";
        TourBackButton.Visibility = _tour.Step > 1 ? Visibility.Visible : Visibility.Collapsed;
        TourNextButton.Visibility = _tour.Step < _tour.TotalSteps ? Visibility.Visible : Visibility.Collapsed;
        TourFinishButton.Visibility = _tour.Step == _tour.TotalSteps ? Visibility.Visible : Visibility.Collapsed;
        TourCard.Visibility = Visibility.Visible;
        TourCard.UpdateLayout();
        var cardW = TourCard.ActualWidth;
        var cardH = TourCard.ActualHeight;
        var cardTop = highlight.Bottom + 12 + cardH <= overlayH ? highlight.Bottom + 12 : highlight.Top - 12 - cardH;
        cardTop = Math.Min(Math.Max(8, cardTop), Math.Max(8, overlayH - 8 - cardH));
        var cardLeft = Math.Min(Math.Max(8, highlight.Left), Math.Max(8, overlayW - 8 - cardW));
        Canvas.SetLeft(TourCard, cardLeft);
        Canvas.SetTop(TourCard, cardTop);
    }

    private static void SetDimRect(System.Windows.Shapes.Rectangle dim, double left, double top, double width, double height)
    {
        Canvas.SetLeft(dim, left);
        Canvas.SetTop(dim, top);
        dim.Width = Math.Max(0, width);
        dim.Height = Math.Max(0, height);
    }

    private void OnTourNextClick(object sender, RoutedEventArgs e)
    {
        if (_tour is not { IsActive: true }) return;
        // Passo do monitor (13.11): sem opção válida não avança — a escolha é o motivo do passo.
        if (_tour.CurrentStep?.Id == "monitor" && !TryGetTourMonitorChoice(out _, out _, out var error))
        {
            TourMonitorErrorText.Text = error;
            TourMonitorErrorBox.Visibility = Visibility.Visible;
            return;
        }
        if (_tour.Next()) ShowTourStep();
        else _ = EndTourAsync();
    }

    /// <summary>Passo do monitor no tour (13.11): a opção marcada agora ("plug", "estimated", "none" ou null).</summary>
    private string? TourMonitorSelectedChoice =>
        TourMonitorPlugRadio.IsChecked == true ? EstimatedMonitor.ChoicePlug
        : TourMonitorEstimatedRadio.IsChecked == true ? EstimatedMonitor.ChoiceEstimated
        : TourMonitorNoneRadio.IsChecked == true ? EstimatedMonitor.ChoiceNone
        : null;

    /// <summary>True enquanto o painel do passo do monitor está sendo preenchido pelo programa (sem salvar).</summary>
    private bool _syncingTourMonitor;

    /// <summary>
    /// Preenche o passo do monitor com a escolha guardada (ou nenhuma marcada, quando ainda não escolheu)
    /// e o watts guardado, ou a sugestão (~20 W, típico de um monitor de 27") — igual à janela Monitor.
    /// O passo aparece sempre, mesmo com a escolha já feita: reabrir o tour mostra a opção marcada e
    /// permite trocar (o botão "Monitor estimado" da engrenagem continua fazendo o mesmo).
    /// </summary>
    private void SyncTourMonitorPanel()
    {
        _syncingTourMonitor = true;
        try
        {
            switch (EstimatedMonitor.NormalizeChoice(_settings.MonitorChoice))
            {
                case EstimatedMonitor.ChoicePlug: TourMonitorPlugRadio.IsChecked = true; break;
                case EstimatedMonitor.ChoiceEstimated: TourMonitorEstimatedRadio.IsChecked = true; break;
                case EstimatedMonitor.ChoiceNone: TourMonitorNoneRadio.IsChecked = true; break;
                default:
                    TourMonitorPlugRadio.IsChecked = false;
                    TourMonitorEstimatedRadio.IsChecked = false;
                    TourMonitorNoneRadio.IsChecked = false;
                    break;
            }
            TourMonitorWattsBox.Text = _settings.EstimatedMonitorWatts is { } w
                ? Fmt.F(w, "0.#")
                : Fmt.F(EstimatedMonitor.SuggestWatts(null), "0");
            UpdateTourMonitorWattsVisibility();
            TourMonitorErrorBox.Visibility = Visibility.Collapsed;
        }
        finally { _syncingTourMonitor = false; }
    }

    private void UpdateTourMonitorWattsVisibility() =>
        TourMonitorWattsPanel.Visibility = TourMonitorEstimatedRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>
    /// Valida a escolha do passo do monitor — mesma regra da janela Monitor (13.8): uma opção marcada e,
    /// se for estimado, watts de 1 a 150 W (o valor típico, nunca o máximo).
    /// </summary>
    private bool TryGetTourMonitorChoice(out string choice, out double? watts, out string error)
    {
        choice = "";
        watts = null;
        error = "";
        var selected = TourMonitorSelectedChoice;
        if (selected is null) { error = "Escolha uma das três opções."; return false; }
        if (selected != EstimatedMonitor.ChoiceEstimated) { choice = selected; return true; }
        var parsed = TourMonitorWattsBox.Text is not null
            && double.TryParse(TourMonitorWattsBox.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
            ? n : (double?)null;
        if (!EstimatedMonitor.IsValidWatts(parsed))
        {
            error = "Consumo do monitor inválido: use de 1 a 150 W (o valor típico, não o máximo).";
            return false;
        }
        choice = selected;
        watts = parsed;
        return true;
    }

    /// <summary>
    /// Opção marcada no passo do monitor: mostra/esconde o campo de watts e salva na hora, como a
    /// janela Monitor — a escolha persiste mesmo se o tour for pulado depois.
    /// </summary>
    private async void OnTourMonitorChoiceChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingTourMonitor) return;
        UpdateTourMonitorWattsVisibility();
        TourMonitorErrorBox.Visibility = Visibility.Collapsed;
        if (!TryGetTourMonitorChoice(out var choice, out var watts, out _)) return;
        await ApplyMonitorChoiceAsync((choice, watts));
    }

    /// <summary>Watts digitados no passo do monitor: se a opção for estimado e o valor for válido, salva na hora.</summary>
    private async void OnTourMonitorWattsChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncingTourMonitor) return;
        if (TourMonitorSelectedChoice != EstimatedMonitor.ChoiceEstimated) return;
        if (!TryGetTourMonitorChoice(out var choice, out var watts, out _)) return;
        await ApplyMonitorChoiceAsync((choice, watts));
    }

    private void OnTourBackClick(object sender, RoutedEventArgs e)
    {
        if (_tour is not { IsActive: true }) return;
        if (_tour.Back()) ShowTourStep();
    }

    private async void OnTourSkipClick(object sender, RoutedEventArgs e) => await SkipTourAsync();

    private async void OnTourFinishClick(object sender, RoutedEventArgs e)
    {
        _tour?.Finish();
        await EndTourAsync();
    }

    /// <summary>Esc com o tour aberto é pular: marca visto e esconde o overlay.</summary>
    private async void OnTourKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || _tour is not { IsActive: true }) return;
        e.Handled = true;
        await SkipTourAsync();
    }

    /// <summary>Pular (botão ou Esc): marca o tour como pulado e fecha, marcando visto.</summary>
    private async Task SkipTourAsync()
    {
        _tour?.Skip();
        await EndTourAsync();
    }

    /// <summary>
    /// Fecha o tour (pular, concluir, Esc ou fechar a janela): esconde o overlay e marca visto, para não
    /// mostrar de novo na próxima abertura. Salva as configurações na hora.
    /// </summary>
    private async Task EndTourAsync()
    {
        TourOverlay.Visibility = Visibility.Collapsed;
        if (_settings.TourSeen) return;
        _settings = _settings with { TourSeen = true };
        await SaveSettingsAsync();
    }

    /// <summary>Botão "Ver o tour de novo" no painel da engrenagem: reabre o tour a qualquer momento, sem resetar nada.</summary>
    private void OnTourClick(object sender, RoutedEventArgs e) => StartTour();

    private void ApplySettingsToUi()
    {
        _loadingUi = true;
        // As datas mostradas são as do ciclo em dia: se a próxima leitura já passou, a última vira a
        // atual e a próxima é estimada com 30 dias (mesmo avanço do painel). Ao salvar, o ciclo antigo
        // entra no histórico (CycleBook.Remember no salvamento das configurações).
        var (rolledLast, rolledNext) = BillingCycle.RollForward(_settings.LastReadingDate, _settings.NextReadingDate, DateTime.Today);
        LastBox.Text = rolledLast?.ToString("dd/MM/yyyy", Pt) ?? "";
        NextBox.Text = rolledNext?.ToString("dd/MM/yyyy", Pt) ?? "";
        PsuWBox.Text = _settings.PsuRatedW is { } w ? F(w, "0") : "";
        var cert = _settings.PsuCertification ?? "bronze";
        CertBox.SelectedIndex = 0;
        for (var i = 0; i < CertBox.Items.Count; i++)
        {
            if (CertBox.Items[i] is ComboBoxItem { Tag: string tag } && tag == cert) CertBox.SelectedIndex = i;
        }
        EffBox.Text = F(_settings.FixedEfficiencyPercent, "0.##");
        // Etapa B (modo Notebook)
        var mode = _settings.NormalizedDeviceMode;
        DeviceModeBox.SelectedIndex = 0;
        for (var i = 0; i < DeviceModeBox.Items.Count; i++)
        {
            if (DeviceModeBox.Items[i] is ComboBoxItem { Tag: string tag } && tag == mode) DeviceModeBox.SelectedIndex = i;
        }
        ChargerWBox.Text = _settings.ChargerRatedW is { } cw ? F(cw, "0") : "";
        ChargerEffBox.Text = F(_settings.ChargerEfficiencyPercent, "0.##");
        ScreenBox.Text = _settings.ScreenSizeInches is { } si ? F(si, "0.#").Replace('.', ',') : "";
        EstimateScreenCheck.IsChecked = _settings.EstimateScreenByBrightness;
        ExcludeBatteryCheck.IsChecked = _settings.ExcludeBatteryConsumption;
        // Transparência do fundo do widget (13.17): o ValueChanged dispara aqui, mas o _loadingUi guarda a atribuição.
        WidgetOpacitySlider.Value = _settings.WidgetOpacityClamped * 100;
        WidgetOpacityLabel.Text = ((int)Math.Round(_settings.WidgetOpacityClamped * 100)) + "%";
        // Tamanho da fonte (13.23): o SelectionChanged dispara aqui, mas o _loadingUi guarda a atribuição.
        var fontScale = _settings.NormalizedFontScalePercent.ToString(CultureInfo.InvariantCulture);
        FontScaleBox.SelectedIndex = 1;
        for (var i = 0; i < FontScaleBox.Items.Count; i++)
        {
            if (FontScaleBox.Items[i] is ComboBoxItem { Tag: string tag } && tag == fontScale) FontScaleBox.SelectedIndex = i;
        }
        _loadingUi = false;
        UpdateDeviceModeUi();
        UpdateCalibrationUi();
        UpdateCycleHistoryUi();
        UpdateFlagUi();
        _tray?.SetBlink(_settings.TrayBlink);
    }

    /// <summary>
    /// Mostra os campos do modo em vigor: no Notebook somem potência/certificação/eficiência fixa e aparecem
    /// carregador, tela e as duas opções; no Desktop é o contrário. O modo em vigor é o resolvido (auto usa o diagnóstico).
    /// </summary>
    internal void UpdateDeviceModeUi()
    {
        var notebook = _settings.NormalizedDeviceMode == "notebook"
                       || (_settings.NormalizedDeviceMode == "auto" && _notebookMode);
        var desktopVisibility = notebook ? Visibility.Collapsed : Visibility.Visible;
        var notebookVisibility = notebook ? Visibility.Visible : Visibility.Collapsed;
        PsuWPanel.Visibility = desktopVisibility;
        CertPanel.Visibility = desktopVisibility;
        EffPanel.Visibility = desktopVisibility;
        ChargerWPanel.Visibility = notebookVisibility;
        ChargerEffPanel.Visibility = notebookVisibility;
        ScreenPanel.Visibility = notebookVisibility;
        EstimateScreenPanel.Visibility = notebookVisibility;
        ExcludeBatteryPanel.Visibility = notebookVisibility;
        CalibrationPanel.Visibility = notebookVisibility; // Etapa C: texto e botão da calibração só no Notebook
    }

    /// <summary>
    /// Linha da calibração (Etapa C), usada no painel de configurações e no diagnóstico: "resto estimado X W →
    /// calibrado Y W (N amostras)" ou "sem calibração ainda (N amostras coletadas)". O resto estimado vem da
    /// fonte quando disponível; sem ela, vale só o valor calibrado guardado (ou "sem calibração ainda").
    /// </summary>
    internal string CalibrationLine()
    {
        var total = _source?.Calibration.TotalSamples ?? _settings.RestCalibrationSamples;
        var calibrated = _source?.CalibratedRestW ?? _settings.RestCalibratedW;
        if (_source is { } src && calibrated is { } cal)
            return $"resto estimado {F(src.RestW, "0.0")} W → calibrado {F(cal, "0.0")} W ({total} amostras)";
        if (calibrated is { } calOnly)
            return $"resto calibrado {F(calOnly, "0.0")} W ({total} amostras)";
        return total > 0 ? $"sem calibração ainda ({total} amostras coletadas)" : "sem calibração ainda";
    }

    private void UpdateCalibrationUi() => CalibrationText.Text = "Calibração: " + CalibrationLine();

    /// <summary>Etapa C: zera a calibração aprendida (valor e amostras) e salva; o coletor recomeça do zero.</summary>
    private async void OnResetCalibrationClick(object sender, RoutedEventArgs e)
    {
        _source?.ResetCalibration();
        _settings = _settings with { RestCalibratedW = null, RestCalibrationSamples = 0 };
        await SaveSettingsAsync();
        UpdateCalibrationUi();
    }

    private async void OnSettingChanged(object sender, RoutedEventArgs e)
    {
        if (_loadingUi || !IsLoaded) return;
        string? error = null;
        var s = _settings;

        var lastText = LastBox.Text.Trim();
        var nextText = NextBox.Text.Trim();
        if (lastText.Length == 0 && nextText.Length == 0)
            s = s with { LastReadingDate = null, NextReadingDate = null };
        else if (ParseDate(lastText) is { } lastDate && ParseDate(nextText) is { } nextDate && nextDate > lastDate)
            s = s with { LastReadingDate = lastDate, NextReadingDate = nextDate };
        else
            error = "Datas de leitura inválidas: use dd/mm/aaaa, com a próxima leitura depois da atual.";

        var wattsText = PsuWBox.Text.Trim();
        if (wattsText.Length == 0)
            s = s with { PsuRatedW = null, PsuCertification = null };
        else if (Num(wattsText) is { } psuW && psuW > 0 && CertBox.SelectedItem is ComboBoxItem { Tag: string certTag })
            s = s with { PsuRatedW = psuW, PsuCertification = certTag };
        else
            error ??= "Potência da fonte inválida.";

        if (Num(EffBox.Text) is { } eff && eff is >= 50 and <= 100)
            s = s with { FixedEfficiencyPercent = eff };
        else
            error ??= "A eficiência fixa deve estar entre 50 e 100%.";

        // Etapa B (modo Notebook): o seletor troca os campos na hora; a fonte recebe as configurações em SaveSettingsAsync (hot-swap).
        if (DeviceModeBox.SelectedItem is ComboBoxItem { Tag: string modeTag })
            s = s with { DeviceMode = modeTag };
        var chargerText = ChargerWBox.Text.Trim();
        if (chargerText.Length == 0)
            s = s with { ChargerRatedW = null };
        else if (Num(chargerText) is { } chargerW && chargerW > 0)
            s = s with { ChargerRatedW = chargerW };
        else
            error ??= "Potência do carregador inválida.";
        if (Num(ChargerEffBox.Text) is { } chargerEff && chargerEff is >= 50 and <= 100)
            s = s with { ChargerEfficiencyPercent = chargerEff };
        else
            error ??= "A eficiência do carregador deve estar entre 50 e 100%.";
        var screenText = ScreenBox.Text.Trim();
        if (screenText.Length == 0)
            s = s with { ScreenSizeInches = null };
        else if (Num(screenText) is { } screenIn && screenIn is >= 10 and <= 19)
            s = s with { ScreenSizeInches = screenIn };
        else
            error ??= "Tamanho da tela inválido: use de 10 a 19 polegadas.";
        s = s with
        {
            EstimateScreenByBrightness = EstimateScreenCheck.IsChecked == true,
            ExcludeBatteryConsumption = ExcludeBatteryCheck.IsChecked == true
        };

        // se a leitura avançou para a conta seguinte, o ciclo antigo (e os que ficaram no meio) entram no histórico
        s = s with { CycleHistory = CycleBook.Remember(_settings, s) };
        var modeChanged = s.NormalizedDeviceMode != _settings.NormalizedDeviceMode;
        _settings = s;
        _settingsError = error;
        UpdateDeviceModeUi();
        await SaveSettingsAsync();
        if (modeChanged) _ = RefreshFactsAsync(); // "auto" resolve com os fatos mais recentes
        UpdateCycleHistoryUi();
        await RefreshAsync();
    }

    /// <summary>Grava as configurações, uma de cada vez (várias alterações seguidas não se atropelam).</summary>
    private async Task SaveSettingsAsync()
    {
        await _saveGate.WaitAsync();
        try
        {
            await _repo.SaveAsync(_settings);
            if (_source is not null)
            {
                _source.Psu = _settings.Psu;
                _source.Efficiency = _settings.FixedEfficiencyPercent / 100.0;
                // Etapa B (hot-swap): a fonte troca de Desktop para Notebook (ou o contrário) na hora, sem reiniciar.
                // Em "auto" sem fatos ainda, mantém o modo resolvido atual até a primeira leitura do diagnóstico.
                if (_settings.NormalizedDeviceMode != "auto" || _lastFacts is not null)
                    _notebookMode = NotebookPowerCalculator.IsNotebookMode(_settings, _lastFacts);
                _source.ApplyNotebookSettings(_settings, _notebookMode);
            }
        }
        catch (Exception ex)
        {
            ShowError("Erro ao salvar as configurações: " + ex.Message);
        }
        finally
        {
            _saveGate.Release();
        }
    }

    // ---------- bandeira tarifária ----------
    private async void OnFlagClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string flag }) return;
        e.Handled = true;

        if (e.ClickCount >= 2)
        {
            _redMenuTimer.Stop();
            if (flag is "yellow" or "red") await EditFlagValuesAsync(flag);
            return;
        }

        // o temporizador do menu da vermelha começa ANTES de gravar: se o segundo clique do duplo clique chegar
        // enquanto a gravação ainda está em andamento, ele cancela o menu e abre a janela de valores
        if (flag == "red")
        {
            _redMenuTimer.Stop();
            _redMenuTimer.Start();
        }
        await SetActiveFlagAsync(flag);
    }

    private async Task SetActiveFlagAsync(string flag)
    {
        _settings = _settings with { ActiveFlag = flag };
        await SaveSettingsAsync();
        UpdateFlagUi();
        await RefreshAsync();
    }

    private async Task SetRedLevelAsync(int level)
    {
        _settings = _settings with { ActiveFlag = "red", RedFlagLevel = level };
        await SaveSettingsAsync();
        UpdateFlagUi();
        await RefreshAsync();
    }

    private async Task EditFlagValuesAsync(string kind)
    {
        var dialog = new FlagDialog(_settings, kind) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.Result is { } updated)
        {
            _settings = updated;
            await SaveSettingsAsync();
            UpdateFlagUi();
            await RefreshAsync();
        }
    }

    private void ShowRedMenu()
    {
        WindowsTheme.ApplyMenuBrushes();
        var menu = new ContextMenu
        {
            PlacementTarget = FlagRed,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
            Style = (Style)FindResource("PmContextMenu"),
            ItemContainerStyle = (Style)FindResource("PmMenuItem")
        };
        var level1 = new MenuItem { Header = $"Patamar I  (R$ {F(_settings.RedFlag1RsKwh, "0.00000")}/kWh)", IsCheckable = true, IsChecked = _settings.RedFlagLevel != 2 };
        var level2 = new MenuItem { Header = $"Patamar II  (R$ {F(_settings.RedFlag2RsKwh, "0.00000")}/kWh)", IsCheckable = true, IsChecked = _settings.RedFlagLevel == 2 };
        level1.Click += async (_, _) => await SetRedLevelAsync(1);
        level2.Click += async (_, _) => await SetRedLevelAsync(2);
        menu.Items.Add(level1);
        menu.Items.Add(level2);
        menu.IsOpen = true;
    }

    private static void SetFlagVisual(Border border, bool on, string hex)
    {
        var color = (Color)ColorConverter.ConvertFromString(hex);
        if (on)
        {
            // contorno neon da cor da bandeira ativa
            border.BorderBrush = new SolidColorBrush(color);
            border.Effect = new DropShadowEffect { Color = color, BlurRadius = 16, ShadowDepth = 0, Opacity = 0.95 };
            border.Opacity = 1;
        }
        else
        {
            border.SetResourceReference(Border.BorderBrushProperty, "Line");
            border.Effect = null;
            border.Opacity = 0.6;
        }
    }

    private void UpdateFlagUi()
    {
        var active = _settings.ActiveFlag;
        SetFlagVisual(FlagGreen, active == "green", "#39FF14");
        SetFlagVisual(FlagYellow, active == "yellow", "#FFD60A");
        SetFlagVisual(FlagRed, active == "red", "#FF3B30");

        var level = _settings.RedFlagLevel == 2 ? "²" : "¹";
        RedLevelText.Text = level;
        RedLevelText.Visibility = active == "red" ? Visibility.Visible : Visibility.Collapsed;

        var caption = active switch
        {
            "green" => "Bandeira verde: sem adicional.",
            "yellow" => $"Bandeira amarela: R$ {F(_settings.YellowFlagRsKwh, "0.00000")}/kWh. Duplo clique altera o valor.",
            "red" => $"Bandeira vermelha {level}: R$ {F(_settings.FlagInUseRsKwh, "0.00000")}/kWh. Clique escolhe o patamar; duplo clique altera os valores.",
            _ => "Clique na bandeira do mês. Amarela e vermelha: duplo clique define o valor."
        };
        if (_settings.RateIncludesAll) caption += " (Ignorada: o valor do kWh informado já inclui a bandeira.)";
        FlagCaption.Text = caption;
        _tray?.SetFlag(active);
    }

    // ---------- widget flutuante ----------
    private void OnWidgetClick(object sender, RoutedEventArgs e) => SetWidgetEnabled(_widget is null);

    // Engrenagem do cabeçalho: abre e fecha o painel com Widget, Tomadas, Impostos e as configurações da fonte do PC.
    // Densidade da tela: compacta por padrão (cabe em 1080p sem rolar); em janelas bem altas usa os espaços confortáveis.
    // Os dois limites diferentes evitam que a tela fique alternando quando a altura está perto do valor.
    private bool _comfortable;
    private bool _wideLayout;
    private const double WideLayoutMinWidth = 1320; // cada coluna fica com mais de 600 px, o que o cabeçalho do histórico exige

    /// <summary>Janela larga: o consumo fica na coluna da esquerda e o histórico na da direita. Estreita: uma coluna só. Tem folga de 40 px para não ficar trocando.</summary>
    private void UpdateLayoutMode()
    {
        var wide = _wideLayout ? ActualWidth >= WideLayoutMinWidth - 40 : ActualWidth >= WideLayoutMinWidth;
        if (wide == _wideLayout) return;
        _wideLayout = wide;
        WideColumn.Width = wide ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Grid.SetRow(HistoryCard, wide ? 0 : 1);
        Grid.SetColumn(HistoryCard, wide ? 1 : 0);
        HistoryCard.Margin = wide ? new Thickness(12, 0, 0, 0) : new Thickness(0);
        // janela larga: o bloco da esquerda desce até o fim do Histórico (o gráfico por hora estica); na estreita volta o espaçamento de sempre
        if (wide) ViewTabs.Margin = new Thickness(0);
        else ViewTabs.SetResourceReference(FrameworkElement.MarginProperty, "DenGap");
        // cartões extras (consumo por dia, comparação e bandeiras) só existem na janela larga
        LeftExtra.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
        RightExtra.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
        BottomExtra.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
        if (wide)
        {
            BuildInsightCards();
            _ = RefreshInsightsAsync();
        }
    }


    private void UpdateDensity()
    {
        var wantComfortable = _comfortable ? ActualHeight >= 1360 : ActualHeight >= 1400;
        if (wantComfortable == _comfortable) return;
        _comfortable = wantComfortable;
        ApplyDensity(wantComfortable);
        // A densidade repõe as fontes Den* nos valores-base: reaplica a escala escolhida por cima.
        ApplyFontScale(_settings.NormalizedFontScalePercent);
    }

    /// <summary>
    /// Tamanho da fonte (13.23): reescreve os 12 recursos Fs* (base × fator do passo) e as fontes
    /// Den* (base da densidade atual × fator). Recomputa sempre a partir das bases — nunca acumula.
    /// Os DynamicResource atualizam a tela na hora, sem reabrir nada.
    /// </summary>
    private void ApplyFontScale(int percent)
    {
        var r = Application.Current.Resources;
        foreach (var (key, baseSize) in FontScale.Bases)
            r[key] = FontScale.Scaled(baseSize, percent);
        r["DenBigFont"] = FontScale.Scaled(_comfortable ? 40.0 : 30.0, percent);
        r["DenStatFont"] = FontScale.Scaled(_comfortable ? 18.0 : 15.0, percent);
    }

    private static void ApplyDensity(bool comfortable)
    {
        var r = Application.Current.Resources;
        r["DenOuterMargin"] = new Thickness(comfortable ? 12 : 6);
        r["DenOuterPad"] = comfortable ? new Thickness(20, 16, 20, 16) : new Thickness(14, 10, 14, 10);
        r["DenGap"] = new Thickness(0, 0, 0, comfortable ? 14 : 8);
        r["DenBigPad"] = comfortable ? new Thickness(16) : new Thickness(14, 8, 14, 8);
        r["DenCardPad"] = comfortable ? new Thickness(12) : new Thickness(10, 6, 10, 6);
        r["DenChartPad"] = comfortable ? new Thickness(16) : new Thickness(12, 8, 12, 8);
        r["DenProjMargin"] = new Thickness(2, 0, 0, comfortable ? 12 : 6);
        r["DenTipMargin"] = comfortable ? new Thickness(0, 8, 0, 6) : new Thickness(0, 4, 0, 4);
        r["DenTipHeight"] = comfortable ? 20.0 : 16.0;
        r["DenChartHeight"] = comfortable ? 120.0 : 76.0;
        r["DenBigFont"] = comfortable ? 40.0 : 30.0;
        r["DenHistPad"] = comfortable ? new Thickness(16) : new Thickness(10, 8, 10, 8);
        r["DenWeekPad"] = comfortable ? new Thickness(0, 6, 0, 6) : new Thickness(0, 3, 0, 3);
        r["DenLegendMargin"] = comfortable ? new Thickness(2, 10, 0, 0) : new Thickness(2, 6, 0, 0);
        r["DenFootPad"] = comfortable ? new Thickness(14, 10, 14, 10) : new Thickness(12, 6, 12, 6);
        r["DenFootMargin"] = new Thickness(0, comfortable ? 12 : 8, 0, 0);
        r["DenStatFont"] = comfortable ? 18.0 : 15.0;
        r["DenCellHeight"] = comfortable ? 64.0 : 48.0;
        r["DenCellFont"] = comfortable ? 12.0 : 11.0;
        r["DenCellSmallFont"] = comfortable ? 11.0 : 10.0;
        r["DenCellPad"] = comfortable ? new Thickness(6, 4, 6, 4) : new Thickness(4, 2, 4, 2);
    }

    // A linha de status do rodapé fica escondida; só aparece quando há um erro para mostrar.
    private void ShowError(string message)
    {
        StatusText.Text = message;
        StatusText.Visibility = Visibility.Visible;
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e) => SetSettingsOpen(SettingsPanel.Visibility != Visibility.Visible);

    // ---------- atualizador automático (13.16; 13.19: toda abertura + a cada 4 h rodando) ----------
    private bool _checkingUpdate;
    private DispatcherTimer? _updateTimer;

    /// <summary>Verificação automática: na abertura, sempre; com o app rodando, só se já passaram 4 h desde
    /// a última (ver UpdateSchedule.ShouldCheck). Nunca trava o programa: qualquer falha (sem internet, sem
    /// repositório no GitHub ainda) é ignorada e a próxima tentativa é na próxima abertura ou no próximo ciclo.
    /// A hora da tentativa é gravada mesmo quando falha — para não martelar o GitHub sem internet.</summary>
    private async Task CheckForUpdateAsync(bool isStartup)
    {
        try
        {
            if (!UpdateSchedule.ShouldCheck(_settings.LastUpdateCheck, DateTime.Now, isStartup)) return;
            using var client = UpdateChecker.CreateClient();
            var result = await UpdateChecker.CheckAsync(client).ConfigureAwait(false);
            _settings = _settings with { LastUpdateCheck = DateTime.Now };
            try { await _repo.SaveAsync(_settings); } catch { }
            if (result.Status != UpdateChecker.CheckStatus.Available) return;
            await Dispatcher.InvokeAsync(() => OfferUpdate(result));
        }
        catch
        {
            // a verificação nunca pode travar a abertura do programa
        }
    }

    /// <summary>Botão "Verificar atualizações" em Configurações: verifica na hora (não respeita o intervalo de 4 h).</summary>
    private async void OnCheckUpdateClick(object sender, RoutedEventArgs e)
    {
        if (_checkingUpdate) return;
        _checkingUpdate = true;
        UpdateButton.IsEnabled = false;
        UpdateStatusText.Text = "Verificando atualizações…";
        try
        {
            using var client = UpdateChecker.CreateClient();
            var result = await UpdateChecker.CheckAsync(client);
            _settings = _settings with { LastUpdateCheck = DateTime.Now };
            try { await _repo.SaveAsync(_settings); } catch { }
            switch (result.Status)
            {
                case UpdateChecker.CheckStatus.Available:
                    UpdateStatusText.Text = $"Nova versão disponível: {result.LatestVersion}.";
                    OfferUpdate(result);
                    break;
                case UpdateChecker.CheckStatus.UpToDate:
                    UpdateStatusText.Text = $"Você já tem a versão mais recente ({UpdateChecker.DisplayVersion}).";
                    break;
                default:
                    UpdateStatusText.Text = "Não foi possível verificar agora (" + (result.Error ?? "sem conexão") + "). Tente de novo mais tarde.";
                    break;
            }
        }
        catch (Exception ex)
        {
            UpdateStatusText.Text = "Não foi possível verificar agora (" + ex.Message + "). Tente de novo mais tarde.";
        }
        finally
        {
            _checkingUpdate = false;
            UpdateButton.IsEnabled = true;
        }
    }

    /// <summary>Pergunta se baixa e instala a versão nova. "Sim" baixa o Setup.exe para a pasta temporária,
    /// roda o instalador elevado e fecha o programa para o Inno Setup trocar os arquivos (o histórico é mantido).</summary>
    private void OfferUpdate(UpdateChecker.CheckResult result)
    {
        if (result.LatestVersion is null || result.DownloadUrl is null || result.Sha256Url is null) return;
        var answer = MessageBox.Show(this,
            $"Nova versão disponível: {result.LatestVersion} (você está na {UpdateChecker.DisplayVersion}).\n\nBaixar e instalar agora? O instalador fecha o programa, atualiza os arquivos e mantém o histórico.",
            "PowerMonitor — atualização disponível", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;
        _ = DownloadAndInstallUpdateAsync(result);
    }

    private async Task DownloadAndInstallUpdateAsync(UpdateChecker.CheckResult result)
    {
        UpdateStatusText.Text = "Baixando atualização…";
        var tempPath = Path.Combine(Path.GetTempPath(), UpdateChecker.SetupFileName);
        var progress = new Progress<double>(p => UpdateStatusText.Text = $"Baixando atualização… {p:0}%");
        using var client = UpdateChecker.CreateClient();
        // 13.26: baixa e confere o SHA256 da release antes de executar qualquer coisa
        var downloadError = await UpdateChecker.DownloadAndVerifyAsync(
            client, result.DownloadUrl!, result.Sha256Url!, tempPath, progress);
        if (downloadError is not null)
        {
            UpdateStatusText.Text = "Não foi possível baixar a atualização. Tente de novo mais tarde.";
            MessageBox.Show(this, "Não foi possível baixar a atualização: " + downloadError + ".",
                "PowerMonitor", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!UpdateChecker.LaunchInstaller(tempPath))
        {
            UpdateStatusText.Text = "Não foi possível abrir o instalador.";
            MessageBox.Show(this, "Não foi possível abrir o instalador baixado.",
                "PowerMonitor", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        // o instalador (Inno Setup) fecha o programa e troca os arquivos; sair agora libera os arquivos para ele
        _exiting = true;
        Application.Current.Shutdown();
    }

    private void SetSettingsOpen(bool open)
    {
        SettingsPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        SettingsButton.Style = (Style)FindResource(open ? "AccentButton" : "SoftButton");
    }

    /// <summary>Transparência só do fundo do widget (13.17 Corrigido2): o controle aplica na hora no widget e grava a configuração.</summary>
    private void OnWidgetOpacityChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loadingUi || !IsLoaded) return;
        var pct = (int)Math.Round(WidgetOpacitySlider.Value);
        WidgetOpacityLabel.Text = pct + "%";
        var opacity = pct / 100.0;
        _settings = _settings with { WidgetOpacity = opacity };
        if (_widget is not null) _widget.WidgetOpacity = opacity;
        _ = SaveSettingsAsync();
    }

    /// <summary>Tamanho da fonte (13.23): o seletor aplica a escala na hora em todas as telas e grava a configuração.</summary>
    private void OnFontScaleChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingUi || !IsLoaded) return;
        if (FontScaleBox.SelectedItem is not ComboBoxItem { Tag: string tag }) return;
        if (!int.TryParse(tag, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pct)) return;
        var normalized = FontScale.Normalize(pct);
        _settings = _settings with { FontScalePercent = normalized };
        ApplyFontScale(normalized);
        _ = SaveSettingsAsync();
    }

    public void SetWidgetEnabled(bool on, bool save = true)
    {
        if (on && _widget is null)
        {
            var widget = new WidgetWindow();
            widget.CloseRequested += () => SetWidgetEnabled(false);
            widget.OpenRequested += ShowFromTray;
            widget.Moved += (left, top) =>
            {
                _settings = _settings with { WidgetLeft = left, WidgetTop = top };
                _ = SaveSettingsAsync();
            };
            widget.AlwaysOnTop = _settings.WidgetAlwaysOnTop;
            widget.WidgetOpacity = _settings.WidgetOpacityClamped;
            widget.AlwaysOnTopChanged += alwaysOnTop =>
            {
                _settings = _settings with { WidgetAlwaysOnTop = alwaysOnTop };
                _ = SaveSettingsAsync();
            };
            widget.PlaceAt(_settings.WidgetLeft, _settings.WidgetTop);
            _widget = widget;
            widget.Show();
            UpdateWidget();
        }
        else if (!on && _widget is not null)
        {
            var closing = _widget;
            _widget = null;
            closing.Close();
        }

        WidgetButton.Style = (Style)FindResource(on ? "AccentButton" : "SoftButton");
        _tray?.SetWidgetChecked(on);
        if (save)
        {
            _settings = _settings with { WidgetEnabled = on };
            _ = SaveSettingsAsync();
        }
    }

    private void UpdateWidget()
    {
        if (_widget is null) return;
        var rate = _settings.EffectiveRateRsKwh;
        // Etapa B: na bateria o widget mostra o consumo interno, com custo por hora zerado (não entra na conta).
        var onBattery = _snapshot?.OnBattery == true;
        var watts = onBattery && _snapshot?.InternalWatts is { } widgetInternal ? widgetInternal : _lastWatts;
        var costPerHour = onBattery ? 0 : _lastWatts / 1000.0 * rate;
        _widget.SetValues(watts, costPerHour, _dayCost, SourceViews.BadgeFor(GeneralId, _dayMode));
    }
}
