using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using PowerMonitor.Core.Billing;

namespace PowerMonitor.Desktop;

// Cartão "Histórico": calendário do mês com o consumo e o custo de cada dia.
public partial class MainWindow
{
    private sealed record HistoryDay(DateTime Date, Border Cell, DayBucket Bucket, bool InCycle, CycleLookup? Cycle);

    private readonly List<HistoryDay> _historyDays = new();
    private string _historyKey = "";
    private DateTime _historyBuiltAt = DateTime.MinValue;
    private string _historyMode = "month"; // "month" (calendário), "cycle" (ciclo da conta) ou "year" (tabela dos meses do ano)
    private int _historyYear = DateTime.Now.Year;
    private DateTime _historyMonth = new(DateTime.Now.Year, DateTime.Now.Month, 1); // mês mostrado no calendário
    private bool _historyFollowsNow = true; // verdadeiro enquanto o calendário mostra o mês atual (acompanha a virada do mês)
    private TextBlock? _yearTotalKwhText;
    private readonly List<int> _yearPartialMonths = new();
    private readonly List<(int Month, bool Est, bool Mea)> _yearOrigins = new(); // origem de cada mês com dados na visão Ano
    // 13.22: totais do ciclo atual, para a explicação do cálculo (clicar no "Custo no ciclo").
    private double _cycleKwh;
    private double _cycleCost;
    private int _cycleDaysWithData;

    /// <summary>Monta o calendário do mês atual. Sem <paramref name="force"/>, só refaz se algo mudou ou passaram 30 s.</summary>
    private async Task RefreshHistoryAsync(bool force = false)
    {
        var now = DateTime.Now;
        var currentMonth = new DateTime(now.Year, now.Month, 1);
        if (_historyFollowsNow) _historyMonth = currentMonth;
        var period = BillingCycle.Current(now, _settings);
        var rate = _settings.EffectiveRateRsKwh;
        var key = FormattableString.Invariant($"{_historyMode}|{_historyYear}|{_historyMonth:yyyyMM}|{period.Start:yyyyMMdd}|{period.EndInclusive:yyyyMMdd}|{rate:0.0000}");
        if (!force && key == _historyKey && (now - _historyBuiltAt).TotalSeconds < 30) return;

        // o calendário vai do primeiro mês com registro até o mês atual
        var bounds = await _repo.GetDataBoundsAsync();
        var firstMonth = bounds is { } dataBounds ? new DateTime(dataBounds.FirstLocal.Year, dataBounds.FirstLocal.Month, 1) : currentMonth;
        if (_historyMonth < firstMonth) _historyMonth = firstMonth;
        if (_historyMonth > currentMonth) _historyMonth = currentMonth;
        _historyFollowsNow = _historyMonth == currentMonth;
        HistoryPrevMonthButton.IsEnabled = _historyMonth > firstMonth;
        HistoryNextMonthButton.IsEnabled = _historyMonth < currentMonth;

        var monthStart = _historyMonth;
        var days = DateTime.DaysInMonth(monthStart.Year, monthStart.Month);
        var rows = await _repo.GetRangeAsync(monthStart, monthStart.AddMonths(1));
        var buckets = UsageCalculator.Daily(rows, monthStart, days, rate);
        var last = await _repo.GetLastAsync(1);

        BuildCalendar(monthStart, buckets, now);

        var totalKwh = buckets.Sum(b => b.TotalKwh);
        var totalCost = buckets.Sum(b => b.CostRs);
        var daysWithData = buckets.Count(b => b.HasData);
        HistoryKwhText.Text = F(totalKwh, "N2") + " kWh";
        HistoryCostText.Text = Money(totalCost);
        HistoryAvgText.Text = F(daysWithData > 0 ? totalKwh / daysWithData : 0, "N2") + " kWh";

        var monthName = Pt.DateTimeFormat.GetMonthName(monthStart.Month);
        HistoryMonthText.Text = char.ToUpper(monthName[0], Pt) + monthName[1..] + " de " + monthStart.Year.ToString(Pt);
        // a hora da última leitura fica numa dica no nome do mês
        HistoryMonthBorder.ToolTip = "Dados atualizados em: " + (last.Count > 0
            ? last[0].Timestamp.LocalDateTime.ToString("dd/MM/yyyy 'às' HH:mm", Pt)
            : "sem dados") + (_recoveryNote.Length > 0 ? "\n" + _recoveryNote : "");

        if (_historyMode == "cycle") await UpdateCyclePanelAsync(period, now, rate);
        else if (_historyMode == "year") await UpdateYearPanelAsync(now, rate);

        if (_wideLayout) await RefreshInsightsAsync();

        _historyKey = key;
        _historyBuiltAt = now;
    }

