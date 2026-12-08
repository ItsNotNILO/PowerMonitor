using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PowerMonitor.Core.Abstractions;
using PowerMonitor.Core.Billing;
using PowerMonitor.Core.Models;
using PowerMonitor.Core.Plugs;
using PowerMonitor.Core.Settings;

namespace PowerMonitor.Data;

/// <summary>Histórico e configurações em SQLite local. Persiste após reiniciar o PC.</summary>
public sealed class SqlitePowerRepository : IPowerRepository, ISettingsStore
{
    private const string Schema = """
        CREATE TABLE IF NOT EXISTS readings (
            id          INTEGER PRIMARY KEY AUTOINCREMENT,
            ts_ms       INTEGER NOT NULL,
            watts       REAL    NOT NULL,
            interval_s  REAL    NOT NULL,
            origin      TEXT    NOT NULL CHECK (origin IN ('estimated','measured')),
            source      TEXT    NOT NULL,
            cpu_w       REAL,
            gpu_w       REAL,
            rest_w      REAL,
            loss_w      REAL,
            tariff_kwh  REAL,
            plug_id     TEXT,
            plug_name   TEXT,
            on_battery  INTEGER NOT NULL DEFAULT 0,
            screen_w    REAL,
            internal_w  REAL
        );
        CREATE INDEX IF NOT EXISTS ix_readings_ts ON readings (ts_ms);
        CREATE TABLE IF NOT EXISTS settings (
            key   TEXT PRIMARY KEY,
            value TEXT NOT NULL
        );
        PRAGMA journal_mode = WAL;
        PRAGMA user_version = 1;
        """;

    private const string SelectColumns =
        "ts_ms, watts, interval_s, origin, source, cpu_w, gpu_w, rest_w, loss_w, tariff_kwh, plug_id, plug_name, on_battery, screen_w, internal_w";

    private readonly string _connectionString;

    public SqlitePowerRepository(string? dbPath = null)
    {
        DbPath = Path.GetFullPath(dbPath ?? DefaultPath());
        Directory.CreateDirectory(Path.GetDirectoryName(DbPath)!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            DefaultTimeout = 10
        }.ToString();
    }

    public string DbPath { get; }

    private readonly List<string> _secretProblems = new();

    /// <summary>Tomadas cuja senha ou token não pôde ser aberta no último LoadAsync (banco de outro usuário ou outro PC).</summary>
    public IReadOnlyList<string> SecretProblems => _secretProblems;

