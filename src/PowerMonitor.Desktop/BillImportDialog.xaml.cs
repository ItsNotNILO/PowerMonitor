using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using PowerMonitor.Core.Billing;
using PowerMonitor.Core.Settings;

namespace PowerMonitor.Desktop;

/// <summary>
/// Tela de conferência da importação da conta em PDF: mostra os valores lidos (o que não foi achado
/// fica vazio, com dica para preencher), deixa corrigir tudo e só devolve o resultado ao confirmar.
/// Cancelar não muda nada. Mesmos intervalos da janela Tarifa e impostos.
/// </summary>
public partial class BillImportDialog : Window
{
    private static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");
    private readonly BillImportResult _parsed;
    private readonly AppSettings _current;
    private bool _ready;

    public BillImportDialog(BillImportResult parsed, AppSettings current, bool detectedAutomatically)
    {
        InitializeComponent();
        _parsed = parsed;
        _current = current;

        DistributorText.Text = (detectedAutomatically ? "Conta identificada: " : "Distribuidora escolhida: ") + parsed.DistributorName;
        if (parsed.MixedFlagNote is { } note)
        {
            MixedFlagText.Text = note;
            MixedFlagText.Visibility = Visibility.Visible;
        }
        if (parsed.ConsumptionKwh is { } kwh)
        {
            ConsumptionText.Text = $"Consumo da conta: {kwh.ToString("0.#", Pt)} kWh (fica guardado com as datas do ciclo para comparar com o que o app mediu).";
            ConsumptionText.Visibility = Visibility.Visible;
        }

        TariffBox.Text = parsed.TariffRsKwh is { } t ? F(t, "0.0000") : "";
        IcmsBox.Text = parsed.IcmsPercent is { } i ? F(i, "0.##") : "";
        PisBox.Text = parsed.PisCofinsPercent is { } p ? F(p, "0.##") : "";
        FlagBox.SelectedIndex = parsed.ActiveFlag switch
        {
            "green" => 1,
            "yellow" => 2,
            "red" => parsed.RedFlagLevel == 2 ? 4 : 3,
            _ => 0,
        };
        LastBox.Text = parsed.LastReadingDate?.ToString("dd/MM/yyyy", Pt) ?? "";
        NextBox.Text = parsed.NextReadingDate?.ToString("dd/MM/yyyy", Pt) ?? "";

        TariffHint.Visibility = parsed.TariffRsKwh is null ? Visibility.Visible : Visibility.Collapsed;
        CombinedTariffText.Visibility = parsed.IsCombinedTariff ? Visibility.Visible : Visibility.Collapsed;
        IcmsHint.Visibility = parsed.IcmsPercent is null ? Visibility.Visible : Visibility.Collapsed;
        PisHint.Visibility = parsed.PisCofinsPercent is null ? Visibility.Visible : Visibility.Collapsed;
        FlagHint.Visibility = parsed.ActiveFlag is null ? Visibility.Visible : Visibility.Collapsed;
        LastHint.Visibility = parsed.LastReadingDate is null ? Visibility.Visible : Visibility.Collapsed;
        NextHint.Visibility = parsed.NextReadingDate is null ? Visibility.Visible : Visibility.Collapsed;

        _ready = true;
        UpdatePreview();
    }

    /// <summary>Valores confirmados (com as correções do usuário), depois de Confirmar.</summary>
    public BillImportResult? Result { get; private set; }

    private static string F(double v, string format) => v.ToString(format, Pt);

    private static double? Num(string? text) =>
        text is not null && double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
            ? n : null;

