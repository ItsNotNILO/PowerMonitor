using Microsoft.Data.Sqlite;
using PowerMonitor.Core.Abstractions;
using PowerMonitor.Core.Billing;
using PowerMonitor.Core.Models;
using PowerMonitor.Core.Plugs;
using PowerMonitor.Core.Settings;
using PowerMonitor.Data;

/// <summary>
/// Autoteste da recuperação do histórico da tomada (sem hardware e sem internet), com banco temporário e uma tomada Tapo de mentira:
/// completar horas em que o programa estava fechado, hora parcial, rodar de novo sem duplicar, ruído de medição, estimativa do PC,
/// hora em andamento, recusa da tomada, relógio diferente, quantidade de horas errada, detecção sem gravar, dias antigos até
/// 3 meses, trimestres/ano, recuperação parcial e consentimento por tomada.
/// </summary>
internal static class RecoverySelfTest
{
    // 17/11 a 23/11/2026; agora = 23/11 às 21:40 (hora local do computador): a hora em andamento é a das 21h
    private static readonly DateTime FirstDay = new(2026, 11, 17);
    private static readonly DateTime NowLocal = new(2026, 11, 23, 21, 40, 0);

    private sealed class FakeTapo : IRawQuerySource
    {
        public Func<int, double> Hour { get; init; } = _ => 0;
        public Func<DateTime, double> Day { get; init; } = _ => 0;
        public string? ClockText { get; init; }
        public string? Raw { get; init; }
        public DateTime? RefuseDailyQuarter { get; init; }
        public DateTime? MalformedDailyQuarter { get; init; }
        public Exception? Throw { get; init; }
        public int Calls { get; private set; }
        public int DailyCalls { get; private set; }

        public Task<string> QueryAsync(string method, object? parameters, CancellationToken ct = default)
        {
            Calls++;
            if (Throw is not null) throw Throw;
            var args = (Dictionary<string, object?>)parameters!;
            var start = (long)args["start_timestamp"]!;
            var end = (long)args["end_timestamp"]!;
            var interval = (int)args["interval"]!;
            if (Raw is not null && interval == 60) return Task.FromResult(Raw);

            var clock = ClockText ?? NowLocal.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
            if (interval == 1440)
            {
                DailyCalls++;
                var startDate = DateTimeOffset.FromUnixTimeSeconds(start).LocalDateTime.Date;
                if (RefuseDailyQuarter == startDate) return Task.FromResult("{\"error_code\":-1008}");
                if (MalformedDailyQuarter == startDate)
                    return Task.FromResult("{\"error_code\":0,\"result\":{\"local_time\":\"" + clock
                        + "\",\"data\":[\"x\"],\"start_timestamp\":" + start + ",\"interval\":1440}}");
                var dayCount = (DateTimeOffset.FromUnixTimeSeconds(end).LocalDateTime.Date - startDate).Days;
                var dailyValues = string.Join(",", Enumerable.Range(0, dayCount)
                    .Select(i => Day(startDate.AddDays(i)).ToString(System.Globalization.CultureInfo.InvariantCulture)));
                return Task.FromResult("{\"error_code\":0,\"result\":{\"local_time\":\"" + clock + "\",\"data\":["
                    + dailyValues + "],\"start_timestamp\":" + start + ",\"interval\":1440}}");
            }

            var values = string.Join(",", Enumerable.Range(0, 168).Select(i => Hour(i).ToString(System.Globalization.CultureInfo.InvariantCulture)));
            return Task.FromResult("{\"error_code\":0,\"result\":{\"local_time\":\"" + clock + "\",\"data\":[" + values + "],\"start_timestamp\":" + start + ",\"interval\":60}}");
        }
    }

    private static DateTimeOffset At(DateTime local) => new(local, TimeZoneInfo.Local.GetUtcOffset(local));

    private static int Slot(int day, int hour) => day * 24 + hour;

    private static PowerSample Row(DateTime endLocal, double watts, double seconds, PowerOrigin origin, string? plugId = null, string? plugName = null) =>
        new(At(endLocal), watts, seconds, origin, "teste", TariffRsKwh: 2.0, PlugId: plugId, PlugName: plugName);

