using PowerMonitor.Core.Diagnostics;

/// <summary>
/// Autoteste do diagnóstico do computador (Etapa A do modo notebook), sem hardware e sem Windows: nome e tipo do chassi, sugestão de
/// modo, cada linha do diagnóstico em cada situação (notebook na tomada carregando, na bateria, bateria cheia, taxa não informada,
/// desktop sem bateria, CPU e placa de vídeo com sensor ou estimadas) e o texto do relatório.
/// </summary>
internal static class DiagnosticSelfTest
{
    private static ComputerFacts Facts(
        int[]? chassis = null, bool battery = false, bool? ac = null, int? percent = null, double? charge = null, double? discharge = null,
        int? brightness = null, string? cpuSource = "sensor", double? cpuW = 7.8, string? gpuSource = null, double? gpuW = null,
        bool dedicated = false, bool integrated = true, bool board = false, string summary = "Sensores: CPU ok; placa de vídeo ok") =>
        new(chassis ?? Array.Empty<int>(), battery, ac, percent, charge, discharge, brightness, cpuSource, cpuW, gpuSource, gpuW,
            dedicated, integrated, board, summary);

    private static DiagItem Item(IReadOnlyList<DiagItem> items, string name) => items.First(i => i.Name == name);

    public static int Run()
    {
        var failures = 0;
        void Check(string name, bool ok, string? detail = null)
        {
            if (!ok) failures++;
            Console.WriteLine($"{(ok ? "OK" : "FAIL")} {name} {detail ?? string.Empty}".TrimEnd());
        }

        // ---------- chassi ----------
        Check("chassi: nomes dos codigos mais comuns",
            ComputerDiagnostics.ChassisName(new[] { 9 }) == "Notebook" && ComputerDiagnostics.ChassisName(new[] { 10 }) == "Notebook"
            && ComputerDiagnostics.ChassisName(new[] { 3 }) == "Desktop" && ComputerDiagnostics.ChassisName(new[] { 7 }) == "Desktop"
            && ComputerDiagnostics.ChassisName(new[] { 31 }) == "Notebook conversível" && ComputerDiagnostics.ChassisName(new[] { 35 }) == "Mini PC"
            && ComputerDiagnostics.ChassisName(new[] { 13 }) == "Tudo-em-um");
        Check("chassi: sem informacao ou codigo desconhecido",
            ComputerDiagnostics.ChassisName(Array.Empty<int>()) == "Não informado" && ComputerDiagnostics.ChassisName(new[] { 2 }) == "Tipo 2");
        Check("chassi portatil: notebook, conversivel e tablet sim; desktop, mini PC e tudo-em-um nao",
            ComputerDiagnostics.IsPortable(new[] { 9 }) && ComputerDiagnostics.IsPortable(new[] { 14 }) && ComputerDiagnostics.IsPortable(new[] { 31 })
            && ComputerDiagnostics.IsPortable(new[] { 30 }) && !ComputerDiagnostics.IsPortable(new[] { 3 })
            && !ComputerDiagnostics.IsPortable(new[] { 35 }) && !ComputerDiagnostics.IsPortable(new[] { 13 }));
        Check("sugestao de modo: portatil sugere Notebook; desktop com nobreak (bateria) nao; sem chassi vale a bateria",
            ComputerDiagnostics.SuggestNotebook(Facts(chassis: new[] { 10 }))
            && !ComputerDiagnostics.SuggestNotebook(Facts(chassis: new[] { 3 }, battery: true))
            && ComputerDiagnostics.SuggestNotebook(Facts(battery: true))
            && !ComputerDiagnostics.SuggestNotebook(Facts()));

        // ---------- notebook na tomada, carregando ----------
        var nb = ComputerDiagnostics.Build(Facts(chassis: new[] { 10 }, battery: true, ac: true, percent: 82, charge: 9.4, brightness: 60));
        Check("notebook: as 9 linhas, na ordem",
            nb.Select(i => i.Name).SequenceEqual(new[]
            {
                "Tipo de computador (chassi)", "Potência da CPU", "Placa de vídeo integrada", "Placa de vídeo dedicada", "Bateria: tomada ou bateria",
                "Bateria: nível e taxa de carga", "Brilho da tela", "Ventoinhas e tensões da placa-mãe", "Sensores liberados pela sonda"
            }), string.Join(" | ", nb.Select(i => i.Name)));
        Check("chassi no diagnostico: valor e sugestao",
            Item(nb, "Tipo de computador (chassi)") is { Status: DiagStatus.Available, Value: "Notebook", Note: "Sugestão: modo Notebook" }
            && Item(ComputerDiagnostics.Build(Facts(chassis: new[] { 3 }, battery: true)), "Tipo de computador (chassi)").Note == "Sugestão: modo Desktop"
            && Item(ComputerDiagnostics.Build(Facts()), "Tipo de computador (chassi)").Status == DiagStatus.Partial);
        Check("bateria na tomada e carregando: estado, nivel e taxa em watts com virgula",
            Item(nb, "Bateria: tomada ou bateria") is { Status: DiagStatus.Available, Value: "Na tomada" }
            && Item(nb, "Bateria: nível e taxa de carga") is { Status: DiagStatus.Available, Value: "82%, carregando a 9,4 W" });
        Check("brilho: com valor fica disponivel; sem valor e indisponivel (desktop ou monitor externo)",
            Item(nb, "Brilho da tela") is { Status: DiagStatus.Available, Value: "60%" }
            && Item(ComputerDiagnostics.Build(Facts()), "Brilho da tela").Status == DiagStatus.Unavailable);

        // ---------- bateria em outras situacoes ----------
        var onBat = ComputerDiagnostics.Build(Facts(chassis: new[] { 10 }, battery: true, ac: false, percent: 55, discharge: 11.2));
        Check("na bateria: estado e quanto o notebook esta puxando",
            Item(onBat, "Bateria: tomada ou bateria").Value == "Na bateria"
            && Item(onBat, "Bateria: nível e taxa de carga") is { Status: DiagStatus.Available, Value: "55%, descarregando a 11,2 W" });
        var full = ComputerDiagnostics.Build(Facts(chassis: new[] { 10 }, battery: true, ac: true, percent: 100, charge: 0));
        Check("na tomada com a bateria cheia: carregada, sem taxa", Item(full, "Bateria: nível e taxa de carga") is { Status: DiagStatus.Available, Value: "100%, carregada" });
        var noRateAc = ComputerDiagnostics.Build(Facts(chassis: new[] { 10 }, battery: true, ac: true, percent: 40));
        var noRateBat = ComputerDiagnostics.Build(Facts(chassis: new[] { 10 }, battery: true, ac: false, percent: 40));
        Check("taxa de carga ou descarga nao informada: fica parcial, nao some",
            Item(noRateAc, "Bateria: nível e taxa de carga").Status == DiagStatus.Partial && Item(noRateBat, "Bateria: nível e taxa de carga").Status == DiagStatus.Partial
            && Item(noRateAc, "Bateria: nível e taxa de carga").Value.Contains("40%"));
        var unknownAc = ComputerDiagnostics.Build(Facts(chassis: new[] { 10 }, battery: true, ac: null, percent: 70));
        Check("tomada ou bateria nao informado: parcial", Item(unknownAc, "Bateria: tomada ou bateria") is { Status: DiagStatus.Partial, Value: "Não informado" });

        // ---------- desktop sem bateria ----------
        var desk = ComputerDiagnostics.Build(Facts(chassis: new[] { 3 }, dedicated: true, gpuSource: "sensor", gpuW: 31.4, board: true));
        Check("desktop: 8 linhas, com uma so linha de bateria (nao encontrada)",
            desk.Count == 8 && Item(desk, "Bateria") is { Status: DiagStatus.Unavailable, Value: "Não encontrada" }
            && !desk.Any(i => i.Name.StartsWith("Bateria:")));
        Check("placa-mae: sensores liberados ficam disponiveis; sem sensores, indisponivel",
            Item(desk, "Ventoinhas e tensões da placa-mãe").Status == DiagStatus.Available
            && Item(nb, "Ventoinhas e tensões da placa-mãe").Status == DiagStatus.Unavailable);

        // ---------- CPU e placa de video ----------
        Check("CPU: sensor disponivel, estimada parcial, sem leitura indisponivel",
            Item(nb, "Potência da CPU") is { Status: DiagStatus.Available, Value: "7,8 W" }
            && Item(ComputerDiagnostics.Build(Facts(cpuSource: "estimado (uso x TDP)", cpuW: 22.5)), "Potência da CPU") is { Status: DiagStatus.Partial, Value: "22,5 W (estimada)" }
            && Item(ComputerDiagnostics.Build(Facts(cpuSource: null, cpuW: null)), "Potência da CPU").Status == DiagStatus.Unavailable);
        Check("placa de video dedicada: sensor e nvidia-smi disponiveis, estimada parcial, sem sensor indisponivel, sem placa nao encontrada",
            Item(desk, "Placa de vídeo dedicada") is { Status: DiagStatus.Available, Value: "31,4 W" }
            && Item(ComputerDiagnostics.Build(Facts(dedicated: true, gpuSource: "nvidia-smi", gpuW: 12)), "Placa de vídeo dedicada").Note == "Lida pelo nvidia-smi"
            && Item(ComputerDiagnostics.Build(Facts(dedicated: true, gpuSource: "estimado (sem sensor)", gpuW: 10)), "Placa de vídeo dedicada").Status == DiagStatus.Partial
            && Item(ComputerDiagnostics.Build(Facts(dedicated: true, gpuSource: "indisponível", gpuW: 0)), "Placa de vídeo dedicada").Status == DiagStatus.Unavailable
            && Item(ComputerDiagnostics.Build(Facts(dedicated: true, gpuSource: null, gpuW: null)), "Placa de vídeo dedicada").Status == DiagStatus.Unavailable
            && Item(nb, "Placa de vídeo dedicada") is { Status: DiagStatus.Unavailable, Value: "Não encontrada" });
        Check("placa de video integrada: incluida na potencia da CPU quando existe",
            Item(nb, "Placa de vídeo integrada").Status == DiagStatus.Available
            && Item(ComputerDiagnostics.Build(Facts(integrated: false)), "Placa de vídeo integrada").Status == DiagStatus.Unavailable);

        // ---------- relatorio em texto ----------
        var text = ComputerDiagnostics.ToText("NOTE-TESTE", new DateTime(2026, 11, 28, 9, 5, 7), nb);
        var lines = text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None).Where(l => l.Length > 0).ToList();
        Check("relatorio: cabecalho com data e nome do computador, uma linha por leitura, com estado e observacao",
            lines[0].StartsWith("DIAGNOSTICO DO COMPUTADOR") && lines[1] == "Gerado em 28/11/2026 09:05:07" && lines[2] == "Computador: NOTE-TESTE"
            && lines.Count == 3 + nb.Count && text.Contains("Disponivel  Potência da CPU: 7,8 W (Lida do sensor do processador)")
            && text.Contains("Indisponivel  Placa de vídeo dedicada: Não encontrada"), $"{lines.Count} linhas");
        Check("relatorio: os tres estados aparecem escritos",
            ComputerDiagnostics.StatusLabel(DiagStatus.Available) == "Disponivel" && ComputerDiagnostics.StatusLabel(DiagStatus.Partial) == "Parcial"
            && ComputerDiagnostics.StatusLabel(DiagStatus.Unavailable) == "Indisponivel");

        Console.WriteLine(failures == 0 ? "RESULTADO: TUDO OK" : $"RESULTADO: {failures} falha(s)");
        return failures == 0 ? 0 : 1;
    }
}
