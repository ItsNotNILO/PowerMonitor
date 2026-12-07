using System.Windows;
using PowerMonitor.Core.Diagnostics;
using PowerMonitor.Core.Estimation;
using PowerMonitor.Core.Models;
using PowerMonitor.Sensors;

namespace PowerMonitor.Desktop;

/// <summary>Diagnóstico do computador (Etapa A do modo notebook): o botão fica no painel da engrenagem.</summary>
public partial class MainWindow
{
    private void OnDiagnosticClick(object sender, RoutedEventArgs e)
    {
        var window = new DiagnosticWindow(BuildDiagnosticAsync) { Owner = this };
        window.ShowDialog();
    }

    /// <summary>
    /// Junta o que o Windows informa (chassi, bateria, brilho) com o último cálculo por software (potência da CPU e da placa de vídeo)
    /// e com o que a sonda liberou. Não abre os sensores uma segunda vez.
    /// </summary>
    internal async Task<IReadOnlyList<DiagItem>> BuildDiagnosticAsync()
    {
        var facts = await ReadFactsAsync();
        if (facts is null) return Array.Empty<DiagItem>();
        // Etapa C: a 10ª linha (9ª no desktop) mostra a calibração do resto; sem ela, Build devolve as 9 (8) de sempre.
        var hasCalibration = (_source?.CalibratedRestW ?? _settings.RestCalibratedW) is not null;
        return ComputerDiagnostics.Build(facts, CalibrationLine(), hasCalibration);
    }

    /// <summary>Lê os fatos do computador uma vez (chassi, bateria, brilho). Null se o Windows não responder.</summary>
    internal async Task<ComputerFacts?> ReadFactsAsync()
    {
        try
        {
            var probe = HardwareProbe.Get();
            var gpus = _inventory?.Gpus ?? Array.Empty<GpuInfo>();
            return await ComputerFactsReader.ReadAsync(_snapshot?.Breakdown, gpus.Any(g => g.Kind == "Dedicada"), gpus.Any(g => g.Kind != "Dedicada"), probe);
        }
        catch
        {
            return null; // os fatos são só leitura: falhar não pode parar a medição
        }
    }

    internal static PowerMonitor.Core.Estimation.NotebookFacts? NotebookFactsOf(ComputerFacts? facts) =>
        facts is null ? null : new PowerMonitor.Core.Estimation.NotebookFacts(
            facts.OnAc, facts.ChargeW, facts.DischargeW, facts.BrightnessPercent, facts.BatteryPresent, facts.BatteryPercent);

    /// <summary>
    /// Atualiza os fatos da bateria e da tela (uma só leitura, a cada 5 s, junto com o RefreshAsync) e injeta na fonte
    /// de estimativa. Se o modo "auto" mudar com os fatos novos, a fonte troca na hora, sem reiniciar o programa.
    /// </summary>
    internal async Task RefreshFactsAsync()
    {
        if (_factsRefreshing || _inventory is null || _source is null) return;
        _factsRefreshing = true;
        try
        {
            var facts = await ReadFactsAsync();
            if (facts is null) return;
            _lastFacts = facts;
            _source.CurrentFacts = NotebookFactsOf(facts);
            var mode = NotebookPowerCalculator.IsNotebookMode(_settings, facts);
            if (mode != _notebookMode)
            {
                _notebookMode = mode;
                _source.ApplyNotebookSettings(_settings, mode);
                UpdateDeviceModeUi();
            }
            // Etapa C: a calibração aprendida na bateria é guardada no banco — só quando muda, para não gravar
            // o banco a cada 5 s. SaveSettingsAsync reaplica as configurações na fonte (sem zerar o coletor).
            if (_source.Calibration.Changed)
            {
                _settings = _settings with
                {
                    RestCalibratedW = _source.CalibratedRestW,
                    RestCalibrationSamples = _source.Calibration.TotalSamples
                };
                await SaveSettingsAsync();
                _source.Calibration.MarkSaved();
                UpdateCalibrationUi();
            }
        }
        finally
        {
            _factsRefreshing = false;
        }
    }
}
