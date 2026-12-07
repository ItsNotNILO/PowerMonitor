using System.Windows;
using PowerMonitor.Core.Settings;

namespace PowerMonitor.Desktop;

/// <summary>
/// Tour guiado interativo sobre o painel (estilo onboarding de site: destaque no elemento + balão
/// explicativo + Avançar/Voltar/Pular). O tour em si não sabe desenhar nada: só guarda os passos,
/// anda entre eles e diz qual elemento destacar agora; o MainWindow desenha o overlay e posiciona
/// o cartão. Um passo cujo alvo é nulo ou não está visível é pulado sozinho, sem travar — a lista de
/// passos visíveis é recalculada a cada navegação, porque a visibilidade muda (a linha de tomadas
/// só aparece quando há tomada, e a visão Geral é selecionada a cada passo).
/// </summary>
public sealed class GuidedTour
{
    /// <summary>Um passo do tour: o que destacar, o que dizer e onde está o elemento no painel.</summary>
    public sealed record TourStep(string Id, string Title, string Body, Func<FrameworkElement?> Target);

    private readonly IReadOnlyList<TourStep> _steps;
    private List<TourStep> _visible = new();
    private int _index;
    private string _outcome = "open"; // "open", "finished" ou "skipped"

    public GuidedTour(IReadOnlyList<TourStep> steps) => _steps = steps;

    /// <summary>True enquanto o tour está na tela.</summary>
    public bool IsActive { get; private set; }

    /// <summary>"open" (na tela), "finished" (concluído ou sem passo visível) ou "skipped" (pulado ou fechado com Esc).</summary>
    public string Outcome => _outcome;

    /// <summary>Passo atual (1 a N) entre os visíveis; 0 quando o tour não está ativo.</summary>
    public int Step => IsActive ? _index + 1 : 0;

    /// <summary>Quantos passos estão visíveis agora (sem os pulados).</summary>
    public int TotalSteps => _visible.Count;

    /// <summary>O passo atual, ou null quando o tour não está ativo ou não há passo visível.</summary>
    public TourStep? CurrentStep => IsActive && _index >= 0 && _index < _visible.Count ? _visible[_index] : null;

    /// <summary>Os passos visíveis agora, na ordem do tour.</summary>
    public IReadOnlyList<TourStep> VisibleSteps => _visible;

    /// <summary>
    /// Mostra o tour? Só na primeira abertura de verdade: sem a chave tour_seen e sem nenhuma
    /// configuração de tarifa ou ciclo salva — o mesmo critério da janela de boas-vindas, para quem
    /// já usa o programa não ver nem a janela nem o tour.
    /// </summary>
    public static bool ShouldShowTour(AppSettings settings) =>
        !settings.TourSeen && !settings.HasSavedBillingConfig;

    /// <summary>Começa o tour no primeiro passo visível. Sem passo visível, não ativa (não há o que mostrar).</summary>
    public bool Start()
    {
        _outcome = "open";
        Refresh();
        if (_visible.Count == 0)
        {
            IsActive = false;
            _outcome = "finished";
            return false;
        }
        _index = 0;
        IsActive = true;
        return true;
    }

    /// <summary>Avança um passo visível. No último, conclui o tour e devolve false.</summary>
    public bool Next()
    {
        if (!IsActive) return false;
        Refresh();
        if (_index + 1 < _visible.Count)
        {
            _index++;
            return true;
        }
        Finish();
        return false;
    }

    /// <summary>Volta um passo visível. No primeiro, fica onde está e devolve false.</summary>
    public bool Back()
    {
        if (!IsActive) return false;
        Refresh();
        if (_index <= 0) return false;
        _index--;
        return true;
    }

    /// <summary>Pula o tour: marca como pulado e tira da tela.</summary>
    public void Skip()
    {
        IsActive = false;
        _outcome = "skipped";
    }

    /// <summary>Conclui o tour: marca como concluído e tira da tela.</summary>
    public void Finish()
    {
        IsActive = false;
        _outcome = "finished";
    }

    /// <summary>
    /// Recalcula os passos visíveis agora (alvo nulo ou escondido sai da lista) e mantém o índice
    /// dentro da lista. O MainWindow chama antes de medir o passo atual, porque a visibilidade
    /// depende da visão selecionada (a linha de tomadas, por exemplo, só aparece no Geral).
    /// </summary>
    public void Refresh()
    {
        _visible = _steps.Where(s => s.Target() is { Visibility: Visibility.Visible, IsVisible: true }).ToList();
        if (_index >= _visible.Count) _index = Math.Max(0, _visible.Count - 1);
        if (_index < 0) _index = 0;
    }
}
