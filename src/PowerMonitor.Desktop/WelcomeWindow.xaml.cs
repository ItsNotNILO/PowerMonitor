using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using PowerMonitor.Core.Billing;
using PowerMonitor.Core.Settings;

namespace PowerMonitor.Desktop;

/// <summary>
/// Janela de boas-vindas (primeira instalação): os passos 2 a 5 do guia de primeiro uso, um por tela.
/// Cada passo pede uma só decisão; dá para pular qualquer um e concluir no último. Ao concluir, pular ou
/// fechar no X, salva as escolhas feitas (mesmo parciais) e marca o tutorial como visto (WelcomeSeen).
/// Reabrir pela engrenagem ("Primeiros passos") não reseta nada: os campos já vêm preenchidos.
/// </summary>
public partial class WelcomeWindow : Window
{
    private static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");
    private AppSettings _result;
    private int _step = 1;
    private string _outcome = "open"; // "open", "finished" ou "skipped"
    private bool _ready;
    // Modo Notebook resolvido pelo painel (auto + chassi/bateria): o passo 1 não promete a pergunta
    // sobre o monitor, que não existe no notebook (13.14 Corrigido). Sem ele, vale a escolha do passo 2.
    private readonly bool _notebookMode;

    public WelcomeWindow(AppSettings current, bool notebookMode = false)
    {
        InitializeComponent();
        _result = current;
        _notebookMode = notebookMode;
        Closing += OnClosing;

        // 13.23: sugere o Alto Contraste só quando o Windows já está em alto contraste e o tema
        // ainda não foi escolhido. Nunca liga sozinho.
        if (ContrastSuggestion.ShouldSuggestContrast(SystemParameters.HighContrast, current.Theme))
            ContrastSuggestionPanel.Visibility = Visibility.Visible;

        // Passo 1: estimado é o comportamento atual (sem tomada, o programa já estima sozinho).
        // Se já houver tomada medindo o PC, a opção da tomada já vem marcada.
        if (current.Plugs.Any(p => p.MeasuresPc)) PlugRadio.IsChecked = true;
        else EstimatedRadio.IsChecked = true;

        // Passo 2: o modo atual já vem marcado.
        switch (current.NormalizedDeviceMode)
        {
            case "desktop": DesktopRadio.IsChecked = true; break;
            case "notebook": NotebookRadio.IsChecked = true; break;
            default: AutoRadio.IsChecked = true; break;
        }

        // Passo 3: campo vazio = manter o valor atual (o passo pode ser pulado em parte).
        TariffBox.Text = current.TariffRsKwh > 0 ? F(current.TariffRsKwh, "0.0000") : "";
        IcmsBox.Text = current.IcmsPercent > 0 ? F(current.IcmsPercent, "0.##") : "";
        PisBox.Text = current.PisCofinsPercent > 0 ? F(current.PisCofinsPercent, "0.##") : "";
        FlagBox.SelectedIndex = current.ActiveFlag switch
        {
            "green" => 1,
            "yellow" => 2,
            "red" => current.RedFlagLevel == 2 ? 4 : 3,
            _ => 0
        };

        // Passo 4: as datas atuais já vêm preenchidas — avançadas quando a próxima leitura já passou
        // (ex.: conta de outubro importada em dezembro mostra 17/11 como atual e 17/12 estimada).
        FillStep4Dates(current.LastReadingDate, current.NextReadingDate);

        _ready = true;
        UpdateStepUi();
        UpdatePreview();
    }

    /// <summary>As configurações com as escolhas feitas (com WelcomeSeen depois de concluir, pular ou fechar).</summary>
    public AppSettings Result => _result;

    /// <summary>"open" (ainda aberta), "finished" (concluída) ou "skipped" (pulada ou fechada no X).</summary>
    public string Outcome => _outcome;

    /// <summary>Passo atual (1 a 4).</summary>
    public int Step => _step;

    /// <summary>True só quando o usuário escolheu tomada inteligente e concluiu: o painel abre a janela Tomadas.</summary>
    public bool OpenPlugDialog { get; private set; }

