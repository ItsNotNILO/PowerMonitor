using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PowerMonitor.Core.Plugs;

namespace PowerMonitor.Desktop;

/// <summary>
/// Painel enxuto da tomada: só o nome e o alfinete (no cabeçalho, ao lado do X). Não tem botão Salvar: o nome grava ao sair do campo,
/// ao apertar Enter ou ao fechar, e o alfinete vale na hora. IP, senha e função da tomada continuam no botão Tomadas da engrenagem.
/// Feito só em código; quem abre escuta Renamed e PinChanged.
/// </summary>
internal sealed class PlugSettingsWindow : Window
{
    private const int MaxNameLength = 30;

    private readonly TextBox _name;
    private readonly Border _pinButton;
    private readonly TextBlock _pinGlyph;
    private PlugConfig _plug;

    /// <summary>O id da tomada e o novo nome (já aparado e diferente do atual).</summary>
    public event Action<string, string>? Renamed;

    /// <summary>O id da tomada e se ela ficou fixada (true) ou não (false).</summary>
    public event Action<string, bool>? PinChanged;

    public PlugSettingsWindow(PlugConfig plug)
    {
        _plug = plug;
        Title = "Configurações da tomada";
        Width = 400;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStyle = WindowStyle.None;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;
        SetResourceReference(BackgroundProperty, "BgCard");
        SetResourceReference(ForegroundProperty, "TextPrimary");

        var title = new TextBlock { Text = "Configurações da tomada", FontSize = 15, FontWeight = FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center };

        _pinGlyph = new TextBlock
        {
            FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 15,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        _pinButton = new Border
        {
            Width = 32, Height = 32, CornerRadius = new CornerRadius(16), BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 8, 0), Cursor = Cursors.Hand, Background = Brushes.Transparent, Child = _pinGlyph
        };
        _pinButton.MouseLeftButtonUp += (_, _) => TogglePin();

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

        var header = new Grid { Margin = new Thickness(0, 0, 0, 14), Background = Brushes.Transparent };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(title, 0);
        Grid.SetColumn(_pinButton, 1);
        Grid.SetColumn(close, 2);
        header.Children.Add(title);
        header.Children.Add(_pinButton);
        header.Children.Add(close);
        header.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed && e.OriginalSource is not (Border or TextBlock { Parent: Border })) DragMove();
        };

        var label = new TextBlock { Text = "Nome", FontSize = 12 };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");

        _name = new TextBox { Text = plug.Name, MaxLength = MaxNameLength, Margin = new Thickness(0, 6, 0, 0) };
        if (Application.Current.TryFindResource("Field") is Style field) _name.Style = field;
        _name.LostFocus += (_, _) => CommitName();
        _name.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                CommitName();
            }
        };

        var content = new StackPanel { Margin = new Thickness(20, 14, 20, 20) };
        content.Children.Add(header);
        content.Children.Add(label);
        content.Children.Add(_name);

        var frame = new Border { BorderThickness = new Thickness(1), Child = content };
        frame.SetResourceReference(Border.BorderBrushProperty, "Line");
        Content = frame;

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
        Closing += (_, _) => CommitName();
        Loaded += (_, _) =>
        {
            _name.Focus();
            _name.SelectAll();
        };

        UpdatePin();
    }

    private void UpdatePin()
    {
        if (_plug.Pinned)
        {
            _pinGlyph.Text = "\uE840";
            _pinGlyph.SetResourceReference(TextBlock.ForegroundProperty, "OkText");
            _pinButton.SetResourceReference(Border.BackgroundProperty, "OkBg");
            _pinButton.SetResourceReference(Border.BorderBrushProperty, "BarMea");
            _pinButton.ToolTip = "Desafixar";
        }
        else
        {
            _pinGlyph.Text = "\uE718";
            _pinGlyph.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            _pinButton.Background = Brushes.Transparent;
            _pinButton.SetResourceReference(Border.BorderBrushProperty, "Line");
            _pinButton.ToolTip = "Fixar na linha de tomadas";
        }
    }

    private void TogglePin()
    {
        _plug = _plug with { Pinned = !_plug.Pinned };
        UpdatePin();
        PinChanged?.Invoke(_plug.Id, _plug.Pinned);
    }

    /// <summary>Nome vazio volta para o atual; igual ao atual não muda nada; o resto é aparado e vira um pedido de renomear.</summary>
    private void CommitName()
    {
        var name = _name.Text.Trim();
        if (name.Length == 0)
        {
            _name.Text = _plug.Name;
            return;
        }

        if (name.Length > MaxNameLength) name = name[..MaxNameLength];
        if (name == _plug.Name) return;
        _plug = _plug with { Name = name };
        _name.Text = name;
        Renamed?.Invoke(_plug.Id, name);
    }

    // ---------- atalhos para o autoteste ----------

    internal bool Pinned => _plug.Pinned;

    internal string CurrentName => _plug.Name;

    internal void SimulateRename(string text)
    {
        _name.Text = text;
        CommitName();
    }

    internal void SimulatePinClick() => TogglePin();
}