    private static async Task<SqlitePowerRepository> NewRepoAsync(string dir, string name)
    {
        var repo = new SqlitePowerRepository(Path.Combine(dir, name + ".db"));
        await repo.InitializeAsync();
        return repo;
    }

    private static Task<IReadOnlyList<PowerSample>> RowsAsync(SqlitePowerRepository repo) =>
        repo.GetRangeAsync(FirstDay, FirstDay.AddDays(7));

    public static async Task<int> RunAsync()
    {
        var failures = 0;
        void Check(string name, bool ok, string? detail = null)
        {
            if (!ok) failures++;
            Console.WriteLine($"{(ok ? "OK" : "FAIL")} {name} {detail ?? string.Empty}".TrimEnd());
        }

        var dir = Path.Combine(Path.GetTempPath(), "powermonitor-recovery-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var now = At(NowLocal);
        var fridge = PlugConfig.Create("Geladeira", "tapo", "192.168.0.9", "senha", "conta@exemplo.com", PlugRoles.Other)
            .WithHistoryRecoveryChoice(PlugHistoryChoices.Accepted);
        var pcPlug = PlugConfig.Create("Ryzen-PC", "tapo", "192.168.0.5", "senha", "conta@exemplo.com")
            .WithHistoryRecoveryChoice(PlugHistoryChoices.Accepted);

        try
        {
            // ---------- 1) programa fechado: o banco esta vazio e a tomada guardou 9 horas (50 Wh cada) ----------
            // a hora em andamento (21h de 23/11) e uma hora futura (22h) tem consumo na tomada e NAO devem ser gravadas
            var closedHours = new HashSet<int>(Enumerable.Range(8, 9).Select(h => Slot(0, h)));
            var closed = new FakeTapo { Hour = i => closedHours.Contains(i) ? 50 : i == Slot(6, 21) || i == Slot(6, 22) ? 40 : 0 };
            var repo1 = await NewRepoAsync(dir, "fechado");
            var first = await PlugHistoryImporter.ImportAsync(repo1, fridge, closed, now, 2.0);
            var rows1 = await RowsAsync(repo1);
            Check("programa fechado: as 9 horas da tomada entram no banco (0,45 kWh) como recuperado, da tomada certa",
                first.Ok && first.Hours == 9 && Math.Abs(first.Kwh - 0.45) < 1e-9 && rows1.Count == 9
                && rows1.All(r => r.Source == "recuperado" && r.PlugId == fridge.Id && r.PlugName == "Geladeira" && r.Origin == PowerOrigin.Measured),
                $"{first.Hours} horas, {first.Kwh:0.000} kWh, {rows1.Count} registros");
            Check("programa fechado: a hora em andamento e as futuras nao sao gravadas e o total do banco bate com a tomada",
                rows1.All(r => r.Timestamp.LocalDateTime <= NowLocal) && Math.Abs(rows1.Sum(r => r.EnergyKwh) - 0.45) < 1e-9);

            // ---------- 1b) a marca de recuperado chega ao dia e a hora (o recuperado ja esta dentro do medido) ----------
            var daily1 = UsageCalculator.Daily(rows1, FirstDay, 7, 2.0);
            var hourly1 = UsageCalculator.Hourly(rows1, FirstDay, 2.0);
            Check("marca de recuperado: o dia 17/11 mostra 0,45 kWh recuperados dentro dos 0,45 medidos (sem somar de novo) e o dia seguinte nenhum",
                daily1[0].HasRecovered && Math.Abs(daily1[0].RecoveredKwh - 0.45) < 1e-9 && Math.Abs(daily1[0].MeasuredKwh - 0.45) < 1e-9
                && Math.Abs(daily1[0].TotalKwh - 0.45) < 1e-9 && !daily1[1].HasRecovered);
            Check("marca de recuperado: a hora das 8h mostra 0,05 kWh recuperados e a das 7h nenhum",
                hourly1.Length == 24 && Math.Abs(hourly1[8].RecoveredKwh - 0.05) < 1e-9 && Math.Abs(hourly1[8].MeasuredKwh - 0.05) < 1e-9
                && hourly1[7].RecoveredKwh == 0);
            var mixedRows = new List<PowerSample>(rows1) { Row(new DateTime(2026, 11, 17, 20, 0, 0), 100, 3600, PowerOrigin.Measured, fridge.Id, "Geladeira") };
            var mixedDay = UsageCalculator.Daily(mixedRows, FirstDay, 7, 2.0)[0];
            Check("marca de recuperado: dia com parte gravada pelo programa e parte recuperada soma 0,55 kWh e so 0,45 sao recuperados",
                Math.Abs(mixedDay.MeasuredKwh - 0.55) < 1e-9 && Math.Abs(mixedDay.RecoveredKwh - 0.45) < 1e-9 && Math.Abs(mixedDay.TotalKwh - 0.55) < 1e-9,
                $"{mixedDay.MeasuredKwh:0.000} kWh medidos, {mixedDay.RecoveredKwh:0.000} recuperados");

            // ---------- 2) rodar de novo nao muda nada ----------
            var second = await PlugHistoryImporter.ImportAsync(repo1, fridge, closed, now, 2.0);
            var rows2 = await RowsAsync(repo1);
            Check("rodar de novo: nada e duplicado (0 horas novas, mesmos 9 registros)", second.Ok && second.Hours == 0 && rows2.Count == 9);

            // ---------- 3) hora parcial: o programa cobriu 40 min (60 Wh) e a tomada marcou 90 Wh ----------
            var repo3 = await NewRepoAsync(dir, "parcial");
            await repo3.AddAsync(Row(new DateTime(2026, 11, 23, 10, 40, 0), 90, 2400, PowerOrigin.Measured, fridge.Id, "Geladeira")); // 10:00-10:40, 60 Wh
            var partial = new FakeTapo { Hour = i => i == Slot(6, 10) ? 90 : 0 };
            var res3 = await PlugHistoryImporter.ImportAsync(repo3, fridge, partial, now, 2.0);
            var slot3 = UsageCalculator.HourSlots(await RowsAsync(repo3), FirstDay, 7)[Slot(6, 10)];
            Check("hora parcial: entra so o que faltou (30 Wh) e a hora fica com 90 Wh cobrindo os 60 minutos",
                res3.Hours == 1 && Math.Abs(res3.Kwh - 0.030) < 1e-9 && Math.Abs(slot3.Kwh - 0.090) < 1e-9 && Math.Abs(slot3.CoveredSeconds - 3600) < 1e-6,
                $"{res3.Kwh * 1000:0.0} Wh recuperados, hora com {slot3.Kwh * 1000:0.0} Wh e {slot3.CoveredSeconds:0} s");

            // ---------- 4) ruido de medicao: o programa cobriu 3590 s e a diferenca e de 3 Wh ----------
            var repo4 = await NewRepoAsync(dir, "ruido");
            await repo4.AddAsync(Row(new DateTime(2026, 11, 23, 11, 0, 0), 83.0 * 3600 / 3590, 3590, PowerOrigin.Measured, fridge.Id, "Geladeira"));
            var noise = new FakeTapo { Hour = i => i == Slot(6, 10) ? 86 : 0 };
            var res4 = await PlugHistoryImporter.ImportAsync(repo4, fridge, noise, now, 2.0);
            Check("ruido de medicao: hora que o programa cobriu quase inteira (faltando 10 s) nao recebe registro", res4.Ok && res4.Hours == 0);

            // ---------- 5) estimativa do PC: a tomada que mede o PC desconta a estimativa; a de outro aparelho nao ----------
            var estimateRow = Row(new DateTime(2026, 11, 23, 13, 0, 0), 40, 3600, PowerOrigin.Estimated); // 12:00-13:00, 40 Wh estimados
            var hundred = new FakeTapo { Hour = i => i == Slot(6, 12) ? 100 : 0 };
            var repo5a = await NewRepoAsync(dir, "pc-estimado");
            await repo5a.AddAsync(estimateRow);
            var res5a = await PlugHistoryImporter.ImportAsync(repo5a, pcPlug, hundred, now, 2.0);
            Check("tomada que mede o PC: o que o programa estimou naquela hora e descontado (100 - 40 = 60 Wh), sem contar o PC em dobro",
                res5a.Hours == 1 && Math.Abs(res5a.Kwh - 0.060) < 1e-9
                && Math.Abs((await RowsAsync(repo5a)).Sum(r => r.EnergyKwh) - 0.100) < 1e-9,
                $"{res5a.Kwh * 1000:0.0} Wh recuperados");
            var repo5b = await NewRepoAsync(dir, "outro-aparelho");
            await repo5b.AddAsync(estimateRow);
            var res5b = await PlugHistoryImporter.ImportAsync(repo5b, fridge, hundred, now, 2.0);
            Check("tomada de outro aparelho: a estimativa do PC nao conta, entram os 100 Wh inteiros",
                res5b.Hours == 1 && Math.Abs(res5b.Kwh - 0.100) < 1e-9, $"{res5b.Kwh * 1000:0.0} Wh recuperados");
            var repo5c = await NewRepoAsync(dir, "estimativa-maior");
            await repo5c.AddAsync(Row(new DateTime(2026, 11, 23, 13, 0, 0), 120, 3600, PowerOrigin.Estimated)); // estimou 120 Wh, a tomada marcou 100
            var res5c = await PlugHistoryImporter.ImportAsync(repo5c, pcPlug, hundred, now, 2.0);
            Check("tomada que mede o PC: estimativa maior que a tomada nao gera registro nem apaga nada", res5c.Ok && res5c.Hours == 0 && (await RowsAsync(repo5c)).Count == 1);

            // ---------- 6) respostas que nao servem: nada e gravado ----------
            var repo6 = await NewRepoAsync(dir, "problemas");
            var refused = await PlugHistoryImporter.ImportAsync(repo6, fridge, new FakeTapo { Raw = "{\"error_code\":-1008}" }, now, 2.0);
            Check("a tomada recusa o historico (error_code -1008): nada e gravado e o motivo aparece",
                !refused.Ok && refused.Hours == 0 && refused.Problem!.Contains("recusou", StringComparison.Ordinal) && refused.Problem.Contains("-1008", StringComparison.Ordinal));

            var wrongClock = await PlugHistoryImporter.ImportAsync(repo6, fridge, new FakeTapo { Hour = _ => 50, ClockText = "2026-11-23 18:40:00" }, now, 2.0);
            Check("relogio da tomada 3 horas diferente do computador: nada e gravado e o motivo cita o relogio",
                !wrongClock.Ok && wrongClock.Problem!.Contains("relógio", StringComparison.Ordinal));

            var shortList = await PlugHistoryImporter.ImportAsync(repo6, fridge,
                new FakeTapo { Raw = "{\"error_code\":0,\"result\":{\"data\":[1,2,3],\"interval\":60}}" }, now, 2.0);
            Check("quantidade de horas diferente de 168: nada e gravado e o motivo diz quantas vieram",
                !shortList.Ok && shortList.Problem!.Contains("3 horas em vez de 168", StringComparison.Ordinal));

            var broken = await PlugHistoryImporter.ImportAsync(repo6, fridge, new FakeTapo { Throw = new InvalidOperationException("sem rede de mentira") }, now, 2.0);
            Check("falha de rede: nada e gravado e o motivo diz que a tomada nao respondeu",
                !broken.Ok && broken.Problem!.StartsWith("a tomada não respondeu", StringComparison.Ordinal)
                && (await RowsAsync(repo6)).Count == 0);

            // ---------- 7) varias tomadas: so as Tapo entram; tomada sem resposta fica marcada ----------
            var repo7 = await NewRepoAsync(dir, "varias");
            var shelly = PlugConfig.Create("Monitor", "shelly", "192.168.0.7");
            var recover = await PlugHistoryImporter.RecoverAsync(repo7, new[] { fridge, shelly, pcPlug },
                id => id == fridge.Id ? closed : null, now, 2.0);
            Check("varias tomadas: a Shelly e ignorada, a Tapo com resposta importa e a Tapo sem resposta fica marcada para tentar de novo",
                recover.Plugs.Count == 2 && recover.Plugs[0].Hours == 9 && recover.Plugs[1].Problem == PlugHistoryImporter.UnavailableProblem
                && recover.AnyUnavailable && recover.Hours == 9);

            // ---------- 8) a conta por hora ----------
            var slotRows = new List<PowerSample>
            {
                Row(new DateTime(2026, 11, 17, 10, 30, 0), 800, 3600, PowerOrigin.Measured, "a", "A"), // 09:30-10:30 atravessa a virada
                Row(new DateTime(2026, 11, 17, 11, 0, 0), 500, 3600, PowerOrigin.Measured, "a", "A"),  // 10:00-11:00
                Row(new DateTime(2026, 11, 17, 11, 0, 0), 500, 3600, PowerOrigin.Measured, "b", "B")   // outra tomada, mesmo instante
            };
            var slots = UsageCalculator.HourSlots(slotRows, FirstDay, 7);
            Check("conta por hora: registro que atravessa a virada de hora e dividido (9h fica com 0,4 kWh e 1800 s)",
                Math.Abs(slots[9].Kwh - 0.4) < 1e-9 && Math.Abs(slots[9].CoveredSeconds - 1800) < 1e-6 && slots.Length == 168);
            Check("conta por hora: tomadas no mesmo instante somam a energia (10h: 0,4 + 0,5 + 0,5) mas contam o tempo uma vez so",
                Math.Abs(slots[10].Kwh - 1.4) < 1e-9 && Math.Abs(slots[10].CoveredSeconds - 3600) < 1e-6,
                $"{slots[10].Kwh:0.000} kWh em {slots[10].CoveredSeconds:0} s");

            // ---------- 9) 13.25: detectar nao grava; importar traz 7 dias por hora + dias antigos ate 3 meses ----------
            var repo9 = await NewRepoAsync(dir, "tres-meses");
            var threeMonths = new FakeTapo
            {
                Hour = i => i == Slot(0, 8) ? 50 : 0,
                Day = day => day == new DateTime(2026, 9, 10) ? 1200
                    : day == new DateTime(2026, 11, 10) ? 800
                    : day == new DateTime(2026, 11, 16) ? 600
                    : day == new DateTime(2026, 11, 17) ? 999 // ja esta na janela hora a hora: nao entra em dobro
                    : 0
            };
            var detection9 = await PlugHistoryImporter.DetectAsync(repo9, fridge, threeMonths, now);
            var rowsBefore9 = await repo9.GetRangeAsync(new DateTime(2026, 8, 23), new DateTime(2026, 11, 24));
            Check("13.25 detectar: encontra 1 hora e 3 dias antigos (2,65 kWh, 10/09 a 17/11) sem gravar nada",
                detection9.Ok && detection9.HasMissing && detection9.Hours == 1 && detection9.Days == 3
                && Math.Abs(detection9.Kwh - 2.65) < 1e-9
                && detection9.FirstMissing == new DateTime(2026, 9, 10) && detection9.LastMissing == new DateTime(2026, 11, 17)
                && rowsBefore9.Count == 0,
                $"{detection9.Hours} h, {detection9.Days} dias, {detection9.Kwh:0.000} kWh");
            var imported9 = await PlugHistoryImporter.ImportAsync(repo9, fridge, threeMonths, now, 2.0);
            var rows9 = await repo9.GetRangeAsync(new DateTime(2026, 8, 23), new DateTime(2026, 11, 24));
            var sep10 = UsageCalculator.Daily(rows9, new DateTime(2026, 9, 10), 1, 2.0)[0];
            var sep10Hours = UsageCalculator.Hourly(rows9, new DateTime(2026, 9, 10), 2.0);
            var sep10Daily = UsageCalculator.DailyRecovered(rows9, new DateTime(2026, 9, 10), 2.0);
            Check("13.25 importar: dia antigo entra no total do dia como recuperado, sem ser espalhado pelas horas",
                imported9.Ok && imported9.Hours == 1 && imported9.Days == 3 && Math.Abs(imported9.Kwh - 2.65) < 1e-9
                && rows9.Count(r => r.Source == PlugHistoryImporter.DailySourceName) == 3
                && Math.Abs(sep10.MeasuredKwh - 1.2) < 1e-9 && Math.Abs(sep10.RecoveredKwh - 1.2) < 1e-9
                && sep10Hours.All(h => h.TotalKwh == 0)
                && Math.Abs(sep10Daily.Kwh - 1.2) < 1e-9 && Math.Abs(sep10Daily.CostRs - 2.4) < 1e-9);
            var imported9Again = await PlugHistoryImporter.ImportAsync(repo9, fridge, threeMonths, now, 2.0);
            Check("13.25 importar de novo: horas e dias antigos nao duplicam",
                imported9Again.Ok && imported9Again.Hours == 0 && imported9Again.Days == 0
                && (await repo9.GetRangeAsync(new DateTime(2026, 8, 23), new DateTime(2026, 11, 24))).Count == rows9.Count);

            // ---------- 10) janela de 3 meses atravessando trimestre e ano ----------
            var repo10 = await NewRepoAsync(dir, "virada-ano");
            var janNow = At(new DateTime(2027, 1, 15, 12, 0, 0));
            var yearTurn = new FakeTapo
            {
                ClockText = "2027-01-15 12:00:00",
                Day = day => day == new DateTime(2026, 12, 31) ? 700
                    : day == new DateTime(2027, 1, 1) ? 900
                    : day == new DateTime(2027, 1, 8) ? 500
                    : 0
            };
            var detection10 = await PlugHistoryImporter.DetectAsync(repo10, fridge, yearTurn, janNow);
            Check("13.25 virada de ano: consulta os dois trimestres e encontra 31/12, 01/01 e 08/01 (2,1 kWh)",
                detection10.Ok && detection10.Days == 3 && Math.Abs(detection10.Kwh - 2.1) < 1e-9
                && detection10.FirstMissing == new DateTime(2026, 12, 31)
                && detection10.LastMissing == new DateTime(2027, 1, 8) && yearTurn.DailyCalls == 2,
                $"{detection10.Days} dias, {yearTurn.DailyCalls} trimestres");

            // ---------- 11) trimestre anterior recusado ou malformado: parcial, sem bloquear o resto ----------
            var repo11 = await NewRepoAsync(dir, "parcial-trimestre");
            var refusedQuarter = new FakeTapo
            {
                RefuseDailyQuarter = new DateTime(2026, 7, 1),
                Day = day => day == new DateTime(2026, 9, 10) || day == new DateTime(2026, 10, 10) ? 1000 : 0
            };
            var imported11 = await PlugHistoryImporter.ImportAsync(repo11, fridge, refusedQuarter, now, 2.0);
            Check("13.25 trimestre recusado: importa o trimestre atual e avisa que foi parcial",
                imported11.Ok && imported11.Days == 1 && Math.Abs(imported11.Kwh - 1.0) < 1e-9
                && imported11.PartialProblem is not null && imported11.PartialProblem.Contains("07/2026", StringComparison.Ordinal),
                imported11.PartialProblem ?? "(sem aviso)");
            var repo11b = await NewRepoAsync(dir, "malformado-trimestre");
            var malformedQuarter = new FakeTapo
            {
                Hour = i => i == Slot(0, 8) ? 50 : 0,
                MalformedDailyQuarter = new DateTime(2026, 10, 1)
            };
            var imported11b = await PlugHistoryImporter.ImportAsync(repo11b, fridge, malformedQuarter, now, 2.0);
            Check("13.25 dia malformado: nao grava aquele trimestre, mas a hora dos 7 dias entra e o parcial e avisado",
                imported11b.Ok && imported11b.Hours == 1 && imported11b.Days == 0
                && imported11b.PartialProblem is not null && imported11b.PartialProblem.Contains("10/2026", StringComparison.Ordinal),
                imported11b.PartialProblem ?? "(sem aviso)");

            // ---------- 12) dia antigo com parte ja gravada, estimativa do PC e ruido de dia cheio ----------
            var repo12 = await NewRepoAsync(dir, "dia-parcial");
            await repo12.AddAsync(Row(new DateTime(2026, 11, 10, 12, 0, 0), 400, 3600, PowerOrigin.Measured, fridge.Id, "Geladeira"));
            await repo12.AddAsync(Row(new DateTime(2026, 11, 11, 12, 0, 0), 300, 3600, PowerOrigin.Estimated));
            for (var h = 0; h < 24; h++)
                await repo12.AddAsync(Row(new DateTime(2026, 11, 12).AddHours(h + 1), 100, 3600, PowerOrigin.Measured, fridge.Id, "Geladeira"));
            var dailyPartial = new FakeTapo
            {
                Day = day => day == new DateTime(2026, 11, 10) || day == new DateTime(2026, 11, 11) ? 1000
                    : day == new DateTime(2026, 11, 12) ? 2410
                    : 0
            };
            var imported12 = await PlugHistoryImporter.ImportAsync(repo12, fridge, dailyPartial, now, 2.0);
            Check("13.25 outro aparelho: dia parcial completa so a diferenca, estimativa do PC nao desconta e ruido de dia cheio fica fora",
                imported12.Ok && imported12.Days == 2 && Math.Abs(imported12.Kwh - 1.6) < 1e-9,
                $"{imported12.Days} dias, {imported12.Kwh:0.000} kWh");
            var repo12b = await NewRepoAsync(dir, "dia-estimativa-pc");
            await repo12b.AddAsync(Row(new DateTime(2026, 11, 10, 12, 0, 0), 300, 3600, PowerOrigin.Estimated));
            await repo12b.AddAsync(Row(new DateTime(2026, 11, 11, 12, 0, 0), 1200, 3600, PowerOrigin.Estimated));
            var dailyEstimate = new FakeTapo
            {
                Day = day => day == new DateTime(2026, 11, 10) || day == new DateTime(2026, 11, 11) ? 1000 : 0
            };
            var imported12b = await PlugHistoryImporter.ImportAsync(repo12b, pcPlug, dailyEstimate, now, 2.0);
            Check("13.25 mede o PC: estimativa do dia e descontada e estimativa maior que a tomada nao gera registro",
                imported12b.Ok && imported12b.Days == 1 && Math.Abs(imported12b.Kwh - 0.7) < 1e-9,
                $"{imported12b.Days} dias, {imported12b.Kwh:0.000} kWh");

            // ---------- 13) consentimento: automatico so para quem aceitou ----------
            var repo13 = await NewRepoAsync(dir, "consentimento");
            var unknownPlug = PlugConfig.Create("Nova", "tapo", "192.168.0.20", "senha", "conta@exemplo.com", PlugRoles.Other);
            var declinedPlug = PlugConfig.Create("Recusou", "tapo", "192.168.0.21", "senha", "conta@exemplo.com", PlugRoles.Other)
                .WithHistoryRecoveryChoice(PlugHistoryChoices.Declined);
            var consentSource = new FakeTapo { Hour = i => i == Slot(0, 8) ? 50 : 0 };
            var consentRecover = await PlugHistoryImporter.RecoverAsync(repo13,
                new[] { unknownPlug, declinedPlug, fridge }, _ => consentSource, now, 2.0);
            var consentRows = await RowsAsync(repo13);
            Check("13.25 consentimento: rodada automatica ignora nao perguntada e recusada, importa so a aceita",
                consentRecover.Plugs.Count == 1 && consentRecover.Hours == 1
                && consentRows.Count == 1 && consentRows[0].PlugId == fridge.Id);

            // ---------- 14) escolha persiste no banco e sobrevive a edicao do cadastro ----------
            var repo14 = await NewRepoAsync(dir, "escolha");
            var editedPlug = fridge with { Name = "Geladeira nova", Host = "192.168.0.99", Pinned = true, Token = null, Entity = null };
            await repo14.SaveAsync(new AppSettings
            {
                Plugs = new[]
                {
                    editedPlug,
                    declinedPlug with { Token = null, Entity = null },
                    unknownPlug with { Token = null, Entity = null }
                }
            });
            var loaded14 = await repo14.LoadAsync();
            Check("13.25 escolha: aceita, recusada e nao perguntada voltam do banco e editar a tomada preserva a escolha",
                loaded14.Plugs.Count == 3
                && loaded14.Plugs[0].HistoryRecoveryAccepted && loaded14.Plugs[0].Name == "Geladeira nova" && loaded14.Plugs[0].Pinned
                && loaded14.Plugs[1].HistoryRecoveryDeclined
                && loaded14.Plugs[2].NormalizedHistoryRecoveryChoice is null);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch { }
        }

        Console.WriteLine(failures == 0 ? "RESULTADO: TUDO OK" : $"RESULTADO: {failures} falha(s)");
        return failures == 0 ? 0 : 1;
    }
}
