namespace PowerMonitor.Core.Settings;

/// <summary>
/// Acessibilidade (13.23): decisão de sugerir o tema Alto Contraste. Lógica pura, sem banco nem tela.
/// </summary>
public static class ContrastSuggestion
{
    /// <summary>
    /// True quando vale sugerir o alto contraste na primeira abertura: o Windows está em alto contraste
    /// e o usuário ainda não escolheu o tema Alto Contraste. Nunca liga sozinho — só sugere.
    /// </summary>
    public static bool ShouldSuggestContrast(bool windowsHighContrast, string? savedTheme) =>
        windowsHighContrast && savedTheme?.Trim().ToLowerInvariant() != "contrast";
}