    /// <summary>Cálculos do ciclo da conta: consumo, custo, média, dias, projeção e dia de maior consumo.</summary>
    private async Task UpdateCyclePanelAsync(BillingPeriod period, DateTime now, double rate)
    {
        var rows = await _repo.GetRangeAsync(period.Start, period.EndExclusive);
        var buckets = UsageCalculator.Daily(rows, period.Start, period.TotalDays, rate);
        var est = buckets.Sum(x => x.EstimatedKwh);
        var mea = buckets.Sum(x => x.MeasuredKwh);
        var total = est + mea;
        var cost = buckets.Sum(x => x.CostRs);
        var withData = buckets.Count(x => x.HasData);
        var dayNumber = period.DayNumber(now);
        var remaining = Math.Max(0, period.TotalDays - dayNumber);
        var avgKwh = withData > 0 ? total / withData : 0;
        var avgCost = withData > 0 ? cost / withData : 0;

        HistoryMonthText.Text = period.Start.ToString("dd/MM", Pt) + " a " + period.EndInclusive.ToString("dd/MM/yyyy", Pt);
        CyclePeriodText.Text = "Ciclo de " + period.Start.ToString("dd/MM/yyyy", Pt) + " a " + period.EndInclusive.ToString("dd/MM/yyyy", Pt);
        CycleDayText.Text = "Dia " + dayNumber + " de " + period.TotalDays;
        var fraction = Math.Clamp((double)dayNumber / period.TotalDays, 0, 1);
        CycleDoneColumn.Width = new GridLength(fraction, GridUnitType.Star);
        CycleLeftColumn.Width = new GridLength(1 - fraction, GridUnitType.Star);

        CycleKwhText.Text = F(total, "N2") + " kWh";
        CycleKwhSub.Text = "tomada " + F(mea, "0.00") + " · estimado " + F(est, "0.00");
        CycleCostText.Text = Money(cost);
        CycleCostSub.Text = rate > 0 ? "kWh em uso: R$ " + F(rate, "0.0000") : "defina a tarifa em Impostos";
        _cycleKwh = total;
        _cycleCost = cost;
        _cycleDaysWithData = withData;
        CycleAvgText.Text = withData > 0 ? F(avgKwh, "N2") + " kWh/dia" : "—";
        CycleAvgSub.Text = withData > 0 ? Money(avgCost) + " por dia (" + withData + " dia(s) com dados)" : "sem medições ainda";
        CycleDaysText.Text = dayNumber + " de " + period.TotalDays;
        CycleDaysSub.Text = remaining == 1 ? "falta 1 dia para a próxima leitura" : "faltam " + remaining + " dias para a próxima leitura";
        CycleProjText.Text = withData > 0 ? F(avgKwh * period.TotalDays, "N1") + " kWh" : "—";
        CycleProjSub.Text = withData > 0 ? Money(avgCost * period.TotalDays) + " (média de " + withData + " dia(s))" : "sem medições ainda";

        var topIndex = -1;
        for (var i = 0; i < buckets.Length; i++)
        {
            if (buckets[i].HasData && (topIndex < 0 || buckets[i].TotalKwh > buckets[topIndex].TotalKwh)) topIndex = i;
        }
        CycleTopText.Text = topIndex >= 0 ? period.Start.AddDays(topIndex).ToString("dd/MM", Pt) + ": " + F(buckets[topIndex].TotalKwh, "0.00") + " kWh" : "—";
        CycleTopSub.Text = topIndex >= 0 ? Money(buckets[topIndex].CostRs) : "sem medições ainda";
        CycleNoteText.Text = "Ciclo calculado a partir das datas de leitura das configurações. A projeção usa a média dos dias com dados vezes os dias do ciclo (a mesma conta do cartão Mês).";
    }

