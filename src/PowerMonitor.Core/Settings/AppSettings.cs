using PowerMonitor.Core.Estimation;

namespace PowerMonitor.Core.Settings;

public sealed record AppSettings
{
    public double TariffRsKwh { get; init; } = 0;
    public double FlagSurchargeRsKwh { get; init; } = 0;   // bandeira tarifária (adicional em R$/kWh)
    public double IcmsPercent { get; init; } = 0;          // ex.: 18
    public double PisCofinsPercent { get; init; } = 0;     // PIS + COFINS somados, ex.: 5,95
    public DateTime? LastReadingDate { get; init; }        // "Leitura atual" da conta
    public DateTime? NextReadingDate { get; init; }        // "Prev. próxima leitura" da conta
    // ciclos de leituras anteriores (para sombrear ciclos passados no calendário). O ciclo atual vem de LastReadingDate/NextReadingDate.
    public IReadOnlyList<PowerMonitor.Core.Billing.CycleRange> CycleHistory { get; init; } = Array.Empty<PowerMonitor.Core.Billing.CycleRange>();
    public int CycleStartDay { get; init; } = 1;           // ex.: 12
    public int CycleEndDay { get; init; } = 31;            // ex.: 11
    public double FixedEfficiencyPercent { get; init; } = 85;
    public double? PsuRatedW { get; init; }
    public string? PsuCertification { get; init; }

    // Fase 3, Etapa B (modo Notebook): "auto" (padrão: sugere pelo diagnóstico), "desktop" ou "notebook".
    public string DeviceMode { get; init; } = "auto";
    public double? ChargerRatedW { get; init; }         // potência do carregador, opcional (só informação)
    public double ChargerEfficiencyPercent { get; init; } = 85; // eficiência do carregador (50 a 100)
    public double? ScreenSizeInches { get; init; }      // tamanho da tela em polegadas (ex.: 14; 15,6; 17,3)
    public bool EstimateScreenByBrightness { get; init; } = true; // estimar a tela pelo brilho
    public bool ExcludeBatteryConsumption { get; init; } = true;  // não contar o consumo na bateria na conta de luz

    // Fase 3, Etapa C (calibração do resto pela bateria): valor aprendido e quantas amostras o sustentam.
    // Null = sem calibração (vale o resto estimado). Se a tabela da tela mudar, redefinir (zerar os dois).
    public double? RestCalibratedW { get; init; }
    public int RestCalibrationSamples { get; init; }

    // Atualizador automático (13.16; 13.19: verificação em toda abertura + a cada 4 h rodando): hora completa
    // da última verificação de versão nova (null = nunca). Antes da 13.19 era só a data ("yyyy-MM-dd");
    // bancos antigos com a data continuam lendo (o carregamento aceita os dois formatos).
    public DateTime? LastUpdateCheck { get; init; }

    // Janela de boas-vindas (primeira instalação): true depois que o usuário conclui, pula ou fecha a janela.
    // Banco antigo sem a chave = false (mostra uma vez). Quem já usa o programa não vê a janela: ver HasSavedBillingConfig.
    public bool WelcomeSeen { get; init; }

    // Tour guiado (primeira abertura, depois da janela de boas-vindas): true depois que o usuário conclui,
    // pula, aperta Esc ou fecha o programa com o tour aberto. Banco antigo sem a chave = false (mostra uma vez).
    // Vale o mesmo critério da janela de boas-vindas: quem já configurou tarifa ou ciclo não vê o tour.
    public bool TourSeen { get; init; }

    // Lembrete de fim de ciclo (importar a conta nova): a próxima leitura para a qual o lembrete já foi
    // dispensado (null = nunca). Dispensar vale só para aquele ciclo: quando a próxima leitura mudar
    // (conta nova importada), o lembrete pode voltar no ciclo seguinte. Banco antigo sem a chave = null.
    public DateTime? BillReminderDismissedFor { get; init; }

    // Monitor estimado (13.8): consumo fixo do monitor em watts quando ele não está numa tomada.
    // Null = sem monitor estimado (nunca perguntado, na tomada ou "não medir" — ver MonitorChoice).
    // Vale o valor típico (em operação), nunca o máximo da etiqueta.
    public double? EstimatedMonitorWatts { get; init; }
    // Escolha do usuário sobre o monitor: "plug" (está na tomada do PC, já medido junto com ele),
    // "estimated" (não está na tomada — consumo estimado com os watts acima) ou "none" (não medir).
    // Null = ainda não escolheu (o programa pergunta quando há 1 tomada medindo o PC).
    public string? MonitorChoice { get; init; }

