using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using PowerMonitor.Core.Billing;
using PowerMonitor.Core.Models;
using PowerMonitor.Core.Plugs;
using PowerMonitor.Core.Settings;

namespace PowerMonitor.Desktop;

// Cartões extras da janela larga: consumo por dia/mês (com modos de período e de cor), comparação com o período anterior
// e simulação da conta por bandeira.
public partial class MainWindow
{
    private sealed record CompareRow(string Title, int Days, UsageTotals Current, UsageTotals Previous);

    private sealed record SourceSlice(string Name, bool IsPc, double Kwh, double CostRs, double Percent);

    // rosca "Consumo por fonte" (linha 3, ao lado das bandeiras; só aparece com 2 ou mais fontes)
    private Border _sourceCard = null!;
    private Canvas _sourceCanvas = null!;
    private StackPanel _sourceLegend = null!;
    private readonly List<Button> _sourceButtons = new();
    private string _sourcePeriod = "cycle";   // "today" (hoje), "month" (mês) ou "cycle" (ciclo da conta)
    private IReadOnlyList<SourceSlice> _sourceSlices = Array.Empty<SourceSlice>();
    private static readonly Color[] SourcePalette =
    {
        Color.FromRgb(0x37, 0x8A, 0xDD), Color.FromRgb(0x1D, 0x9E, 0x75), Color.FromRgb(0xE3, 0x9A, 0x1B),
        Color.FromRgb(0x8B, 0x6B, 0xD6), Color.FromRgb(0x8A, 0x8A, 0x85)
    };

    private readonly SemaphoreSlim _insightsGate = new(1, 1);
    private bool _insightsBuilt;
    private string? _insightsError;

    // gráfico principal
    private string _chartPeriod = "30d";     // "30d" (últimos 30 dias), "month" (mês atual), "12m" (últimos 12 meses) ou "profile" (perfil por hora)
    private string _chartColor = "origin";   // "origin" (estimado/medido) ou "intensity" (abaixo, normal, acima, bem acima da média)
    private TextBlock _chartTitle = null!;
    private StackPanel _chartLegend = null!;
    private readonly List<Button> _periodButtons = new();
    private readonly List<Button> _colorButtons = new();
    private Canvas _dailyCanvas = null!;
    private Canvas _dailyLabels = null!;
    private TextBlock _dailyTip = null!;
    private TextBlock _dailySummary = null!;
    private DayBucket[] _dailyBuckets = Array.Empty<DayBucket>(); // uma barra por dia (30 dias, mês atual) ou por mês (12 meses)
    private DateTime[] _barDates = Array.Empty<DateTime>();
    private int[] _barLevels = Array.Empty<int>();
    private DateTime _dailyStart = DateTime.Today;
    private double _dailyAverage;
    private string _dailyTipDefault = "";

    // perfil por hora: média de cada hora nos 30 dias anteriores a hoje (barras largas) e o de hoje por cima (barras finas)
    private HourProfileBucket[] _profileAvg = Array.Empty<HourProfileBucket>();
    private HourProfileBucket[] _profileToday = Array.Empty<HourProfileBucket>();
    private Border _chartSeparator = null!;

    // 13.18: gráfico em tempo real (modo "live" do cartão do gráfico; mesmo cartão, sem ocupar altura nova)
    // e rosca "Para onde vão os watts" (terceira coluna da faixa de baixo, ao lado da rosca por fonte)
    private string _liveRange = "5m";   // "5m", "30m", "1h", "3h", "6h", "12h" ou "24h"
    private Button _liveButton = null!;
    private readonly List<Button> _liveModeButtons = new();
    private readonly List<Button> _liveRangeButtons = new();
    // 13.20: tipo do gráfico em tempo real — "line" (linha), "bar" (barras) ou "donut" (rosca por origem)
    private string _liveType = "line";
    private readonly List<Button> _liveTypeButtons = new();
    // 13.21: cor da linha (e das barras) do tempo real — chave do recurso; nomes para a dica de cada amostra
    private string _liveLineColor = "AccentText";
    private readonly List<Button> _liveColorButtons = new();
    private static readonly Dictionary<string, string> LiveLineColorNames = new()
    {
        ["AccentText"] = "Padrão (azul)",
        ["OkText"] = "Verde",
        ["WarnText"] = "Âmbar",
        ["ErrText"] = "Vermelho",
        ["HybridText"] = "Roxo",
        ["BarRec"] = "Azul"
    };
    private readonly List<PowerSample> _liveBuffer = new(); // amostras ao vivo (a cada 2 s), no máximo 1500 (~50 min)
    private IReadOnlyList<PowerSample> _liveWindow = Array.Empty<PowerSample>(); // amostras da janela atual (buffer ou banco)
    private DateTime _liveFrom = DateTime.Now;
    private DateTime _liveTo = DateTime.Now;
    private ComponentAverages _liveAverages = new(null, null, null, null, null);
    private IReadOnlyList<ComponentSlice> _liveSlices = Array.Empty<ComponentSlice>();
    private IReadOnlyList<OriginSlice> _liveOriginSlices = Array.Empty<OriginSlice>(); // 13.20: fatias da rosca por origem (Medido/Estimado), na mesma faixa
    private Border _componentCard = null!;
    private Canvas _componentCanvas = null!;
    private StackPanel _componentLegend = null!;
    private static readonly Color[] ComponentPalette =
    {
        Color.FromRgb(0x37, 0x8A, 0xDD), Color.FromRgb(0x8B, 0x6B, 0xD6), Color.FromRgb(0x1D, 0x9E, 0x75),
        Color.FromRgb(0xE3, 0x9A, 0x1B), Color.FromRgb(0x8A, 0x8A, 0x85)
    };

    // comparação e bandeiras
    private StackPanel _compareBody = null!;
    private StackPanel _flagBody = null!;
    private readonly List<CompareRow> _compareRows = new();
    private IReadOnlyList<FlagCost> _flagRows = Array.Empty<FlagCost>();
    private double _flagProjectedKwh;

    // 13.22: comparação com a conta importada (só aparece com conta guardada)
    private Border _billCard = null!;
    private StackPanel _billBody = null!;

    // 13.22: botão "Exportar CSV" na barra do gráfico (o período exportado é o que está selecionado)
    private Button _exportCsvButton = null!;

    private static readonly SolidColorBrush LowBarBrush = Frozen(0x2F, 0xB2, 0x6A);
    private static readonly SolidColorBrush NormalBarBrush = Frozen(0x6C, 0x8E, 0xBF);
    private static readonly SolidColorBrush HighBarBrush = Frozen(0xE3, 0x9A, 0x1B);
    private static readonly SolidColorBrush VeryHighBarBrush = Frozen(0xE5, 0x53, 0x4B);

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static SolidColorBrush IntensityBrush(int level) => level switch
    {
        -1 => LowBarBrush,
        1 => HighBarBrush,
        2 => VeryHighBarBrush,
        _ => NormalBarBrush
    };

    // ---------- construção dos cartões (uma vez só) ----------
    private void BuildInsightCards()
    {
        if (_insightsBuilt) return;
        _insightsBuilt = true;

        // gráfico por dia/mês (linha 2, coluna da esquerda)
        _chartLegend = new StackPanel { Orientation = Orientation.Horizontal };
        var dailyCard = NewInsightCard("Consumo por dia · últimos 30 dias", out var dailyBody, out _chartTitle, _chartLegend);
        UpdateChartLegend();

        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        toolbar.Children.Add(ChartButton("30 dias", "30d", OnChartPeriodClick, _periodButtons));
        toolbar.Children.Add(ChartButton("Mês", "month", OnChartPeriodClick, _periodButtons));
        toolbar.Children.Add(ChartButton("12 meses", "12m", OnChartPeriodClick, _periodButtons));
        toolbar.Children.Add(ChartButton("Perfil por hora", "profile", OnChartPeriodClick, _periodButtons));
        // 13.18: "Tempo real" é um modo do mesmo cartão (não entra em _periodButtons, que continua com 4)
        _liveButton = ChartButton("Tempo real", "live", OnChartPeriodClick, _liveModeButtons);
        toolbar.Children.Add(_liveButton);
        var separator = new Border { Width = 1, Height = 16, Margin = new Thickness(6, 0, 10, 0) };
        separator.SetResourceReference(Border.BackgroundProperty, "Line");
        _chartSeparator = separator;
        toolbar.Children.Add(separator);
        toolbar.Children.Add(ChartButton("Origem", "origin", OnChartColorClick, _colorButtons));
        toolbar.Children.Add(ChartButton("Intensidade", "intensity", OnChartColorClick, _colorButtons));
        // 13.18: faixas do tempo real (só aparecem no modo "live", no lugar dos botões de cor)
        foreach (var range in LiveChartMath.Ranges)
            toolbar.Children.Add(ChartButton(range, range, OnLiveRangeClick, _liveRangeButtons));
        // 13.20: tipo do gráfico em tempo real (só aparece no modo "live", depois das faixas)
        toolbar.Children.Add(ChartButton("Linha", "line", OnLiveTypeClick, _liveTypeButtons));
        toolbar.Children.Add(ChartButton("Barras", "bar", OnLiveTypeClick, _liveTypeButtons));
        toolbar.Children.Add(ChartButton("Circular", "donut", OnLiveTypeClick, _liveTypeButtons));
        _liveType = _settings.NormalizedLiveChartType; // escolha salva (banco antigo = linha)
        // 13.21: cor da linha do tempo real (só aparece no modo "live", depois dos tipos) — amostras clicáveis
        foreach (var key in AppSettings.LiveLineColorKeys)
        {
            var swatch = new Button
            {
                Width = 18, Height = 18, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0),
                Margin = new Thickness(2, 0, 0, 0), Tag = key, Cursor = Cursors.Hand,
                ToolTip = LiveLineColorNames[key]
            };
            swatch.SetResourceReference(Control.BackgroundProperty, key);
            swatch.Click += (_, _) => OnLiveColorClick(key);
            _liveColorButtons.Add(swatch);
            toolbar.Children.Add(swatch);
        }
        _liveLineColor = _settings.NormalizedLiveLineColor; // cor salva (banco antigo = AccentText)
        // 13.22: exportar as leituras do período atual em CSV (fica no fim da barra, fora dos grupos de modo)
        _exportCsvButton = new Button
        {
            Content = "Exportar CSV", Height = 24, FontSize = 12, Padding = new Thickness(9, 0, 9, 0),
            Margin = new Thickness(10, 0, 0, 0), ToolTip = "Exporta as leituras do período atual em CSV",
            Style = (Style)FindResource("SoftButton")
        };
        _exportCsvButton.Click += async (_, _) => await ExportCurrentPeriodAsync();
        toolbar.Children.Add(_exportCsvButton);
        StyleChartButtons();

