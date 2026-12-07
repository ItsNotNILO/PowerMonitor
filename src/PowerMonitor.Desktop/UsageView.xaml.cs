using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PowerMonitor.Core.Billing;
using PowerMonitor.Core.Collection;

namespace PowerMonitor.Desktop;

/// <summary>Números prontos de uma visualização (a aba Geral ou a de uma tomada).</summary>
public sealed record UsageSnapshot(
    double HourKwh, double HourCost,
    double DayKwh, double DayCost,
    string MonthTitle, double MonthKwh, double MonthCost,
    string Projection, HourBucket[] Hours, int NowHour,
    double DayMeasuredKwh = 0, double DayEstimatedKwh = 0);

/// <summary>Cartões de consumo (agora, hora, dia, mês) e gráfico por hora de uma aba.</summary>
public partial class UsageView : UserControl
{
    private const string TipDefault = "Passe o mouse numa barra para ver kWh e custo da hora.";

    private HourBucket[] _hours = Enumerable.Range(0, 24).Select(_ => new HourBucket(0, 0, 0)).ToArray();
    private int _nowHour = DateTime.Now.Hour;

    public UsageView()
    {
        InitializeComponent();
        TipText.Text = TipDefault;
    }

    public string WattsTextValue => WattsText.Text;

    /// <summary>O cartão "Agora" (linha 0): o tour guiado destaca ele no primeiro passo.</summary>
    public FrameworkElement NowCardElement => NowCard;

    /// <summary>Os cartões "Esta hora", "Hoje" e "Mês" (linha 1): o tour guiado destaca eles no segundo passo.</summary>
    public FrameworkElement SummaryCardsElement => SummaryCards;

    public int ChartElementCount => ChartCanvas.Children.Count + LabelCanvas.Children.Count;

    public double ChartHeight => ChartCanvas.ActualHeight;

    public string DetailTextValue => DetailText.Text;

    public object? DetailTip => DetailText.ToolTip;

    /// <summary>Cor do cartão do ciclo agora: laranja (estimado), verde (medido) ou roxo (híbrido).</summary>
    public SourceMode Tone { get; private set; } = SourceMode.Estimated;

    /// <summary>O cartão do ciclo acompanha o selo: laranja, verde ou roxo, nos dois temas (a cor troca junto com o tema).</summary>
    public void SetTone(SourceMode mode)
    {
        Tone = mode;
        var (bg, text) = mode switch
        {
            SourceMode.Measured => ("OkBg", "OkText"),
            SourceMode.Hybrid => ("HybridBg", "HybridText"),
            _ => ("WarnBg", "WarnText")
        };
        MonthCard.SetResourceReference(Border.BackgroundProperty, bg);
        MonthTitleText.SetResourceReference(TextBlock.ForegroundProperty, text);
        MonthKwhText.SetResourceReference(TextBlock.ForegroundProperty, text);
        MonthCostText.SetResourceReference(TextBlock.ForegroundProperty, text);
    }

    /// <summary>O texto fica limpo na tela; <paramref name="tip"/> (por exemplo, o endereço da tomada) só aparece ao passar o mouse.</summary>
    public void SetLive(double? watts, string detail, string? tip = null)
    {
        WattsText.Text = watts is { } w ? Fmt.F(w, "0") : "--";
        DetailText.Text = detail;
        DetailText.ToolTip = tip;
    }

    /// <summary>Barra dividida de "Agora" (dia híbrido): quanto vem das tomadas e quanto é o PC estimado. Só o Geral usa.</summary>
    public bool SplitVisible => SplitPanel.Visibility == Visibility.Visible;

    public double SplitMeasuredWatts { get; private set; }

    public double SplitEstimatedWatts { get; private set; }

    public void SetSplit(double measuredWatts, double estimatedWatts, string? estimatedLabel = null)
    {
        SplitMeasuredWatts = measuredWatts;
        SplitEstimatedWatts = estimatedWatts;
        SplitMeasuredCol.Width = new GridLength(Math.Max(measuredWatts, 0.001), GridUnitType.Star);
        SplitEstimatedCol.Width = new GridLength(Math.Max(estimatedWatts, 0.001), GridUnitType.Star);
        SplitMeasuredText.Text = "Tomadas " + Fmt.F(measuredWatts, "0") + " W";
        SplitEstimatedText.Text = (estimatedLabel ?? "PC estimado") + " " + Fmt.F(estimatedWatts, "0") + " W";
        SplitPanel.Visibility = Visibility.Visible;
    }

    public void ClearSplit()
    {
        SplitMeasuredWatts = 0;
        SplitEstimatedWatts = 0;
        SplitPanel.Visibility = Visibility.Collapsed;
    }

