namespace PowerMonitor.Core.Update;

/// <summary>Decisão "devo verificar se há atualização agora?" (13.19, pura — sem UI, sem rede, sem relógio).
/// Regra: na abertura, sempre verifica; com o app rodando, só verifica se nunca verificou ou se já
/// passaram 4 h desde a última verificação (a última pode ser de uma abertura anterior, do timer ou do
/// botão manual — todos gravam a hora completa em LastUpdateCheck). Uma última verificação no futuro
/// (relógio ajustado) não dispara verificação.</summary>
public static class UpdateSchedule
{
    /// <summary>Intervalo mínimo entre duas verificações com o app rodando.</summary>
    public static readonly TimeSpan PeriodicInterval = TimeSpan.FromHours(4);

    public static bool ShouldCheck(DateTime? lastCheck, DateTime now, bool isStartup)
    {
        if (isStartup) return true;
        if (lastCheck is null) return true;
        return now - lastCheck.Value >= PeriodicInterval;
    }
}
