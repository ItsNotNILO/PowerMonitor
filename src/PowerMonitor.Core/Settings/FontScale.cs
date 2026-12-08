namespace PowerMonitor.Core.Settings;

/// <summary>
/// Tamanho da fonte (13.23): escala do texto do app em 4 passos. Lógica pura, sem banco nem tela.
/// Os 12 tamanhos-base do XAML (10 a 26) são multiplicados pelo fator do passo escolhido.
/// </summary>
public static class FontScale
{
    /// <summary>Os 4 passos, em percentagem do tamanho atual (100 = padrão).</summary>
    public static readonly int[] ValidSteps = { 90, 100, 115, 130 };

    public const int DefaultPercent = 100;

    /// <summary>Tamanhos-base usados no XAML (um recurso Fs* por valor distinto).</summary>
    public static readonly (string Key, double Base)[] Bases =
    {
        ("Fs10", 10), ("Fs10_5", 10.5), ("Fs11", 11), ("Fs12", 12),
        ("Fs13", 13), ("Fs14", 14), ("Fs15", 15), ("Fs16", 16),
        ("Fs18", 18), ("Fs22", 22), ("Fs24", 24), ("Fs26", 26),
    };

    /// <summary>Normaliza para o passo válido mais próximo (valor desconhecido ou fora da faixa nunca quebra nada).</summary>
    public static int Normalize(int percent)
    {
        var best = ValidSteps[0];
        foreach (var step in ValidSteps)
            if (Math.Abs(step - percent) < Math.Abs(best - percent)) best = step;
        return best;
    }

    /// <summary>Fator multiplicador do passo (1,00 no padrão).</summary>
    public static double Factor(int percent) => Normalize(percent) / 100.0;

    /// <summary>Tamanho final de um tamanho-base no passo escolhido (1 casa decimal).</summary>
    public static double Scaled(double baseSize, int percent) => Math.Round(baseSize * Factor(percent), 1);
}
