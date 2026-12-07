using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PowerMonitor.Core.Diagnostics;

namespace PowerMonitor.Desktop;

/// <summary>
/// Janela "Diagnóstico do computador" (Etapa A do modo notebook): lista o que este computador informa ao programa, com o estado de
/// cada leitura (disponível, parcial, indisponível) e o valor de agora. Só lê; atualiza sozinha a cada 3 s; o botão "Copiar relatório"
/// põe o texto na área de transferência. Feita só em código; quem abre passa a função que monta as linhas.
/// </summary>
internal sealed class DiagnosticWindow : Window
{
    private readonly Func<Task<IReadOnlyList<DiagItem>>> _provider;
    private readonly StackPanel _rows = new();
    private readonly TextBlock _copyText;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    private IReadOnlyList<DiagItem> _items = Array.Empty<DiagItem>();
    private bool _busy;

    public DiagnosticWindow(Func<Task<IReadOnlyList<DiagItem>>> provider)
    {
        _provider = provider;
        Title = "Diagnóstico do computador";
        Width = 660;
        MaxHeight = 700;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStyle = WindowStyle.None;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;
        SetResourceReference(BackgroundProperty, "BgCard");
        SetResourceReference(ForegroundProperty, "TextPrimary");

        var title = new TextBlock { Text = "Diagnóstico do computador", FontSize = 15, FontWeight = FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center };

        _copyText = new TextBlock { Text = "Copiar relatório", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        var copy = new Border
        {
            CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = new Thickness(12, 5, 12, 5),
            Margin = new Thickness(0, 0, 8, 0), Cursor = Cursors.Hand, Background = Brushes.Transparent, Child = _copyText,
            ToolTip = "Copia o resultado para você colar e enviar"
        };
        copy.SetResourceReference(Border.BorderBrushProperty, "Line");
        copy.MouseLeftButtonUp += (_, _) => CopyReport();

        var closeGlyph = new TextBlock
        {
            Text = "\uE711", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 14,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        closeGlyph.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        var close = new Border
        {
            Width = 32, Height = 32, CornerRadius = new CornerRadius(16), Cursor = Cursors.Hand,
            Background = Brushes.Transparent, ToolTip = "Fechar", Child = closeGlyph
        };
        close.MouseLeftButtonUp += (_, _) => Close();

        var header = new Grid { Background = Brushes.Transparent };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(title, 0);
        Grid.SetColumn(copy, 1);
        Grid.SetColumn(close, 2);
        header.Children.Add(title);
        header.Children.Add(copy);
        header.Children.Add(close);
        header.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed && e.OriginalSource is not (Border or TextBlock { Parent: Border })) DragMove();
        };

        var subtitle = new TextBlock
        {
            Text = "Só lê: não muda nenhuma configuração. Mostra o que este computador informa ao programa e atualiza sozinho.",
            FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 12)
        };
        subtitle.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");

        var scroll = new ScrollViewer { MaxHeight = 470, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _rows };
        var content = new StackPanel { Margin = new Thickness(20, 14, 20, 18) };
        content.Children.Add(header);
        content.Children.Add(subtitle);
        content.Children.Add(scroll);

        var frame = new Border { BorderThickness = new Thickness(1), Child = content };
        frame.SetResourceReference(Border.BorderBrushProperty, "Line");
        Content = frame;

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
        _timer.Tick += async (_, _) => await LoadAsync();
        Loaded += async (_, _) =>
        {
            await LoadAsync();
            _timer.Start();
        };
        Closed += (_, _) => _timer.Stop();
    }

    /// <summary>Lê o computador e refaz as linhas. Se uma leitura ainda está em andamento, ignora o pedido.</summary>
    public async Task LoadAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            _items = await _provider();
            Render(_items);
        }
        catch
        {
            // uma falha de leitura não derruba a janela: mantém o que já estava na tela
        }
        finally
        {
            _busy = false;
        }
    }

    private void Render(IReadOnlyList<DiagItem> items)
    {
        _rows.Children.Clear();
        foreach (var item in items) _rows.Children.Add(MakeRow(item));
    }

    private static UIElement MakeRow(DiagItem item)
    {
        var name = new TextBlock { Text = item.Name, TextWrapping = TextWrapping.Wrap };
        var left = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
        left.Children.Add(name);
        if (!string.IsNullOrEmpty(item.Note))
        {
            var note = new TextBlock { Text = item.Note, FontSize = 11, TextWrapping = TextWrapping.Wrap };
            note.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
            left.Children.Add(note);
        }

        var (label, background, foreground) = item.Status switch
        {
            DiagStatus.Available => ("Disponível", "OkBg", "OkText"),
            DiagStatus.Partial => ("Parcial", "WarnBg", "WarnText"),
            _ => ("Indisponível", "BgSub", "TextSecondary")
        };
        var pillText = new TextBlock { Text = label, FontSize = 12 };
        pillText.SetResourceReference(TextBlock.ForegroundProperty, foreground);
        var pill = new Border
        {
            CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 3, 10, 3), HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center, Child = pillText
        };
        pill.SetResourceReference(Border.BackgroundProperty, background);

        var value = new TextBlock { Text = item.Value, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };

        var grid = new Grid { Margin = new Thickness(0, 0, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.6, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
        Grid.SetColumn(left, 0);
        Grid.SetColumn(pill, 1);
        Grid.SetColumn(value, 2);
        grid.Children.Add(left);
        grid.Children.Add(pill);
        grid.Children.Add(value);

        var row = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 9, 0, 9), Child = grid };
        row.SetResourceReference(Border.BorderBrushProperty, "Line");
        return row;
    }

    private void CopyReport()
    {
        try
        {
            Clipboard.SetText(ReportText());
            _copyText.Text = "Copiado";
            var back = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            back.Tick += (_, _) =>
            {
                back.Stop();
                _copyText.Text = "Copiar relatório";
            };
            back.Start();
        }
        catch
        {
            // a área de transferência estava em uso por outro programa: tenta de novo no próximo clique
        }
    }

    // ---------- atalhos para o autoteste ----------

    internal int RowCount => _rows.Children.Count;

    internal string ReportText() => ComputerDiagnostics.ToText(Environment.MachineName, DateTime.Now, _items);
}
