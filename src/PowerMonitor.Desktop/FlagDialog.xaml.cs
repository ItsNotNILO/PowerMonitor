using System.Globalization;
using System.Windows;

namespace PowerMonitor.Desktop;

/// <summary>Define o valor da bandeira amarela, ou os dois patamares da vermelha.</summary>
public partial class FlagDialog : Window
{
    private static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");
    private readonly PowerMonitor.Core.Settings.AppSettings _current;
    private readonly bool _red;

    public FlagDialog(PowerMonitor.Core.Settings.AppSettings current, string kind)
    {
        InitializeComponent();
        _current = current;
        _red = kind == "red";
        TitleText.Text = _red ? "Bandeira vermelha" : "Bandeira amarela";
        YellowPanel.Visibility = _red ? Visibility.Collapsed : Visibility.Visible;
        RedPanel.Visibility = _red ? Visibility.Visible : Visibility.Collapsed;
        YellowBox.Text = current.YellowFlagRsKwh.ToString("0.00000", Pt);
        Red1Box.Text = current.RedFlag1RsKwh.ToString("0.00000", Pt);
        Red2Box.Text = current.RedFlag2RsKwh.ToString("0.00000", Pt);
    }

    public PowerMonitor.Core.Settings.AppSettings? Result { get; private set; }

    private static double? Num(string? text) =>
        text is not null && double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
            ? n : null;

    public bool TryBuild(out PowerMonitor.Core.Settings.AppSettings result, out string error)
    {
        result = _current;
        error = "";

        if (!_red)
        {
            if (Num(YellowBox.Text) is not { } y || y < 0 || y > 1)
            {
                error = "Informe o valor da bandeira amarela em R$ por kWh, por exemplo 0,01885.";
                return false;
            }
            result = _current with { YellowFlagRsKwh = y };
            return true;
        }

        if (Num(Red1Box.Text) is not { } r1 || r1 < 0 || r1 > 1)
        {
            error = "Informe o valor do patamar I em R$ por kWh, por exemplo 0,04463.";
            return false;
        }
        if (Num(Red2Box.Text) is not { } r2 || r2 < 0 || r2 > 1)
        {
            error = "Informe o valor do patamar II em R$ por kWh, por exemplo 0,07877.";
            return false;
        }
        result = _current with { RedFlag1RsKwh = r1, RedFlag2RsKwh = r2 };
        return true;
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (!TryBuild(out var built, out var error))
        {
            ErrorText.Text = error;
            ErrorBox.Visibility = Visibility.Visible;
            return;
        }
        Result = built;
        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}