    /// <summary>True quando há um monitor estimado configurado (valor fixo em watts).</summary>
    public bool HasEstimatedMonitor => EstimatedMonitorWatts is > 0;

    /// <summary>
    /// Critério de "já visto" para quem já usa o programa: qualquer configuração salva de tarifa ou de ciclo
    /// (valor do kWh, ICMS, PIS/COFINS, bandeira, valor final, ou datas de leitura) conta como tutorial já visto,
    /// mesmo sem a chave welcome_seen — a janela só aparece para quem nunca configurou nada disso.
    /// </summary>
    public bool HasSavedBillingConfig => TariffRsKwh > 0 || IcmsPercent > 0 || PisCofinsPercent > 0
        || FlagSurchargeRsKwh > 0 || RateIncludesAll || ActiveFlag is not null
        || LastReadingDate is not null || NextReadingDate is not null || CycleHistory.Count > 0;
    public string? Theme { get; init; }                    // "dark", "light", "contrast" ou null (segue o Windows)

    /// <summary>Tema normalizado: "light", "dark", "contrast" ou null (Automático — segue o Windows). Qualquer outro valor gravado vira null.</summary>
    public string? NormalizedTheme => Theme?.Trim().ToLowerInvariant() switch
    {
        "light" => "light",
        "dark" => "dark",
        "contrast" => "contrast",
        _ => null
    };

    // Tamanho da fonte (13.23): percentagem do tamanho atual, num dos 4 passos (90/100/115/130).
    public int FontScalePercent { get; init; } = FontScale.DefaultPercent;

    /// <summary>Passo de fonte normalizado: o passo válido mais próximo do valor gravado (padrão 100).</summary>
    public int NormalizedFontScalePercent => FontScale.Normalize(FontScalePercent);

    // Conta importada (13.22): o kWh e o ciclo da última conta importada ficam guardados para comparar com
    // o que o app mediu nesse ciclo. Null = nenhuma conta importada ainda (nada é mostrado, nada inventado).
    public double? ImportedBillKwh { get; init; }
    public DateTime? ImportedBillCycleStart { get; init; } // leitura anterior da conta (início do ciclo)
    public DateTime? ImportedBillCycleEnd { get; init; }   // leitura atual da conta (fim do ciclo)

    /// <summary>True quando há uma conta importada com kWh e ciclo completos para comparar.</summary>
    public bool HasImportedBill => ImportedBillKwh is > 0
        && ImportedBillCycleStart is not null && ImportedBillCycleEnd is not null
        && ImportedBillCycleEnd > ImportedBillCycleStart;

    // tomadas inteligentes (medição real). Sem nenhuma tomada, o consumo é estimado só para o PC escaneado.
    public IReadOnlyList<PowerMonitor.Core.Plugs.PlugConfig> Plugs { get; init; } = Array.Empty<PowerMonitor.Core.Plugs.PlugConfig>();

    // bandeira tarifária do mês (ícones de bandeira no painel). Valores em R$/kWh, sem tributos.
    public string? ActiveFlag { get; init; }                // "green", "yellow", "red" ou null (usa o valor manual FlagSurchargeRsKwh)
    public double YellowFlagRsKwh { get; init; } = 0.01885; // ANEEL: R$ 1,885 a cada 100 kWh
    public double RedFlag1RsKwh { get; init; } = 0.04463;   // vermelha, patamar 1: R$ 4,463 a cada 100 kWh
    public double RedFlag2RsKwh { get; init; } = 0.07877;   // vermelha, patamar 2: R$ 7,877 a cada 100 kWh
    public int RedFlagLevel { get; init; } = 1;             // 1 ou 2
    public bool RateIncludesAll { get; init; }              // valor final informado: já inclui bandeira e tributos

    // widget flutuante
    public bool WidgetEnabled { get; init; }
    public bool WidgetAlwaysOnTop { get; init; }           // padrão: só na área de trabalho, atrás das outras janelas
    public double WidgetOpacity { get; init; } = 0.96;     // transparência só do fundo do cartão do widget (0,00 a 1,00; padrão 0,96) — texto e watts sempre opacos
    public bool TrayBlink { get; init; }                   // ícone da bandeja pisca com a cor da bandeira
    public double? WidgetLeft { get; init; }
    public double? WidgetTop { get; init; }