    /// <summary>Modo Notebook, na bateria: mostra o consumo interno (não entra na conta). Esconde nos outros casos.</summary>
    public bool BatteryVisible => BatteryText.Visibility == Visibility.Visible;

    public string BatteryTextValue => BatteryText.Text;

    public void SetBattery(double internalWatts)
    {
        BatteryText.Text = $"Na bateria: {Fmt.F(internalWatts, "0")} W internos — não entra na conta de luz.";
        BatteryText.Visibility = Visibility.Visible;
    }

    public void ClearBattery()
    {
        BatteryText.Text = "";
        BatteryText.Visibility = Visibility.Collapsed;
    }

    /// <summary>Só o Geral mostra a barrinha do dia (parte medida e parte estimada); as outras visões têm uma fonte só.</summary>
    public bool ShowDayMix { get; set; }

    public bool DayBarVisible => DayBar.Visibility == Visibility.Visible;

    /// <summary>De 0 a 1: a parte do consumo de hoje que foi medida (o resto foi estimado).</summary>
    public double DayMeasuredShare { get; private set; }

    private void UpdateDayBar(UsageSnapshot u)
    {
        var total = u.DayMeasuredKwh + u.DayEstimatedKwh;
        if (!ShowDayMix || u.DayMeasuredKwh <= 0 || u.DayEstimatedKwh <= 0 || total <= 0)
        {
            DayMeasuredShare = 0;
            DayBar.Visibility = Visibility.Collapsed;
            return;
        }

        DayMeasuredShare = u.DayMeasuredKwh / total;
        DayMeasuredCol.Width = new GridLength(u.DayMeasuredKwh, GridUnitType.Star);
        DayEstimatedCol.Width = new GridLength(u.DayEstimatedKwh, GridUnitType.Star);
        DayBar.Visibility = Visibility.Visible;
    }

    public void SetUsage(UsageSnapshot u)
    {
        UpdateDayBar(u);
        HourKwhText.Text = Fmt.F(u.HourKwh, "0.000") + " kWh";
        HourCostText.Text = Fmt.Money(u.HourCost);
        DayKwhText.Text = Fmt.F(u.DayKwh, "0.00") + " kWh";
        DayCostText.Text = Fmt.Money(u.DayCost);
        MonthTitleText.Text = u.MonthTitle;
        MonthKwhText.Text = Fmt.F(u.MonthKwh, "0.0") + " kWh";
        MonthCostText.Text = Fmt.Money(u.MonthCost);
        ProjectionText.Text = u.Projection;
        _hours = u.Hours;
        _nowHour = u.NowHour;
        Redraw();
    }

    public void Redraw() => DrawChart();

    private void OnChartSizeChanged(object sender, SizeChangedEventArgs e) => DrawChart();

    private void DrawChart()
    {
        ChartCanvas.Children.Clear();
        LabelCanvas.Children.Clear();
        var w = ChartCanvas.ActualWidth;
        var h = ChartCanvas.ActualHeight;
        if (w < 50 || h < 10) return;

        var slot = w / 24.0;
        var barW = Math.Max(2, slot - 3);
        var maxWh = Math.Max(1.0, _hours.Max(x => x.TotalKwh) * 1000);

        for (var hr = 0; hr < 24; hr++)
        {
            if (hr % 3 == 0)
            {
                var label = new TextBlock { Text = hr + "h", FontSize = 11 };
                label.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
                Canvas.SetLeft(label, hr * slot);
                LabelCanvas.Children.Add(label);
            }
            if (hr > _nowHour) continue;

            var bucket = _hours[hr];
            var barH = Math.Max(1.0, bucket.TotalKwh * 1000 / maxWh * (h - 4));
            var rect = new System.Windows.Shapes.Rectangle { Width = barW, Height = barH, RadiusX = 2, RadiusY = 2, Tag = hr };
            rect.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, bucket.MeasuredKwh > bucket.EstimatedKwh ? "BarMea" : "BarEst");
            Canvas.SetLeft(rect, hr * slot + 1.5);
            Canvas.SetBottom(rect, 0);
            rect.MouseEnter += OnBarEnter;
            rect.MouseLeave += OnBarLeave;
            ChartCanvas.Children.Add(rect);
        }
    }

    private void OnBarEnter(object sender, MouseEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: int hr }) return;
        var b = _hours[hr];
        TipText.Text = $"{hr}h: {Fmt.F(b.TotalKwh, "0.000")} kWh, {Fmt.Money(b.CostRs)}";
    }

    private void OnBarLeave(object sender, MouseEventArgs e) => TipText.Text = TipDefault;
}
