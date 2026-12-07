using System.Globalization;
using System.Windows;
using PowerMonitor.Core.Billing;
using PowerMonitor.Core.Settings;

namespace PowerMonitor.Desktop;

public partial class TaxDialog : Window
{
    private static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");
    private readonly AppSettings _current;
    private readonly bool _ready;

    // Valores vindos da importação da conta (bandeira e datas não têm campo nesta janela: vão junto no Salvar).
    private string? _importedFlag;
    private int _importedRedLevel = 1;
    private DateTime? _importedLast;
    private DateTime? _importedNext;

    public TaxDialog(AppSettings current)
    {
        InitializeComponent();
        _current = current;

        var finalMode = current.RateIncludesAll;

        TariffBox.Text = F(current.TariffRsKwh, "0.0000");
        FlagInfoText.Text = FlagLabel(current);
        IcmsBox.Text = F(current.IcmsPercent, "0.##");
        PisBox.Text = F(current.PisCofinsPercent, "0.##");
        FinalBox.Text = F(finalMode ? current.TariffRsKwh : current.EffectiveRateRsKwh, "0.0000");

        _ready = true;
        if (finalMode) FinalRadio.IsChecked = true; else ItemsRadio.IsChecked = true;
        UpdatePreview();
    }

    /// <summary>Configurações atualizadas, depois de Salvar.</summary>
    public AppSettings? Result { get; private set; }

    public string PreviewValue => PreviewValueText.Text;

    private bool FinalMode => FinalRadio.IsChecked == true;

    private static string F(double v, string format) => v.ToString(format, Pt);

    private static string FlagLabel(AppSettings s) => s.ActiveFlag switch
    {
        "green" => "Verde: sem adicional",
        "yellow" => "Amarela: R$ " + F(s.YellowFlagRsKwh, "0.00000") + "/kWh",
        "red" => s.RedFlagLevel == 2
            ? "Vermelha ²: R$ " + F(s.RedFlag2RsKwh, "0.00000") + "/kWh"
            : "Vermelha ¹: R$ " + F(s.RedFlag1RsKwh, "0.00000") + "/kWh",
        _ => "Valor manual: R$ " + F(s.FlagSurchargeRsKwh, "0.00000") + "/kWh"
    };

    private static double? Num(string? text) =>
        text is not null && double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
            ? n : null;

    public bool TryBuild(out AppSettings result, out string error)
    {
        result = _current;
        error = "";

        if (FinalMode)
        {
            if (Num(FinalBox.Text) is not { } fin || fin <= 0 || fin > 100)
            {
                error = "Informe o valor final do kWh, por exemplo 1,02.";
                return false;
            }
            result = _current with { TariffRsKwh = fin, FlagSurchargeRsKwh = 0, IcmsPercent = 0, PisCofinsPercent = 0, RateIncludesAll = true };
            return true;
        }

        if (Num(TariffBox.Text) is not { } tariff || tariff < 0 || tariff > 100)
        {
            error = "A tarifa sem tributos precisa ser um número de 0 em diante.";
            return false;
        }
        if (Num(IcmsBox.Text) is not { } icms || icms < 0 || icms > 89)
        {
            error = "O ICMS precisa estar entre 0 e 89%.";
            return false;
        }
        if (Num(PisBox.Text) is not { } pis || pis < 0 || pis > 30)
        {
            error = "PIS e COFINS somados precisam estar entre 0 e 30%.";
            return false;
        }
        result = _current with
        {
            TariffRsKwh = tariff, IcmsPercent = icms, PisCofinsPercent = pis, RateIncludesAll = false,
            ActiveFlag = _importedFlag ?? _current.ActiveFlag,
            RedFlagLevel = _importedFlag == "red" ? _importedRedLevel : _current.RedFlagLevel,
            LastReadingDate = _importedLast ?? _current.LastReadingDate,
            NextReadingDate = _importedNext ?? _current.NextReadingDate,
        };
        return true;
    }

    /// <summary>Importa a conta em PDF e preenche os campos para conferir (a bandeira e as datas vão junto no Salvar).</summary>
    private void OnImportBill(object sender, RoutedEventArgs e)
    {
        if (!BillImportFlow.TryImport(this, _current, out var imported, out var error) || imported is null)
        {
            if (error.Length > 0)
            {
                ErrorText.Text = error;
                ErrorBox.Visibility = Visibility.Visible;
            }
            return;
        }
        // Os valores importados são por itens: sai do modo "valor final", se estava nele.
        if (ItemsRadio.IsChecked != true) ItemsRadio.IsChecked = true;
        if (imported.TariffRsKwh is { } t) TariffBox.Text = F(t, "0.0000");
        if (imported.IcmsPercent is { } i) IcmsBox.Text = F(i, "0.##");
        if (imported.PisCofinsPercent is { } p) PisBox.Text = F(p, "0.##");
        _importedFlag = imported.ActiveFlag;
        _importedRedLevel = imported.RedFlagLevel;
        _importedLast = imported.LastReadingDate;
        _importedNext = imported.NextReadingDate;
        var withFlag = _current with
        {
            ActiveFlag = imported.ActiveFlag ?? _current.ActiveFlag,
            RedFlagLevel = imported.ActiveFlag == "red" ? imported.RedFlagLevel : _current.RedFlagLevel,
        };
        FlagInfoText.Text = FlagLabel(withFlag);
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        if (!_ready) return;
        ErrorBox.Visibility = Visibility.Collapsed;

        if (!TryBuild(out var r, out _))
        {
            PreviewValueText.Text = "R$ --";
            PreviewDetailText.Text = "";
            return;
        }

        PreviewValueText.Text = "R$ " + F(r.EffectiveRateRsKwh, "0.0000") + " por kWh";
        if (FinalMode)
        {
            PreviewDetailText.Text = "Os tributos já estão no valor informado.";
            return;
        }
        var kept = (1 - r.IcmsPercent / 100.0) * (1 - r.PisCofinsPercent / 100.0);
        PreviewDetailText.Text =
            $"({F(r.TariffRsKwh, "0.0000")} + {F(r.FlagInUseRsKwh, "0.0000")}) ÷ [(1 − {F(r.IcmsPercent, "0.##")}%) × (1 − {F(r.PisCofinsPercent, "0.##")}%)]. Tributos: {F((1 - kept) * 100, "0.0")}% do preço final.";
    }

    private void OnModeChanged(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        ItemsPanel.Visibility = FinalMode ? Visibility.Collapsed : Visibility.Visible;
        FinalPanel.Visibility = FinalMode ? Visibility.Visible : Visibility.Collapsed;
        UpdatePreview();
    }

    private void OnFieldChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) => UpdatePreview();

    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (!TryBuild(out var r, out var error))
        {
            ErrorText.Text = error;
            ErrorBox.Visibility = Visibility.Visible;
            return;
        }
        Result = r;
        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}