    public static string DefaultPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PowerMonitor", "powermonitor.db");

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = Schema;
            await cmd.ExecuteNonQueryAsync(ct);
        }

        // bancos criados por versões antigas não têm as colunas da tomada nem as do modo Notebook (Etapa B)
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var info = conn.CreateCommand())
        {
            info.CommandText = "PRAGMA table_info(readings)";
            await using var reader = await info.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) columns.Add(reader.GetString(1));
        }
        foreach (var (column, type) in new[] { ("plug_id", "TEXT"), ("plug_name", "TEXT"), ("on_battery", "INTEGER NOT NULL DEFAULT 0"), ("screen_w", "REAL"), ("internal_w", "REAL") })
        {
            if (columns.Contains(column)) continue;
            await using var alter = conn.CreateCommand();
            alter.CommandText = $"ALTER TABLE readings ADD COLUMN {column} {type}";
            await alter.ExecuteNonQueryAsync(ct);
        }

        await using var index = conn.CreateCommand();
        index.CommandText = "CREATE INDEX IF NOT EXISTS ix_readings_plug ON readings (plug_id, ts_ms)";
        await index.ExecuteNonQueryAsync(ct);
    }

    // ---------- Leituras ----------
    public async Task AddAsync(PowerSample s, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO readings (ts_ms, watts, interval_s, origin, source, cpu_w, gpu_w, rest_w, loss_w, tariff_kwh, plug_id, plug_name, on_battery, screen_w, internal_w)
            VALUES ($ts, $w, $i, $o, $src, $c, $g, $r, $l, $t, $pid, $pname, $bat, $sw, $iw)
            """;
        cmd.Parameters.AddWithValue("$ts", s.Timestamp.ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$w", s.Watts);
        cmd.Parameters.AddWithValue("$i", s.IntervalSeconds);
        cmd.Parameters.AddWithValue("$o", s.Origin == PowerOrigin.Measured ? "measured" : "estimated");
        cmd.Parameters.AddWithValue("$src", s.Source);
        cmd.Parameters.AddWithValue("$c", (object?)s.CpuW ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$g", (object?)s.GpuW ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$r", (object?)s.RestW ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$l", (object?)s.LossW ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$t", (object?)s.TariffRsKwh ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$pid", (object?)s.PlugId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$pname", (object?)s.PlugName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$bat", s.OnBattery ? 1 : 0);
        cmd.Parameters.AddWithValue("$sw", (object?)s.ScreenW ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$iw", (object?)s.InternalWatts ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<PowerSample>> GetLastAsync(int count, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT {SelectColumns} FROM readings ORDER BY ts_ms DESC LIMIT $n";
        cmd.Parameters.AddWithValue("$n", count);
        var list = await ReadSamplesAsync(cmd, ct);
        list.Reverse(); // do mais antigo para o mais recente
        return list;
    }

    public async Task<IReadOnlyList<PowerSample>> GetRangeAsync(DateTime fromLocal, DateTime toLocal, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT {SelectColumns} FROM readings WHERE ts_ms >= $a AND ts_ms < $b ORDER BY ts_ms";
        cmd.Parameters.AddWithValue("$a", new DateTimeOffset(fromLocal).ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$b", new DateTimeOffset(toLocal).ToUnixTimeMilliseconds());
        return await ReadSamplesAsync(cmd, ct);
    }

    public async Task<EnergySummary> GetEnergyAsync(DateTime fromLocal, DateTime toLocal, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT origin, SUM(watts * interval_s) / 3600000.0, COUNT(*)
            FROM readings WHERE ts_ms >= $a AND ts_ms < $b AND COALESCE(on_battery, 0) = 0 GROUP BY origin
            """;
        cmd.Parameters.AddWithValue("$a", new DateTimeOffset(fromLocal).ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$b", new DateTimeOffset(toLocal).ToUnixTimeMilliseconds());

        double est = 0, mea = 0;
        var n = 0;
        await using var rd = await cmd.ExecuteReaderAsync(ct);
        while (await rd.ReadAsync(ct))
        {
            var kwh = rd.GetDouble(1);
            if (rd.GetString(0) == "measured") mea += kwh; else est += kwh;
            n += rd.GetInt32(2);
        }
        return new EnergySummary(est, mea, n);
    }

    public async Task<MonthTotal[]> GetMonthlyAsync(int year, double fallbackRate, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        var result = new MonthTotal[12];
        for (var m = 1; m <= 12; m++)
        {
            var from = new DateTime(year, m, 1);
            var to = from.AddMonths(1);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT origin, SUM(watts * interval_s) / 3600000.0,
                       SUM(watts * interval_s / 3600000.0 * COALESCE(tariff_kwh, $fb)), COUNT(*)
                FROM readings WHERE ts_ms >= $a AND ts_ms < $b AND COALESCE(on_battery, 0) = 0 GROUP BY origin
                """;
            cmd.Parameters.AddWithValue("$a", new DateTimeOffset(from).ToUnixTimeMilliseconds());
            cmd.Parameters.AddWithValue("$b", new DateTimeOffset(to).ToUnixTimeMilliseconds());
            cmd.Parameters.AddWithValue("$fb", fallbackRate);

            double est = 0, mea = 0, cost = 0;
            var n = 0;
            await using var rd = await cmd.ExecuteReaderAsync(ct);
            while (await rd.ReadAsync(ct))
            {
                var kwh = rd.GetDouble(1);
                if (rd.GetString(0) == "measured") mea += kwh; else est += kwh;
                cost += rd.IsDBNull(2) ? 0 : rd.GetDouble(2);
                n += rd.GetInt32(3);
            }
            result[m - 1] = new MonthTotal(m, est, mea, cost, n);
        }
        return result;
    }

    public async Task<DataBounds?> GetDataBoundsAsync(CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT MIN(ts_ms), MAX(ts_ms) FROM readings";
        await using var rd = await cmd.ExecuteReaderAsync(ct);
        if (!await rd.ReadAsync(ct) || rd.IsDBNull(0)) return null;
        return new DataBounds(
            DateTimeOffset.FromUnixTimeMilliseconds(rd.GetInt64(0)).LocalDateTime,
            DateTimeOffset.FromUnixTimeMilliseconds(rd.GetInt64(1)).LocalDateTime);
    }

    /// <summary>Resumo do histórico por série (cada tomada e o PC estimado), mais a contagem de registros inválidos.</summary>
    public async Task<DbStats> GetStatsAsync(CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        var series = new List<SeriesStats>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT COALESCE(MAX(plug_name), '(PC estimado)'), origin, COUNT(*), MIN(ts_ms), MAX(ts_ms),
                       SUM(watts * interval_s) / 3600000.0, MAX(watts), MIN(interval_s), MAX(interval_s)
                FROM readings GROUP BY COALESCE(plug_id, ''), origin ORDER BY 1, 2
                """;
            await using var rd = await cmd.ExecuteReaderAsync(ct);
            while (await rd.ReadAsync(ct))
            {
                series.Add(new SeriesStats(
                    rd.GetString(0), rd.GetString(1), rd.GetInt64(2),
                    DateTimeOffset.FromUnixTimeMilliseconds(rd.GetInt64(3)).ToLocalTime(),
                    DateTimeOffset.FromUnixTimeMilliseconds(rd.GetInt64(4)).ToLocalTime(),
                    rd.GetDouble(5), rd.GetDouble(6), rd.GetDouble(7), rd.GetDouble(8)));
            }
        }

        long total = 0, invalid = 0;
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(*), SUM(CASE WHEN watts < 0 OR watts > 100000 OR interval_s <= 0 OR interval_s > 3600 THEN 1 ELSE 0 END) FROM readings";
            await using var rd = await cmd.ExecuteReaderAsync(ct);
            if (await rd.ReadAsync(ct))
            {
                total = rd.GetInt64(0);
                invalid = rd.IsDBNull(1) ? 0 : rd.GetInt64(1);
            }
        }
        return new DbStats(series, total, invalid);
    }

    // ---------- Configurações ----------
    public async Task<AppSettings> LoadAsync(CancellationToken ct = default)
    {
        var d = new Dictionary<string, string>();
        await using (var conn = await OpenAsync(ct))
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT key, value FROM settings";
            await using var rd = await cmd.ExecuteReaderAsync(ct);
            while (await rd.ReadAsync(ct)) d[rd.GetString(0)] = rd.GetString(1);
        }

        var def = new AppSettings();
        double Num(string key, double fallback) =>
            d.TryGetValue(key, out var v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var r)
                ? r : fallback;

        DateTime? Date(string key) =>
            d.TryGetValue(key, out var dv)
            && DateTime.TryParseExact(dv, new[] { "o", "yyyy-MM-dd" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
                ? parsed : null;

        IReadOnlyList<PlugConfig> plugs = Array.Empty<PlugConfig>();
        if (d.TryGetValue("plugs_json", out var plugsJson))
        {
            try { plugs = JsonSerializer.Deserialize<List<PlugConfig>>(plugsJson) ?? new List<PlugConfig>(); }
            catch (JsonException) { /* lista corrompida: começa vazia */ }
        }
        else if (d.TryGetValue("plug_type", out var legacyType) && d.TryGetValue("plug_host", out var legacyHost)
                 && !string.IsNullOrWhiteSpace(legacyHost))
        {
            // versão antiga com uma única tomada: vira "Tomada 1" (Id fixo, para o histórico continuar ligado a ela)
            d.TryGetValue("plug_token", out var legacyToken);
            d.TryGetValue("plug_entity", out var legacyEntity);
            plugs = new[] { new PlugConfig("legacy", "Tomada 1", legacyType, legacyHost, legacyToken, legacyEntity) };
        }

        // senhas e tokens ficam criptografados no banco (DPAPI); aqui voltam ao texto para o programa usar
        _secretProblems.Clear();
        var needsMigration = false;
        var opened = new List<PlugConfig>();
        foreach (var plug in plugs)
        {
            var token = plug.Token;
            var entity = plug.Entity;
            var failed = false;
            if (!string.IsNullOrEmpty(token))
            {
                if (!SecretProtector.IsProtected(token)) needsMigration = true;
                else if (SecretProtector.TryUnprotect(token, out var openedToken)) token = openedToken;
                else { token = null; failed = true; }
            }
            if (plug.Type == "tapo" && !string.IsNullOrEmpty(entity)) // na Tapo o e-mail da conta fica em Entity
            {
                if (!SecretProtector.IsProtected(entity)) needsMigration = true;
                else if (SecretProtector.TryUnprotect(entity, out var openedEntity)) entity = openedEntity;
                else { entity = null; failed = true; }
            }
            if (failed) _secretProblems.Add(plug.Name);
            opened.Add(plug with { Token = token, Entity = entity });
        }
        plugs = opened;

        var settings = new AppSettings
        {
            Plugs = plugs,
            TariffRsKwh = Num("tariff_kwh", def.TariffRsKwh),
            FlagSurchargeRsKwh = Num("flag_kwh", def.FlagSurchargeRsKwh),
            IcmsPercent = Num("icms_percent", def.IcmsPercent),
            PisCofinsPercent = Num("piscofins_percent", def.PisCofinsPercent),
            LastReadingDate = Date("last_reading"),
            NextReadingDate = Date("next_reading"),
            // Conta importada (13.22): banco antigo sem as chaves = nenhuma conta importada (nada é mostrado).
            ImportedBillKwh = d.ContainsKey("bill_kwh") ? Num("bill_kwh", 0) : null,
            ImportedBillCycleStart = Date("bill_cycle_start"),
            ImportedBillCycleEnd = Date("bill_cycle_end"),
            CycleStartDay = (int)Num("cycle_start_day", def.CycleStartDay),
            CycleEndDay = (int)Num("cycle_end_day", def.CycleEndDay),
            FixedEfficiencyPercent = Num("efficiency_percent", def.FixedEfficiencyPercent),
            PsuRatedW = d.ContainsKey("psu_rated_w") ? Num("psu_rated_w", 0) : null,
            PsuCertification = d.TryGetValue("psu_cert", out var cert) ? cert : null,
            // Etapa B (modo Notebook): banco antigo sem as chaves cai nos padrões do AppSettings (auto, 85%, tela ligada, bateria fora da conta).
            DeviceMode = d.TryGetValue("device_mode", out var mode) ? mode : def.DeviceMode,
            ChargerRatedW = d.ContainsKey("charger_rated_w") ? Num("charger_rated_w", 0) : null,
            ChargerEfficiencyPercent = Num("charger_eff_percent", def.ChargerEfficiencyPercent),
            ScreenSizeInches = d.ContainsKey("screen_inches") ? Num("screen_inches", 0) : null,
            EstimateScreenByBrightness = !d.TryGetValue("estimate_screen", out var estScreenV) || estScreenV == "1",
            ExcludeBatteryConsumption = !d.TryGetValue("exclude_battery", out var exclBatV) || exclBatV == "1",
            // Etapa C (calibração do resto pela bateria): banco antigo sem as chaves = sem calibração, sem migração.
            RestCalibratedW = d.ContainsKey("rest_calibrated_w") ? Num("rest_calibrated_w", 0) : null,
            RestCalibrationSamples = (int)Num("rest_calibration_samples", 0),
            // Atualizador automático (13.16): banco antigo sem a chave = nunca verificou (verifica na próxima abertura).
            LastUpdateCheck = Date("last_update_check"),
            // Janela de boas-vindas: banco antigo sem a chave = ainda não vista (mostra uma vez, salvo o critério de HasSavedBillingConfig).
            WelcomeSeen = d.TryGetValue("welcome_seen", out var welcomeV) && welcomeV == "1",
            // Tour guiado: banco antigo sem a chave = ainda não visto (mostra uma vez, com o mesmo critério da janela).
            TourSeen = d.TryGetValue("tour_seen", out var tourV) && tourV == "1",
            // Lembrete de fim de ciclo: a próxima leitura dispensada (banco antigo sem a chave = nunca dispensado).
            BillReminderDismissedFor = d.TryGetValue("bill_reminder_dismissed_for", out var dismissedV)
                && DateTime.TryParseExact(dismissedV, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dismissed)
                ? dismissed : null,
            // Monitor estimado (13.8): banco antigo sem as chaves = sem monitor estimado, sem escolha (não pergunta
            // sozinho: a pergunta só aparece ao salvar as tomadas, com 1 tomada medindo o PC).
            EstimatedMonitorWatts = d.ContainsKey("monitor_watts") ? Num("monitor_watts", 0) : null,
            MonitorChoice = d.TryGetValue("monitor_choice", out var monitorChoice) ? monitorChoice : null,
            Theme = d.TryGetValue("theme", out var themeValue) ? themeValue : null,
            // Tamanho da fonte (13.23): banco antigo sem a chave = 100, o padrão do AppSettings.
            FontScalePercent = (int)Num("font_scale", def.FontScalePercent),
            WidgetEnabled = d.TryGetValue("widget_enabled", out var widgetEnabledV) && widgetEnabledV == "1",
            WidgetAlwaysOnTop = d.TryGetValue("widget_topmost", out var widgetTopV) && widgetTopV == "1",
            WidgetOpacity = Num("widget_opacity", def.WidgetOpacity),
            // Gráfico em tempo real (13.20): banco antigo sem a chave = linha, o padrão do AppSettings.
            LiveChartType = d.TryGetValue("live_chart_type", out var liveChartType) ? liveChartType : def.LiveChartType,
            // Janela do dia (13.21): banco antigo sem a chave = barras, o padrão do AppSettings.
            DayChartType = d.TryGetValue("day_chart_type", out var dayChartType) ? dayChartType : def.DayChartType,
            // Cor da linha do tempo real (13.21): banco antigo sem a chave = AccentText, o padrão do AppSettings.
            LiveLineColor = d.TryGetValue("live_line_color", out var liveLineColor) ? liveLineColor : def.LiveLineColor,
            TrayBlink = d.TryGetValue("tray_blink", out var trayBlinkV) && trayBlinkV == "1",
            WidgetLeft = d.ContainsKey("widget_left") ? Num("widget_left", 0) : null,
            WidgetTop = d.ContainsKey("widget_top") ? Num("widget_top", 0) : null,
            ActiveFlag = d.TryGetValue("active_flag", out var activeFlagV) ? activeFlagV : null,
            YellowFlagRsKwh = Num("flag_yellow", def.YellowFlagRsKwh),
            RedFlag1RsKwh = Num("flag_red1", def.RedFlag1RsKwh),
            RedFlag2RsKwh = Num("flag_red2", def.RedFlag2RsKwh),
            RedFlagLevel = (int)Num("flag_red_level", def.RedFlagLevel),
            RateIncludesAll = d.TryGetValue("rate_includes_all", out var rateAllV) && rateAllV == "1",
            CycleHistory = ParseCycles(d)
        };

        // banco de versão antiga com senha em texto puro: grava de novo criptografado e limpa o arquivo do texto antigo
        if (needsMigration && OperatingSystem.IsWindows())
        {
            await SaveAsync(settings, ct);
            await PurgeOldSecretsAsync(ct);
        }
        return settings;
    }

    private static string SerializeCycles(IEnumerable<CycleRange> cycles) =>
        JsonSerializer.Serialize(cycles.Select(c => new[]
        {
            c.Start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            c.EndInclusive.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
        }).ToList());

    private static IReadOnlyList<CycleRange> ParseCycles(Dictionary<string, string> d)
    {
        if (!d.TryGetValue("cycle_history", out var json) || string.IsNullOrWhiteSpace(json)) return Array.Empty<CycleRange>();
        try
        {
            var pairs = JsonSerializer.Deserialize<List<string[]>>(json) ?? new List<string[]>();
            var result = new List<CycleRange>();
            foreach (var pair in pairs)
            {
                if (pair.Length == 2
                    && DateTime.TryParseExact(pair[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)
                    && DateTime.TryParseExact(pair[1], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end))
                    result.Add(new CycleRange(start, end));
            }
            return CycleBook.Normalize(result);
        }
        catch (JsonException)
        {
            return Array.Empty<CycleRange>();
        }
    }

    private static PlugConfig Seal(PlugConfig plug) =>
        plug with { Token = SecretProtector.Protect(plug.Token), Entity = plug.Type == "tapo" ? SecretProtector.Protect(plug.Entity) : plug.Entity };

    /// <summary>VACUUM reescreve o arquivo inteiro e descarta as páginas antigas, onde o texto puro ainda poderia estar.</summary>
    private async Task PurgeOldSecretsAsync(CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "VACUUM";
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task SaveAsync(AppSettings s, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);

        async Task Put(string key, string? value)
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            if (value is null)
            {
                cmd.CommandText = "DELETE FROM settings WHERE key = $k";
            }
            else
            {
                cmd.CommandText = "INSERT OR REPLACE INTO settings (key, value) VALUES ($k, $v)";
                cmd.Parameters.AddWithValue("$v", value);
            }
            cmd.Parameters.AddWithValue("$k", key);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        string Inv(double v) => v.ToString("R", CultureInfo.InvariantCulture);

        await Put("tariff_kwh", Inv(s.TariffRsKwh));
        await Put("flag_kwh", Inv(s.FlagSurchargeRsKwh));
        await Put("icms_percent", Inv(s.IcmsPercent));
        await Put("piscofins_percent", Inv(s.PisCofinsPercent));
        await Put("last_reading", s.LastReadingDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        await Put("next_reading", s.NextReadingDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        await Put("bill_kwh", s.ImportedBillKwh is { } billKwh ? Inv(billKwh) : null);
        await Put("bill_cycle_start", s.ImportedBillCycleStart?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        await Put("bill_cycle_end", s.ImportedBillCycleEnd?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        await Put("cycle_start_day", s.CycleStartDay.ToString(CultureInfo.InvariantCulture));
        await Put("cycle_end_day", s.CycleEndDay.ToString(CultureInfo.InvariantCulture));
        await Put("efficiency_percent", Inv(s.FixedEfficiencyPercent));
        await Put("psu_rated_w", s.PsuRatedW is { } w ? Inv(w) : null);
        await Put("psu_cert", s.PsuCertification);
        await Put("device_mode", s.NormalizedDeviceMode);
        await Put("charger_rated_w", s.ChargerRatedW is { } cw ? Inv(cw) : null);
        await Put("charger_eff_percent", Inv(s.ChargerEfficiencyPercent));
        await Put("screen_inches", s.ScreenSizeInches is { } si ? Inv(si) : null);
        await Put("estimate_screen", s.EstimateScreenByBrightness ? "1" : "0");
        await Put("exclude_battery", s.ExcludeBatteryConsumption ? "1" : "0");
        await Put("rest_calibrated_w", s.RestCalibratedW is { } rc ? Inv(rc) : null);
        await Put("rest_calibration_samples", s.RestCalibrationSamples.ToString(CultureInfo.InvariantCulture));
        await Put("last_update_check", s.LastUpdateCheck?.ToString("o", CultureInfo.InvariantCulture));
        await Put("welcome_seen", s.WelcomeSeen ? "1" : "0");
        await Put("tour_seen", s.TourSeen ? "1" : "0");
        await Put("bill_reminder_dismissed_for", s.BillReminderDismissedFor?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        await Put("monitor_watts", s.EstimatedMonitorWatts is { } monitorW ? Inv(monitorW) : null);
        await Put("monitor_choice", s.MonitorChoice);
        await Put("theme", s.Theme);
        await Put("font_scale", Inv(s.FontScalePercent));
        await Put("plugs_json", JsonSerializer.Serialize(s.Plugs.Select(Seal).ToList()));
        await Put("cycle_history", s.CycleHistory.Count == 0 ? null : SerializeCycles(s.CycleHistory));
        foreach (var legacyKey in new[] { "plug_type", "plug_host", "plug_token", "plug_entity" }) await Put(legacyKey, null);
        await Put("widget_enabled", s.WidgetEnabled ? "1" : "0");
        await Put("widget_topmost", s.WidgetAlwaysOnTop ? "1" : "0");
        await Put("widget_opacity", Inv(s.WidgetOpacity));
        await Put("live_chart_type", s.LiveChartType);
        await Put("day_chart_type", s.DayChartType);
        await Put("live_line_color", s.LiveLineColor);
        await Put("tray_blink", s.TrayBlink ? "1" : "0");
        await Put("widget_left", s.WidgetLeft is { } widgetLeft ? Inv(widgetLeft) : null);
        await Put("widget_top", s.WidgetTop is { } widgetTop ? Inv(widgetTop) : null);
        await Put("active_flag", s.ActiveFlag);
        await Put("flag_yellow", Inv(s.YellowFlagRsKwh));
        await Put("flag_red1", Inv(s.RedFlag1RsKwh));
        await Put("flag_red2", Inv(s.RedFlag2RsKwh));
        await Put("flag_red_level", s.RedFlagLevel.ToString(CultureInfo.InvariantCulture));
        await Put("rate_includes_all", s.RateIncludesAll ? "1" : "0");

        await tx.CommitAsync(ct);
    }

    // ---------- Utilitários ----------
    private async Task<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct);
        return conn;
    }

    private static async Task<List<PowerSample>> ReadSamplesAsync(SqliteCommand cmd, CancellationToken ct)
    {
        var list = new List<PowerSample>();
        await using var rd = await cmd.ExecuteReaderAsync(ct);
        while (await rd.ReadAsync(ct))
        {
            list.Add(new PowerSample(
                DateTimeOffset.FromUnixTimeMilliseconds(rd.GetInt64(0)).ToLocalTime(),
                rd.GetDouble(1), rd.GetDouble(2),
                rd.GetString(3) == "measured" ? PowerOrigin.Measured : PowerOrigin.Estimated,
                rd.GetString(4),
                Dbl(rd, 5), Dbl(rd, 6), Dbl(rd, 7), Dbl(rd, 8), Dbl(rd, 9), Str(rd, 10), Str(rd, 11),
                !rd.IsDBNull(12) && rd.GetInt64(12) != 0, Dbl(rd, 13), Dbl(rd, 14)));
        }
        return list;
    }

    private static double? Dbl(SqliteDataReader rd, int i) => rd.IsDBNull(i) ? null : rd.GetDouble(i);

    private static string? Str(SqliteDataReader rd, int i) => rd.IsDBNull(i) ? null : rd.GetString(i);
}