        _dailyTip = InsightText("", 12, "TextSecondary");
        _dailyTip.Height = 18;
        _dailyTip.Margin = new Thickness(0, 0, 0, 4);
        _dailyCanvas = new Canvas { Height = 100, Background = Brushes.Transparent }; // enxuto para a janela larga caber em 1080p sem rolar
        _dailyCanvas.SizeChanged += (_, _) => DrawDailyChart();
        var axis = new Border { Height = 1 };
        axis.SetResourceReference(Border.BackgroundProperty, "Line");
        _dailyLabels = new Canvas { Height = 18, Margin = new Thickness(0, 4, 0, 0) };
        _dailySummary = InsightText("", 12, "TextMuted");
        _dailySummary.TextWrapping = TextWrapping.Wrap;
        _dailySummary.Margin = new Thickness(0, 4, 0, 0);
        dailyBody.Children.Add(toolbar);
        dailyBody.Children.Add(_dailyTip);
        dailyBody.Children.Add(_dailyCanvas);
        dailyBody.Children.Add(axis);
        dailyBody.Children.Add(_dailyLabels);
        dailyBody.Children.Add(_dailySummary);
        LeftExtra.Children.Add(dailyCard);

        // comparação com o período anterior (linha 2, coluna da direita)
        var compareCard = NewInsightCard("Comparação com o período anterior", out _compareBody, out _, null);
        RightExtra.Children.Add(compareCard);

        // 13.22: comparação com a conta importada (só aparece com conta guardada; escondido até lá)
        _billCard = NewInsightCard("Comparação com a conta", out _billBody, out _, null);
        RightExtra.Children.Add(_billCard);

        // simulação da conta por bandeira (linha 3, largura toda)
        var flagCard = NewInsightCard("Simulação da conta por bandeira", out _flagBody, out _, null);

        // consumo por fonte (linha 3, à direita das bandeiras; escondido enquanto houver uma fonte só)
        var sourceToolbar = new StackPanel { Orientation = Orientation.Horizontal };
        sourceToolbar.Children.Add(ChartButton("Hoje", "today", OnSourcePeriodClick, _sourceButtons));
        sourceToolbar.Children.Add(ChartButton("Mês", "month", OnSourcePeriodClick, _sourceButtons));
        sourceToolbar.Children.Add(ChartButton("Ciclo", "cycle", OnSourcePeriodClick, _sourceButtons));
        _sourceCard = NewInsightCard("Consumo por fonte", out var sourceBody, out _, sourceToolbar);
        StyleSourceButtons();
        _sourceCanvas = new Canvas { Width = 72, Height = 72, VerticalAlignment = VerticalAlignment.Center };
        _sourceLegend = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
        var sourceRow = new StackPanel { Orientation = Orientation.Horizontal };
        sourceRow.Children.Add(_sourceCanvas);
        sourceRow.Children.Add(_sourceLegend);
        sourceBody.Children.Add(sourceRow);
        _sourceCard.Width = 420;
        _sourceCard.Margin = new Thickness(12, 8, 0, 0);
        _sourceCard.Visibility = Visibility.Collapsed;

