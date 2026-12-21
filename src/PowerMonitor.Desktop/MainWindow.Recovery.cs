using System.Windows;
using PowerMonitor.Core.Plugs;

namespace PowerMonitor.Desktop;

/// <summary>
/// Recuperação do histórico das tomadas Tapo (13.25): ao cadastrar uma tomada, ou na primeira vez em que uma
/// tomada antiga responde depois da atualização, o programa só detecta o histórico faltando e pergunta uma
/// única vez se o usuário quer restaurar. Sem o sim, nada é importado. Quem aceitou entra nas recuperações
/// automáticas seguintes; quem recusou só restaura pelo botão "Restaurar histórico" na janela Tomadas.
/// </summary>
public partial class MainWindow
{
    private readonly SemaphoreSlim _recoveryGate = new(1, 1);
    private readonly SemaphoreSlim _recoveryWake = new(0, 1);
    private int _recoveredHours;
    private int _recoveredDays;
    private double _recoveredKwh;
    private string _recoveryNote = "";

    /// <summary>Acorda a verificação do histórico (por exemplo, logo depois de salvar uma tomada nova).</summary>
    private void RequestHistoryCheck()
    {
        if (_recoveryWake.CurrentCount == 0) _recoveryWake.Release();
    }

    private async Task RecoverHistoryLoopAsync()
    {
        if (_smokeFile is not null) return; // o autoteste não abre pergunta de restauração
        try
        {
            // dá tempo de as tomadas responderem às primeiras leituras; salvar uma tomada acorda antes
            await WaitHistoryDelayAsync(TimeSpan.FromSeconds(25));
            while (!_cts.IsCancellationRequested)
            {
                var retrySoon = await ProcessHistoryAsync();
                await WaitHistoryDelayAsync(retrySoon ? TimeSpan.FromMinutes(2) : TimeSpan.FromHours(3));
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

    private async Task WaitHistoryDelayAsync(TimeSpan delay)
    {
        var wake = _recoveryWake.WaitAsync(_cts.Token);
        await Task.WhenAny(Task.Delay(delay, _cts.Token), wake);
    }

    /// <summary>Pergunta das tomadas ainda não decididas e recupera as já aceitas. True = vale tentar de novo logo.</summary>
    private async Task<bool> ProcessHistoryAsync()
    {
        if (!await _recoveryGate.WaitAsync(0)) return true;
        try
        {
            var retrySoon = false;

            foreach (var plug in _settings.Plugs.Where(p => p.Type == "tapo" && p.NormalizedHistoryRecoveryChoice is null).ToList())
            {
                if (_exiting) return false;
                if (!IsVisible || OwnedWindows.Cast<Window>().Any(w => w.IsVisible))
                {
                    retrySoon = true; // não abre a pergunta escondida atrás de outra janela ou com o app na bandeja
                    break;
                }

                var source = _engine?.GetRawSource(plug.Id);
                if (source is null)
                {
                    retrySoon = true; // offline ou credencial ainda não aceita: não pergunta nem marca recusa
                    continue;
                }

                var detection = await PlugHistoryImporter.DetectAsync(_repo, plug, source, DateTimeOffset.Now, _cts.Token);
                if (!detection.Ok)
                {
                    retrySoon = true;
                    continue;
                }
                if (!detection.HasMissing)
                {
                    // Nada faltando e leitura completa: libera as recuperações futuras sem incomodar o usuário.
                    // Se um trimestre falhou, continua "não perguntado" para tentar a detecção inteira depois.
                    if (detection.PartialProblem is null)
                        await SaveHistoryChoiceAsync(plug.Id, PlugHistoryChoices.Accepted);
                    continue;
                }

                var dialog = new HistoryRestoreDialog(plug.Name, detection) { Owner = this };
                if (dialog.ShowDialog() == true)
                {
                    var accepted = await SaveHistoryChoiceAsync(plug.Id, PlugHistoryChoices.Accepted) ?? plug;
                    var result = await PlugHistoryImporter.ImportAsync(
                        _repo, accepted, source, DateTimeOffset.Now, _settings.EffectiveRateRsKwh, _cts.Token);
                    await RegisterRecoveryAsync(result);
                    MessageBox.Show(this, HistoryResultText(result), "Histórico da tomada",
                        MessageBoxButton.OK, result.Ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
                }
                else
                {
                    await SaveHistoryChoiceAsync(plug.Id, PlugHistoryChoices.Declined);
                    MessageBox.Show(this,
                        "Sem problema. Se mudar de ideia, use Tomadas > " + plug.Name + " > Restaurar histórico.",
                        "Histórico da tomada", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }

            var recovery = await PlugHistoryImporter.RecoverAsync(
                _repo, _settings.Plugs, id => _engine?.GetRawSource(id), DateTimeOffset.Now, _settings.EffectiveRateRsKwh, _cts.Token);
            foreach (var result in recovery.Plugs) await RegisterRecoveryAsync(result);
            return retrySoon || recovery.AnyUnavailable;
        }
        finally
        {
            _recoveryGate.Release();
        }
    }

    /// <summary>
    /// Botão "Restaurar histórico" da janela Tomadas. Devolve a tomada atualizada quando a escolha muda,
    /// para a lista da janela não salvar uma cópia velha por cima ao clicar em Salvar.
    /// </summary>
    private async Task<PlugConfig?> RestorePlugHistoryManuallyAsync(PlugConfig selected, Window owner)
    {
        var saved = _settings.Plugs.FirstOrDefault(p => p.Id == selected.Id);
        if (saved is null || saved.Type != selected.Type || saved.Host != selected.Host
            || saved.Token != selected.Token || saved.Entity != selected.Entity)
        {
            MessageBox.Show(owner, "Salve as tomadas primeiro e depois use Restaurar histórico.",
                "Histórico da tomada", MessageBoxButton.OK, MessageBoxImage.Information);
            return null;
        }
        if (!await _recoveryGate.WaitAsync(0))
        {
            MessageBox.Show(owner, "Aguarde a verificação do histórico terminar e tente de novo.",
                "Histórico da tomada", MessageBoxButton.OK, MessageBoxImage.Information);
            return saved;
        }

        try
        {
            var source = _engine?.GetRawSource(saved.Id);
            if (source is null)
            {
                MessageBox.Show(owner,
                    "A tomada \"" + saved.Name + "\" não está respondendo agora. Confira se ela está online e tente de novo.",
                    "Histórico da tomada", MessageBoxButton.OK, MessageBoxImage.Warning);
                return saved;
            }

            var detection = await PlugHistoryImporter.DetectAsync(_repo, saved, source, DateTimeOffset.Now, _cts.Token);
            if (!detection.Ok)
            {
                MessageBox.Show(owner, "Não foi possível ler o histórico da tomada: " + detection.Problem + ".",
                    "Histórico da tomada", MessageBoxButton.OK, MessageBoxImage.Warning);
                return saved;
            }
            if (!detection.HasMissing)
            {
                var accepted = await SaveHistoryChoiceAsync(saved.Id, PlugHistoryChoices.Accepted) ?? saved;
                MessageBox.Show(owner,
                    "Não há histórico faltando na tomada \"" + saved.Name + "\". O PowerMonitor já tem o que ela guardou.",
                    "Histórico da tomada", MessageBoxButton.OK, MessageBoxImage.Information);
                return accepted;
            }

            var dialog = new HistoryRestoreDialog(saved.Name, detection) { Owner = owner };
            if (dialog.ShowDialog() != true) return saved;

            var acceptedPlug = await SaveHistoryChoiceAsync(saved.Id, PlugHistoryChoices.Accepted) ?? saved;
            var result = await PlugHistoryImporter.ImportAsync(
                _repo, acceptedPlug, source, DateTimeOffset.Now, _settings.EffectiveRateRsKwh, _cts.Token);
            await RegisterRecoveryAsync(result);
            MessageBox.Show(owner, HistoryResultText(result), "Histórico da tomada",
                MessageBoxButton.OK, result.Ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
            return acceptedPlug;
        }
        finally
        {
            _recoveryGate.Release();
        }
    }

    private async Task<PlugConfig?> SaveHistoryChoiceAsync(string plugId, string choice)
    {
        var current = _settings.Plugs.FirstOrDefault(p => p.Id == plugId);
        if (current is null) return null;
        var updated = current.WithHistoryRecoveryChoice(choice);
        _settings = _settings with { Plugs = _settings.Plugs.Select(p => p.Id == plugId ? updated : p).ToList() };
        await SaveSettingsAsync();
        return updated;
    }

    private async Task RegisterRecoveryAsync(HistoryImportResult result)
    {
        if (result.Hours == 0 && result.Days == 0) return;
        _recoveredHours += result.Hours;
        _recoveredDays += result.Days;
        _recoveredKwh += result.Kwh;
        _recoveryNote = RecoveryNote(_recoveredHours, _recoveredDays, _recoveredKwh);
        await RefreshAsync(); // os totais, o calendário e os gráficos já mostram o que foi recuperado
    }

    private static string HistoryResultText(HistoryImportResult result)
    {
        if (!result.Ok) return "Não foi possível restaurar o histórico: " + result.Problem + ".";
        var parts = new List<string>();
        if (result.Hours > 0) parts.Add(result.Hours + (result.Hours == 1 ? " hora" : " horas"));
        if (result.Days > 0) parts.Add(result.Days + (result.Days == 1 ? " dia antigo" : " dias antigos"));
        var text = parts.Count == 0
            ? "Nada novo para restaurar: o histórico já estava completo."
            : "Histórico restaurado: " + F(result.Kwh, "0.000") + " kWh (" + string.Join(" e ", parts) + ").";
        if (!string.IsNullOrWhiteSpace(result.PartialProblem))
            text += "\n\nA restauração foi parcial: " + result.PartialProblem + ".";
        return text;
    }

    /// <summary>Aviso que fica na dica do mês no histórico: quanto foi recuperado da tomada desde que o programa abriu.</summary>
    private static string RecoveryNote(int hours, int days, double kwh)
    {
        var parts = new List<string>();
        if (hours > 0) parts.Add(hours + " h");
        if (days > 0) parts.Add(days + (days == 1 ? " dia" : " dias"));
        return "Recuperado da tomada: " + F(kwh, "0.00") + " kWh"
            + (parts.Count == 0 ? "" : " em " + string.Join(" e ", parts))
            + " (o que o programa não gravou)";
    }
}
