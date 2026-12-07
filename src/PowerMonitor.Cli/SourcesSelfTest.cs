using System.Text.Json;
using Microsoft.Data.Sqlite;
using PowerMonitor.Core.Billing;
using PowerMonitor.Core.Collection;
using PowerMonitor.Core.Models;
using PowerMonitor.Core.Plugs;
using PowerMonitor.Core.Settings;
using PowerMonitor.Data;

/// <summary>
/// Autoteste das fontes do painel (sem hardware e sem internet): os campos "fixada" e "oculta" da tomada (inclusive em cadastro
/// antigo e no banco), a situação do dia (estimado, medido ou híbrido), quais abas aparecem, qual visão fica selecionada quando
/// uma aba some, o filtro dos dados de cada visão e a ordem dos botões de tomada.
/// </summary>
internal static class SourcesSelfTest
{
    private static PowerSample Sample(double watts, double seconds, PowerOrigin origin, string? plugId = null, string? plugName = null) =>
        new(new DateTimeOffset(DateTime.Now), watts, seconds, origin, "teste", TariffRsKwh: 2.0, PlugId: plugId, PlugName: plugName);

    private static bool Near(double a, double b) => Math.Abs(a - b) < 1e-9;

    public static async Task<int> RunAsync()
    {
        var failures = 0;
        void Check(string name, bool ok, string? detail = null)
        {
            if (!ok) failures++;
            Console.WriteLine($"{(ok ? "OK" : "FAIL")} {name} {detail ?? string.Empty}".TrimEnd());
        }

        var dir = Path.Combine(Path.GetTempPath(), "powermonitor-sources-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);

        try
        {
            // ---------- campos novos da tomada ----------
            var fresh = PlugConfig.Create("Monitor", "shelly", "10.0.0.2", role: PlugRoles.Other);
            Check("tomada nova nasce nao fixada e nao oculta", !fresh.Pinned && !fresh.Hidden);

            var legacyJson = "[{\"Id\":\"abc\",\"Name\":\"Antiga\",\"Type\":\"shelly\",\"Host\":\"192.168.0.9\",\"Role\":\"other\"}]";
            var legacy = JsonSerializer.Deserialize<List<PlugConfig>>(legacyJson);
            Check("cadastro antigo (sem os campos novos) abre como nao fixada e nao oculta, mantendo a funcao",
                legacy is { Count: 1 } && !legacy[0].Pinned && !legacy[0].Hidden && legacy[0].Role == PlugRoles.Other);

            var flagged = fresh with { Pinned = true, Hidden = true };
            var roundTrip = JsonSerializer.Deserialize<List<PlugConfig>>(JsonSerializer.Serialize(new List<PlugConfig> { flagged }));
            Check("fixada e oculta sobrevivem a gravar e ler em JSON",
                roundTrip is { Count: 1 } && roundTrip[0].Pinned && roundTrip[0].Hidden && roundTrip[0].Name == "Monitor");

            var renamed = flagged with { Name = "Monitor da sala" };
            Check("renomear a tomada mantem fixada e oculta", renamed.Pinned && renamed.Hidden && renamed.Id == flagged.Id);

            var repo = new SqlitePowerRepository(Path.Combine(dir, "config.db"));
            await repo.InitializeAsync();
            var tapo = PlugConfig.Create("Geladeira", "tapo", "192.168.0.9", "senha", "conta@exemplo.com", PlugRoles.Other) with { Pinned = true };
            await repo.SaveAsync(new AppSettings { Plugs = new List<PlugConfig> { tapo, fresh with { Hidden = true } } });
            var loaded = await repo.LoadAsync();
            var loadedTapo = loaded.Plugs.FirstOrDefault(p => p.Id == tapo.Id);
            var loadedMonitor = loaded.Plugs.FirstOrDefault(p => p.Id == fresh.Id);
            Check("no banco: fixada e oculta voltam como foram gravadas, e a senha da Tapo continua abrindo",
                loadedTapo is { Pinned: true, Hidden: false, Token: "senha" } && loadedMonitor is { Pinned: false, Hidden: true });

            // ---------- situação do dia ----------
            var pcPlug = PlugConfig.Create("Computador", "shelly", "10.0.0.1");
            var fridge = PlugConfig.Create("Geladeira", "shelly", "10.0.0.3", role: PlugRoles.Other);
            var tv = PlugConfig.Create("TV da sala", "shelly", "10.0.0.4", role: PlugRoles.Other);
            var washer = PlugConfig.Create("Maquina de lavar", "shelly", "10.0.0.5", role: PlugRoles.Other);

            var none = Array.Empty<PlugStatus>();
            var fridgeOnline = new List<PlugStatus> { new PlugStatus(fridge, 88.0, true) };
            var fridgeOffline = new List<PlugStatus> { new PlugStatus(fridge, null, false) };
            var pcAnswering = new List<PlugStatus> { new PlugStatus(pcPlug, 211.4, true), new PlugStatus(fridge, 88.0, true) };

            Check("sem tomadas: so estimado", SourceViews.ModeOf(PowerOrigin.Estimated, none) == SourceMode.Estimated);
            Check("PC estimado e outro aparelho medido respondendo: hibrido", SourceViews.ModeOf(PowerOrigin.Estimated, fridgeOnline) == SourceMode.Hybrid);
            Check("PC estimado e a tomada do outro aparelho sem resposta: so estimado", SourceViews.ModeOf(PowerOrigin.Estimated, fridgeOffline) == SourceMode.Estimated);
            Check("PC numa tomada que responde: so medido", SourceViews.ModeOf(PowerOrigin.Measured, pcAnswering) == SourceMode.Measured);

            // ---------- abas que aparecem ----------
            var layoutNone = SourceViews.LayoutOf(PowerOrigin.Estimated, none, new List<PlugConfig>());
            Check("sem tomadas: abas Geral e Estimado, sem Medido",
                layoutNone is { Mode: SourceMode.Estimated, ShowEstimatedTab: true, ShowMeasuredTab: false });

            var layoutHybrid = SourceViews.LayoutOf(PowerOrigin.Estimated, fridgeOnline, new List<PlugConfig> { fridge });
            Check("PC estimado com outro aparelho medido: Geral, Estimado e Medido, selo hibrido",
                layoutHybrid is { Mode: SourceMode.Hybrid, ShowEstimatedTab: true, ShowMeasuredTab: true });

            var layoutMeasured = SourceViews.LayoutOf(PowerOrigin.Measured, pcAnswering, new List<PlugConfig> { pcPlug, fridge });
            Check("tudo medido: so Geral e Medido (o Estimado some)",
                layoutMeasured is { Mode: SourceMode.Measured, ShowEstimatedTab: false, ShowMeasuredTab: true });

            var layoutAllHidden = SourceViews.LayoutOf(PowerOrigin.Measured, pcAnswering, new List<PlugConfig> { pcPlug with { Hidden = true }, fridge with { Hidden = true } });
            Check("todas as tomadas ocultas: a aba Medido some", !layoutAllHidden.ShowMeasuredTab);

            var layoutDown = SourceViews.LayoutOf(PowerOrigin.Estimated, fridgeOffline, new List<PlugConfig> { pcPlug, fridge });
            Check("tomada do PC caiu: o Estimado volta (e a aba Medido continua)", layoutDown is { ShowEstimatedTab: true, ShowMeasuredTab: true });

            // ---------- qual visão fica selecionada quando as abas mudam ----------
            var configured = new List<PlugConfig> { pcPlug, fridge, tv with { Hidden = true } };
            Check("Geral continua Geral e vazio vira Geral",
                SourceViews.ResolveSelection(SourceViews.General, layoutMeasured, configured) == SourceViews.General
                && SourceViews.ResolveSelection(null, layoutMeasured, configured) == SourceViews.General);
            Check("Estimado selecionado e a aba sumiu: volta para o Geral",
                SourceViews.ResolveSelection(SourceViews.Estimated, layoutMeasured, configured) == SourceViews.General);
            Check("Estimado selecionado e a aba continua: fica no Estimado",
                SourceViews.ResolveSelection(SourceViews.Estimated, layoutHybrid, configured) == SourceViews.Estimated);
            Check("Medido selecionado sem nenhuma tomada visivel: volta para o Geral",
                SourceViews.ResolveSelection(SourceViews.Measured, layoutAllHidden, configured) == SourceViews.General);
            Check("tomada visivel selecionada: fica nela",
                SourceViews.ResolveSelection(fridge.Id, layoutMeasured, configured) == fridge.Id);
            Check("tomada que foi ocultada: cai em Medido",
                SourceViews.ResolveSelection(tv.Id, layoutMeasured, configured) == SourceViews.Measured);
            Check("tomada que foi removida: volta para o Geral",
                SourceViews.ResolveSelection(washer.Id, layoutMeasured, configured) == SourceViews.General);

            // ---------- selo de cada visao ----------
            Check("selo: Geral segue a situacao do dia (estimado, medido, hibrido)",
                SourceViews.BadgeFor(SourceViews.General, SourceMode.Estimated) == SourceMode.Estimated
                && SourceViews.BadgeFor(SourceViews.General, SourceMode.Measured) == SourceMode.Measured
                && SourceViews.BadgeFor(SourceViews.General, SourceMode.Hybrid) == SourceMode.Hybrid);
            Check("selo: Estimado e sempre estimado; Medido e cada tomada sao sempre medido, mesmo num dia hibrido",
                SourceViews.BadgeFor(SourceViews.Estimated, SourceMode.Hybrid) == SourceMode.Estimated
                && SourceViews.BadgeFor(SourceViews.Measured, SourceMode.Hybrid) == SourceMode.Measured
                && SourceViews.BadgeFor(fridge.Id, SourceMode.Hybrid) == SourceMode.Measured);

            // ---------- filtro dos dados de cada visao ----------
            // PC estimado 50 W por 1 h = 0,05 kWh; Geladeira 100 W por 1 h = 0,10; TV 20 W por 30 min = 0,01;
            // recuperado da Geladeira 30 W por 1 h = 0,03; tomada ja removida 10 W por 1 h = 0,01. Total 0,20.
            var rows = new List<PowerSample>
            {
                Sample(50, 3600, PowerOrigin.Estimated),
                Sample(100, 3600, PowerOrigin.Measured, fridge.Id, fridge.Name),
                Sample(20, 1800, PowerOrigin.Measured, tv.Id, tv.Name),
                Sample(30, 3600, PowerOrigin.Measured, fridge.Id, fridge.Name) with { Source = PlugHistoryImporter.SourceName },
                Sample(10, 3600, PowerOrigin.Measured, "removida", "Tomada antiga")
            };

            var general = SourceViews.Filter(rows, SourceViews.General);
            var estimated = SourceViews.Filter(rows, SourceViews.Estimated);
            var measured = SourceViews.Filter(rows, SourceViews.Measured);
            var fridgeRows = SourceViews.Filter(rows, fridge.Id);
            var tvRows = SourceViews.Filter(rows, tv.Id);

            var kGeneral = UsageCalculator.Totals(general, 2.0).TotalKwh;
            var kEstimated = UsageCalculator.Totals(estimated, 2.0).TotalKwh;
            var kMeasured = UsageCalculator.Totals(measured, 2.0).TotalKwh;
            var kFridge = UsageCalculator.Totals(fridgeRows, 2.0).TotalKwh;
            var kTv = UsageCalculator.Totals(tvRows, 2.0).TotalKwh;

            Check("Geral traz todos os registros (0,20 kWh)", general.Count == 5 && Near(kGeneral, 0.20), kGeneral.ToString("0.000"));
            Check("Estimado traz so o PC estimado (0,05 kWh)", estimated.Count == 1 && Near(kEstimated, 0.05), kEstimated.ToString("0.000"));
            Check("Medido traz as tomadas, com o recuperado e a tomada removida (0,15 kWh)", measured.Count == 4 && Near(kMeasured, 0.15), kMeasured.ToString("0.000"));
            Check("Estimado + Medido = Geral, sem sobrar nem contar em dobro", Near(kEstimated + kMeasured, kGeneral));
            Check("visao de uma tomada traz so os registros dela, com o recuperado (Geladeira 0,13; TV 0,01)",
                fridgeRows.Count == 2 && Near(kFridge, 0.13) && tvRows.Count == 1 && Near(kTv, 0.01), $"{kFridge:0.000} e {kTv:0.000}");
            Check("tomada sem registros: visao vazia", SourceViews.Filter(rows, washer.Id).Count == 0);

            // ---------- ordem e quantidade dos botoes de tomada ----------
            var p1 = PlugConfig.Create("Um", "shelly", "10.0.0.11");
            var p2 = PlugConfig.Create("Dois", "shelly", "10.0.0.12") with { Pinned = true };
            var p3 = PlugConfig.Create("Tres", "shelly", "10.0.0.13") with { Pinned = true, Hidden = true };
            var p4 = PlugConfig.Create("Quatro", "shelly", "10.0.0.14");
            var p5 = PlugConfig.Create("Cinco", "shelly", "10.0.0.15") with { Pinned = true };
            var many = new List<PlugConfig> { p1, p2, p3, p4, p5 };

            var order = SourceViews.ChipOrder(many).Select(p => p.Name).ToList();
            Check("botoes: fixadas primeiro, depois as outras, cada grupo na ordem do cadastro, ocultas de fora",
                string.Join(",", order) == "Dois,Cinco,Um,Quatro", string.Join(",", order));
            var hiddenNames = SourceViews.HiddenPlugs(many).Select(p => p.Name).ToList();
            Check("a lista de ocultas traz so a oculta", hiddenNames.Count == 1 && hiddenNames[0] == "Tres");
            Check("botao Todas aparece com duas ou mais tomadas visiveis", SourceViews.ShowAllChip(many));
            Check("botao Todas nao aparece com uma tomada visivel (mesmo com outra oculta) nem com nenhuma",
                !SourceViews.ShowAllChip(new List<PlugConfig> { p1 })
                && !SourceViews.ShowAllChip(new List<PlugConfig> { p1, p3 })
                && !SourceViews.ShowAllChip(new List<PlugConfig>()));

            // ---------- 10 tomadas ----------
            var ten = Enumerable.Range(1, 10)
                .Select(i => PlugConfig.Create($"Tomada {i}", "shelly", $"10.0.1.{i}", role: PlugRoles.Other) with { Pinned = i % 4 == 0 })
                .ToList();
            var tenOrder = SourceViews.ChipOrder(ten).Select(p => p.Name).ToList();
            Check("com 10 tomadas: as 2 fixadas vem primeiro e nenhuma se perde",
                tenOrder.Count == 10 && tenOrder[0] == "Tomada 4" && tenOrder[1] == "Tomada 8" && tenOrder.Distinct().Count() == 10, string.Join(",", tenOrder.Take(3)));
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
