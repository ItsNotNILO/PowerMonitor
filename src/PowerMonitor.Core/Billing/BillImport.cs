using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PowerMonitor.Core.Settings;

namespace PowerMonitor.Core.Billing;

/// <summary>
/// Resultado da leitura de uma conta de luz (um "modelo" de distribuidora): cada campo diz se foi
/// encontrado ou não (null = não encontrado — nada é inventado). A confirmação na tela mostra os valores
/// e deixa corrigir antes de salvar.
/// </summary>
public sealed record BillImportResult
{
    public required string DistributorId { get; init; }
    public required string DistributorName { get; init; }
    public double? TusdRsKwh { get; init; }
    public double? TeRsKwh { get; init; }
    public double? TariffRsKwh { get; init; }      // TUSD + TE (tarifa sem tributos)
    public bool IsCombinedTariff { get; init; }    // true quando a conta traz TE+TUSD numa só tarifa (Equatorial): Tusd/Te ficam null e TariffRsKwh é a tarifa única combinada — a tela de revisão mostra isso
    public double? IcmsPercent { get; init; }
    public double? PisPercent { get; init; }
    public double? CofinsPercent { get; init; }
    public double? PisCofinsPercent { get; init; } // PIS + COFINS somados (só quando os dois foram lidos)
    public string? ActiveFlag { get; init; }       // "green", "yellow", "red" ou null
    public int RedFlagLevel { get; init; } = 1;
    public double? ConsumptionKwh { get; init; }
    public DateTime? PreviousReadingDate { get; init; }
    public DateTime? LastReadingDate { get; init; }    // leitura atual da conta
    public DateTime? NextReadingDate { get; init; }    // previsão da próxima leitura, quando a conta traz
    public double? MixedFlagKwh { get; init; }        // kWh sob outra bandeira num ciclo misto
    public string? MixedFlagNote { get; init; }        // explica o ciclo misto, quando houver

    public bool FoundTariff => TariffRsKwh is not null;
    public bool FoundIcms => IcmsPercent is not null;
    public bool FoundPisCofins => PisCofinsPercent is not null;
    public bool FoundFlag => ActiveFlag is not null;
    public bool FoundDates => LastReadingDate is not null;

    /// <summary>Aplica os valores confirmados às configurações atuais (campo não encontrado mantém o atual).</summary>
    public AppSettings ApplyTo(AppSettings current) => current with
    {
        TariffRsKwh = TariffRsKwh ?? current.TariffRsKwh,
        IcmsPercent = IcmsPercent ?? current.IcmsPercent,
        PisCofinsPercent = PisCofinsPercent ?? current.PisCofinsPercent,
        ActiveFlag = ActiveFlag ?? current.ActiveFlag,
        RedFlagLevel = ActiveFlag == "red" ? RedFlagLevel : current.RedFlagLevel,
        LastReadingDate = LastReadingDate ?? current.LastReadingDate,
        NextReadingDate = NextReadingDate ?? current.NextReadingDate,
        // 13.22: o kWh e o ciclo da conta ficam guardados para comparar com o que o app mediu nesse ciclo.
        // Campo não encontrado na conta mantém o atual (mesma regra dos outros campos).
        ImportedBillKwh = ConsumptionKwh ?? current.ImportedBillKwh,
        ImportedBillCycleStart = PreviousReadingDate ?? current.ImportedBillCycleStart,
        ImportedBillCycleEnd = LastReadingDate ?? current.ImportedBillCycleEnd,
        // Os valores importados são por itens (tarifa sem tributos + tributos): quem estava no modo
        // "valor final do kWh" passa para o modo por itens quando a tarifa veio da conta.
        RateIncludesAll = TariffRsKwh is null && current.RateIncludesAll,
    };
}

/// <summary>
/// Lembrete de fim de ciclo: quando um ciclo fechou e a conta nova ainda não foi importada, o painel
/// mostra um aviso pedindo a conta. Dispensar vale só para aquele ciclo: quando o ciclo seguinte
/// fechar, o aviso volta — mesmo sem importar nada, porque o fim do ciclo avança de 30 em 30 dias
/// (o mesmo intervalo do ciclo estimado do painel). Sem data de próxima leitura, não há o que lembrar.
/// </summary>
public static class BillReminder
{
    // Mesmo intervalo estimado do ciclo do painel (BillingCycle) e do histórico (CycleBook).
    private const int AssumedCycleDays = 30;

    /// <summary>
    /// Fim do ciclo mais recente que já passou (a próxima leitura guardada, avançando de 30 em 30 dias
    /// enquanto continuar no passado), ou nulo quando nenhum ciclo fechou ainda. É essa data que o aviso
    /// mostra e que a dispensa registra — não a próxima leitura guardada.
    /// </summary>
    public static DateTime? LastEndedCycleEnd(AppSettings settings, DateTime today)
    {
        if (settings.NextReadingDate is not { } next) return null;
        var end = next.Date;
        if (today.Date <= end) return null;
        while (end.AddDays(AssumedCycleDays) < today.Date) end = end.AddDays(AssumedCycleDays);
        return end;
    }

    public static bool ShouldShow(AppSettings settings, DateTime today) =>
        LastEndedCycleEnd(settings, today) is { } end
        && settings.BillReminderDismissedFor != end;
}

/// <summary>
/// Um modelo de distribuidora: como reconhecer a conta dela no texto do PDF e qual parser interpreta
/// os valores. Para suportar outra distribuidora, basta acrescentar um registro aqui e um parser.
/// </summary>
public sealed record DistributorModel(
    string Id,
    string DisplayName,
    string[] NameSignals,
    string[] CnpjSignals,
    Func<string, BillImportResult> Parse);

public sealed record DistributorDetection(
    DistributorModel? Model,
    IReadOnlyList<DistributorModel> Candidates,
    bool Ambiguous);

/// <summary>Registro das distribuidoras com modelo de importação, e a detecção automática pelo texto do PDF.</summary>
public static class DistributorRegistry
{
    public static readonly IReadOnlyList<DistributorModel> Models = new[]
    {
        // EDP São Paulo: cabeçalho "EDP SP DISTRIB DE ENERGIA SA", CNPJ 02.302.100/0001-06 (público, da distribuidora).
        // O sinal de nome é "EDP SP" (não o "EDP" solto): a EDP ES também começa com "EDP" e o nome
        // solto casaria com as duas e deixaria a detecção ambígua.
        new DistributorModel("edp-sp", "EDP São Paulo", new[] { "EDP SP", "EDP SAO PAULO" }, new[] { "02302100000106" }, EdpBillParser.Parse),
        // Cemig (MG): "CEMIG DISTRIBUIÇÃO S.A.", CNPJ 06.981.180/0001-16. Residencial não separa TE/TUSD.
        new DistributorModel("cemig", "Cemig", new[] { "CEMIG" }, new[] { "06981180000116" }, CemigBillParser.Parse),
        // Light (RJ): "LIGHT SERVIÇOS DE ELETRICIDADE SA", CNPJ 60.444.437/0001-46.
        // Rótulos de TE/TUSD e da bandeira PROVISÓRIOS (não confirmados em texto) — ver LightBillParser.
        new DistributorModel("light", "Light", new[] { "LIGHT" }, new[] { "60444437000146" }, LightBillParser.Parse),
        // Enel (SP/RJ/CE): o nome legal no cabeçalho varia — Eletropaulo (SP), Ampla (RJ),
        // Companhia Energética do Ceará (CE); a marca Enel aparece no resto do documento.
        new DistributorModel("enel", "Enel",
            new[] { "ELETROPAULO", "AMPLA", "ENEL", "COMPANHIA ENERGETICA DO CEARA" },
            new[] { "61695227000193", "33050071000158", "07047251000170" }, EnelBillParser.Parse),
        // Neoenergia Coelba (BA): modelo DANF3E unificado da Neoenergia (desde 09/2025).
        // CNPJ 15.139.629/0001-94. A bandeira usa a frase "NA DATA DA LEITURA A BANDEIRA EM VIGOR
        // E A <COR>" como regra preferencial (13.10) — ver NeoenergiaBillParser.
        new DistributorModel("neoenergia-coelba", "Neoenergia Coelba",
            new[] { "COELBA", "COMPANHIA DE ELETRICIDADE DO ESTADO DA BAHIA", "NEOENERGIA COELBA" },
            new[] { "15139629000194" }, t => NeoenergiaBillParser.Parse(t, "neoenergia-coelba", "Neoenergia Coelba")),
        // Neoenergia Pernambuco (PE): mesmo layout da Coelba, item por item (um só parser).
        // CNPJ real 10.835.932/0001-08 — a lâmina oficial traz um placeholder, NÃO usar.
        new DistributorModel("neoenergia-pe", "Neoenergia Pernambuco",
            new[] { "NEOENERGIA PERNAMBUCO", "COMPANHIA ENERGETICA DE PERNAMBUCO", "CELPE" },
            new[] { "10835932000108" }, t => NeoenergiaBillParser.Parse(t, "neoenergia-pe", "Neoenergia Pernambuco")),
        // Copel (PR): "COPEL DISTRIBUIÇÃO S.A.", CNPJ 04.368.898/0001-06. Sem PDF-modelo oficial
        // (estrutura veio de DANF3E reais) — ver CopelBillParser.
        new DistributorModel("copel", "Copel",
            new[] { "COPEL", "COPEL DISTRIBUICAO" },
            new[] { "04368898000106" }, CopelBillParser.Parse),
        // CPFL Paulista (SP): "COMPANHIA PAULISTA DE FORÇA E LUZ", CNPJ 33.050.196/0001-88.
        // Layout próprio Série C (não é DANF3E). Sem PDF-modelo oficial com valores — ver CpflPaulistaBillParser.
        new DistributorModel("cpfl-paulista", "CPFL Paulista",
            new[] { "CPFL PAULISTA", "COMPANHIA PAULISTA DE FORCA E LUZ" },
            new[] { "33050196000188" }, CpflPaulistaBillParser.Parse),
        // Celesc (SC): "CELESC DISTRIBUIÇÃO S.A.", CNPJ 08.336.783/0001-90. Sem PDF-modelo oficial
        // (estrutura veio de contas reais) — ver CelescBillParser.
        new DistributorModel("celesc", "Celesc",
            new[] { "CELESC", "CELESC DISTRIBUICAO" },
            new[] { "08336783000190" }, CelescBillParser.Parse),
        // RGE (RS): "RGE SUL DISTRIBUIDORA DE ENERGIA S.A.", CNPJ 02.016.440/0001-62; o legado
        // 02.016.439/0001-38 (Rio Grande Energia, incorporada à RGE Sul) entra como fallback.
        // DANF3E Série 0, parser próprio (não é o da CPFL Paulista, Série C) — ver RgeBillParser.
        new DistributorModel("rge", "RGE",
            new[] { "RGE SUL", "RGE", "RIO GRANDE ENERGIA" },
            new[] { "02016440000162", "02016439000138" }, RgeBillParser.Parse),
        // Neoenergia Elektro (SP/MS): mesmo modelo DANF3E unificado da Coelba e de Pernambuco
        // (um só parser Neoenergia) — só mudam o CNPJ e o cabeçalho. CNPJ 02.328.280/0001-97.
        new DistributorModel("neoenergia-elektro", "Neoenergia Elektro",
            new[] { "ELEKTRO", "NEOENERGIA ELEKTRO", "ELEKTRO REDES" },
            new[] { "02328280000197" }, t => NeoenergiaBillParser.Parse(t, "neoenergia-elektro", "Neoenergia Elektro")),
        // Equatorial Pará (PA), Maranhão (MA) e Goiás (GO): o MESMO modelo DANF3E, um só parser
        // (a linha de consumo traz TE+TUSD somados — tarifa combinada, ver EquatorialBillParser).
        // CNPJs: PA 04.895.728/0001-80, MA 06.272.793/0001-84, GO 01.543.032/0001-04.
        new DistributorModel("equatorial-pa", "Equatorial Pará",
            new[] { "EQUATORIAL PARA" },
            new[] { "04895728000180" }, t => EquatorialBillParser.Parse(t, "equatorial-pa", "Equatorial Pará")),
        new DistributorModel("equatorial-ma", "Equatorial Maranhão",
            new[] { "EQUATORIAL MARANHAO" },
            new[] { "06272793000184" }, t => EquatorialBillParser.Parse(t, "equatorial-ma", "Equatorial Maranhão")),
        new DistributorModel("equatorial-go", "Equatorial Goiás",
            new[] { "EQUATORIAL GOIAS" },
            new[] { "01543032000104" }, t => EquatorialBillParser.Parse(t, "equatorial-go", "Equatorial Goiás")),
        // CPFL Piratininga (SP): DANF3E Série 0, parser próprio modelado no da RGE (mesmos rótulos
        // "Consumo Uso Sistema [KWh]-TUSD" / "Consumo - TE") — NÃO é o Série C da CPFL Paulista.
        // CNPJ 04.172.213/0001-51.
        new DistributorModel("cpfl-piratininga", "CPFL Piratininga",
            new[] { "PIRATININGA", "COMPANHIA PIRATININGA DE FORCA E LUZ" },
            new[] { "04172213000151" }, CpflPiratiningaBillParser.Parse),
        // Energisa Mato Grosso, Paraíba e Mato Grosso do Sul: o MESMO modelo DANF3E do grupo
        // (uma só linha "Consumo em kWh", TE+TUSD somados — tarifa combinada, ver EnergisaBillParser).
        // As outras seis Energisa (Sergipe, Sul-Sudeste, Tocantins, Rondônia, Minas Rio e Acre)
        // usam o mesmo parser e estão no fim do registro.
        // CNPJs: MT 03.467.321/0001-99, PB 09.095.183/0001-40, MS 15.413.826/0001-50.
        // Atenção: "ENERGISA MATO GROSSO" sozinho casaria também com a do Sul ("DO SUL") — o sinal
        // da MT exige o "- DISTRIBUIDORA" para não confundir as duas.
        new DistributorModel("energisa-mt", "Energisa Mato Grosso",
            new[] { "ENERGISA MATO GROSSO - DISTRIBUIDORA" },
            new[] { "03467321000199" }, t => EnergisaBillParser.Parse(t, "energisa-mt", "Energisa Mato Grosso")),
        new DistributorModel("energisa-pb", "Energisa Paraíba",
            new[] { "ENERGISA PARAIBA" },
            new[] { "09095183000140" }, t => EnergisaBillParser.Parse(t, "energisa-pb", "Energisa Paraíba")),
        new DistributorModel("energisa-ms", "Energisa Mato Grosso do Sul",
            new[] { "ENERGISA MATO GROSSO DO SUL" },
            new[] { "15413826000150" }, t => EnergisaBillParser.Parse(t, "energisa-ms", "Energisa Mato Grosso do Sul")),
        // EDP Espírito Santo: mesmo layout da EDP SP (parser EDP da 13.5, sem mudança de layout).
        // CNPJ 28.152.650/0001-71.
        new DistributorModel("edp-es", "EDP Espírito Santo",
            new[] { "EDP ES", "EDP ESPIRITO SANTO" },
            new[] { "28152650000171" }, t => EdpBillParser.Parse(t, "edp-es", "EDP Espírito Santo")),
        // Neoenergia Cosern (RN) e Brasília (DF): mesmo modelo DANF3E unificado da Coelba e de
        // Pernambuco (um só parser Neoenergia). CNPJs: Cosern 08.324.196/0001-81, Brasília 07.522.669/0001-92.
        new DistributorModel("neoenergia-cosern", "Neoenergia Cosern",
            new[] { "COSERN", "COMPANHIA ENERGETICA DO RIO GRANDE DO NORTE", "NEOENERGIA COSERN" },
            new[] { "08324196000181" }, t => NeoenergiaBillParser.Parse(t, "neoenergia-cosern", "Neoenergia Cosern")),
        new DistributorModel("neoenergia-brasilia", "Neoenergia Brasília",
            new[] { "NEOENERGIA DISTRIBUICAO BRASILIA", "DISTRIBUICAO BRASILIA" },
            new[] { "07522669000192" }, t => NeoenergiaBillParser.Parse(t, "neoenergia-brasilia", "Neoenergia Brasília")),
        // Equatorial Piauí, Alagoas e Amapá (CEA): mesmo modelo DANF3E da 13.10 (um só parser
        // Equatorial, tarifa combinada). CNPJs: PI 06.840.748/0001-89, AL 12.272.084/0001-00,
        // AP 05.965.546/0001-09. A CEA usa o parser com fallback: Equatorial primeiro, Série U
        // (2022) se ele não casar nenhuma linha de consumo — a migração para o modelo Equatorial
        // não está confirmada (doc consolidado, seção 6) — ver CeaBillParser.
        new DistributorModel("equatorial-pi", "Equatorial Piauí",
            new[] { "EQUATORIAL PIAUI" },
            new[] { "06840748000189" }, t => EquatorialBillParser.Parse(t, "equatorial-pi", "Equatorial Piauí")),
        new DistributorModel("equatorial-al", "Equatorial Alagoas",
            new[] { "EQUATORIAL ALAGOAS" },
            new[] { "12272084000100" }, t => EquatorialBillParser.Parse(t, "equatorial-al", "Equatorial Alagoas")),
        new DistributorModel("equatorial-ap", "Equatorial Amapá (CEA)",
            new[] { "EQUATORIAL AMAPA", "CEA GRUPO EQUATORIAL" },
            new[] { "05965546000109" }, CeaBillParser.Parse),
        // CPFL Santa Cruz (razão social Companhia Jaguari de Energia): Série C, mesmo layout da
        // CPFL Paulista (parser da 13.9, sem mudança de layout). CNPJ 53.859.112/0001-69.
        new DistributorModel("cpfl-santa-cruz", "CPFL Santa Cruz",
            new[] { "COMPANHIA JAGUARI DE ENERGIA", "CPFL SANTA CRUZ" },
            new[] { "53859112000169" }, t => CpflPaulistaBillParser.Parse(t, "cpfl-santa-cruz", "CPFL Santa Cruz")),
        // Âmbar Amazonas (AM) e Âmbar Roraima (RR): o MESMO layout próprio, Série 001 (não é
        // DANF3E padrão) — um só parser Âmbar. A tarifa impressa traz a bandeira embutida; a base
        // é (Σ Consumo − Σ Adicional) ÷ Σ kWh. CNPJs quase iguais (467 = AM, 470 = RR) — o detector
        // casa o CNPJ completo, não o prefixo. AM: 02.341.467/0001-20; RR: 02.341.470/0001-44.
        new DistributorModel("ambar-am", "Âmbar Amazonas",
            new[] { "AMBAR ENERGIA AMAZONAS", "AMAZONAS ENERGIA", "AMBAR AMAZONAS" },
            new[] { "02341467000120" }, t => AmbarBillParser.Parse(t, "ambar-am", "Âmbar Amazonas")),
        new DistributorModel("ambar-rr", "Âmbar Roraima",
            new[] { "AMBAR ENERGIA RORAIMA", "AMBAR RORAIMA ENERGIA", "RORAIMA ENERGIA", "AMBAR RORAIMA" },
            new[] { "02341470000144" }, t => AmbarBillParser.Parse(t, "ambar-rr", "Âmbar Roraima")),
        // Sulgipe (SE): DANF3E Série 000, parser próprio, tarifa combinada (última coluna, 5 casas).
        // CNPJ 13.255.658/0001-96. O rótulo da linha de consumo normal ("CONSUMO") é hipótese
        // (só "CUSTO DE DISPONIBILIDADE" foi visto em conta real) — ver SulgipeBillParser.
        new DistributorModel("sulgipe", "Sulgipe",
            new[] { "SULGIPE", "COMPANHIA SUL SERGIPANA DE ELETRICIDADE" },
            new[] { "13255658000196" }, SulgipeBillParser.Parse),
        // ELFSM — Empresa Luz e Força Santa Maria (ES): DANF3E Série 0, parser próprio (NÃO é EDP
        // nem ESCELSA — empresa independente). CNPJ 27.485.069/0001-09.
        new DistributorModel("elfsm", "ELFSM",
            new[] { "EMPRESA LUZ E FORCA SANTA MARIA", "LUZ E FORCA SANTA MARIA", "ELFSM" },
            new[] { "27485069000109" }, ElfsmBillParser.Parse),
        // Cocel (PR): DANF3E Série 000, parser próprio, tarifa combinada (última coluna, 5 casas).
        // CNPJ 75.805.895/0001-30. O rótulo da linha de bandeira em mês amarelo/vermelho não foi
        // confirmado (hipótese por analogia à Sulgipe) — ver CocelBillParser.
        new DistributorModel("cocel", "Cocel",
            new[] { "COCEL", "CIA. CAMPOLARGUENSE DE ENERGIA", "COMPANHIA CAMPOLARGUENSE DE ENERGIA" },
            new[] { "75805895000130" }, CocelBillParser.Parse),
        // Eletrocar, Hidropan, Muxenergia e Nova Palma (RS): o MESMO template DANF3E Série 000
        // (um só parser RS-Municipais) — só mudam CNPJ, rótulo da linha de consumo e rótulos de
        // bandeira. CNPJs: Eletrocar 88.446.034/0001-55, Hidropan 91.982.348/0001-87,
        // Muxenergia 97.578.090/0001-34, Nova Palma 89.889.604/0001-44.
        new DistributorModel("eletrocar", "Eletrocar",
            new[] { "ELETROCAR", "CENTRAIS ELETRICAS DE CARAZINHO" },
            new[] { "88446034000155" }, t => RsMunicipaisBillParser.Parse(t, "eletrocar", "Eletrocar")),
        new DistributorModel("hidropan", "Hidropan",
            new[] { "HIDROPAN", "HIDROPAN DISTRIBUICAO DE ENERGIA" },
            new[] { "91982348000187" }, t => RsMunicipaisBillParser.Parse(t, "hidropan", "Hidropan")),
        new DistributorModel("muxenergia", "Muxenergia",
            new[] { "MUXENERGIA", "MUX ENERGIA", "MUXFELDT" },
            new[] { "97578090000134" }, t => RsMunicipaisBillParser.Parse(t, "muxenergia", "Muxenergia")),
        new DistributorModel("nova-palma", "Nova Palma Energia",
            new[] { "NOVA PALMA ENERGIA", "NOVA PALMA" },
            new[] { "89889604000144" }, t => RsMunicipaisBillParser.Parse(t, "nova-palma", "Nova Palma Energia")),
        // Energisa Sergipe, Sul-Sudeste, Tocantins, Rondônia, Minas Rio e Acre: o MESMO modelo
        // DANF3E da Energisa MT/PB/MS (uma só linha "Consumo em kWh", tarifa combinada, ver
        // EnergisaBillParser) — só mudam CNPJ, cabeçalho e a alíquota de ICMS (ler a impressa).
        // CNPJs: SE 13.017.462/0001-63, Sul-Sudeste 07.282.377/0001-20, TO 25.086.034/0001-71,
        // RO 05.914.650/0001-66, Minas Rio 19.527.639/0001-58, AC 04.065.033/0001-70.
        // Provisório por distribuidora (validar com uma conta real de cada uma): SE, ICMS 19%/20%
        // sem regra; Sul-Sudeste, tarifa difere por área (SP 0,745760, MG 0,733440) e há um modelo
        // legado Série U não suportado; TO, rótulo da Tarifa Social não confirmado; RO, o rótulo
        // da linha de bandeira não foi visto numa extração (quase certo "Adic. B. <COR>"); Minas
        // Rio, rótulos de baixa renda por analogia à Acre; AC, ciclo misto sem datas nas linhas.
        new DistributorModel("energisa-se", "Energisa Sergipe",
            new[] { "ENERGISA SERGIPE" },
            new[] { "13017462000163" }, t => EnergisaBillParser.Parse(t, "energisa-se", "Energisa Sergipe")),
        new DistributorModel("energisa-sul-sudeste", "Energisa Sul-Sudeste",
            new[] { "ENERGISA SUL-SUDESTE" },
            new[] { "07282377000120" }, t => EnergisaBillParser.Parse(t, "energisa-sul-sudeste", "Energisa Sul-Sudeste")),
        new DistributorModel("energisa-to", "Energisa Tocantins",
            new[] { "ENERGISA TOCANTINS" },
            new[] { "25086034000171" }, t => EnergisaBillParser.Parse(t, "energisa-to", "Energisa Tocantins")),
        new DistributorModel("energisa-ro", "Energisa Rondônia",
            new[] { "ENERGISA RONDONIA" },
            new[] { "05914650000166" }, t => EnergisaBillParser.Parse(t, "energisa-ro", "Energisa Rondônia")),
        new DistributorModel("energisa-minas-rio", "Energisa Minas Rio",
            new[] { "ENERGISA MINAS RIO" },
            new[] { "19527639000158" }, t => EnergisaBillParser.Parse(t, "energisa-minas-rio", "Energisa Minas Rio")),
        new DistributorModel("energisa-ac", "Energisa Acre",
            new[] { "ENERGISA ACRE" },
            new[] { "04065033000170" }, t => EnergisaBillParser.Parse(t, "energisa-ac", "Energisa Acre")),
    };

