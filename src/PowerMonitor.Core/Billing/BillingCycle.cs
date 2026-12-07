using PowerMonitor.Core.Settings;

namespace PowerMonitor.Core.Billing;

public readonly record struct BillingPeriod(DateTime Start, DateTime EndInclusive, bool EndIsEstimate = false)
{
    public DateTime EndExclusive => EndInclusive.Date.AddDays(1);
    public int TotalDays => (EndInclusive.Date - Start.Date).Days + 1;
    public int DayNumber(DateTime today) => Math.Clamp((today.Date - Start.Date).Days + 1, 0, TotalDays);
}

/// <summary>Período de cobrança que contém "hoje". Ex.: dia 12 ao dia 11 avança sozinho todo mês.</summary>
public static class BillingCycle
{
    private const int AssumedCycleDays = 30;

    /// <summary>
    /// Se as datas de leitura da conta foram informadas, o período vai do dia seguinte à leitura anterior até a
    /// próxima leitura prevista (inclusive). Passada essa data, o ciclo avança sozinho com 30 dias estimados
    /// até você informar as novas datas da conta. Sem datas de leitura, usa o ciclo por dias do mês.
    /// </summary>
    public static BillingPeriod Current(DateTime today, AppSettings s)
    {
        if (s.LastReadingDate is { } last && s.NextReadingDate is { } next && next.Date > last.Date)
        {
            var from = last.Date;
            var to = next.Date;
            var rolled = false;
            while (today.Date > to)
            {
                from = to;
                to = to.AddDays(AssumedCycleDays);
                rolled = true;
            }
            return new BillingPeriod(from.AddDays(1), to, rolled);
        }
        return Current(today, s.CycleStartDay, s.CycleEndDay);
    }

    /// <summary>
    /// Datas de leitura "em dia", para mostrar e guardar nas telas de configuração: se a próxima leitura
    /// já passou, ela vira a leitura atual e a próxima é estimada com 30 dias (o mesmo intervalo que
    /// <see cref="Current(DateTime, AppSettings)"/> usa para o ciclo do painel, para as duas telas
    /// concordarem). Repete enquanto a próxima continuar no passado (vários ciclos perdidos). Sem par
    /// válido, ou com a próxima no futuro (ou hoje, dia da leitura), devolve as mesmas datas.
    /// </summary>
    public static (DateTime? Last, DateTime? Next) RollForward(DateTime? last, DateTime? next, DateTime today)
    {
        if (last is not { } l || next is not { } n || n.Date <= l.Date) return (last, next);
        var from = l.Date;
        var to = n.Date;
        while (today.Date > to)
        {
            from = to;
            to = to.AddDays(AssumedCycleDays);
        }
        return (from, to);
    }

    public static BillingPeriod Current(DateTime today, int startDay, int endDay)
    {
        startDay = Math.Clamp(startDay, 1, 31);
        endDay = Math.Clamp(endDay, 1, 31);

        BillingPeriod? latestStarted = null;
        foreach (var offset in new[] { -1, 0 })
        {
            var anchor = new DateTime(today.Year, today.Month, 1).AddMonths(offset);
            var p = ForMonth(anchor, startDay, endDay);
            if (p.Start <= today.Date && today.Date <= p.EndInclusive) return p;
            if (p.Start <= today.Date) latestStarted = p;
        }
        return latestStarted ?? ForMonth(new DateTime(today.Year, today.Month, 1), startDay, endDay);
    }

    public static BillingPeriod ForMonth(DateTime firstOfMonth, int startDay, int endDay)
    {
        var start = Day(firstOfMonth, startDay);
        var endMonth = endDay >= startDay ? firstOfMonth : firstOfMonth.AddMonths(1);
        return new BillingPeriod(start, Day(endMonth, endDay));
    }

    private static DateTime Day(DateTime firstOfMonth, int day) =>
        new(firstOfMonth.Year, firstOfMonth.Month,
            Math.Min(day, DateTime.DaysInMonth(firstOfMonth.Year, firstOfMonth.Month)));
}
