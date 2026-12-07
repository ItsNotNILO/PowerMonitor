using System.Windows;
using PowerMonitor.Core.Abstractions;
using PowerMonitor.Core.Plugs;

namespace PowerMonitor.Desktop;

/// <summary>
/// Diagnóstico do histórico de energia de uma tomada Tapo (Etapa 4a): pergunta à tomada o que ela guarda por hora, dia e mês e
/// mostra o que veio, ou o erro. Só leitura; a importação só é desenhada depois de ver este resultado.
/// </summary>
public partial class HistoryDialog : Window
{
    private readonly IRawQuerySource _source;
    private readonly string _plugName;
    private CancellationTokenSource? _cts;

    public HistoryDialog(IRawQuerySource source, string plugName)
    {
        InitializeComponent();
        _source = source;
        _plugName = plugName;
        TitleText.Text = "Histórico da tomada \"" + plugName + "\"";
        Loaded += async (_, _) => await RunAsync();
        Closed += (_, _) => _cts?.Cancel();
    }

    /// <summary>O texto mostrado na janela (também usado pelos testes).</summary>
    public string ReportText => ReportBox.Text;

    /// <summary>Roda o diagnóstico e escreve o relatório na caixa de texto. Chamado ao abrir e no botão "Consultar de novo".</summary>
    public async Task RunAsync()
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        RunButton.IsEnabled = false;
        CopyButton.IsEnabled = false;
        ReportBox.Text = "Consultando a tomada \"" + _plugName + "\"...";
        try
        {
            ReportBox.Text = await PlugHistoryDiagnostic.RunAsync(_source, DateTimeOffset.Now, cts.Token);
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(cts, _cts)) ReportBox.Text = "A consulta demorou demais e foi interrompida. Tente de novo.";
        }
        catch (Exception ex)
        {
            ReportBox.Text = "Não foi possível consultar a tomada: " + ex.Message;
        }
        finally
        {
            if (ReferenceEquals(cts, _cts))
            {
                RunButton.IsEnabled = true;
                CopyButton.IsEnabled = true;
            }
        }
    }

    private async void OnRun(object sender, RoutedEventArgs e) => await RunAsync();

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(ReportBox.Text);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Não consegui copiar: " + ex.Message + "\nSelecione o texto e use Ctrl+C.", "Copiar", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
