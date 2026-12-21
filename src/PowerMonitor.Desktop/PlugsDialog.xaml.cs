using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PowerMonitor.Core.Abstractions;
using PowerMonitor.Core.Plugs;

namespace PowerMonitor.Desktop;

/// <summary>Lista as tomadas cadastradas: adicionar, editar (nome, tipo, endereço) e remover.</summary>
public partial class PlugsDialog : Window
{
    /// <summary>Tomada à venda: nome e link de afiliado (13.15 Corrigido: sem preço, o preço varia).</summary>
    public sealed record BuyPlugOption(string Name, string Url);

    /// <summary>As 3 tomadas à venda no botão "Comprar tomada" (13.15 Corrigido). Os links são os do afiliado, usados como recebidos.</summary>
    public static readonly BuyPlugOption[] BuyPlugOptions =
    {
        new("TP-Link Tapo P110", "https://s.shopee.com.br/70MI0fYfuM?share_channel_code=1"),
        new("Tomada Inteligente Wi-Fi 16A Smart Life (Ekaza)", "https://s.shopee.com.br/6VQ1PjjmWk?share_channel_code=1"),
        new("Kit 3 SMART PLUG Wi-Fi Tuya 16A", "https://s.shopee.com.br/5Audpllbhg?share_channel_code=1"),
    };

    /// <summary>Abre um link no navegador padrão. Em teste pode ser trocado para capturar a URL sem abrir o navegador.</summary>
    internal static Func<string, bool> OpenUrl = url =>
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            return true;
        }
        catch { return false; }
    };

    private bool _buyButtonsBuilt;

    private readonly List<PlugConfig> _plugs;
    private readonly Func<PlugConfig, Window, Task<PlugConfig?>>? _restoreHistory;

    public PlugsDialog(IReadOnlyList<PlugConfig> current, Func<PlugConfig, Window, Task<PlugConfig?>>? restoreHistory = null)
    {
        InitializeComponent();
        _plugs = current.ToList();
        _restoreHistory = restoreHistory;
        Refresh(null);
    }

    /// <summary>A lista final, depois de Salvar.</summary>
    public IReadOnlyList<PlugConfig>? Result { get; private set; }

    private PlugConfig? Selected =>
        PlugList.SelectedItem is ListBoxItem { Tag: string id } ? _plugs.FirstOrDefault(p => p.Id == id) : null;

    private void Refresh(string? selectId)
    {
        PlugList.Items.Clear();
        foreach (var plug in _plugs)
        {
            var item = new ListBoxItem { Content = $"{plug.Name}   ·   {plug.RoleLabel}   ·   {plug.TypeLabel}   ·   {plug.Host}", Tag = plug.Id };
            PlugList.Items.Add(item);
            if (plug.Id == selectId) PlugList.SelectedItem = item;
        }
        InfoText.Text = _plugs.Count == 0
            ? "Nenhuma tomada cadastrada: o consumo é estimado só para o PC escaneado."
            : (_plugs.Any(p => p.MeasuresPc)
                ? $"{_plugs.Count} tomada(s). O histórico de uma tomada removida continua somado na aba Geral."
                : $"{_plugs.Count} tomada(s), nenhuma mede o PC: o PC continua estimado e o consumo dos outros aparelhos soma a ele.");
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        EditButton.IsEnabled = Selected is not null;
        RemoveButton.IsEnabled = Selected is not null;
        RestoreHistoryButton.IsEnabled = Selected is { Type: "tapo" };
        HistoryButton.IsEnabled = Selected is { Type: "tapo" };
    }

    private void OnSelect(object sender, SelectionChangedEventArgs e) => UpdateButtons();

    private void OnListDoubleClick(object sender, MouseButtonEventArgs e) => EditSelected();

    private void OnAdd(object sender, RoutedEventArgs e)
    {
        var dialog = new PlugDialog(null, _plugs.Select(p => p.Name).ToList(), $"Tomada {_plugs.Count + 1}") { Owner = this };
        if (dialog.ShowDialog() == true && dialog.Result is { } added)
        {
            _plugs.Add(added);
            Refresh(added.Id);
        }
    }

    private void OnEdit(object sender, RoutedEventArgs e) => EditSelected();

    private void EditSelected()
    {
        var selected = Selected;
        if (selected is null) return;
        var others = _plugs.Where(p => p.Id != selected.Id).Select(p => p.Name).ToList();
        var dialog = new PlugDialog(selected, others, selected.Name) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.Result is { } edited)
        {
            var index = _plugs.FindIndex(p => p.Id == selected.Id);
            _plugs[index] = edited;
            Refresh(edited.Id);
        }
    }

    /// <summary>
    /// Restaura manualmente o histórico da Tapo selecionada (13.25): detecta, pede confirmação e só grava
    /// depois do sim. É o caminho de quem recusou a pergunta inicial.
    /// </summary>
    private async void OnRestoreHistory(object sender, RoutedEventArgs e)
    {
        var selected = Selected;
        if (selected is null) return;
        if (_restoreHistory is null)
        {
            MessageBox.Show(this, "Salve as tomadas primeiro e depois use Restaurar histórico.",
                "Histórico da tomada", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        RestoreHistoryButton.IsEnabled = false;
        try
        {
            var updated = await _restoreHistory(selected, this);
            if (updated is not null)
            {
                var index = _plugs.FindIndex(p => p.Id == updated.Id);
                if (index >= 0) _plugs[index] = updated;
                Refresh(updated.Id);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Erro ao restaurar o histórico: " + ex.Message,
                "Histórico da tomada", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            UpdateButtons();
        }
    }

    /// <summary>Abre o diagnóstico do histórico de energia da tomada Tapo selecionada (só leitura).</summary>
    private void OnHistory(object sender, RoutedEventArgs e)
    {
        var selected = Selected;
        if (selected is null) return;
        var source = PlugFactory.Create(selected);
        if (source is not IRawQuerySource query)
        {
            MessageBox.Show(this, "Falta o e-mail ou a senha da conta TP-Link nesta tomada. Edite a tomada e tente de novo.",
                "Diagnóstico do histórico", MessageBoxButton.OK, MessageBoxImage.Information);
            (source as IDisposable)?.Dispose();
            return;
        }
        try
        {
            new HistoryDialog(query, selected.Name) { Owner = this }.ShowDialog();
        }
        finally
        {
            (source as IDisposable)?.Dispose();
        }
    }

    private void OnRemove(object sender, RoutedEventArgs e)
    {
        var selected = Selected;
        if (selected is null) return;
        _plugs.Remove(selected);
        Refresh(null);
    }

    /// <summary>Mostra/esconde as 3 tomadas à venda (13.15 Corrigido): os botões são montados uma vez a partir de BuyPlugOptions.</summary>
    private void OnBuy(object sender, RoutedEventArgs e)
    {
        if (!_buyButtonsBuilt)
        {
            foreach (var option in BuyPlugOptions)
            {
                var button = new Button
                {
                    Content = option.Name,
                    Style = TryFindResource("SoftButton") as Style,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(0, 0, 0, 6),
                    Tag = option.Url,
                };
                button.Click += OnBuyOption;
                BuyPanel.Children.Add(button);
            }
            _buyButtonsBuilt = true;
        }
        BuyPanel.Visibility = BuyPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Abre o link de afiliado da tomada no navegador padrão (13.15 Corrigido).</summary>
    private void OnBuyOption(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string url }) OpenUrl(url);
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        Result = _plugs.ToList();
        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}
