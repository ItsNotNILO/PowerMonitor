using System.Windows;
using System.Windows.Controls;
using PowerMonitor.Core.Plugs;

namespace PowerMonitor.Desktop;

/// <summary>
/// Pergunta única da 13.25 ao encontrar histórico guardado numa tomada Tapo. Nada foi gravado ainda:
/// só o botão "Restaurar agora" autoriza a importação. Fechar no X vale como "Agora não".
/// </summary>
public sealed class HistoryRestoreDialog : Window
{
    public HistoryRestoreDialog(string plugName, HistoryDetectionResult detection)
    {
        Title = "Histórico da tomada";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontFamily = new System.Windows.Media.FontFamily("Segoe UI");
        SetResourceReference(BackgroundProperty, "BgCard");
        SetResourceReference(ForegroundProperty, "TextPrimary");
        SetResourceReference(FontSizeProperty, "Fs13");

        var panel = new StackPanel { Margin = new Thickness(20, 16, 20, 16) };

        var title = new TextBlock
        {
            Text = "Histórico encontrado na tomada",
            FontWeight = FontWeights.Medium,
            Margin = new Thickness(0, 0, 0, 8)
        };
        title.SetResourceReference(TextBlock.FontSizeProperty, "Fs15");
        panel.Children.Add(title);

        var period = detection.FirstMissing is { } first && detection.LastMissing is { } last
            ? first.Date == last.Date
                ? " em " + first.ToString("dd/MM/yyyy", Fmt.Pt)
                : " entre " + first.ToString("dd/MM/yyyy", Fmt.Pt) + " e " + last.ToString("dd/MM/yyyy", Fmt.Pt)
            : "";
        var detail = new List<string>();
        if (detection.Hours > 0) detail.Add(detection.Hours + (detection.Hours == 1 ? " hora" : " horas") + " dos últimos 7 dias");
        if (detection.Days > 0) detail.Add(detection.Days + (detection.Days == 1 ? " dia antigo" : " dias antigos") + " pelo total diário");

        MessageText = new TextBlock
        {
            Text = "Encontramos histórico de consumo na tomada \"" + plugName + "\": "
                + Fmt.F(detection.Kwh, "0.000") + " kWh" + period
                + (detail.Count == 0 ? "." : " (" + string.Join(" e ", detail) + ").")
                + "\n\nDeseja restaurar esse histórico no PowerMonitor? Os últimos 7 dias vêm hora a hora; "
                + "os dias anteriores vêm pelo total do dia, sem detalhe por hora. Nada é duplicado.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        };
        panel.Children.Add(MessageText);

        if (!string.IsNullOrWhiteSpace(detection.PartialProblem))
        {
            PartialText = new TextBlock
            {
                Text = "Aviso: " + detection.PartialProblem + ". O restante pode ser restaurado agora.",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 12)
            };
            PartialText.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
            PartialText.SetResourceReference(TextBlock.FontSizeProperty, "Fs12");
            panel.Children.Add(PartialText);
        }

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        LaterButton = new Button
        {
            Content = "Agora não",
            Style = TryFindResource("SoftButton") as Style,
            Margin = new Thickness(0, 0, 8, 0),
            IsCancel = true
        };
        LaterButton.Click += (_, _) => DialogResult = false;
        RestoreButton = new Button
        {
            Content = "Restaurar agora",
            Style = TryFindResource("AccentButton") as Style,
            IsDefault = true
        };
        RestoreButton.Click += (_, _) => DialogResult = true;
        buttons.Children.Add(LaterButton);
        buttons.Children.Add(RestoreButton);
        panel.Children.Add(buttons);

        Content = panel;
    }

    public TextBlock MessageText { get; }
    public TextBlock? PartialText { get; }
    public Button RestoreButton { get; }
    public Button LaterButton { get; }
}
