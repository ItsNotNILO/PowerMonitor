namespace PowerMonitor.Core.Billing;

/// <summary>
/// Comparação com a conta importada (13.22): quanto do consumo da conta o app conseguiu medir
/// dentro do ciclo da conta. Lógica pura, sem banco nem tela.
/// </summary>
public static class BillComparison
{
    /// <summary>
    /// Percentual coberto: kWh medido pelo app no ciclo ÷ kWh da conta × 100. Null quando não há
    /// conta para comparar (kWh da conta ausente ou zerado). Pode passar de 100 quando o app mediu
    /// mais do que a conta traz (o número é mostrado como está — nunca escondido).
    /// </summary>
    public static double? CoveragePercent(double appKwh, double? billKwh) =>
        billKwh is > 0 ? appKwh / billKwh.Value * 100 : null;
}
