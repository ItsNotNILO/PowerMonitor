using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using PowerMonitor.Core.Estimation;
using PowerMonitor.Core.Settings;

namespace PowerMonitor.Desktop;

/// <summary>
/// Monitor estimado (13.8): com uma só tomada medindo o PC, pergunta se o monitor está nessa tomada.
/// "Está na tomada" não muda nada (já medido junto com o PC); "informar o consumo" cadastra watts fixos
/// (estimado, pinado até o usuário editar); "não medir" deixa o monitor fora da conta. A escolha fica
/// guardada para o programa não perguntar de novo. O aviso diz onde ver o consumo: a etiqueta costuma
/// trazer só o máximo, e o valor a cadastrar é sempre o típico.
/// </summary>
public partial class MonitorDialog : Window
{
    public MonitorDialog(AppSettings settings)
    {
        InitializeComponent();

        // A escolha atual já vem marcada (para editar depois em Configurações); sem escolha, nenhuma marcada.
        // O campo de watts já vem com o valor guardado, ou com a sugestão (~20 W, típico de um monitor de 27").
        switch (EstimatedMonitor.NormalizeChoice(settings.MonitorChoice))
        {
            case EstimatedMonitor.ChoicePlug: PlugRadio.IsChecked = true; break;
            case EstimatedMonitor.ChoiceEstimated: EstimatedRadio.IsChecked = true; break;
            case EstimatedMonitor.ChoiceNone: NoneRadio.IsChecked = true; break;
        }
        WattsBox.Text = settings.EstimatedMonitorWatts is { } w
            ? Fmt.F(w, "0.#")
            : Fmt.F(EstimatedMonitor.SuggestWatts(null), "0");
        UpdateChoice();
    }

    /// <summary>A escolha pronta, depois de Salvar: ("plug"|"estimated"|"none", watts quando estimado).</summary>
    public (string Choice, double? Watts)? Result { get; private set; }

    /// <summary>A opção marcada agora ("plug", "estimated", "none" ou null, quando nenhuma).</summary>
    internal string? SelectedChoice =>
        PlugRadio.IsChecked == true ? EstimatedMonitor.ChoicePlug
        : EstimatedRadio.IsChecked == true ? EstimatedMonitor.ChoiceEstimated
        : NoneRadio.IsChecked == true ? EstimatedMonitor.ChoiceNone
        : null;

    /// <summary>O texto do aviso sobre onde ver o consumo (para o autoteste).</summary>
    internal string NoticeTextValue => NoticeText.Text;

    /// <summary>O texto do campo de watts (para o autoteste).</summary>
    internal string WattsTextValue => WattsBox.Text;

    private void OnChoiceChanged(object sender, RoutedEventArgs e) => UpdateChoice();

    private void UpdateChoice() =>
        EstimatedPanel.Visibility = EstimatedRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

    public bool TryBuild(out string choice, out double? watts, out string error)
    {
        choice = "";
        watts = null;
        error = "";

        var selected = SelectedChoice;
        if (selected is null) { error = "Escolha uma das três opções."; return false; }
        if (selected != EstimatedMonitor.ChoiceEstimated) { choice = selected; return true; }

        var parsed = WattsBox.Text is not null
            && double.TryParse(WattsBox.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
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

    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (!TryBuild(out var choice, out var watts, out var error))
        {
            ErrorText.Text = error;
            ErrorBox.Visibility = Visibility.Visible;
            return;
        }
        Result = (choice, watts);
        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}
