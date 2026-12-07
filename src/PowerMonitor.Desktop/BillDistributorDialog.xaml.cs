using System.Windows;
using System.Windows.Controls;
using PowerMonitor.Core.Billing;

namespace PowerMonitor.Desktop;

/// <summary>
/// Seletor de distribuidora: aparece quando o texto do PDF não identifica a distribuidora sozinho.
/// Lista os 40 modelos suportados e "Outra distribuidora" — escolher outra não tenta interpretar
/// com o modelo errado: avisa que ainda não é suportada.
/// </summary>
public partial class BillDistributorDialog : Window
{
    public BillDistributorDialog(IReadOnlyList<DistributorModel> candidates)
    {
        InitializeComponent();
        foreach (var model in candidates)
            DistributorBox.Items.Add(new ComboBoxItem { Content = model.DisplayName, Tag = model.Id });
        DistributorBox.Items.Add(new ComboBoxItem { Content = "Outra distribuidora", Tag = "" });
        DistributorBox.SelectedIndex = 0;
    }

    /// <summary>Modelo escolhido, depois de Confirmar (null quando escolheu "Outra distribuidora").</summary>
    public DistributorModel? SelectedModel { get; private set; }

    /// <summary>True quando o usuário escolheu "Outra distribuidora".</summary>
    public bool ChoseOther { get; private set; }

    public bool TryConfirm(out string error)
    {
        error = "";
        if (DistributorBox.SelectedItem is not ComboBoxItem { Tag: string tag })
        {
            error = "Escolha uma distribuidora ou cancele.";
            return false;
        }
        if (tag.Length == 0)
        {
            ChoseOther = true;
            SelectedModel = null;
            return true;
        }
        SelectedModel = DistributorRegistry.Models.FirstOrDefault(m => m.Id == tag);
        ChoseOther = false;
        return SelectedModel is not null;
    }

    private void OnConfirm(object sender, RoutedEventArgs e)
    {
        if (!TryConfirm(out var error))
        {
            ErrorText.Text = error;
            ErrorBox.Visibility = Visibility.Visible;
            return;
        }
        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}
