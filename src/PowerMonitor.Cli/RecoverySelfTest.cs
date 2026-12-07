using Microsoft.Data.Sqlite;
using PowerMonitor.Core.Abstractions;
using PowerMonitor.Core.Billing;
using PowerMonitor.Core.Models;
using PowerMonitor.Core.Plugs;
using PowerMonitor.Data;

/// <summary>
/// Autoteste da recuperação do histórico da tomada (sem hardware e sem internet), com banco temporário e uma tomada Tapo de mentira:
/// completar horas em que o programa estava fechado, hora parcial, rodar de novo sem duplicar, ruído de medição, estimativa do PC,
/// hora em andamento, recusa da tomada, relógio diferente e quantidade de horas errada.
/// </summary>
internal static class RecoverySelfTest
{
    // 17/11 a 23/11/2026; agora = 23/11 às 21:40 (hora local do computador): a hora em andamento é a das 21h
    private static readonly DateTime FirstDay = new(2026, 11, 17);
    private static readonly DateTime NowLocal = new(2026, 11, 23, 21, 40, 0);

    private sealed class FakeTapo : IRawQuerySource
    {
        public Func<int, double> Hour { get; init; } = _ => 0;
        public string? ClockText { get; init; }
        public string? Raw { get; init; }
        public Exception? Throw { get; init; }
        public int Calls { get; private set; }

        public Task<string> QueryAsync(string method, object? parameters, CancellationToken ct = default)
        {
            Calls++;
            if (Throw is not null) throw Throw;
            if (Raw is not null) return Task.FromResult(Raw);
            var start = (long)((Dictionary<string, object?>)parameters!)["start_timestamp"]!;
            var values = string.Join(",", Enumerable.Range(0, 168).Select(i => Hour(i).ToString(System.Globalization.CultureInfo.InvariantCulture)));
            var clock = ClockText ?? NowLocal.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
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
        var fridge = PlugConfig.Create("Geladeira", "tapo", "192.168.0.9", "senha", "conta@exemplo.com", PlugRoles.Other);
        var pcPlug = PlugConfig.Create("Ryzen-PC", "tapo", "192.168.0.5", "senha", "conta@exemplo.com");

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
