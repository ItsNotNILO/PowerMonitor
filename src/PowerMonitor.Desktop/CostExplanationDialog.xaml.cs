using System.Globalization;
using System.Windows;
using PowerMonitor.Core.Settings;

namespace PowerMonitor.Desktop;

/// <summary>
/// Explicação do cálculo do custo (13.22): abre ao clicar no valor "Custo no ciclo" do painel e mostra
/// a conta passo a passo com os números que já estão nas configurações. Nada é inventado: sem medições
/// no ciclo, o bloco do ciclo some; no modo "valor final do kWh" não há detalhamento, só o valor.
/// </summary>
public partial class CostExplanationDialog : Window
{
    private static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");

    /// <summary>
    /// <paramref name="cycleKwh"/> e <paramref name="cycleCost"/> são o consumo e o custo do ciclo
    /// atual; <paramref name="hasCycleData"/> é false quando o ciclo ainda não tem medições.
    /// </summary>
    public CostExplanationDialog(AppSettings settings, double cycleKwh, double cycleCost, bool hasCycleData)
    {
        InitializeComponent();

        var rate = settings.EffectiveRateRsKwh;
        if (settings.RateIncludesAll)
        {
            FinalModeText.Text = "Você informou o valor final do kWh — R$ " + F(settings.TariffRsKwh, "0.0000")
                + " por kWh — e ele já inclui bandeira e tributos, por isso não há conta para detalhar.";
            FinalModeText.Visibility = Visibility.Visible;
            BreakdownPanel.Visibility = Visibility.Collapsed;
        }
        else
        {
            TariffText.Text = "R$ " + F(settings.TariffRsKwh, "0.0000") + " por kWh";
            FlagLabelText.Text = "Bandeira (" + FlagName(settings) + ")";
            FlagText.Text = "+ R$ " + F(settings.FlagInUseRsKwh, "0.0000") + " por kWh";
            IcmsText.Text = F(settings.IcmsPercent, "0.##") + "%";
            PisText.Text = F(settings.PisCofinsPercent, "0.##") + "%";
            EffectiveText.Text = "R$ " + F(rate, "0.0000") + " por kWh";
            FormulaText.Text = "(" + F(settings.TariffRsKwh, "0.0000") + " + " + F(settings.FlagInUseRsKwh, "0.0000")
                + ") ÷ [(1 − " + F(settings.IcmsPercent, "0.##") + "%) × (1 − " + F(settings.PisCofinsPercent, "0.##") + "%)]";
            var kept = (1 - settings.IcmsPercent / 100.0) * (1 - settings.PisCofinsPercent / 100.0);
            TaxesText.Text = "Os tributos já vêm embutidos no preço (\"por dentro\"): "
                + F((1 - kept) * 100, "0.0") + "% do preço final.";
        }

        if (hasCycleData && rate > 0)
        {
            CyclePanel.Visibility = Visibility.Visible;
            CycleText.Text = "Neste ciclo: " + F(cycleKwh, "0.00") + " kWh × R$ " + F(rate, "0.0000")
                + " por kWh = " + Fmt.Money(cycleCost) + ".";
        }
        else
        {
            CyclePanel.Visibility = Visibility.Collapsed;
        }
    }

    private static string FlagName(AppSettings s) => s.ActiveFlag switch
    {
        "green" => "verde",
        "yellow" => "amarela",
        "red" => s.RedFlagLevel == 2 ? "vermelha, patamar 2" : "vermelha, patamar 1",
        _ => "valor manual"
    };

    private static string F(double v, string format) => v.ToString(format, Pt);

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