    /// <summary>13.22: clicar no "Custo no ciclo" abre a explicação do cálculo, com os números atuais.</summary>
    private void OnCycleCostClick(object sender, MouseButtonEventArgs e)
    {
        var dialog = new CostExplanationDialog(_settings, _cycleKwh, _cycleCost, _cycleDaysWithData > 0) { Owner = this };
        dialog.ShowDialog();
    }

    /// <summary>13.22: o sublinhado do valor de custo só aparece ao passar o mouse (dica de que é clicável).</summary>
    private void OnCycleCostHover(object sender, MouseEventArgs e)
    {
        CycleCostText.TextDecorations = e.RoutedEvent == Mouse.MouseEnterEvent ? TextDecorations.Underline : null;
    }

    private void BuildCalendar(DateTime monthStart, DayBucket[] buckets, DateTime now)
    {
        CalendarGrid.Children.Clear();
        _historyDays.Clear();

        var days = buckets.Length;
        // dias completos com consumo (sem hoje, que ainda está em andamento) servem de referência para a cor por intensidade
        var reference = buckets.Where((b, idx) => b.HasData && monthStart.AddDays(idx) < now.Date).ToArray();
        var average = reference.Length > 0 ? reference.Average(b => b.TotalKwh) : 0;
        var offset = ((int)monthStart.DayOfWeek + 6) % 7; // a semana começa na segunda
        var totalCells = (int)Math.Ceiling((offset + days) / 7.0) * 7;

        for (var i = 0; i < totalCells; i++)
        {
            var dayIndex = i - offset;
            if (dayIndex < 0)
            {
                CalendarGrid.Children.Add(OutsideCell(null));
                continue;
            }
            if (dayIndex >= days)
            {
                CalendarGrid.Children.Add(OutsideCell(dayIndex - days + 1));
                continue;
            }

            var date = monthStart.AddDays(dayIndex);
            var cycle = CycleBook.Find(date, _settings);
            var intensity = date < now.Date ? DayIntensity(buckets[dayIndex].TotalKwh, average, reference.Length) : 0;
            var cell = DayCell(date, buckets[dayIndex], cycle, date == now.Date, date > now.Date, intensity);
            if (intensity != 0)
            {
                var pct = (buckets[dayIndex].TotalKwh / average - 1) * 100;
                cell.ToolTip = cell.ToolTip + "\n" + (pct >= 0 ? F(pct, "0") + "% acima" : F(-pct, "0") + "% abaixo")
                               + " da média dos dias do mês (" + F(average, "0.00") + " kWh)";
            }
            if (buckets[dayIndex].HasData)
            {
                // clicar num dia com consumo abre o gráfico por hora daquele dia
                cell.Tag = date;
                cell.Cursor = Cursors.Hand;
                cell.ToolTip = cell.ToolTip + "\nClique para ver o consumo por hora";
                cell.MouseLeftButtonUp += OnDayCellClick;
            }
            CalendarGrid.Children.Add(cell);
            _historyDays.Add(new HistoryDay(date, cell, buckets[dayIndex], cycle is not null, cycle));
        }
    }

