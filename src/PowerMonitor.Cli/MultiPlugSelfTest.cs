using Microsoft.Data.Sqlite;
using PowerMonitor.Core.Abstractions;
using PowerMonitor.Core.Billing;
using PowerMonitor.Core.Collection;
using PowerMonitor.Core.Models;
using PowerMonitor.Core.Plugs;
using PowerMonitor.Core.Settings;
using PowerMonitor.Data;

/// <summary>
/// Autoteste das várias tomadas com tomadas de mentira (sem hardware e sem internet):
/// total das tomadas, tomada que cai, estimativa de reserva do PC, histórico por tomada e migração do banco antigo.
/// </summary>
internal static class MultiPlugSelfTest
{
    private sealed class StubEstimator : IPowerSource
    {
        public string Name => "PC (estimado)";
        public PowerOrigin Origin => PowerOrigin.Estimated;
        public Task<PowerReading?> ReadAsync(CancellationToken ct = default) =>
            Task.FromResult<PowerReading?>(new PowerReading(DateTime.Now, 50, PowerOrigin.Estimated));
    }

    private sealed class Holder
    {
        public volatile EngineSnapshot? Last;
    }

    private static bool Near(double? a, double b, double tolerance = 0.5) => a is { } v && Math.Abs(v - b) < tolerance;

