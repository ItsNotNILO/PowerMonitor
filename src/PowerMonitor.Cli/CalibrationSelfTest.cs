using PowerMonitor.Core.Diagnostics;
using PowerMonitor.Core.Estimation;
using PowerMonitor.Data;

/// <summary>
/// Autoteste da calibração do resto pela bateria (Fase 3, Etapa C), sem hardware e sem Windows: amostra válida
/// e cada tipo de inválida (sem descarga, CPU por TDP, GPU estimada ou sem sensor, sem brilho, descarga instável,
/// resto real negativo — o caso NOTEBOOK-TESTE — e resto zero), mediana robusta a picos, aplicação só com 20 amostras,
/// clamp de ±50% nos dois sentidos, piso que nunca zera, reset, base persistida, Changed, resto efetivo (só no
/// Notebook) e persistência no banco.
/// </summary>
internal static class CalibrationSelfTest
{
    private static readonly DateTime T0 = new(2026, 12, 4, 10, 0, 0);

    private const double Cpu = 50;    // CPU lida do sensor
    private const double Gpu = 20;    // GPU lida do sensor
    private const double Screen = 9;  // tela de 15,6" a 100% de brilho
    private const double RestEstimated = 20;

    private static double Discharge(double restReal) => Cpu + Gpu + Screen + restReal;

    // Alimenta o coletor com `count` amostras válidas de resto_real igual: a primeira, em t0, abre a corrida
    // estável e é descartada (menos de 60 s); a partir de t0+60 s cada amostra é aceita. Devolve quantas entraram.
    private static int FeedValid(RestCalibration cal, int count, double restReal, double cpu = Cpu, double gpu = Gpu, string gpuSrc = "sensor", DateTime? start = null)
    {
        var t = start ?? T0;
        var discharge = cpu + gpu + Screen + restReal;
        cal.Observe(t, discharge, cpu, "sensor", gpu, gpuSrc, Screen, true, RestEstimated);
        var accepted = 0;
        for (var i = 0; i < count; i++)
            if (cal.Observe(t.AddSeconds(60 + i), discharge, cpu, "sensor", gpu, gpuSrc, Screen, true, RestEstimated))
                accepted++;
        return accepted;
    }

    // Série com resto_real diferente por amostra (a descarga varia junto; tem de ficar dentro de ±10% da referência).
    private static int FeedSeries(RestCalibration cal, double[] restReals)
    {
        var t = T0;
        cal.Observe(t, Discharge(restReals[0]), Cpu, "sensor", Gpu, "sensor", Screen, true, RestEstimated);
        var accepted = 0;
        for (var i = 0; i < restReals.Length; i++)
            if (cal.Observe(t.AddSeconds(60 + i), Discharge(restReals[i]), Cpu, "sensor", Gpu, "sensor", Screen, true, RestEstimated))
                accepted++;
        return accepted;
    }

    // Estabiliza a descarga (corrida de 60 s) e testa uma variante inválida: devolve true se ela for descartada
    // sem entrar na lista — a rejeição é pelo motivo testado, não pela instabilidade.
    private static bool RejectedAfterStable(double discharge, double cpu, string cpuSrc, double gpu, string gpuSrc, double screen, bool brightnessKnown)
    {
        var cal = new RestCalibration();
        cal.Observe(T0, discharge, cpu, cpuSrc, gpu, gpuSrc, screen, brightnessKnown, RestEstimated);
        var ok = cal.Observe(T0.AddSeconds(60), discharge, cpu, cpuSrc, gpu, gpuSrc, screen, brightnessKnown, RestEstimated);
        return !ok && cal.ValidSamples == 0;
    }

    private static bool Near(double a, double b, double tol = 0.001) => Math.Abs(a - b) <= tol;