        var bottomGrid = new Grid();
        bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_sourceCard, 1);
        bottomGrid.Children.Add(flagCard);
        bottomGrid.Children.Add(_sourceCard);
        // 13.18: rosca "Para onde vão os watts" (terceira coluna; segue a faixa do gráfico em tempo real)
        _componentCard = NewInsightCard("Para onde vão os watts", out var componentBody, out _, null);
        _componentCanvas = new Canvas { Width = 72, Height = 72, VerticalAlignment = VerticalAlignment.Center };
        _componentLegend = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
        var componentRow = new StackPanel { Orientation = Orientation.Horizontal };
        componentRow.Children.Add(_componentCanvas);
        componentRow.Children.Add(_componentLegend);
        componentBody.Children.Add(componentRow);
        _componentCard.Width = 380;
        _componentCard.Margin = new Thickness(12, 8, 0, 0);
        Grid.SetColumn(_componentCard, 2);
        bottomGrid.Children.Add(_componentCard);
        BottomExtra.Children.Add(bottomGrid);
    }

    private static Border NewInsightCard(string title, out StackPanel body, out TextBlock titleBlock, Panel? legend)
    {
        titleBlock = InsightText(title, 13, "TextPrimary");
        titleBlock.FontWeight = FontWeights.Medium;
        titleBlock.TextTrimming = TextTrimming.CharacterEllipsis;
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(titleBlock);
        if (legend is not null)
        {
            legend.Margin = new Thickness(12, 0, 0, 0);
            legend.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(legend, 1);
            header.Children.Add(legend);
        }
        body = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        var root = new StackPanel();
        root.Children.Add(header);
        root.Children.Add(body);
        var card = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 8, 14, 8),
            Margin = new Thickness(0, 8, 0, 0),
            Child = root
        };
        card.SetResourceReference(Border.BackgroundProperty, "BgSub");
        card.SetResourceReference(Border.BorderBrushProperty, "Line");
        return card;
    }

    private static TextBlock InsightText(string text, double size, string brushKey, double rightMargin = 0, bool bold = false)
    {
        var t = new TextBlock { Text = text, FontSize = size, Margin = new Thickness(0, 0, rightMargin, 0), VerticalAlignment = VerticalAlignment.Center };
        if (bold) t.FontWeight = FontWeights.Medium;
        t.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        return t;
    }

    private static FrameworkElement LegendSquare(string brushKey)
    {
        var b = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };
        b.SetResourceReference(Border.BackgroundProperty, brushKey);
        return b;
    }

    private static FrameworkElement LegendSquare(Brush brush) =>
        new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center, Background = brush };

    private static Grid InsightGrid(int columns, double firstColumnStars)
    {
        var g = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(firstColumnStars, GridUnitType.Star) });
        for (var i = 1; i < columns; i++) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        return g;
    }

    private static void Put(Grid g, UIElement element, int row, int column)
    {
        while (g.RowDefinitions.Count <= row) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        if (column > 0 && element is FrameworkElement fe) fe.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        g.Children.Add(element);
    }

    private static string Cap(string text) => text.Length == 0 ? text : char.ToUpper(text[0], Pt) + text[1..];

    // "nov/26": o pt-BR abrevia os meses com ponto ("nov."), que aqui só atrapalharia
    private static string MonthLabel(DateTime date) => Pt.DateTimeFormat.GetAbbreviatedMonthName(date.Month).TrimEnd('.') + "/" + date.ToString("yy", Pt);

    // ---------- botões de período e de cor ----------
    private Button ChartButton(string text, string tag, Action<string> onClick, List<Button> list)
    {
        var b = new Button { Content = text, Tag = tag, Height = 24, FontSize = 12, Padding = new Thickness(9, 0, 9, 0), Margin = new Thickness(0, 0, 4, 0) };
        b.Click += (_, _) => onClick(tag);
        list.Add(b);
        return b;
    }

    private void StyleChartButtons()
    {
        foreach (var b in _periodButtons) b.Style = (Style)FindResource((string)b.Tag == _chartPeriod ? "AccentButton" : "SoftButton");
        foreach (var b in _colorButtons) b.Style = (Style)FindResource((string)b.Tag == _chartColor ? "AccentButton" : "SoftButton");
        if (_liveButton is not null) _liveButton.Style = (Style)FindResource(_chartPeriod == "live" ? "AccentButton" : "SoftButton");
        foreach (var b in _liveRangeButtons) b.Style = (Style)FindResource((string)b.Tag == _liveRange ? "AccentButton" : "SoftButton");
        foreach (var b in _liveTypeButtons) b.Style = (Style)FindResource((string)b.Tag == _liveType ? "AccentButton" : "SoftButton");
        // no perfil por hora não há origem/intensidade: os botões de cor saem de cena (a altura da barra de botões não muda)
        var colorVisibility = _chartPeriod is "profile" or "live" ? Visibility.Collapsed : Visibility.Visible;
        foreach (var b in _colorButtons) b.Visibility = colorVisibility;
        // no tempo real os botões de cor dão lugar às faixas (5m–24h); o separador fica, separando os modos das faixas
        var liveVisibility = _chartPeriod == "live" ? Visibility.Visible : Visibility.Collapsed;
        foreach (var b in _liveRangeButtons) b.Visibility = liveVisibility;
        foreach (var b in _liveTypeButtons) b.Visibility = liveVisibility;
        StyleLiveColorButtons();
        if (_chartSeparator is not null) _chartSeparator.Visibility = _chartPeriod == "profile" ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>13.21: amostras de cor da linha do tempo real — só no modo live; a ativa ganha borda grossa na cor de destaque.</summary>
    private void StyleLiveColorButtons()
    {
        var liveVisibility = _chartPeriod == "live" ? Visibility.Visible : Visibility.Collapsed;
        foreach (var b in _liveColorButtons)
        {
            b.Visibility = liveVisibility;
            var active = (string)b.Tag == _liveLineColor;
            b.BorderThickness = new Thickness(active ? 2 : 1);
            b.SetResourceReference(Control.BorderBrushProperty, active ? "AccentText" : "Line");
        }
    }

    /// <summary>13.21: troca a cor da linha (e das barras) do tempo real e salva a escolha (só redesenha).</summary>
    private void OnLiveColorClick(string key)
    {
        if (_liveLineColor == key) return;
        _liveLineColor = key;
        _settings = _settings with { LiveLineColor = key };
        _ = SaveSettingsAsync();
        StyleLiveColorButtons();
        DrawLiveChart();
    }

    private void OnLiveRangeClick(string range)
    {
        if (_liveRange == range) return;
        _liveRange = range;
        StyleChartButtons();
        _ = RefreshInsightsAsync();
    }

    /// <summary>13.20: troca o tipo do gráfico em tempo real e salva a escolha (só redesenha; os dados da janela já estão carregados).</summary>
    private void OnLiveTypeClick(string type)
    {
        if (_liveType == type) return;
        _liveType = type;
        _settings = _settings with { LiveChartType = type };
        _ = SaveSettingsAsync();
        StyleChartButtons();
        DrawLiveChart();
    }

    private void OnChartPeriodClick(string period)
    {
        if (_chartPeriod == period) return;
        _chartPeriod = period;
        StyleChartButtons();
        UpdateChartLegend();
        _ = RefreshInsightsAsync();
    }

    private void OnChartColorClick(string color)
    {
        if (_chartColor == color) return;
        _chartColor = color;
        StyleChartButtons();
        UpdateChartLegend();
        DrawDailyChart();
    }

    private void UpdateChartLegend()
    {
        _chartLegend.Children.Clear();
        if (_chartPeriod == "live")
        {
            _chartLegend.Children.Add(LegendSquare("AccentText"));
            _chartLegend.Children.Add(InsightText("Potência na tomada (W)", 12, "TextSecondary"));
        }
        else if (_chartPeriod == "profile")
        {
            _chartLegend.Children.Add(LegendSquare(NormalBarBrush));
            _chartLegend.Children.Add(InsightText("Média 30 dias", 12, "TextSecondary", 12));
            _chartLegend.Children.Add(LegendSquare("AccentText"));
            _chartLegend.Children.Add(InsightText("Hoje", 12, "TextSecondary"));
        }
        else if (_chartColor == "intensity")
        {
            _chartLegend.Children.Add(LegendSquare(LowBarBrush));
            _chartLegend.Children.Add(InsightText("Baixo", 12, "TextSecondary", 10));
            _chartLegend.Children.Add(LegendSquare(NormalBarBrush));
            _chartLegend.Children.Add(InsightText("Normal", 12, "TextSecondary", 10));
            _chartLegend.Children.Add(LegendSquare(HighBarBrush));
            _chartLegend.Children.Add(InsightText("Alto", 12, "TextSecondary", 10));
            _chartLegend.Children.Add(LegendSquare(VeryHighBarBrush));
            _chartLegend.Children.Add(InsightText("Muito alto", 12, "TextSecondary"));
        }
        else
        {
            _chartLegend.Children.Add(LegendSquare("BarEst"));
            _chartLegend.Children.Add(InsightText("Estimado", 12, "TextSecondary", 12));
            _chartLegend.Children.Add(LegendSquare("BarMea"));
            _chartLegend.Children.Add(InsightText("Medido", 12, "TextSecondary"));
        }
    }

    // ---------- atualização dos dados ----------
    private async Task RefreshInsightsAsync()
    {
        await _insightsGate.WaitAsync();
        try
        {
            if (!_wideLayout) return;
            BuildInsightCards();
            _insightsError = null;
            var now = DateTime.Now;
            var today = now.Date;
            var rate = _settings.EffectiveRateRsKwh;

            // 1) gráfico principal, no período escolhido
            await LoadChartDataAsync(now, rate);

            // 2) mês atual × mês passado e ciclo atual × ciclo anterior (só dias completos, para hoje não puxar a conta para baixo)
            _compareRows.Clear();
            var monthStart = new DateTime(today.Year, today.Month, 1);
            var prevMonth = monthStart.AddMonths(-1);
            var kMonth = Math.Min(today.Day - 1, DateTime.DaysInMonth(prevMonth.Year, prevMonth.Month));
            if (kMonth >= 1)
            {
                _compareRows.Add(new CompareRow("Mês atual × mês passado", kMonth,
                    await TotalsAsync(monthStart, kMonth, rate), await TotalsAsync(prevMonth, kMonth, rate)));
            }
            var period = BillingCycle.Current(now, _settings);
            var prevCycle = InsightMath.PreviousCycle(period, _settings);
            var kCycle = Math.Min(Math.Max(0, period.DayNumber(now) - 1), prevCycle.TotalDays);
            if (kCycle >= 1)
            {
                _compareRows.Add(new CompareRow("Ciclo atual × ciclo anterior", kCycle,
                    await TotalsAsync(period.Start, kCycle, rate), await TotalsAsync(prevCycle.Start, kCycle, rate)));
            }
            _compareBody.Children.Clear();
            if (_compareRows.Count == 0) _compareBody.Children.Add(InsightText("Ainda não há um dia completo para comparar.", 12, "TextMuted"));
            foreach (var row in _compareRows) _compareBody.Children.Add(BuildCompareBlock(row));

            // 3) simulação da conta por bandeira (mesma projeção do cartão Ciclo da conta)
            var cycleRows = await _repo.GetRangeAsync(period.Start, period.EndExclusive);
            var cycleBuckets = UsageCalculator.Daily(cycleRows, period.Start, period.TotalDays, rate);
            var cycleWithData = cycleBuckets.Count(b => b.HasData);
            _flagProjectedKwh = cycleWithData > 0 ? cycleBuckets.Sum(b => b.TotalKwh) / cycleWithData * period.TotalDays : 0;
            _flagRows = InsightMath.FlagSimulation(_settings, _flagProjectedKwh);
            BuildFlagBody(period);

            // 4) consumo por fonte (rosca): PC (estimado + tomadas do PC) e cada outro aparelho
            await LoadSourcesAsync(now, cycleRows, rate);

            // 5) 13.22: comparação com a conta importada (só com conta guardada)
            await LoadBillComparisonAsync();
        }
        catch (Exception ex)
        {
            _insightsError = ex.Message;
        }
        finally
        {
            _insightsGate.Release();
        }
    }

    // ---------- consumo por fonte (rosca) ----------
    private void StyleSourceButtons()
    {
        foreach (var b in _sourceButtons) b.Style = (Style)FindResource((string)b.Tag == _sourcePeriod ? "AccentButton" : "SoftButton");
    }

    private void OnSourcePeriodClick(string period)
    {
        if (_sourcePeriod == period) return;
        _sourcePeriod = period;
        StyleSourceButtons();
        _ = RefreshInsightsAsync();
    }

    /// <summary>A rosca só aparece com 2 ou mais fontes: há algum "Outro aparelho" cadastrado ou o ciclo já tem consumo de 2 fontes.</summary>
    private static bool SourceCardVisible(IReadOnlyList<PlugConfig> plugs, IReadOnlyList<SourceTotal> cycleSources) =>
        plugs.Any(p => !p.MeasuresPc) || cycleSources.Count >= 2;

    /// <summary>Até 4 fatias: as 3 maiores e, havendo mais fontes, "Outras (n)" com o resto. Os percentuais somam 100.</summary>
    private static IReadOnlyList<SourceSlice> MakeSourceSlices(IReadOnlyList<SourceTotal> sources)
    {
        var total = sources.Sum(t => t.Kwh);
        if (total <= 0) return Array.Empty<SourceSlice>();
        const int maxSlices = 4;
        var ordered = sources.OrderByDescending(t => t.Kwh).ToList();
        var head = ordered.Count > maxSlices ? ordered.Take(maxSlices - 1).ToList() : ordered;
        var slices = new List<SourceSlice>();
        foreach (var item in head) slices.Add(new SourceSlice(item.Name, item.IsPc, item.Kwh, item.CostRs, item.Kwh / total * 100));
        if (ordered.Count > maxSlices)
        {
            var rest = ordered.Skip(maxSlices - 1).ToList();
            var restKwh = rest.Sum(t => t.Kwh);
            slices.Add(new SourceSlice("Outras (" + rest.Count + ")", false, restKwh, rest.Sum(t => t.CostRs), restKwh / total * 100));
        }
        return slices;
    }

    private async Task LoadSourcesAsync(DateTime now, IEnumerable<PowerSample> cycleRows, double rate)
    {
        var today = now.Date;
        var cycleSources = UsageCalculator.BySource(cycleRows, _settings.Plugs, rate);
        if (!SourceCardVisible(_settings.Plugs, cycleSources))
        {
            ApplySources(Array.Empty<SourceTotal>(), false);
            return;
        }
        var monthStart = new DateTime(today.Year, today.Month, 1);
        IReadOnlyList<SourceTotal> shown = _sourcePeriod switch
        {
            "today" => UsageCalculator.BySource(await _repo.GetRangeAsync(today, today.AddDays(1)), _settings.Plugs, rate),
            "month" => UsageCalculator.BySource(await _repo.GetRangeAsync(monthStart, monthStart.AddMonths(1)), _settings.Plugs, rate),
            _ => cycleSources
        };
        ApplySources(shown, true);
    }

    private void ApplySources(IReadOnlyList<SourceTotal> sources, bool visible)
    {
        _sourceCard.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        _sourceSlices = visible ? MakeSourceSlices(sources) : Array.Empty<SourceSlice>();
        DrawSourceDonut();
    }

    private void DrawSourceDonut()
    {
        _sourceCanvas.Children.Clear();
        _sourceLegend.Children.Clear();
        if (_sourceSlices.Count == 0)
        {
            if (_sourceCard.Visibility == Visibility.Visible) _sourceLegend.Children.Add(InsightText("Sem consumo neste período.", 12, "TextMuted"));
            return;
        }

        const double outer = 36, inner = 21, center = 36;
        static Point P(double radius, double degrees) =>
            new(center + radius * Math.Cos(degrees * Math.PI / 180), center + radius * Math.Sin(degrees * Math.PI / 180));

        var start = -90.0; // a primeira fatia começa no topo, no sentido horário
        for (var i = 0; i < _sourceSlices.Count; i++)
        {
            var slice = _sourceSlices[i];
            var brush = new SolidColorBrush(SourcePalette[i % SourcePalette.Length]);
            brush.Freeze();
            var sweep = Math.Min(359.99, slice.Percent / 100.0 * 360.0);
            if (sweep > 0.05)
            {
                var geometry = new StreamGeometry();
                using (var ctx = geometry.Open())
                {
                    ctx.BeginFigure(P(outer, start), true, true);
                    ctx.ArcTo(P(outer, start + sweep), new Size(outer, outer), 0, sweep > 180, SweepDirection.Clockwise, true, false);
                    ctx.LineTo(P(inner, start + sweep), true, false);
                    ctx.ArcTo(P(inner, start), new Size(inner, inner), 0, sweep > 180, SweepDirection.Counterclockwise, true, false);
                }
                geometry.Freeze();
                _sourceCanvas.Children.Add(new System.Windows.Shapes.Path
                {
                    Data = geometry,
                    Fill = brush,
                    ToolTip = $"{slice.Name}: {F(slice.Kwh, "0.00")} kWh, {Money(slice.CostRs)} ({F(slice.Percent, "0")}%)"
                });
            }
            start += slice.Percent / 100.0 * 360.0;

            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 0, 1) };
            row.Children.Add(LegendSquare(brush));
            var name = slice.Name.Length > 22 ? slice.Name[..21] + "…" : slice.Name;
            row.Children.Add(InsightText(name, 12, "TextPrimary", 8, true));
            row.Children.Add(InsightText($"{F(slice.Kwh, "0.00")} kWh · {Money(slice.CostRs)} · {F(slice.Percent, "0")}%", 12, "TextSecondary"));
            _sourceLegend.Children.Add(row);
        }
    }

    private async Task<UsageTotals> TotalsAsync(DateTime from, int days, double rate) =>
        UsageCalculator.Totals(await _repo.GetRangeAsync(from.Date, from.Date.AddDays(days)), rate);

    // ---------- 13.22: exportar CSV e comparação com a conta ----------
    /// <summary>
    /// O período que o gráfico está mostrando (para exportar o CSV): 30 dias, mês atual, 12 meses,
    /// perfil por hora (os mesmos 30 dias do perfil) ou a faixa do tempo real. Mesmas janelas que
    /// LoadChartDataAsync usa para desenhar.
    /// </summary>
    private (DateTime From, DateTime To, string Label) CurrentChartRange(DateTime now)
    {
        var today = now.Date;
        return _chartPeriod switch
        {
            "month" => (new DateTime(today.Year, today.Month, 1), new DateTime(today.Year, today.Month, 1).AddMonths(1), "mes"),
            "12m" => (new DateTime(today.Year, today.Month, 1).AddMonths(-11), today.AddDays(1), "12-meses"),
            "live" => (now - LiveChartMath.RangeSpan(_liveRange), now, "tempo-real-" + _liveRange),
            _ => (today.AddDays(-29), today.AddDays(1), "30-dias"), // "30d" e "profile" usam os últimos 30 dias
        };
    }

    /// <summary>
    /// Exporta as leituras do período atual em CSV. Sem registros, avisa na dica do gráfico em vez de
    /// gravar um arquivo vazio. O arquivo é UTF-8 com BOM (o Excel abre os acentos certos).
    /// </summary>
    private async Task<bool> ExportCurrentPeriodAsync()
    {
        var (from, to, label) = CurrentChartRange(DateTime.Now);
        return await ExportRangeAsync(from, to, label);
    }

    /// <summary>Exporta as leituras de [from, to) em CSV (o botão chama com o período atual).</summary>
    private async Task<bool> ExportRangeAsync(DateTime from, DateTime to, string label)
    {
        var rows = await _repo.GetRangeAsync(from, to);
        if (rows.Count == 0)
        {
            _dailyTip.Text = "Sem registros neste período para exportar.";
            return false;
        }
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Exportar leituras em CSV",
            Filter = "CSV (*.csv)|*.csv",
            // o fim do nome é o último dia com dados: nas faixas por dia o "to" é o dia seguinte (meia-noite);
            // no tempo real o "to" é a hora atual, então vale ele mesmo
            FileName = "powermonitor-" + label + "-" + from.ToString("yyyy-MM-dd") + "-a-"
                + (to.TimeOfDay == TimeSpan.Zero ? to.AddDays(-1) : to).ToString("yyyy-MM-dd") + ".csv",
        };
        if (dialog.ShowDialog(this) != true) return false;
        await ExportCsvToFile(rows, dialog.FileName);
        _dailyTip.Text = "Exportado: " + rows.Count + (rows.Count == 1 ? " registro" : " registros") + " em " + System.IO.Path.GetFileName(dialog.FileName) + ".";
        return true;
    }

    /// <summary>Grava o CSV das leituras (UTF-8 com BOM) e devolve quantas linhas foram escritas.</summary>
    private static async Task<int> ExportCsvToFile(IReadOnlyList<PowerSample> rows, string path)
    {
        await File.WriteAllTextAsync(path, CsvExport.BuildCsv(rows), new UTF8Encoding(true));
        return rows.Count;
    }

    /// <summary>
    /// Compara o que o app mediu no ciclo da conta importada com o kWh da conta ("suas tomadas cobrem
    /// X% da conta"). Sem conta importada o cartão some; sem medições do app no ciclo, mostra o kWh da
    /// conta e diz que ainda não há medições — nunca um 0% como se fosse dado. A janela do ciclo é a
    /// mesma do cartão Ciclo da conta ([início, fim + 1 dia)).
    /// </summary>
    private async Task LoadBillComparisonAsync()
    {
        if (!_settings.HasImportedBill)
        {
            _billCard.Visibility = Visibility.Collapsed;
            return;
        }
        _billCard.Visibility = Visibility.Visible;
        _billBody.Children.Clear();
        var start = _settings.ImportedBillCycleStart!.Value;
        var end = _settings.ImportedBillCycleEnd!.Value;
        var billKwh = _settings.ImportedBillKwh!.Value;
        var energy = await _repo.GetEnergyAsync(start, end.AddDays(1));
        _billBody.Children.Add(InsightText("Conta: " + F(billKwh, "0.#") + " kWh (" + start.ToString("dd/MM/yyyy", Pt) + " a " + end.ToString("dd/MM/yyyy", Pt) + ")", 12, "TextPrimary"));
        if (energy.Samples == 0)
        {
            _billBody.Children.Add(InsightText("Sem medições do app neste ciclo ainda.", 12, "TextMuted"));
            return;
        }
        _billBody.Children.Add(InsightText("Medido pelo app no ciclo: " + F(energy.TotalKwh, "0.#") + " kWh (" + energy.Samples + (energy.Samples == 1 ? " registro" : " registros") + ")", 12, "TextPrimary"));
        var coverage = BillComparison.CoveragePercent(energy.TotalKwh, billKwh);
        _billBody.Children.Add(InsightText("Suas tomadas cobrem " + F(coverage!.Value, "0") + "% da conta.", 12, "TextPrimary", 0, true));
    }

    /// <summary>Carrega as barras do período escolhido: 30 dias, mês atual (um bloco por dia) ou 12 meses (um bloco por mês).</summary>
    private async Task LoadChartDataAsync(DateTime now, double rate)
    {
        var today = now.Date;
        if (_chartPeriod == "live")
        {
            await LoadLiveDataAsync(now);
            return;
        }
        if (_chartPeriod == "profile")
        {
            await LoadProfileDataAsync(now, rate);
            return;
        }
        DayBucket[] buckets;
        DateTime[] dates;
        int excludeIndex; // a barra em andamento (hoje ou o mês atual) não entra na média das cores
        string title;
        string unit;
        if (_chartPeriod == "12m")
        {
            var firstMonth = new DateTime(today.Year, today.Month, 1).AddMonths(-11);
            var byYear = new Dictionary<int, MonthTotal[]>();
            foreach (var year in new[] { firstMonth.Year, today.Year }.Distinct()) byYear[year] = await _repo.GetMonthlyAsync(year, rate);
            dates = Enumerable.Range(0, 12).Select(i => firstMonth.AddMonths(i)).ToArray();
            buckets = dates.Select(d =>
            {
                var m = byYear[d.Year].FirstOrDefault(x => x.Month == d.Month);
                return m is null ? new DayBucket(0, 0, 0, false, false) : new DayBucket(m.EstimatedKwh, m.MeasuredKwh, m.CostRs, m.EstimatedKwh > 0, m.MeasuredKwh > 0);
            }).ToArray();
            excludeIndex = 11;
            unit = "mês";
            title = "Consumo por mês · 12 meses · " + Money(buckets.Sum(b => b.CostRs));
        }
        else if (_chartPeriod == "month")
        {
            var monthStart = new DateTime(today.Year, today.Month, 1);
            var days = DateTime.DaysInMonth(today.Year, today.Month);
            var rows = await _repo.GetRangeAsync(monthStart, monthStart.AddMonths(1));
            buckets = UsageCalculator.Daily(rows, monthStart, days, rate);
            dates = Enumerable.Range(0, days).Select(i => monthStart.AddDays(i)).ToArray();
            excludeIndex = today.Day - 1;
            unit = "dia";
            title = "Consumo por dia · " + Cap(Pt.DateTimeFormat.GetMonthName(today.Month)) + " de " + today.Year.ToString(Pt);
        }
        else
        {
            var start = today.AddDays(-29);
            var rows = await _repo.GetRangeAsync(start, today.AddDays(1));
            buckets = UsageCalculator.Daily(rows, start, 30, rate);
            dates = Enumerable.Range(0, 30).Select(i => start.AddDays(i)).ToArray();
            excludeIndex = 29;
            unit = "dia";
            title = "Consumo por dia · últimos 30 dias";
        }

        _dailyBuckets = buckets;
        _barDates = dates;
        _dailyStart = dates[0];
        _barLevels = BarIntensities(buckets, excludeIndex);
        _chartTitle.Text = title;

        var withData = buckets.Where(b => b.HasData).ToArray();
        _dailyAverage = withData.Length > 0 ? withData.Average(b => b.TotalKwh) : 0;
        var topIndex = -1;
        for (var i = 0; i < buckets.Length; i++)
        {
            if (buckets[i].HasData && (topIndex < 0 || buckets[i].TotalKwh > buckets[topIndex].TotalKwh)) topIndex = i;
        }
        _dailyTipDefault = topIndex < 0 ? "Sem registros neste período."
            : _chartPeriod == "12m" ? "Passe o mouse numa barra para ver o consumo e o custo do mês."
            : "Passe o mouse numa barra; clique para ver o dia hora a hora.";
        _dailyTip.Text = _dailyTipDefault;

        var topName = topIndex < 0 ? "" : _chartPeriod == "12m" ? MonthLabel(dates[topIndex]) : dates[topIndex].ToString("dd/MM", Pt);
        var summary = topIndex < 0 ? "" : "Linha tracejada: média de " + F(_dailyAverage, "0.00") + " kWh por " + unit + " com dados. Maior consumo: "
                      + topName + ", " + F(buckets[topIndex].TotalKwh, "0.00") + " kWh.";
        var completeWithData = withData.Length - (excludeIndex >= 0 && excludeIndex < buckets.Length && buckets[excludeIndex].HasData ? 1 : 0);
        if (_chartColor == "intensity" && completeWithData < 3)
            summary += " Cores por intensidade precisam de pelo menos 3 " + (unit == "mês" ? "meses completos" : "dias completos") + " com dados.";
        _dailySummary.Text = summary;
        DrawDailyChart();
    }

    // ---------- 13.18: gráfico em tempo real e rosca "Para onde vão os watts" ----------
    /// <summary>
    /// Dados do gráfico em tempo real e da rosca por componente, na faixa escolhida (5m–24h).
    /// Faixas curtas usam o buffer em memória (amostras a cada 2 s); as longas, o banco (1 registro/min).
    /// Sem pontos no buffer curto, cai para o banco na mesma janela (o app recém-aberto também mostra algo).
    /// A rosca usa as mesmas amostras da linha, no mesmo período. Sem dados, estado vazio — nunca valores inventados.
    /// </summary>
    private async Task LoadLiveDataAsync(DateTime now)
    {
        var span = LiveChartMath.RangeSpan(_liveRange);
        var from = now - span;
        IReadOnlyList<PowerSample> samples;
        if (LiveChartMath.RangeUsesBuffer(_liveRange))
        {
            samples = _liveBuffer.Where(s => s.Timestamp.LocalDateTime >= from && s.Timestamp.LocalDateTime <= now).ToArray();
            if (samples.Count < 2) samples = await _repo.GetRangeAsync(from, now);
        }
        else
        {
            samples = await _repo.GetRangeAsync(from, now);
        }
        _liveWindow = samples;
        _liveFrom = from;
        _liveTo = now;
        _liveAverages = LiveChartMath.Averages(samples);
        var (cpuEst, gpuEst) = ComponentEstimatedFlags();
        _liveSlices = LiveChartMath.MakeSlices(_liveAverages, cpuEst, gpuEst);
        _liveOriginSlices = LiveChartMath.OriginShares(samples); // 13.20: rosca por origem, na mesma janela

        _chartTitle.Text = "Potência na tomada em tempo real · " + LiveChartMath.RangeLabel(_liveRange);
        if (samples.Count == 0)
        {
            _dailyTipDefault = "Sem dados ainda neste período.";
            _dailySummary.Text = "";
        }
        else
        {
            var avg = samples.Average(s => s.Watts);
            var peak = samples.Max(s => s.Watts);
            _dailyTipDefault = "Média " + F(avg, "0") + " W · pico " + F(peak, "0") + " W no período.";
            _dailySummary.Text = samples.Count + (samples.Count == 1 ? " registro" : " registros") + " · " + LiveChartMath.RangeLabel(_liveRange) + ".";
        }
        _dailyTip.Text = _dailyTipDefault;
        DrawLiveChart();
        DrawComponentDonut();
    }

    /// <summary>13.18: atualiza o gráfico em tempo real a cada 5 s (mesmo ritmo do painel), sem recarregar os outros cartões.</summary>
    private async Task RefreshLiveChartsAsync()
    {
        if (!_wideLayout || !_insightsBuilt || _chartPeriod != "live") return;
        await _insightsGate.WaitAsync();
        try { await LoadLiveDataAsync(DateTime.Now); }
        catch (Exception ex) { _insightsError = ex.Message; }
        finally { _insightsGate.Release(); }
    }

    /// <summary>
    /// Linha da potência na tomada (Polyline desenhada à mão, como os outros gráficos — sem biblioteca):
    /// eixo Y em W (0 até o teto), eixo X em tempo relativo (terços da janela: -300s, -200s, -100s, 0s).
    /// Com um ponto só, desenha um ponto; sem pontos, deixa o estado vazio do LoadLiveDataAsync.
    /// </summary>
    private void DrawLiveChart()
    {
        _dailyCanvas.Children.Clear();
        _dailyLabels.Children.Clear();
        var w = _dailyCanvas.ActualWidth;
        var h = _dailyCanvas.ActualHeight;
        if (_liveWindow.Count == 0 || w < 50 || h < 10) return;
        var points = LiveChartMath.Downsample(_liveWindow);
        var ticks = LiveChartMath.YTicks(points.Max(s => s.Watts));
        var top = ticks[^1];
        const double labelW = 34; // espaço para os rótulos do eixo Y (0 W, 20 W...)
        var plotW = w - labelW;
        var plotH = h - 4;
        var spanSeconds = Math.Max(1, (_liveTo - _liveFrom).TotalSeconds);

        // 13.20: a rosca por origem não tem eixos — ocupa o canvas sozinha, com a legenda ao lado
        if (_liveType == "donut")
        {
            DrawLiveOriginDonut();
            return;
        }

        foreach (var tick in ticks)
        {
            var y = plotH - tick / top * plotH;
            var grid = new Line { X1 = labelW, X2 = w, Y1 = y, Y2 = y, StrokeThickness = 1, IsHitTestVisible = false };
            grid.SetResourceReference(Shape.StrokeProperty, "Line");
            _dailyCanvas.Children.Add(grid);
            var label = InsightText(F(tick, "0") + " W", 10, "TextMuted");
            Canvas.SetLeft(label, 0);
            Canvas.SetTop(label, Math.Max(0, y - 6));
            _dailyCanvas.Children.Add(label);
        }

        double X(DateTimeOffset ts) => labelW + (ts.LocalDateTime - _liveFrom).TotalSeconds / spanSeconds * plotW;
        double Y(double watts) => plotH - watts / top * plotH;

        if (_liveType == "bar")
        {
            DrawLiveBars(points, labelW, plotW, plotH, top, X);
        }
        else if (points.Count == 1)
        {
            var dot = new Ellipse { Width = 5, Height = 5, IsHitTestVisible = false };
            dot.SetResourceReference(Shape.FillProperty, _liveLineColor);
            Canvas.SetLeft(dot, X(points[0].Timestamp) - 2.5);
            Canvas.SetTop(dot, Y(points[0].Watts) - 2.5);
            _dailyCanvas.Children.Add(dot);
        }
        else
        {
            var poly = new Polyline { StrokeThickness = 1.5, IsHitTestVisible = false };
            poly.SetResourceReference(Shape.StrokeProperty, _liveLineColor);
            poly.Points = new PointCollection(points.Select(s => new Point(X(s.Timestamp), Y(s.Watts))));
            _dailyCanvas.Children.Add(poly);
        }

        foreach (var frac in new[] { 0.0, 1.0 / 3, 2.0 / 3, 1.0 })
        {
            var ago = TimeSpan.FromSeconds(spanSeconds * (1 - frac));
            var label = InsightText(LiveChartMath.RelativeLabel(ago), 11, "TextMuted");
            Canvas.SetLeft(label, Math.Min(labelW + frac * plotW, w - 34));
            _dailyLabels.Children.Add(label);
        }
    }

    /// <summary>
    /// 13.20: barras do gráfico em tempo real — um retângulo por ponto (downsampled), com a mesma grade Y e os
    /// mesmos rótulos X da linha. Largura e passo vêm de LiveChartMath.BarLayout (sem sobreposição); com 1 ponto
    /// só, a coluna fica centralizada no instante dele.
    /// </summary>
    private void DrawLiveBars(IReadOnlyList<PowerSample> points, double labelW, double plotW, double plotH, double top, Func<DateTimeOffset, double> x)
    {
        var (step, barW) = LiveChartMath.BarLayout(points.Count, plotW);
        if (step <= 0 || barW <= 0) return;
        for (var i = 0; i < points.Count; i++)
        {
            var left = points.Count == 1 ? x(points[0].Timestamp) - barW / 2 : labelW + i * step + (step - barW) / 2;
            AddInsightBar(_dailyCanvas, left, barW, 0, points[i].Watts / top * plotH, _liveLineColor);
        }
    }

    /// <summary>
    /// 13.20: rosca por origem do período ("Circular"): quanto da energia da janela foi Medido e quanto foi
    /// Estimado, com a legenda ao lado ("Medido — X Wh (Y%)"). Mesma geometria das outras roscas (ArcTo,
    /// primeira fatia no topo). As fatias usam a cor de texto do selo (OkText para Medido, WarnText para
    /// Estimado); o fundo do selo (OkBg/WarnBg) é um tom claro demais para ler como fatia no tema claro.
    /// Sem energia no período, mostra o estado vazio — nunca uma rosca zerada.
    /// </summary>
    private void DrawLiveOriginDonut()
    {
        if (_liveOriginSlices.Count == 0)
        {
            var empty = InsightText("Sem dados ainda neste período.", 12, "TextMuted");
            Canvas.SetLeft(empty, 12);
            Canvas.SetTop(empty, 41);
            _dailyCanvas.Children.Add(empty);
            return;
        }

        const double outer = 48, inner = 28, centerX = 60, centerY = 50;
        static Point P(double radius, double degrees) =>
            new(centerX + radius * Math.Cos(degrees * Math.PI / 180), centerY + radius * Math.Sin(degrees * Math.PI / 180));

        var start = -90.0; // a primeira fatia começa no topo, no sentido horário
        var legendTop = centerY - _liveOriginSlices.Count * 9; // linhas de 18 px, centralizadas na vertical
        for (var i = 0; i < _liveOriginSlices.Count; i++)
        {
            var slice = _liveOriginSlices[i];
            var brush = (Brush)FindResource(slice.Name == "Medido" ? "OkText" : "WarnText");
            var sweep = Math.Min(359.99, slice.Percent / 100.0 * 360.0);
            if (sweep > 0.05)
            {
                var geometry = new StreamGeometry();
                using (var ctx = geometry.Open())
                {
                    ctx.BeginFigure(P(outer, start), true, true);
                    ctx.ArcTo(P(outer, start + sweep), new Size(outer, outer), 0, sweep > 180, SweepDirection.Clockwise, true, false);
                    ctx.LineTo(P(inner, start + sweep), true, false);
                    ctx.ArcTo(P(inner, start), new Size(inner, inner), 0, sweep > 180, SweepDirection.Counterclockwise, true, false);
                }
                geometry.Freeze();
                _dailyCanvas.Children.Add(new System.Windows.Shapes.Path
                {
                    Data = geometry,
                    Fill = brush,
                    ToolTip = $"{slice.Name}: {F(slice.Wh, "0.0")} Wh ({F(slice.Percent, "0")}%)"
                });
            }
            start += slice.Percent / 100.0 * 360.0;

            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 0, 1) };
            row.Children.Add(LegendSquare(brush));
            row.Children.Add(InsightText(slice.Name + " —", 12, "TextPrimary", 8, true));
            row.Children.Add(InsightText($"{F(slice.Wh, "0.0")} Wh ({F(slice.Percent, "0")}%)", 12, "TextSecondary"));
            Canvas.SetLeft(row, centerX + outer + 16);
            Canvas.SetTop(row, legendTop + i * 18);
            _dailyCanvas.Children.Add(row);
        }
    }

    /// <summary>
    /// Rosca "Para onde vão os watts": mesma geometria da rosca por fonte (ArcTo, 72×72, primeira fatia no topo).
    /// Fatias: Processador, Placa gráfica, Monitor, Restante, Perdas da fonte (média do período, W e % no tooltip).
    /// Sem componentes registrados, mostra o estado vazio — nunca uma rosca zerada como se fosse dado.
    /// </summary>
    private void DrawComponentDonut()
    {
        _componentCanvas.Children.Clear();
        _componentLegend.Children.Clear();
        if (_liveSlices.Count == 0)
        {
            _componentLegend.Children.Add(InsightText("Sem dados ainda neste período.", 12, "TextMuted"));
            return;
        }

        const double outer = 36, inner = 21, center = 36;
        static Point P(double radius, double degrees) =>
            new(center + radius * Math.Cos(degrees * Math.PI / 180), center + radius * Math.Sin(degrees * Math.PI / 180));

        var start = -90.0; // a primeira fatia começa no topo, no sentido horário
        for (var i = 0; i < _liveSlices.Count; i++)
        {
            var slice = _liveSlices[i];
            var brush = new SolidColorBrush(ComponentPalette[i % ComponentPalette.Length]);
            brush.Freeze();
            var sweep = Math.Min(359.99, slice.Percent / 100.0 * 360.0);
            if (sweep > 0.05)
            {
                var geometry = new StreamGeometry();
                using (var ctx = geometry.Open())
                {
                    ctx.BeginFigure(P(outer, start), true, true);
                    ctx.ArcTo(P(outer, start + sweep), new Size(outer, outer), 0, sweep > 180, SweepDirection.Clockwise, true, false);
                    ctx.LineTo(P(inner, start + sweep), true, false);
                    ctx.ArcTo(P(inner, start), new Size(inner, inner), 0, sweep > 180, SweepDirection.Counterclockwise, true, false);
                }
                geometry.Freeze();
                _componentCanvas.Children.Add(new System.Windows.Shapes.Path
                {
                    Data = geometry,
                    Fill = brush,
                    ToolTip = $"{slice.Name}: média {F(slice.Watts, "0")} W ({F(slice.Percent, "0")}%)"
                });
            }
            start += slice.Percent / 100.0 * 360.0;

            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 0, 1) };
            row.Children.Add(LegendSquare(brush));
            var name = InsightText(slice.Name, 12, "TextPrimary", 8, true);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            name.MaxWidth = 170;
            row.Children.Add(name);
            row.Children.Add(InsightText($"{F(slice.Watts, "0")} W · {F(slice.Percent, "0")}%", 12, "TextSecondary"));
            _componentLegend.Children.Add(row);
        }
    }

    /// <summary>
    /// 13.18: CPU/GPU são "(estimativa)" quando a fonte do valor começa por "estimado" (mesma regra do diagnóstico).
    /// Vale o breakdown ao vivo; sem ele, o dos fatos do diagnóstico; sem nenhum dos dois, estimado (o caso comum:
    /// sem sensor de potência, o valor vem de uso × TDP).
    /// </summary>
    private (bool Cpu, bool Gpu) ComponentEstimatedFlags()
    {
        var b = _snapshot?.Breakdown;
        var cpuSrc = b?.CpuSource ?? _lastFacts?.CpuSource;
        var gpuSrc = b?.GpuSource ?? _lastFacts?.GpuSource;
        return (IsEstimatedSource(cpuSrc), IsEstimatedSource(gpuSrc));
    }

    private static bool IsEstimatedSource(string? source) =>
        source is null || source.StartsWith("estimado", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Perfil por hora: média de cada hora do dia nos 30 dias anteriores a hoje (só o tempo com registro em cada hora)
    /// e o mesmo cálculo só para hoje, que é desenhado por cima.
    /// </summary>
    private async Task LoadProfileDataAsync(DateTime now, double rate)
    {
        var today = now.Date;
        var start = today.AddDays(-30);
        var previousRows = await _repo.GetRangeAsync(start, today);
        var todayRows = await _repo.GetRangeAsync(today, today.AddDays(1));
        _profileAvg = UsageCalculator.HourProfile(previousRows, start, 30, rate);
        _profileToday = UsageCalculator.HourProfile(todayRows, today, 1, rate);
        var daysWithData = UsageCalculator.Daily(previousRows, start, 30, rate).Count(b => b.HasData);

        _chartTitle.Text = "Perfil por hora · média dos últimos 30 dias";
        var peak = -1;
        for (var h = 0; h < 24; h++)
        {
            if (_profileAvg[h].HasData && (peak < 0 || _profileAvg[h].AvgKwhPerHour > _profileAvg[peak].AvgKwhPerHour)) peak = h;
        }
        _dailyTipDefault = peak < 0 ? "Sem registros nos dias anteriores a hoje para montar o perfil."
            : "Passe o mouse numa barra para ver a média da hora e o consumo de hoje.";
        _dailyTip.Text = _dailyTipDefault;
        _dailySummary.Text = peak < 0 ? ""
            : "Média de kWh por hora nos " + daysWithData + (daysWithData == 1 ? " dia" : " dias") + " antes de hoje (só o tempo com registro). Barra fina: hoje. Pico às "
              + peak.ToString("00", Pt) + "h: " + F(_profileAvg[peak].AvgKwhPerHour, "0.00") + " kWh/h.";
        DrawDailyChart();
    }

    private void DrawProfileChart()
    {
        var w = _dailyCanvas.ActualWidth;
        var h = _dailyCanvas.ActualHeight;
        if (_profileAvg.Length != 24 || _profileToday.Length != 24 || w < 50 || h < 10) return;

        var slot = w / 24;
        var barW = Math.Max(2, slot - 4);
        var todayW = Math.Max(2, barW * 0.5);
        var max = 0.001;
        for (var i = 0; i < 24; i++) max = Math.Max(max, Math.Max(_profileAvg[i].AvgKwhPerHour, _profileToday[i].AvgKwhPerHour));

        for (var i = 0; i < 24; i++)
        {
            if (i % 3 == 0)
            {
                var label = InsightText(i + "h", 11, "TextMuted");
                Canvas.SetLeft(label, Math.Min(i * slot, w - 24));
                _dailyLabels.Children.Add(label);
            }

            var hit = new Rectangle { Width = slot, Height = h, Fill = Brushes.Transparent, Tag = i };
            Canvas.SetLeft(hit, i * slot);
            Canvas.SetBottom(hit, 0);
            hit.MouseEnter += OnProfileBarEnter;
            hit.MouseLeave += (_, _) => _dailyTip.Text = _dailyTipDefault;
            _dailyCanvas.Children.Add(hit);

            AddInsightBar(_dailyCanvas, i * slot + 2, barW, 0, _profileAvg[i].AvgKwhPerHour / max * (h - 4), NormalBarBrush);
            AddInsightBar(_dailyCanvas, i * slot + 2 + (barW - todayW) / 2, todayW, 0, _profileToday[i].AvgKwhPerHour / max * (h - 4), "AccentText");
        }
    }

    private void OnProfileBarEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: int hour } || hour < 0 || hour > 23 || _profileAvg.Length != 24) return;
        var avg = _profileAvg[hour];
        var todayBucket = _profileToday[hour];
        var name = hour.ToString("00", Pt) + "h–" + ((hour + 1) % 24).ToString("00", Pt) + "h: ";
        var avgText = avg.HasData
            ? "média " + F(avg.AvgKwhPerHour, "0.000") + " kWh/h (≈ " + F(avg.AvgWatts, "0") + " W), " + Money(avg.AvgCostPerHour) + "/h"
            : "sem registros nos dias anteriores";
        var todayText = todayBucket.HasData ? " · hoje " + F(todayBucket.AvgKwhPerHour, "0.000") + " kWh/h" : " · hoje sem registro";
        _dailyTip.Text = name + avgText + todayText;
    }

    /// <summary>
    /// Nível de cada barra em relação à média das barras completas com dados (a barra em andamento fica de fora):
    /// -1 abaixo, 0 normal, 1 acima, 2 bem acima. Com menos de 3 barras de referência não há nível (tudo 0), como no calendário.
    /// </summary>
    private static int[] BarIntensities(IReadOnlyList<DayBucket> buckets, int excludeIndex)
    {
        var levels = new int[buckets.Count];
        var refs = buckets.Where((b, i) => b.HasData && i != excludeIndex).ToArray();
        if (refs.Length < 3) return levels;
        var average = refs.Average(b => b.TotalKwh);
        for (var i = 0; i < levels.Length; i++)
        {
            if (i != excludeIndex && buckets[i].HasData) levels[i] = DayIntensity(buckets[i].TotalKwh, average, refs.Length);
        }
        return levels;
    }

    // ---------- gráfico ----------
    private void DrawDailyChart()
    {
        if (!_insightsBuilt) return;
        _dailyCanvas.Children.Clear();
        _dailyLabels.Children.Clear();
        if (_chartPeriod == "live")
        {
            DrawLiveChart();
            return;
        }
        if (_chartPeriod == "profile")
        {
            DrawProfileChart();
            return;
        }
        var n = _dailyBuckets.Length;
        var w = _dailyCanvas.ActualWidth;
        var h = _dailyCanvas.ActualHeight;
        if (n == 0 || w < 50 || h < 10) return;

        var slot = w / n;
        var barW = Math.Max(2, slot - 3);
        var max = Math.Max(0.001, _dailyBuckets.Max(b => b.TotalKwh));
        var byMonth = _chartPeriod == "12m";

        for (var i = 0; i < n; i++)
        {
            var date = _barDates[i];
            var bucket = _dailyBuckets[i];

            if (byMonth || i % 5 == 0 || i == n - 1)
            {
                var label = InsightText(byMonth ? MonthLabel(date) : date.ToString("dd/MM", Pt), 11, "TextMuted");
                Canvas.SetLeft(label, Math.Min(i * slot, w - 34));
                _dailyLabels.Children.Add(label);
            }

            // área invisível da barra inteira: a dica funciona também sem registro, e (por dia) o clique abre o dia hora a hora
            var hit = new Rectangle { Width = slot, Height = h, Fill = Brushes.Transparent, Tag = i };
            Canvas.SetLeft(hit, i * slot);
            Canvas.SetBottom(hit, 0);
            hit.MouseEnter += OnDailyBarEnter;
            hit.MouseLeave += (_, _) => _dailyTip.Text = _dailyTipDefault;
            if (bucket.HasData && !byMonth)
            {
                hit.Cursor = System.Windows.Input.Cursors.Hand;
                hit.MouseLeftButtonUp += (_, _) => _ = OpenDayDialogAsync(date);
            }
            _dailyCanvas.Children.Add(hit);

            var left = i * slot + 1.5;
            if (_chartColor == "intensity")
            {
                AddInsightBar(_dailyCanvas, left, barW, 0, bucket.TotalKwh / max * (h - 4), IntensityBrush(_barLevels[i]));
            }
            else
            {
                var measuredH = bucket.MeasuredKwh / max * (h - 4);
                var estimatedH = bucket.EstimatedKwh / max * (h - 4);
                AddInsightBar(_dailyCanvas, left, barW, 0, measuredH, "BarMea");
                AddInsightBar(_dailyCanvas, left, barW, measuredH, estimatedH, "BarEst");
            }
        }

        if (_dailyAverage > 0)
        {
            var y = h - _dailyAverage / max * (h - 4);
            var line = new Line { X1 = 0, X2 = w, Y1 = y, Y2 = y, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 4, 3 }, IsHitTestVisible = false };
            line.SetResourceReference(Shape.StrokeProperty, "TextMuted");
            _dailyCanvas.Children.Add(line);
        }
    }

    private static void AddInsightBar(Canvas canvas, double left, double barW, double bottom, double height, string brushKey)
    {
        var rect = NewBar(left, barW, bottom, height);
        if (rect is null) return;
        rect.SetResourceReference(Shape.FillProperty, brushKey);
        canvas.Children.Add(rect);
    }

    private static void AddInsightBar(Canvas canvas, double left, double barW, double bottom, double height, Brush fill)
    {
        var rect = NewBar(left, barW, bottom, height);
        if (rect is null) return;
        rect.Fill = fill;
        canvas.Children.Add(rect);
    }

    private static Rectangle? NewBar(double left, double barW, double bottom, double height)
    {
        if (height <= 0) return null;
        var rect = new Rectangle { Width = barW, Height = Math.Max(1.0, height), RadiusX = 2, RadiusY = 2, IsHitTestVisible = false };
        Canvas.SetLeft(rect, left);
        Canvas.SetBottom(rect, bottom);
        return rect;
    }

    private void OnDailyBarEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: int index } || index < 0 || index >= _dailyBuckets.Length) return;
        var b = _dailyBuckets[index];
        var date = _barDates[index];
        var name = _chartPeriod == "12m" ? Cap(date.ToString("MMMM 'de' yyyy", Pt)) : date.ToString("ddd dd/MM", Pt);
        _dailyTip.Text = b.HasData ? name + ": " + F(b.TotalKwh, "0.000") + " kWh, " + Money(b.CostRs) : name + ": sem registro";
    }

    // ---------- comparação com o período anterior ----------
    private StackPanel BuildCompareBlock(CompareRow row)
    {
        var block = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        block.Children.Add(InsightText(row.Title, 12, "TextPrimary", 0, true));
        block.Children.Add(InsightText("Primeiros " + row.Days + (row.Days == 1 ? " dia completo" : " dias completos") + " de cada período", 11, "TextMuted"));

        if (row.Previous.Samples == 0 || row.Previous.TotalKwh <= 0)
        {
            var now = InsightText("Atual: " + F(row.Current.TotalKwh, "0.00") + " kWh · " + Money(row.Current.CostRs), 12, "TextPrimary");
            now.Margin = new Thickness(0, 6, 0, 0);
            block.Children.Add(now);
            var none = InsightText("Sem registros no período anterior para comparar. Quando houver, a variação aparece aqui.", 12, "TextMuted");
            none.TextWrapping = TextWrapping.Wrap;
            none.Margin = new Thickness(0, 2, 0, 0);
            block.Children.Add(none);
            return block;
        }

        var g = InsightGrid(4, 1.0);
        Put(g, InsightText("", 11, "TextMuted"), 0, 0);
        Put(g, InsightText("Atual", 11, "TextMuted"), 0, 1);
        Put(g, InsightText("Anterior", 11, "TextMuted"), 0, 2);
        Put(g, InsightText("Variação", 11, "TextMuted"), 0, 3);
        Put(g, InsightText("Consumo", 12, "TextSecondary"), 1, 0);
        Put(g, InsightText(F(row.Current.TotalKwh, "0.00") + " kWh", 12, "TextPrimary"), 1, 1);
        Put(g, InsightText(F(row.Previous.TotalKwh, "0.00") + " kWh", 12, "TextPrimary"), 1, 2);
        Put(g, DeltaText(row.Current.TotalKwh, row.Previous.TotalKwh), 1, 3);
        Put(g, InsightText("Custo", 12, "TextSecondary"), 2, 0);
        Put(g, InsightText(Money(row.Current.CostRs), 12, "TextPrimary"), 2, 1);
        Put(g, InsightText(Money(row.Previous.CostRs), 12, "TextPrimary"), 2, 2);
        Put(g, DeltaText(row.Current.CostRs, row.Previous.CostRs), 2, 3);
        block.Children.Add(g);
        return block;
    }

    // consumo maior que o período anterior fica vermelho, menor fica verde, e variação pequena é "igual"
    private static TextBlock DeltaText(double current, double previous)
    {
        var pct = InsightMath.PercentChange(current, previous);
        if (pct is null) return InsightText("—", 12, "TextMuted");
        if (Math.Abs(pct.Value) < 3) return InsightText("≈ igual", 12, "TextSecondary");
        var up = pct.Value > 0;
        return InsightText((up ? "+" : "−") + F(Math.Abs(pct.Value), "0") + "%", 12, up ? "ErrText" : "OkText", 0, true);
    }

    // ---------- simulação por bandeira (faixa na largura toda) ----------
    private void BuildFlagBody(BillingPeriod period)
    {
        _flagBody.Children.Clear();
        string? message = null;
        if (_settings.RateIncludesAll) message = "A tarifa informada já inclui a bandeira e os tributos, então não dá para separar a bandeira. Para simular, informe a tarifa sem bandeira em Impostos.";
        else if (_settings.TariffRsKwh <= 0) message = "Informe a tarifa em Impostos para simular a conta em cada bandeira.";
        else if (_flagRows.Count == 0) message = "Ainda não há medições neste ciclo para projetar a conta.";
        if (message is not null)
        {
            var text = InsightText(message, 12, "TextMuted");
            text.TextWrapping = TextWrapping.Wrap;
            _flagBody.Children.Add(text);
            return;
        }

        var strip = new UniformGrid { Columns = 3 };
        var green = _flagRows[0].CostRs;
        for (var i = 0; i < _flagRows.Count; i++)
        {
            var flag = _flagRows[i];
            var inUse = _settings.ActiveFlag == flag.Key;
            var cell = new StackPanel { Margin = new Thickness(i == 0 ? 0 : 12, 0, 0, 0) };

            var head = new StackPanel { Orientation = Orientation.Horizontal };
            var dot = new Ellipse { Width = 9, Height = 9, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            dot.Fill = new SolidColorBrush(flag.Key switch
            {
                "green" => Color.FromRgb(0x2E, 0xE8, 0x6A),
                "yellow" => Color.FromRgb(0xFF, 0xD6, 0x0A),
                _ => Color.FromRgb(0xFF, 0x45, 0x3A)
            });
            head.Children.Add(dot);
            head.Children.Add(InsightText(flag.Label + (inUse ? " · em uso" : ""), 12, "TextPrimary", 0, inUse));
            cell.Children.Add(head);

            var cost = InsightText(Money(flag.CostRs), 16, "TextPrimary", 0, true);
            cost.Margin = new Thickness(0, 2, 0, 0);
            cell.Children.Add(cost);
            cell.Children.Add(InsightText("R$ " + F(flag.RateRsKwh, "0.0000") + "/kWh" + (i == 0 ? "" : " · + " + Money(flag.CostRs - green) + " sobre a verde"), 11, "TextMuted"));
            strip.Children.Add(cell);
        }
        _flagBody.Children.Add(strip);

        var caption = InsightText(
            "Projeção do ciclo de " + period.Start.ToString("dd/MM", Pt) + " a " + period.EndInclusive.ToString("dd/MM", Pt) + ": " + F(_flagProjectedKwh, "0.0")
            + " kWh (média dos dias com dados vezes os dias do ciclo). Preços com ICMS e PIS/COFINS embutidos.", 11, "TextMuted");
        caption.TextWrapping = TextWrapping.Wrap;
        caption.Margin = new Thickness(0, 4, 0, 0);
        _flagBody.Children.Add(caption);
    }
}
