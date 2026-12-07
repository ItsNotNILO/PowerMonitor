using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using PowerMonitor.Core.Collection;
using PowerMonitor.Core.Models;
using PowerMonitor.Core.Plugs;

namespace PowerMonitor.Desktop;

/// <summary>
/// Barra do topo com as fontes de consumo (Geral | Estimado | Medido, centralizada no cabeçalho) e a escolha da visão (Etapa 2).
/// Quem decide quais abas existem é o SourceViews (Core); aqui só se monta a barra e se liga ela ao TabControl, que continua
/// guardando o conteúdo de cada visão.
/// </summary>
public partial class MainWindow
{
    private bool _rebuildingTabs;
    private string _layoutKey = "";
    private SourceMode _dayMode = SourceMode.Estimated;
    private bool _barInline = true;
    private string? _barSelectedId;
    private readonly List<(string Id, Border Item, TextBlock Label)> _barItems = new();
    private PlugChipBar? _chipBar;
    private Border? _chipHost;

    /// <summary>A visão escolhida agora: "general", "estimated", "measured" ou o id de uma tomada.</summary>
    private string SelectedViewId => (ViewTabs.SelectedItem as TabItem)?.Tag as string ?? GeneralId;

    /// <summary>
    /// As abas que existem agora. Sem leitura ainda (logo ao abrir), supõe a origem pela configuração: com uma tomada medindo o PC,
    /// medido; senão, estimado. Assim o Estimado não pisca na abertura de quem já tem tomada.
    /// </summary>
    private SourceLayout CurrentLayout()
    {
        var plugs = _settings.Plugs;
        if (_snapshot is { } s) return SourceViews.LayoutOf(s.Origin, s.Plugs, plugs, _settings.HasEstimatedMonitor);
        var origin = plugs.Any(p => p.MeasuresPc) ? PowerOrigin.Measured : PowerOrigin.Estimated;
        return SourceViews.LayoutOf(origin, Array.Empty<PlugStatus>(), plugs, _settings.HasEstimatedMonitor);
    }

    /// <summary>Identifica o conjunto de abas: só quando ele muda é que as abas são refeitas (nome e lista de tomadas entram na conta).</summary>
    private string LayoutKey(SourceLayout layout) =>
        $"{layout.ShowEstimatedTab}|{layout.ShowMeasuredTab}|" +
        string.Join(",", _settings.Plugs.Where(p => !p.Hidden).Select(p => p.Id + ":" + p.Name + ":" + p.Pinned));

    private void OnViewTabChanged(object sender, SelectionChangedEventArgs e)
    {
        // o evento também sobe dos controles de dentro das abas; só interessa a troca de aba em si
        if (_rebuildingTabs || !ReferenceEquals(e.OriginalSource, ViewTabs)) return;
        UpdateOriginUi();
    }

    /// <summary>Escolhe uma visão pelo id (usado pela barra, e pelos testes). Id que não existe agora é ignorado.</summary>
    public void SelectSourceView(string id)
    {
        foreach (var item in ViewTabs.Items)
        {
            if (item is TabItem { Tag: string tag } tab && tag == id)
            {
                ViewTabs.SelectedItem = tab;
                return;
            }
        }
    }

    /// <summary>Cria a linha de tomadas dentro do modelo do TabControl (uma vez) e a refaz com as tomadas de agora.</summary>
    private void RebuildChipBar()
    {
        ViewTabs.ApplyTemplate();
        _chipHost ??= ViewTabs.Template.FindName("ChipHost", ViewTabs) as Border;
        if (_chipHost is null) return;
        if (_chipBar is null)
        {
            _chipBar = new PlugChipBar();
            _chipBar.ViewRequested += SelectSourceView;
            _chipBar.SettingsRequested += OpenPlugSettings;
            _chipBar.PinRequested += async (id, pinned) => await SetPlugPinnedAsync(id, pinned);
            _chipBar.HideRequested += async id => await SetPlugHiddenAsync(id, true);
            _chipBar.ShowRequested += async id => await SetPlugHiddenAsync(id, false);
            _chipBar.RenameRequested += async (id, name) => await RenamePlugAsync(id, name);
            _chipHost.Child = _chipBar;
        }

        _chipBar.Rebuild(_settings.Plugs, _snapshot?.Plugs);
    }