    /// <summary>
    /// Detecta a distribuidora pelo nome e/ou CNPJ no texto. Um só modelo casando = confiante; nenhum =
    /// desconhecida (candidatos = todos os modelos, para o usuário escolher); mais de um = ambígua.
    /// </summary>
    public static DistributorDetection Detect(string text)
    {
        var normalized = Normalize(text);
        var matches = new List<DistributorModel>();
        foreach (var model in Models)
        {
            var byName = model.NameSignals.Any(s =>
                Regex.IsMatch(normalized, @"\b" + Regex.Escape(Normalize(s)) + @"\b"));
            var byCnpj = model.CnpjSignals.Any(c => DigitRuns(text).Any(run => run == c));
            if (byName || byCnpj) matches.Add(model);
        }
        return matches.Count switch
        {
            1 => new DistributorDetection(matches[0], matches, false),
            0 => new DistributorDetection(null, Models, false),
            _ => new DistributorDetection(null, matches, true),
        };
    }

    // Só dígitos de cada bloco numérico do texto ("02.302.100/0001-06" vira "02302100000106").
    // Bloco a bloco, para não juntar números vizinhos e inventar um CNPJ que não existe.
    internal static IEnumerable<string> DigitRuns(string text)
    {
        foreach (Match m in Regex.Matches(text, @"\d[\d\./\-]*\d|\d"))
        {
            var digits = new string(m.Value.Where(char.IsDigit).ToArray());
            if (digits.Length > 0) yield return digits;
        }
    }

    // Maiúsculas, sem acento e com espaços simples: "EDP SÃO PAULO" casa com "EDP SAO PAULO".
    internal static string Normalize(string text)
    {
        var noAccents = new string(text.Normalize(NormalizationForm.FormD)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray());
        return Regex.Replace(noAccents.ToUpperInvariant(), @"\s+", " ");
    }
}

/// <summary>
/// Parser do modelo EDP (conta DANF3E). Lê o texto extraído do PDF com regexes tolerantes a espaços e
/// quebras de linha — a ordem das palavras no texto extraído nem sempre segue o layout da página.
/// Cada campo é procurado no texto inteiro; o que não for achado fica null (não encontrado).
/// </summary>
public static class EdpBillParser
{
    public const string DistributorId = "edp-sp";
    public const string DistributorName = "EDP São Paulo";

    private static readonly Regex DatePattern = new(@"\d{2}/\d{2}/\d{4}", RegexOptions.Compiled);

    public static BillImportResult Parse(string text) => Parse(text, DistributorId, DistributorName);