    /// <summary>
    /// Mostra a janela? Só na primeira abertura de verdade: banco novo, sem a chave welcome_seen e sem
    /// nenhuma configuração de tarifa ou ciclo salva. Banco antigo sem a chave mas com tarifa ou ciclo
    /// (HasSavedBillingConfig) conta como já visto e não mostra — é o caso de quem já usa o programa.
    /// </summary>
    public static bool ShouldShowWelcome(AppSettings settings) =>
        !settings.WelcomeSeen && !settings.HasSavedBillingConfig;

    private bool PlugChosen => PlugRadio.IsChecked == true;

    private string DeviceChoice => NotebookRadio.IsChecked == true ? "notebook"
        : DesktopRadio.IsChecked == true ? "desktop" : "auto";

    private static string F(double v, string format) => v.ToString(format, Pt);

    private static double? Num(string? text) =>
        text is not null && double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
            ? n : null;

    private static DateTime? ParseDate(string? text) =>
        DateTime.TryParseExact(text?.Trim(), new[] { "dd/MM/yyyy", "yyyy-MM-dd" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d.Date : null;

    private string FlagTag() =>
        FlagBox.SelectedItem is ComboBoxItem { Tag: string tag } ? tag : "";

    /// <summary>Passo 3 (tarifa): mesmos intervalos da janela Tarifa e impostos. Campo vazio mantém o valor atual.</summary>
    public bool TryBuildStep3(AppSettings current, out AppSettings built, out string error)
    {
        built = current;
        error = "";

        var tariff = current.TariffRsKwh;
        var icms = current.IcmsPercent;
        var pis = current.PisCofinsPercent;
        if (TariffBox.Text.Trim().Length > 0)
        {
            if (Num(TariffBox.Text) is not { } t || t < 0 || t > 100)
            {
                error = "A tarifa sem tributos precisa ser um número de 0 em diante.";
                return false;
            }
            tariff = t;
        }
        if (IcmsBox.Text.Trim().Length > 0)
        {
            if (Num(IcmsBox.Text) is not { } i || i < 0 || i > 89)
            {
                error = "O ICMS precisa estar entre 0 e 89%.";
                return false;
            }
            icms = i;
        }
        if (PisBox.Text.Trim().Length > 0)
        {
            if (Num(PisBox.Text) is not { } p || p < 0 || p > 30)
            {
                error = "PIS e COFINS somados precisam estar entre 0 e 30%.";
                return false;
            }
            pis = p;
        }

        // A bandeira escolhida vale; "Não sei ainda" mantém a atual. O modo "valor final" também é mantido:
        // quem informou o kWh como valor final continua com ele (a bandeira segue ignorada nos cálculos).
        var activeFlag = current.ActiveFlag;
        var redLevel = current.RedFlagLevel;
        switch (FlagTag())
        {
            case "green": activeFlag = "green"; break;
            case "yellow": activeFlag = "yellow"; break;
            case "red1": activeFlag = "red"; redLevel = 1; break;
            case "red2": activeFlag = "red"; redLevel = 2; break;
        }
        built = current with
        {
            TariffRsKwh = tariff, IcmsPercent = icms, PisCofinsPercent = pis,
            ActiveFlag = activeFlag, RedFlagLevel = redLevel
        };
        return true;
    }

    /// <summary>Passo 4 (ciclo): mesma validação das configurações. Os dois campos vazios mantêm as datas atuais.</summary>
    public bool TryBuildStep4(AppSettings current, out AppSettings built, out string error)
    {
        built = current;
        error = "";
        var lastText = LastBox.Text.Trim();
        var nextText = NextBox.Text.Trim();
        if (lastText.Length == 0 && nextText.Length == 0) return true;
        if (ParseDate(lastText) is { } lastDate && ParseDate(nextText) is { } nextDate && nextDate > lastDate)
        {
            built = current with { LastReadingDate = lastDate, NextReadingDate = nextDate };
            return true;
        }
        error = "Informe as duas datas no formato dd/mm/aaaa, com a próxima leitura depois da atual.";
        return false;
    }

    /// <summary>Aplica o passo sem travar em campo inválido: o inválido fica como está (vale para Voltar, Pular e fechar).</summary>
    private void ApplyStepLenient(int step)
    {
        if (step == 2) _result = _result with { DeviceMode = DeviceChoice };
        if (step == 3 && TryBuildStep3(_result, out var b3, out _)) _result = b3;
        if (step == 4 && TryBuildStep4(_result, out var b4, out _)) _result = b4;
    }

    /// <summary>Avança um passo (valida o passo atual). Usado pelo botão Avançar e pelo autoteste.</summary>
    public bool TryNext(out string error)
    {
        error = "";
        if (_step == 3)
        {
            if (!TryBuildStep3(_result, out var b3, out error))
            {
                ShowError(error);
                return false;
            }
            _result = b3;
        }
        ApplyStepLenient(_step);
        if (_step < 4) _step++;
        UpdateStepUi();
        return true;
    }

    /// <summary>Volta um passo, guardando o que foi preenchido no passo atual. Usado pelo botão Voltar e pelo autoteste.</summary>
    public bool TryBack()
    {
        if (_step <= 1) return false;
        ApplyStepLenient(_step);
        _step--;
        UpdateStepUi();
        return true;
    }

    /// <summary>Conclui: valida os passos 3 e 4, salva todas as escolhas e marca visto. Usado pelo botão Concluir e pelo autoteste.</summary>
    public bool TryFinish(out string error)
    {
        error = "";
        if (!TryBuildStep3(_result, out var b3, out error) || !TryBuildStep4(b3, out var b4, out error))
        {
            ShowError(error);
            return false;
        }
        _result = b4 with { DeviceMode = DeviceChoice, WelcomeSeen = true };
        _outcome = "finished";
        OpenPlugDialog = PlugChosen;
        return true;
    }

    /// <summary>Pula: salva as escolhas feitas até aqui (mesmo parciais) e marca visto. Vale para o botão Pular e para o fechar no X.</summary>
    public void Skip()
    {
        for (var s = 1; s <= 4; s++) ApplyStepLenient(s);
        _result = _result with { WelcomeSeen = true };
        _outcome = "skipped";
    }

    /// <summary>Fechar no X sem concluir é pular: marca visto, não mostra de novo e não trava o programa.</summary>
    public void TreatCloseAsSkip()
    {
        if (_outcome == "open") Skip();
    }

    private void OnClosing(object? sender, CancelEventArgs e) => TreatCloseAsSkip();

    private void UpdateStepUi()
    {
        Step1Panel.Visibility = _step == 1 ? Visibility.Visible : Visibility.Collapsed;
        Step2Panel.Visibility = _step == 2 ? Visibility.Visible : Visibility.Collapsed;
        Step3Panel.Visibility = _step == 3 ? Visibility.Visible : Visibility.Collapsed;
        Step4Panel.Visibility = _step == 4 ? Visibility.Visible : Visibility.Collapsed;
        // 13.14 Corrigido: no Notebook a tela já entra na estimativa — o passo 1 não promete a pergunta
        // sobre o monitor. Vale o modo escolhido no passo 2, ou o detectado enquanto está em Automático.
        var isNotebook = DeviceChoice == "notebook" || (_notebookMode && DeviceChoice == "auto");
        MonitorNoteText.Text = isNotebook
            ? "No notebook, a tela já entra na estimativa do PC — o programa não pergunta sobre o monitor."
            : "Se só uma tomada medir o PC, o programa pergunta sobre o monitor: medido numa tomada, estimado em watts ou sem medir.";
        StepCounterText.Text = $"Passo {_step} de 4";
        StepTitleText.Text = _step switch
        {
            1 => "Como medir o consumo",
            2 => "Desktop ou Notebook",
            3 => "Tarifa: quanto custa o seu kWh",
            _ => "Ciclo de leitura: as datas da sua conta"
        };
        BackButton.Visibility = _step > 1 ? Visibility.Visible : Visibility.Collapsed;
        NextButton.Visibility = _step < 4 ? Visibility.Visible : Visibility.Collapsed;
        FinishButton.Visibility = _step == 4 ? Visibility.Visible : Visibility.Collapsed;
        NextButton.IsDefault = _step < 4;
        FinishButton.IsDefault = _step == 4;
        ErrorBox.Visibility = Visibility.Collapsed;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorBox.Visibility = Visibility.Visible;
    }

    private void UpdatePreview()
    {
        if (!_ready) return;
        ErrorBox.Visibility = Visibility.Collapsed;

        if (!TryBuildStep3(_result, out var r, out _) || r.EffectiveRateRsKwh <= 0)
        {
            PreviewValueText.Text = "R$ --";
            PreviewDetailText.Text = "Informe a tarifa com a conta em mãos — ou pule este passo e preencha depois.";
            return;
        }

        PreviewValueText.Text = "R$ " + F(r.EffectiveRateRsKwh, "0.0000") + " por kWh";
        if (r.RateIncludesAll)
        {
            PreviewDetailText.Text = "Os tributos já estão no valor informado.";
            return;
        }
        var kept = (1 - r.IcmsPercent / 100.0) * (1 - r.PisCofinsPercent / 100.0);
        PreviewDetailText.Text =
            $"({F(r.TariffRsKwh, "0.0000")} + {F(r.FlagInUseRsKwh, "0.0000")}) ÷ [(1 − {F(r.IcmsPercent, "0.##")}%) × (1 − {F(r.PisCofinsPercent, "0.##")}%)]. Tributos: {F((1 - kept) * 100, "0.0")}% do preço final.";
    }

    private void OnTariffFieldChanged(object sender, RoutedEventArgs e) => UpdatePreview();

    /// <summary>
    /// Preenche as datas do passo 4, avançando o ciclo quando a próxima leitura já passou. A próxima
    /// data mostrada é então uma estimativa (30 dias depois da atual) e o texto abaixo avisa isso.
    /// </summary>
    private void FillStep4Dates(DateTime? last, DateTime? next)
    {
        var (rolledLast, rolledNext) = BillingCycle.RollForward(last, next, DateTime.Today);
        LastBox.Text = rolledLast?.ToString("dd/MM/yyyy", Pt) ?? "";
        NextBox.Text = rolledNext?.ToString("dd/MM/yyyy", Pt) ?? "";
        NextHint.Text = rolledLast != last || rolledNext != next
            ? "A próxima leitura da conta já passou — a data acima é uma estimativa, 30 dias depois da leitura atual. Quando chegar a conta nova, importe o PDF para corrigir."
            : "Data da próxima leitura, no mesmo formato. Quando a data passar, o programa avança sozinho com 30 dias estimados.";
    }

    /// <summary>Importa a conta em PDF e preenche os campos do passo 3 (e as datas do passo 4) para conferir.</summary>
    private void OnImportBill(object sender, RoutedEventArgs e)
    {
        if (!BillImportFlow.TryImport(this, _result, out var imported, out var error) || imported is null)
        {
            if (error.Length > 0) ShowError(error);
            return;
        }
        if (imported.TariffRsKwh is { } t) TariffBox.Text = F(t, "0.0000");
        if (imported.IcmsPercent is { } i) IcmsBox.Text = F(i, "0.##");
        if (imported.PisCofinsPercent is { } p) PisBox.Text = F(p, "0.##");
        FlagBox.SelectedIndex = imported.ActiveFlag switch
        {
            "green" => 1,
            "yellow" => 2,
            "red" => imported.RedFlagLevel == 2 ? 4 : 3,
            _ => FlagBox.SelectedIndex,
        };
        if (imported.LastReadingDate is not null || imported.NextReadingDate is not null)
            FillStep4Dates(imported.LastReadingDate, imported.NextReadingDate);
        UpdatePreview();
    }

    private void OnNext(object sender, RoutedEventArgs e) => TryNext(out _);

    private void OnBack(object sender, RoutedEventArgs e) => TryBack();

    /// <summary>13.23: aceita a sugestão de alto contraste — grava a escolha no resultado (vale ao concluir).</summary>
    private void OnUseContrast(object sender, RoutedEventArgs e) => UseContrastSuggestion();

    internal void UseContrastSuggestion()
    {
        _result = _result with { Theme = "contrast" };
        ContrastSuggestionPanel.Visibility = Visibility.Collapsed;
        ContrastAppliedText.Visibility = Visibility.Visible;
    }

    private void OnDismissContrast(object sender, RoutedEventArgs e) =>
        ContrastSuggestionPanel.Visibility = Visibility.Collapsed;

    private void OnSkip(object sender, RoutedEventArgs e)
    {
        Skip();
        DialogResult = false;
    }

    private void OnFinish(object sender, RoutedEventArgs e)
    {
        if (TryFinish(out _)) DialogResult = true;
    }
}
