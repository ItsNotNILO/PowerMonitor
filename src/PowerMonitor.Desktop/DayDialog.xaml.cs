using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shapes;
using PowerMonitor.Core.Billing;

namespace PowerMonitor.Desktop;

/// <summary>Consumo e custo de um dia do calendário, hora a hora (barras: medido embaixo, depois o recuperado da tomada, estimado em cima).</summary>
public partial class DayDialog : Window
{
    private readonly HourBucket[] _hours;
    private readonly string _tipDefault;

    public DayDialog(DateTime day, HourBucket[] hours)
    {
        InitializeComponent();
        _hours = hours;

        var title = day.ToString("dddd, dd 'de' MMMM 'de' yyyy", Fmt.Pt);
        TitleText.Text = char.ToUpper(title[0], Fmt.Pt) + title[1..];

        var est = hours.Sum(h => h.EstimatedKwh);
        var mea = hours.Sum(h => h.MeasuredKwh);
        var recovered = hours.Sum(h => h.RecoveredKwh);
        OriginText.Text = (mea > 0 && est > 0 ? "Parte medida pela tomada, parte estimada pelo programa"
            : mea > 0 ? "Medido pela tomada"
            : est > 0 ? "Estimado pelo programa"
            : "Sem medição neste dia")
            + (recovered > 0 ? " (" + Fmt.F(recovered, "0.000") + " kWh recuperados do histórico da tomada)" : "");
        KwhText.Text = Fmt.F(TotalKwh, "0.000") + " kWh";
        CostText.Text = Fmt.Money(hours.Sum(h => h.CostRs));

        var peak = -1;
        for (var i = 0; i < hours.Length; i++)
        {
            if (hours[i].TotalKwh > 0 && (peak < 0 || hours[i].TotalKwh > hours[peak].TotalKwh)) peak = i;
        }
        _tipDefault = peak >= 0
            ? "Maior consumo: " + peak + "h (" + Fmt.F(hours[peak].TotalKwh, "0.000") + " kWh). Passe o mouse numa barra para ver cada hora."
            : "Sem consumo registrado neste dia.";
        TipText.Text = _tipDefault;
    }

    public double TotalKwh => _hours.Sum(h => h.TotalKwh);

    /// <summary>Parte do consumo do dia que veio da recuperação do histórico da tomada.</summary>
    public double RecoveredKwh => _hours.Sum(h => h.RecoveredKwh);

    public int HoursWithData => _hours.Count(h => h.TotalKwh > 0);

    public int ChartElementCount => ChartCanvas.Children.Count + LabelCanvas.Children.Count;

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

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
        var maxKwh = Math.Max(0.001, _hours.Max(x => x.TotalKwh));

        for (var hr = 0; hr < 24; hr++)
        {
            if (hr % 3 == 0)
            {
                var label = new TextBlock { Text = hr + "h", FontSize = 11 };
                label.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
                Canvas.SetLeft(label, hr * slot);
                LabelCanvas.Children.Add(label);
            }

            // área invisível da hora inteira, para a dica funcionar também nas horas sem consumo
            var hit = new Rectangle { Width = slot, Height = h, Fill = System.Windows.Media.Brushes.Transparent, Tag = hr };
            Canvas.SetLeft(hit, hr * slot);
            Canvas.SetBottom(hit, 0);
            hit.MouseEnter += OnBarEnter;
            hit.MouseLeave += OnBarLeave;
            ChartCanvas.Children.Add(hit);

            var bucket = _hours[hr];
            var recoveredH = bucket.RecoveredKwh / maxKwh * (h - 4);
            var measuredH = (bucket.MeasuredKwh - bucket.RecoveredKwh) / maxKwh * (h - 4); // o recuperado já está dentro do medido
            var estimatedH = bucket.EstimatedKwh / maxKwh * (h - 4);
            AddBar(hr, slot, barW, 0, measuredH, "BarMea");
            AddBar(hr, slot, barW, measuredH, recoveredH, "BarRec");
            AddBar(hr, slot, barW, measuredH + recoveredH, estimatedH, "BarEst");
        }
    }

    private void AddBar(int hr, double slot, double barW, double bottom, double height, string brushKey)
    {
        if (height <= 0) return;
        var rect = new Rectangle { Width = barW, Height = Math.Max(1.0, height), RadiusX = 2, RadiusY = 2, IsHitTestVisible = false };
        rect.SetResourceReference(Shape.FillProperty, brushKey);
        Canvas.SetLeft(rect, hr * slot + 1.5);
        Canvas.SetBottom(rect, bottom);
        ChartCanvas.Children.Add(rect);
    }

    private void OnBarEnter(object sender, MouseEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: int hr }) return;
        var b = _hours[hr];
        TipText.Text = b.TotalKwh > 0
            ? $"{hr}h: {Fmt.F(b.TotalKwh, "0.000")} kWh, {Fmt.Money(b.CostRs)}"
              + (b.RecoveredKwh > 0 ? $" (recuperado da tomada: {Fmt.F(b.RecoveredKwh, "0.000")} kWh)" : "")
            : $"{hr}h: sem consumo registrado";
    }

    private void OnBarLeave(object sender, MouseEventArgs e) => TipText.Text = _tipDefault;
}