    private async void OnDayCellClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: DateTime date }) return;
        await OpenDayDialogAsync(date);
    }

    /// <summary>Abre a janela do dia hora a hora (usada pelo calendário e pelas barras do gráfico por dia).</summary>
    private async Task OpenDayDialogAsync(DateTime date)
    {
        try
        {
            var dialog = await BuildDayDialogAsync(date);
            dialog.Owner = this;
            dialog.ShowDialog();
        }
        catch (Exception ex)
        {
            ShowError("Erro ao abrir o dia: " + ex.Message);
        }
    }

    /// <summary>Monta a janela com o consumo hora a hora de um dia (o banco inclui a hora seguinte, para pegar leituras que cruzam a meia-noite).</summary>
    private async Task<DayDialog> BuildDayDialogAsync(DateTime date)
    {
        var rate = _settings.EffectiveRateRsKwh;
        var rows = await _repo.GetRangeAsync(date.Date, date.Date.AddDays(1).AddHours(1));
        var hours = UsageCalculator.Hourly(rows, date.Date, rate);
        var dailyRecovered = UsageCalculator.DailyRecovered(rows, date.Date, rate);
        // 13.21: a janela abre com o tipo salvo e avisa de volta quando o usuário troca (só salva; o gráfico principal não muda).
        // 13.25: dia antigo recuperado só pelo total diário entra no total, sem ser espalhado pelas horas.
        return new DayDialog(date.Date, hours, _settings.DayChartType, type =>
        {
            _settings = _settings with { DayChartType = type };
            _ = SaveSettingsAsync();
        }, dailyRecovered.Kwh, dailyRecovered.CostRs);
    }

    /// <summary>Cor do consumo do dia em relação à média dos dias completos do mês: -1 abaixo (verde), 0 normal, 1 acima (âmbar), 2 bem acima (vermelho). Com menos de 3 dias de referência não há cor.</summary>
    private static int DayIntensity(double kwh, double average, int referenceDays)
    {
        if (referenceDays < 3 || average <= 0 || kwh <= 0) return 0;
        var ratio = kwh / average;
        return ratio >= 1.5 ? 2 : ratio >= 1.2 ? 1 : ratio <= 0.75 ? -1 : 0;
    }

    /// <summary>Célula fora do mês: vazia antes do dia 1 e com o número esmaecido depois do último dia.</summary>
    private static Border OutsideCell(int? dayNumber)
    {
        var cell = new Border { Margin = new Thickness(2), CornerRadius = new CornerRadius(6), Opacity = 0.45 };
        cell.SetResourceReference(FrameworkElement.MinHeightProperty, "DenCellHeight");
        cell.SetResourceReference(Border.BackgroundProperty, "BgSub");
        if (dayNumber is { } n)
        {
            var text = new TextBlock
            {
                Text = n.ToString(Pt),
                Margin = new Thickness(6, 3, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top
            };
            text.SetResourceReference(TextBlock.FontSizeProperty, "DenCellFont");
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
            cell.Child = text;
        }
        return cell;
    }

    private static Ellipse Dot(string fillKey, string strokeKey)
    {
        var dot = new Ellipse { Width = 8, Height = 8, Margin = new Thickness(3, 0, 0, 0), StrokeThickness = 1.3 };
        dot.SetResourceReference(Shape.FillProperty, fillKey);
        dot.SetResourceReference(Shape.StrokeProperty, strokeKey);
        return dot;
    }

    private static Border DayCell(DateTime date, DayBucket bucket, CycleLookup? cycle, bool isToday, bool isFuture, int intensity = 0)
    {
        var cell = new Border
        {
            Margin = new Thickness(2),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(isToday ? 2 : 1)
        };
        cell.SetResourceReference(FrameworkElement.MinHeightProperty, "DenCellHeight");
        cell.SetResourceReference(Border.PaddingProperty, "DenCellPad");
        cell.SetResourceReference(Border.BackgroundProperty, cycle is null ? "BgSub" : cycle.Range.Tone == 0 ? "CycleBg" : "CycleBg2");
        cell.SetResourceReference(Border.BorderBrushProperty, isToday ? "AccentText" : "Line");

        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var number = new TextBlock { Text = date.Day.ToString(Pt), FontWeight = FontWeights.SemiBold };
        number.SetResourceReference(TextBlock.FontSizeProperty, "DenCellFont");
        number.SetResourceReference(TextBlock.ForegroundProperty, isToday ? "AccentText" : "TextSecondary");
        top.Children.Add(number);

        // bolinhas: laranja = estimado, verde = tomada, as duas no dia misto, cinza = sem medição (dias futuros não têm)
        var dots = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(dots, 1);
        if (bucket.HasEstimated) dots.Children.Add(Dot("BarEst", "BarEst"));
        if (bucket.HasMeasured) dots.Children.Add(Dot("BarMea", "BarMea"));
        if (bucket.HasRecovered) dots.Children.Add(Dot("BarRec", "BarRec")); // azul = parte veio do histórico guardado na tomada
        if (!bucket.HasData && !isFuture) dots.Children.Add(Dot("DotNoneFill", "DotNoneStroke"));
        top.Children.Add(dots);

        var stack = new StackPanel();
        stack.Children.Add(top);
        if (bucket.HasData)
        {
            var kwh = new TextBlock { Text = F(bucket.TotalKwh, "0.00") + " kWh", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 1, 0, 0) };
            kwh.SetResourceReference(TextBlock.FontSizeProperty, "DenCellFont");
            if (intensity != 0) kwh.SetResourceReference(TextBlock.ForegroundProperty, intensity < 0 ? "OkText" : intensity == 1 ? "WarnText" : "ErrText");
            stack.Children.Add(kwh);
            var cost = new TextBlock { Text = Money(bucket.CostRs) };
            cost.SetResourceReference(TextBlock.FontSizeProperty, "DenCellSmallFont");
            cost.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            stack.Children.Add(cost);
        }
        else if (!isFuture)
        {
            var none = new TextBlock { Text = "—", Margin = new Thickness(0, 2, 0, 0) };
            none.SetResourceReference(TextBlock.FontSizeProperty, "DenCellFont");
            none.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
            stack.Children.Add(none);
        }
        cell.Child = stack;

        var origin = bucket.HasEstimated && bucket.HasMeasured ? "Parte medida pela tomada, parte estimada"
            : bucket.HasMeasured ? "Medido pela tomada"
            : bucket.HasEstimated ? "Estimado pelo programa"
            : isFuture ? "Ainda não chegou" : "Sem medição";
        var tip = date.ToString("dd/MM/yyyy dddd", Pt) + "\n" + origin;
        if (bucket.HasData) tip += "\n" + F(bucket.TotalKwh, "0.000") + " kWh, " + Money(bucket.CostRs);
        if (bucket.HasRecovered) tip += "\nRecuperado da tomada: " + F(bucket.RecoveredKwh, "0.000") + " kWh (o programa não tinha gravado)";
        if (cycle is not null)
        {
            tip += "\nCiclo da conta: " + cycle.Range.Start.ToString("dd/MM", Pt) + " a " + cycle.Range.EndInclusive.ToString("dd/MM", Pt)
                   + ", dia " + ((date - cycle.Range.Start.Date).Days + 1) + " de " + cycle.Range.TotalDays;
        }
        cell.ToolTip = tip;
        return cell;
    }

    // Seletor Mês | Ciclo da conta | Ano.
    private async void OnHistoryModeClick(object sender, RoutedEventArgs e)
    {
        try { await SetHistoryModeAsync((sender as FrameworkElement)?.Tag as string ?? "month"); }
        catch (Exception ex) { ShowError("Erro ao abrir o histórico: " + ex.Message); }
    }

    private async Task SetHistoryModeAsync(string mode)
    {
        HistoryHint.Visibility = Visibility.Collapsed;
        _historyMode = mode == "cycle" ? "cycle" : mode == "year" ? "year" : "month";
        CalendarPanel.Visibility = _historyMode == "month" ? Visibility.Visible : Visibility.Collapsed;
        CyclePanel.Visibility = _historyMode == "cycle" ? Visibility.Visible : Visibility.Collapsed;
        YearPanel.Visibility = _historyMode == "year" ? Visibility.Visible : Visibility.Collapsed;
        MonthStats.Visibility = _historyMode == "month" ? Visibility.Visible : Visibility.Collapsed;
        // as setas do mês só valem no calendário (o Ano tem as próprias setas)
        HistoryPrevMonthButton.Visibility = HistoryNextMonthButton.Visibility = _historyMode == "month" ? Visibility.Visible : Visibility.Collapsed;
        HistoryMonthButton.Style = (Style)FindResource(_historyMode == "month" ? "AccentButton" : "SoftButton");
        HistoryCycleButton.Style = (Style)FindResource(_historyMode == "cycle" ? "AccentButton" : "SoftButton");
        HistoryYearButton.Style = (Style)FindResource(_historyMode == "year" ? "AccentButton" : "SoftButton");
        await RefreshHistoryAsync(true);
    }

    /// <summary>Texto da engrenagem com os ciclos de contas anteriores que o programa guardou.</summary>
    private void UpdateCycleHistoryUi()
    {
        var history = _settings.CycleHistory;
        CycleHistoryText.Text = history.Count == 0
            ? "Ciclos guardados: nenhum ainda. Quando você informar as datas da conta seguinte, o ciclo anterior fica guardado e aparece sombreado no calendário."
            : "Ciclos guardados (" + history.Count + "): " + string.Join("; ", history.TakeLast(6).Select(c => c.Start.ToString("dd/MM/yy", Pt) + " a " + c.EndInclusive.ToString("dd/MM/yy", Pt)))
              + (history.Count > 6 ? "; ..." : "");
        ClearCyclesButton.IsEnabled = history.Count > 0;
    }

    private async void OnClearCyclesClick(object sender, RoutedEventArgs e)
    {
        try { await ClearCycleHistoryAsync(); }
        catch (Exception ex) { ShowError("Erro ao apagar os ciclos guardados: " + ex.Message); }
    }

    private async Task ClearCycleHistoryAsync()
    {
        _settings = _settings with { CycleHistory = Array.Empty<CycleRange>() };
        await SaveSettingsAsync();
        UpdateCycleHistoryUi();
        await RefreshHistoryAsync(true);
    }

    private async void OnMonthPrevClick(object sender, RoutedEventArgs e) => await MoveMonthAsync(-1);

    private async void OnMonthNextClick(object sender, RoutedEventArgs e) => await MoveMonthAsync(1);

    private async Task MoveMonthAsync(int step)
    {
        try
        {
            _historyMonth = _historyMonth.AddMonths(step);
            _historyFollowsNow = false; // a atualização recalcula e, se for o mês atual, volta a acompanhar
            await RefreshHistoryAsync(true);
        }
        catch (Exception ex) { ShowError("Erro ao abrir o histórico: " + ex.Message); }
    }

    private async void OnYearPrevClick(object sender, RoutedEventArgs e) => await MoveYearAsync(-1);

    private async void OnYearNextClick(object sender, RoutedEventArgs e) => await MoveYearAsync(1);

    private async Task MoveYearAsync(int step)
    {
        try
        {
            _historyYear += step;
            await RefreshHistoryAsync(true);
        }
        catch (Exception ex) { ShowError("Erro ao abrir o histórico: " + ex.Message); }
    }

    /// <summary>Tabela do ano: mês, consumo (kWh) e valor (R$) de cada mês, com o total. Só os anos que têm registro.</summary>
    private async Task UpdateYearPanelAsync(DateTime now, double rate)
    {
        var bounds = await _repo.GetDataBoundsAsync();
        var firstYear = bounds?.FirstLocal.Year ?? now.Year;
        var lastYear = Math.Max(bounds?.LastLocal.Year ?? now.Year, now.Year);
        _historyYear = Math.Clamp(_historyYear, firstYear, lastYear);
        var months = await _repo.GetMonthlyAsync(_historyYear, rate);

        YearText.Text = _historyYear.ToString(Pt);
        HistoryMonthText.Text = "Ano " + _historyYear.ToString(Pt);
        YearPrevButton.IsEnabled = _historyYear > firstYear;
        YearNextButton.IsEnabled = _historyYear < lastYear;

        YearTable.Children.Clear();
        YearTable.RowDefinitions.Clear();
        _yearPartialMonths.Clear();
        _yearOrigins.Clear();

        var row = 0;
        AddYearRow(ref row, "Mês", null, "Consumo", "Valor", header: true, total: false, zebra: false, current: false, dim: false,
            tip: "Bolinhas ao lado do mês: laranja = estimado pelo programa, verde = medido pela tomada, as duas = mês misto.");
        for (var m = 1; m <= 12; m++)
        {
            var data = months[m - 1];
            var name = Pt.DateTimeFormat.GetMonthName(m);
            name = char.ToUpper(name[0], Pt) + name[1..];

            string? tip = null;
            var isPartial = false;
            if (_historyYear == now.Year && m == now.Month)
            {
                isPartial = true;
                tip = "Mês em andamento: os números ainda vão crescer.";
            }
            else if (bounds is { } b && b.FirstLocal.Year == _historyYear && b.FirstLocal.Month == m && b.FirstLocal.Day > 1)
            {
                isPartial = true;
                tip = "A medição começou no dia " + b.FirstLocal.Day + ": o mês não tem todos os dias.";
            }
            if (isPartial && data.HasData) _yearPartialMonths.Add(m);

            var hasEst = data.HasData && data.EstimatedKwh > 0;
            var hasMea = data.HasData && data.MeasuredKwh > 0;
            if (data.HasData) _yearOrigins.Add((m, hasEst, hasMea));
            var origin = hasEst && hasMea ? "Mês misto: parte medida pela tomada, parte estimada pelo programa"
                : hasMea ? "Medido pela tomada"
                : hasEst ? "Estimado pelo programa"
                : null;
            if (origin is not null) tip = tip is null ? origin : tip + "\n" + origin;

            AddYearRow(ref row, name, isPartial && data.HasData ? "parcial" : null,
                data.HasData ? F(data.TotalKwh, "N2") + " kWh" : "—",
                data.HasData ? Money(data.CostRs) : "—",
                header: false, total: false, zebra: m % 2 == 1, current: _historyYear == now.Year && m == now.Month, dim: !data.HasData, tip: tip,
                dotEst: hasEst, dotMea: hasMea);
        }

        var totalKwh = months.Sum(x => x.TotalKwh);
        var totalCost = months.Sum(x => x.CostRs);
        AddYearRow(ref row, "Total de " + _historyYear.ToString(Pt), null, F(totalKwh, "N2") + " kWh", Money(totalCost),
            header: false, total: true, zebra: false, current: false, dim: false, tip: null);
    }

    private void AddYearRow(ref int row, string name, string? tag, string kwh, string cost, bool header, bool total, bool zebra, bool current, bool dim, string? tip, bool dotEst = false, bool dotMea = false)
    {
        YearTable.RowDefinitions.Add(new RowDefinition { Height = new GridLength(header ? 20 : total ? 26 : 22) });

        var back = new Border { CornerRadius = new CornerRadius(4) };
        Grid.SetRow(back, row);
        Grid.SetColumnSpan(back, 3);
        if (zebra) back.SetResourceReference(Border.BackgroundProperty, "BgSub");
        if (current)
        {
            back.BorderThickness = new Thickness(1);
            back.SetResourceReference(Border.BorderBrushProperty, "AccentText");
        }
        if (total)
        {
            back.BorderThickness = new Thickness(0, 1, 0, 0);
            back.CornerRadius = new CornerRadius(0);
            back.SetResourceReference(Border.BorderBrushProperty, "Line");
        }
        if (tip is not null) back.ToolTip = tip;
        YearTable.Children.Add(back);

        var nameBlock = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0), FontSize = 12 };
        nameBlock.Inlines.Add(new Run(name));
        if (tag is not null)
        {
            var tagRun = new Run("  " + tag) { FontSize = 10 };
            tagRun.SetResourceReference(TextElement.ForegroundProperty, "TextMuted");
            nameBlock.Inlines.Add(tagRun);
        }
        PlaceYearCell(nameBlock, row, 0, header, total, dim, HorizontalAlignment.Left);

        // bolinhas da origem do mês (as mesmas cores do calendário), encostadas à direita da coluna do nome
        if (dotEst || dotMea)
        {
            var dots = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0), IsHitTestVisible = false };
            if (dotEst) dots.Children.Add(Dot("BarEst", "BarEst"));
            if (dotMea) dots.Children.Add(Dot("BarMea", "BarMea"));
            Grid.SetRow(dots, row);
            Grid.SetColumn(dots, 0);
            YearTable.Children.Add(dots);
        }

        var kwhBlock = new TextBlock { Text = kwh, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0), FontSize = 12 };
        PlaceYearCell(kwhBlock, row, 1, header, total, dim, HorizontalAlignment.Right);
        var costBlock = new TextBlock { Text = cost, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0), FontSize = 12 };
        PlaceYearCell(costBlock, row, 2, header, total, dim, HorizontalAlignment.Right);

        if (total) _yearTotalKwhText = kwhBlock;
        row++;
    }

    private void PlaceYearCell(TextBlock block, int row, int column, bool header, bool total, bool dim, HorizontalAlignment align)
    {
        block.HorizontalAlignment = align;
        if (header) block.FontSize = 11;
        if (header || total) block.FontWeight = header ? FontWeights.Medium : FontWeights.SemiBold;
        block.SetResourceReference(TextBlock.ForegroundProperty, header ? "TextSecondary" : dim ? "TextMuted" : "TextPrimary");
        Grid.SetRow(block, row);
        Grid.SetColumn(block, column);
        YearTable.Children.Add(block);
    }
}