    private static DateTime? ParseDate(string? text) =>
        DateTime.TryParseExact(text?.Trim(), new[] { "dd/MM/yyyy", "yyyy-MM-dd" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d.Date : null;

    private string FlagTag() =>
        FlagBox.SelectedItem is ComboBoxItem { Tag: string tag } ? tag : "";

    /// <summary>Valida os campos e monta o resultado confirmado. Campo vazio mantém o valor atual, exceto a tarifa, que é obrigatória.</summary>
    public bool TryConfirm(out BillImportResult result, out string error)
    {
        result = _parsed;
        error = "";

        if (Num(TariffBox.Text) is not { } tariff || tariff < 0 || tariff > 100)
        {
            // Sem "(TUSD + TE)": na Cemig a tarifa é uma só (não há TUSD/TE separados).
            error = "Informe a tarifa sem tributos, por exemplo 1,02.";
            return false;
        }
        double? icms = _parsed.IcmsPercent ?? _current.IcmsPercent;
        if (IcmsBox.Text.Trim().Length > 0)
        {
            if (Num(IcmsBox.Text) is not { } i || i < 0 || i > 89)
            {
                error = "O ICMS precisa estar entre 0 e 89%.";
                return false;
            }
            icms = i;
        }
        double? pis = _parsed.PisCofinsPercent ?? _current.PisCofinsPercent;
        if (PisBox.Text.Trim().Length > 0)
        {
            if (Num(PisBox.Text) is not { } p || p < 0 || p > 30)
            {
                error = "PIS e COFINS somados precisam estar entre 0 e 30%.";
                return false;
            }
            pis = p;
        }

        var activeFlag = _parsed.ActiveFlag ?? _current.ActiveFlag;
        var redLevel = _parsed.ActiveFlag == "red" ? _parsed.RedFlagLevel : _current.RedFlagLevel;
        switch (FlagTag())
        {
            case "green": activeFlag = "green"; break;
            case "yellow": activeFlag = "yellow"; break;
            case "red1": activeFlag = "red"; redLevel = 1; break;
            case "red2": activeFlag = "red"; redLevel = 2; break;
        }

        DateTime? last = _parsed.LastReadingDate ?? _current.LastReadingDate;
        DateTime? next = _parsed.NextReadingDate ?? _current.NextReadingDate;
        var lastText = LastBox.Text.Trim();
        var nextText = NextBox.Text.Trim();
        if (lastText.Length > 0 || nextText.Length > 0)
        {
            if (ParseDate(lastText) is not { } lastDate || ParseDate(nextText) is not { } nextDate || nextDate <= lastDate)
            {
                error = "Informe as duas datas no formato dd/mm/aaaa, com a próxima leitura depois da atual.";
                return false;
            }
            last = lastDate;
            next = nextDate;
        }

        result = _parsed with
        {
            TariffRsKwh = tariff,
            IcmsPercent = icms,
            PisCofinsPercent = pis,
            ActiveFlag = activeFlag,
            RedFlagLevel = redLevel,
            LastReadingDate = last,
            NextReadingDate = next,
        };
        return true;
    }

    private void UpdatePreview()
    {
        if (!_ready) return;
        ErrorBox.Visibility = Visibility.Collapsed;

        if (!TryConfirm(out var r, out _))
        {
            PreviewValueText.Text = "R$ --";
            PreviewDetailText.Text = "";
            return;
        }
        var settings = r.ApplyTo(_current);
        PreviewValueText.Text = "R$ " + F(settings.EffectiveRateRsKwh, "0.0000") + " por kWh";
        var kept = (1 - settings.IcmsPercent / 100.0) * (1 - settings.PisCofinsPercent / 100.0);
        PreviewDetailText.Text =
            $"({F(settings.TariffRsKwh, "0.0000")} + {F(settings.FlagInUseRsKwh, "0.0000")}) ÷ [(1 − {F(settings.IcmsPercent, "0.##")}%) × (1 − {F(settings.PisCofinsPercent, "0.##")}%)]. Tributos: {F((1 - kept) * 100, "0.0")}% do preço final.";
    }

    private void OnFieldChanged(object sender, RoutedEventArgs e) => UpdatePreview();

    private void OnConfirm(object sender, RoutedEventArgs e)
    {
        if (!TryConfirm(out var r, out var error))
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