    /// <summary>
    /// A linha de tomadas aparece quando há tomada visível, no Geral e no Medido (no Geral serve de atalho para a tomada). Na visão
    /// Estimado ela some, porque ali só existe o que é estimado (o PC e, na 13.8, o monitor). Marca o botão da visão escolhida.
    /// </summary>
    private void UpdateChipBar()
    {
        if (_chipBar is null || _chipHost is null) return;
        var current = SelectedViewId;
        _chipBar.UpdateSelection(current);
        // com todas as tomadas ocultas a linha continua (só com o botão "Ocultas"), senão não haveria como mostrá-las de novo
        var show = _settings.Plugs.Count > 0 && current != SourceViews.Estimated;
        _chipHost.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------- ações sobre as tomadas (menu, duplo clique, alfinete, painel) ----------

    /// <summary>Abre o painel enxuto da tomada (nome e alfinete). Tomada que não existe mais é ignorada.</summary>
    private void OpenPlugSettings(string id)
    {
        var plug = _settings.Plugs.FirstOrDefault(p => p.Id == id);
        if (plug is null) return;
        var window = new PlugSettingsWindow(plug) { Owner = this };
        window.Renamed += async (plugId, name) => await RenamePlugAsync(plugId, name);
        window.PinChanged += async (plugId, pinned) => await SetPlugPinnedAsync(plugId, pinned);
        window.ShowDialog();
    }

    /// <summary>
    /// Muda só a exibição de uma tomada (nome, fixada, oculta): grava e refaz as abas e a linha. Esses campos não entram na assinatura
    /// de conexão do motor, então a leitura da tomada não reinicia e nada do histórico se perde.
    /// </summary>
    private async Task UpdatePlugAsync(string id, Func<PlugConfig, PlugConfig> change)
    {
        if (!_settings.Plugs.Any(p => p.Id == id)) return;
        _settings = _settings with { Plugs = _settings.Plugs.Select(p => p.Id == id ? change(p) : p).ToList() };
        await SaveSettingsAsync();
        RebuildTabs();
    }

    internal Task RenamePlugAsync(string id, string name)
    {
        var clean = (name ?? "").Trim();
        if (clean.Length == 0) return Task.CompletedTask;
        if (clean.Length > 30) clean = clean[..30];
        return UpdatePlugAsync(id, p => p with { Name = clean });
    }

    internal Task SetPlugPinnedAsync(string id, bool pinned) => UpdatePlugAsync(id, p => p with { Pinned = pinned });

    internal Task SetPlugHiddenAsync(string id, bool hidden) => UpdatePlugAsync(id, p => p with { Hidden = hidden });

    internal IReadOnlyList<string> SourceBarTitles() => _barItems.Select(b => b.Label.Text).ToList();

    /// <summary>A visão marcada na barra. Com uma tomada aberta, quem fica marcada é a aba Medido.</summary>
    internal string? SourceBarSelectedId() => _barSelectedId;

    private void RebuildSourceBar()
    {
        SourceBarPanel.Children.Clear();
        _barItems.Clear();

        foreach (var tab in ViewTabs.Items.OfType<TabItem>())
        {
            if (tab.Tag is not string id || (id != GeneralId && id != SourceViews.Estimated && id != SourceViews.Measured)) continue;

            var label = new TextBlock { Text = tab.Header?.ToString() ?? "", FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            if (id != GeneralId)
            {
                // a bolinha repete a cor do calendário e do gráfico: laranja é estimado, verde é medido
                var dot = new Ellipse { Width = 7, Height = 7, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
                dot.SetResourceReference(Shape.FillProperty, id == SourceViews.Estimated ? "BarEst" : "BarMea");
                content.Children.Add(dot);
            }
            content.Children.Add(label);

            var item = new Border
            {
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(14, 4, 14, 4),
                Margin = new Thickness(2, 0, 2, 0),
                Cursor = Cursors.Hand,
                Background = Brushes.Transparent,
                Child = content,
                Tag = id
            };
            var viewId = id;
            item.MouseLeftButtonUp += (_, _) => SelectSourceView(viewId);
            SourceBarPanel.Children.Add(item);
            _barItems.Add((id, item, label));
        }

        // com uma visão só (por exemplo, tudo medido e todas as tomadas ocultas) a barra não tem o que escolher
        SourceBar.Visibility = _barItems.Count >= 2 ? Visibility.Visible : Visibility.Collapsed;
        UpdateSourceBar();
        UpdateHeaderLayout();
    }

    /// <summary>Marca a visão escolhida: Geral em azul (roxo no dia híbrido), Estimado em laranja, Medido em verde.</summary>
    private void UpdateSourceBar()
    {
        var current = SelectedViewId;
        var onPlug = current != GeneralId && current != SourceViews.Estimated && current != SourceViews.Measured;
        _barSelectedId = null;

        foreach (var (id, item, label) in _barItems)
        {
            var selected = id == current || (id == SourceViews.Measured && onPlug);
            if (!selected)
            {
                item.Background = Brushes.Transparent;
                label.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
                label.FontWeight = FontWeights.Normal;
                continue;
            }

            _barSelectedId = id;
            var (background, foreground) =
                id == SourceViews.Estimated ? ("WarnBg", "WarnText")
                : id == SourceViews.Measured ? ("OkBg", "OkText")
                : _dayMode == SourceMode.Hybrid ? ("HybridBg", "HybridText")
                : ("AccentBg", "AccentText");
            item.SetResourceReference(Border.BackgroundProperty, background);
            label.SetResourceReference(TextBlock.ForegroundProperty, foreground);
            label.FontWeight = FontWeights.Medium;
        }
    }

    private void OnHeaderSizeChanged(object sender, SizeChangedEventArgs e) => UpdateHeaderLayout();

    /// <summary>
    /// A barra fica no meio do cabeçalho, entre o logo e os controles. Se não couber sem encostar neles (janela estreita), desce
    /// para uma segunda linha, centralizada. A conta não depende de onde a barra está, então não fica trocando de lugar.
    /// </summary>
    private void UpdateHeaderLayout()
    {
        if (SourceBar.Visibility != Visibility.Visible) return;

        var infinite = new Size(double.PositiveInfinity, double.PositiveInfinity);
        HeaderLeft.Measure(infinite);
        SourceBar.Measure(infinite);
        HeaderRight.Measure(infinite);
        var needed = HeaderLeft.DesiredSize.Width + SourceBar.DesiredSize.Width + HeaderRight.DesiredSize.Width + 24;
        var inline = HeaderGrid.ActualWidth <= 0 || HeaderGrid.ActualWidth >= needed;
        if (inline == _barInline) return;

        _barInline = inline;
        Grid.SetRow(SourceBar, inline ? 0 : 1);
        Grid.SetColumn(SourceBar, inline ? 1 : 0);
        Grid.SetColumnSpan(SourceBar, inline ? 1 : 3);
        SourceBar.Margin = inline ? new Thickness(0) : new Thickness(0, 8, 0, 0);
    }
}