    public static int Run()
    {
        var failures = 0;
        void Check(string name, bool ok, string? detail = null)
        {
            if (!ok) failures++;
            Console.WriteLine($"{(ok ? "OK" : "FAIL")} {name} {detail ?? string.Empty}".TrimEnd());
        }

        // ---------- coleta de amostra válida ----------
        var one = new RestCalibration();
        var smi = new RestCalibration();
        Check("coleta: amostra válida na bateria (CPU e GPU por sensor, brilho, descarga estável por 60 s) é aceita",
            FeedValid(one, 1, 20) == 1 && one.ValidSamples == 1 && one.TotalSamples == 1
            && !one.HasCalibration && one.CalibratedRestW(RestEstimated) is null
            && FeedValid(smi, 1, 20, gpuSrc: "nvidia-smi") == 1,
            "1 amostra em memória, sem calibrado ainda (falta 19)");

        // ---------- rejeição de cada tipo de inválida ----------
        Check("rejeição: sem descarga (0 W ou negativa) é descartada",
            RejectedAfterStable(0, Cpu, "sensor", Gpu, "sensor", Screen, true)
            && RejectedAfterStable(-5, Cpu, "sensor", Gpu, "sensor", Screen, true));
        Check("rejeição: CPU estimada por uso x TDP é descartada (só vale sensor)",
            RejectedAfterStable(Discharge(20), Cpu, "estimado (uso x TDP)", Gpu, "sensor", Screen, true)
            && RejectedAfterStable(Discharge(20), Cpu, "estimado (uso x TDP, via Windows)", Gpu, "sensor", Screen, true));
        Check("rejeição: GPU estimada (sem sensor) ou indisponível é descartada",
            RejectedAfterStable(Discharge(20), Cpu, "sensor", Gpu, "estimado (GPU sem sensor)", Screen, true)
            && RejectedAfterStable(Discharge(20), Cpu, "sensor", Gpu, "indisponível", Screen, true));
        var noGpu = new RestCalibration();
        Check("sem GPU: 0 W é aceita; 'sem GPU' com watts é descartada",
            FeedValid(noGpu, 1, 20, gpu: 0, gpuSrc: "sem GPU") == 1
            && RejectedAfterStable(84, Cpu, "sensor", 5, "sem GPU", Screen, true),
            "84 = 50 + 5 + 9 + 20, com 5 W de uma GPU que não existe");
        Check("rejeição: sem brilho informado (ou sem estimar a tela pelo brilho) é descartada",
            RejectedAfterStable(Discharge(20), Cpu, "sensor", Gpu, "sensor", Screen, false));

        // ---------- descarga instável ----------
        var unstable = new RestCalibration();
        var d = Discharge(20); // 99 W
        var u0 = unstable.Observe(T0, d, Cpu, "sensor", Gpu, "sensor", Screen, true, RestEstimated);
        var u1 = unstable.Observe(T0.AddSeconds(30), d, Cpu, "sensor", Gpu, "sensor", Screen, true, RestEstimated);
        var u2 = unstable.Observe(T0.AddSeconds(61), d, Cpu, "sensor", Gpu, "sensor", Screen, true, RestEstimated);
        var dHigh = Discharge(40); // 119 W, +20%: reinicia a corrida estável
        var u3 = unstable.Observe(T0.AddSeconds(70), dHigh, Cpu, "sensor", Gpu, "sensor", Screen, true, RestEstimated);
        var u4 = unstable.Observe(T0.AddSeconds(75), dHigh, Cpu, "sensor", Gpu, "sensor", Screen, true, RestEstimated);
        var u5 = unstable.Observe(T0.AddSeconds(131), dHigh, Cpu, "sensor", Gpu, "sensor", Screen, true, RestEstimated);
        Check("rejeição: descarga instável é descartada (menos de 60 s; salto de +20% reinicia a corrida)",
            !u0 && !u1 && u2 && !u3 && !u4 && u5 && unstable.ValidSamples == 2,
            "aceitas: a de 61 s (resto 20 W) e a de 131 s (resto 40 W, 61 s após o salto)");

        // ---------- caso real: NOTEBOOK-TESTE (diagnóstico de 04/12/2026, 16:16:40) ----------
        // Na bateria, descarregando a 45,5 W; brilho 100%; CPU 39,2 W estimada (sem sensor, por uso x TDP);
        // sem GPU. Resto real = 45,5 − 39,2 − 0 − 9 = −2,7 W: rejeitado duas vezes (CPU por TDP e resto negativo).
        Check("NOTEBOOK-TESTE: resto real -2,7 W é descartado (45,5 - 39,2 - 0 - 9); com CPU por TDP, rejeitado duas vezes",
            Near(NotebookPowerCalculator.RealRestWatts(45.5, 39.2, 0, 9), -2.7)
            && RejectedAfterStable(45.5, 39.2, "sensor", 0, "sem GPU", 9, true)
            && RejectedAfterStable(45.5, 39.2, "estimado (uso x TDP)", 0, "sem GPU", 9, true),
            "nem com CPU por sensor o resto negativo entra");
        Check("rejeição: resto zero (descarga = CPU + GPU + tela) é descartado",
            RejectedAfterStable(79, Cpu, "sensor", Gpu, "sensor", Screen, true),
            "79 = 50 + 20 + 9, sobra 0 W para o resto");

        // ---------- mediana, aplicação e clamp ----------
        var spike = new RestCalibration();
        var series = new double[20];
        for (var i = 0; i < 19; i++) series[i] = 20;
        series[19] = 29; // pico alto, mas dentro dos ±10% da descarga de referência (108 W contra 99 W)
        Check("mediana com picos: um pico alto (29 W) não puxa a mediana (20 W); a média seria 20,45 W",
            FeedSeries(spike, series) == 20 && Near(spike.CalibratedRestW(RestEstimated)!.Value, 20)
            && Near(series.Average(), 20.45));
        var nineteen = new RestCalibration();
        Check("menos de 20 amostras: 19 válidas não aplicam calibração",
            FeedValid(nineteen, 19, 18) == 19 && nineteen.ValidSamples == 19 && !nineteen.HasCalibration
            && nineteen.CalibratedRestW(RestEstimated) is null);
        var twenty = new RestCalibration();
        Check("com 20 amostras: a mediana vira o resto calibrado",
            FeedValid(twenty, 20, 18) == 20 && twenty.HasCalibration
            && Near(twenty.CalibratedRestW(RestEstimated)!.Value, 18));
        var high = new RestCalibration();
        Check("clamp para cima: mediana muito acima (40 W) vira 1,5x o resto estimado (30 W)",
            FeedValid(high, 20, 40) == 20 && Near(high.CalibratedRestW(RestEstimated)!.Value, 30));
        var low = new RestCalibration();
        Check("clamp para baixo: mediana muito abaixo (2 W) vira 0,5x o resto estimado (10 W)",
            FeedValid(low, 20, 2) == 20 && Near(low.CalibratedRestW(RestEstimated)!.Value, 10));
        var tiny = new RestCalibration();
        Check("nunca zerar/negativar: mediana minúscula positiva (0,5 W) fica no piso de 0,5x (10 W)",
            FeedValid(tiny, 20, 0.5) == 20 && Near(tiny.CalibratedRestW(RestEstimated)!.Value, 10));

        // ---------- reset, base persistida e Changed ----------
        twenty.Reset();
        Check("reset: limpa o valor calibrado, as amostras em memória e o contador",
            twenty.ValidSamples == 0 && twenty.TotalSamples == 0 && !twenty.HasCalibration
            && twenty.CalibratedRestW(RestEstimated) is null && !twenty.Changed);
        var based = new RestCalibration();
        based.InitializePersisted(7);
        Check("base persistida: TotalSamples soma a base guardada com as amostras em memória (7 + 1 = 8)",
            FeedValid(based, 1, 20) == 1 && based.ValidSamples == 1 && based.TotalSamples == 8 && based.Changed,
            "há 1 amostra nova para guardar");
        var changed = new RestCalibration();
        var c0 = !changed.Changed;
        changed.InitializePersisted(7, 15.0);
        var c1 = !changed.Changed && Near(changed.CurrentCalibratedW!.Value, 15.0);
        FeedValid(changed, 1, 20);
        var c2 = changed.Changed;
        changed.MarkSaved();
        var c3 = !changed.Changed;
        Check("Changed: false no início e depois de guardar; true quando há amostras novas",
            c0 && c1 && c2 && c3, "novo → base 7/15,0 (vale após reiniciar) → +1 amostra → MarkSaved");

        // ---------- resto efetivo e diagnóstico ----------
        Check("desktop: o resto calibrado só vale no modo Notebook (no Desktop continua o estimado)",
            Near(RestCalibration.EffectiveRestW(true, 20, 15.4), 15.4)
            && Near(RestCalibration.EffectiveRestW(false, 20, 15.4), 20)
            && Near(RestCalibration.EffectiveRestW(true, 20, null), 20));
        var diagFacts = new ComputerFacts(new[] { 10 }, true, false, 55, null, 45.5, 100, "sensor", 21.1, null, null, false, false, true, "Sensores: CPU ok; placa de vídeo ok");
        var diagWithout = ComputerDiagnostics.Build(diagFacts);
        var diagWith = ComputerDiagnostics.Build(diagFacts, "resto estimado 20,0 W → calibrado 15,4 W (42 amostras)", true);
        Check("diagnóstico: sem a linha, 9 linhas; com a calibração, a 10ª linha 'Calibração' fica Disponível",
            diagWithout.Count == 9 && diagWith.Count == 10 && diagWith[9] is { Name: "Calibração", Status: DiagStatus.Available }
            && diagWith[9].Value.Contains("15,4"));

        // ---------- persistência no banco (temporário, mesmo padrão dos outros self-tests) ----------
        var dir = Path.Combine(Path.GetTempPath(), "powermonitor-calib-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var repo = new SqlitePowerRepository(Path.Combine(dir, "calib.db"));
            repo.InitializeAsync().GetAwaiter().GetResult();
            var fresh = repo.LoadAsync().GetAwaiter().GetResult();
            Check("persistência: banco sem as chaves = sem calibração (null, 0 amostras)",
                fresh.RestCalibratedW is null && fresh.RestCalibrationSamples == 0);
            repo.SaveAsync(fresh with { RestCalibratedW = 17.5, RestCalibrationSamples = 42 }).GetAwaiter().GetResult();
            var loaded = repo.LoadAsync().GetAwaiter().GetResult();
            Check("persistência: gravar e ler devolve o resto calibrado e as amostras",
                loaded.RestCalibratedW == 17.5 && loaded.RestCalibrationSamples == 42);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }

        // ---------- limite de amostras em memória ----------
        var capped = new RestCalibration();
        Check("limite de 200 amostras: as mais antigas são descartadas (205 entram, 200 ficam em memória)",
            FeedValid(capped, 205, 20) == 205 && capped.ValidSamples == 200 && capped.TotalSamples == 205
            && Near(capped.CalibratedRestW(RestEstimated)!.Value, 20));

        Console.WriteLine(failures == 0 ? "RESULTADO: TUDO OK" : $"RESULTADO: {failures} falha(s)");
        return failures == 0 ? 0 : 1;
    }
}