    /// <summary>
    /// Preço final do kWh. Os tributos já vêm embutidos no preço ("por dentro"):
    /// (tarifa + bandeira) ÷ [(1 − ICMS) × (1 − PIS/COFINS)]. Confere com a conta de luz.
    /// </summary>
    public double EffectiveRateRsKwh
    {
        get
        {
            if (RateIncludesAll) return TariffRsKwh;
            var kept = (1 - IcmsPercent / 100.0) * (1 - PisCofinsPercent / 100.0);
            return kept > 0 ? (TariffRsKwh + FlagInUseRsKwh) / kept : 0;
        }
    }

    /// <summary>Adicional da bandeira em uso (R$/kWh, sem tributos).</summary>
    public double FlagInUseRsKwh => ActiveFlag switch
    {
        "green" => 0,
        "yellow" => YellowFlagRsKwh,
        "red" => RedFlagLevel == 2 ? RedFlag2RsKwh : RedFlag1RsKwh,
        _ => FlagSurchargeRsKwh
    };

    public PsuProfile? Psu =>
        PsuRatedW is > 0 && PsuCertification is not null && PsuCurve.IsKnown(PsuCertification)
            ? new PsuProfile(PsuRatedW.Value, PsuCertification)
            : null;

    /// <summary>Transparência do fundo do widget limitada a 0,20–1,00 (abaixo de 20% o fundo some e o cartão fica impossível de achar para clicar; o texto não é afetado).</summary>
    public double WidgetOpacityClamped => Math.Clamp(WidgetOpacity, 0.0, 1.0);

    // Gráfico em tempo real (13.20): tipo do gráfico — "line" (linha, padrão), "bar" (barras) ou "donut" (rosca por origem).
    public string LiveChartType { get; init; } = "line";

    /// <summary>Tipo do gráfico em tempo real normalizado: "line", "bar" ou "donut" (qualquer outro valor vira "line").</summary>
    public string NormalizedLiveChartType => LiveChartType?.Trim().ToLowerInvariant() switch
    {
        "bar" => "bar",
        "donut" => "donut",
        _ => "line"
    };

    // Janela do dia (13.21): tipo do gráfico por hora — "bar" (barras, padrão) ou "line" (linha). Chave separada
    // do live_chart_type porque a janela do dia é outra visão: compartilhar mudaria o gráfico principal sem pedir.
    public string DayChartType { get; init; } = "bar";

    /// <summary>Tipo do gráfico da janela do dia normalizado: "bar" ou "line" (qualquer outro valor vira "bar").</summary>
    public string NormalizedDayChartType => DayChartType?.Trim().ToLowerInvariant() switch
    {
        "line" => "line",
        _ => "bar"
    };

    // Cor da linha do tempo real (13.21): chaves de recurso do tema — todas existem nos dois temas (claro e
    // escuro), então a cor se adapta ao tema. "AccentText" é o azul padrão (comportamento até a 13.20).
    public static readonly string[] LiveLineColorKeys =
        { "AccentText", "OkText", "WarnText", "ErrText", "HybridText", "BarRec" };

    /// <summary>Cor da linha (e das barras) do gráfico em tempo real: a chave do recurso — padrão "AccentText".</summary>
    public string LiveLineColor { get; init; } = "AccentText";

    /// <summary>Cor da linha normalizada: uma das chaves de LiveLineColorKeys (qualquer outro valor vira "AccentText").</summary>
    public string NormalizedLiveLineColor => LiveLineColor?.Trim() switch
    {
        "AccentText" => "AccentText",
        "OkText" => "OkText",
        "WarnText" => "WarnText",
        "ErrText" => "ErrText",
        "HybridText" => "HybridText",
        "BarRec" => "BarRec",
        _ => "AccentText"
    };

    /// <summary>Modo do aparelho normalizado: "auto", "desktop" ou "notebook" (qualquer outro valor vira "auto").</summary>
    public string NormalizedDeviceMode => DeviceMode?.Trim().ToLowerInvariant() switch
    {
        "desktop" => "desktop",
        "notebook" => "notebook",
        _ => "auto"
    };

    /// <summary>Eficiência do carregador em fração (0,50 a 1,00), para o cálculo do modo Notebook.</summary>
    public double ChargerEfficiency => Math.Clamp(ChargerEfficiencyPercent / 100.0, 0.5, 1.0);
}
