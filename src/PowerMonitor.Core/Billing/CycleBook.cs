using PowerMonitor.Core.Settings;

namespace PowerMonitor.Core.Billing;

/// <summary>Um ciclo de cobrança já fechado ou em andamento: do dia seguinte à leitura anterior até a leitura (inclusive).</summary>
public readonly record struct CycleRange(DateTime Start, DateTime EndInclusive)
{
    public int TotalDays => (EndInclusive.Date - Start.Date).Days + 1;
    public bool Contains(DateTime day) => day.Date >= Start.Date && day.Date <= EndInclusive.Date;

    /// <summary>Tom (0 ou 1) usado no sombreado do calendário: alterna de um ciclo para o seguinte, pelo mês em que o ciclo termina.</summary>
    public int Tone => (EndInclusive.Year * 12 + EndInclusive.Month) & 1;
}

/// <summary>Ciclo que contém um dia. <see cref="Estimated"/> é verdadeiro quando ele foi projetado (30 dias) depois da última leitura conhecida.</summary>
public sealed record CycleLookup(CycleRange Range, bool Estimated);

/// <summary>
/// Ciclos da conta de luz conhecidos: os guardados (histórico das datas de leitura) mais o da configuração atual.
/// Depois da última leitura conhecida, o ciclo avança sozinho de 30 em 30 dias, como no ciclo atual.
/// </summary>
public static class CycleBook
{
    private const int AssumedCycleDays = 30;

    /// <summary>Ciclos guardados + o da configuração atual, sem repetir e em ordem.</summary>
    public static IReadOnlyList<CycleRange> Known(AppSettings s)
    {
        var list = new List<CycleRange>(s.CycleHistory);
        if (s.LastReadingDate is { } last && s.NextReadingDate is { } next && next.Date > last.Date)
            list.Add(new CycleRange(last.Date.AddDays(1), next.Date));
        return Normalize(list);
    }

    /// <summary>
    /// Ciclo que contém o dia. Sem datas de leitura nas configurações, usa o ciclo por dias do mês.
    /// Antes do primeiro ciclo conhecido não há resposta (nulo): não dá para saber como era a conta.
    /// </summary>
    public static CycleLookup? Find(DateTime date, AppSettings s)
    {
        var day = date.Date;
        var hasPair = s.LastReadingDate is { } last0 && s.NextReadingDate is { } next0 && next0.Date > last0.Date;
        if (!hasPair)
        {
            var p = BillingCycle.Current(day, s.CycleStartDay, s.CycleEndDay);
            return new CycleLookup(new CycleRange(p.Start, p.EndInclusive), false);
        }

        var known = Known(s);
        foreach (var cycle in known)
        {
            if (cycle.Contains(day)) return new CycleLookup(cycle, false);
        }

        var latest = known[^1];
        if (day <= latest.EndInclusive.Date) return null;

        var from = latest.EndInclusive.Date;
        var to = from.AddDays(AssumedCycleDays);
        while (day > to)
        {
            from = to;
            to = to.AddDays(AssumedCycleDays);
        }
        return new CycleLookup(new CycleRange(from.AddDays(1), to), true);
    }

    /// <summary>
    /// Histórico atualizado quando as datas de leitura mudam. Só guarda quando a nova leitura avança para a conta seguinte
    /// (a nova leitura atual vem na data da próxima leitura antiga ou depois): o ciclo antigo e os ciclos estimados que
    /// ficaram no meio entram no histórico. Corrigir uma data digitada errada não guarda nada.
    /// </summary>
    public static IReadOnlyList<CycleRange> Remember(AppSettings old, AppSettings updated)
    {
        var list = new List<CycleRange>(updated.CycleHistory);
        if (old.LastReadingDate is { } oldLast && old.NextReadingDate is { } oldNext && oldNext.Date > oldLast.Date
            && updated.LastReadingDate is { } newLast && updated.NextReadingDate is { } newNext && newNext.Date > newLast.Date
            && (oldLast.Date != newLast.Date || oldNext.Date != newNext.Date)
            && newLast.Date >= oldNext.Date)
        {
            list.Add(new CycleRange(oldLast.Date.AddDays(1), oldNext.Date));
            var cursor = oldNext.Date;
            while (cursor < newLast.Date)
            {
                var end = cursor.AddDays(AssumedCycleDays) < newLast.Date ? cursor.AddDays(AssumedCycleDays) : newLast.Date;
                list.Add(new CycleRange(cursor.AddDays(1), end));
                cursor = end;
            }
        }
        return Normalize(list);
    }

    public static IReadOnlyList<CycleRange> Normalize(IEnumerable<CycleRange> ranges) =>
        ranges.Where(r => r.EndInclusive.Date >= r.Start.Date)
              .Select(r => new CycleRange(r.Start.Date, r.EndInclusive.Date))
              .Distinct()
              .OrderBy(r => r.Start)
              .ToList();
}