    public static async Task<int> RunAsync()
    {
        var failures = 0;
        void Check(string name, bool ok, string? detail = null)
        {
            if (!ok) failures++;
            Console.WriteLine($"{(ok ? "OK" : "FAIL")} {name} {detail ?? string.Empty}".TrimEnd());
        }

        var dir = Path.Combine(Path.GetTempPath(), "powermonitor-multiplug-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);

        try
        {
            // ---------- duas tomadas: total, queda de uma, queda de todas ----------
            var repo = new SqlitePowerRepository(Path.Combine(dir, "duas.db"));
            await repo.InitializeAsync();

            using var devA = new FakeDevice(FakeDevice.FreePort()) { Mode = "gen2" };      // 123,4 W
            using var devB = new FakeDevice(FakeDevice.FreePort()) { Mode = "tasmota" };   // 88 W
            devA.Start();
            devB.Start();
            var plugA = PlugConfig.Create("Computador", "shelly", devA.Host);
            var plugB = PlugConfig.Create("Monitor", "tasmota", devB.Host);
            IReadOnlyList<PlugConfig> configured = new List<PlugConfig> { plugA, plugB };

            var holder = new Holder();
            var engine = new MeasurementEngine(
                new StubEstimator(), repo, TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(2),
                () => configured, () => 1.0, failuresBeforeOffline: 2, offlineRetry: TimeSpan.FromSeconds(1));
            engine.Reading += s => holder.Last = s;
            engine.Error += ex => Console.WriteLine("ERRO do motor: " + ex.Message);

            using var cts = new CancellationTokenSource();
            var run = engine.RunAsync(cts.Token);

            await Task.Delay(4500);
            var snap1 = holder.Last;
            Check("duas tomadas: o total e a soma das duas (123,4 + 88)",
                snap1 is { Origin: PowerOrigin.Measured } && snap1.Plugs.Count == 2 && snap1.Plugs.All(p => p.Online) && Near(snap1.TotalWatts, 211.4),
                snap1?.TotalWatts.ToString("0.0"));
            Check("cada tomada aparece com o nome dela",
                snap1 is not null && snap1.Plugs.Any(p => p.Plug.Name == "Computador" && Near(p.Watts, 123.4))
                && snap1.Plugs.Any(p => p.Plug.Name == "Monitor" && Near(p.Watts, 88)));

            devB.Stop();
            await Task.Delay(4000); // uma tomada que cai demora para responder (limite de tempo da leitura) e precisa de 2 falhas seguidas
            var snap2 = holder.Last;
            Check("uma tomada cai: o total passa a ser so o da que responde",
                snap2 is { Origin: PowerOrigin.Measured } && Near(snap2.TotalWatts, 123.4)
                && snap2.Plugs.Any(p => p.Plug.Name == "Monitor" && !p.Online),
                snap2?.TotalWatts.ToString("0.0"));

            devA.Stop();
            await Task.Delay(7500); // 2 falhas para a tomada ficar offline + 2 ciclos sem nenhuma tomada para voltar a estimar
            var snap3 = holder.Last;
            Check("todas as tomadas caem: volta a estimar so o PC",
                snap3 is { Origin: PowerOrigin.Estimated } && Near(snap3.TotalWatts, 50) && snap3.Plugs.All(p => !p.Online),
                snap3?.TotalWatts.ToString("0.0"));

            cts.Cancel();
            await run;

            var rows = await repo.GetRangeAsync(DateTime.Now.AddMinutes(-10), DateTime.Now.AddMinutes(10));
            var rowsA = rows.Where(r => r.PlugId == plugA.Id).ToList();
            var rowsB = rows.Where(r => r.PlugId == plugB.Id).ToList();
            var rowsPc = rows.Where(r => r.PlugId is null).ToList();

            Check("historico guarda registros separados por tomada",
                rowsA.Count > 0 && rowsB.Count > 0 && rowsA.All(r => r.Origin == PowerOrigin.Measured) && rowsB.All(r => r.Origin == PowerOrigin.Measured),
                $"{rowsA.Count} do Computador, {rowsB.Count} do Monitor");
            Check("historico guarda o nome de cada tomada",
                rowsA.All(r => r.PlugName == "Computador") && rowsB.All(r => r.PlugName == "Monitor"));
            Check("cada serie tem a potencia da propria tomada",
                rowsA.All(r => Near(r.Watts, 123.4)) && rowsB.All(r => Near(r.Watts, 88)));
            Check("o PC so e estimado quando todas as tomadas cairam",
                rowsPc.Count > 0 && rowsPc.All(r => r.Origin == PowerOrigin.Estimated && Near(r.Watts, 50)));

            var secsA = rowsA.Sum(r => r.IntervalSeconds);
            var secsB = rowsB.Sum(r => r.IntervalSeconds);
            Check("tempo medido de cada tomada e coerente (A ~8 s, B ~4 s)", secsA is > 5.5 and < 11 && secsB is > 2.5 and < 6.5,
                $"A={secsA:0.0} s, B={secsB:0.0} s");

            var total = UsageCalculator.Totals(rows, 1.0);
            var sumSeries = UsageCalculator.Totals(rowsA, 1.0).TotalKwh + UsageCalculator.Totals(rowsB, 1.0).TotalKwh + UsageCalculator.Totals(rowsPc, 1.0).TotalKwh;
            Check("aba Geral: o total de kWh e a soma das tomadas e do PC estimado", Math.Abs(total.TotalKwh - sumSeries) < 1e-9);
            Check("custo usa a tarifa gravada em cada registro", Math.Abs(total.CostRs - total.TotalKwh) < 1e-9, $"{total.TotalKwh:0.000000} kWh");

            var hours = UsageCalculator.Hourly(rows, DateTime.Today, 1.0);
            Check("grafico por hora soma todas as series", Math.Abs(hours.Sum(h => h.TotalKwh) - total.TotalKwh) < total.TotalKwh * 0.001 + 1e-9);

            // ---------- sem tomadas: só estima o PC ----------
            var repo2 = new SqlitePowerRepository(Path.Combine(dir, "semtomada.db"));
            await repo2.InitializeAsync();
            var engine2 = new MeasurementEngine(
                new StubEstimator(), repo2, TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(1),
                () => Array.Empty<PlugConfig>(), () => 1.0);
            using var cts2 = new CancellationTokenSource();
            var run2 = engine2.RunAsync(cts2.Token);
            await Task.Delay(2500);
            cts2.Cancel();
            await run2;
            var rows2 = await repo2.GetRangeAsync(DateTime.Now.AddMinutes(-10), DateTime.Now.AddMinutes(10));
            Check("sem tomadas: so o PC escaneado e estimado (sem linhas de tomada)",
                rows2.Count > 0 && rows2.All(r => r.PlugId is null && r.Origin == PowerOrigin.Estimated && Near(r.Watts, 50)), $"{rows2.Count} registros");

            // ---------- historico por ano: resumo por mes ----------
            var yearRepo = new SqlitePowerRepository(Path.Combine(dir, "anos.db"));
            await yearRepo.InitializeAsync();
            // 2 kWh estimados em 10/05/2025 (tarifa 2,00), 1 kWh medido em 15/05/2025 (tarifa 3,00) e 0,5 kWh estimado em 03/01/2026 (sem tarifa gravada)
            await yearRepo.AddAsync(new PowerSample(new DateTimeOffset(new DateTime(2025, 5, 10, 12, 0, 0)), 1000, 7200, PowerOrigin.Estimated, "teste", TariffRsKwh: 2.0));
            await yearRepo.AddAsync(new PowerSample(new DateTimeOffset(new DateTime(2025, 5, 15, 12, 0, 0)), 1000, 3600, PowerOrigin.Measured, "teste", TariffRsKwh: 3.0));
            await yearRepo.AddAsync(new PowerSample(new DateTimeOffset(new DateTime(2026, 1, 3, 12, 0, 0)), 500, 3600, PowerOrigin.Estimated, "teste"));
            var bounds = await yearRepo.GetDataBoundsAsync();
            Check("ano: primeiro e ultimo registro do banco",
                bounds is not null && bounds.FirstLocal.Date == new DateTime(2025, 5, 10) && bounds.LastLocal.Date == new DateTime(2026, 1, 3),
                bounds is null ? "sem registros" : $"{bounds.FirstLocal:dd/MM/yyyy} a {bounds.LastLocal:dd/MM/yyyy}");
            var y2025 = await yearRepo.GetMonthlyAsync(2025, 1.0);
            Check("ano: maio de 2025 soma o estimado e o medido com a tarifa de cada registro",
                y2025.Length == 12 && Near(y2025[4].EstimatedKwh, 2) && Near(y2025[4].MeasuredKwh, 1) && Near(y2025[4].CostRs, 7) && y2025[4].Samples == 2,
                $"{y2025[4].TotalKwh:0.00} kWh, R$ {y2025[4].CostRs:0.00}");
            Check("ano: meses sem registro ficam vazios", y2025.Where((m, i) => i != 4).All(m => !m.HasData && m.TotalKwh == 0));
            var y2026 = await yearRepo.GetMonthlyAsync(2026, 1.5);
            Check("ano: registro sem tarifa gravada usa a tarifa atual", Near(y2026[0].TotalKwh, 0.5) && Near(y2026[0].CostRs, 0.75), $"R$ {y2026[0].CostRs:0.00}");
            var yearEnergy25 = await yearRepo.GetEnergyAsync(new DateTime(2025, 1, 1), new DateTime(2026, 1, 1));
            Check("ano: a soma dos meses bate com a energia do ano", Near(y2025.Sum(m => m.TotalKwh), yearEnergy25.EstimatedKwh + yearEnergy25.MeasuredKwh));

            // ---------- configurações ----------
            var cfgRepo = new SqlitePowerRepository(Path.Combine(dir, "config.db"));
            await cfgRepo.InitializeAsync();
            var plugHa = PlugConfig.Create("Geladeira", "homeassistant", "http://192.168.1.10:8123", "abc123", "sensor.geladeira");
            await cfgRepo.SaveAsync(new AppSettings { Plugs = new List<PlugConfig> { plugA, plugHa } });
            var loaded = await cfgRepo.LoadAsync();
            Check("lista de tomadas com nomes e dados volta igual do banco",
                loaded.Plugs.Count == 2 && loaded.Plugs[0] == plugA && loaded.Plugs[1] == plugHa);

            var legacyPath = Path.Combine(dir, "antigo.db");
            await using (var conn = new SqliteConnection($"Data Source={legacyPath}"))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE settings (key TEXT PRIMARY KEY, value TEXT NOT NULL);
                    INSERT INTO settings VALUES ('plug_type', 'shelly'), ('plug_host', '192.168.0.9');
                    CREATE TABLE readings (
                        id INTEGER PRIMARY KEY AUTOINCREMENT, ts_ms INTEGER NOT NULL, watts REAL NOT NULL, interval_s REAL NOT NULL,
                        origin TEXT NOT NULL CHECK (origin IN ('estimated','measured')), source TEXT NOT NULL,
                        cpu_w REAL, gpu_w REAL, rest_w REAL, loss_w REAL, tariff_kwh REAL);
                    """;
                await cmd.ExecuteNonQueryAsync();
                cmd.CommandText = $"INSERT INTO readings (ts_ms, watts, interval_s, origin, source) VALUES ({DateTimeOffset.Now.ToUnixTimeMilliseconds()}, 80.0, 60.0, 'estimated', 'antigo')";
                await cmd.ExecuteNonQueryAsync();
            }
            var legacyRepo = new SqlitePowerRepository(legacyPath);
            await legacyRepo.InitializeAsync();
            var legacy = await legacyRepo.LoadAsync();
            Check("banco antigo: a tomada unica vira \"Tomada 1\" com Id fixo",
                legacy.Plugs.Count == 1 && legacy.Plugs[0].Id == "legacy" && legacy.Plugs[0].Name == "Tomada 1"
                && legacy.Plugs[0].Type == "shelly" && legacy.Plugs[0].Host == "192.168.0.9");
            var legacyRows = await legacyRepo.GetRangeAsync(DateTime.Now.AddMinutes(-10), DateTime.Now.AddMinutes(10));
            Check("banco antigo: ganha as colunas da tomada e os registros antigos continuam",
                legacyRows.Count == 1 && legacyRows[0].PlugId is null && Near(legacyRows[0].Watts, 80));
            await legacyRepo.AddAsync(new PowerSample(DateTimeOffset.Now, 10, 60, PowerOrigin.Measured, "x", PlugId: "legacy", PlugName: "Tomada 1"));
            var legacyRows2 = await legacyRepo.GetRangeAsync(DateTime.Now.AddMinutes(-10), DateTime.Now.AddMinutes(10));
            Check("banco antigo: aceita novos registros com o nome da tomada", legacyRows2.Count == 2 && legacyRows2.Any(r => r.PlugName == "Tomada 1"));

            // ---------- ciclos da conta guardados ----------
            static DateTime Day(int y, int m, int d) => new(y, m, d);
            static string Show(IEnumerable<CycleRange> cycles) => string.Join("; ", cycles.Select(c => $"{c.Start:dd/MM/yy}-{c.EndInclusive:dd/MM/yy}"));
            var cycOld = new AppSettings { LastReadingDate = Day(2026, 10, 20), NextReadingDate = Day(2026, 11, 17) };
            var cycNew = cycOld with { LastReadingDate = Day(2026, 12, 17), NextReadingDate = Day(2027, 1, 17) };
            var cycBook = cycNew with { CycleHistory = CycleBook.Remember(cycOld, cycNew) };
            Check("ciclos: ao avancar para a conta seguinte, o ciclo antigo e o que ficou no meio sao guardados",
                cycBook.CycleHistory.Count == 2
                && cycBook.CycleHistory[0] == new CycleRange(Day(2026, 10, 21), Day(2026, 11, 17))
                && cycBook.CycleHistory[1] == new CycleRange(Day(2026, 11, 18), Day(2026, 12, 17)),
                Show(cycBook.CycleHistory));
            var cycFix = cycOld with { LastReadingDate = Day(2026, 10, 19), NextReadingDate = Day(2026, 11, 16) };
            Check("ciclos: corrigir uma data digitada errada (sem avancar) nao guarda nada", CycleBook.Remember(cycOld, cycFix).Count == 0);
            var f1 = CycleBook.Find(Day(2026, 10, 25), cycBook);
            var f2 = CycleBook.Find(Day(2026, 11, 20), cycBook);
            var f3 = CycleBook.Find(Day(2026, 12, 25), cycBook);
            Check("ciclos: cada dia cai no ciclo certo (guardado, guardado, atual)",
                f1 is { Estimated: false } && f1.Range == new CycleRange(Day(2026, 10, 21), Day(2026, 11, 17))
                && f2 is { Estimated: false } && f2.Range == new CycleRange(Day(2026, 11, 18), Day(2026, 12, 17))
                && f3 is { Estimated: false } && f3.Range == new CycleRange(Day(2026, 12, 18), Day(2027, 1, 17)));
            Check("ciclos: ciclos vizinhos tem tons diferentes no calendario", f1!.Range.Tone != f2!.Range.Tone && f2.Range.Tone != f3!.Range.Tone);
            Check("ciclos: antes do primeiro ciclo conhecido nao ha sombreado", CycleBook.Find(Day(2026, 10, 5), cycBook) is null);
            var fRoll = CycleBook.Find(Day(2027, 2, 10), cycBook);
            Check("ciclos: depois da ultima leitura o ciclo avanca sozinho de 30 em 30 dias",
                fRoll is { Estimated: true } && fRoll.Range == new CycleRange(Day(2027, 1, 18), Day(2027, 2, 16)), fRoll is null ? "nulo" : Show(new[] { fRoll.Range }));
            // ---------- datas de leitura "em dia" (telas de configuracao) ----------
            // O caso da tela de boas-vindas: conta de outubro importada em dezembro, proxima leitura 17/11
            // ja passou — vira a atual e a proxima e estimada com 30 dias (17/12), como no ciclo do painel.
            var rolled = BillingCycle.RollForward(Day(2026, 10, 20), Day(2026, 11, 17), Day(2026, 12, 6));
            Check("ciclos: proxima leitura vencida vira a atual e a proxima e estimada com 30 dias",
                rolled == (Day(2026, 11, 17), Day(2026, 12, 17)), $"{rolled.Last:dd/MM/yy}-{rolled.Next:dd/MM/yy}");
            var rolled2 = BillingCycle.RollForward(Day(2026, 10, 20), Day(2026, 11, 17), Day(2027, 1, 10));
            Check("ciclos: varios ciclos perdidos avancam de 30 em 30 dias ate a proxima ficar no futuro",
                rolled2 == (Day(2026, 12, 17), Day(2027, 1, 16)), $"{rolled2.Last:dd/MM/yy}-{rolled2.Next:dd/MM/yy}");
            Check("ciclos: proxima leitura no futuro (ou hoje, dia da leitura) nao avanca",
                BillingCycle.RollForward(Day(2026, 10, 20), Day(2026, 11, 17), Day(2026, 11, 10)) == (Day(2026, 10, 20), Day(2026, 11, 17))
                && BillingCycle.RollForward(Day(2026, 10, 20), Day(2026, 11, 17), Day(2026, 11, 17)) == (Day(2026, 10, 20), Day(2026, 11, 17)));
            Check("ciclos: sem datas (ou par invalido) o avanco devolve as mesmas datas",
                BillingCycle.RollForward(null, null, Day(2026, 12, 6)) == ((DateTime?)null, (DateTime?)null)
                && BillingCycle.RollForward(Day(2026, 11, 17), Day(2026, 10, 20), Day(2026, 12, 6)) == (Day(2026, 11, 17), Day(2026, 10, 20)));
            var fMonth = CycleBook.Find(Day(2026, 11, 5), new AppSettings { CycleStartDay = 12, CycleEndDay = 11 });
            Check("ciclos: sem datas de leitura usa o ciclo por dias do mes (12 a 11)",
                fMonth is { Estimated: false } && fMonth.Range == new CycleRange(Day(2026, 10, 12), Day(2026, 11, 11)));
            var cycRepo = new SqlitePowerRepository(Path.Combine(dir, "ciclos.db"));
            await cycRepo.InitializeAsync();
            await cycRepo.SaveAsync(cycBook);
            var cycLoaded = await cycRepo.LoadAsync();
            Check("ciclos: o historico de ciclos volta igual do banco", cycLoaded.CycleHistory.SequenceEqual(cycBook.CycleHistory), Show(cycLoaded.CycleHistory));
            await cycRepo.SaveAsync(cycLoaded with { CycleHistory = Array.Empty<CycleRange>() });
            Check("ciclos: esquecer os ciclos antigos limpa o banco", (await cycRepo.LoadAsync()).CycleHistory.Count == 0);

            // ---------- senhas e tokens: protegidos pelo Windows (DPAPI) ----------
            async Task<string> RawPlugsJsonAsync(string file)
            {
                await using var raw = new SqliteConnection($"Data Source={file}");
                await raw.OpenAsync();
                await using var rawCmd = raw.CreateCommand();
                rawCmd.CommandText = "SELECT value FROM settings WHERE key = 'plugs_json'";
                return (await rawCmd.ExecuteScalarAsync())?.ToString() ?? "";
            }
            async Task PutRawPlugsAsync(string file, string json)
            {
                await using var raw = new SqliteConnection($"Data Source={file}");
                await raw.OpenAsync();
                await using var rawCmd = raw.CreateCommand();
                rawCmd.CommandText = "INSERT OR REPLACE INTO settings (key, value) VALUES ('plugs_json', $v)";
                rawCmd.Parameters.AddWithValue("$v", json);
                await rawCmd.ExecuteNonQueryAsync();
            }

            var secretPath = Path.Combine(dir, "segredos.db");
            var secretRepo = new SqlitePowerRepository(secretPath);
            await secretRepo.InitializeAsync();
            var tapoSecret = PlugConfig.Create("Ryzen", "tapo", "10.0.0.50", "SenhaMuitoSecreta-123", "conta@exemplo.com");
            var haSecret = PlugConfig.Create("Sala", "homeassistant", "http://ha.local:8123", "TokenHAultraSecreto", "sensor.sala");
            await secretRepo.SaveAsync(new AppSettings { Plugs = new List<PlugConfig> { tapoSecret, haSecret } });
            var rawSecret = await RawPlugsJsonAsync(secretPath);
            Check("senhas: o banco guarda e-mail, senha e token criptografados",
                rawSecret.Contains("enc1:") && !rawSecret.Contains("SenhaMuitoSecreta-123") && !rawSecret.Contains("conta@exemplo.com") && !rawSecret.Contains("TokenHAultraSecreto"));
            Check("senhas: nome, endereco e sensor continuam legiveis no banco", rawSecret.Contains("10.0.0.50") && rawSecret.Contains("sensor.sala") && rawSecret.Contains("Ryzen"));
            var secretLoaded = await secretRepo.LoadAsync();
            Check("senhas: ao carregar, o programa recebe os valores de volta",
                secretLoaded.Plugs.Count == 2 && secretLoaded.Plugs[0] == tapoSecret && secretLoaded.Plugs[1] == haSecret && secretRepo.SecretProblems.Count == 0);
            Check("senhas: o registro da tomada nao mostra senha, token nem e-mail ao imprimir",
                !tapoSecret.ToString().Contains("SenhaMuitoSecreta-123") && !tapoSecret.ToString().Contains("conta@exemplo.com") && !haSecret.ToString().Contains("TokenHAultraSecreto"),
                tapoSecret.ToString());

            var plainPath = Path.Combine(dir, "texto-puro.db");
            var plainRepo = new SqlitePowerRepository(plainPath);
            await plainRepo.InitializeAsync();
            await PutRawPlugsAsync(plainPath, System.Text.Json.JsonSerializer.Serialize(
                new List<PlugConfig> { PlugConfig.Create("Antiga", "tapo", "192.168.0.60", "senha-antiga-em-texto", "velho@exemplo.com") }));
            var migrated = await plainRepo.LoadAsync();
            Check("senhas: banco antigo com senha em texto puro continua funcionando",
                migrated.Plugs.Count == 1 && migrated.Plugs[0].Token == "senha-antiga-em-texto" && migrated.Plugs[0].Entity == "velho@exemplo.com");
            var rawMigrated = await RawPlugsJsonAsync(plainPath);
            Check("senhas: ao abrir, o texto puro e trocado pelo valor criptografado", rawMigrated.Contains("enc1:") && !rawMigrated.Contains("senha-antiga-em-texto"));
            SqliteConnection.ClearAllPools();
            string fileText;
            await using (var fs = new FileStream(plainPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var ms = new MemoryStream())
            {
                await fs.CopyToAsync(ms);
                fileText = System.Text.Encoding.Latin1.GetString(ms.ToArray());
            }
            Check("senhas: o texto puro nao sobra dentro do arquivo do banco", !fileText.Contains("senha-antiga-em-texto") && !fileText.Contains("velho@exemplo.com"));

            var brokenPath = Path.Combine(dir, "outro-pc.db");
            var brokenRepo = new SqlitePowerRepository(brokenPath);
            await brokenRepo.InitializeAsync();
            await PutRawPlugsAsync(brokenPath, System.Text.Json.JsonSerializer.Serialize(
                new List<PlugConfig> { PlugConfig.Create("Quebrada", "tapo", "192.168.0.70", "enc1:AAAA", "enc1:AAAA") }));
            var broken = await brokenRepo.LoadAsync();
            Check("senhas: valor que nao abre (outro PC ou usuario) fica vazio e o programa avisa",
                broken.Plugs.Count == 1 && string.IsNullOrEmpty(broken.Plugs[0].Token) && string.IsNullOrEmpty(broken.Plugs[0].Entity) && brokenRepo.SecretProblems.Contains("Quebrada"));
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