    public static BillImportResult Parse(string text, string distributorId, string distributorName)
    {
        var norm = Regex.Replace(text, @"\s+", " ");
        var result = new BillImportResult { DistributorId = distributorId, DistributorName = distributorName };

        // Itens TUSD e TE: "0605 TUSD - Consumo kWh 228,0000 0,59210526 135,00 6,58 135,00 18,000 24,30 ..."
        // Colunas depois do preço unitário: total, (outro), base de cálculo, alíquota do ICMS, valor do ICMS.
        var tusd = Regex.Match(norm, @"TUSD\s*-\s*Consumo\s+kWh\s+(\S+)\s+(\S+)(?:\s+\S+){3}\s+(\S+)");
        var tusdUnit = Regex.Match(norm, @"TUSD\s*-\s*Consumo\s+kWh\s+(\S+)\s+(\S+)");
        var te = Regex.Match(norm, @"\bTE\s*-\s*Consumo\s+kWh\s+(\S+)\s+(\S+)");

        double? tusdValue = tusdUnit.Success ? Num(tusdUnit.Groups[2].Value) : null;
        double? teValue = te.Success ? Num(te.Groups[2].Value) : null;
        double? consumption = tusdUnit.Success ? Num(tusdUnit.Groups[1].Value) : null;
        double? icms = null;
        if (tusd.Success)
        {
            var aliquot = Num(tusd.Groups[3].Value);
            if (aliquot is >= 0 and <= 89) icms = aliquot;
        }

        // Tributos: "PIS 192,42 1,06 2,04" e "COFINS 192.42 4,890 9.40" (base, alíquota, valor).
        // O segundo número é a alíquota; os separadores decimais variam (vírgula ou ponto) entre as linhas.
        var pis = Regex.Match(norm, @"\bPIS\s+(\S+)\s+(\S+)\s+(\S+)");
        var cofins = Regex.Match(norm, @"\bCOFINS\s+(\S+)\s+(\S+)\s+(\S+)");
        double? pisValue = pis.Success ? Num(pis.Groups[2].Value) : null;
        double? cofinsValue = cofins.Success ? Num(cofins.Groups[2].Value) : null;
        if (pisValue is < 0 or > 30) pisValue = null;
        if (cofinsValue is < 0 or > 30) cofinsValue = null;

        // Bandeiras do ciclo: "VERDE: 01/10/2026 a 20/10/2026" e "AMARELA: 19/09/2026 a 30/09/2026".
        var periods = new List<(string Flag, DateTime Start, DateTime End)>();
        Match? redPeriodMatch = null;
        foreach (var (name, flag) in new[] { ("VERDE", "green"), ("AMARELA", "yellow"), ("VERMELHA", "red") })
        {
            var m = Regex.Match(norm, name + @"\s*:\s*.*?(\d{2}/\d{2}/\d{4})\s*a\s*(\d{2}/\d{2}/\d{4})", RegexOptions.Singleline);
            if (m.Success && ParseDate(m.Groups[1].Value) is { } start && ParseDate(m.Groups[2].Value) is { } end && end >= start)
            {
                periods.Add((flag, start, end));
                if (flag == "red") redPeriodMatch = m;
            }
        }
        // Patamar da vermelha: só o texto logo depois do período da bandeira vale — a tabela de
        // tarifas lista os dois patamares em toda conta, então ler o documento inteiro ("P2" solto)
        // marcava patamar 2 até em conta verde. Sem período vermelho confirmado, patamar 1.
        var redLevel = redPeriodMatch is not null ? BillParsing.RedLevelNear(norm, redPeriodMatch.Index) : 1;

        // Leituras: a linha do cabeçalho traz leitura anterior, leitura atual, dias do ciclo e próxima
        // leitura — mas na extração os valores podem vir espalhados. Procura a primeira data cuja
        // sequência (data atual, dias, próxima data) fecha a conta: atual − anterior = dias, e a
        // próxima é depois da atual.
        DateTime? prev = null, last = null, next = null;
        var dates = DatePattern.Matches(norm).Cast<Match>().ToList();
        foreach (var d1 in dates)
        {
            if (ParseDate(d1.Value) is not { } first) continue;
            var rest = norm.Substring(d1.Index + d1.Length);
            var m = Regex.Match(rest, @"(\d{2}/\d{2}/\d{4})\s+(\d{1,2})\s+(\d{2}/\d{2}/\d{4})");
            if (!m.Success) continue;
            if (ParseDate(m.Groups[1].Value) is not { } second || ParseDate(m.Groups[3].Value) is not { } third) continue;
            if (!int.TryParse(m.Groups[2].Value, out var days)) continue;
            if ((second - first).Days == days && third > second)
            {
                prev = first; last = second; next = third;
                break;
            }
        }

        // Bandeira ativa: a que cobre a leitura atual (fim do ciclo). Sem datas, vale a de período mais recente.
        string? activeFlag = null;
        if (periods.Count > 0)
        {
            var covering = last is not null ? periods.FirstOrDefault(p => last.Value.Date >= p.Start && last.Value.Date <= p.End) : default;
            activeFlag = covering.Flag ?? periods.MaxBy(p => p.End).Flag;
        }

        // Ciclo misto: mais de uma bandeira no ciclo. A nota diz qual parte foi a outra bandeira (com os kWh,
        // quando a linha do adicional traz) e qual bandeira vale no fim do ciclo.
        double? mixedKwh = null;
        string? mixedNote = null;
        if (periods.Count > 1 && activeFlag is not null)
        {
            // kWh sob a outra bandeira, quando a linha do adicional traz (o valor em R$/kWh dela não
            // importa: é o adicional ANEEL com tributos, e o programa já tem o valor sem tributos).
            var yellowKwh = Num(Regex.Match(norm, @"Adicional\s+Bandeira\s+Amarela\s+kWh\s+(\S+)").Groups[1].Value);
            var redKwh = Num(Regex.Match(norm, @"Adicional\s+Bandeira\s+Vermelha\s+kWh\s+(\S+)").Groups[1].Value);
            var kwh = activeFlag switch
            {
                "green" => yellowKwh ?? redKwh,
                "yellow" => redKwh ?? yellowKwh,
                "red" => yellowKwh ?? redKwh,
                _ => null,
            };
            if (kwh is > 0) mixedKwh = kwh;
            var other = periods.Where(p => p.Flag != activeFlag).OrderBy(p => p.Start).ToList();
            var parts = other.Select(p => $"{FlagName(p.Flag)} ({p.Start:dd/MM} a {p.End:dd/MM})");
            mixedNote = "Parte do ciclo foi " + string.Join(", ", parts) +
                (mixedKwh is { } mk ? $", {mk.ToString("0.#", CultureInfo.GetCultureInfo("pt-BR"))} kWh" : "") +
                $"; a bandeira em vigor no fim do ciclo é {FlagName(activeFlag)}.";
        }

        return result with
        {
            TusdRsKwh = tusdValue,
            TeRsKwh = teValue,
            TariffRsKwh = tusdValue is { } tu && teValue is { } tv ? tu + tv : null,
            IcmsPercent = icms,
            PisPercent = pisValue,
            CofinsPercent = cofinsValue,
            PisCofinsPercent = pisValue is { } pv && cofinsValue is { } cv ? pv + cv : null,
            ActiveFlag = activeFlag,
            RedFlagLevel = redLevel,
            ConsumptionKwh = consumption is > 0 and < 100000 ? consumption : null,
            PreviousReadingDate = prev,
            LastReadingDate = last,
            NextReadingDate = next,
            MixedFlagKwh = mixedKwh,
            MixedFlagNote = mixedNote,
        };
    }

    private static string FlagName(string flag) => flag switch
    {
        "green" => "Verde",
        "yellow" => "Amarela",
        "red" => "Vermelha",
        _ => flag,
    };

    private static DateTime? ParseDate(string text) =>
        DateTime.TryParseExact(text, "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d.Date : null;

    // Números da conta: "0,59210526" (vírgula decimal), "192.42" (ponto decimal) e "4,890" (= 4,89).
    // Com vírgula, o ponto é milhar e some; sem vírgula, o ponto é o decimal.
    internal static double? Num(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim();
        if (s.Contains(',')) s = s.Replace(".", "").Replace(',', '.');
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : null;
    }
}

/// <summary>
/// Utilidades compartilhadas pelos parsers das distribuidoras. Tudo trabalha sobre o texto
/// normalizado (maiúsculas, sem acento, espaços simples — ver DistributorRegistry.Normalize).
/// </summary>
internal static class BillParsing
{
    internal static double? Num(string? s) => EdpBillParser.Num(s);

    internal static DateTime? ParseDate(string text) =>
        DateTime.TryParseExact(text, "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d.Date : null;

    private static readonly string[] MonthNames = { "JAN", "FEV", "MAR", "ABR", "MAI", "JUN", "JUL", "AGO", "SET", "OUT", "NOV", "DEZ" };

    private static int MonthNumber(string abbr) => Array.IndexOf(MonthNames, abbr) + 1; // 0 = não é mês

    /// <summary>Mês/ano de referência da conta ("MAI/2023"): a primeira ocorrência de MMM/AAAA no texto.</summary>
    internal static (int Month, int Year)? ReferenceMonthYear(string norm)
    {
        var m = Regex.Match(norm, @"\b(JAN|FEV|MAR|ABR|MAI|JUN|JUL|AGO|SET|OUT|NOV|DEZ)/(\d{4})\b");
        if (!m.Success) return null;
        var month = MonthNumber(m.Groups[1].Value);
        return month > 0 && int.TryParse(m.Groups[2].Value, out var year) ? (month, year) : null;
    }

    /// <summary>Data dd/mm sem ano: o ano vem do mês de referência — mês maior que o de referência é do ano anterior.</summary>
    internal static DateTime? DateWithoutYear(string ddmm, (int Month, int Year) reference)
    {
        var parts = ddmm.Split('/');
        if (parts.Length != 2 || !int.TryParse(parts[0], out var day) || !int.TryParse(parts[1], out var month)) return null;
        var year = month > reference.Month ? reference.Year - 1 : reference.Year;
        try { return new DateTime(year, month, day); } catch (ArgumentOutOfRangeException) { return null; }
    }

    /// <summary>Datas de leitura dd/mm/aaaa na região depois de um marcador ("DATAS DE LEITURA"): anterior, atual e próxima.</summary>
    internal static (DateTime? Prev, DateTime? Last, DateTime? Next) ReadingDates(string norm, string marker, int window = 250)
    {
        var idx = norm.IndexOf(marker, StringComparison.Ordinal);
        if (idx < 0) return (null, null, null);
        var region = norm.Substring(idx, Math.Min(window, norm.Length - idx));
        var dates = Regex.Matches(region, @"\d{2}/\d{2}/\d{4}")
            .Select(m => ParseDate(m.Value)).Where(d => d is not null).Select(d => d!.Value).ToList();
        if (dates.Count < 2) return (null, null, null);
        var prev = dates[0];
        var last = dates[1];
        DateTime? next = dates.Count > 2 ? dates[2] : null;
        if (last <= prev) return (null, null, null);
        if (next is not null && next <= last) next = null;
        return (prev, last, next);
    }

    /// <summary>
    /// Três datas dd/mm/aaaa no texto, no formato "anterior atual dias próxima" (Copel e Celesc não
    /// trazem o marcador "DATAS DE LEITURA" com esse texto). Só vale quando a conta fecha: a atual
    /// menos a anterior é o nº de dias e a próxima é depois da atual — datas soltas (vencimento etc.)
    /// não fecham a conta e são ignoradas.
    /// </summary>
    internal static (DateTime? Prev, DateTime? Last, DateTime? Next) ReadingDateTriple(string norm)
    {
        var dates = Regex.Matches(norm, @"\d{2}/\d{2}/\d{4}").Cast<Match>().ToList();
        foreach (var d1 in dates)
        {
            if (ParseDate(d1.Value) is not { } first) continue;
            var rest = norm.Substring(d1.Index + d1.Length);
            var m = Regex.Match(rest, @"(\d{2}/\d{2}/\d{4})\s+(\d{1,2})\s+(\d{2}/\d{2}/\d{4})");
            if (!m.Success) continue;
            if (ParseDate(m.Groups[1].Value) is not { } second || ParseDate(m.Groups[3].Value) is not { } third) continue;
            if (!int.TryParse(m.Groups[2].Value, out var days)) continue;
            if ((second - first).Days == days && third > second) return (first, second, third);
        }
        return (null, null, null);
    }

    internal static string? FlagCode(string word) => word switch
    {
        "VERDE" => "green",
        "AMARELA" => "yellow",
        "VERMELHA" => "red",
        _ => null,
    };

    internal static string FlagDisplay(string code) => code switch
    {
        "green" => "Verde",
        "yellow" => "Amarela",
        "red" => "Vermelha",
        _ => code,
    };

    /// <summary>Patamar da bandeira vermelha: 2 quando o texto logo depois da bandeira diz "PATAMAR 2" ou "P2".</summary>
    internal static int RedLevelNear(string norm, int index, int window = 60)
    {
        var region = norm.Substring(index, Math.Min(window, norm.Length - index));
        return Regex.IsMatch(region, @"PATAMAR\s*(2|II)|\bP2\b") ? 2 : 1;
    }

    // Tarifas ANEEL sem tributos das bandeiras (R$/kWh, valores nov/2026): a cor de uma linha de
    // adicional se reconhece pela tarifa unitária quando o rótulo não traz a cor (Sulgipe).
    internal const double YellowFlagRate = 0.01885;
    internal const double RedFlagP1Rate = 0.04463;
    internal const double RedFlagP2Rate = 0.07877;

    /// <summary>Bandeira pela tarifa unitária da linha de adicional (valor ANEEL sem impostos);
    /// null quando a tarifa não é um valor de bandeira (ex.: média ponderada de dois patamares).</summary>
    internal static (string Flag, int Level)? FlagFromRate(double rate)
    {
        if (Math.Abs(rate - YellowFlagRate) < 1e-6) return ("yellow", 1);
        if (Math.Abs(rate - RedFlagP1Rate) < 1e-6) return ("red", 1);
        if (Math.Abs(rate - RedFlagP2Rate) < 1e-6) return ("red", 2);
        return null;
    }

    /// <summary>
    /// Bandeira a partir das linhas de adicional de um padrão de rótulo. O padrão tem grupos
    /// nomeados: "color" (cor opcional no rótulo), "level" (patamar opcional no rótulo) e "nums"
    /// (a sequência de números da linha, cuja última é a tarifa unitária). Uma só cor = bandeira
    /// ativa (o patamar vermelho vem do rótulo ou da tarifa); duas cores = ciclo misto, fica null
    /// para confirmar na revisão. Sem linha = Verde (mês verde não traz adicional).
    /// </summary>
    internal static (string? Flag, int RedLevel, string? MixedNote) FlagFromAdicionalLines(string norm, string labelPattern)
    {
        var found = new List<(string Flag, int Level)>();
        foreach (Match m in Regex.Matches(norm, labelPattern + @"\s+(?<nums>(?:[\d\.,]+\s+){1,8}[\d\.,]+)"))
        {
            string? flag = null;
            var level = 1;
            if (m.Groups["color"].Success) flag = FlagCode(m.Groups["color"].Value);
            if (m.Groups["level"].Success && int.TryParse(m.Groups["level"].Value, out var lv)) level = lv;
            if (m.Groups["nums"].Success && NumberRun(m.Groups["nums"].Value) is { } nums && nums.Count > 0)
            {
                if (FlagFromRate(nums[^1]) is { } fromRate)
                {
                    flag ??= fromRate.Flag;
                    if (fromRate.Flag == "red" && !m.Groups["level"].Success) level = fromRate.Level;
                }
            }
            if (flag is null) continue;
            if (!found.Any(f => f.Flag == flag && f.Level == level)) found.Add((flag, level));
        }
        var distinct = found.Select(f => f.Flag).Distinct().ToList();
        if (distinct.Count == 1) return (found[0].Flag, found[0].Level, null);
        if (distinct.Count > 1)
        {
            return (null, 1, "O ciclo misturou bandeiras (" + string.Join(", ", distinct.Select(FlagDisplay)) +
                "); confira na revisão qual estava em vigor no fim do ciclo.");
        }
        return ("green", 1, null);
    }

    /// <summary>
    /// Alíquota em % depois de um rótulo, em três formatos: "(0,41%)" na descrição da linha,
    /// "1,27%" direto, e tabela de tributos "base alíquota valor". Valida o intervalo
    /// (PIS/COFINS até 30, ICMS até 89); fora dele, não casa (não inventa).
    /// </summary>
    internal static double? PercentAfter(string norm, string labelPattern, double max)
    {
        // "(0,41%)" — alíquota na descrição da linha (Enel: "0699 PIS/PASEP (0,41%)").
        var m = Regex.Match(norm, labelPattern + @"\s*\(\s*([\d\.,]+)\s*%?\s*\)");
        if (m.Success && Num(m.Groups[1].Value) is { } v1 && v1 >= 0 && v1 <= max) return v1;
        // "1,27%" — alíquota direta com %.
        m = Regex.Match(norm, labelPattern + @"\s+([\d\.,]+)\s*%");
        if (m.Success && Num(m.Groups[1].Value) is { } v2 && v2 >= 0 && v2 <= max) return v2;
        // Tabela de tributos: "base alíquota valor".
        m = Regex.Match(norm, labelPattern + @"\s+(?:R\$\s+)?([\d\.,]+)\s+([\d\.,]+)\s*%?\s+([\d\.,]+)");
        if (m.Success && Num(m.Groups[2].Value) is { } v3 && v3 >= 0 && v3 <= max) return v3;
        return null;
    }

    /// <summary>Uma sequência de números separados por espaço ("228 0,74860466 170,68 ...") como lista; null se algum não for número.</summary>
    internal static List<double>? NumberRun(string run)
    {
        var values = run.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(EdpBillParser.Num).ToList();
        if (values.Count == 0 || values.Any(n => n is null)) return null;
        return values.Select(n => n!.Value).ToList();
    }

    /// <summary>
    /// Linha de item da conta: rótulo e, depois dele, quantidade e uma sequência de números.
    /// A tarifa sem tributos é o último número (coluna "Tarifa Unit."/"Tarifa uni.") e a alíquota
    /// do ICMS é o antepenúltimo (colunas ... base, alíquota, ICMS, tarifa) — mas só quando a linha
    /// tem as colunas do layout (6 números ou mais); com poucos números o antepenúltimo é outra
    /// coluna (ex.: o preço) e o ICMS volta null, em vez de vir errado. Devolve nulls quando
    /// não casa ou não valida — nada é inventado.
    /// </summary>
    internal static (double? Quantity, double? Tariff, double? Icms) ItemRow(string norm, string labelPattern)
    {
        var m = Regex.Match(norm, labelPattern + @".{0,25}?((?:[\d\.,]+\s+){0,8}[\d\.,]+)");
        if (!m.Success) return (null, null, null);
        if (NumberRun(m.Groups[1].Value) is not { } nums) return (null, null, null);
        var tariff = nums[^1];
        double? icms = null;
        if (nums.Count >= 6)
        {
            var aliquot = nums[^3];
            if (aliquot >= 0 && aliquot <= 30) icms = aliquot;
        }
        return (nums[0], tariff, icms);
    }
}

/// <summary>
/// Parser do modelo Cemig (conta DANF3E, MG). O residencial NÃO separa TE e TUSD: uma só linha
/// "Energia Elétrica" e a tarifa sem tributos é a coluna "Tarifa Unit.". Na Tarifa Social a energia
/// vem em faixas e a tarifa é a média ponderada por kWh. As leituras vêm sem ano (dd/mm) e o ano é
/// inferido pelo mês de referência. PIS/COFINS em % só no bloco "Reservado ao Fisco".
/// </summary>
public static class CemigBillParser
{
    public const string DistributorId = "cemig";
    public const string DistributorName = "Cemig";

    public static BillImportResult Parse(string text)
    {
        var norm = DistributorRegistry.Normalize(text);
        var result = new BillImportResult { DistributorId = DistributorId, DistributorName = DistributorName };

        var reference = BillParsing.ReferenceMonthYear(norm);

        // ----- leituras (dd/mm, sem ano): "DATAS DE LEITURA ... 26/12 25/01 30 24/02" -----
        DateTime? prev = null, last = null, next = null;
        var dm = Regex.Match(norm, @"DATAS\s+DE\s+LEITURA.*?(\d{2}/\d{2})\s+(\d{2}/\d{2})\s+(\d{1,3})\s+(\d{2}/\d{2})", RegexOptions.Singleline);
        if (dm.Success && reference is { } r)
        {
            last = BillParsing.DateWithoutYear(dm.Groups[2].Value, r);
            if (last is not null)
            {
                // A anterior é a atual menos os dias do ciclo (fecha com a data anterior impressa).
                prev = int.TryParse(dm.Groups[3].Value, out var days)
                    ? last.Value.AddDays(-days)
                    : BillParsing.DateWithoutYear(dm.Groups[1].Value, r);
                // A próxima é ~um mês depois: mês menor que o da atual é do ano seguinte (dez -> jan).
                var nextParts = dm.Groups[4].Value.Split('/');
                if (int.TryParse(nextParts[0], out var nd) && int.TryParse(nextParts[1], out var nm))
                {
                    var ny = nm < last.Value.Month ? last.Value.Year + 1 : last.Value.Year;
                    try { next = new DateTime(ny, nm, nd); } catch (ArgumentOutOfRangeException) { next = null; }
                }
            }
        }

        // ----- tarifa: linha única ou faixas da Tarifa Social (média ponderada por kWh) -----
        double? tariff = null, consumption = null, icms = null;
        var bands = Regex.Matches(norm, @"ENERGIA\s+(?:ATE\s+\d+|DE\s+\d+\s+A\s+\d+)\s*KWH\s+KWH\s+((?:[\d\.,]+\s+){0,8}[\d\.,]+)");
        if (bands.Count > 0)
        {
            double weighted = 0, totalKwh = 0;
            foreach (Match b in bands)
            {
                if (BillParsing.NumberRun(b.Groups[1].Value) is not { } nums) continue;
                weighted += nums[0] * nums[^1];
                totalKwh += nums[0];
                if (icms is null && nums.Count >= 6 && nums[^3] >= 0 && nums[^3] <= 30) icms = nums[^3];
            }
            if (totalKwh > 0)
            {
                tariff = weighted / totalKwh;
                consumption = totalKwh;
            }
        }
        else
        {
            var row = BillParsing.ItemRow(norm, @"ENERGIA\s+ELETRICA");
            tariff = row.Tariff;
            consumption = row.Quantity;
            icms = row.Icms;
        }
        if (consumption is null)
        {
            // "CONSUMO KWH 228" no quadro de informações técnicas.
            var c = Regex.Match(norm, @"CONSUMO\s+KWH\s+([\d\.,]+)");
            if (c.Success) consumption = BillParsing.Num(c.Groups[1].Value);
        }

        // ----- PIS/COFINS em %: só no bloco "Reservado ao Fisco" (na tabela são valores em R$) -----
        var fiscoIdx = norm.IndexOf("RESERVADO AO FISCO", StringComparison.Ordinal);
        var fisco = fiscoIdx >= 0 ? norm.Substring(fiscoIdx, Math.Min(400, norm.Length - fiscoIdx)) : norm;
        var pisValue = BillParsing.PercentAfter(fisco, @"PIS", 30);
        var cofinsValue = BillParsing.PercentAfter(fisco, @"COFINS", 30);
        // ICMS: da linha de energia, ou do Fisco quando a linha não trouxe.
        icms ??= BillParsing.PercentAfter(fisco, @"ICMS", 89);

        // ----- bandeira: "DEZ/23 BAND. VERDE - JAN/24 BAND. VERDE." em Informações Gerais; vale o último mês -----
        var flagMonths = new List<(string Flag, string Month, int Index)>();
        var generalIdx = norm.IndexOf("INFORMACOES GERAIS", StringComparison.Ordinal);
        var flagRegion = generalIdx >= 0 ? norm.Substring(generalIdx, Math.Min(500, norm.Length - generalIdx)) : norm;
        var flagBase = generalIdx >= 0 ? generalIdx : 0;
        foreach (Match fm in Regex.Matches(flagRegion, @"(JAN|FEV|MAR|ABR|MAI|JUN|JUL|AGO|SET|OUT|NOV|DEZ)/(\d{2})\s+(?:BAND\.?|BANDEIRA)\s+(VERDE|AMARELA|VERMELHA)"))
        {
            if (BillParsing.FlagCode(fm.Groups[3].Value) is { } code)
                flagMonths.Add((code, fm.Groups[1].Value + "/" + fm.Groups[2].Value, flagBase + fm.Index));
        }
        string? activeFlag = null;
        int redLevel = 1;
        string? mixedNote = null;
        double? mixedKwh = null;
        if (flagMonths.Count > 0)
        {
            var lastMatch = flagMonths[^1];
            activeFlag = lastMatch.Flag;
            redLevel = BillParsing.RedLevelNear(norm, lastMatch.Index);
            var distinct = flagMonths.Select(f => f.Flag).Distinct().ToList();
            if (distinct.Count > 1)
            {
                var others = flagMonths.Where(f => f.Flag != activeFlag)
                    .Select(f => $"{BillParsing.FlagDisplay(f.Flag)} ({f.Month})").Distinct();
                mixedNote = "Parte do ciclo foi " + string.Join(", ", others) +
                    $"; a bandeira em vigor no fim do ciclo é {BillParsing.FlagDisplay(activeFlag)}.";
            }
        }
        else
        {
            // Sem o texto por mês: linha de adicional ou "BANDEIRA ... COR".
            var add = Regex.Match(norm, @"ADICIONAL\s+(?:DE\s+)?(?:BAND\.?|BANDEIRA)\s+(VERDE|AMARELA|VERMELHA)");
            if (!add.Success)
                add = Regex.Match(norm, @"BANDEIRA.{0,40}?(VERDE|AMARELA|VERMELHA)", RegexOptions.Singleline);
            if (add.Success)
            {
                activeFlag = BillParsing.FlagCode(add.Groups[1].Value);
                redLevel = BillParsing.RedLevelNear(norm, add.Index + add.Length);
            }
        }
        // kWh sob a outra bandeira, quando a linha do adicional traz.
        var addKwh = Regex.Match(norm, @"ADICIONAL\s+(?:DE\s+)?(?:BAND\.?|BANDEIRA)\s+(AMARELA|VERMELHA)\s+KWH\s+([\d\.,]+)");
        if (addKwh.Success && BillParsing.Num(addKwh.Groups[2].Value) is { } kwh && kwh > 0)
        {
            mixedKwh = kwh;
            if (mixedNote is not null)
                mixedNote = mixedNote.Replace("; a bandeira",
                    $", {kwh.ToString("0.#", CultureInfo.GetCultureInfo("pt-BR"))} kWh; a bandeira");
        }

        return result with
        {
            // Cemig não separa TUSD/TE no residencial: a tarifa é a "Tarifa Unit." (ou a ponderada das faixas).
            TusdRsKwh = null,
            TeRsKwh = null,
            TariffRsKwh = tariff,
            IcmsPercent = icms,
            PisPercent = pisValue,
            CofinsPercent = cofinsValue,
            PisCofinsPercent = pisValue is { } pv && cofinsValue is { } cv ? pv + cv : null,
            ActiveFlag = activeFlag,
            RedFlagLevel = redLevel,
            ConsumptionKwh = consumption is > 0 and < 100000 ? consumption : null,
            PreviousReadingDate = prev,
            LastReadingDate = last,
            NextReadingDate = next,
            MixedFlagKwh = mixedKwh,
            MixedFlagNote = mixedNote,
        };
    }
}

/// <summary>
/// Parser do modelo Light (conta padrão A4 ou LIS/OSB, RJ). A tarifa sem tributos é a coluna
/// "Tarifa uni." de cada linha; TE e TUSD vêm em linhas próprias; PIS/COFINS em % no bloco "Tributos".
/// PROVISÓRIO: os rótulos literais das linhas de TE/TUSD e a apresentação da bandeira não foram
/// confirmados em texto (o modelo oficial é um gabarito em branco) — validar com uma conta real.
/// Quando só uma das duas linhas é encontrada, a tarifa fica sem preencher (não se soma parcial).
/// </summary>
public static class LightBillParser
{
    public const string DistributorId = "light";
    public const string DistributorName = "Light";

    public static BillImportResult Parse(string text)
    {
        var norm = DistributorRegistry.Normalize(text);
        var result = new BillImportResult { DistributorId = DistributorId, DistributorName = DistributorName };

        // Rótulos PROVISÓRIOS: "TUSD" e "TE" como palavra isolada na linha do item.
        var tusd = BillParsing.ItemRow(norm, @"\bTUSD\b");
        var te = BillParsing.ItemRow(norm, @"\bTE\b");
        double? tusdValue = tusd.Tariff;
        double? teValue = te.Tariff;
        double? consumption = tusd.Quantity ?? te.Quantity;
        double? icms = tusd.Icms ?? te.Icms;

        // Sem linhas separadas: uma só linha de energia usa a "Tarifa uni." dela como tarifa única.
        double? singleTariff = null;
        if (tusdValue is null && teValue is null)
        {
            var single = BillParsing.ItemRow(norm, @"ENERGIA\s+ELETRICA");
            singleTariff = single.Tariff;
            consumption = single.Quantity;
            icms = single.Icms;
        }

        // PIS/COFINS em % no bloco "Tributos" ("PIS/PASEP base alíquota valor").
        var pisValue = BillParsing.PercentAfter(norm, @"PIS/PASEP", 30);
        var cofinsValue = BillParsing.PercentAfter(norm, @"COFINS", 30);

        // Bandeira: procura "BANDEIRA ... COR" nas mensagens e "ADICIONAL ... COR" nos itens;
        // ausente -> null (o rótulo exato ainda não foi confirmado).
        string? activeFlag = null;
        int redLevel = 1;
        var flagMatch = Regex.Match(norm, @"BANDEIRA.{0,80}?(VERDE|AMARELA|VERMELHA)", RegexOptions.Singleline);
        if (!flagMatch.Success)
            flagMatch = Regex.Match(norm, @"ADICIONAL.{0,40}?(VERDE|AMARELA|VERMELHA)", RegexOptions.Singleline);
        if (flagMatch.Success)
        {
            activeFlag = BillParsing.FlagCode(flagMatch.Groups[1].Value);
            redLevel = BillParsing.RedLevelNear(norm, flagMatch.Index + flagMatch.Length);
        }

        var dates = BillParsing.ReadingDates(norm, "DATAS DE LEITURAS");

        return result with
        {
            TusdRsKwh = tusdValue,
            TeRsKwh = teValue,
            TariffRsKwh = singleTariff ?? (tusdValue is { } tu && teValue is { } tv ? tu + tv : null),
            IcmsPercent = icms,
            PisPercent = pisValue,
            CofinsPercent = cofinsValue,
            PisCofinsPercent = pisValue is { } pv && cofinsValue is { } cv ? pv + cv : null,
            ActiveFlag = activeFlag,
            RedFlagLevel = redLevel,
            ConsumptionKwh = consumption is > 0 and < 100000 ? consumption : null,
            PreviousReadingDate = dates.Prev,
            LastReadingDate = dates.Last,
            NextReadingDate = dates.Next,
        };
    }
}

/// <summary>
/// Parser do modelo Enel (SP, RJ e CE — mesmo esqueleto, rótulos diferentes por estado).
/// SP: linhas "0605 USO SIST. DISTR (TUSD)" e "0601 ENERGIA (TE)"; as tarifas sem impostos vêm
/// da linha de rodapé "Tarifas aplicadas (sem impostos) X (TUSD) Y (TE)". CE: rótulos "Energia
/// Ativa Fornecida TE/TUSD" e a tarifa sem tributos é a coluna "Tarifa unit". A bandeira vem de
/// "MENSAGENS IMPORTANTES": linha única (SP) ou períodos por data (CE, vigente = último dia do ciclo).
/// </summary>
public static class EnelBillParser
{
    public const string DistributorId = "enel";
    public const string DistributorName = "Enel";

    public static BillImportResult Parse(string text)
    {
        var norm = DistributorRegistry.Normalize(text);
        var result = new BillImportResult { DistributorId = DistributorId, DistributorName = DistributorName };

        // 1) Rodapé SP: "TARIFAS APLICADAS (SEM IMPOSTOS) 0,39603 (TUSD) 0,26046 (TE)".
        var footer = Regex.Match(norm, @"TARIFAS\s+APLICADAS\s*\(SEM\s+IMPOSTOS\)\s+([\d\.,]+)\s*\(TUSD\)\s+([\d\.,]+)\s*\(TE\)");
        double? tusdValue = footer.Success ? BillParsing.Num(footer.Groups[1].Value) : null;
        double? teValue = footer.Success ? BillParsing.Num(footer.Groups[2].Value) : null;

        // 2) Formato CE: "ENERGIA ATIVA FORNECIDA TUSD/TE" com coluna "Tarifa unit" (último número da linha).
        double? consumption = null, icms = null;
        if (tusdValue is null || teValue is null)
        {
            var tusdRow = BillParsing.ItemRow(norm, @"ENERGIA\s+ATIVA\s+FORNECIDA\s*[-–]?\s*TUSD\b");
            var teRow = BillParsing.ItemRow(norm, @"ENERGIA\s+ATIVA\s+FORNECIDA\s*[-–]?\s*TE\b");
            tusdValue ??= tusdRow.Tariff;
            teValue ??= teRow.Tariff;
            consumption = tusdRow.Quantity ?? teRow.Quantity;
            icms = tusdRow.Icms ?? teRow.Icms;
        }

        // 3) Quantidade (SP): linhas 0605/0601 — só a quantidade interessa (a tarifa da tabela é COM ICMS).
        if (consumption is null)
        {
            var q = Regex.Match(norm, @"(?:0605\s+)?USO\s+SIST\.?\s+DISTR\s*\(TUSD\)\s+([\d\.,]+)");
            if (!q.Success) q = Regex.Match(norm, @"(?:0601\s+)?ENERGIA\s*\(TE\)\s+([\d\.,]+)");
            if (q.Success) consumption = BillParsing.Num(q.Groups[1].Value);
        }
        if (consumption is null)
        {
            var c = Regex.Match(norm, @"CONSUMO\s+FATURADO\s*\(?KWH\)?\s+([\d\.,]+)");
            if (c.Success) consumption = BillParsing.Num(c.Groups[1].Value);
        }

        // 4) Impostos: % na descrição da linha ("0699 PIS/PASEP (0,41%)") ou na tabela de tributos.
        var pisValue = BillParsing.PercentAfter(norm, @"PIS/PASEP", 30);
        var cofinsValue = BillParsing.PercentAfter(norm, @"COFINS", 30);
        icms ??= BillParsing.PercentAfter(norm, @"ICMS", 89);

        // 5) Bandeira: SP — "BANDEIRA(S) TARIFARIA(S) APLICADA(S) NO MES: COR"; CE — períodos com datas.
        string? activeFlag = null;
        int redLevel = 1;
        string? mixedNote = null;
        double? mixedKwh = null;
        var spFlag = Regex.Match(norm, @"BANDEIRA(?:\(S\))?\s+TARIFARIA(?:\(S\))?\s+APLICADA(?:\(S\))?\s+NO\s+MES\s*:?\s*(VERDE|AMARELA|VERMELHA)");
        if (spFlag.Success)
        {
            activeFlag = BillParsing.FlagCode(spFlag.Groups[1].Value);
            redLevel = BillParsing.RedLevelNear(norm, spFlag.Index + spFlag.Length);
        }
        else
        {
            // CE: "PERIODOS: BAND. TARIF.: VERDE : 24/04 - 30/04 AMARELA : 01/05 - 22/05" — vigente = último período.
            var periods = new List<(string Flag, string Start, string End)>();
            foreach (Match pm in Regex.Matches(norm, @"(VERDE|AMARELA|VERMELHA)\s*:\s*(\d{2}/\d{2})\s*-\s*(\d{2}/\d{2})"))
            {
                if (BillParsing.FlagCode(pm.Groups[1].Value) is { } code)
                    periods.Add((code, pm.Groups[2].Value, pm.Groups[3].Value));
            }
            if (periods.Count > 0)
            {
                var lastPeriod = periods[^1];
                activeFlag = lastPeriod.Flag;
                // kWh sob a outra bandeira, quando a linha do adicional traz.
                var add = Regex.Match(norm, @"ADICIONAL\s+(?:DE\s+)?(?:BAND\.?|BANDEIRA)\s+(AMARELA|VERMELHA)\s+KWH\s+([\d\.,]+)");
                if (add.Success && BillParsing.Num(add.Groups[2].Value) is { } kwh && kwh > 0) mixedKwh = kwh;
                var distinct = periods.Select(p => p.Flag).Distinct().ToList();
                if (distinct.Count > 1)
                {
                    var others = periods.Where(p => p.Flag != activeFlag)
                        .Select(p => $"{BillParsing.FlagDisplay(p.Flag)} ({p.Start} a {p.End})").Distinct();
                    mixedNote = "Parte do ciclo foi " + string.Join(", ", others)
                        + (mixedKwh is { } mk ? $", {mk.ToString("0.#", CultureInfo.GetCultureInfo("pt-BR"))} kWh" : "")
                        + $"; a bandeira em vigor no fim do ciclo é {BillParsing.FlagDisplay(activeFlag)}.";
                }
            }
        }

        // 6) Datas: "DATAS DE LEITURA: ANTERIOR ... PROXIMA LEITURA".
        var dates = BillParsing.ReadingDates(norm, "DATAS DE LEITURA");

        return result with
        {
            TusdRsKwh = tusdValue,
            TeRsKwh = teValue,
            TariffRsKwh = tusdValue is { } tu && teValue is { } tv ? tu + tv : null,
            IcmsPercent = icms,
            PisPercent = pisValue,
            CofinsPercent = cofinsValue,
            PisCofinsPercent = pisValue is { } pv && cofinsValue is { } cv ? pv + cv : null,
            ActiveFlag = activeFlag,
            RedFlagLevel = redLevel,
            ConsumptionKwh = consumption is > 0 and < 100000 ? consumption : null,
            PreviousReadingDate = dates.Prev,
            LastReadingDate = dates.Last,
            NextReadingDate = dates.Next,
            MixedFlagKwh = mixedKwh,
            MixedFlagNote = mixedNote,
        };
    }
}

/// <summary>
/// Parser do modelo Neoenergia (Coelba BA e Pernambuco PE — o MESMO modelo DANF3E unificado desde
/// 09/2025; um só parser cobre as duas, e no futuro Cosern, Elektro e Brasília). Linhas
/// "Consumo - TUSD" e "Consumo - TE"; a tarifa sem impostos é a coluna "TARIFA UNIT." (8 casas).
/// Bandeira: a frase "NA DATA DA LEITURA A BANDEIRA EM VIGOR E A <COR>" (em INFORMACOES
/// IMPORTANTES) é a regra preferencial — vale mesmo em ciclo misto, pois a data da leitura é o fim
/// do ciclo (confirmada em DANF3E reais da Coelba); sem a frase, vale a linha de adicional
/// ("ACRESCIMO BANDEIRA AMARELA", modelo antigo) e, sem ela, Verde. Sem a frase, em ciclo misto
/// a bandeira do fim do ciclo não é determinável pelo layout: a nota avisa para confirmar na
/// revisão (o campo é editável).
/// Modelo antigo (pré-09/2025) como fallback: tarifas sem impostos no bloco "Tarifas Aplicadas".
/// </summary>
public static class NeoenergiaBillParser
{
    public static BillImportResult Parse(string text, string distributorId, string distributorName)
    {
        var norm = DistributorRegistry.Normalize(text);
        var result = new BillImportResult { DistributorId = distributorId, DistributorName = distributorName };

        // Modelo novo: "CONSUMO - TUSD KWH 76 0,57337503 43,58 2,48 43,58 20 8,72 0,43260000"
        // (quant., preço com trib., valor, PIS/COFINS, base ICMS, alíq. ICMS, ICMS, TARIFA UNIT.).
        var tusd = BillParsing.ItemRow(norm, @"CONSUMO\s*-\s*TUSD");
        var te = BillParsing.ItemRow(norm, @"CONSUMO\s*-\s*TE");
        double? tusdValue = tusd.Tariff;
        double? teValue = te.Tariff;
        double? consumption = tusd.Quantity ?? te.Quantity;
        double? icms = tusd.Icms ?? te.Icms;

        // Modelo antigo: as tarifas sem impostos estão no bloco "Tarifas Aplicadas"
        // ("CONSUMO ATIVO(KWH)-TUSD 0,34515000"); a quantidade vem da linha antiga.
        if (tusdValue is null || teValue is null)
        {
            var block = Regex.Match(norm, @"TARIFAS\s+APLICADAS.*?CONSUMO\s+ATIVO\(KWH\)-TUSD\s+([\d\.,]+)", RegexOptions.Singleline);
            var blockTe = Regex.Match(norm, @"TARIFAS\s+APLICADAS.*?CONSUMO\s+ATIVO\(KWH\)-TE\s+([\d\.,]+)", RegexOptions.Singleline);
            tusdValue ??= BillParsing.Num(block.Success ? block.Groups[1].Value : null);
            teValue ??= BillParsing.Num(blockTe.Success ? blockTe.Groups[1].Value : null);
            if (consumption is null)
            {
                var q = Regex.Match(norm, @"CONSUMO\s+ATIVO\(KWH\)-TUSD\s+KWH\s+([\d\.,]+)");
                if (q.Success) consumption = BillParsing.Num(q.Groups[1].Value);
            }
        }

        // PIS/COFINS em % no bloco de tributos ("PIS base alíquota valor").
        var pisValue = BillParsing.PercentAfter(norm, @"PIS", 30);
        var cofinsValue = BillParsing.PercentAfter(norm, @"COFINS", 30);
        icms ??= BillParsing.PercentAfter(norm, @"ICMS", 89);

        // Bandeira — regra preferencial (13.10): a frase "NA DATA DA LEITURA A BANDEIRA EM VIGOR
        // E A <COR>" em INFORMACOES IMPORTANTES. A data da leitura é a leitura atual = fim do ciclo,
        // então ela diz a bandeira vigente mesmo em ciclo misto (confirmada em DANF3E reais da
        // Coelba, 04/2026, 06/2026 e 08/2026) — com ela, não há nota de "confira na revisão".
        // Fallback: a linha de adicional entre os itens ("ACRESCIMO BANDEIRA AMARELA", modelo antigo;
        // o rótulo real atual é o abreviado "ACRES. BAND. <COR>"). Sem frase e sem linha = Verde.
        string? activeFlag = "green";
        int redLevel = 1;
        string? mixedNote = null;
        var phrase = Regex.Match(norm, @"NA DATA DA LEITURA A BANDEIRA EM VIGOR E A (VERDE|AMARELA|VERMELHA)");
        if (phrase.Success && BillParsing.FlagCode(phrase.Groups[1].Value) is { } phraseCode)
        {
            activeFlag = phraseCode;
            redLevel = BillParsing.RedLevelNear(norm, phrase.Index + phrase.Length);
        }
        // Fallback: a linha de adicional entre os itens — o rótulo real atual é o abreviado
        // "ACRES. BAND. <COR>" (Brasília JUL/2026, PE JUN/2026, Coelba AGO–SET/2026); o padrão
        // antigo "ACRESCIMO BANDEIRA <COR>" continua valendo para compatibilidade.
        else
        {
            var flagMatch = Regex.Match(norm, @"(?:ACRESCIMO|ADICIONAL|ACRES\.?)\s+(?:DE\s+)?(?:BAND\.?|BANDEIRA)\s+(VERDE|AMARELA|VERMELHA)");
            if (flagMatch.Success && BillParsing.FlagCode(flagMatch.Groups[1].Value) is { } flagCode)
            {
                activeFlag = flagCode;
                redLevel = BillParsing.RedLevelNear(norm, flagMatch.Index + flagMatch.Length);
                if (activeFlag != "green")
                    mixedNote = $"A conta traz adicional de bandeira {BillParsing.FlagDisplay(activeFlag)}. " +
                        "Se o ciclo misturou bandeiras, confira na revisão qual estava em vigor no fim do ciclo.";
            }
        }

        var dates = BillParsing.ReadingDates(norm, "DATAS DE LEITURAS");

        return result with
        {
            TusdRsKwh = tusdValue,
            TeRsKwh = teValue,
            TariffRsKwh = tusdValue is { } tu && teValue is { } tv ? tu + tv : null,
            IcmsPercent = icms,
            PisPercent = pisValue,
            CofinsPercent = cofinsValue,
            PisCofinsPercent = pisValue is { } pv && cofinsValue is { } cv ? pv + cv : null,
            ActiveFlag = activeFlag,
            RedFlagLevel = redLevel,
            ConsumptionKwh = consumption is > 0 and < 100000 ? consumption : null,
            PreviousReadingDate = dates.Prev,
            LastReadingDate = dates.Last,
            NextReadingDate = dates.Next,
            MixedFlagNote = mixedNote,
        };
    }
}

/// <summary>
/// Parser do modelo Copel (conta DANF3E, PR). Linhas "ENERGIA ELET CONSUMO" (TE) e
/// "ENERGIA ELET USO SISTEMA" (TUSD); a tarifa sem impostos é a última coluna (6 casas). As linhas
/// não trazem base/alíquota do ICMS — o ICMS (18% no PR) vem do bloco de tributos. A bandeira vem
/// do rodapé "Periodos Band.Tarif.: COR:dd/mm-dd/mm" (vigente = último período) e, quando não é
/// verde, da linha de adicional "ENERGIA CONS. B.&lt;COR&gt; P2". Sem PDF-modelo oficial (a estrutura
/// veio de DANF3E reais) — validar com uma conta real.
/// </summary>
public static class CopelBillParser
{
    public const string DistributorId = "copel";
    public const string DistributorName = "Copel";

    public static BillImportResult Parse(string text)
    {
        var norm = DistributorRegistry.Normalize(text);
        var result = new BillImportResult { DistributorId = DistributorId, DistributorName = DistributorName };

        // Linhas: "ENERGIA ELET CONSUMO KWH 228 0,389320 88,77 4,44 15,98 0,302140"
        // (quant., preço com trib., valor, PIS/COFINS, ICMS, tarifa sem impostos). O ItemRow devolve
        // a tarifa (último número) e a quantidade; o ICMS dele não vale aqui (não há coluna de alíquota).
        var tusd = BillParsing.ItemRow(norm, @"ENERGIA\s+ELET\s+USO\s+SISTEMA");
        var te = BillParsing.ItemRow(norm, @"ENERGIA\s+ELET\s+CONSUMO");
        double? tusdValue = tusd.Tariff;
        double? teValue = te.Tariff;
        double? consumption = tusd.Quantity ?? te.Quantity;

        // ICMS e PIS/COFINS em % no bloco de tributos ("ICMS base alíquota valor").
        double? icms = BillParsing.PercentAfter(norm, @"ICMS", 89);
        var pisValue = BillParsing.PercentAfter(norm, @"PIS", 30);
        var cofinsValue = BillParsing.PercentAfter(norm, @"COFINS", 30);

        // Bandeira: períodos no rodapé, em ordem — vigente = último período.
        string? activeFlag = null;
        int redLevel = 1;
        string? mixedNote = null;
        double? mixedKwh = null;
        var periods = new List<(string Flag, string Start, string End, bool P2)>();
        foreach (Match pm in Regex.Matches(norm, @"(VERDE|AMARELA|VERMELHA)\s*(P2)?\s*:\s*(\d{2}/\d{2})\s*-\s*(\d{2}/\d{2})"))
        {
            if (BillParsing.FlagCode(pm.Groups[1].Value) is { } code)
                periods.Add((code, pm.Groups[3].Value, pm.Groups[4].Value, pm.Groups[2].Value.Length > 0));
        }
        if (periods.Count > 0)
        {
            var lastPeriod = periods[^1];
            activeFlag = lastPeriod.Flag;
            redLevel = lastPeriod.P2 ? 2 : 1;
            var distinct = periods.Select(p => p.Flag).Distinct().ToList();
            if (distinct.Count > 1)
            {
                var others = periods.Where(p => p.Flag != activeFlag)
                    .Select(p => $"{BillParsing.FlagDisplay(p.Flag)} ({p.Start} a {p.End})").Distinct();
                mixedNote = "Parte do ciclo foi " + string.Join(", ", others)
                    + $"; a bandeira em vigor no fim do ciclo é {BillParsing.FlagDisplay(activeFlag)}.";
            }
        }
        else
        {
            // Sem o rodapé de períodos: a linha de adicional diz a bandeira (quando não é verde).
            var add = Regex.Match(norm, @"ENERGIA\s+CONS\.\s+B\.(VERDE|AMARELA|VERMELHA)(?:\s+P2)?");
            if (add.Success)
            {
                activeFlag = BillParsing.FlagCode(add.Groups[1].Value);
                redLevel = BillParsing.RedLevelNear(norm, add.Index + add.Length);
            }
        }
        // kWh sob a outra bandeira, quando a linha do adicional traz (mesmo padrão da Enel CE).
        var addKwh = Regex.Match(norm, @"ENERGIA\s+CONS\.\s+B\.(?:VERDE|AMARELA|VERMELHA)(?:\s+P2)?\s+KWH\s+([\d\.,]+)");
        if (addKwh.Success && BillParsing.Num(addKwh.Groups[1].Value) is { } kwh && kwh > 0)
        {
            mixedKwh = kwh;
            if (mixedNote is not null)
                mixedNote = mixedNote.Replace("; a bandeira",
                    $", {kwh.ToString("0.#", CultureInfo.GetCultureInfo("pt-BR"))} kWh; a bandeira");
        }

        var dates = BillParsing.ReadingDateTriple(norm);

        return result with
        {
            TusdRsKwh = tusdValue,
            TeRsKwh = teValue,
            TariffRsKwh = tusdValue is { } tu && teValue is { } tv ? tu + tv : null,
            IcmsPercent = icms,
            PisPercent = pisValue,
            CofinsPercent = cofinsValue,
            PisCofinsPercent = pisValue is { } pv && cofinsValue is { } cv ? pv + cv : null,
            ActiveFlag = activeFlag,
            RedFlagLevel = redLevel,
            ConsumptionKwh = consumption is > 0 and < 100000 ? consumption : null,
            PreviousReadingDate = dates.Prev,
            LastReadingDate = dates.Last,
            NextReadingDate = dates.Next,
            MixedFlagKwh = mixedKwh,
            MixedFlagNote = mixedNote,
        };
    }
}

/// <summary>
/// Parser do modelo CPFL Paulista (conta Série C, SP — não é DANF3E). Linhas "0605 Energia Ativa
/// Fornecida - TUSD" e "0601 Energia Ativa Fornecida - TE"; a tarifa da tabela é COM tributos — a
/// sem impostos está no bloco "Consumo" do rodapé (8 casas). A bandeira vem do rodapé "Bandeiras
/// Tarifárias (Dias)" (em ordem cronológica; vigente = última listada) e da linha "Adicional de
/// Bandeira &lt;COR&gt;". Sem PDF-modelo oficial com valores (rótulos no site oficial + contas reais) —
/// validar com uma conta real. O formato exato das datas anterior/atual na tabela do medidor também
/// é provisório (o parser aceita "LEITURA ANTERIOR/ATUAL" e, se não achar, a trinca de datas).
/// </summary>
public static class CpflPaulistaBillParser
{
    public const string DistributorId = "cpfl-paulista";
    public const string DistributorName = "CPFL Paulista";

    public static BillImportResult Parse(string text) => Parse(text, DistributorId, DistributorName);

    public static BillImportResult Parse(string text, string distributorId, string distributorName)
    {
        var norm = DistributorRegistry.Normalize(text);
        var result = new BillImportResult { DistributorId = distributorId, DistributorName = distributorName };

        // Linha 0605: "0605 ENERGIA ATIVA FORNECIDA - TUSD 08/2026 228 KWH 0,50821239 115,87 115,87
        // 18,00 20,86 ..." (mês ref., quant., tarifa com trib., valor, base ICMS, alíq. ICMS, ICMS...).
        // A tarifa da tabela é COM tributos — só a quantidade e a alíquota interessam aqui.
        var tusdRow = Regex.Match(norm,
            @"0605\s+ENERGIA\s+ATIVA\s+FORNECIDA\s*-\s*TUSD\s+\S+\s+([\d\.,]+)\s+KWH\s+([\d\.,]+)\s+([\d\.,]+)\s+([\d\.,]+)\s+([\d\.,]+)\s+([\d\.,]+)");
        double? consumption = tusdRow.Success ? BillParsing.Num(tusdRow.Groups[1].Value) : null;
        double? icms = null;
        if (tusdRow.Success)
        {
            var aliquot = BillParsing.Num(tusdRow.Groups[5].Value);
            if (aliquot is >= 0 and <= 89) icms = aliquot;
        }
        if (consumption is null)
        {
            var q = Regex.Match(norm, @"0601\s+ENERGIA\s+ATIVA\s+FORNECIDA\s*-\s*TE\s+\S+\s+([\d\.,]+)\s+KWH");
            if (q.Success) consumption = BillParsing.Num(q.Groups[1].Value);
        }

        // Tarifas sem impostos no bloco "Consumo" do rodapé ("CONSUMO KWH 228 TUSD 0,38815000 TE 0,28738000").
        double? tusdValue = null, teValue = null;
        var consumoIdx = norm.IndexOf("CONSUMO KWH", StringComparison.Ordinal);
        if (consumoIdx >= 0)
        {
            var region = norm.Substring(consumoIdx, Math.Min(200, norm.Length - consumoIdx));
            tusdValue = BillParsing.Num(Regex.Match(region, @"TUSD\s+([\d\.,]+)").Groups[1].Value);
            teValue = BillParsing.Num(Regex.Match(region, @"\bTE\s+([\d\.,]+)").Groups[1].Value);
        }

        // PIS/COFINS em % no cabeçalho das colunas ("PIS 1,22% COFINS 5,64%").
        var pisValue = BillParsing.PercentAfter(norm, @"PIS", 30);
        var cofinsValue = BillParsing.PercentAfter(norm, @"COFINS", 30);

        // Bandeira: bloco "Bandeiras Tarifárias (Dias)" em ordem cronológica — vigente = última listada.
        string? activeFlag = null;
        int redLevel = 1;
        string? mixedNote = null;
        var days = new List<(string Flag, int Days, bool P2)>();
        foreach (Match dm in Regex.Matches(norm, @"(VERDE|AMARELA|VERMELHA)\s*(P[12])?\s+(\d+)\s+DIAS"))
        {
            if (BillParsing.FlagCode(dm.Groups[1].Value) is { } code
                && int.TryParse(dm.Groups[3].Value, out var d))
                days.Add((code, d, dm.Groups[2].Value == "P2"));
        }
        if (days.Count > 0)
        {
            var lastDays = days[^1];
            activeFlag = lastDays.Flag;
            redLevel = lastDays.P2 ? 2 : 1;
            var distinct = days.Select(d => d.Flag).Distinct().ToList();
            if (distinct.Count > 1)
            {
                var others = days.Where(d => d.Flag != activeFlag)
                    .Select(d => $"{BillParsing.FlagDisplay(d.Flag)} ({d.Days} dias)").Distinct();
                mixedNote = "Parte do ciclo foi " + string.Join(", ", others)
                    + $"; a bandeira em vigor no fim do ciclo é {BillParsing.FlagDisplay(activeFlag)}.";
            }
        }
        else
        {
            // Sem o bloco de dias: a linha de adicional diz a bandeira (quando não é verde).
            var add = Regex.Match(norm, @"ADICIONAL\s+DE\s+BANDEIRA\s+(VERDE|AMARELA|VERMELHA)");
            if (add.Success)
            {
                activeFlag = BillParsing.FlagCode(add.Groups[1].Value);
                redLevel = BillParsing.RedLevelNear(norm, add.Index + add.Length);
            }
        }

        // Datas: próxima leitura no cabeçalho ("LEITURA PROXIMO MES dd/mm/aaaa"); anterior e atual
        // na tabela do medidor ("LEITURA ANTERIOR dd/mm/aaaa ... LEITURA ATUAL dd/mm/aaaa").
        DateTime? prev = null, last = null, next = null;
        var meter = Regex.Match(norm, @"LEITURA\s+ANTERIOR\s+(\d{2}/\d{2}/\d{4}).{0,120}?LEITURA\s+ATUAL\s+(\d{2}/\d{2}/\d{4})", RegexOptions.Singleline);
        if (meter.Success)
        {
            prev = BillParsing.ParseDate(meter.Groups[1].Value);
            last = BillParsing.ParseDate(meter.Groups[2].Value);
            if (last is not null && prev is not null && last <= prev) { prev = null; last = null; }
        }
        var nextMatch = Regex.Match(norm, @"LEITURA\s+PROXIMO\s+MES\s+(\d{2}/\d{2}/\d{4})");
        if (nextMatch.Success) next = BillParsing.ParseDate(nextMatch.Groups[1].Value);
        if (prev is null || last is null)
        {
            var triple = BillParsing.ReadingDateTriple(norm);
            prev ??= triple.Prev;
            last ??= triple.Last;
            next ??= triple.Next;
        }
        if (next is not null && last is not null && next <= last) next = null;

        return result with
        {
            TusdRsKwh = tusdValue,
            TeRsKwh = teValue,
            TariffRsKwh = tusdValue is { } tu && teValue is { } tv ? tu + tv : null,
            IcmsPercent = icms,
            PisPercent = pisValue,
            CofinsPercent = cofinsValue,
            PisCofinsPercent = pisValue is { } pv && cofinsValue is { } cv ? pv + cv : null,
            ActiveFlag = activeFlag,
            RedFlagLevel = redLevel,
            ConsumptionKwh = consumption is > 0 and < 100000 ? consumption : null,
            PreviousReadingDate = prev,
            LastReadingDate = last,
            NextReadingDate = next,
            MixedFlagKwh = null,
            MixedFlagNote = mixedNote,
        };
    }
}

/// <summary>
/// Parser do modelo Celesc (nota fiscal NF3e, SC). Linhas "Consumo TE" e "Consumo TUSD" — casar
/// pela DESCRIÇÃO, não pelo código (os códigos (0D)/(0P) etc. variam); a tarifa sem impostos é a
/// última coluna (6 casas). Peculiaridade de SC: o ICMS tem duas faixas (12% até 150 kWh, 17%
/// acima) e o consumo é dividido em duas linhas de mesma descrição — o parser SOMA as linhas
/// (quantidade e valores) e usa a média ponderada por kWh das alíquotas como ICMS único (o programa
/// só guarda um %). A bandeira vem em linhas próprias com a tarifa ANEEL; com uma só linha não há
/// ambiguidade; em ciclo misto (duas cores) a ordem do bloco "Etapa" NÃO é cronológica, então a
/// bandeira do último dia não é determinável — fica null para confirmar na revisão (que já é
/// editável), com a nota dizendo os dias de cada bandeira. Sem PDF-modelo oficial (estrutura veio
/// de contas reais) — validar com uma conta real.
/// </summary>
public static class CelescBillParser
{
    public const string DistributorId = "celesc";
    public const string DistributorName = "Celesc";

    // Tarifa ANEEL sem tributos da Vermelha patamar 2 (R$/kWh): a Vermelha P2 se reconhece pela
    // tarifa da linha; P1 é o padrão.
    private const double RedP2Rate = 0.07877;

    public static BillImportResult Parse(string text)
    {
        var norm = DistributorRegistry.Normalize(text);
        var result = new BillImportResult { DistributorId = DistributorId, DistributorName = DistributorName };

        // Soma as linhas de mesma descrição (faixas de ICMS): "(0D) CONSUMO TE KWH 150 0,397710
        // 59,66 2,98 59,66 12 7,16 0,321930" (quant., preço com trib., valor, PIS/COFINS, base
        // ICMS, alíq. ICMS, ICMS, tarifa sem impostos). O "KWH" depois do rótulo é obrigatório:
        // sem ele, o bloco LEGENDA ("(0P) CONSUMO TE | ... | (75) BANDEIRA AMARELA") casaria
        // e somaria o "75" do código como se fosse consumo.
        (double? Quantity, double? Tariff, double? IcmsWeighted) SumRows(string labelPattern)
        {
            double quantity = 0, weightedIcms = 0, weightedKwh = 0;
            double? tariff = null;
            foreach (Match m in Regex.Matches(norm, labelPattern + @"\s+KWH\s+((?:[\d\.,]+\s+){0,8}[\d\.,]+)"))
            {
                if (BillParsing.NumberRun(m.Groups[1].Value) is not { } nums || nums.Count == 0) continue;
                quantity += nums[0];
                tariff ??= nums[^1];
                if (nums.Count >= 6 && nums[^3] is >= 0 and <= 30)
                {
                    weightedIcms += nums[0] * nums[^3];
                    weightedKwh += nums[0];
                }
            }
            double? icms = weightedKwh > 0 ? Math.Round(weightedIcms / weightedKwh, 2) : null;
            return (quantity > 0 ? quantity : null, tariff, icms);
        }

        var te = SumRows(@"CONSUMO\s+TE\b");
        var tusd = SumRows(@"CONSUMO\s+TUSD\b");
        double? tusdValue = tusd.Tariff;
        double? teValue = te.Tariff;
        double? consumption = te.Quantity ?? tusd.Quantity;
        double? icms = te.IcmsWeighted ?? tusd.IcmsWeighted;

        // PIS/COFINS em % no bloco de tributos.
        var pisValue = BillParsing.PercentAfter(norm, @"PIS", 30);
        var cofinsValue = BillParsing.PercentAfter(norm, @"COFINS", 30);
        icms ??= BillParsing.PercentAfter(norm, @"ICMS", 89);

        // Bandeira: linhas "(75) BAND AMARELA" / "(2U) BAND. VERMELHA" com a tarifa ANEEL (último
        // número da linha). Uma só cor = bandeira ativa; duas cores = ciclo misto, fica para confirmar.
        var flagLines = new List<(string Flag, double Rate)>();
        foreach (Match fm in Regex.Matches(norm, @"(?:BAND\.?|BANDEIRA)\s+(AMARELA|VERMELHA)\s+KWH\s+((?:[\d\.,]+\s+){0,7}[\d\.,]+)"))
        {
            if (BillParsing.FlagCode(fm.Groups[1].Value) is not { } code) continue;
            if (BillParsing.NumberRun(fm.Groups[2].Value) is not { } nums || nums.Count == 0) continue;
            flagLines.Add((code, nums[^1]));
        }
        string? activeFlag = null;
        int redLevel = 1;
        string? mixedNote = null;
        var distinctFlags = flagLines.Select(f => f.Flag).Distinct().ToList();
        if (distinctFlags.Count == 1)
        {
            activeFlag = distinctFlags[0];
            if (activeFlag == "red" && flagLines.Any(f => Math.Abs(f.Rate - RedP2Rate) < 1e-6)) redLevel = 2;
        }
        else if (distinctFlags.Count > 1)
        {
            // Ciclo misto: a ordem do bloco "Etapa" não é cronológica, então a bandeira do último dia
            // não é determinável — fica null para confirmar na revisão, com os dias de cada bandeira.
            var etapas = new List<(string Flag, int Days)>();
            foreach (Match em in Regex.Matches(norm, @"(VERDE|AMARELA|VERMELHA)(?:\s*-\s*PATAMAR\s*[12])?\s+R\$\s*([\d\.,]+)\s+(\d+)"))
            {
                if (BillParsing.FlagCode(em.Groups[1].Value) is { } code && int.TryParse(em.Groups[3].Value, out var d))
                    etapas.Add((code, d));
            }
            var parts = etapas.Count > 0
                ? etapas.Select(e => $"{BillParsing.FlagDisplay(e.Flag)} ({e.Days} dias)")
                : distinctFlags.Select(f => BillParsing.FlagDisplay(f));
            mixedNote = "O ciclo misturou bandeiras (" + string.Join(", ", parts) +
                "); confira na revisão qual estava em vigor no fim do ciclo.";
        }
        else
        {
            // Sem linha de bandeira = Verde (mês verde não traz adicional).
            activeFlag = "green";
        }

        var dates = BillParsing.ReadingDateTriple(norm);

        return result with
        {
            TusdRsKwh = tusdValue,
            TeRsKwh = teValue,
            TariffRsKwh = tusdValue is { } tu && teValue is { } tv ? tu + tv : null,
            IcmsPercent = icms,
            PisPercent = pisValue,
            CofinsPercent = cofinsValue,
            PisCofinsPercent = pisValue is { } pv && cofinsValue is { } cv ? pv + cv : null,
            ActiveFlag = activeFlag,
            RedFlagLevel = redLevel,
            ConsumptionKwh = consumption is > 0 and < 100000 ? consumption : null,
            PreviousReadingDate = dates.Prev,
            LastReadingDate = dates.Last,
            NextReadingDate = dates.Next,
            MixedFlagNote = mixedNote,
        };
    }
}

/// <summary>
/// Parser do modelo RGE (conta DANF3E Série 0, RS — mesmo grupo da CPFL Paulista, mas layout
/// próprio, NÃO o Série C dela). Linhas "Consumo Uso Sistema [KWh]-TUSD" e "Consumo - TE" (ou
/// "Custo Disp Uso Sistema TUSD" / "Disp Sistema-TE" quando o consumo medido fica abaixo do
/// mínimo); a tarifa sem impostos é a PRIMEIRA coluna de tarifa (8 casas) — a segunda é com
/// tributos e a última é o COFINS, então o ItemRow (que usa a última) não serve aqui. A alíquota
/// do ICMS vem impressa por linha (12% até 50 kWh, 17% acima, no residencial); em contas emitidas
/// antes de 10/02/2023 a TUSD não tinha ICMS. A linha de datas traz atual | anterior | nº de dias
/// (ordem inversa à da Copel/Celesc) e a próxima leitura vem em linha própria. A bandeira vem do
/// bloco junto ao medidor "<COR> <N> DIAS" (ordem cronológica; vigente = última linha) e, sem ele,
/// da linha de adicional ("Adicional de Bandeira <COR>" ou "Adicional D Sist Band <COR>" no custo
/// de disponibilidade). Sem PDF-modelo oficial (estrutura veio de DANF3E reais 2023–2026) e sem
/// conta de ciclo misto vista — validar com uma conta real.
/// </summary>
public static class RgeBillParser
{
    public const string DistributorId = "rge";
    public const string DistributorName = "RGE";

    public static BillImportResult Parse(string text)
    {
        var norm = DistributorRegistry.Normalize(text);
        var result = new BillImportResult { DistributorId = DistributorId, DistributorName = DistributorName };

        // Linha de item: rótulo, mês de referência (AGO/26), unidade (KWH) e a sequência de números
        // (quant., tarifa sem impostos, tarifa com tributos, valor, base ICMS, alíq. ICMS, ICMS,
        // PIS, COFINS). O mês de referência tem dígitos ("AGO/26") — o ItemRow casaria o "26" como
        // se fosse o primeiro número; o mês e o KWH são consumidos explicitamente aqui.
        (double? Quantity, double? Tariff, double? Icms) Row(string labelPattern)
        {
            var m = Regex.Match(norm, labelPattern + @"(?:\s+\S{1,10})?\s+KWH\s+((?:[\d\.,]+\s+){0,8}[\d\.,]+)");
            if (!m.Success) return (null, null, null);
            if (BillParsing.NumberRun(m.Groups[1].Value) is not { } nums || nums.Count == 0) return (null, null, null);
            double? tariff = nums.Count >= 2 ? nums[1] : null;
            double? icms = null;
            if (nums.Count >= 9 && nums[5] is >= 0 and <= 89) icms = nums[5];
            return (nums[0], tariff, icms);
        }

        var tusd = Row(@"CONSUMO\s+USO\s+SISTEMA\s+\[KWH\]\s*-\s*TUSD");
        if (tusd.Quantity is null) tusd = Row(@"CUSTO\s+DISP\s+USO\s+SISTEMA\s+TUSD");
        var te = Row(@"CONSUMO\s*-\s*TE");
        if (te.Quantity is null) te = Row(@"DISP\s+SISTEMA\s*-\s*TE");
        double? tusdValue = tusd.Tariff;
        double? teValue = te.Tariff;
        double? consumption = tusd.Quantity ?? te.Quantity;
        double? icms = tusd.Icms ?? te.Icms;

        // PIS/COFINS em % no bloco de tributos ("PIS/PASEP base alíquota valor").
        var pisValue = BillParsing.PercentAfter(norm, @"PIS(?:/PASEP)?", 30);
        var cofinsValue = BillParsing.PercentAfter(norm, @"COFINS", 30);
        icms ??= BillParsing.PercentAfter(norm, @"ICMS", 89);

        // Bandeira: bloco "<COR> <N> DIAS" junto ao medidor, em ordem cronológica — vigente = última
        // linha (a soma das linhas é o nº de dias do ciclo). Fallback: a linha de adicional.
        string? activeFlag = null;
        int redLevel = 1;
        string? mixedNote = null;
        var days = new List<(string Flag, int Days, bool P2)>();
        foreach (Match dm in Regex.Matches(norm, @"(VERDE|AMARELA|VERMELHA)\s*(P[12])?\s+(\d+)\s+DIAS"))
        {
            if (BillParsing.FlagCode(dm.Groups[1].Value) is { } code
                && int.TryParse(dm.Groups[3].Value, out var d))
                days.Add((code, d, dm.Groups[2].Value == "P2"));
        }
        if (days.Count > 0)
        {
            var lastDays = days[^1];
            activeFlag = lastDays.Flag;
            redLevel = lastDays.P2 ? 2 : 1;
            var distinct = days.Select(d => d.Flag).Distinct().ToList();
            if (distinct.Count > 1)
            {
                var others = days.Where(d => d.Flag != activeFlag)
                    .Select(d => $"{BillParsing.FlagDisplay(d.Flag)} ({d.Days} dias)").Distinct();
                mixedNote = "Parte do ciclo foi " + string.Join(", ", others)
                    + $"; a bandeira em vigor no fim do ciclo é {BillParsing.FlagDisplay(activeFlag)}.";
            }
        }
        else
        {
            var add = Regex.Match(norm, @"ADICIONAL\s+(?:DE\s+)?(?:BAND\.?|BANDEIRA)\s+(VERDE|AMARELA|VERMELHA)");
            if (!add.Success)
                add = Regex.Match(norm, @"ADICIONAL\s+D\s+SIST\s+BAND\s+(VERDE|AMARELA|VERMELHA)");
            if (add.Success)
            {
                activeFlag = BillParsing.FlagCode(add.Groups[1].Value);
                redLevel = BillParsing.RedLevelNear(norm, add.Index + add.Length);
            }
            else
            {
                // Sem bloco de dias e sem linha de adicional = Verde (mês verde não traz adicional).
                activeFlag = "green";
            }
        }

        // Datas: a linha traz atual | anterior | nº de dias (ordem inversa à da Copel/Celesc) e a
        // próxima leitura vem em linha própria ("PROXIMA LEITURA dd/mm/aaaa"). A ordem é conferida
        // pela conta (atual − anterior = dias); datas soltas (vencimento etc.) não fecham a conta.
        DateTime? prev = null, last = null, next = null;
        var allDates = Regex.Matches(norm, @"\d{2}/\d{2}/\d{4}").Cast<Match>().ToList();
        for (var i = 0; i + 1 < allDates.Count; i++)
        {
            if (BillParsing.ParseDate(allDates[i].Value) is not { } d1
                || BillParsing.ParseDate(allDates[i + 1].Value) is not { } d2) continue;
            var afterStart = allDates[i + 1].Index + allDates[i + 1].Length;
            var after = norm.Substring(afterStart, Math.Min(40, norm.Length - afterStart));
            // O nº de dias é um número solto (não o dia de uma data: sem "/" ao lado).
            var daysMatch = Regex.Match(after, @"(?<!/)\b(\d{1,2})\b(?!/)");
            if (!daysMatch.Success || !int.TryParse(daysMatch.Groups[1].Value, out var cycleDays)) continue;
            if ((d1 - d2).Days == cycleDays) { last = d1; prev = d2; break; }
        }
        var nextMatch = Regex.Match(norm, @"PROXIMA\s+LEITURA\s+(\d{2}/\d{2}/\d{4})");
        if (nextMatch.Success) next = BillParsing.ParseDate(nextMatch.Groups[1].Value);
        if (prev is null || last is null)
        {
            var triple = BillParsing.ReadingDateTriple(norm);
            prev ??= triple.Prev;
            last ??= triple.Last;
            next ??= triple.Next;
        }
        if (next is not null && last is not null && next <= last) next = null;

        return result with
        {
            TusdRsKwh = tusdValue,
            TeRsKwh = teValue,
            TariffRsKwh = tusdValue is { } tu && teValue is { } tv ? tu + tv : null,
            IcmsPercent = icms,
            PisPercent = pisValue,
            CofinsPercent = cofinsValue,
            PisCofinsPercent = pisValue is { } pv && cofinsValue is { } cv ? pv + cv : null,
            ActiveFlag = activeFlag,
            RedFlagLevel = redLevel,
            ConsumptionKwh = consumption is > 0 and < 100000 ? consumption : null,
            PreviousReadingDate = prev,
            LastReadingDate = last,
            NextReadingDate = next,
            MixedFlagNote = mixedNote,
        };
    }
}

/// <summary>
/// Parser do modelo CPFL Piratininga (conta DANF3E Série 0, SP — mesmo grupo da CPFL Paulista,
/// mas layout próprio, NÃO o Série C dela; modelado no da RGE, com os mesmos rótulos
/// "Consumo Uso Sistema [KWh]-TUSD" / "Consumo - TE" e a mesma ordem de colunas). A tarifa sem
/// impostos é a PRIMEIRA coluna de tarifa (8 casas); a segunda é com tributos. A linha de datas
/// traz atual | anterior | nº de dias e a próxima leitura vem em linha própria ("Próxima leitura").
/// A bandeira vem só da linha de adicional ("Adicional de Bandeira <COR> JAN/26"); sem linha =
/// Verde. Ciclo misto (uma linha por cor) ainda não foi validado com conta real — com duas cores
/// a bandeira do fim do ciclo fica para confirmar na revisão. Sem PDF-modelo oficial (estrutura
/// veio de DANF3E real JAN/2026) — validar com uma conta real.
/// </summary>
public static class CpflPiratiningaBillParser
{
    public const string DistributorId = "cpfl-piratininga";
    public const string DistributorName = "CPFL Piratininga";

    public static BillImportResult Parse(string text)
    {
        var norm = DistributorRegistry.Normalize(text);
        var result = new BillImportResult { DistributorId = DistributorId, DistributorName = DistributorName };

        // Linha de item: rótulo, mês de referência (JAN/26), KWH e a sequência de números
        // (quant., tarifa sem impostos, tarifa com tributos, valor, base ICMS, alíq. ICMS, ICMS,
        // PIS, COFINS) — a mesma ordem da RGE.
        (double? Quantity, double? Tariff, double? Icms) Row(string labelPattern)
        {
            var m = Regex.Match(norm, labelPattern + @"(?:\s+\S{1,10})?\s+KWH\s+((?:[\d\.,]+\s+){0,8}[\d\.,]+)");
            if (!m.Success) return (null, null, null);
            if (BillParsing.NumberRun(m.Groups[1].Value) is not { } nums || nums.Count == 0) return (null, null, null);
            double? tariff = nums.Count >= 2 ? nums[1] : null;
            double? icms = null;
            if (nums.Count >= 9 && nums[5] is >= 0 and <= 89) icms = nums[5];
            return (nums[0], tariff, icms);
        }

        var tusd = Row(@"CONSUMO\s+USO\s+SISTEMA\s+\[KWH\]\s*-\s*TUSD");
        var te = Row(@"CONSUMO\s*-\s*TE");
        double? tusdValue = tusd.Tariff;
        double? teValue = te.Tariff;
        double? consumption = tusd.Quantity ?? te.Quantity;
        double? icms = tusd.Icms ?? te.Icms;

        // PIS/COFINS em % no bloco de tributos ("PIS base alíquota valor").
        var pisValue = BillParsing.PercentAfter(norm, @"PIS(?:/PASEP)?", 30);
        var cofinsValue = BillParsing.PercentAfter(norm, @"COFINS", 30);
        icms ??= BillParsing.PercentAfter(norm, @"ICMS", 89);

        // Bandeira: linhas de adicional ("ADICIONAL DE BANDEIRA <COR> JAN/26", uma por cor em
        // ciclo misto). Uma só cor = bandeira ativa; duas cores = fica para confirmar na revisão;
        // sem linha = Verde.
        string? activeFlag = null;
        int redLevel = 1;
        string? mixedNote = null;
        var flagColors = new List<string>();
        foreach (Match fm in Regex.Matches(norm, @"ADICIONAL\s+(?:DE\s+)?(?:BAND\.?|BANDEIRA)\s+(VERDE|AMARELA|VERMELHA)"))
        {
            if (BillParsing.FlagCode(fm.Groups[1].Value) is { } code && !flagColors.Contains(code))
                flagColors.Add(code);
        }
        if (flagColors.Count == 1)
        {
            activeFlag = flagColors[0];
            // O rótulo não traz o patamar da Vermelha — RedFlagLevel fica 1.
        }
        else if (flagColors.Count > 1)
        {
            mixedNote = "O ciclo misturou bandeiras (" + string.Join(", ", flagColors.Select(BillParsing.FlagDisplay)) +
                "); confira na revisão qual estava em vigor no fim do ciclo.";
        }
        else
        {
            activeFlag = "green";
        }

        // Datas: a linha traz atual | anterior | nº de dias (ordem inversa à da Copel/Celesc) e a
        // próxima leitura vem em linha própria ("PROXIMA LEITURA dd/mm/aaaa"). A ordem é conferida
        // pela conta (atual − anterior = dias); datas soltas não fecham a conta.
        DateTime? prev = null, last = null, next = null;
        var allDates = Regex.Matches(norm, @"\d{2}/\d{2}/\d{4}").Cast<Match>().ToList();
        for (var i = 0; i + 1 < allDates.Count; i++)
        {
            if (BillParsing.ParseDate(allDates[i].Value) is not { } d1
                || BillParsing.ParseDate(allDates[i + 1].Value) is not { } d2) continue;
            var afterStart = allDates[i + 1].Index + allDates[i + 1].Length;
            var after = norm.Substring(afterStart, Math.Min(40, norm.Length - afterStart));
            var daysMatch = Regex.Match(after, @"(?<!/)\b(\d{1,2})\b(?!/)");
            if (!daysMatch.Success || !int.TryParse(daysMatch.Groups[1].Value, out var cycleDays)) continue;
            if ((d1 - d2).Days == cycleDays) { last = d1; prev = d2; break; }
        }
        var nextMatch = Regex.Match(norm, @"PROXIMA\s+LEITURA\s+(\d{2}/\d{2}/\d{4})");
        if (nextMatch.Success) next = BillParsing.ParseDate(nextMatch.Groups[1].Value);
        if (prev is null || last is null)
        {
            var triple = BillParsing.ReadingDateTriple(norm);
            prev ??= triple.Prev;
            last ??= triple.Last;
            next ??= triple.Next;
        }
        if (next is not null && last is not null && next <= last) next = null;

        return result with
        {
            TusdRsKwh = tusdValue,
            TeRsKwh = teValue,
            TariffRsKwh = tusdValue is { } tu && teValue is { } tv ? tu + tv : null,
            IcmsPercent = icms,
            PisPercent = pisValue,
            CofinsPercent = cofinsValue,
            PisCofinsPercent = pisValue is { } pv && cofinsValue is { } cv ? pv + cv : null,
            ActiveFlag = activeFlag,
            RedFlagLevel = redLevel,
            ConsumptionKwh = consumption is > 0 and < 100000 ? consumption : null,
            PreviousReadingDate = prev,
            LastReadingDate = last,
            NextReadingDate = next,
            MixedFlagNote = mixedNote,
        };
    }
}

/// <summary>
/// Parser do modelo Equatorial (Pará, Maranhão e Goiás — o MESMO modelo DANF3E, um só parser).
/// Uma só linha de consumo ("CONSUMO (KWH)" em PA/MA, "CONSUMO KWH" em GO, maiúsculas) com
/// TE+TUSD somados: a tarifa sem impostos é a coluna "Tarifa Unit." (6 casas) e NÃO há TUSD/TE
/// separados — o resultado marca IsCombinedTariff e a tela de revisão mostra a tarifa única.
/// PA/MA trazem 6 valores por linha (quant., preço com trib., tarifa unit., PIS/COFINS, ICMS,
/// valor); GO traz 8 (quant., preço com trib., valor, PIS/COFINS, base ICMS, alíquota%, ICMS,
/// tarifa unit.) — a alíquota com % na linha é o que distingue os dois formatos. A bandeira vem
/// do bloco "PERIODOS: BAND. TARIF.:" (ordem cronológica; vigente = último período, dd/mm sem
/// ano) e, sem ele, da linha de adicional ("ADC BANDEIRA VERMELHA" em GO traz a cor no rótulo;
/// em PA o rótulo é só "ADICIONAL BANDEIRA" — sem a cor, fica para confirmar). Sem PDF-modelo
/// oficial (estrutura veio de DANF3E reais) — validar com uma conta real.
/// </summary>
public static class EquatorialBillParser
{
    public static BillImportResult Parse(string text, string distributorId, string distributorName)
    {
        var norm = DistributorRegistry.Normalize(text);
        var result = new BillImportResult { DistributorId = distributorId, DistributorName = distributorName };

        // Linha(s) de consumo (exclui "CONSUMO COMPENSADO" e "CONSUMO ISENTO", de GD — o rótulo
        // exige KWH logo depois de CONSUMO, ou a faixa da Tarifa Social logo depois dele:
        // "CONSUMO ATE 30 KWH ..." e "CONSUMO KWH ATE 30 ..."). O "KWH" solto depois do rótulo é a unidade.
        // Linhas repetidas de mesma descrição (tarifa social da AL e da CEA: várias faixas com
        // tarifas diferentes): somar o consumo e ponderar a tarifa pela média (mesmo padrão da
        // Celesc). O ICMS da linha (só no formato de GO) é o da primeira faixa que trouxer.
        double? tariff = null, icms = null;
        double totalKwh = 0, weightedTariff = 0;
        foreach (Match row in Regex.Matches(norm, @"CONSUMO\s*(?:\(?KWH\)?(?:\s+KWH)?|KWH\s+ATE\s+\d+|ATE\s+\d+\s*KWH)\s+((?:[\d\.,]+%?\s+){0,7}[\d\.,]+%?)"))
        {
            var tokens = row.Groups[1].Value.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var values = new List<double>();
            var hasPercent = false;
            double? percentValue = null;
            var ok = true;
            foreach (var tok in tokens)
            {
                var t = tok.Trim();
                var pct = t.EndsWith('%');
                if (pct) { hasPercent = true; t = t[..^1]; }
                if (BillParsing.Num(t) is not { } n) { ok = false; break; }
                if (pct) percentValue = n;
                values.Add(n);
            }
            if (!ok || values.Count == 0) continue;
            double? rowTariff = null;
            if (hasPercent && values.Count >= 8)
            {
                // GO: 8 valores, a alíquota de ICMS vem na linha (com %) e a tarifa é a última.
                rowTariff = values[^1];
                if (percentValue is >= 0 and <= 89) icms ??= percentValue;
            }
            else if (values.Count == 6)
            {
                // PA/MA: 6 valores, a tarifa é a 3ª coluna ("Tarifa Unit.").
                rowTariff = values[2];
            }
            if (rowTariff is null) continue;
            totalKwh += values[0];
            weightedTariff += values[0] * rowTariff.Value;
        }
        double? quantity = totalKwh > 0 ? totalKwh : null;
        if (totalKwh > 0) tariff = weightedTariff / totalKwh;

        // ICMS e PIS/COFINS em % no bloco de tributos ("ICMS base alíquota valor"); GO também
        // traz a alíquota na linha (lida acima) — o bloco só vale quando a linha não trouxe.
        icms ??= BillParsing.PercentAfter(norm, @"ICMS", 89);
        var pisValue = BillParsing.PercentAfter(norm, @"PIS(?:/PASEP)?", 30);
        var cofinsValue = BillParsing.PercentAfter(norm, @"COFINS", 30);

        // Bandeira: bloco "PERIODOS: BAND. TARIF.:" em ordem cronológica (vigente = último período).
        // Fallback: a linha de adicional — GO traz a cor no rótulo; PA traz só "ADICIONAL BANDEIRA"
        // (há adicional, mas a cor não dá para saber — fica null para confirmar na revisão).
        string? activeFlag = null;
        int redLevel = 1;
        string? mixedNote = null;
        var periods = new List<(string Flag, string Start, string End)>();
        foreach (Match pm in Regex.Matches(norm, @"(VERDE|AMARELA|VERMELHA)\s*:\s*(\d{2}/\d{2})\s*-\s*(\d{2}/\d{2})"))
        {
            if (BillParsing.FlagCode(pm.Groups[1].Value) is { } code)
                periods.Add((code, pm.Groups[2].Value, pm.Groups[3].Value));
        }
        if (periods.Count > 0)
        {
            activeFlag = periods[^1].Flag;
            var distinct = periods.Select(p => p.Flag).Distinct().ToList();
            if (distinct.Count > 1)
            {
                var others = periods.Where(p => p.Flag != activeFlag)
                    .Select(p => $"{BillParsing.FlagDisplay(p.Flag)} ({p.Start} a {p.End})").Distinct();
                mixedNote = "Parte do ciclo foi " + string.Join(", ", others)
                    + $"; a bandeira em vigor no fim do ciclo é {BillParsing.FlagDisplay(activeFlag)}.";
            }
        }
        else
        {
            var add = Regex.Match(norm, @"(?:ADC|ADICIONAL)\s+(?:DA\s+)?(?:BAND\.?|BANDEIRA)\s+(VERDE|AMARELA|VERMELHA)");
            if (add.Success)
            {
                activeFlag = BillParsing.FlagCode(add.Groups[1].Value);
                redLevel = BillParsing.RedLevelNear(norm, add.Index + add.Length);
            }
            else if (Regex.IsMatch(norm, @"(?:ADC|ADICIONAL)\s+(?:DA\s+)?(?:BAND\.?|BANDEIRA)\b"))
            {
                // Linha de adicional sem a cor: há adicional (não é verde), mas a cor não dá para
                // saber — fica null para confirmar na revisão.
                activeFlag = null;
            }
            else
            {
                // Sem linha de adicional = Verde (mês verde não traz adicional).
                activeFlag = "green";
            }
        }

        // Datas: "DATA DAS LEITURAS: LEITURA ANTERIOR | LEITURA ATUAL | Nº DE DIAS | PRÓXIMA LEITURA".
        var dates = BillParsing.ReadingDates(norm, "DATA DAS LEITURAS");
        if (dates.Prev is null || dates.Last is null)
        {
            var triple = BillParsing.ReadingDateTriple(norm);
            dates = (dates.Prev ?? triple.Prev, dates.Last ?? triple.Last, dates.Next ?? triple.Next);
        }

        return result with
        {
            TusdRsKwh = null,
            TeRsKwh = null,
            TariffRsKwh = tariff,
            IsCombinedTariff = true,
            IcmsPercent = icms,
            PisPercent = pisValue,
            CofinsPercent = cofinsValue,
            PisCofinsPercent = pisValue is { } pv && cofinsValue is { } cv ? pv + cv : null,
            ActiveFlag = activeFlag,
            RedFlagLevel = redLevel,
            ConsumptionKwh = quantity is > 0 and < 100000 ? quantity : null,
            PreviousReadingDate = dates.Prev,
            LastReadingDate = dates.Last,
            NextReadingDate = dates.Next,
            MixedFlagNote = mixedNote,
        };
    }
}

/// <summary>
/// Parser do layout legado Série U da CEA (Amapá, conta de 2022 — NÃO é DANF3E): documento
/// "Nota Fiscal / Conta de Energia Elétrica - Série U". Os "Itens Faturados" trazem a linha
/// "Consumo &lt;kWh&gt; kWh a &lt;tarifa&gt; / &lt;tarifa&gt;" com TUSD e TE separados (nesta ordem,
/// como o bloco "Composição da Tarifa" lista "TUSD/TE") — a tarifa é a soma, sem modo combinado.
/// PIS/COFINS em % no bloco de tributos. O bloco ICMS (base/alíquota/valor) existe no layout,
/// mas a alíquota da conta de 2022 não está no documento de pesquisa — quando não vier, fica
/// null para a revisão, sem chutar. A bandeira não foi mapeada no layout Série U: fica null
/// para confirmar na revisão. Sem datas no documento — as leituras ficam null. PROVISÓRIO: a
/// migração da CEA para o modelo Equatorial (DANF3E) não está confirmada — validar com uma
/// conta real. Ver doc consolidado, seção 6.
public static class CeaSerieUParser
{
    public const string DistributorId = "equatorial-ap";
    public const string DistributorName = "Equatorial Amapá (CEA)";

    public static BillImportResult Parse(string text, string distributorId, string distributorName)
    {
        var norm = DistributorRegistry.Normalize(text);
        var result = new BillImportResult { DistributorId = distributorId, DistributorName = distributorName };

        // Linha "CONSUMO <kWh> KWH A <tarifa> / <tarifa>": TUSD e TE separados (nesta ordem).
        double? tariff = null, consumption = null, tusd = null, te = null;
        var m = Regex.Match(norm, @"CONSUMO\s+([\d\.,]+)\s+KWH\s+A\s+([\d\.,]+)\s*/\s*([\d\.,]+)");
        if (m.Success
            && BillParsing.Num(m.Groups[1].Value) is { } qty
            && BillParsing.Num(m.Groups[2].Value) is { } t1
            && BillParsing.Num(m.Groups[3].Value) is { } t2)
        {
            consumption = qty;
            tusd = t1;
            te = t2;
            tariff = t1 + t2;
        }

        var icms = BillParsing.PercentAfter(norm, @"ICMS", 89);
        var pisValue = BillParsing.PercentAfter(norm, @"PIS(?:/PASEP)?", 30);
        var cofinsValue = BillParsing.PercentAfter(norm, @"COFINS", 30);
        var dates = BillParsing.ReadingDateTriple(norm);

        return result with
        {
            TusdRsKwh = tusd,
            TeRsKwh = te,
            TariffRsKwh = tariff,
            IsCombinedTariff = false,
            IcmsPercent = icms,
            PisPercent = pisValue,
            CofinsPercent = cofinsValue,
            PisCofinsPercent = pisValue is { } pv && cofinsValue is { } cv ? pv + cv : null,
            ActiveFlag = null,
            RedFlagLevel = 1,
            ConsumptionKwh = consumption is > 0 and < 100000 ? consumption : null,
            PreviousReadingDate = dates.Prev,
            LastReadingDate = dates.Last,
            NextReadingDate = dates.Next,
            MixedFlagNote = null,
        };
    }
}

/// <summary>
/// CEA (Amapá): tentar o modelo Equatorial (DANF3E) primeiro; se ele não casar nenhuma linha
/// de consumo (a conta é o legado Série U de 2022), cair no parser Série U. A migração para o
/// modelo Equatorial não está confirmada — ver CeaSerieUParser e o doc consolidado, seção 6.
/// </summary>
public static class CeaBillParser
{
    public static BillImportResult Parse(string text)
    {
        var eq = EquatorialBillParser.Parse(text, "equatorial-ap", "Equatorial Amapá (CEA)");
        return eq.ConsumptionKwh is not null ? eq : CeaSerieUParser.Parse(text, "equatorial-ap", "Equatorial Amapá (CEA)");
    }
}

/// Parser do modelo Energisa (Mato Grosso, Paraíba, Mato Grosso do Sul, Sergipe, Sul-Sudeste,
/// Tocantins, Rondônia, Minas Rio e Acre — o MESMO modelo DANF3E do grupo, um só parser). Uma só linha de consumo ("CONSUMO EM KWH") com TE+TUSD somados: a
/// tarifa sem impostos é a coluna "Tarifa Unit." (6 casas) e NÃO há TUSD/TE separados — o
/// resultado marca IsCombinedTariff. A posição da tarifa varia: na MT/PB ela é a ÚLTIMA coluna;
/// na MS ela vem logo depois do Valor (4ª coluna) e a última é o ICMS — o parser aceita as duas
/// (a tarifa é o valor menor que o preço com tributos). Na Tarifa Social o consumo vem em faixas
/// ("CONSUMO ATE 30KWH-BR" etc., uma por faixa, cada uma com sua tarifa): o parser soma os kWh
/// e guarda a média ponderada por kWh das tarifas (mesmo padrão da Cemig/Celesc). Quando o
/// consumo medido fica abaixo do mínimo da fase não há linha de consumo: entra "CUSTO DE
/// DISPONIBILIDADE" (só valor) e o consumo é o mínimo da fase (30/50/100 kWh, conforme
/// LIGAÇÃO MONOFASICO/BIFASICO/TRIFASICO). A bandeira vem das linhas "ADIC. B. <COR>" (uma por
/// cor e, no mesmo rótulo, uma por patamar em ciclo misto); com duas cores a vigente no fim do
/// ciclo não é determinável pelo layout e fica para confirmar na revisão; sem linha = Verde.
/// As datas podem vir com a hora grudada ("00:00:00", PB/AC) — o parser tolera. Na MT os %
/// de PIS/COFINS não são impressos — ficam null (não se calcula a partir da base). Sem
/// PDF-modelo oficial (estrutura veio de DANF3E reais) — validar com uma conta real.
/// </summary>
public static class EnergisaBillParser
{
    public static BillImportResult Parse(string text, string distributorId, string distributorName)
    {
        var norm = DistributorRegistry.Normalize(text);
        // As datas da PB/AC podem vir com a hora grudada ("29/08/2024 00:00:00") — tirar os horários.
        norm = Regex.Replace(norm, @"\s*\d{2}:\d{2}:\d{2}", "");
        var result = new BillImportResult { DistributorId = distributorId, DistributorName = distributorName };

        // Linha de consumo única ou faixas da Tarifa Social (soma os kWh; tarifa = média ponderada).
        double? tariff = null, consumption = null, icms = null;
        var plain = Regex.Match(norm, @"CONSUMO\s+EM\s+KWH(?:\s+KWH)?\s+((?:[\d\.,]+\s+){0,7}[\d\.,]+)");
        if (plain.Success && BillParsing.NumberRun(plain.Groups[1].Value) is { } nums && nums.Count >= 2)
        {
            (consumption, tariff, icms) = ConsumptionNumbers(nums);
        }
        else
        {
            double weighted = 0, totalKwh = 0;
            foreach (Match b in Regex.Matches(norm, @"CONSUMO\s+(?:ATE\s+\d+\s*KWH|-\s*\d+\s+A\s*\d+\s*KWH|ACIMA\s+DE\s+\d+\s*KWH)-BR\s+KWH\s+((?:[\d\.,]+\s+){0,7}[\d\.,]+)"))
            {
                if (BillParsing.NumberRun(b.Groups[1].Value) is not { } bnums || bnums.Count < 2) continue;
                var (_, bandTariff, bandIcms) = ConsumptionNumbers(bnums);
                if (bandTariff is null) continue;
                weighted += bnums[0] * bandTariff.Value;
                totalKwh += bnums[0];
                icms ??= bandIcms;
            }
            if (totalKwh > 0)
            {
                tariff = weighted / totalKwh;
                consumption = totalKwh;
            }
        }

        // Custo de disponibilidade: sem linha de consumo, o kWh faturado é o mínimo da fase.
        if (consumption is null)
        {
            var disp = Regex.Match(norm, @"CUSTO\s+DE\s+DISPONIBILIDADE\s+((?:[\d\.,]+\s+){0,5}[\d\.,]+)");
            if (disp.Success && BillParsing.NumberRun(disp.Groups[1].Value) is { } dnums && dnums.Count >= 4)
            {
                var phase = Regex.Match(norm, @"LIGACAO:?\s*(MONOFASICO|BIFASICO|TRIFASICO)");
                consumption = phase.Success ? phase.Groups[1].Value switch
                {
                    "MONOFASICO" => 30,
                    "BIFASICO" => 50,
                    "TRIFASICO" => 100,
                    _ => null,
                } : null;
                if (dnums[3] is >= 0 and <= 89) icms = dnums[3];
            }
        }

        // PIS/COFINS em % no bloco de tributos ("PIS base alíquota valor").
        var pisValue = BillParsing.PercentAfter(norm, @"PIS(?:/PASEP)?", 30);
        var cofinsValue = BillParsing.PercentAfter(norm, @"COFINS", 30);
        icms ??= BillParsing.PercentAfter(norm, @"ICMS", 89);

        // Bandeira: linhas "ADIC. B. <COR>" (uma por cor; duas linhas de mesmo rótulo = dois
        // patamares da mesma cor). Uma só cor = bandeira ativa; duas cores = fica para confirmar.
        string? activeFlag = null;
        int redLevel = 1;
        string? mixedNote = null;
        var flagColors = new List<string>();
        foreach (Match fm in Regex.Matches(norm, @"ADIC\.\s*B\.\s+(AMARELA|VERMELHA)"))
        {
            if (BillParsing.FlagCode(fm.Groups[1].Value) is { } code && !flagColors.Contains(code))
                flagColors.Add(code);
        }
        if (flagColors.Count == 1)
        {
            activeFlag = flagColors[0];
            // O rótulo não traz o patamar da Vermelha — RedFlagLevel fica 1.
        }
        else if (flagColors.Count > 1)
        {
            mixedNote = "O ciclo misturou bandeiras (" + string.Join(", ", flagColors.Select(BillParsing.FlagDisplay)) +
                "); confira na revisão qual estava em vigor no fim do ciclo.";
        }
        else
        {
            activeFlag = "green";
        }

        var dates = BillParsing.ReadingDateTriple(norm);

        return result with
        {
            TusdRsKwh = null,
            TeRsKwh = null,
            TariffRsKwh = tariff,
            IsCombinedTariff = true,
            IcmsPercent = icms,
            PisPercent = pisValue,
            CofinsPercent = cofinsValue,
            PisCofinsPercent = pisValue is { } pv && cofinsValue is { } cv ? pv + cv : null,
            ActiveFlag = activeFlag,
            RedFlagLevel = redLevel,
            ConsumptionKwh = consumption is > 0 and < 100000 ? consumption : null,
            PreviousReadingDate = dates.Prev,
            LastReadingDate = dates.Last,
            NextReadingDate = dates.Next,
            MixedFlagNote = mixedNote,
        };
    }

    /// <summary>
    /// Números da linha de consumo (quant., preço com tributos, ..., tarifa sem impostos): a tarifa
    /// é a última coluna (MT/PB) ou a 4ª coluna (MS) — a que for menor que o preço com tributos; a
    /// alíquota do ICMS é a coluna antes do ICMS (MT: antepenúltima; MS: penúltima).
    /// </summary>
    private static (double? Quantity, double? Tariff, double? Icms) ConsumptionNumbers(List<double> nums)
    {
        if (nums.Count < 2) return (null, null, null);
        var price = nums[1];
        double? tariff = null, icms = null;
        if (nums[^1] > 0 && nums[^1] < price)
        {
            tariff = nums[^1];
            if (nums.Count >= 6 && nums[^3] is >= 0 and <= 89) icms = nums[^3];
        }
        else if (nums.Count > 3 && nums[3] > 0 && nums[3] < price)
        {
            tariff = nums[3];
            if (nums[^2] is >= 0 and <= 89) icms = nums[^2];
        }
        return (nums[0], tariff, icms);
    }
}

/// <summary>
/// Parser Âmbar (Amazonas e Roraima — o MESMO layout próprio, Série 001, NÃO é DANF3E padrão).
/// Uma só linha "Consumo &lt;kWh&gt; kWh a &lt;tarifa&gt;" com a bandeira EMBUTIDA na tarifa impressa
/// (REH 3.454/2025, art. 3º, § 3º): a tarifa base é (Σ valores das linhas Consumo − Σ valores
/// das linhas Adicional Bandeira) ÷ Σ kWh — provado em 3 contas do AM (o resíduo ~0,00006 vem do
/// arredondamento das linhas de Adicional; o autoteste aceita 0,0001). As linhas de Adicional
/// são informativas e NÃO somam no total. Na RR a linha traz duas tarifas (a 1ª com tributos, a
/// 2ª sem) e o valor é kWh × 1ª — o sem impostos é kWh × 2ª; na AM as duas são iguais e o valor
/// impresso já é o sem impostos. Com GD há duas linhas Consumo (somar). A bandeira vem da tabela
/// mensal "Mês/Ano | Bandeira Tarifária | R$/kWh" (vigente no fim do ciclo = última linha, regra
/// provisória); sem tabela, uma só cor nas linhas de Adicional decide; várias cores sem tabela
/// ficam para confirmar. O ICMS na AM vem mascarado como "(*)" (ST) — fica null; PIS/COFINS
/// 0,0000 na extração não é fixado (fica null quando não vem em 3 colunas). Sem PDF-modelo
/// oficial com a marca Âmbar e texto extraível (a estrutura vem de contas Amazonas Energia
/// 2025 e do modelo oficial RR 2023) — validar com uma conta real da era Âmbar.
/// </summary>
public static class AmbarBillParser
{
    public static BillImportResult Parse(string text, string distributorId, string distributorName)
    {
        var norm = DistributorRegistry.Normalize(text);
        var result = new BillImportResult { DistributorId = distributorId, DistributorName = distributorName };

        // Linhas "CONSUMO <kWh> KWH A <tarifa com trib.> <tarifa sem impostos> <valor>".
        double totalKwh = 0, totalValueNoTax = 0;
        foreach (Match m in Regex.Matches(norm, @"CONSUMO\s+([\d\.,]+)\s+KWH\s+A\s+([\d\.,]+)\s+([\d\.,]+)\s+([\d\.,]+)"))
        {
            var kwh = BillParsing.Num(m.Groups[1].Value);
            var withTax = BillParsing.Num(m.Groups[2].Value);
            var noTax = BillParsing.Num(m.Groups[3].Value);
            var value = BillParsing.Num(m.Groups[4].Value);
            if (kwh is null or <= 0 || noTax is null || value is null) continue;
            totalKwh += kwh.Value;
            // AM: as duas tarifas são iguais e o valor impresso já é sem impostos; RR: o valor é
            // kWh × tarifa com tributos e o sem impostos é kWh × 2ª tarifa.
            totalValueNoTax += withTax == noTax ? value.Value : kwh.Value * noTax.Value;
        }
        double? tariff = null;
        if (totalKwh > 0)
        {
            // Linhas "ADICIONAL BANDEIRA <COR> [- <valor>]": informativas — entram subtraindo,
            // para tirar a bandeira embutida da tarifa (não somam no total a pagar).
            double totalAdicional = 0;
            foreach (Match m in Regex.Matches(norm, @"ADICIONAL\s+BANDEIRA\s+(?:VERDE|AMARELA|VERMELHA)(?:\s+PATAMAR\s*[12I]+)?\s*-\s*([\d\.,]+)"))
                if (BillParsing.Num(m.Groups[1].Value) is { } v) totalAdicional += v;
            tariff = (totalValueNoTax - totalAdicional) / totalKwh;
            // Adicional maior que o valor (linha duplicada na extração, por exemplo) daria tarifa
            // negativa: sem sentido — fica para confirmar, em vez de vir negativa.
            if (tariff <= 0) tariff = null;
        }

        // ICMS e PIS/COFINS em % no bloco "Detalhamento de Tributos" ("base alíquota valor").
        // Na AM o ICMS vem como "(*)" (mascarado, ST) — não casa e fica null; PIS/COFINS com
        // só dois números ("PIS 0,0000 0,00") também não casam — nada é fixado em 0%.
        var icms = BillParsing.PercentAfter(norm, @"ICMS", 89);
        var pisValue = BillParsing.PercentAfter(norm, @"PIS(?:/PASEP)?", 30);
        var cofinsValue = BillParsing.PercentAfter(norm, @"COFINS", 30);

        // Bandeira: tabela mensal "MM/AAAA <COR> [PATAMAR N] <valor>" — a vigente no fim do ciclo
        // é a da última linha (mês faturado, regra provisória). Fallback: uma só cor nas linhas de
        // Adicional; várias cores sem tabela = fica para confirmar. Sem tabela e sem linha = Verde.
        string? activeFlag = null;
        int redLevel = 1;
        string? mixedNote = null;
        var tableRows = new List<(string Flag, int Level)>();
        foreach (Match m in Regex.Matches(norm, @"\b\d{2}/\d{4}\s+(VERDE|AMARELA|VERMELHA)(?:\s+PATAMAR\s*(I|II|1|2))?\s+[\d\.,]+"))
        {
            if (BillParsing.FlagCode(m.Groups[1].Value) is not { } code) continue;
            var level = m.Groups[2].Value is "II" or "2" ? 2 : 1;
            tableRows.Add((code, level));
        }
        if (tableRows.Count > 0)
        {
            (activeFlag, redLevel) = tableRows[^1];
        }
        else
        {
            var colors = new List<(string Flag, int Level)>();
            foreach (Match m in Regex.Matches(norm, @"ADICIONAL\s+BANDEIRA\s+(VERDE|AMARELA|VERMELHA)(?:\s+PATAMAR\s*(I|II|1|2))?"))
            {
                if (BillParsing.FlagCode(m.Groups[1].Value) is not { } code) continue;
                var level = m.Groups[2].Value is "II" or "2" ? 2 : 1;
                if (!colors.Any(c => c.Flag == code && c.Level == level)) colors.Add((code, level));
            }
            var distinct = colors.Select(c => c.Flag).Distinct().ToList();
            if (distinct.Count == 1)
            {
                activeFlag = colors[0].Flag;
                redLevel = colors[0].Level;
            }
            else if (distinct.Count > 1)
            {
                mixedNote = "O ciclo misturou bandeiras (" + string.Join(", ", distinct.Select(BillParsing.FlagDisplay)) +
                    "); confira na revisão qual estava em vigor no fim do ciclo.";
            }
            else
            {
                activeFlag = "green";
            }
        }

        // Datas com rótulos explícitos ("LEITURA ANTERIOR / ATUAL / PROXIMA LEITURA", ordem
        // anterior | atual | próxima); fallback para o bloco "DATAS DA LEITURA".
        DateTime? LabeledDate(string label)
        {
            var m = Regex.Match(norm, label + @"\s*:?\s*(\d{2}/\d{2}/\d{4})");
            return m.Success ? BillParsing.ParseDate(m.Groups[1].Value) : null;
        }
        var prev = LabeledDate(@"LEITURA ANTERIOR");
        var last = LabeledDate(@"LEITURA ATUAL");
        var next = LabeledDate(@"PROXIMA LEITURA");
        if (prev is null || last is null)
        {
            var dates = BillParsing.ReadingDates(norm, "DATAS DA LEITURA");
            prev ??= dates.Prev;
            last ??= dates.Last;
            next ??= dates.Next;
        }
        if (last is not null && prev is not null && last <= prev) { prev = null; last = null; }
        if (next is not null && last is not null && next <= last) next = null;

        return result with
        {
            TusdRsKwh = null,
            TeRsKwh = null,
            TariffRsKwh = tariff,
            IsCombinedTariff = true,
            IcmsPercent = icms,
            PisPercent = pisValue,
            CofinsPercent = cofinsValue,
            PisCofinsPercent = pisValue is { } pv && cofinsValue is { } cv ? pv + cv : null,
            ActiveFlag = activeFlag,
            RedFlagLevel = redLevel,
            ConsumptionKwh = totalKwh is > 0 and < 100000 ? totalKwh : null,
            PreviousReadingDate = prev,
            LastReadingDate = last,
            NextReadingDate = next,
            MixedFlagNote = mixedNote,
        };
    }
}

/// <summary>
/// Parser Sulgipe (SE, DANF3E Série 000). Uma só linha de consumo com TE+TUSD somados: a tarifa
/// sem impostos é a ÚLTIMA coluna (5 casas) — modo de tarifa combinada da 13.10. Nas três contas
/// reais o consumo faturado é o mínimo e a linha é "CUSTO DE DISPONIBILIDADE"; acima do mínimo o
/// rótulo provável é "CONSUMO" (hipótese por analogia à Cocel, NÃO confirmado em conta real) —
/// o parser aceita os dois, e nenhum dos dois = não importa. A bandeira vem das linhas
/// "ADICIONAL DE BANDEIRA" (sem cor no rótulo) ou "ADIC. BAND. &lt;COR&gt;": a cor se identifica
/// pelo valor da tarifa unitária (0,01885 amarela, 0,04463 vermelha P1, 0,07877 vermelha P2);
/// em ciclo misto a ordem cronológica das linhas não foi confirmada — fica para confirmar.
/// Sem PDF-modelo oficial (estrutura veio de 3 DANF3E reais 2025) — validar com uma conta real.
/// </summary>
public static class SulgipeBillParser
{
    public const string DistributorId = "sulgipe";
    public const string DistributorName = "Sulgipe";

    public static BillImportResult Parse(string text)
    {
        var norm = DistributorRegistry.Normalize(text);
        var result = new BillImportResult { DistributorId = DistributorId, DistributorName = DistributorName };

        // Linha de consumo (quant., preço com trib., valor, PIS/COFINS, base ICMS, alíq. ICMS,
        // ICMS, TARIFA UNIT.): a tarifa sem impostos é a última coluna e o ICMS é a antepenúltima.
        var (quantity, tariff, icms) = BillParsing.ItemRow(norm, @"CUSTO\s+DE\s+DISPONIBILIDADE");
        // O "KWH" depois do rótulo é obrigatório — sem ele, a linha do medidor ("ENERGIA ATIVA
        // CONSUMO 5237441 14956 ...") casaria e a tarifa viria errada (mesmo caso do ELFSM).
        if (tariff is null) (quantity, tariff, icms) = BillParsing.ItemRow(norm, @"CONSUMO\s+KWH");

        // PIS/COFINS e ICMS em % no bloco de tributos ("base alíquota valor").
        var pisValue = BillParsing.PercentAfter(norm, @"PIS(?:/PASEP)?", 30);
        var cofinsValue = BillParsing.PercentAfter(norm, @"COFINS", 30);
        icms ??= BillParsing.PercentAfter(norm, @"ICMS", 89);

        // Bandeira: linhas "ADICIONAL DE BANDEIRA" / "ADIC. BAND. <COR>" — a cor vem do rótulo
        // ou da tarifa unitária; duas cores = ciclo misto, fica para confirmar; sem linha = Verde.
        var (activeFlag, redLevel, mixedNote) = BillParsing.FlagFromAdicionalLines(norm,
            @"(?:ADICIONAL\s+DE\s+BANDEIRA|ADIC\.\s*BAND\.)\s*(?<color>AMARELA|VERMELHA)?");

        var dates = BillParsing.ReadingDateTriple(norm);

        return result with
        {
            TusdRsKwh = null,
            TeRsKwh = null,
            TariffRsKwh = tariff,
            IsCombinedTariff = true,
            IcmsPercent = icms,
            PisPercent = pisValue,
            CofinsPercent = cofinsValue,
            PisCofinsPercent = pisValue is { } pv && cofinsValue is { } cv ? pv + cv : null,
            ActiveFlag = activeFlag,
            RedFlagLevel = redLevel,
            ConsumptionKwh = quantity is > 0 and < 100000 ? quantity : null,
            PreviousReadingDate = dates.Prev,
            LastReadingDate = dates.Last,
            NextReadingDate = dates.Next,
            MixedFlagNote = mixedNote,
        };
    }
}

/// <summary>
/// Parser ELFSM — Empresa Luz e Força Santa Maria (ES, DANF3E Série 0). Empresa independente
/// (NÃO é EDP nem ESCELSA) — parser próprio. Uma só linha "Consumo" com TE+TUSD somados: a
/// tarifa sem impostos é a ÚLTIMA coluna (8 casas) — modo de tarifa combinada da 13.10. As
/// datas vêm com rótulos explícitos, ordem atual | anterior | dias | próxima prevista (o
/// inverso da Sulgipe/Cocel). A bandeira vem do bloco "Bandeiras tarifárias - &lt;mês ant&gt;
/// &lt;COR&gt; R$ ... - &lt;mês atual&gt; &lt;COR&gt; R$ ... - Adicional cobrado : R$ ...": a vigente
/// no fim do ciclo é a do SEGUNDO mês; o adicional é rateado e não aparece como linha de item.
/// Sem PDF-modelo oficial (estrutura veio de 4 DANF3E reais 2023–2024) — validar com uma real.
/// </summary>
public static class ElfsmBillParser
{
    public const string DistributorId = "elfsm";
    public const string DistributorName = "ELFSM";

    public static BillImportResult Parse(string text)
    {
        var norm = DistributorRegistry.Normalize(text);
        var result = new BillImportResult { DistributorId = DistributorId, DistributorName = DistributorName };

        // Linha "CONSUMO KWH <quant.> <preço com trib.> <valor> <PIS COFINS> <base ICMS> <alíq.
        // ICMS> <ICMS> <TARIFA UNIT.>": a tarifa sem impostos é a última coluna (8 casas). O "KWH"
        // logo depois do rótulo é obrigatório — sem ele, a linha do medidor ("ENERGIA ATIVA
        // CONSUMO 5237441 14956 ...") casaria e a tarifa viria errada.
        double? quantity = null, tariff = null, icms = null;
        var row = Regex.Match(norm, @"CONSUMO\s+KWH\s+((?:[\d\.,]+\s+){0,8}[\d\.,]+)");
        if (row.Success && BillParsing.NumberRun(row.Groups[1].Value) is { } nums && nums.Count >= 2)
        {
            quantity = nums[0];
            tariff = nums[^1];
            if (nums.Count >= 6 && nums[^3] is >= 0 and <= 30) icms = nums[^3];
        }

        // PIS/COFINS em % no bloco de tributos ("PIS base alíquota % valor").
        var pisValue = BillParsing.PercentAfter(norm, @"PIS", 30);
        var cofinsValue = BillParsing.PercentAfter(norm, @"COFINS", 30);
        icms ??= BillParsing.PercentAfter(norm, @"ICMS", 89);

        // Bandeira: bloco "BANDEIRAS TARIFARIAS - <mês> <COR> R$ ... - <mês> <COR> R$ ... -
        // ADICIONAL COBRADO : R$ ...": a vigente no fim do ciclo é a do segundo mês. Sem bloco
        // ou com as duas VERDE = Verde.
        string activeFlag = "green";
        var redLevel = 1;
        var flagIdx = norm.IndexOf("BANDEIRAS TARIFARIAS", StringComparison.Ordinal);
        if (flagIdx >= 0)
        {
            var region = norm.Substring(flagIdx, Math.Min(400, norm.Length - flagIdx));
            var months = new List<(string Flag, int Level)>();
            foreach (Match m in Regex.Matches(region, @"[A-Z]{3}/\d{4}\s+(VERDE|AMARELA|VERMELHA)(?:\s*-\s*PATAMAR\s*([12]))?"))
            {
                if (BillParsing.FlagCode(m.Groups[1].Value) is not { } code) continue;
                var level = m.Groups[2].Success && int.TryParse(m.Groups[2].Value, out var lv) ? lv : 1;
                months.Add((code, level));
            }
            if (months.Count > 0) (activeFlag, redLevel) = months[^1];
        }

        // Datas com rótulos explícitos, ordem atual | anterior | dias | próxima prevista.
        DateTime? LabeledDate(string label)
        {
            var m = Regex.Match(norm, label + @"\s*:?\s*(\d{2}/\d{2}/\d{4})");
            return m.Success ? BillParsing.ParseDate(m.Groups[1].Value) : null;
        }
        var last = LabeledDate(@"ATUAL");
        var prev = LabeledDate(@"ANTERIOR");
        var next = LabeledDate(@"PROXIMA PREVISTA");
        if (last is not null && prev is not null && last <= prev) { prev = null; last = null; }
        if (next is not null && last is not null && next <= last) next = null;

        return result with
        {
            TusdRsKwh = null,
            TeRsKwh = null,
            TariffRsKwh = tariff,
            IsCombinedTariff = true,
            IcmsPercent = icms,
            PisPercent = pisValue,
            CofinsPercent = cofinsValue,
            PisCofinsPercent = pisValue is { } pv && cofinsValue is { } cv ? pv + cv : null,
            ActiveFlag = activeFlag,
            RedFlagLevel = redLevel,
            ConsumptionKwh = quantity is > 0 and < 100000 ? quantity : null,
            PreviousReadingDate = prev,
            LastReadingDate = last,
            NextReadingDate = next,
        };
    }
}

/// <summary>
/// Parser Cocel (PR, DANF3E Série 000). Uma só linha "CONSUMO" com TE+TUSD somados: a tarifa
/// sem impostos é a ÚLTIMA coluna (5 casas) — modo de tarifa combinada da 13.10. As duas contas
/// de referência são de meses verdes (sem linha de bandeira); o rótulo da linha de adicional em
/// mês amarelo/vermelho NÃO foi confirmado — aceita-se provisoriamente "ADICIONAL DE BANDEIRA"
/// por analogia à Sulgipe (mesmo estilo de tabela), e em ciclo misto a bandeira fica para
/// confirmar. Sem PDF-modelo oficial (estrutura veio de 2 DANF3E reais 2023–2024) — validar
/// com uma conta de mês amarelo/vermelho.
/// </summary>
public static class CocelBillParser
{
    public const string DistributorId = "cocel";
    public const string DistributorName = "Cocel";

    public static BillImportResult Parse(string text)
    {
        var norm = DistributorRegistry.Normalize(text);
        var result = new BillImportResult { DistributorId = DistributorId, DistributorName = DistributorName };

        // Linha de consumo (quant., preço com trib., valor, PIS/COFINS, base ICMS, alíq. ICMS,
        // ICMS, TARIFA UNIT.): a tarifa sem impostos é a última coluna e o ICMS é a antepenúltima.
        // O "KWH" depois do rótulo é obrigatório — sem ele, a linha do medidor ("ENERGIA ATIVA
        // CONSUMO 5237441 14956 ...") casaria e a tarifa viria errada (mesmo caso do ELFSM).
        var (quantity, tariff, icms) = BillParsing.ItemRow(norm, @"CONSUMO\s+KWH");

        // PIS/COFINS e ICMS em % no bloco de tributos ("base alíquota valor").
        var pisValue = BillParsing.PercentAfter(norm, @"PIS(?:/PASEP)?", 30);
        var cofinsValue = BillParsing.PercentAfter(norm, @"COFINS", 30);
        icms ??= BillParsing.PercentAfter(norm, @"ICMS", 89);

        // Bandeira: linha "ADICIONAL DE BANDEIRA [<COR>]" (rótulo provisório, por analogia à
        // Sulgipe); a cor vem do rótulo ou da tarifa unitária; duas cores = ciclo misto, fica
        // para confirmar; sem linha = Verde (nas duas contas vistas).
        var (activeFlag, redLevel, mixedNote) = BillParsing.FlagFromAdicionalLines(norm,
            @"(?:ADICIONAL\s+DE\s+BANDEIRA|ADIC\.\s*BAND\.)\s*(?<color>AMARELA|VERMELHA)?");

        var dates = BillParsing.ReadingDateTriple(norm);

        return result with
        {
            TusdRsKwh = null,
            TeRsKwh = null,
            TariffRsKwh = tariff,
            IsCombinedTariff = true,
            IcmsPercent = icms,
            PisPercent = pisValue,
            CofinsPercent = cofinsValue,
            PisCofinsPercent = pisValue is { } pv && cofinsValue is { } cv ? pv + cv : null,
            ActiveFlag = activeFlag,
            RedFlagLevel = redLevel,
            ConsumptionKwh = quantity is > 0 and < 100000 ? quantity : null,
            PreviousReadingDate = dates.Prev,
            LastReadingDate = dates.Last,
            NextReadingDate = dates.Next,
            MixedFlagNote = mixedNote,
        };
    }
}

/// <summary>
/// Parser RS-Municipais (Eletrocar, Hidropan, Muxenergia e Nova Palma — o MESMO template DANF3E
/// Série 000, um só parser). Tabela "Itens de fatura" com colunas Unid. | Quant. | Preço unit.
/// com tributos | Valor | PIS/COFINS | ICMS | Base Calc. ICMS | Alíquota ICMS | Tarifa unit.:
/// a tarifa sem impostos é a coluna "Tarifa unit." (5 casas) — modo de tarifa combinada da
/// 13.10; na Eletrocar o preço com tributos tem 8 casas. Só mudam por distribuidora o rótulo da
/// linha de consumo e os rótulos de bandeira. Bandeira: na Eletrocar a frase preferencial
/// "NO MÊS MM/AAAA ESTÁ EM VIGOR A BANDEIRA TARIFÁRIA &lt;COR&gt; [PATAMAR N]" (mês de
/// faturamento = fim do ciclo, confirmada em ciclo misto); nas outras, só as linhas de adicional
/// (uma por cor, quantidades rateadas por dias, ordem fixa Amarela antes de Vermelha — NÃO
/// cronológica): uma só cor = bandeira ativa; duas cores = fica para confirmar na revisão.
/// Quando dois patamares da mesma cor se misturam há UMA linha com a tarifa rateada (média
/// ponderada dos dias) — o parser aceita a tarifa e registra Vermelha sem patamar definido.
/// Sem linha de adicional = Verde (inferido do template; provisório para Mux e Nova Palma,
/// sem DANF3E verde consultada). Todas as contas consultadas são B3 isento (ICMS 0%) — o parser
/// aceita 0% e lê a alíquota impressa para o B1. Sem PDF-modelo oficial (estrutura veio de
/// DANF3E reais 2023–2026) — validar com uma conta B1 residencial de cada uma.
/// </summary>
public static class RsMunicipaisBillParser
{
    // Rótulo da linha de consumo e padrão das linhas de adicional por distribuidora. A frase
    // "NO MÊS MM/AAAA ESTÁ EM VIGOR A BANDEIRA TARIFÁRIA <COR>." é a regra preferencial de
    // bandeira do template (vista na Eletrocar mar/2024, doc consolidado 12c) e vale para as
    // cinco; os padrões de adicional usam os grupos nomeados do FlagFromAdicionalLines.
    private static readonly Dictionary<string, (string ConsumptionLabel, string FlagPattern)> Labels = new()
    {
        ["eletrocar"] = (@"CONSUMO ENERGIA ELETRICA KWH",
            @"BANDEIRA\s+TARIFARIA\s*(?:-\s*)?(?<color>AMARELA|VERMELHA)(?:\s+PATAMAR\s*(?<level>[12]))?\.?"),
        ["hidropan"] = (@"CONSUMO\s+KWH",
            @"ADICIONAL\s+BANDEIRA\s+(?<color>AMARELA|VERMELHA)"),
        ["muxenergia"] = (@"ENERGIA\s+KWH\s+NCM\s+27160000",
            @"ADICIONAL\s+BANDEIRA\s+(?<color>AMARELA|VERMELHA)"),
        ["nova-palma"] = (@"ENERGIA ATIVA\s+KWH",
            @"ADICIONAL\s+BANDEIRA\s+(?<color>AMARELA|VERMELHA)"),
    };

    public static BillImportResult Parse(string text, string distributorId, string distributorName)
    {
        var norm = DistributorRegistry.Normalize(text);
        var result = new BillImportResult { DistributorId = distributorId, DistributorName = distributorName };
        var (consumptionLabel, flagPattern) = Labels[distributorId];

        // Linha de consumo (quant., preço com trib., valor, PIS/COFINS, ..., TARIFA UNIT.):
        // a tarifa sem impostos é a última coluna.
        var (quantity, tariff, icms) = BillParsing.ItemRow(norm, consumptionLabel);

        // PIS/COFINS e ICMS em % no bloco de tributos ("base alíquota valor"); o ICMS 0% do B3
        // isento é lido normalmente, sem tratar como erro.
        var pisValue = BillParsing.PercentAfter(norm, @"PIS(?:/PASEP)?", 30);
        var cofinsValue = BillParsing.PercentAfter(norm, @"COFINS", 30);
        icms ??= BillParsing.PercentAfter(norm, @"ICMS", 89);

        // Bandeira: a frase do template é preferencial quando presente; senão, as linhas de
        // adicional (uma por cor).
        string? activeFlag = null;
        var redLevel = 1;
        string? mixedNote = null;
        {
            var phrase = Regex.Match(norm, @"ESTA EM VIGOR A BANDEIRA TARIFARIA\s+(VERDE|AMARELA|VERMELHA)(?:\s+PATAMAR\s*([12]))?");
            if (phrase.Success && BillParsing.FlagCode(phrase.Groups[1].Value) is { } phraseCode)
            {
                activeFlag = phraseCode;
                if (phrase.Groups[2].Success && int.TryParse(phrase.Groups[2].Value, out var lv)) redLevel = lv;
            }
        }
        if (activeFlag is null)
        {
            var (flag, level, note) = BillParsing.FlagFromAdicionalLines(norm, flagPattern);
            activeFlag = flag;
            redLevel = level;
            mixedNote = note;
        }

        var dates = BillParsing.ReadingDateTriple(norm);

        return result with
        {
            TusdRsKwh = null,
            TeRsKwh = null,
            TariffRsKwh = tariff,
            IsCombinedTariff = true,
            IcmsPercent = icms,
            PisPercent = pisValue,
            CofinsPercent = cofinsValue,
            PisCofinsPercent = pisValue is { } pv && cofinsValue is { } cv ? pv + cv : null,
            ActiveFlag = activeFlag,
            RedFlagLevel = redLevel,
            ConsumptionKwh = quantity is > 0 and < 100000 ? quantity : null,
            PreviousReadingDate = dates.Prev,
            LastReadingDate = dates.Last,
            NextReadingDate = dates.Next,
            MixedFlagNote = mixedNote,
        };
    }
}
