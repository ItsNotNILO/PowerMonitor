using PowerMonitor.Core.Plugs;

namespace PowerMonitor.Desktop;

/// <summary>
/// Recuperação do histórico das tomadas Tapo (Etapa 4b): pouco depois de abrir, e depois de tempos em tempos, pergunta à tomada o
/// consumo hora a hora dos últimos 7 dias e completa no banco o que o programa não gravou (por exemplo, enquanto estava fechado).
/// Usa a mesma conexão que o motor já tem com a tomada, grava só a diferença e nunca apaga nada.
/// </summary>
public partial class MainWindow
{
    private readonly SemaphoreSlim _recoveryGate = new(1, 1);
    private int _recoveredHours;
    private double _recoveredKwh;
    private string _recoveryNote = "";

    private async Task RecoverHistoryLoopAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(25), _cts.Token); // dá tempo de as tomadas responderem às primeiras leituras
            while (!_cts.IsCancellationRequested)
            {
                var result = await RunHistoryRecoveryAsync();
                // tomada que ainda não respondia: tenta de novo logo; senão, a cada 3 horas
                await Task.Delay(result is { AnyUnavailable: true } ? TimeSpan.FromMinutes(2) : TimeSpan.FromHours(3), _cts.Token);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ShowError("Erro ao recuperar o histórico da tomada: " + ex.Message);
        }
    }

    private async Task<HistoryRecoveryResult?> RunHistoryRecoveryAsync()
    {
        if (!await _recoveryGate.WaitAsync(0)) return null;
        try
        {
            var result = await PlugHistoryImporter.RecoverAsync(
                _repo, _settings.Plugs, id => _engine?.GetRawSource(id), DateTimeOffset.Now, _settings.EffectiveRateRsKwh, _cts.Token);
            if (result.Hours > 0)
            {
                _recoveredHours += result.Hours;
                _recoveredKwh += result.Kwh;
                _recoveryNote = RecoveryNote(_recoveredHours, _recoveredKwh);
                await RefreshAsync(); // os totais, o calendário e os gráficos já mostram o que foi recuperado
            }
            return result;
        }
        finally
        {
            _recoveryGate.Release();
        }
    }

    /// <summary>Aviso que fica na dica do mês no histórico: quanto foi recuperado da tomada desde que o programa abriu.</summary>
    private static string RecoveryNote(int hours, double kwh) =>
        "Recuperado da tomada: " + F(kwh, "0.00") + " kWh em " + hours + " h (o que o programa não gravou)";
}
