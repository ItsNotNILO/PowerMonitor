using System.Text;
using PowerMonitor.Core.Billing;
using PowerMonitor.Core.Settings;

/// <summary>
/// Autoteste da importação da conta de luz em PDF (sem hardware e sem internet): parsers dos modelos
/// EDP, Cemig, Light, Enel, Neoenergia Coelba, Neoenergia Pernambuco, Copel, CPFL Paulista, Celesc,
/// RGE, Neoenergia Elektro, Equatorial Pará, Equatorial Maranhão, Equatorial Goiás, CPFL Piratininga,
/// Energisa Mato Grosso, Energisa Paraíba, Energisa Mato Grosso do Sul, EDP Espírito Santo,
/// Neoenergia Cosern, Neoenergia Brasília, Equatorial Piauí, Equatorial Alagoas, Equatorial Amapá
/// (CEA), CPFL Santa Cruz, Âmbar Amazonas, Âmbar Roraima, Sulgipe, ELFSM, Cocel, Eletrocar,
/// Hidropan, Muxenergia, Nova Palma Energia, Energisa Sergipe, Energisa Sul-Sudeste, Energisa
/// Tocantins, Energisa Rondônia, Energisa Minas Rio e Energisa Acre,
/// detecção da distribuidora, leitura do texto do PDF e lembrete de fim de ciclo. Os textos de conta
/// usados aqui são FICTÍCIOS (cliente, endereço e números inventados, só o layout é o de cada
/// distribuidora; os rótulos da Light são PROVISÓRIOS, ver LightBillParser).
/// </summary>
internal static class BillImportSelfTest
{
    // Conta EDP fictícia, uma só bandeira (Verde), na ordem do layout.
    private const string EdpSingleFlag = """
        EDP SP DISTRIB DE ENERGIA SA
        DANF3E - DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELÉTRICA ELETRÔNICA
        FULANO EXEMPLO
        RUA FICTICIA 100
        CPF: 00000000000
        04/10/2026 04/11/2026 31 05/12/2026
        0605 TUSD - Consumo kWh 187,0000 0,51234567 95,81 4,79 95,81 18,000 17,25 0,45667000
        0601 TE - Consumo kWh 187,0000 0,39876543 74,57 3,73 74,57 18,000 13,42 0,33003000
        PIS 170,38 0,98 1,67
        COFINS 170,38 4,52 7,70
        VERDE: 05/10/2026 a 04/11/2026-31 dias
        TOTAL 170,38
        """;

    // Conta EDP fictícia, ciclo misto (Amarela e Verde), na ordem bruta da extração: as datas de leitura
    // vêm espalhadas e a linha da bandeira Verde vem separada das datas do período.
    private const string EdpMixedRaw = """
        DANF3E - DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELÉTRICA ELETRÔNICA
        EDP SP DISTRIB DE ENERGIA SA
        09/09/2026 FULANO EXEMPLO RUA FICTICIA 100 CPF: 00000000000 09/10/2026 30 08/11/2026
        0605 TUSD - Consumo kWh 243,0000 0,60123456 146,10 7,31 146,10 18,000 26,30 0,45667000
        0601 TE - Consumo kWh 243,0000 0,44567890 108,30 5,42 108,30 18,000 19,49 0,33003000
        0698 Adicional Bandeira Amarela kWh 132,5000 0,02444444 3,24 0,16 3,24 18,000 0,58 0,01885000
        PIS 200,00 1,12 2,24
        COFINS 200,00 4,97 9,94
        VERDE: 0807 Contribuição de Ilum. Pública 1,0000 10,31 0,00000000 01/10/2026 a 09/10/2026-9 dias
        AMARELA: 10/09/2026 a 30/09/2026-21 dias
        TOTAL 254,40
        """;

    // Texto sem nenhum sinal de distribuidora conhecida.
    private const string NotEdp = """
        COMPANHIA EXEMPLO DE ENERGIA SA
        CONTA DE ENERGIA ELÉTRICA
        0605 TUSD - Consumo kWh 150,0000 0,50000000 75,00 3,75 75,00 18,000 13,50
        0601 TE - Consumo kWh 150,0000 0,40000000 60,00 3,00 60,00 18,000 10,80
        """;

    // Só o CNPJ da EDP (formatado), sem o nome "EDP" no texto.
    private const string CnpjOnly = """
        DISTRIB DE ENERGIA SA
        CNPJ 02.302.100/0001-06
        0605 TUSD - Consumo kWh 150,0000 0,50000000 75,00 3,75 75,00 18,000 13,50
        0601 TE - Consumo kWh 150,0000 0,40000000 60,00 3,00 60,00 18,000 10,80
        """;

    // Só o CNPJ de cada distribuidora nova (formatado), sem o nome dela no texto.
    private const string CnpjCemig = """
        DISTRIBUICAO DE ENERGIA SA
        CNPJ 06.981.180/0001-16
        """;
    private const string CnpjLight = """
        SERVICOS DE ELETRICIDADE SA
        CNPJ 60.444.437/0001-46
        """;
    private const string CnpjEnelSp = """
        METROPOLITANA ELETRICIDADE DE SAO PAULO SA
        CNPJ 61.695.227/0001-93
        """;
    private const string CnpjEnelRj = """
        DISTRIBUIDORA DE ENERGIA SA
        CNPJ 33.050.071/0001-58
        """;
    private const string CnpjEnelCe = """
        DISTRIBUIDORA DE ENERGIA SA
        CNPJ 07.047.251/0001-70
        """;

    // Conta Cemig fictícia: linha única "Energia Elétrica" (sem TE/TUSD separados), leituras sem ano,
    // bandeira Verde nos dois últimos meses, PIS/COFINS em % só no Reservado ao Fisco.
    private const string CemigSingle = """
        CEMIG DISTRIBUICAO S.A.
        CNPJ 06.981.180/0001-16
        INSC. ESTADUAL 062.322136.0087
        DANF3E - DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA
        REFERENTE A VENCIMENTO VALOR A PAGAR (R$)
        JAN/2024 27/02/2024 180,99
        DATAS DE LEITURA: ANTERIOR ATUAL N DE DIAS PROXIMA
        26/12 25/01 30 24/02
        VALORES FATURADOS
        ITENS DA FATURA UNID. QUANT. PRECO UNIT. (R$) VALOR (R$) PIS/COFINS BASE CALC. ICMS ALIQ. ICMS ICMS TARIFA UNIT.
        ENERGIA ELETRICA KWH 228 0,74860466 170,68 9,38 170,68 18 30,72 0,65313000
        CONTRIB ILUM PUBLICA MUNICIPAL 1,0000 10,31
        INFORMACOES TECNICAS
        MEDIDOR 123456 LEITURA ANTERIOR 10000 LEITURA ATUAL 10228 CONSTANTE 1 CONSUMO KWH 228
        INFORMACOES GERAIS
        DEZ/23 BAND. VERDE - JAN/24 BAND. VERDE.
        RESERVADO AO FISCO
        BASE DE CALCULO (R$) ALIQUOTA (%) VALOR (R$)
        PIS 170,68 0,98 1,67
        COFINS 170,68 4,52 7,71
        ICMS 170,68 18,00 30,72
        """;

    // Conta Cemig fictícia, Tarifa Social (energia em faixas) e ciclo misto (Amarela e Verde).
    private const string CemigSocial = """
        CEMIG DISTRIBUICAO S.A.
        CNPJ 06.981.180/0001-16
        REFERENTE A JAN/2024 27/02/2024 144,69
        DATAS DE LEITURA: ANTERIOR ATUAL N DE DIAS PROXIMA
        26/12 25/01 30 24/02
        VALORES FATURADOS
        ENERGIA ATE 30KWH KWH 30 0,46000000 13,80 0,69 13,80 18 2,48 0,40000000
        ENERGIA DE 31 A 100KWH KWH 70 0,69000000 48,30 2,42 48,30 18 8,69 0,60000000
        ENERGIA DE 101 A 220KWH KWH 100 0,80500000 80,50 4,03 80,50 18 14,49 0,70000000
        ADICIONAL BAND. AMARELA KWH 85,5000 0,02444444 2,09 0,10 2,09 18 0,38 0,01885000
        INFORMACOES GERAIS
        DEZ/23 BAND. AMARELA - JAN/24 BAND. VERDE.
        RESERVADO AO FISCO
        PIS 142,60 0,98 1,40
        COFINS 142,60 4,52 6,45
        ICMS 142,60 18,00 25,67
        """;

    // Conta Light fictícia (rótulos de TE/TUSD PROVISÓRIOS — não confirmados em texto; sem bandeira).
    private const string LightBill = """
        LIGHT SERVICOS DE ELETRICIDADE SA
        AV. MAL. FLORIANO 168, RIO DE JANEIRO, RJ CEP 20080-002
        CNPJ 60.444.437/0001-46
        REF: OUT / 2026 VENCIMENTO 05/11/2026 TOTAL A PAGAR R$ 235,91
        DATAS DE LEITURAS LEITURA ANTERIOR LEITURA ATUAL N DE DIAS PROXIMA LEITURA
        02/09/2026 04/10/2026 32 03/11/2026
        ITENS DA FATURA
        TUSD KWH 228 0,68345678 155,83 7,79 155,83 18 28,05 0,58345678
        TE KWH 228 0,35123456 80,08 4,00 80,08 18 14,41 0,30123456
        TRIBUTOS TRIBUTO BASE DE CALCULO (R$) ALIQUOTA (%) VALOR (R$)
        PIS/PASEP 235,91 1,27 3,00
        COFINS 235,91 5,84 13,78
        CONSUMO / KWH 228
        """;

    // Conta Enel SP fictícia (rodapé de tarifas sem impostos; bandeira Vermelha na mensagem).
    private const string EnelSp = """
        ELETROPAULO METROPOLITANA ELETRICIDADE DE SAO PAULO S.A.
        AV. DAS NACOES UNIDAS 14401 - SAO PAULO/SP - CEP: 04794-000
        CNPJ: 61.695.227/0001-93 - INSCRICAO ESTADUAL 133.122.090.117
        MES/ANO DE REFERENCIA OUT/2026 VENCIMENTO 05/11/2026 TOTAL A PAGAR R$ 762,50
        DATAS DE LEITURA: ANTERIOR 02/09/2026 LEITURA ATUAL 04/10/2026 N DE DIAS 32 PROXIMA LEITURA 03/11/2026
        DESCRICAO DO FATURAMENTO
        0605 USO SIST. DISTR (TUSD) 900 0,48296 434,66 18 78,24
        0601 ENERGIA (TE) 900 0,31764 285,88 18 51,46
        0699 PIS/PASEP (0,41%)
        0699 COFINS (1,86%)
        0807 CIP-BARUERI-MUNICIPAL 41,96
        CONVENCIONAL-RESIDENCIAL TARIFAS APLICADAS (SEM IMPOSTOS) 0,39603 (TUSD) 0,26046 (TE)
        CONSUMO FATURADO (KWH) 900
        TRIBUTO BASE CALCULO (R$) ALIQUOTA (%) VALOR R$
        ICMS R$ 720,54 18,00% 129,70
        PIS/PASEP R$ 720,54 0,41% 2,95
        COFINS R$ 720,54 1,86% 13,40
        MENSAGENS IMPORTANTES
        BANDEIRA(S) TARIFARIA(S) APLICADA(S) NO MES: VERMELHA
        """;

    // Conta Enel CE fictícia (rótulos "Energia Ativa Fornecida", coluna "Tarifa unit"; bandeira mista por períodos).
    private const string EnelCe = """
        COMPANHIA ENERGETICA DO CEARA
        RUA PADRE VALDEVINO, 150, FORTALEZA/CE
        CNPJ 07.047.251/0001-70
        MES/ANO 05/2025 VENCIMENTO 10/06/2025 TOTAL A PAGAR R$ 219,90
        DATAS DE LEITURA: ANTERIOR 23/04/2025 LEITURA ATUAL 22/05/2025 N DE DIAS 29 PROXIMA LEITURA 21/06/2025
        ITENS DE FATURA
        ENERGIA ATIVA FORNECIDA TE KWH 228 0,32980 75,19 3,76 75,19 20 15,04 0,24519
        ENERGIA ATIVA FORNECIDA TUSD KWH 228 0,62552 142,62 7,13 142,62 20 28,52 0,46488
        ADICIONAL BAND. AMARELA KWH 85,5000 0,02444444 2,09 0,10 2,09 20 0,42 0,01885000
        TRIBUTOS BASE CALC (R$) ALIQUOTA (%) VALOR (R$)
        PIS/PASEP 1,27%
        COFINS 5,84%
        ICMS 20,00%
        MENSAGENS IMPORTANTES
        PERIODOS: BAND. TARIF.: VERDE : 24/04 - 30/04 AMARELA : 01/05 - 22/05
        """;

    // Só o CNPJ de cada distribuidora do lote 1 (formatado), sem o nome dela no texto.
    private const string CnpjNeoenergiaCoelba = """
        DISTRIBUICAO DE ENERGIA SA
        CNPJ 15.139.629/0001-94
        """;
    private const string CnpjNeoenergiaPe = """
        DISTRIBUICAO DE ENERGIA SA
        CNPJ 10.835.932/0001-08
        """;
    private const string CnpjCopel = """
        DISTRIBUICAO DE ENERGIA SA
        CNPJ 04.368.898/0001-06
        """;
    private const string CnpjCpflPaulista = """
        DISTRIBUICAO DE ENERGIA SA
        CNPJ 33.050.196/0001-88
        """;
    private const string CnpjCelesc = """
        DISTRIBUICAO DE ENERGIA SA
        CNPJ 08.336.783/0001-90
        """;

    // Só o CNPJ de cada distribuidora do lote 2 (formatado), sem o nome dela no texto.
    private const string CnpjRge = """
        DISTRIBUICAO DE ENERGIA SA
        CNPJ 02.016.440/0001-62
        """;
    private const string CnpjRgeLegacy = """
        DISTRIBUICAO DE ENERGIA SA
        CNPJ 02.016.439/0001-38
        """;
    private const string CnpjElektro = """
        DISTRIBUICAO DE ENERGIA SA
        CNPJ 02.328.280/0001-97
        """;
    private const string CnpjEquatorialPa = """
        DISTRIBUICAO DE ENERGIA SA
        CNPJ 04.895.728/0001-80
        """;
    private const string CnpjEquatorialMa = """
        DISTRIBUICAO DE ENERGIA SA
        CNPJ 06.272.793/0001-84
        """;
    private const string CnpjEquatorialGo = """
        DISTRIBUICAO DE ENERGIA SA
        CNPJ 01.543.032/0001-04
        """;

    // Só o CNPJ de cada distribuidora da primeira parte da 13.12 (formatado), sem o nome dela no texto.
    private const string CnpjCpflPiratininga = """
        DISTRIBUICAO DE ENERGIA SA
        CNPJ 04.172.213/0001-51
        """;
    private const string CnpjEnergisaMt = """
        DISTRIBUIDORA DE ENERGIA S.A.
        CNPJ 03.467.321/0001-99
        """;
    private const string CnpjEnergisaPb = """
        DISTRIBUIDORA DE ENERGIA S/A
        CNPJ 09.095.183/0001-40
        """;
    private const string CnpjEnergisaMs = """
        DISTR. DE ENERGIA S.A.
        CNPJ 15.413.826/0001-50
        """;
    private const string CnpjEdpEs = """
        DISTRIB DE ENERGIA SA
        CNPJ 28.152.650/0001-71
        """;
    private const string CnpjNeoenergiaCosern = """
        DISTRIBUICAO DE ENERGIA SA
        CNPJ 08.324.196/0001-81
        """;
    private const string CnpjNeoenergiaBrasilia = """
        DISTRIBUICAO DE ENERGIA SA
        CNPJ 07.522.669/0001-92
        """;
    private const string CnpjEquatorialPi = """
        DISTRIBUIDORA DE ENERGIA S.A.
        CNPJ 06.840.748/0001-89
        """;
    private const string CnpjEquatorialAl = """
        DISTRIBUIDORA DE ENERGIA S.A.
        CNPJ 12.272.084/0001-00
        """;
    private const string CnpjCea = """
        DISTRIB. DE ENERGIA S.A.
        CNPJ 05.965.546/0001-09
        """;
    private const string CnpjCpflSantaCruz = """
        DISTRIBUIDORA DE ENERGIA SA
        CNPJ 53.859.112/0001-69
        """;

    // Só o CNPJ de cada distribuidora da segunda parte da 13.12 (formatado), sem o nome dela no texto.
    private const string CnpjAmbarAm = """
        DISTRIBUIDORA DE ENERGIA S.A.
        CNPJ 02.341.467/0001-20
        """;
    private const string CnpjAmbarRr = """
        DISTRIBUIDORA DE ENERGIA S.A.
        CNPJ 02.341.470/0001-44
        """;
    private const string CnpjSulgipe = """
        DISTRIBUIDORA DE ENERGIA SA
        CNPJ 13.255.658/0001-96
        """;
    private const string CnpjElfsm = """
        DISTRIBUIDORA DE ENERGIA S/A
        CNPJ 27.485.069/0001-09
        """;
    private const string CnpjCocel = """
        DISTRIBUIDORA DE ENERGIA SA
        CNPJ 75.805.895/0001-30
        """;
    private const string CnpjEletrocar = """
        DISTRIBUIDORA DE ENERGIA S.A.
        CNPJ 88.446.034/0001-55
        """;
    private const string CnpjHidropan = """
        DISTRIBUIDORA DE ENERGIA S.A.
        CNPJ 91.982.348/0001-87
        """;
    private const string CnpjMuxenergia = """
        DISTRIBUIDORA DE ENERGIA LTDA.
        CNPJ 97.578.090/0001-34
        """;
    private const string CnpjNovaPalma = """
        DISTRIBUIDORA DE ENERGIA LTDA.
        CNPJ 89.889.604/0001-44
        """;

    // Só o CNPJ de cada Energisa da terceira parte da 13.12 (formatado), sem o nome dela no texto.
    private const string CnpjEnergisaSe = """
        DISTRIBUIDORA DE ENERGIA S.A.
        CNPJ 13.017.462/0001-63
        """;
    private const string CnpjEnergisaSulSudeste = """
        DISTRIBUIDORA DE ENERGIA S.A.
        CNPJ 07.282.377/0001-20
        """;
    private const string CnpjEnergisaTo = """
        DISTRIBUIDORA DE ENERGIA S.A.
        CNPJ 25.086.034/0001-71
        """;
    private const string CnpjEnergisaRo = """
        DISTRIBUIDORA DE ENERGIA S.A.
        CNPJ 05.914.650/0001-66
        """;
    private const string CnpjEnergisaMinasRio = """
        DISTRIBUIDORA DE ENERGIA S.A.
        CNPJ 19.527.639/0001-58
        """;
    private const string CnpjEnergisaAc = """
        DISTRIBUIDORA DE ENERGIA S.A.
        CNPJ 04.065.033/0001-70
        """;

    // Conta Neoenergia Coelba fictícia (modelo DANF3E unificado, mês verde): linhas "Consumo - TUSD/TE"
    // com TARIFA UNIT. sem impostos (8 casas), leituras dd/mm/aaaa, tributos em bloco.
    private const string CoelbaBill = """
        NEOENERGIA COELBA
        COMPANHIA DE ELETRICIDADE DO ESTADO DA BAHIA
        CNPJ 15.139.629/0001-94
        DANF3E - DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA
        REF: 04/2026 TOTAL A PAGAR 83,44 VENCIMENTO 18/04/2026
        DATAS DE LEITURAS: LEITURA ANTERIOR LEITURA ATUAL N DE DIAS PROXIMA LEITURA
        10/03/2026 08/04/2026 29 09/05/2026
        ITENS DE FATURA UNID. QUANT. PRECO UNIT. COM TRIB. (R$) VALOR (R$) PIS/COFINS (R$) BASE CALC. ICMS (R$) ALIQUOTA ICMS (%) ICMS (R$) TARIFA UNIT. (R$)
        CONSUMO - TUSD KWH 76 0,57337503 43,58 2,48 43,58 20 8,72 0,43260000
        CONSUMO - TE KWH 76 0,41305269 31,39 1,79 31,39 20 6,28 0,31164000
        ILUM PUB MUNICIPAL 1,0000 10,31
        MEDIDOR 123456 LEITURA ANTERIOR 10000 LEITURA ATUAL 10076 CONSTANTE 1 CONSUMO KWH 76
        BASE DE CALCULO (R$) ALIQUOTA (%) VALOR (R$)
        PIS 59,96 1,02 0,61
        COFINS 59,96 4,67 2,80
        ICMS 59,96 20,00 11,99
        RESERVADO AO FISCO
        """;

    // Conta Neoenergia Pernambuco fictícia: mesmo layout da Coelba, só muda o cabeçalho e o CNPJ.
    private const string NeoenergiaPeBill = """
        NEOENERGIA PERNAMBUCO
        COMPANHIA ENERGETICA DE PERNAMBUCO
        CNPJ 10.835.932/0001-08
        DANF3E - DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA
        REF: 04/2026 TOTAL A PAGAR 83,44 VENCIMENTO 18/04/2026
        DATAS DE LEITURAS: LEITURA ANTERIOR LEITURA ATUAL N DE DIAS PROXIMA LEITURA
        10/03/2026 08/04/2026 29 09/05/2026
        ITENS DE FATURA UNID. QUANT. PRECO UNIT. COM TRIB. (R$) VALOR (R$) PIS/COFINS (R$) BASE CALC. ICMS (R$) ALIQUOTA ICMS (%) ICMS (R$) TARIFA UNIT. (R$)
        CONSUMO - TUSD KWH 76 0,57337503 43,58 2,48 43,58 20 8,72 0,43260000
        CONSUMO - TE KWH 76 0,41305269 31,39 1,79 31,39 20 6,28 0,31164000
        ILUM PUB MUNICIPAL 1,0000 10,31
        MEDIDOR 123456 LEITURA ANTERIOR 10000 LEITURA ATUAL 10076 CONSTANTE 1 CONSUMO KWH 76
        BASE DE CALCULO (R$) ALIQUOTA (%) VALOR (R$)
        PIS 59,96 1,02 0,61
        COFINS 59,96 4,67 2,80
        ICMS 59,96 20,00 11,99
        RESERVADO AO FISCO
        """;

    // Conta Neoenergia fictícia no modelo ANTIGO (pré-09/2025): rótulos "Consumo Ativo(kWh)-TUSD/TE"
    // e tarifas sem impostos no bloco "Tarifas Aplicadas"; linha de bandeira Amarela do modelo antigo.
    private const string NeoenergiaOldBill = """
        COMPANHIA ENERGETICA DE PERNAMBUCO
        CNPJ 10.835.932/0001-08
        DANF3E - DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA
        DATAS DE LEITURAS: LEITURA ANTERIOR LEITURA ATUAL N DE DIAS PROXIMA LEITURA
        10/03/2022 08/04/2022 29 09/05/2022
        CONSUMO ATIVO(KWH)-TUSD KWH 228 0,45670000 104,13 5,21 104,13 20 20,83 0,40000000
        CONSUMO ATIVO(KWH)-TE KWH 228 0,36540000 83,31 4,17 83,31 20 16,66 0,32000000
        ACRESCIMO BANDEIRA AMARELA KWH 85,5000 0,02444444 2,09 0,10 2,09 20 0,42 0,01885000
        TARIFAS APLICADAS
        CONSUMO ATIVO(KWH)-TUSD 0,34515000
        CONSUMO ATIVO(KWH)-TE 0,27433000
        BASE DE CALCULO (R$) ALIQUOTA (%) VALOR (R$)
        PIS 187,44 1,02 1,91
        COFINS 187,44 4,67 8,75
        ICMS 187,44 20,00 37,49
        """;

    // Conta Copel fictícia (DANF3E real, mês verde): linhas "ENERGIA ELET CONSUMO/USO SISTEMA"
    // com tarifa sem impostos na última coluna (6 casas); bandeira no rodapé "Periodos Band.Tarif.".
    private const string CopelBill = """
        COPEL DISTRIBUICAO S.A.
        CNPJ 04.368.898/0001-06
        DANF3E - DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA
        REFERENCIA 08/2023 VENCIMENTO 18/09/2023 TOTAL A PAGAR R$ 120,00
        18/07/2023 17/08/2023 30 18/09/2023
        ENERGIA ELET USO SISTEMA KWH 228 0,423010 96,45 4,82 17,36 0,328370
        ENERGIA ELET CONSUMO KWH 228 0,389320 88,77 4,44 15,98 0,302140
        CONT ILUMIN PUBLICA MUNICIPIO 1,0000 10,31
        TRIBUTOS BASE ALIQUOTA VALOR
        ICMS 83,67 18,00 15,06
        COFINS 68,61 4,4010 3,02
        PIS 68,61 0,9550 0,66
        PERIODOS BAND.TARIF.: VERDE:19/07-17/08
        RESERVADO AO FISCO
        """;

    // Conta CPFL Paulista fictícia (Série C, mês verde): linhas 0605/0601 com tarifa COM tributos;
    // tarifas sem impostos no bloco "Consumo" do rodapé (8 casas); bandeira no bloco de dias.
    private const string CpflBill = """
        COMPANHIA PAULISTA DE FORCA E LUZ
        CNPJ 33.050.196/0001-88
        CONTA DE ENERGIA ELETRICA SERIE C
        CONTA CONTRATO 123456789 INSTALACAO 987654321 LEITURA PROXIMO MES 13/09/2026
        CLASSIFICACAO CONVENCIONAL B1 RESIDENCIAL - BIFASICO 220 / 127 V
        PIS 1,22% COFINS 5,64%
        COD. DESCRICAO DA OPERACAO MES REF. QUANT. FATURADA UNID. MED. TARIFA COM TRIBUTOS R$ VALOR TOTAL DA OPERACAO R$ BASE CALCULO ICMS R$ ALIQ. ICMS ICMS BASE CALCULO PIS/COFINS PIS % COFINS % BANDEIRAS TARIFARIAS (DIAS)
        0605 ENERGIA ATIVA FORNECIDA - TUSD 08/2026 228 KWH 0,50821239 115,87 115,87 18,00 20,86 115,87 1,22 5,64
        0601 ENERGIA ATIVA FORNECIDA - TE 08/2026 228 KWH 0,37654321 85,85 85,85 18,00 15,45 85,85 1,22 5,64
        CONSUMO
        CONSUMO KWH 228
        TUSD 0,38815000
        TE 0,28738000
        TOTAL DISTRIBUIDORA 201,72 TOTAL CONSOLIDADO 212,03
        BANDEIRAS TARIFARIAS (DIAS) AMARELA 23 DIAS VERDE 08 DIAS
        0807 CONTRIB. CUSTEIO IP-CIP MUNICIPAL 10,31
        MEDIDOR 123456 LEITURA ANTERIOR 15/07/2026 LEITURA ATUAL 14/08/2026 FATOR 1 CONSUMO 228
        RESERVADO AO FISCO
        """;

    // Conta Celesc fictícia (NF3e, bandeira Amarela): linhas "Consumo TE/TUSD" divididas em duas
    // faixas de ICMS (150 kWh a 12%, 65 kWh a 17%) — o parser soma as linhas; tarifa sem impostos
    // na última coluna (6 casas); linha de bandeira com a tarifa ANEEL.
    private const string CelescBill = """
        CELESC DISTRIBUICAO S.A.
        CNPJ 08.336.783/0001-90
        AV. ITAMARATI, 160 - FLORIANOPOLIS/SC
        NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA - NF3E
        REFERENCIA 07/2025 VENCIMENTO 10/08/2025 TOTAL A PAGAR R$ 150,00
        16/06/2025 07/07/2025 21 16/07/2025
        (0D) CONSUMO TE KWH 150 0,397710 59,66 2,98 59,66 12 7,16 0,321930
        (0P) CONSUMO TE KWH 65 0,387870 25,21 1,26 25,21 17 4,29 0,321930
        (0E) CONSUMO TUSD KWH 150 0,461756 69,26 3,46 69,26 12 8,31 0,373750
        (0S) CONSUMO TUSD KWH 65 0,451450 29,34 1,47 29,34 17 4,99 0,373750
        (75) BAND AMARELA KWH 215 0,02469000 5,31 0,27 5,31 17 0,90 0,01885000
        (GY) COSIP MUNICIPAL 1,0000 10,31
        LEGENDA: (0P) CONSUMO TE | (0S) CONSUMO TUSD | (75) BANDEIRA AMARELA | (GY) COSIP MUNICIPAL
        TRIBUTOS BASE ALIQUOTA VALOR
        PIS 101,77 1,43 1,46
        COFINS 101,77 6,59 6,71
        ICMS 101,77 13,51 13,75
        HISTORICO DE CONSUMO 12 MESES
        RESERVADO AO FISCO
        """;

    // Conta RGE fictícia (DANF3E Série 0, mês com bandeira Amarela): linhas "Consumo Uso Sistema
    // [KWh]-TUSD" / "Consumo - TE" com a tarifa sem impostos na 1ª coluna (8 casas); a linha de
    // datas traz atual | anterior | nº de dias; bandeira no bloco "<COR> <N> DIAS" junto ao medidor.
    private const string RgeBill = """
        RGE SUL DISTRIBUIDORA DE ENERGIA S.A.
        AV. SAO BORJA, 2801, SAO LEOPOLDO-RS
        CNPJ 02.016.440/0001-62
        DANF3E - DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA
        NOTA FISCAL N 123456 - SERIE 0
        REFERENCIA AGO/2026 VENCIMENTO 08/09/2026 TOTAL A PAGAR R$ 135,25
        DATAS DE LEITURA: LEITURA ATUAL 07/08/2026 LEITURA ANTERIOR 08/07/2026 N DE DIAS 30 PROXIMA LEITURA 08/09/2026
        CONSUMO USO SISTEMA [KWH]-TUSD AGO/26 KWH 242,0000 0,58850000 0,74396695 180,04 180,04 17,00 30,61 1,24 5,77
        CONSUMO - TE AGO/26 KWH 242,0000 0,35611000 0,45016529 108,94 108,94 17,00 18,52 0,75 3,49
        ADICIONAL DE BANDEIRA AMARELA AGO/26 KWH 5,76 5,76 17,00 0,98 0,04 0,18
        CONTRIBUICAO CUSTEIO IP-CIP 10,31
        MEDIDOR 123456 AMARELA 23 DIAS AMARELA 07 DIAS
        TRIBUTO BASE(R$) ALIQUOTA(%) VALOR(R$)
        PIS/PASEP 101,08 0,83 0,84
        COFINS 101,08 3,86 3,90
        RESERVADO AO FISCO
        """;

    // Conta RGE fictícia com consumo abaixo do mínimo (custo de disponibilidade, 30 kWh): as linhas
    // viram "Custo Disp Uso Sistema TUSD" / "Disp Sistema-TE" e a linha de bandeira vira
    // "Adicional D Sist Band Amarela" (sem bloco de dias — a bandeira vem só da linha).
    private const string RgeAvailabilityBill = """
        RGE SUL DISTRIBUIDORA DE ENERGIA S.A.
        CNPJ 02.016.440/0001-62
        DANF3E - DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA
        REFERENCIA AGO/2026 VENCIMENTO 08/09/2026 TOTAL A PAGAR R$ 35,83
        DATAS DE LEITURA: LEITURA ATUAL 07/08/2026 LEITURA ANTERIOR 08/07/2026 N DE DIAS 30 PROXIMA LEITURA 08/09/2026
        CUSTO DISP USO SISTEMA TUSD AGO/26 KWH 30,0000 0,58850000 0,74396695 22,32 22,32 12,00 2,68 0,15 0,71
        DISP SISTEMA-TE AGO/26 KWH 30,0000 0,35611000 0,45016529 13,51 13,51 12,00 1,62 0,09 0,43
        ADICIONAL D SIST BAND AMARELA AGO/26 KWH 0,57 0,57 12,00 0,07 0,00 0,02
        TRIBUTO BASE(R$) ALIQUOTA(%) VALOR(R$)
        PIS/PASEP 35,83 0,83 0,30
        COFINS 35,83 3,86 1,38
        RESERVADO AO FISCO
        """;

    // Conta Neoenergia Elektro fictícia: mesmo layout unificado da Coelba (só mudam cabeçalho e CNPJ),
    // com a frase da bandeira em INFORMACOES IMPORTANTES ("NA DATA DA LEITURA A BANDEIRA EM VIGOR
    // E A VERDE.").
    private const string ElektroBill = """
        NEOENERGIA ELEKTRO
        ELEKTRO REDES S.A.
        CNPJ 02.328.280/0001-97
        DANF3E - DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA
        REF: 04/2026 TOTAL A PAGAR 83,44 VENCIMENTO 18/04/2026
        DATAS DE LEITURAS: LEITURA ANTERIOR LEITURA ATUAL N DE DIAS PROXIMA LEITURA
        10/03/2026 08/04/2026 29 09/05/2026
        ITENS DE FATURA UNID. QUANT. PRECO UNIT. COM TRIB. (R$) VALOR (R$) PIS/COFINS (R$) BASE CALC. ICMS (R$) ALIQUOTA ICMS (%) ICMS (R$) TARIFA UNIT. (R$)
        CONSUMO - TUSD KWH 76 0,57337503 43,58 2,48 43,58 20 8,72 0,43260000
        CONSUMO - TE KWH 76 0,41305269 31,39 1,79 31,39 20 6,28 0,31164000
        ILUM PUB MUNICIPAL 1,0000 10,31
        MEDIDOR 123456 LEITURA ANTERIOR 10000 LEITURA ATUAL 10076 CONSTANTE 1 CONSUMO KWH 76
        INFORMACOES IMPORTANTES
        NA DATA DA LEITURA A BANDEIRA EM VIGOR É A VERDE.
        BASE DE CALCULO (R$) ALIQUOTA (%) VALOR (R$)
        PIS 59,96 1,02 0,61
        COFINS 59,96 4,67 2,80
        ICMS 59,96 20,00 11,99
        RESERVADO AO FISCO
        """;

    // Conta Equatorial Pará fictícia (DANF3E, ciclo misto Amarela/Verde): uma só linha "Consumo (kWh)"
    // com TE+TUSD somados, tarifa na coluna "Tarifa Unit." (6 casas); bandeira no bloco
    // "Períodos: Band. Tarif." (ordem cronológica, vigente = último). As linhas de GD
    // ("Consumo Compensado", "Energia Ativa Injetada") vêm ANTES e não podem ser lidas como consumo.
    private const string EquatorialPaBill = """
        EQUATORIAL PARA DISTRIBUIDORA DE ENERGIA S.A.
        CNPJ: 04.895.728/0001-80 INSC. ESTADUAL: 150.744.80-3
        DANF3E - DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA
        NOTA FISCAL N 123456 - SERIE 000
        CONTA MES 01/2026 VENCIMENTO 10/02/2026 TOTAL A PAGAR R$ 296,90
        DATA DAS LEITURAS: LEITURA ANTERIOR LEITURA ATUAL N DE DIAS PROXIMA LEITURA
        29/12/2025 28/01/2026 30 26/02/2026
        ITENS DE FATURA QUANT. PRECO UNIT.(R$) COM TRIBUTOS TARIFA UNIT.(R$) PIS/COFINS(R$) ICMS (R$) VALOR(R$)
        ENERGIA ATIVA INJETADA (KWH) 50,00 1,258051 0,978300 9,62 56,41 296,90
        CONSUMO COMPENSADO (KWH) 50,00 1,258051 0,978300 9,62 56,41 296,90
        CONSUMO (KWH) 236,00 1,258051 0,978300 9,62 56,41 296,90
        ADICIONAL BANDEIRA 0,01 0,07 0,37
        CIP-ILUM PUB PREF MUNIC 8,48
        TRIBUTO BASE(R$) ALIQUOTA(%) VALOR(R$)
        ICMS 297,27 19,0000 56,48
        PIS 240,79 0,7134 1,72
        COFINS 240,79 3,2894 7,92
        INFORMACOES PARA O CLIENTE
        PERIODOS: BAND. TARIF.: AMARELA : 30/12 - 31/12 VERDE : 01/01 - 28/01
        RESERVADO AO FISCO
        """;

    // Conta Equatorial Maranhão fictícia (mesmo modelo do Pará): 30 kWh, ICMS 18% (a alíquota de
    // 2023 — o parser lê a impressa, nunca assume os 23% atuais); um só período de bandeira (Verde).
    private const string EquatorialMaBill = """
        EQUATORIAL MARANHAO DISTRIBUIDORA DE ENERGIA S.A.
        CNPJ: 06.272.793/0001-84 INSC. ESTADUAL: 120.515.11-3
        DANF3E - DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA
        NOTA FISCAL N 123456 - SERIE 000
        CONTA MES 02/2023 VENCIMENTO 13/03/2023 TOTAL A PAGAR R$ 25,33
        DATA DAS LEITURAS: LEITURA ANTERIOR LEITURA ATUAL N DE DIAS PROXIMA LEITURA
        12/01/2023 11/02/2023 30 13/03/2023
        ITENS DE FATURA QUANT. PRECO UNIT.(R$) COM TRIBUTOS TARIFA UNIT.(R$) PIS/COFINS(R$) ICMS (R$) VALOR(R$)
        CONSUMO (KWH) 30,00 0,844333 0,650900 1,25 4,56 25,33
        TRIBUTO BASE(R$) ALIQUOTA(%) VALOR(R$)
        ICMS 25,33 18,0000 4,56
        PIS 20,77 1,0717 0,22
        COFINS 20,77 4,9469 1,03
        INFORMACOES PARA O CLIENTE
        PERIODOS: BAND. TARIF.: VERDE : 13/01 - 11/02
        RESERVADO AO FISCO
        """;

    // Conta Equatorial Goiás fictícia (mesmo modelo de base, variantes de GO): rótulos em MAIÚSCULAS,
    // 8 valores por linha (com Base e Alíquota de ICMS), e a bandeira na linha "ADC BANDEIRA
    // VERMELHA" (sem o bloco de períodos confirmado em conta GO).
    private const string EquatorialGoBill = """
        EQUATORIAL GOIAS DISTRIBUIDORA DE ENERGIA S/A
        CNPJ 01.543.032/0001-04
        CELG DISTRIBUICAO S A.
        DANF3E - DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA
        NOTA FISCAL N 123456 - SERIE 0
        CONTA MES SET/2024 VENCIMENTO 05/10/2024 TOTAL A PAGAR R$ 214,39
        DATA DAS LEITURAS: LEITURA ANTERIOR LEITURA ATUAL N DE DIAS PROXIMA LEITURA
        07/08/2024 05/09/2024 29 05/10/2024
        ITENS DE FATURA
        CONSUMO KWH 204,00 0,912400 186,13 5,79 186,13 19% 35,36 0,710630
        ADC BANDEIRA VERMELHA KWH 204,00 0,009878 2,02 0,06 2,02 19% 0,38 0,007694
        CONTRIB. ILUM. PUBLICA - MUNICIPAL 8,48
        TRIBUTO BASE(R$) ALIQUOTA(%) VALOR(R$)
        ICMS 186,13 19,0000 35,36
        PIS/PASEP 152,39 0,6852 1,04
        COFINS 152,39 3,1595 4,81
        RESERVADO AO FISCO
        """;

    // Conta CPFL Piratininga fictícia (DANF3E Série 0, mês com bandeira Amarela): mesmos rótulos da
    // RGE ("Consumo Uso Sistema [KWh]-TUSD" / "Consumo - TE"), tarifa sem impostos na 1ª coluna
    // (8 casas); a linha de datas traz atual | anterior | nº de dias e a próxima leitura vem em
    // linha própria. Valores da DANF3E real JAN/2026 (Sorocaba/SP).
    private const string CpflPiratiningaBill = """
        COMPANHIA PIRATININGA DE FORCA E LUZ
        RUA JORGE DE FIGUEIREDO CORREA, 1632 - JD. PROF. TARCILIA - CAMPINAS - SP
        CNPJ: 04.172.213/0001-51
        DANF3E - DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA
        NOTA FISCAL N 006599904 - SERIE 0
        REFERENCIA JAN/2026 VENCIMENTO 08/02/2026 TOTAL A PAGAR R$ 228,73
        2002773589 09/01/2026 11/12/2025 29
        PROXIMA LEITURA 06/02/2026
        CONSUMO USO SISTEMA [KWH]-TUSD JAN/26 KWH 238,0000 0,39564000 0,50516807 120,23 120,23 18,00 21,64 0,79 3,64
        CONSUMO - TE JAN/26 KWH 238,0000 0,34405000 0,43928572 104,55 104,55 18,00 18,82 0,69 3,16
        ADICIONAL DE BANDEIRA AMARELA JAN/26 KWH 3,95 3,95 18,00 0,71 0,03 0,12
        TRIBUTO BASE(R$) ALIQUOTA(%) VALOR(R$)
        PIS 187,56 0,80 1,51
        COFINS 187,56 3,69 6,92
        ICMS 228,73 18,00 41,17
        RESERVADO AO FISCO
        """;

    // Conta Energisa Mato Grosso fictícia (DANF3E, tarifa combinada): uma só linha "Consumo em kWh",
    // tarifa sem impostos na última coluna (6 casas); os % de PIS/COFINS não são impressos no
    // modelo da MT — ficam para a revisão. Valores da DANF3E real DEZ/2024 (Cuiabá/MT).
    private const string EnergisaMtBill = """
        ENERGISA MATO GROSSO - DISTRIBUIDORA DE ENERGIA S.A.
        RUA VEREADOR JOAO BARBOSA CARAMURU, 184, CUIABA/MT - CEP 78010-900
        CNPJ 03.467.321/0001-99 INSC. EST. 13.020.425-0
        DANF3E - DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA
        NOTA FISCAL N 051.648.333 - SERIE :001
        31/10/2024 05/12/2024 35 07/01/2025
        CONSUMO EM KWH KWH 622 1,086150 675,59 33,63 675,59 17 114,85 0,847430
        ADIC. B. AMARELA 12,87 0,64 12,87 17 2,18
        RESERVADO AO FISCO
        """;

    // Conta Energisa Paraíba fictícia (mesmo modelo da MT): linha "Consumo em kWh" com tarifa na
    // última coluna; duas linhas "Adic. B. Vermelha" com o mesmo rótulo (dois patamares da mesma
    // cor no ciclo misto de AGO/2025). Valores de JAN/2025 (consumo e tarifa) e AGO/2025 (bandeira).
    private const string EnergisaPbBill = """
        ENERGISA PARAIBA - DISTRIBUIDORA DE ENERGIA S/A
        BR 230, KM 25 - CRISTO REDENTOR - JOAO PESSOA / PB - CEP 58071-680
        CNPJ 09.095.183/0001-40 INSC. EST. 16.015.823-0
        DANF3E - DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA
        NOTA FISCAL N 006.160.516 - SERIE: 002
        10/07/2025 12/08/2025 33 10/09/2025
        CONSUMO EM KWH KWH 805,00 0,782930 630,26 30,66 630,26 20 126,05 0,588270
        ADIC. B. VERMELHA 1,14
        ADIC. B. VERMELHA 1,11
        TRIBUTO BASE(R$) ALIQUOTA(%) VALOR(R$)
        PIS 630,26 0,9383 5,91
        COFINS 630,26 4,3217 27,24
        ICMS 630,26 20,00 126,05
        RESERVADO AO FISCO
        """;

    // Conta Energisa Paraíba fictícia, Tarifa Social (B1.2): QUATRO linhas de faixa com rótulos e
    // tarifas diferentes — o parser soma os kWh e pondera a tarifa. Valores da conta real DEZ/2024.
    private const string EnergisaPbSocialBill = """
        ENERGISA PARAIBA - DISTRIBUIDORA DE ENERGIA S/A
        CNPJ 09.095.183/0001-40
        DANF3E - DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA
        CONSUMO ATE 30KWH-BR KWH 30 0,244860 7,34 0,35 7,34 20 1,46 0,184070
        CONSUMO - 31 A 100KWH-BR KWH 70 0,419770 29,38 1,41 29,38 20 5,88 0,315560
        CONSUMO - 101 A 220KWH-BR KWH 120 0,629680 75,56 3,65 75,56 20 15,11 0,473350
        CONSUMO ACIMA DE 220KWH-BR KWH 438 0,699650 306,45 14,79 306,45 20 61,29 0,525950
        SUBSIDIO 42,65 2,06 20 8,53
        """;

    // Conta Energisa Paraíba fictícia com consumo abaixo do mínimo (JUL/2025): não há linha de
    // consumo — entra "Custo de Disponibilidade" e o consumo é o mínimo do monofásico (30 kWh).
    private const string EnergisaPbAvailabilityBill = """
        ENERGISA PARAIBA - DISTRIBUIDORA DE ENERGIA S/A
        CNPJ 09.095.183/0001-40
        DANF3E - DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA
        LIGACAO: MONOFASICO
        CUSTO DE DISPONIBILIDADE 23,38 1,06 23,38 20 4,68
        """;

    // Conta Energisa Mato Grosso do Sul fictícia (mesmo modelo da MT): a "Tarifa Unit." vem logo
    // depois do Valor (4ª coluna) e a última coluna é o ICMS — não a tarifa. Valores da conta
    // real B1 JUN/2026 (Campo Grande/MS).
    private const string EnergisaMsBill = """
        ENERGISA MATO GROSSO DO SUL - DISTR. DE ENERGIA S.A.
        AV. GURY MARQUES, 8000, CAMPO GRANDE/MS - CEP 79072-900
        CNPJ 15.413.826/0001-50 INSC. EST. 28.105.553-0
        DANF3E - DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA
        NOTA FISCAL N 016.992.209 - SERIE: 002
        19/05/2026 18/06/2026 30 17/07/2026
        CONSUMO EM KWH KWH 589,00 1,305940 769,20 0,986600 57,34 769,20 17 130,76
        ADIC. B. AMARELA 14,69 1,09 14,69 17 2,50
        TRIBUTO BASE(R$) ALIQUOTA(%) VALOR(R$)
        PIS 650,62 1,6019 10,42
        COFINS 650,62 7,3786 48,01
        ICMS 783,89 17,00 133,26
        RESERVADO AO FISCO
        """;

    // Conta Energisa Sergipe fictícia (mesmo modelo da MT): linha "Consumo em kWh" com tarifa na
    // última coluna; sem linha de adicional = Verde. Valores da DANF3E real JAN/2025 (B1, 103 kWh,
    // Aracaju/SE): leituras 12/12/2024, 13/01 e 12/02/2025; PIS 1,0845% e COFINS 4,9955% do bloco.
    private const string EnergisaSeBill = """
        ENERGISA SERGIPE-DISTRIB.ENERGIA SA
        RUA MIN APOLONIO SALES, 81 - INACIO BARBOSA ARACAJU/SE - CEP 49040-150
        CNPJ 13.017.462/0001-63 INSC. EST. 270.767.436
        DANF3E - DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA
        NOTA FISCAL N 001.867.869 - SERIE: 002
        12/12/2024 13/01/2025 32 12/02/2025
        CONSUMO EM KWH KWH 103,00 0,875320 90,15 4,44 90,15 19 17,12 0,665910
        TRIBUTO BASE(R$) ALIQUOTA(%) VALOR(R$)
        PIS 73,01 1,0845 0,79
        COFINS 73,01 4,9955 3,65
        ICMS 90,15 19,00 17,12
        RESERVADO AO FISCO
        """;

    // Conta Energisa Sul-Sudeste fictícia (mesmo modelo da MT): tarifa da área de SP (0,745760) e
    // ICMS 12% (faixa de 91 a 200 kWh em SP). Valores da DANF3E real JUL/2026 (B1, 194 kWh,
    // Bragança Paulista/SP): leituras 02/06, 02/07 e 03/08/2026; PIS 0,9715% e COFINS 4,4721%.
    private const string EnergisaSulSudesteBill = """
        ENERGISA SUL-SUDESTE - DISTRIBUIDORA DE ENERGIA S.A.
        ROD. ASSIS CHATEAUBRIAND, KM 454/455, PRESIDENTE PRUDENTE/SP
        CNPJ 07.282.377/0001-20 INSC. EST. 562.408.684.115
        DANF3E - DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA
        NOTA FISCAL N 004.876.326 - SERIE: 001
        02/06/2026 02/07/2026 30 03/08/2026
        CONSUMO EM KWH KWH 194,00 0,907750 176,10 10,30 176,10 12 21,13 0,745760
        ADIC. B. AMARELA 4,44 0,25 4,44 12 0,53
        TRIBUTO BASE(R$) ALIQUOTA(%) VALOR(R$)
        PIS 154,97 0,9715 1,51
        COFINS 154,97 4,4721 6,93
        ICMS 176,10 12,00 21,13
        RESERVADO AO FISCO
        """;

    // Conta Energisa Tocantins fictícia (mesmo modelo da MT): ICMS 20% (o TO aplica 20% no
    // residencial). Valores da DANF3E real AGO/2023 (B1, 223 kWh): leituras 07/07, 08/08 e
    // 05/09/2023; PIS 1,0845% e COFINS 4,9955% do bloco.
    private const string EnergisaToBill = """
        ENERGISA TOCANTINS - DISTRIBUIDORA DE ENERGIA S.A.
        104 NORTE, CONJ. IV, LOTE 12A - PLANO DIRETOR NORTE PALMAS/TO - CEP 77006-032
        CNPJ 25.086.034/0001-71 INSC. EST. 29.031.998-6
        DANF3E - DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA
        NOTA FISCAL N 006.509.395 - SERIE: 002
        07/07/2023 08/08/2023 32 05/09/2023
        CONSUMO EM KWH KWH 223,00 1,005510 224,23 10,90 224,23 20 44,84 0,755510
        TRIBUTO BASE(R$) ALIQUOTA(%) VALOR(R$)
        PIS 179,39 1,0845 1,95
        COFINS 179,39 4,9955 8,96
        ICMS 224,23 20,00 44,84
        RESERVADO AO FISCO
        """;

    // Conta Energisa Rondônia fictícia (mesmo modelo da MT): ICMS 19,5% (confirmado nas duas
    // contas reais consultadas). Valores da DANF3E real JUL/2025 (B1 GD, 511 kWh): leituras
    // 04/06, 04/07 e 05/08/2025; PIS 1,0845% e COFINS 4,9955%. Sem linha de adicional = Verde —
    // o rótulo da linha de bandeira ("Adic. B. <COR>", quase certo) ainda não foi visto numa
    // extração de conta de RO: validar com uma conta real.
    private const string EnergisaRoBill = """
        ENERGISA RONDONIA - DISTR. DE ENERGIA S.A.
        AV. IMIGRANTES, 4137 INDUSTRIAL - PORTO VELHO - RO - CEP 76.821-063
        CNPJ 05.914.650/0001-66 IE: 255637
        DANF3E - DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA
        NOTA FISCAL N 003.517.289 - SERIE: 002
        04/06/2025 04/07/2025 30 05/08/2025
        CONSUMO EM KWH KWH 511,00 0,961680 491,42 24,05 491,42 19,5 95,82 0,727090
        TRIBUTO BASE(R$) ALIQUOTA(%) VALOR(R$)
        PIS 395,60 1,0845 4,29
        COFINS 395,60 4,9955 19,76
        ICMS 491,42 19,50 95,82
        RESERVADO AO FISCO
        """;

    // Conta Energisa Minas Rio fictícia (mesmo modelo da MT): ICMS 18% (MG). Valores da DANF3E
    // real OUT/2024 (B1, 174 kWh): linha de adicional Vermelha (1,97); PIS 0,6671% e COFINS
    // 3,0729% do bloco. As datas são fictícias (a conta real consultada não trazia as leituras
    // na extração).
    private const string EnergisaMinasRioBill = """
        ENERGISA MINAS RIO - DISTRIBUIDORA DE ENERGIA S.A.
        CNPJ 19.527.639/0001-58 INSC. EST. 153.056023-0000
        DANF3E - DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA
        NOTA FISCAL N 000.123.456 - SERIE: 002
        02/09/2024 02/10/2024 30 01/11/2024
        CONSUMO EM KWH KWH 174,00 0,988620 172,02 5,27 172,02 18 30,96 0,780360
        ADIC. B. VERMELHA 1,97 0,06 1,97 18 0,35
        TRIBUTO BASE(R$) ALIQUOTA(%) VALOR(R$)
        PIS 141,06 0,6671 0,94
        COFINS 141,06 3,0729 4,33
        ICMS 172,02 18,00 30,96
        RESERVADO AO FISCO
        """;

    // Conta Energisa Acre fictícia (mesmo modelo da MT): ciclo misto confirmado — DUAS linhas de
    // adicional (Amarela e Vermelha), então a bandeira do fim do ciclo fica para confirmar.
    // Valores da DANF3E real JUN/2025 (B1, 207 kWh): leituras 05/05, 04/06 e 04/07/2025;
    // PIS 0,8518% e COFINS 3,9235% do bloco.
    private const string EnergisaAcBill = """
        ENERGISA ACRE - DISTRIBUIDORA DE ENERGIA S.A.
        RUA VALERIO MAGALHAES, 226 - BOSQUE - RIO BRANCO - AC - CEP 69.900-685
        CNPJ 04.065.033/0001-70 IE: 0100414100146
        DANF3E - DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA
        NOTA FISCAL N 000.822.568 - SERIE: 002
        05/05/2025 04/06/2025 30 04/07/2025
        CONSUMO EM KWH KWH 207 1,039610 215,20 10,60 215,20 19 40,89 0,790890
        ADIC. B. AMARELA 4,43 0,22 4,43 19 0,84
        ADIC. B. VERMELHA 1,64 0,07 1,64 19 0,31
        TRIBUTO BASE(R$) ALIQUOTA(%) VALOR(R$)
        PIS 174,31 0,8518 1,48
        COFINS 174,31 3,9235 6,84
        ICMS 215,20 19,00 40,89
        RESERVADO AO FISCO
        """;

    // Conta EDP Espírito Santo fictícia (mesmo layout da EDP SP, parser EDP): linhas "TUSD - Consumo"
    // e "TE - Consumo"; a tarifa lida é a da coluna depois da quantidade (a que fecha o Valor).
    // TUSD da conta real NOV/2025 (Vila Velha/ES, 50 kWh, ICMS 12%); TE com valores fictícios no
    // mesmo formato (a conta B3 de referência não traz a TE extraída). Bandeira Verde no mês.
    private const string EdpEsBill = """
        EDP ES DISTRIB DE ENERGIA SA
        RUA FLORENTINO FALLER 80 ENSEADA DO SUA VITORIA CEP 29050-310
        CNPJ 28.152.650/0001-71 - INSCRICAO ESTADUAL 080250165
        NOTA FISCAL N 043.072.087 | SERIE UNICA | EMISSAO: 06/11/2025
        07/10/2025 05/11/2025 29 04/12/2025
        0605 TUSD - Consumo kWh 50,0000 0,53640000 26,82 1,51 15,64 12,000 1,88 0,46863000
        0601 TE - Consumo kWh 50,0000 0,41000000 20,50 1,16 12,05 12,000 1,45 0,35800000
        PIS 44,38 1,080 0,48
        COFINS 44,38 4,980 2,21
        VERDE: 07/10/2025 a 05/11/2025-29 dias
        TOTAL 47,32
        """;

    // Conta Neoenergia Cosern fictícia (modelo DANF3E unificado, mês verde): mesmos rótulos e
    // valores do modelo oficial set/2026 da Cosern; a frase da bandeira em INFORMACOES IMPORTANTES.
    private const string CosernBill = """
        COMPANHIA ENERGETICA DO RIO GRANDE DO NORTE
        COSERN
        RUA MERMOZ, 150, BALDO, NATAL, RIO GRANDE DO NORTE CEP 59025-250
        CNPJ 08.324.196/0001-81 | INSCRICAO ESTADUAL 20055199-0
        DANF3E - DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA
        REF: 04/2026 TOTAL A PAGAR 83,44 VENCIMENTO 18/04/2026
        DATAS DE LEITURAS: LEITURA ANTERIOR LEITURA ATUAL N DE DIAS PROXIMA LEITURA
        31/01/2025 28/02/2025 28 31/03/2025
        ITENS DE FATURA UNID. QUANT. PRECO UNIT. COM TRIB. (R$) VALOR (R$) PIS/COFINS (R$) BASE CALC. ICMS (R$) ALIQUOTA ICMS (%) ICMS (R$) TARIFA UNIT. (R$)
        CONSUMO - TUSD KWH 76 0,57337503 43,58 2,48 43,58 20 8,72 0,43260000
        CONSUMO - TE KWH 76 0,41305269 31,39 1,79 31,39 20 6,28 0,31164000
        ILUM PUB MUNICIPAL 1,0000 10,31
        MEDIDOR 123456 LEITURA ANTERIOR 10000 LEITURA ATUAL 10076 CONSTANTE 1 CONSUMO KWH 76
        INFORMACOES IMPORTANTES
        NA DATA DA LEITURA A BANDEIRA EM VIGOR É A VERDE.
        BASE DE CALCULO (R$) ALIQUOTA (%) VALOR (R$)
        PIS 59,96 1,02 0,61
        COFINS 59,96 4,67 2,80
        ICMS 59,96 20,00 11,99
        RESERVADO AO FISCO
        """;

    // Conta Neoenergia Brasília fictícia (modelo DANF3E unificado, mês amarelo): mesmos rótulos e
    // valores ilustrativos da lâmina oficial set/2026; a linha de adicional traz o rótulo curto
    // real "ACRES. BAND. AMARELA" (conta real JUL/2026) — sem a frase da bandeira, para exercitar
    // o ajuste do parser Neoenergia que casa a linha por "Band.".
    private const string BrasiliaBill = """
        NEOENERGIA DISTRIBUICAO BRASILIA S.A.
        SMAS PARKSHOPPING, S/IN, TR 1, LT A BL 01, TOR 1, SL 401, GUARA, BRASILIA - DF. CEP: 71219-900
        CNPJ: 07.522.669/0001-92 | INSC. EST.
        DANF3E - DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA
        REF: 04/2026 TOTAL A PAGAR 83,44 VENCIMENTO 18/04/2026
        DATAS DE LEITURAS: LEITURA ANTERIOR LEITURA ATUAL N DE DIAS PROXIMA LEITURA
        10/03/2026 08/04/2026 29 09/05/2026
        ITENS DE FATURA UNID. QUANT. PRECO UNIT. COM TRIB. (R$) VALOR (R$) PIS/COFINS (R$) BASE CALC. ICMS (R$) ALIQUOTA ICMS (%) ICMS (R$) TARIFA UNIT. (R$)
        CONSUMO - TUSD KWH 76 0,57337503 43,58 2,48 43,58 20 8,72 0,43260000
        CONSUMO - TE KWH 76 0,41305269 31,39 1,79 31,39 20 6,28 0,31164000
        ACRES. BAND. AMARELA 14,69 0,50 14,69 20,00 2,93
        ILUM. PUB. DISTRITAL 73,85
        MEDIDOR 123456 LEITURA ANTERIOR 10000 LEITURA ATUAL 10076 CONSTANTE 1 CONSUMO KWH 76
        BASE DE CALCULO (R$) ALIQUOTA (%) VALOR (R$)
        PIS 59,96 1,02 0,61
        COFINS 59,96 4,67 2,80
        ICMS 59,96 20,00 11,99
        RESERVADO AO FISCO
        """;

    // Conta Equatorial Piauí fictícia (mesmo modelo do Pará, tarifa combinada): uma só linha
    // "Consumo (kWh)", tarifa na coluna "Tarifa Unit." (6 casas); bandeira no bloco
    // "Períodos: Band. Tarif." (período único, Vermelha). Valores da conta B1 AGO/2025.
    private const string EquatorialPiBill = """
        EQUATORIAL PIAUI DISTRIBUIDORA DE ENERGIA S.A.
        RUA JOAO CABRAL, 730, CENTRO SUL - TERESINA - PI
        CNPJ: 06.840.748/0001-89 | INSC. ESTADUAL: 19.301.383-5
        DANF3E - DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA
        NOTA FISCAL N 058745783 - SERIE 000 / DATA DE EMISSAO: 21/08/2025
        CONTA MES 08/2025 VENCIMENTO 10/09/2025 TOTAL A PAGAR R$ 252,41
        DATA DAS LEITURAS: LEITURA ANTERIOR LEITURA ATUAL N DE DIAS PROXIMA LEITURA
        21/07/2025 21/08/2025 31 20/09/2025
        ITENS DE FATURA QUANT. PRECO UNIT.(R$) COM TRIBUTOS TARIFA UNIT.(R$) PIS/COFINS(R$) ICMS (R$) VALOR(R$)
        CONSUMO (KWH) 219 1,152557 0,829000 14,07 56,79 252,41
        ADICIONAL BANDEIRA 1,14 4,64 20,61
        CIP-ILUM PUB PREF MUNIC 8,48
        TRIBUTO BASE(R$) ALIQUOTA(%) VALOR(R$)
        ICMS 273,02 22,5000 61,43
        PIS 211,59 1,2808 2,71
        COFINS 211,59 5,9068 12,50
        INFORMACOES PARA O CLIENTE
        PERIODOS: BAND. TARIF.: VERMELHA : 22/07 - 21/08
        RESERVADO AO FISCO
        """;

    // Conta Equatorial Alagoas fictícia (mesmo modelo do Piauí): uma só linha "Consumo (kWh)",
    // tarifa na coluna "Tarifa Unit." (6 casas); bandeira Vermelha no bloco de períodos.
    // Valores da conta B1 OUT/2024.
    private const string EquatorialAlBill = """
        EQUATORIAL ALAGOAS DISTRIBUIDORA DE ENERGIA S.A.
        AV. FERNANDES LIMA, 3349, GRUTA DE LOURDES - MACEIO - AL
        CNPJ: 12.272.084/0001-00 | INSC. ESTADUAL: 24.007.177-8
        DANF3E - DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA
        NOTA FISCAL N 041018308 - SERIE 000 / DATA DE EMISSAO: 16/10/2024
        CONTA MES 10/2024 VENCIMENTO 10/11/2024 TOTAL A PAGAR R$ 226,98
        DATA DAS LEITURAS: LEITURA ANTERIOR LEITURA ATUAL N DE DIAS PROXIMA LEITURA
        17/09/2024 16/10/2024 29 16/11/2024
        ITENS DE FATURA QUANT. PRECO UNIT.(R$) COM TRIBUTOS TARIFA UNIT.(R$) PIS/COFINS(R$) ICMS (R$) VALOR(R$)
        CONSUMO (KWH) 198 1,146364 0,862930 10,73 45,40 226,98
        ADICIONAL BANDEIRA 0,79 3,34 16,69
        CIP-ILUM PUB PREF MUNIC 8,48
        TRIBUTO BASE(R$) ALIQUOTA(%) VALOR(R$)
        ICMS 243,67 20,0000 48,74
        PIS 194,93 1,0534 2,05
        COFINS 194,93 4,8566 9,47
        INFORMACOES PARA O CLIENTE
        PERIODOS: BAND. TARIF.: VERMELHA : 17/09 - 16/10
        RESERVADO AO FISCO
        """;

    // Conta CEA / Equatorial Amapá fictícia (modelo Equatorial atual, tarifa combinada): uma só
    // linha "Consumo (kWh)", tarifa na coluna "Tarifa Unit." (6 casas); sem bloco de períodos e
    // sem linha de adicional — Verde pelo padrão do modelo. Valores da conta JAN/2025 (Macapá/AP).
    private const string CeaBill = """
        CEA GRUPO EQUATORIAL
        EQUATORIAL AMAPA DISTRIB. DE ENERGIA S.A.
        AVE PADRE JULIO MARIA LOMBAERD, 1900 - SANTA RITA - MACAPA - AP, CEP: 68900-030
        CNPJ 05.965.546/0001-09 | INSC. ESTADUAL: 030029940
        DANF3E - DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA
        NOTA FISCAL N 007205933 - SERIE 1
        DATA DAS LEITURAS: LEITURA ANTERIOR LEITURA ATUAL N DE DIAS PROXIMA LEITURA
        26/12/2024 23/01/2025 28 20/02/2025
        CONSUMO (KWH) 815,00 1,079202 0,808320 62,44 158,32 879,55
        TRIBUTO BASE(R$) ALIQUOTA(%) VALOR(R$)
        ICMS 879,55 18,0000 158,32
        PIS 721,23 1,5430 11,13
        COFINS 721,23 7,1162 51,32
        RESERVADO AO FISCO
        """;

    // Conta CEA fictícia no layout legado Série U (2022, doc consolidado seção 6): documento
    // "Nota Fiscal / Conta de Energia Elétrica - Série U" (não é DANF3E), bloco "Composição da
    // Tarifa" (TUSD/TE em R$) e "Itens Faturados" com a linha "Consumo 380 kWh a 0,712604 /
    // 0,539810" (TUSD e TE separados). PIS 1,3491% e COFINS 6,2709% do bloco de tributos; os
    // valores do bloco (base 475,92 = 380 × 1,252414) seguem a linha de consumo. O bloco ICMS
    // existe no layout, mas a alíquota da conta de 2022 não está no documento — a fixture não
    // traz linha de ICMS (fica null, para a revisão). Sem datas nem bandeira no documento.
    private const string CeaSerieUBill = """
        CEA
        CNPJ 05.965.546/0001-09
        NOTA FISCAL / CONTA DE ENERGIA ELETRICA - SERIE U
        COMPOSICAO DA TARIFA
        TUSD 270,79
        TE 205,13
        ITENS FATURADOS
        CONSUMO 380 KWH A 0,712604 / 0,539810
        PIS 475,92 1,3491 6,42
        COFINS 475,92 6,2709 29,84
        """;

    // Conta CPFL Santa Cruz fictícia (Série C, mês verde): linhas 0605/0601 com tarifa COM tributos;
    // tarifas sem impostos no bloco "Consumo" do rodapé (8 casas); bandeira no bloco de dias.
    // Valores da conta B3 DEZ/2023 (São José do Rio Preto/SP).
    private const string CpflSantaCruzBill = """
        COMPANHIA JAGUARI DE ENERGIA
        CPFL SANTA CRUZ
        CNPJ 53.859.112/0001-69
        CONTA DE ENERGIA ELETRICA SERIE C
        CONTA CONTRATO 123456789 INSTALACAO 987654321 LEITURA PROXIMO MES 29/01/2024
        CLASSIFICACAO CONVENCIONAL B3 COMERCIAL OUTROS SERVICOS ATIVIDADES - TRIFASICO 220 / 127 V
        PIS 0,88% COFINS 4,09%
        COD. DESCRICAO DA OPERACAO MES REF. QUANT. FATURADA UNID. MED. TARIFA COM TRIBUTOS R$ VALOR TOTAL DA OPERACAO R$ BASE CALCULO ICMS R$ ALIQ. ICMS ICMS BASE CALCULO PIS/COFINS PIS % COFINS % BANDEIRAS TARIFARIAS (DIAS)
        0605 ENERGIA ATIVA FORNECIDA - TUSD 12/2023 4029 KWH 0,47689750 1921,63 1921,63 18,00 345,89
        0601 ENERGIA ATIVA FORNECIDA - TE 12/2023 4029 KWH 0,40916853 1648,54 1648,54 18,00 296,74
        CONSUMO
        CONSUMO KWH 4029
        TUSD 0,37162000
        TE 0,31884000
        TOTAL DISTRIBUIDORA 3570,17 TOTAL CONSOLIDADO 3600,00
        BANDEIRAS TARIFARIAS (DIAS) VERDE 22 DIAS VERDE 11 DIAS
        0807 CONTRIB. CUSTEIO IP-CIP MUNICIPAL 10,31
        MEDIDOR 123456 LEITURA ANTERIOR 29/11/2023 LEITURA ATUAL 29/12/2023 FATOR 1 CONSUMO 4029
        RESERVADO AO FISCO
        """;

    // Conta Âmbar Amazonas fictícia (layout próprio, Série 001, mês vermelho patamar 1): uma só
    // linha "Consumo <kWh> kWh a <tarifa>" com a bandeira embutida na tarifa impressa; a base é
    // (580,53 − 29,14) / 654 = 0,843105 (REH 0,843040, resíduo do arredondamento da linha de
    // Adicional — tolerância 0,0001). ICMS mascarado como "(*)" (não extraível); a linha do
    // medidor ("CONSUMO 4803 4149 1 654") não pode casar como linha de consumo. Valores da DANF3E
    // real NOV/2025 (Amazonas Energia, marca anterior à Âmbar).
    private const string AmbarAmBill = """
        AMBAR ENERGIA AMAZONAS S.A.
        AV. DJALMA BATISTA, 4400, UNIDADE 2, FLORES, MANAUS/AM
        CNPJ 02.341.467/0001-20 INSC. ESTADUAL 42156092
        DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA
        NOTA FISCAL Nº 109370264 SERIE 001 DATA DE EMISSAO: 26/11/2025
        DADOS DA UNIDADE CONSUMIDORA
        GRUPO B B1 RESIDENCIAL RESIDENCIAL NORMAL LIGACAO TRIFASICA FATURAMENTO NORMAL MODALIDADE CONVENCIONAL GR.B
        DATAS DA LEITURA
        LEITURA ANTERIOR 29/10/2025 LEITURA ATUAL 27/11/2025 PROXIMA LEITURA 27/12/2025
        DIAS DE CONSUMO 29 EMISSAO 26/11/2025 APRESENTACAO 27/11/2025
        DADOS DA LEITURA
        CONSUMO 4803 4149 1 654
        DESCRICAO DA CONTA ITENS FINANCEIROS
        DESCRICAO TAR. SEM IMPOSTOS VALOR (R$)
        CONSUMO 654 KWH A 0,887670 0,887670 580,53
        ADICIONAL BANDEIRA VERMELHA - 29,14
        CONTRIBUICAO DE ILUMINACAO PUBLICA (COSIP) 53,33
        DETALHAMENTO DE TRIBUTOS
        BASE DE CALCULO (R$) ALIQUOTA (%) VALOR (R$)
        ICMS (*) (*) (*)
        PIS 0,0000 0,00
        COFINS 0,0000 0,00
        MES/ANO BANDEIRA TARIFARIA R$/KWH
        10/2025 VERMELHA PATAMAR I 0,04463
        11/2025 VERMELHA PATAMAR I 0,04463
        HISTORICO DE MEDICAO (KWH)
        RESERVADO AO FISCO
        """;

    // Conta Âmbar Amazonas fictícia, ciclo misto (DEZ/2025): duas linhas de Adicional (Amarela +
    // Vermelha) e a tabela mensal decide — a última linha (12/2025 Amarela) é a vigente no fim do
    // ciclo. Tarifa base (946,21 − 16,84 − 8,61) / 1092 = 0,843187. Valores da Via para Pagamento
    // DEZ/2025 (o período 25/11–23/12/2025 é o da Via; a DANF3E traz as mesmas linhas).
    private const string AmbarAmMixedBill = """
        AMBAR ENERGIA AMAZONAS S.A.
        AV. DJALMA BATISTA, 4400, UNIDADE 2, FLORES, MANAUS/AM
        CNPJ 02.341.467/0001-20 INSC. ESTADUAL 42156092
        DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA
        NOTA FISCAL Nº 109370300 SERIE 001 DATA DE EMISSAO: 23/12/2025
        DADOS DA UNIDADE CONSUMIDORA
        GRUPO B B1 RESIDENCIAL RESIDENCIAL NORMAL LIGACAO TRIFASICA FATURAMENTO NORMAL MODALIDADE CONVENCIONAL GR.B
        DATAS DA LEITURA
        LEITURA ANTERIOR 25/11/2025 LEITURA ATUAL 23/12/2025 PROXIMA LEITURA 23/01/2026
        DIAS DE CONSUMO 28 EMISSAO 23/12/2025 APRESENTACAO 23/12/2025
        DESCRICAO DA CONTA ITENS FINANCEIROS
        DESCRICAO TAR. SEM IMPOSTOS VALOR (R$)
        CONSUMO 1092 KWH A 0,866493 0,866493 946,21
        ADICIONAL BANDEIRA AMARELA - 16,84
        ADICIONAL BANDEIRA VERMELHA - 8,61
        CONTRIBUICAO DE ILUMINACAO PUBLICA (COSIP) 80,00
        DETALHAMENTO DE TRIBUTOS
        BASE DE CALCULO (R$) ALIQUOTA (%) VALOR (R$)
        ICMS (*) (*) (*)
        PIS 0,0000 0,00
        COFINS 0,0000 0,00
        MES/ANO BANDEIRA TARIFARIA R$/KWH
        11/2025 VERMELHA PATAMAR I 0,04463
        12/2025 AMARELA 0,01885
        HISTORICO DE MEDICAO (KWH)
        RESERVADO AO FISCO
        """;

    // Conta Âmbar Amazonas fictícia com GD (AGO/2025): DUAS linhas "Consumo" com tarifas
    // diferentes (parte compensada sem bandeira + parte faturada com a bandeira embutida) — o
    // parser soma as duas; a base é (1.201,33 + 1.395,01 − 16,32 − 91,23) / 2.952 = 0,843086
    // (REH 0,843040, tolerância 0,0001). A tabela mensal termina em 08/2025 Vermelha Patamar 2.
    // Datas fictícias no mesmo formato (a conta real não traz as datas na extração consultada).
    private const string AmbarAmGdBill = """
        AMBAR ENERGIA AMAZONAS S.A.
        AV. DJALMA BATISTA, 4400, UNIDADE 2, FLORES, MANAUS/AM
        CNPJ 02.341.467/0001-20 INSC. ESTADUAL 42156092
        DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA
        NOTA FISCAL Nº 109370100 SERIE 001 DATA DE EMISSAO: 22/08/2025
        DADOS DA UNIDADE CONSUMIDORA
        GRUPO B B1 RESIDENCIAL RESIDENCIAL NORMAL LIGACAO TRIFASICA FATURAMENTO NORMAL MODALIDADE CONVENCIONAL GR.B
        DATAS DA LEITURA
        LEITURA ANTERIOR 24/07/2025 LEITURA ATUAL 22/08/2025 PROXIMA LEITURA 22/09/2025
        DIAS DE CONSUMO 29 EMISSAO 22/08/2025 APRESENTACAO 22/08/2025
        DESCRICAO DA CONTA ITENS FINANCEIROS
        DESCRICAO TAR. SEM IMPOSTOS VALOR (R$)
        CONSUMO 1425 KWH A 0,843040 0,843040 1.201,33
        CONSUMO 1527 KWH A 0,913569 0,913569 1.395,01
        ADICIONAL BANDEIRA VERMELHA - 16,32
        ADICIONAL BANDEIRA VERMELHA PATAMAR 2 - 91,23
        CREDITO DE GERACAO F/PONTA -1.201,33
        CONTRIBUICAO DE ILUMINACAO PUBLICA (COSIP) 80,00
        DETALHAMENTO DE TRIBUTOS
        BASE DE CALCULO (R$) ALIQUOTA (%) VALOR (R$)
        ICMS (*) (*) (*)
        PIS 0,0000 0,00
        COFINS 0,0000 0,00
        MES/ANO BANDEIRA TARIFARIA R$/KWH
        07/2025 VERMELHA PATAMAR I 0,04463
        08/2025 VERMELHA PATAMAR 2 0,07877
        HISTORICO DE MEDICAO (KWH)
        RESERVADO AO FISCO
        """;

    // Conta Âmbar Roraima fictícia (mesmo layout da AM, 04/2026): a linha traz DUAS tarifas — a
    // 1ª com tributos (0,986837) e a 2ª sem impostos (0,789470) — e o valor é kWh × 1ª; a tarifa
    // sem impostos é a 2ª. ICMS 20% no Detalhamento de Tributos; PIS/COFINS 0,0000 impressos
    // (poder público, B3). Sem tabela mensal legível e sem linha de Adicional — Verde pela regra
    // do modelo. Valores do modelo oficial 2023 e da DANF3E real 04/2026 (Roraima Energia, marca
    // anterior à Âmbar).
    private const string AmbarRrBill = """
        AMBAR RORAIMA ENERGIA S.A.
        AV. CAPITAO ENE GARCEZ 691 - CENTRO, BOA VISTA - RR, CEP: 69.301-160
        CNPJ 02.341.470/0001-44 INSC. ESTADUAL: 240070223
        DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA
        NOTA FISCAL Nº 20916660 SERIE 001 DATA DE EMISSAO: 22/04/2026
        DADOS DA UNIDADE CONSUMIDORA
        GRUPO B B3 PODER PUBLICO PP ESTADUAL LIGACAO TRIFASICA FATURAMENTO NORMAL MODALIDADE CONVENCIONAL GR.B
        LEITURA ANTERIOR 14/03/2026 LEITURA ATUAL 14/04/2026 PROXIMA LEITURA 13/05/2026
        DIAS DE CONSUMO 31 EMISSAO 22/04/2026 APRESENTACAO 17/04/2026
        DADOS DA LEITURA
        CONSUMO 4143 3958 1 185
        DESCRICAO DA CONTA ITENS FATURADOS
        DESCRICAO TAR. SEM IMPOSTOS VALOR (R$)
        CONSUMO 185 KWH A 0,986837 0,789470 182,56
        DETALHAMENTO DE TRIBUTOS
        BASE DE CALCULO (R$) ALIQUOTA (%) VALOR (R$)
        ICMS 182,56 20,00 36,51
        PIS 98,68 0,0000 0,00
        COFINS 98,68 0,0000 0,00
        HISTORICO DE MEDICAO (KWH)
        RESERVADO AO FISCO
        """;

    // Conta Sulgipe fictícia (DANF3E, mês vermelho patamar 2): a linha de consumo acima do mínimo
    // usa o rótulo "CONSUMO" — HIPÓTESE, não confirmado em conta real (as 3 contas reais são de
    // custo de disponibilidade; ver doc do lote 7). A linha de bandeira não traz a cor no rótulo
    // ("ADICIONAL DE BANDEIRA") — a cor vem da tarifa unitária 0,07877 (Vermelha P2). Os valores
    // da linha de consumo e da bandeira seguem a DANF3E real 09/2025 (50 kWh, tarifa 0,67933),
    // com as quantidades ajustadas para 175 kWh.
    private const string SulgipeBill = """
        COMPANHIA SUL SERGIPANA DE ELETRICIDADE
        RUA CAPITAO SALOMAO, 314, ESTANCIA-SE CEP 49200000
        CNPJ 13255658000196 - INSC. ESTADUAL 270034072
        DANF3E - DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA
        NOTA FISCAL Nº 123456 - SERIE 000 / DATA DE EMISSAO: 24/09/2025
        B3 - COMERCIAL - ASSOCIACAO E ENTIDADES FILANTROPICAS
        TIPO DE FORNECIMENTO: BIFASICO
        DATAS DE LEITURAS
        LEITURA ANTERIOR LEITURA ATUAL Nº DE DIAS PROXIMA LEITURA
        22/08/2025 23/09/2025 32 20/10/2025
        ENERGIA ATIVA-KWH UNICO 1457 1632 1 175
        ITENS DE FATURA
        UNID. QUANT. PRECO UNIT (R$) COM TRIBUTOS VALOR (R$) PIS/COFINS (R$) BASE CALC. ICMS (R$) ALIQUOTA ICMS (%) ICMS (R$) TARIFA UNIT. (R$)
        CONSUMO KWH 175 0,8772 153,51 3,92 153,51 20,00 30,70 0,67933
        ADICIONAL DE BANDEIRA 175 0,1018 17,82 0,45 17,82 20,00 3,56 0,07877
        CIP- PREFEITURA MUNICIPAL 1 7,95 7,95
        TRIBUTO BASE(R$) ALIQUOTA(%) VALOR(R$)
        ICMS 153,51 20,00 30,70
        PIS/PASEP 122,81 0,57 0,70
        COFINS 122,81 2,63 3,23
        RESERVADO AO FISCO
        """;

    // Conta ELFSM fictícia (DANF3E Série 0, DEZ/2023): rótulo "Consumo" com tarifa sem impostos na
    // última coluna (8 casas); datas com rótulos, ordem atual | anterior | dias | próxima prevista;
    // bandeira no bloco "Bandeiras tarifárias" — a vigente é a do SEGUNDO mês (dez/2023 VERDE).
    // A linha do medidor ("ENERGIA ATIVA CONSUMO 5237441 ...") não pode casar como consumo.
    // Valores da DANF3E real DEZ/2023.
    private const string ElfsmBill = """
        EMPRESA LUZ E FORCA SANTA MARIA S/A
        AV. ANGELO GIUBERTI, 385 - ESPLANADA - COLATINA - ES - 29702-712
        CNPJ Nº 27.485.069/0001-09 INSC. EST. 080.073.33-6
        DANF3E DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA
        NF3E Nº 123456 - SERIE 0 - DATA DE EMISSAO : 22/12/2023
        CLASSE / SUBCLASSE : RESIDENCIAL / RESIDENCIAL
        GRUPO / SUBGRUPO : B/B1
        TIPO DE LIGACAO : MONOFASICO
        MODALIDADE TARIFARIA : CONVENCIONAL MONOMIA
        DATAS DE LEITURAS : ATUAL : 21/12/2023 ANTERIOR : 23/11/2023 Nº DE DIAS : 28 PROXIMA PREVISTA : 22/01/2024
        ENERGIA ATIVA CONSUMO 5237441 14956 14805 1,0000000 151,000 KWH
        ITENS DE FATURA
        UNID. QUANTIDADE PRECO UNIT. R$ VALOR R$ PIS COFINS R$ BASE DE CALCULO ICMS R$ ALIQ. ICMS % ICMS R$ TARIFA UNIT. R$
        CONSUMO KWH 151,000 0,84476821 127,56 5,50 127,56 17,00 21,68 0,66477000
        CONTR IL PUB MUNIC 15,00
        BANDEIRAS TARIFARIAS - NOV/2023 VERDE R$ - DEZ/2023 VERDE R$ - ADICIONAL COBRADO : R$ 0,00.
        TRIBUTO BASE(R$) ALIQUOTA(%) VALOR(R$)
        PIS 105,88 0,93 % 0,98
        COFINS 105,88 4,27 % 4,52
        RESERVADO AO FISCO
        """;

    // Conta Cocel fictícia (DANF3E Série 000, NOV/2023, mês verde): rótulo "CONSUMO" com tarifa
    // sem impostos na última coluna (5 casas); sem linha de bandeira (mês verde). Valores da
    // DANF3E real NOV/2023.
    private const string CocelBill = """
        DANF3E - DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA
        CIA. CAMPOLARGUENSE DE ENERGIA
        CNPJ 75805895000130 - INSC. ESTADUAL 1080203000
        NOTA FISCAL Nº 123456 - SERIE 000 / DATA DE EMISSAO: 11/11/2023
        B1 - RESIDENCIAL - RESIDENCIAL
        TIPO DE FORNECIMENTO: BIFASICO
        DATAS DE LEITURAS
        LEITURA ANTERIOR LEITURA ATUAL Nº DE DIAS PROXIMA LEITURA
        10/10/2023 10/11/2023 31 11/12/2023
        ENERGIA ATIVA-KWH UNICO 1329 1504 1 175
        ITENS DE FATURA
        UNID. QUANT. PRECO UNIT (R$) COM TRIBUTOS VALOR (R$) PIS/COFINS (R$) BASE CALC. ICMS (R$) ALIQUOTA ICMS (%) ICMS (R$) TARIFA UNIT. (R$)
        CONSUMO KWH 175 0,7596 132,93 6,01 132,93 18,00 23,93 0,58853
        CONTRIB ILUMINACAO PUBLICA 1 16,77 16,77
        TRIBUTO BASE(R$) ALIQUOTA(%) VALOR(R$)
        PIS/PASEP 109,00 0,98 1,07
        COFINS 109,00 4,53 4,94
        ICMS 132,93 18,00 23,93
        RESERVADO AO FISCO
        """;

    // Conta Eletrocar fictícia (DANF3E Série 000, 06/2025, ciclo misto maio Amarela + junho
    // Vermelha P1): a frase preferencial "NO MÊS 06/2025 ESTÁ EM VIGOR A BANDEIRA TARIFÁRIA
    // VERMELHA PATAMAR 1." decide a bandeira do fim do ciclo (sem nota de ciclo misto). O preço
    // com tributos tem 8 casas (0,61157299) e a tarifa sem impostos é a coluna "Tarifa unit."
    // (5 casas). B3 isento (ICMS 0%). Valores da DANF3E real 06/2025.
    private const string EletrocarBill = """
        DANF3E - DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA
        CENTRAIS ELETRICAS DE CARAZINHO S/A
        CNPJ 88446034000155 - INSC. ESTADUAL 0250053039
        NOTA FISCAL Nº 1742083 - SERIE 000 / DATA DE EMISSAO: 30/06/2025
        B3 - PODER PUBLICO - PODER PUBLICO ESTADUAL OU DISTRITAL
        TIPO DE FORNECIMENTO: TRIFASICO
        MODALIDADE TARIFARIA: CONVENCIONAL
        DATAS DE LEITURAS
        LEITURA ANTERIOR LEITURA ATUAL Nº DE DIAS PROXIMA LEITURA
        27/05/2025 26/06/2025 30 25/07/2025
        3820013 ENERGIA ATIVA-KWH UNICO 85067 87540 1 2473
        ITENS DE FATURA
        UNID. QUANT. PRECO UNIT (R$) COM TRIBUTOS VALOR (R$) PIS/COFINS ICMS (R$) BASE CALC. ICMS (R$) ALIQUOTA ICMS (%) TARIFA UNIT. (R$)
        CONSUMO ENERGIA ELETRICA KWH KWH 2473 0,61157299 1.512,42 100,58 0,57090
        BANDEIRA TARIFARIA - AMARELA 330 0,02018182 6,66 0,44 0,01885
        BANDEIRA TARIFARIA VERMELHA PATAMAR 1. 2143 0,04780681 102,45 6,81 0,04463
        CIP - CUSTEIO ILUM.PUBLICA MUNICIPAL 10,00
        TRIBUTO VALOR (R$) BASE DE CALC. (R$) ALIQUOTA (%)
        PIS/PASEP 1.621,53 0,95 15,40
        COFINS 1.621,53 5,70 92,43
        ICMS 0,00 0,00 0,00
        MENSAGENS
        NO MES 06/2025 ESTA EM VIGOR A BANDEIRA TARIFARIA VERMELHA PATAMAR 1.
        RESERVADO AO FISCO
        """;

    // Conta Hidropan fictícia (DANF3E Série 000, 11/2025, ciclo todo vermelho P1): uma só linha
    // de adicional ("ADICIONAL BANDEIRA VERMELHA", tarifa unitária 0,04463) e a mensagem
    // "FATURA COM BANDEIRA TARIFARIA VERMELHA PROPORCIONAL EM SUA VIGENCIA." B3 isento (ICMS 0%).
    // Valores da DANF3E real 11/2025.
    private const string HidropanBill = """
        DANF3E - DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA
        HIDROPAN DISTRIBUICAO DE ENERGIA S.A.
        RUA 7 DE SETEMBRO, 918, PANAMBI-RS CEP 98280-000
        CNPJ 91.982.348/0001-87
        NOTA FISCAL Nº 963578 - SERIE 000 / DATA DE EMISSAO: 21/11/2025
        B3 - PODER PUBLICO - PODER PUBLICO ESTADUAL
        MODALIDADE TARIFARIA: CONVENCIONAL
        TIPO DE FORNECIMENTO: TRIFASICO
        DATAS DE LEITURAS
        LEITURA ANTERIOR LEITURA ATUAL Nº DE DIAS PROXIMA LEITURA
        23/10/2025 21/11/2025 29 22/12/2025
        3572088 ENERGIA ATIVA-KWH UNICO 14868 15318 1 450
        ITENS DE FATURA
        UNID. QUANT. PRECO UNIT (R$) COM TRIBUTOS VALOR (R$) PIS/COFINS ICMS (R$) BASE CALC. ICMS (R$) ALIQUOTA ICMS (%) TARIFA UNIT. (R$)
        CONSUMO KWH 450 0,64382 289,72 17,38 0,60519
        ADICIONAL BANDEIRA VERMELHA 450 0,04747 21,36 1,28 0,04463
        TRIBUTO VALOR (R$) BASE DE CALC. (R$) ALIQUOTA (%)
        PIS/PASEP 311,08 1,07 3,33
        COFINS 311,08 4,93 15,33
        ICMS 0,00 0,00 0,00
        MENSAGENS
        FATURA COM BANDEIRA TARIFARIA VERMELHA PROPORCIONAL EM SUA VIGENCIA.
        RESERVADO AO FISCO
        """;

    // Conta Muxenergia fictícia (DANF3E Série 000, 06/2026, ciclo todo amarelo): rótulo
    // "ENERGIA kWh NCM 27160000" com tarifa sem impostos na coluna "Tarifa unit." (5 casas). A
    // linha de datas traz o prefixo de origem ("ORIGEM LEITURA | LIDO ...") — o parser tolera o
    // token não-data antes das datas. B3 isento (ICMS 0%). Valores da DANF3E real 06/2026.
    private const string MuxenergiaBill = """
        DANF3E - DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA
        MUXFELDT, MARIN & CIA. LTDA.
        RUA DO COMERCIO, 1420, TAPEJARA-RS CEP 99950-000
        CNPJ 97.578.090/0001-34 - INSC. ESTADUAL 001.380.018.320
        NOTA FISCAL Nº 687089 - SERIE 000 / DATA DE EMISSAO: 29/06/2026
        B3 - PODER PUBLICO - PODER PUBLICO ESTADUAL
        MODALIDADE TARIFARIA: CONVENCIONAL
        TIPO DE FORNECIMENTO: TRIFASICO
        DATAS DE LEITURAS
        LEITURA ANTERIOR LEITURA ATUAL Nº DE DIAS PROXIMA LEITURA
        ORIGEM LEITURA | LIDO 27/05/2026 26/06/2026 30 27/07/2026
        1740249 ENERGIA ATIVA-KWH UNICO 36528 37411 1 883
        ITENS DE FATURA
        UNID. QUANT. PRECO UNIT (R$) COM TRIBUTOS VALOR (R$) PIS/COFINS ICMS (R$) BASE CALC. ICMS (R$) ALIQUOTA ICMS (%) TARIFA UNIT. (R$)
        ENERGIA KWH NCM 27160000 KWH 883 0,72621 641,24 21,55 0,70180
        ADICIONAL BANDEIRA AMARELA 883 0,01949 17,21 0,57 0,01885
        TRIBUTO VALOR (R$) BASE DE CALC. (R$) ALIQUOTA (%)
        PIS/PASEP 658,45 0,60 3,95
        COFINS 658,45 2,76 18,17
        ICMS 0,00 0,00 0,00
        RESERVADO AO FISCO
        """;

    // Conta Nova Palma fictícia (DANF3E Série 000, 12/2025, ciclo misto novembro Vermelha P1 +
    // dezembro Amarela): duas linhas de adicional em ORDEM FIXA (Amarela antes de Vermelha,
    // embora o Vermelha venha antes cronologicamente) — a ordem não isola a do fim do ciclo, então
    // a bandeira fica null para confirmar na revisão. Rótulo "Energia Ativa" (a linha do medidor
    // "ENERGIA ATIVA-KWH UNICO ..." não pode casar). B3 isento (ICMS 0%). Valores da DANF3E real
    // 12/2025.
    private const string NovaPalmaBill = """
        DANF3E - DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA
        NOVA PALMA ENERGIA LTDA
        AVENIDA VICENTE PIGATTO, 1049, FAXINAL DO SOTURNO-RS CEP 97220-000
        CNPJ 89.889.604/0001-44 - INSC. ESTADUAL 000.460.000.420
        NOTA FISCAL Nº 879151 - SERIE 000 / DATA DE EMISSAO: 26/12/2025
        B3 - PODER PUBLICO - PODER PUBLICO ESTADUAL
        MODALIDADE TARIFARIA: CONVENCIONAL
        TIPO DE FORNECIMENTO: TRIFASICO
        DATAS DE LEITURAS
        LEITURA ANTERIOR LEITURA ATUAL Nº DE DIAS PROXIMA LEITURA
        24/11/2025 24/12/2025 30 18/01/2026
        5614719 ENERGIA ATIVA-KWH UNICO 83376 84529 1 1153
        ITENS DE FATURA
        UNID. QUANT. PRECO UNIT (R$) COM TRIBUTOS VALOR (R$) PIS/COFINS ICMS (R$) BASE CALC. ICMS (R$) ALIQUOTA ICMS (%) TARIFA UNIT. (R$)
        ENERGIA ATIVA KWH 1153 0,79502 916,66 69,94 0,73436
        ADICIONAL BANDEIRA AMARELA 922 0,02041 18,82 1,44 0,01885
        ADICIONAL BANDEIRA VERMELHA 231 0,04831 11,16 0,85 0,04463
        TRIBUTO VALOR (R$) BASE DE CALC. (R$) ALIQUOTA (%)
        PIS/PASEP 946,64 1,36 12,87
        COFINS 946,64 6,27 59,36
        ICMS 0,00 0,00 0,00
        RESERVADO AO FISCO
        """;

    // Conta CEA / Equatorial Amapá fictícia com Tarifa Social (ajuste Equatorial da 13.12): DUAS
    // linhas "Consumo (kWh)" de mesma descrição, com tarifas diferentes — o parser soma o consumo
    // (100 + 200 = 300 kWh) e pondera a tarifa ((100×0,808320 + 200×0,900000) / 300 = 0,86944).
    // Mesma base da conta CEA JAN/2025 (datas, tributos com os mesmos % e Verde sem bloco de
    // períodos nem linha de adicional); as bases do bloco foram ajustadas ao novo total (347,92).
    private const string CeaSocialBill = """
        CEA GRUPO EQUATORIAL
        EQUATORIAL AMAPA DISTRIB. DE ENERGIA S.A.
        AVE PADRE JULIO MARIA LOMBAERD, 1900 - SANTA RITA - MACAPA - AP, CEP: 68900-030
        CNPJ 05.965.546/0001-09 | INSC. ESTADUAL: 030029940
        DANF3E - DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA
        NOTA FISCAL N 007205933 - SERIE 1
        DATA DAS LEITURAS: LEITURA ANTERIOR LEITURA ATUAL N DE DIAS PROXIMA LEITURA
        26/12/2024 23/01/2025 28 20/02/2025
        CONSUMO (KWH) 100,00 1,079202 0,808320 7,65 19,43 107,92
        CONSUMO (KWH) 200,00 1,200000 0,900000 18,00 43,20 240,00
        TRIBUTO BASE(R$) ALIQUOTA(%) VALOR(R$)
        ICMS 347,92 18,0000 62,63
        PIS 278,34 1,5430 4,29
        COFINS 278,34 7,1162 19,81
        RESERVADO AO FISCO
        """;

    private static bool Near(double? a, double b) => a is { } v && Math.Abs(v - b) < 1e-9;

    // Tolerância de 0,0001: a tarifa base da Âmbar é recuperada por (Σ Consumo − Σ Adicional) ÷ Σ kWh
    // e o resíduo vem do arredondamento das linhas de Adicional (provado em 3 contas, ver doc do lote 5).
    private static bool NearTol(double? a, double b, double tol) => a is { } v && Math.Abs(v - b) < tol;

    public static Task<int> RunAsync()
    {
        var failures = 0;
        void Check(string name, bool ok, string? detail = null)
        {
        if (!ok) failures++;
        Console.WriteLine($"{(ok ? "OK" : "FAIL")} {name} {detail ?? string.Empty}".TrimEnd());
        }

        // ---------- detecção da distribuidora ----------
        var detected = DistributorRegistry.Detect(EdpSingleFlag);
        Check("importacao: detecta EDP pelo nome no cabecalho", detected.Model?.Id == "edp-sp");
        Check("importacao: detecta EDP pelo CNPJ formatado, sem o nome no texto",
            DistributorRegistry.Detect(CnpjOnly).Model?.Id == "edp-sp");
        var unknown = DistributorRegistry.Detect(NotEdp);
        Check("importacao: texto sem identificacao nao casa com nenhum modelo (pede para escolher)",
            unknown.Model is null && !unknown.Ambiguous && unknown.Candidates.Count == DistributorRegistry.Models.Count);
        Check("importacao: o registro tem 40 distribuidoras (EDP, Cemig, Light, Enel, Neoenergia Coelba, Neoenergia Pernambuco, Copel, CPFL Paulista, Celesc, RGE, Neoenergia Elektro, Equatorial Pará, Equatorial Maranhão, Equatorial Goiás, CPFL Piratininga, Energisa Mato Grosso, Energisa Paraíba, Energisa Mato Grosso do Sul, EDP Espírito Santo, Neoenergia Cosern, Neoenergia Brasília, Equatorial Piauí, Equatorial Alagoas, Equatorial Amapá, CPFL Santa Cruz, Âmbar Amazonas, Âmbar Roraima, Sulgipe, ELFSM, Cocel, Eletrocar, Hidropan, Muxenergia, Nova Palma Energia, Energisa Sergipe, Energisa Sul-Sudeste, Energisa Tocantins, Energisa Rondônia, Energisa Minas Rio e Energisa Acre)",
            DistributorRegistry.Models.Count == 40
            && DistributorRegistry.Models[0].Id == "edp-sp"
            && DistributorRegistry.Models[1].Id == "cemig"
            && DistributorRegistry.Models[2].Id == "light"
            && DistributorRegistry.Models[3].Id == "enel"
            && DistributorRegistry.Models[4].Id == "neoenergia-coelba"
            && DistributorRegistry.Models[5].Id == "neoenergia-pe"
            && DistributorRegistry.Models[6].Id == "copel"
            && DistributorRegistry.Models[7].Id == "cpfl-paulista"
            && DistributorRegistry.Models[8].Id == "celesc"
            && DistributorRegistry.Models[9].Id == "rge"
            && DistributorRegistry.Models[10].Id == "neoenergia-elektro"
            && DistributorRegistry.Models[11].Id == "equatorial-pa"
            && DistributorRegistry.Models[12].Id == "equatorial-ma"
            && DistributorRegistry.Models[13].Id == "equatorial-go"
            && DistributorRegistry.Models[14].Id == "cpfl-piratininga"
            && DistributorRegistry.Models[15].Id == "energisa-mt"
            && DistributorRegistry.Models[16].Id == "energisa-pb"
            && DistributorRegistry.Models[17].Id == "energisa-ms"
            && DistributorRegistry.Models[18].Id == "edp-es"
            && DistributorRegistry.Models[19].Id == "neoenergia-cosern"
            && DistributorRegistry.Models[20].Id == "neoenergia-brasilia"
            && DistributorRegistry.Models[21].Id == "equatorial-pi"
            && DistributorRegistry.Models[22].Id == "equatorial-al"
            && DistributorRegistry.Models[23].Id == "equatorial-ap"
            && DistributorRegistry.Models[24].Id == "cpfl-santa-cruz"
            && DistributorRegistry.Models[25].Id == "ambar-am"
            && DistributorRegistry.Models[26].Id == "ambar-rr"
            && DistributorRegistry.Models[27].Id == "sulgipe"
            && DistributorRegistry.Models[28].Id == "elfsm"
            && DistributorRegistry.Models[29].Id == "cocel"
            && DistributorRegistry.Models[30].Id == "eletrocar"
            && DistributorRegistry.Models[31].Id == "hidropan"
            && DistributorRegistry.Models[32].Id == "muxenergia"
            && DistributorRegistry.Models[33].Id == "nova-palma"
            && DistributorRegistry.Models[34].Id == "energisa-se"
            && DistributorRegistry.Models[35].Id == "energisa-sul-sudeste"
            && DistributorRegistry.Models[36].Id == "energisa-to"
            && DistributorRegistry.Models[37].Id == "energisa-ro"
            && DistributorRegistry.Models[38].Id == "energisa-minas-rio"
            && DistributorRegistry.Models[39].Id == "energisa-ac");

        // ---------- detecção das novas distribuidoras (só pelo CNPJ) ----------
        Check("importacao: detecta Cemig pelo CNPJ, sem o nome no texto",
            DistributorRegistry.Detect(CnpjCemig).Model?.Id == "cemig");
        Check("importacao: detecta Light pelo CNPJ, sem o nome no texto",
            DistributorRegistry.Detect(CnpjLight).Model?.Id == "light");
        Check("importacao: detecta Enel SP pelo CNPJ, sem o nome no texto",
            DistributorRegistry.Detect(CnpjEnelSp).Model?.Id == "enel");
        Check("importacao: detecta Enel RJ pelo CNPJ, sem o nome no texto",
            DistributorRegistry.Detect(CnpjEnelRj).Model?.Id == "enel");
        Check("importacao: detecta Enel CE pelo CNPJ, sem o nome no texto",
            DistributorRegistry.Detect(CnpjEnelCe).Model?.Id == "enel");
        Check("importacao: detecta Enel pelo nome Eletropaulo, sem CNPJ",
            DistributorRegistry.Detect("ELETROPAULO METROPOLITANA ELETRICIDADE DE SAO PAULO SA").Model?.Id == "enel");

        // ---------- detecção do lote 1 (só pelo CNPJ ou só pelo nome) ----------
        Check("importacao: detecta Neoenergia Coelba pelo CNPJ, sem o nome no texto",
            DistributorRegistry.Detect(CnpjNeoenergiaCoelba).Model?.Id == "neoenergia-coelba");
        Check("importacao: detecta Neoenergia Pernambuco pelo CNPJ, sem o nome no texto",
            DistributorRegistry.Detect(CnpjNeoenergiaPe).Model?.Id == "neoenergia-pe");
        Check("importacao: detecta Copel pelo CNPJ, sem o nome no texto",
            DistributorRegistry.Detect(CnpjCopel).Model?.Id == "copel");
        Check("importacao: detecta CPFL Paulista pelo CNPJ, sem o nome no texto",
            DistributorRegistry.Detect(CnpjCpflPaulista).Model?.Id == "cpfl-paulista");
        Check("importacao: detecta Celesc pelo CNPJ, sem o nome no texto",
            DistributorRegistry.Detect(CnpjCelesc).Model?.Id == "celesc");
        Check("importacao: detecta Coelba pelo nome (COMPANHIA DE ELETRICIDADE DO ESTADO DA BAHIA), sem CNPJ",
            DistributorRegistry.Detect("COMPANHIA DE ELETRICIDADE DO ESTADO DA BAHIA").Model?.Id == "neoenergia-coelba");
        Check("importacao: detecta Pernambuco pelo nome (NEOENERGIA PERNAMBUCO), sem CNPJ",
            DistributorRegistry.Detect("NEOENERGIA PERNAMBUCO").Model?.Id == "neoenergia-pe");
        Check("importacao: detecta Celesc pelo nome (CELESC DISTRIBUICAO S.A.), sem CNPJ",
            DistributorRegistry.Detect("CELESC DISTRIBUICAO S.A.").Model?.Id == "celesc");

        // ---------- detecção do lote 2 (só pelo CNPJ ou só pelo nome) ----------
        Check("importacao: detecta RGE pelo CNPJ, sem o nome no texto",
            DistributorRegistry.Detect(CnpjRge).Model?.Id == "rge");
        Check("importacao: detecta RGE pelo CNPJ legado (Rio Grande Energia), sem o nome no texto",
            DistributorRegistry.Detect(CnpjRgeLegacy).Model?.Id == "rge");
        Check("importacao: detecta Neoenergia Elektro pelo CNPJ, sem o nome no texto",
            DistributorRegistry.Detect(CnpjElektro).Model?.Id == "neoenergia-elektro");
        Check("importacao: detecta Equatorial Pará pelo CNPJ, sem o nome no texto",
            DistributorRegistry.Detect(CnpjEquatorialPa).Model?.Id == "equatorial-pa");
        Check("importacao: detecta Equatorial Maranhão pelo CNPJ, sem o nome no texto",
            DistributorRegistry.Detect(CnpjEquatorialMa).Model?.Id == "equatorial-ma");
        Check("importacao: detecta Equatorial Goiás pelo CNPJ, sem o nome no texto",
            DistributorRegistry.Detect(CnpjEquatorialGo).Model?.Id == "equatorial-go");
        Check("importacao: detecta RGE pelo nome (RGE SUL DISTRIBUIDORA DE ENERGIA S.A.), sem CNPJ",
            DistributorRegistry.Detect("RGE SUL DISTRIBUIDORA DE ENERGIA S.A.").Model?.Id == "rge");
        Check("importacao: detecta Elektro pelo nome (ELEKTRO REDES S.A.), sem CNPJ",
            DistributorRegistry.Detect("ELEKTRO REDES S.A.").Model?.Id == "neoenergia-elektro");
        Check("importacao: detecta Equatorial Pará pelo nome (EQUATORIAL PARA DISTRIBUIDORA DE ENERGIA S.A.), sem CNPJ",
            DistributorRegistry.Detect("EQUATORIAL PARA DISTRIBUIDORA DE ENERGIA S.A.").Model?.Id == "equatorial-pa");
        Check("importacao: detecta Equatorial Goiás pelo nome (EQUATORIAL GOIAS DISTRIBUIDORA DE ENERGIA S/A), sem CNPJ",
            DistributorRegistry.Detect("EQUATORIAL GOIAS DISTRIBUIDORA DE ENERGIA S/A").Model?.Id == "equatorial-go");

        // ---------- parser EDP: uma bandeira ----------
        var single = EdpBillParser.Parse(EdpSingleFlag);
        Check("importacao EDP: tarifa sem tributos = TUSD + TE (0,51234567 + 0,39876543)",
            Near(single.TariffRsKwh, 0.91111110), single.TariffRsKwh?.ToString("0.00000000"));
        Check("importacao EDP: ICMS 18% da linha TUSD", Near(single.IcmsPercent, 18));
        Check("importacao EDP: PIS + COFINS somados (0,98 + 4,52 = 5,50)",
            Near(single.PisCofinsPercent, 5.50), single.PisCofinsPercent?.ToString("0.##"));
        Check("importacao EDP: bandeira ativa Verde, sem nota de ciclo misto",
            single.ActiveFlag == "green" && single.MixedFlagNote is null);
        Check("importacao EDP: leitura atual 04/11/2026 e proxima 05/12/2026",
            single.LastReadingDate == new DateTime(2026, 11, 4) && single.NextReadingDate == new DateTime(2026, 12, 5));
        Check("importacao EDP: consumo 187 kWh", Near(single.ConsumptionKwh, 187));

        // ---------- parser EDP: ciclo misto, ordem bruta ----------
        var mixed = EdpBillParser.Parse(EdpMixedRaw);
        Check("importacao EDP: ciclo misto soma a tarifa (0,60123456 + 0,44567890)",
            Near(mixed.TariffRsKwh, 1.04691346), mixed.TariffRsKwh?.ToString("0.00000000"));
        Check("importacao EDP: ciclo misto tem bandeira ativa Verde e nota da parte Amarela",
            mixed.ActiveFlag == "green" && mixed.MixedFlagNote is not null
            && mixed.MixedFlagNote.Contains("Amarela") && mixed.MixedFlagNote.Contains("Verde"),
            mixed.MixedFlagNote);
        Check("importacao EDP: kWh sob a Amarela no ciclo misto (132,5)",
            Near(mixed.MixedFlagKwh, 132.5));
        Check("importacao EDP: datas com valores espalhados (09/09, 09/10, 08/11)",
            mixed.LastReadingDate == new DateTime(2026, 10, 9) && mixed.NextReadingDate == new DateTime(2026, 11, 8));

        // ---------- campo ausente e bandeira vermelha ----------
        var noCofins = EdpBillParser.Parse(EdpSingleFlag.Replace("COFINS 170,38 4,52 7,70\n", ""));
        Check("importacao EDP: sem a linha do COFINS, PIS+COFINS fica nao encontrado sem quebrar",
            noCofins.PisCofinsPercent is null && Near(noCofins.TariffRsKwh, 0.91111110));
        var red = EdpBillParser.Parse(EdpSingleFlag.Replace("VERDE:", "VERMELHA:"));
        Check("importacao EDP: periodo Vermelha vira bandeira ativa vermelha, patamar I",
            red.ActiveFlag == "red" && red.RedFlagLevel == 1);
        var redStrayP2 = EdpBillParser.Parse(EdpSingleFlag + "TABELA DE TARIFAS VERMELHA PATAMAR 2 0,07877\n");
        Check("importacao EDP: 'PATAMAR 2' solto longe do periodo da bandeira nao vira patamar 2 (conta verde, patamar I)",
            redStrayP2.ActiveFlag == "green" && redStrayP2.RedFlagLevel == 1);

        // ---------- parser Cemig: linha única, datas sem ano ----------
        var cemig = CemigBillParser.Parse(CemigSingle);
        Check("importacao Cemig: tarifa unica = Tarifa Unit. 0,65313 (sem TUSD/TE separados)",
            Near(cemig.TariffRsKwh, 0.65313) && cemig.TusdRsKwh is null && cemig.TeRsKwh is null,
            cemig.TariffRsKwh?.ToString("0.00000000"));
        Check("importacao Cemig: ICMS 18% da linha de energia", Near(cemig.IcmsPercent, 18));
        Check("importacao Cemig: PIS + COFINS somados do Reservado ao Fisco (0,98 + 4,52 = 5,50)",
            Near(cemig.PisCofinsPercent, 5.50), cemig.PisCofinsPercent?.ToString("0.##"));
        Check("importacao Cemig: bandeira ativa Verde (ultimo mes citado), sem nota de ciclo misto",
            cemig.ActiveFlag == "green" && cemig.MixedFlagNote is null);
        Check("importacao Cemig: leituras sem ano inferidas (26/12/2023, 25/01/2024, 24/02/2024)",
            cemig.PreviousReadingDate == new DateTime(2023, 12, 26) && cemig.LastReadingDate == new DateTime(2024, 1, 25)
            && cemig.NextReadingDate == new DateTime(2024, 2, 24));
        Check("importacao Cemig: consumo 228 kWh", Near(cemig.ConsumptionKwh, 228));

        // ---------- parser Cemig: Tarifa Social (faixas) e ciclo misto ----------
        var social = CemigBillParser.Parse(CemigSocial);
        Check("importacao Cemig: Tarifa Social pondera as faixas ((30x0,40 + 70x0,60 + 100x0,70) / 200 = 0,62)",
            Near(social.TariffRsKwh, 0.62), social.TariffRsKwh?.ToString("0.00000000"));
        Check("importacao Cemig: Tarifa Social soma o consumo das faixas (200 kWh)",
            Near(social.ConsumptionKwh, 200));
        Check("importacao Cemig: ciclo misto tem bandeira ativa Verde, nota da parte Amarela e 85,5 kWh",
            social.ActiveFlag == "green" && social.MixedFlagNote is not null
            && social.MixedFlagNote.Contains("Amarela") && social.MixedFlagNote.Contains("Verde")
            && Near(social.MixedFlagKwh, 85.5), social.MixedFlagNote);

        // ---------- parser Light (rótulos PROVISÓRIOS) ----------
        var light = LightBillParser.Parse(LightBill);
        Check("importacao Light: tarifa sem tributos = TUSD + TE da coluna Tarifa uni. (0,58345678 + 0,30123456)",
            Near(light.TariffRsKwh, 0.88469134), light.TariffRsKwh?.ToString("0.00000000"));
        Check("importacao Light: ICMS 18% da linha TUSD", Near(light.IcmsPercent, 18));
        Check("importacao Light: PIS + COFINS somados do bloco Tributos (1,27 + 5,84 = 7,11)",
            Near(light.PisCofinsPercent, 7.11), light.PisCofinsPercent?.ToString("0.##"));
        Check("importacao Light: sem informacao de bandeira na conta, fica nao encontrada (rotulos provisorios)",
            light.ActiveFlag is null);
        Check("importacao Light: leituras 02/09, 04/10 e 03/11/2026 e consumo 228 kWh",
            light.PreviousReadingDate == new DateTime(2026, 9, 2) && light.LastReadingDate == new DateTime(2026, 10, 4)
            && light.NextReadingDate == new DateTime(2026, 11, 3) && Near(light.ConsumptionKwh, 228));
        var lightShort = LightBillParser.Parse(LightBill
            .Replace("TUSD KWH 228 0,68345678 155,83 7,79 155,83 18 28,05 0,58345678", "TUSD KWH 228 0,389320 88,77 0,302140")
            .Replace("TE KWH 228 0,35123456 80,08 4,00 80,08 18 14,41 0,30123456", "TE KWH 228 0,35123456 80,08 0,30123456"));
        Check("importacao Light: linha curta (4 numeros) nao inventa ICMS do preco — fica para confirmar (null), tarifa segue 0,302140 + 0,30123456",
            lightShort.IcmsPercent is null && Near(lightShort.TariffRsKwh, 0.60337456),
            lightShort.TariffRsKwh?.ToString("0.00000000"));

        // ---------- parser Enel SP ----------
        var enelSp = EnelBillParser.Parse(EnelSp);
        Check("importacao Enel SP: tarifa sem tributos do rodape (0,39603 + 0,26046 = 0,65649)",
            Near(enelSp.TariffRsKwh, 0.65649), enelSp.TariffRsKwh?.ToString("0.00000000"));
        Check("importacao Enel SP: PIS + COFINS somados da descricao das linhas (0,41 + 1,86 = 2,27)",
            Near(enelSp.PisCofinsPercent, 2.27), enelSp.PisCofinsPercent?.ToString("0.##"));
        Check("importacao Enel SP: bandeira Vermelha da mensagem, patamar I",
            enelSp.ActiveFlag == "red" && enelSp.RedFlagLevel == 1);
        Check("importacao Enel SP: leituras 02/09, 04/10 e 03/11/2026",
            enelSp.PreviousReadingDate == new DateTime(2026, 9, 2) && enelSp.LastReadingDate == new DateTime(2026, 10, 4)
            && enelSp.NextReadingDate == new DateTime(2026, 11, 3));
        Check("importacao Enel SP: consumo 900 kWh", Near(enelSp.ConsumptionKwh, 900));

        // ---------- parser Enel CE ----------
        var enelCe = EnelBillParser.Parse(EnelCe);
        Check("importacao Enel CE: tarifa sem tributos da coluna Tarifa unit (0,24519 + 0,46488 = 0,71007)",
            Near(enelCe.TariffRsKwh, 0.71007), enelCe.TariffRsKwh?.ToString("0.00000000"));
        Check("importacao Enel CE: ICMS 20% e PIS + COFINS 7,11 do bloco de tributos",
            Near(enelCe.IcmsPercent, 20) && Near(enelCe.PisCofinsPercent, 7.11),
            enelCe.PisCofinsPercent?.ToString("0.##"));
        Check("importacao Enel CE: bandeira Amarela (ultimo periodo) com nota da parte Verde e 85,5 kWh",
            enelCe.ActiveFlag == "yellow" && enelCe.MixedFlagNote is not null
            && enelCe.MixedFlagNote.Contains("Verde") && enelCe.MixedFlagNote.Contains("Amarela")
            && Near(enelCe.MixedFlagKwh, 85.5), enelCe.MixedFlagNote);
        Check("importacao Enel CE: leituras 23/04, 22/05 e 21/06/2025",
            enelCe.PreviousReadingDate == new DateTime(2025, 4, 23) && enelCe.LastReadingDate == new DateTime(2025, 5, 22)
            && enelCe.NextReadingDate == new DateTime(2025, 6, 21));

        // ---------- parser Neoenergia (Coelba; modelo unificado) ----------
        var coelba = NeoenergiaBillParser.Parse(CoelbaBill, "neoenergia-coelba", "Neoenergia Coelba");
        Check("importacao Coelba: tarifa sem tributos = TARIFA UNIT. TUSD + TE (0,43260000 + 0,31164000)",
            Near(coelba.TariffRsKwh, 0.74424), coelba.TariffRsKwh?.ToString("0.00000000"));
        Check("importacao Coelba: ICMS 20% da linha", Near(coelba.IcmsPercent, 20));
        Check("importacao Coelba: PIS + COFINS somados do bloco de tributos (1,02 + 4,67 = 5,69)",
            Near(coelba.PisCofinsPercent, 5.69), coelba.PisCofinsPercent?.ToString("0.##"));
        Check("importacao Coelba: sem linha de bandeira, ativa Verde sem nota de ciclo misto",
            coelba.ActiveFlag == "green" && coelba.MixedFlagNote is null);
        Check("importacao Coelba: leituras 10/03, 08/04 e 09/05/2026 e consumo 76 kWh",
            coelba.PreviousReadingDate == new DateTime(2026, 3, 10) && coelba.LastReadingDate == new DateTime(2026, 4, 8)
            && coelba.NextReadingDate == new DateTime(2026, 5, 9) && Near(coelba.ConsumptionKwh, 76));
        var coelbaYellow = NeoenergiaBillParser.Parse(
            CoelbaBill.Replace("ILUM PUB MUNICIPAL",
                "ACRESCIMO BANDEIRA AMARELA KWH 76 0,02444444 1,86 0,09 1,86 20 0,37 0,01885000\nILUM PUB MUNICIPAL"),
            "neoenergia-coelba", "Neoenergia Coelba");
        Check("importacao Coelba: linha de bandeira Amarela vira ativa Amarela, com nota de ciclo misto",
            coelbaYellow.ActiveFlag == "yellow" && coelbaYellow.MixedFlagNote is not null
            && coelbaYellow.MixedFlagNote.Contains("Amarela"), coelbaYellow.MixedFlagNote);

        // ---------- parser Neoenergia Pernambuco e modelo antigo ----------
        var neoPe = NeoenergiaBillParser.Parse(NeoenergiaPeBill, "neoenergia-pe", "Neoenergia Pernambuco");
        Check("importacao Neoenergia PE: mesmo parser da Coelba, tarifa igual e distribuidora Pernambuco",
            neoPe.DistributorId == "neoenergia-pe" && Near(neoPe.TariffRsKwh, 0.74424),
            neoPe.TariffRsKwh?.ToString("0.00000000"));
        var neoOld = NeoenergiaBillParser.Parse(NeoenergiaOldBill, "neoenergia-pe", "Neoenergia Pernambuco");
        Check("importacao Neoenergia modelo antigo: tarifa do bloco Tarifas Aplicadas (0,34515 + 0,27433 = 0,61948)",
            Near(neoOld.TariffRsKwh, 0.61948), neoOld.TariffRsKwh?.ToString("0.00000000"));
        Check("importacao Neoenergia modelo antigo: bandeira Amarela da linha antiga e consumo 228 kWh",
            neoOld.ActiveFlag == "yellow" && neoOld.MixedFlagNote is not null && Near(neoOld.ConsumptionKwh, 228),
            neoOld.MixedFlagNote);

        // ---------- parser Copel ----------
        var copel = CopelBillParser.Parse(CopelBill);
        Check("importacao Copel: tarifa sem tributos = ultima coluna (0,328370 + 0,302140 = 0,630510)",
            Near(copel.TariffRsKwh, 0.63051), copel.TariffRsKwh?.ToString("0.00000000"));
        Check("importacao Copel: ICMS 18% do bloco de tributos", Near(copel.IcmsPercent, 18));
        Check("importacao Copel: PIS + COFINS somados do bloco de tributos (0,9550 + 4,4010 = 5,356)",
            Near(copel.PisCofinsPercent, 5.356), copel.PisCofinsPercent?.ToString("0.####"));
        Check("importacao Copel: bandeira Verde do rodape Periodos e leituras 18/07, 17/08 e 18/09/2023",
            copel.ActiveFlag == "green" && copel.MixedFlagNote is null
            && copel.PreviousReadingDate == new DateTime(2023, 7, 18) && copel.LastReadingDate == new DateTime(2023, 8, 17)
            && copel.NextReadingDate == new DateTime(2023, 9, 18) && Near(copel.ConsumptionKwh, 228));
        var copelMixed = CopelBillParser.Parse(CopelBill
            .Replace("PERIODOS BAND.TARIF.: VERDE:19/07-17/08",
                "PERIODOS BAND.TARIF.: VERDE:19/07-08/08 VERMELHA P2:09/08-17/08")
            .Replace("CONT ILUMIN PUBLICA MUNICIPIO",
                "ENERGIA CONS. B.VERMELHA P2 KWH 100 0,078770 7,88 0,39 1,42 0,078770\nCONT ILUMIN PUBLICA MUNICIPIO"));
        Check("importacao Copel: ciclo misto tem Vermelha P2 (ultimo periodo) com nota da parte Verde e 100 kWh",
            copelMixed.ActiveFlag == "red" && copelMixed.RedFlagLevel == 2 && copelMixed.MixedFlagNote is not null
            && copelMixed.MixedFlagNote.Contains("Verde") && copelMixed.MixedFlagNote.Contains("Vermelha")
            && Near(copelMixed.MixedFlagKwh, 100), copelMixed.MixedFlagNote);

        // ---------- parser CPFL Paulista ----------
        var cpfl = CpflPaulistaBillParser.Parse(CpflBill);
        Check("importacao CPFL Paulista: tarifa sem tributos do bloco Consumo (0,38815 + 0,28738 = 0,67553)",
            Near(cpfl.TariffRsKwh, 0.67553), cpfl.TariffRsKwh?.ToString("0.00000000"));
        Check("importacao CPFL Paulista: ICMS 18% da linha e PIS + COFINS 6,86 do cabecalho",
            Near(cpfl.IcmsPercent, 18) && Near(cpfl.PisCofinsPercent, 6.86),
            cpfl.PisCofinsPercent?.ToString("0.##"));
        Check("importacao CPFL Paulista: bandeira Verde (ultima do bloco Dias) e leituras 15/07, 14/08 e 13/09/2026",
            cpfl.ActiveFlag == "green" && cpfl.MixedFlagNote is not null
            && cpfl.MixedFlagNote.Contains("Amarela")
            && cpfl.PreviousReadingDate == new DateTime(2026, 7, 15) && cpfl.LastReadingDate == new DateTime(2026, 8, 14)
            && cpfl.NextReadingDate == new DateTime(2026, 9, 13) && Near(cpfl.ConsumptionKwh, 228),
            cpfl.MixedFlagNote);
        var cpflMixed = CpflPaulistaBillParser.Parse(CpflBill.Replace(
            "BANDEIRAS TARIFARIAS (DIAS) AMARELA 23 DIAS VERDE 08 DIAS",
            "BANDEIRAS TARIFARIAS (DIAS) VERMELHA P1 20 DIAS VERMELHA P2 10 DIAS"));
        Check("importacao CPFL Paulista: ciclo com dois patamares vermelhos tem Vermelha P2 (ultima listada)",
            cpflMixed.ActiveFlag == "red" && cpflMixed.RedFlagLevel == 2);

        // ---------- parser Celesc ----------
        var celesc = CelescBillParser.Parse(CelescBill);
        Check("importacao Celesc: tarifa sem tributos = ultima coluna (0,321930 + 0,373750 = 0,695680)",
            Near(celesc.TariffRsKwh, 0.69568), celesc.TariffRsKwh?.ToString("0.00000000"));
        Check("importacao Celesc: soma as linhas por faixa de ICMS, consumo 215 kWh (150 + 65)",
            Near(celesc.ConsumptionKwh, 215), celesc.ConsumptionKwh?.ToString("0.#"));
        Check("importacao Celesc: ICMS e a media ponderada das faixas ((150x12 + 65x17) / 215 = 13,51)",
            Near(celesc.IcmsPercent, 13.51), celesc.IcmsPercent?.ToString("0.##"));
        Check("importacao Celesc: PIS + COFINS somados do bloco de tributos (1,43 + 6,59 = 8,02)",
            Near(celesc.PisCofinsPercent, 8.02), celesc.PisCofinsPercent?.ToString("0.##"));
        Check("importacao Celesc: bandeira Amarela (uma so linha) e leituras 16/06, 07/07 e 16/07/2025",
            celesc.ActiveFlag == "yellow" && celesc.MixedFlagNote is null
            && celesc.PreviousReadingDate == new DateTime(2025, 6, 16) && celesc.LastReadingDate == new DateTime(2025, 7, 7)
            && celesc.NextReadingDate == new DateTime(2025, 7, 16));
        var celescMixed = CelescBillParser.Parse(CelescBill
            .Replace("(75) BAND AMARELA KWH 215 0,02469000 5,31 0,27 5,31 17 0,90 0,01885000",
                "(2L) BANDEIRA AMARELA KWH 215 0,02469000 5,31 0,27 5,31 17 0,90 0,01885000\n(2U) BAND. VERMELHA KWH 215 0,05844000 12,57 0,63 12,57 17 2,14 0,04465100")
            .Replace("HISTORICO DE CONSUMO 12 MESES",
                "ETAPA VERMELHA - PATAMAR 1 R$ 0,04463 17 AMARELA R$ 0,01885 12\nHISTORICO DE CONSUMO 12 MESES"));
        Check("importacao Celesc: ciclo misto deixa a bandeira para confirmar (nula) com a nota dos dias do Etapa",
            celescMixed.ActiveFlag is null && celescMixed.MixedFlagNote is not null
            && celescMixed.MixedFlagNote.Contains("Vermelha") && celescMixed.MixedFlagNote.Contains("Amarela")
            && celescMixed.MixedFlagNote.Contains("17 dias") && celescMixed.MixedFlagNote.Contains("12 dias"),
            celescMixed.MixedFlagNote);

        // ---------- parser RGE ----------
        var rge = RgeBillParser.Parse(RgeBill);
        Check("importacao RGE: tarifa sem tributos = 1a coluna TUSD + TE (0,58850000 + 0,35611000)",
            Near(rge.TariffRsKwh, 0.94461), rge.TariffRsKwh?.ToString("0.00000000"));
        Check("importacao RGE: ICMS 17% da linha (faixa acima de 50 kWh)",
            Near(rge.IcmsPercent, 17));
        Check("importacao RGE: PIS + COFINS somados do bloco de tributos (0,83 + 3,86 = 4,69)",
            Near(rge.PisCofinsPercent, 4.69), rge.PisCofinsPercent?.ToString("0.##"));
        Check("importacao RGE: bandeira Amarela do bloco de dias (23 + 7 dias, mesma cor, sem nota de ciclo misto)",
            rge.ActiveFlag == "yellow" && rge.MixedFlagNote is null);
        Check("importacao RGE: leituras com ordem atual | anterior (07/08, 08/07) e proxima 08/09/2026, consumo 242 kWh",
            rge.PreviousReadingDate == new DateTime(2026, 7, 8) && rge.LastReadingDate == new DateTime(2026, 8, 7)
            && rge.NextReadingDate == new DateTime(2026, 9, 8) && Near(rge.ConsumptionKwh, 242));
        var rgeMixed = RgeBillParser.Parse(RgeBill.Replace("AMARELA 23 DIAS", "VERDE 23 DIAS"));
        Check("importacao RGE: ciclo misto tem Amarela (ultima do bloco Dias) com nota da parte Verde (23 dias)",
            rgeMixed.ActiveFlag == "yellow" && rgeMixed.MixedFlagNote is not null
            && rgeMixed.MixedFlagNote.Contains("Verde") && rgeMixed.MixedFlagNote.Contains("23 dias"),
            rgeMixed.MixedFlagNote);
        var rgeAvail = RgeBillParser.Parse(RgeAvailabilityBill);
        Check("importacao RGE: custo de disponibilidade aceita os rotulos Custo Disp / Disp Sistema-TE, ICMS 12% e bandeira Amarela da linha",
            Near(rgeAvail.TariffRsKwh, 0.94461) && Near(rgeAvail.IcmsPercent, 12)
            && rgeAvail.ActiveFlag == "yellow" && Near(rgeAvail.ConsumptionKwh, 30),
            rgeAvail.TariffRsKwh?.ToString("0.00000000"));

        // ---------- parser Neoenergia Elektro e regra da frase da bandeira ----------
        var elektro = NeoenergiaBillParser.Parse(ElektroBill, "neoenergia-elektro", "Neoenergia Elektro");
        Check("importacao Elektro: mesmo parser da Coelba, tarifa igual, distribuidora Elektro e frase Verde",
            elektro.DistributorId == "neoenergia-elektro" && Near(elektro.TariffRsKwh, 0.74424)
            && elektro.ActiveFlag == "green" && elektro.MixedFlagNote is null,
            elektro.TariffRsKwh?.ToString("0.00000000"));
        var coelbaPhraseYellow = NeoenergiaBillParser.Parse(
            CoelbaBill.Replace("ILUM PUB MUNICIPAL",
                "ACRESCIMO BANDEIRA AMARELA KWH 76 0,02444444 1,86 0,09 1,86 20 0,37 0,01885000\nILUM PUB MUNICIPAL")
            .Replace("RESERVADO AO FISCO",
                "INFORMACOES IMPORTANTES NA DATA DA LEITURA A BANDEIRA EM VIGOR É A AMARELA. RESERVADO AO FISCO"),
            "neoenergia-coelba", "Neoenergia Coelba");
        Check("importacao Neoenergia: a frase da bandeira em vigor vale mesmo em ciclo misto (Amarela, sem nota)",
            coelbaPhraseYellow.ActiveFlag == "yellow" && coelbaPhraseYellow.MixedFlagNote is null);
        var coelbaPhraseGreen = NeoenergiaBillParser.Parse(
            CoelbaBill.Replace("ILUM PUB MUNICIPAL",
                "ACRESCIMO BANDEIRA AMARELA KWH 76 0,02444444 1,86 0,09 1,86 20 0,37 0,01885000\nILUM PUB MUNICIPAL")
            .Replace("RESERVADO AO FISCO",
                "INFORMACOES IMPORTANTES NA DATA DA LEITURA A BANDEIRA EM VIGOR É A VERDE. RESERVADO AO FISCO"),
            "neoenergia-coelba", "Neoenergia Coelba");
        Check("importacao Neoenergia: a frase Verde vence a linha de adicional Amarela (fim do ciclo Verde, sem nota)",
            coelbaPhraseGreen.ActiveFlag == "green" && coelbaPhraseGreen.MixedFlagNote is null);

        // ---------- parser Equatorial Pará (tarifa combinada) ----------
        var eqPa = EquatorialBillParser.Parse(EquatorialPaBill, "equatorial-pa", "Equatorial Pará");
        Check("importacao Equatorial PA: tarifa combinada = Tarifa Unit. 0,978300 (TE+TUSD somados, sem separar)",
            eqPa.IsCombinedTariff && Near(eqPa.TariffRsKwh, 0.9783)
            && eqPa.TusdRsKwh is null && eqPa.TeRsKwh is null,
            eqPa.TariffRsKwh?.ToString("0.000000"));
        Check("importacao Equatorial PA: ICMS 19% do bloco de tributos", Near(eqPa.IcmsPercent, 19));
        Check("importacao Equatorial PA: PIS + COFINS somados do bloco de tributos (0,7134 + 3,2894 = 4,0028)",
            Near(eqPa.PisCofinsPercent, 4.0028), eqPa.PisCofinsPercent?.ToString("0.####"));
        Check("importacao Equatorial PA: bandeira Verde (ultimo periodo) com nota da parte Amarela (30/12 a 31/12)",
            eqPa.ActiveFlag == "green" && eqPa.MixedFlagNote is not null
            && eqPa.MixedFlagNote.Contains("Amarela") && eqPa.MixedFlagNote.Contains("Verde"),
            eqPa.MixedFlagNote);
        Check("importacao Equatorial PA: leituras 29/12/2025, 28/01 e 26/02/2026 e consumo 236 kWh (linhas de GD ignoradas)",
            eqPa.PreviousReadingDate == new DateTime(2025, 12, 29) && eqPa.LastReadingDate == new DateTime(2026, 1, 28)
            && eqPa.NextReadingDate == new DateTime(2026, 2, 26) && Near(eqPa.ConsumptionKwh, 236));

        // ---------- parser Equatorial Maranhão (mesmo modelo do Pará) ----------
        var eqMa = EquatorialBillParser.Parse(EquatorialMaBill, "equatorial-ma", "Equatorial Maranhão");
        Check("importacao Equatorial MA: tarifa combinada = Tarifa Unit. 0,650900",
            eqMa.IsCombinedTariff && Near(eqMa.TariffRsKwh, 0.6509),
            eqMa.TariffRsKwh?.ToString("0.000000"));
        Check("importacao Equatorial MA: ICMS 18% lido da conta (2023), nao os 23% atuais",
            Near(eqMa.IcmsPercent, 18));
        Check("importacao Equatorial MA: PIS + COFINS somados do bloco de tributos (1,0717 + 4,9469 = 6,0186)",
            Near(eqMa.PisCofinsPercent, 6.0186), eqMa.PisCofinsPercent?.ToString("0.####"));
        Check("importacao Equatorial MA: bandeira Verde (periodo unico) e leituras 12/01, 11/02 e 13/03/2023, consumo 30 kWh",
            eqMa.ActiveFlag == "green" && eqMa.MixedFlagNote is null
            && eqMa.PreviousReadingDate == new DateTime(2023, 1, 12) && eqMa.LastReadingDate == new DateTime(2023, 2, 11)
            && eqMa.NextReadingDate == new DateTime(2023, 3, 13) && Near(eqMa.ConsumptionKwh, 30));

        // ---------- parser Equatorial Goiás (8 valores por linha, rótulos em maiúsculas) ----------
        var eqGo = EquatorialBillParser.Parse(EquatorialGoBill, "equatorial-go", "Equatorial Goiás");
        Check("importacao Equatorial GO: tarifa combinada = Tarifa Unit. 0,710630 (ultima coluna, 8 valores)",
            eqGo.IsCombinedTariff && Near(eqGo.TariffRsKwh, 0.71063),
            eqGo.TariffRsKwh?.ToString("0.000000"));
        Check("importacao Equatorial GO: ICMS 19% lido da linha (aliquota com %)",
            Near(eqGo.IcmsPercent, 19));
        Check("importacao Equatorial GO: PIS + COFINS somados do bloco de tributos (0,6852 + 3,1595 = 3,8447)",
            Near(eqGo.PisCofinsPercent, 3.8447), eqGo.PisCofinsPercent?.ToString("0.####"));
        Check("importacao Equatorial GO: bandeira Vermelha da linha ADC BANDEIRA VERMELHA e leituras 07/08, 05/09 e 05/10/2024, consumo 204 kWh",
            eqGo.ActiveFlag == "red" && eqGo.RedFlagLevel == 1
            && eqGo.PreviousReadingDate == new DateTime(2024, 8, 7) && eqGo.LastReadingDate == new DateTime(2024, 9, 5)
            && eqGo.NextReadingDate == new DateTime(2024, 10, 5) && Near(eqGo.ConsumptionKwh, 204));

        // ---------- detecção da primeira parte da 13.12 (só pelo CNPJ ou só pelo nome) ----------
        Check("importacao: detecta CPFL Piratininga pelo CNPJ, sem o nome no texto",
            DistributorRegistry.Detect(CnpjCpflPiratininga).Model?.Id == "cpfl-piratininga");
        Check("importacao: detecta Energisa Mato Grosso pelo CNPJ, sem o nome no texto",
            DistributorRegistry.Detect(CnpjEnergisaMt).Model?.Id == "energisa-mt");
        Check("importacao: detecta Energisa Paraíba pelo CNPJ, sem o nome no texto",
            DistributorRegistry.Detect(CnpjEnergisaPb).Model?.Id == "energisa-pb");
        Check("importacao: detecta Energisa Mato Grosso do Sul pelo CNPJ, sem o nome no texto",
            DistributorRegistry.Detect(CnpjEnergisaMs).Model?.Id == "energisa-ms");
        Check("importacao: detecta EDP Espírito Santo pelo CNPJ, sem o nome no texto",
            DistributorRegistry.Detect(CnpjEdpEs).Model?.Id == "edp-es");
        Check("importacao: detecta Neoenergia Cosern pelo CNPJ, sem o nome no texto",
            DistributorRegistry.Detect(CnpjNeoenergiaCosern).Model?.Id == "neoenergia-cosern");
        Check("importacao: detecta Neoenergia Brasília pelo CNPJ, sem o nome no texto",
            DistributorRegistry.Detect(CnpjNeoenergiaBrasilia).Model?.Id == "neoenergia-brasilia");
        Check("importacao: detecta Equatorial Piauí pelo CNPJ, sem o nome no texto",
            DistributorRegistry.Detect(CnpjEquatorialPi).Model?.Id == "equatorial-pi");
        Check("importacao: detecta Equatorial Alagoas pelo CNPJ, sem o nome no texto",
            DistributorRegistry.Detect(CnpjEquatorialAl).Model?.Id == "equatorial-al");
        Check("importacao: detecta CEA (Equatorial Amapá) pelo CNPJ, sem o nome no texto",
            DistributorRegistry.Detect(CnpjCea).Model?.Id == "equatorial-ap");
        Check("importacao: detecta CPFL Santa Cruz pelo CNPJ, sem o nome no texto",
            DistributorRegistry.Detect(CnpjCpflSantaCruz).Model?.Id == "cpfl-santa-cruz");
        Check("importacao: detecta Piratininga pelo nome (COMPANHIA PIRATININGA DE FORCA E LUZ), sem CNPJ",
            DistributorRegistry.Detect("COMPANHIA PIRATININGA DE FORCA E LUZ").Model?.Id == "cpfl-piratininga");
        Check("importacao: detecta Energisa MT pelo nome (ENERGISA MATO GROSSO - DISTRIBUIDORA DE ENERGIA S.A.), sem CNPJ",
            DistributorRegistry.Detect("ENERGISA MATO GROSSO - DISTRIBUIDORA DE ENERGIA S.A.").Model?.Id == "energisa-mt");
        Check("importacao: detecta EDP ES pelo nome (EDP ES DISTRIB DE ENERGIA SA), sem CNPJ",
            DistributorRegistry.Detect("EDP ES DISTRIB DE ENERGIA SA").Model?.Id == "edp-es");
        Check("importacao: detecta Cosern pelo nome (COMPANHIA ENERGETICA DO RIO GRANDE DO NORTE), sem CNPJ",
            DistributorRegistry.Detect("COMPANHIA ENERGETICA DO RIO GRANDE DO NORTE").Model?.Id == "neoenergia-cosern");
        Check("importacao: detecta Brasília pelo nome (NEOENERGIA DISTRIBUICAO BRASILIA S.A.), sem CNPJ",
            DistributorRegistry.Detect("NEOENERGIA DISTRIBUICAO BRASILIA S.A.").Model?.Id == "neoenergia-brasilia");
        Check("importacao: detecta CEA pelo nome (CEA GRUPO EQUATORIAL), sem CNPJ",
            DistributorRegistry.Detect("CEA GRUPO EQUATORIAL").Model?.Id == "equatorial-ap");
        Check("importacao: detecta Santa Cruz pelo nome (COMPANHIA JAGUARI DE ENERGIA), sem CNPJ",
            DistributorRegistry.Detect("COMPANHIA JAGUARI DE ENERGIA").Model?.Id == "cpfl-santa-cruz");

        // ---------- parser CPFL Piratininga ----------
        var piratininga = CpflPiratiningaBillParser.Parse(CpflPiratiningaBill);
        Check("importacao Piratininga: tarifa sem tributos = 1a coluna TUSD + TE (0,39564000 + 0,34405000)",
            Near(piratininga.TariffRsKwh, 0.73969), piratininga.TariffRsKwh?.ToString("0.00000000"));
        Check("importacao Piratininga: ICMS 18% da linha", Near(piratininga.IcmsPercent, 18));
        Check("importacao Piratininga: PIS + COFINS somados do bloco de tributos (0,80 + 3,69 = 4,49)",
            Near(piratininga.PisCofinsPercent, 4.49), piratininga.PisCofinsPercent?.ToString("0.##"));
        Check("importacao Piratininga: bandeira Amarela da linha de adicional (com mes de referencia)",
            piratininga.ActiveFlag == "yellow" && piratininga.MixedFlagNote is null);
        Check("importacao Piratininga: leituras com ordem atual | anterior (09/01, 11/12) e proxima 06/02/2026, consumo 238 kWh",
            piratininga.PreviousReadingDate == new DateTime(2025, 12, 11) && piratininga.LastReadingDate == new DateTime(2026, 1, 9)
            && piratininga.NextReadingDate == new DateTime(2026, 2, 6) && Near(piratininga.ConsumptionKwh, 238));

        // ---------- parser Energisa Mato Grosso (tarifa combinada) ----------
        var energisaMt = EnergisaBillParser.Parse(EnergisaMtBill, "energisa-mt", "Energisa Mato Grosso");
        Check("importacao Energisa MT: tarifa combinada = ultima coluna 0,847430 (TE+TUSD somados, sem separar)",
            energisaMt.IsCombinedTariff && Near(energisaMt.TariffRsKwh, 0.84743)
            && energisaMt.TusdRsKwh is null && energisaMt.TeRsKwh is null,
            energisaMt.TariffRsKwh?.ToString("0.000000"));
        Check("importacao Energisa MT: ICMS 17% da linha (conta de 2024)", Near(energisaMt.IcmsPercent, 17));
        Check("importacao Energisa MT: % de PIS/COFINS nao sao impressos na MT — ficam nao encontrados, sem chutar",
            energisaMt.PisCofinsPercent is null);
        Check("importacao Energisa MT: bandeira Amarela da linha Adic. B. Amarela",
            energisaMt.ActiveFlag == "yellow" && energisaMt.MixedFlagNote is null);
        Check("importacao Energisa MT: leituras 31/10, 05/12/2024 e 07/01/2025 e consumo 622 kWh",
            energisaMt.PreviousReadingDate == new DateTime(2024, 10, 31) && energisaMt.LastReadingDate == new DateTime(2024, 12, 5)
            && energisaMt.NextReadingDate == new DateTime(2025, 1, 7) && Near(energisaMt.ConsumptionKwh, 622));

        // ---------- parser Energisa Paraíba ----------
        var energisaPb = EnergisaBillParser.Parse(EnergisaPbBill, "energisa-pb", "Energisa Paraíba");
        Check("importacao Energisa PB: tarifa combinada = ultima coluna 0,588270",
            energisaPb.IsCombinedTariff && Near(energisaPb.TariffRsKwh, 0.58827),
            energisaPb.TariffRsKwh?.ToString("0.000000"));
        Check("importacao Energisa PB: ICMS 20% da linha", Near(energisaPb.IcmsPercent, 20));
        Check("importacao Energisa PB: PIS + COFINS somados do bloco de tributos (0,9383 + 4,3217 = 5,26)",
            Near(energisaPb.PisCofinsPercent, 5.26), energisaPb.PisCofinsPercent?.ToString("0.####"));
        Check("importacao Energisa PB: duas linhas Adic. B. Vermelha com o mesmo rotulo somam na mesma cor (Vermelha)",
            energisaPb.ActiveFlag == "red" && energisaPb.MixedFlagNote is null);
        Check("importacao Energisa PB: leituras 10/07, 12/08 e 10/09/2025 e consumo 805 kWh",
            energisaPb.PreviousReadingDate == new DateTime(2025, 7, 10) && energisaPb.LastReadingDate == new DateTime(2025, 8, 12)
            && energisaPb.NextReadingDate == new DateTime(2025, 9, 10) && Near(energisaPb.ConsumptionKwh, 805));

        // ---------- parser Energisa: Tarifa Social (faixas) e custo de disponibilidade ----------
        var energisaPbSocial = EnergisaBillParser.Parse(EnergisaPbSocialBill, "energisa-pb", "Energisa Paraíba");
        Check("importacao Energisa PB: Tarifa Social soma o consumo das faixas (658 kWh) e pondera a tarifa ((30x0,18407 + 70x0,31556 + 120x0,47335 + 438x0,52595) / 658 = 0,4783881459)",
            Near(energisaPbSocial.ConsumptionKwh, 658) && Near(energisaPbSocial.TariffRsKwh, 0.4783881459),
            energisaPbSocial.TariffRsKwh?.ToString("0.0000000000"));
        Check("importacao Energisa PB: Tarifa Social tem ICMS 20% das faixas e bandeira Verde (sem linha de adicional)",
            Near(energisaPbSocial.IcmsPercent, 20) && energisaPbSocial.ActiveFlag == "green");
        var energisaPbAvail = EnergisaBillParser.Parse(EnergisaPbAvailabilityBill, "energisa-pb", "Energisa Paraíba");
        Check("importacao Energisa PB: custo de disponibilidade aceita a linha sem consumo — 30 kWh (minimo do monofasico), ICMS 20%, sem tarifa por kWh",
            Near(energisaPbAvail.ConsumptionKwh, 30) && Near(energisaPbAvail.IcmsPercent, 20)
            && energisaPbAvail.TariffRsKwh is null && energisaPbAvail.ActiveFlag == "green");
        var energisaMixed = EnergisaBillParser.Parse(
            EnergisaMtBill.Replace("ADIC. B. AMARELA 12,87 0,64 12,87 17 2,18",
                "ADIC. B. AMARELA 12,87 0,64 12,87 17 2,18\nADIC. B. VERMELHA 1,64 0,07 1,64 17 0,31"),
            "energisa-mt", "Energisa Mato Grosso");
        Check("importacao Energisa: ciclo misto com duas cores deixa a bandeira para confirmar (nula) com a nota das cores",
            energisaMixed.ActiveFlag is null && energisaMixed.MixedFlagNote is not null
            && energisaMixed.MixedFlagNote.Contains("Amarela") && energisaMixed.MixedFlagNote.Contains("Vermelha"),
            energisaMixed.MixedFlagNote);

        // ---------- parser Energisa Mato Grosso do Sul ----------
        var energisaMs = EnergisaBillParser.Parse(EnergisaMsBill, "energisa-ms", "Energisa Mato Grosso do Sul");
        Check("importacao Energisa MS: tarifa combinada = 4a coluna 0,986600 (na MS a ultima coluna e o ICMS, nao a tarifa)",
            energisaMs.IsCombinedTariff && Near(energisaMs.TariffRsKwh, 0.9866),
            energisaMs.TariffRsKwh?.ToString("0.000000"));
        Check("importacao Energisa MS: ICMS 17% da linha", Near(energisaMs.IcmsPercent, 17));
        Check("importacao Energisa MS: PIS + COFINS somados do bloco de tributos (1,6019 + 7,3786 = 8,9805)",
            Near(energisaMs.PisCofinsPercent, 8.9805), energisaMs.PisCofinsPercent?.ToString("0.####"));
        Check("importacao Energisa MS: bandeira Amarela da linha Adic. B. Amarela",
            energisaMs.ActiveFlag == "yellow" && energisaMs.MixedFlagNote is null);
        Check("importacao Energisa MS: leituras 19/05, 18/06 e 17/07/2026 e consumo 589 kWh",
            energisaMs.PreviousReadingDate == new DateTime(2026, 5, 19) && energisaMs.LastReadingDate == new DateTime(2026, 6, 18)
            && energisaMs.NextReadingDate == new DateTime(2026, 7, 17) && Near(energisaMs.ConsumptionKwh, 589));

        // ---------- parser Energisa Sergipe (reutiliza o parser Energisa) ----------
        var energisaSe = EnergisaBillParser.Parse(EnergisaSeBill, "energisa-se", "Energisa Sergipe");
        Check("importacao Energisa SE: tarifa combinada = ultima coluna 0,665910 (JAN/2025, 103 kWh)",
            energisaSe.IsCombinedTariff && Near(energisaSe.TariffRsKwh, 0.66591)
            && energisaSe.TusdRsKwh is null && energisaSe.TeRsKwh is null,
            energisaSe.TariffRsKwh?.ToString("0.000000"));
        Check("importacao Energisa SE: ICMS 19% da linha", Near(energisaSe.IcmsPercent, 19));
        Check("importacao Energisa SE: PIS + COFINS somados do bloco de tributos (1,0845 + 4,9955 = 6,08)",
            Near(energisaSe.PisCofinsPercent, 6.08), energisaSe.PisCofinsPercent?.ToString("0.####"));
        Check("importacao Energisa SE: sem linha de adicional, bandeira Verde",
            energisaSe.ActiveFlag == "green" && energisaSe.MixedFlagNote is null);
        Check("importacao Energisa SE: leituras 12/12/2024, 13/01 e 12/02/2025 e consumo 103 kWh",
            energisaSe.PreviousReadingDate == new DateTime(2024, 12, 12) && energisaSe.LastReadingDate == new DateTime(2025, 1, 13)
            && energisaSe.NextReadingDate == new DateTime(2025, 2, 12) && Near(energisaSe.ConsumptionKwh, 103));

        // ---------- parser Energisa Sul-Sudeste (reutiliza o parser Energisa) ----------
        var energisaSulSudeste = EnergisaBillParser.Parse(EnergisaSulSudesteBill, "energisa-sul-sudeste", "Energisa Sul-Sudeste");
        Check("importacao Energisa Sul-Sudeste: tarifa combinada = ultima coluna 0,745760 (area de SP, JUL/2026, 194 kWh)",
            energisaSulSudeste.IsCombinedTariff && Near(energisaSulSudeste.TariffRsKwh, 0.74576),
            energisaSulSudeste.TariffRsKwh?.ToString("0.000000"));
        Check("importacao Energisa Sul-Sudeste: ICMS 12% da linha (faixa de 91 a 200 kWh em SP)", Near(energisaSulSudeste.IcmsPercent, 12));
        Check("importacao Energisa Sul-Sudeste: PIS + COFINS somados do bloco de tributos (0,9715 + 4,4721 = 5,4436)",
            Near(energisaSulSudeste.PisCofinsPercent, 5.4436), energisaSulSudeste.PisCofinsPercent?.ToString("0.####"));
        Check("importacao Energisa Sul-Sudeste: bandeira Amarela da linha Adic. B. Amarela",
            energisaSulSudeste.ActiveFlag == "yellow" && energisaSulSudeste.MixedFlagNote is null);
        Check("importacao Energisa Sul-Sudeste: leituras 02/06, 02/07 e 03/08/2026 e consumo 194 kWh",
            energisaSulSudeste.PreviousReadingDate == new DateTime(2026, 6, 2) && energisaSulSudeste.LastReadingDate == new DateTime(2026, 7, 2)
            && energisaSulSudeste.NextReadingDate == new DateTime(2026, 8, 3) && Near(energisaSulSudeste.ConsumptionKwh, 194));

        // ---------- parser Energisa Tocantins (reutiliza o parser Energisa) ----------
        var energisaTo = EnergisaBillParser.Parse(EnergisaToBill, "energisa-to", "Energisa Tocantins");
        Check("importacao Energisa TO: tarifa combinada = ultima coluna 0,755510 (AGO/2023, 223 kWh)",
            energisaTo.IsCombinedTariff && Near(energisaTo.TariffRsKwh, 0.75551),
            energisaTo.TariffRsKwh?.ToString("0.000000"));
        Check("importacao Energisa TO: ICMS 20% da linha (o TO aplica 20% no residencial)", Near(energisaTo.IcmsPercent, 20));
        Check("importacao Energisa TO: PIS + COFINS somados do bloco de tributos (1,0845 + 4,9955 = 6,08)",
            Near(energisaTo.PisCofinsPercent, 6.08), energisaTo.PisCofinsPercent?.ToString("0.####"));
        Check("importacao Energisa TO: sem linha de adicional, bandeira Verde",
            energisaTo.ActiveFlag == "green" && energisaTo.MixedFlagNote is null);
        Check("importacao Energisa TO: leituras 07/07, 08/08 e 05/09/2023 e consumo 223 kWh",
            energisaTo.PreviousReadingDate == new DateTime(2023, 7, 7) && energisaTo.LastReadingDate == new DateTime(2023, 8, 8)
            && energisaTo.NextReadingDate == new DateTime(2023, 9, 5) && Near(energisaTo.ConsumptionKwh, 223));

        // ---------- parser Energisa Rondônia (reutiliza o parser Energisa) ----------
        var energisaRo = EnergisaBillParser.Parse(EnergisaRoBill, "energisa-ro", "Energisa Rondônia");
        Check("importacao Energisa RO: tarifa combinada = ultima coluna 0,727090 (JUL/2025, 511 kWh)",
            energisaRo.IsCombinedTariff && Near(energisaRo.TariffRsKwh, 0.72709),
            energisaRo.TariffRsKwh?.ToString("0.000000"));
        Check("importacao Energisa RO: ICMS 19,5% da linha (aliquota propria de RO)", Near(energisaRo.IcmsPercent, 19.5));
        Check("importacao Energisa RO: PIS + COFINS somados do bloco de tributos (1,0845 + 4,9955 = 6,08)",
            Near(energisaRo.PisCofinsPercent, 6.08), energisaRo.PisCofinsPercent?.ToString("0.####"));
        Check("importacao Energisa RO: sem linha de adicional, bandeira Verde (o rotulo da linha de bandeira ainda nao foi visto numa extracao de RO)",
            energisaRo.ActiveFlag == "green" && energisaRo.MixedFlagNote is null);
        Check("importacao Energisa RO: leituras 04/06, 04/07 e 05/08/2025 e consumo 511 kWh",
            energisaRo.PreviousReadingDate == new DateTime(2025, 6, 4) && energisaRo.LastReadingDate == new DateTime(2025, 7, 4)
            && energisaRo.NextReadingDate == new DateTime(2025, 8, 5) && Near(energisaRo.ConsumptionKwh, 511));

        // ---------- parser Energisa Minas Rio (reutiliza o parser Energisa) ----------
        var energisaMinasRio = EnergisaBillParser.Parse(EnergisaMinasRioBill, "energisa-minas-rio", "Energisa Minas Rio");
        Check("importacao Energisa Minas Rio: tarifa combinada = ultima coluna 0,780360 (OUT/2024, 174 kWh)",
            energisaMinasRio.IsCombinedTariff && Near(energisaMinasRio.TariffRsKwh, 0.78036),
            energisaMinasRio.TariffRsKwh?.ToString("0.000000"));
        Check("importacao Energisa Minas Rio: ICMS 18% da linha", Near(energisaMinasRio.IcmsPercent, 18));
        Check("importacao Energisa Minas Rio: PIS + COFINS somados do bloco de tributos (0,6671 + 3,0729 = 3,74)",
            Near(energisaMinasRio.PisCofinsPercent, 3.74), energisaMinasRio.PisCofinsPercent?.ToString("0.####"));
        Check("importacao Energisa Minas Rio: bandeira Vermelha da linha Adic. B. Vermelha",
            energisaMinasRio.ActiveFlag == "red" && energisaMinasRio.MixedFlagNote is null);
        Check("importacao Energisa Minas Rio: leituras 02/09, 02/10 e 01/11/2024 e consumo 174 kWh",
            energisaMinasRio.PreviousReadingDate == new DateTime(2024, 9, 2) && energisaMinasRio.LastReadingDate == new DateTime(2024, 10, 2)
            && energisaMinasRio.NextReadingDate == new DateTime(2024, 11, 1) && Near(energisaMinasRio.ConsumptionKwh, 174));

        // ---------- parser Energisa Acre (reutiliza o parser Energisa) ----------
        var energisaAc = EnergisaBillParser.Parse(EnergisaAcBill, "energisa-ac", "Energisa Acre");
        Check("importacao Energisa AC: tarifa combinada = ultima coluna 0,790890 (JUN/2025, 207 kWh)",
            energisaAc.IsCombinedTariff && Near(energisaAc.TariffRsKwh, 0.79089),
            energisaAc.TariffRsKwh?.ToString("0.000000"));
        Check("importacao Energisa AC: ICMS 19% da linha", Near(energisaAc.IcmsPercent, 19));
        Check("importacao Energisa AC: PIS + COFINS somados do bloco de tributos (0,8518 + 3,9235 = 4,7753)",
            Near(energisaAc.PisCofinsPercent, 4.7753), energisaAc.PisCofinsPercent?.ToString("0.####"));
        Check("importacao Energisa AC: ciclo misto com duas cores deixa a bandeira para confirmar (nula) com a nota das cores",
            energisaAc.ActiveFlag is null && energisaAc.MixedFlagNote is not null
            && energisaAc.MixedFlagNote.Contains("Amarela") && energisaAc.MixedFlagNote.Contains("Vermelha"),
            energisaAc.MixedFlagNote);
        Check("importacao Energisa AC: leituras 05/05, 04/06 e 04/07/2025 e consumo 207 kWh",
            energisaAc.PreviousReadingDate == new DateTime(2025, 5, 5) && energisaAc.LastReadingDate == new DateTime(2025, 6, 4)
            && energisaAc.NextReadingDate == new DateTime(2025, 7, 4) && Near(energisaAc.ConsumptionKwh, 207));

        // ---------- parser EDP Espírito Santo (reutiliza o parser EDP) ----------
        var edpEs = EdpBillParser.Parse(EdpEsBill, "edp-es", "EDP Espírito Santo");
        Check("importacao EDP ES: tarifa = TUSD + TE (0,53640000 + 0,41000000) e distribuidora EDP Espírito Santo",
            edpEs.DistributorId == "edp-es" && Near(edpEs.TariffRsKwh, 0.9464),
            edpEs.TariffRsKwh?.ToString("0.00000000"));
        Check("importacao EDP ES: ICMS 12% da linha", Near(edpEs.IcmsPercent, 12));
        Check("importacao EDP ES: PIS + COFINS somados do bloco de tributos (1,08 + 4,98 = 6,06)",
            Near(edpEs.PisCofinsPercent, 6.06), edpEs.PisCofinsPercent?.ToString("0.##"));
        Check("importacao EDP ES: bandeira Verde do periodo (mes verde, sem linha de adicional)",
            edpEs.ActiveFlag == "green" && edpEs.MixedFlagNote is null);
        Check("importacao EDP ES: leituras 07/10, 05/11 e 04/12/2025 e consumo 50 kWh",
            edpEs.PreviousReadingDate == new DateTime(2025, 10, 7) && edpEs.LastReadingDate == new DateTime(2025, 11, 5)
            && edpEs.NextReadingDate == new DateTime(2025, 12, 4) && Near(edpEs.ConsumptionKwh, 50));

        // ---------- parser Neoenergia Cosern (reutiliza o parser Neoenergia) ----------
        var cosern = NeoenergiaBillParser.Parse(CosernBill, "neoenergia-cosern", "Neoenergia Cosern");
        Check("importacao Cosern: tarifa sem tributos = TARIFA UNIT. TUSD + TE (0,43260000 + 0,31164000)",
            cosern.DistributorId == "neoenergia-cosern" && Near(cosern.TariffRsKwh, 0.74424),
            cosern.TariffRsKwh?.ToString("0.00000000"));
        Check("importacao Cosern: ICMS 20% da linha", Near(cosern.IcmsPercent, 20));
        Check("importacao Cosern: PIS + COFINS somados do bloco de tributos (1,02 + 4,67 = 5,69)",
            Near(cosern.PisCofinsPercent, 5.69), cosern.PisCofinsPercent?.ToString("0.##"));
        Check("importacao Cosern: frase da bandeira em vigor (Verde) vale sem nota de ciclo misto",
            cosern.ActiveFlag == "green" && cosern.MixedFlagNote is null);
        Check("importacao Cosern: leituras 31/01, 28/02 e 31/03/2025 e consumo 76 kWh",
            cosern.PreviousReadingDate == new DateTime(2025, 1, 31) && cosern.LastReadingDate == new DateTime(2025, 2, 28)
            && cosern.NextReadingDate == new DateTime(2025, 3, 31) && Near(cosern.ConsumptionKwh, 76));

        // ---------- parser Neoenergia Brasília (reutiliza o parser Neoenergia) + ajuste Band. ----------
        var brasilia = NeoenergiaBillParser.Parse(BrasiliaBill, "neoenergia-brasilia", "Neoenergia Brasília");
        Check("importacao Brasilia: tarifa sem tributos = TARIFA UNIT. TUSD + TE (0,43260000 + 0,31164000)",
            brasilia.DistributorId == "neoenergia-brasilia" && Near(brasilia.TariffRsKwh, 0.74424),
            brasilia.TariffRsKwh?.ToString("0.00000000"));
        Check("importacao Brasilia: ICMS 20% da linha", Near(brasilia.IcmsPercent, 20));
        Check("importacao Brasilia: PIS + COFINS somados do bloco de tributos (1,02 + 4,67 = 5,69)",
            Near(brasilia.PisCofinsPercent, 5.69), brasilia.PisCofinsPercent?.ToString("0.##"));
        Check("importacao Brasilia: a linha de bandeira casa por Band. (ACRES. BAND. AMARELA, rotulo curto real)",
            brasilia.ActiveFlag == "yellow" && brasilia.MixedFlagNote is not null
            && brasilia.MixedFlagNote.Contains("Amarela"), brasilia.MixedFlagNote);
        Check("importacao Brasilia: leituras 10/03, 08/04 e 09/05/2026 e consumo 76 kWh",
            brasilia.PreviousReadingDate == new DateTime(2026, 3, 10) && brasilia.LastReadingDate == new DateTime(2026, 4, 8)
            && brasilia.NextReadingDate == new DateTime(2026, 5, 9) && Near(brasilia.ConsumptionKwh, 76));

        // ---------- parser Equatorial Piauí (reutiliza o parser Equatorial) ----------
        var eqPi = EquatorialBillParser.Parse(EquatorialPiBill, "equatorial-pi", "Equatorial Piauí");
        Check("importacao Equatorial PI: tarifa combinada = Tarifa Unit. 0,829000 (TE+TUSD somados, sem separar)",
            eqPi.IsCombinedTariff && Near(eqPi.TariffRsKwh, 0.829)
            && eqPi.TusdRsKwh is null && eqPi.TeRsKwh is null,
            eqPi.TariffRsKwh?.ToString("0.000000"));
        Check("importacao Equatorial PI: ICMS 22,5% do bloco de tributos (aliquota de 2025, lida da conta)",
            Near(eqPi.IcmsPercent, 22.5));
        Check("importacao Equatorial PI: PIS + COFINS somados do bloco de tributos (1,2808 + 5,9068 = 7,1876)",
            Near(eqPi.PisCofinsPercent, 7.1876), eqPi.PisCofinsPercent?.ToString("0.####"));
        Check("importacao Equatorial PI: bandeira Vermelha (periodo unico) com nota nula",
            eqPi.ActiveFlag == "red" && eqPi.MixedFlagNote is null);
        Check("importacao Equatorial PI: leituras 21/07, 21/08 e 20/09/2025 e consumo 219 kWh",
            eqPi.PreviousReadingDate == new DateTime(2025, 7, 21) && eqPi.LastReadingDate == new DateTime(2025, 8, 21)
            && eqPi.NextReadingDate == new DateTime(2025, 9, 20) && Near(eqPi.ConsumptionKwh, 219));

        // ---------- parser Equatorial Alagoas (reutiliza o parser Equatorial) ----------
        var eqAl = EquatorialBillParser.Parse(EquatorialAlBill, "equatorial-al", "Equatorial Alagoas");
        Check("importacao Equatorial AL: tarifa combinada = Tarifa Unit. 0,862930",
            eqAl.IsCombinedTariff && Near(eqAl.TariffRsKwh, 0.86293),
            eqAl.TariffRsKwh?.ToString("0.000000"));
        Check("importacao Equatorial AL: ICMS 20% do bloco de tributos", Near(eqAl.IcmsPercent, 20));
        Check("importacao Equatorial AL: PIS + COFINS somados do bloco de tributos (1,0534 + 4,8566 = 5,91)",
            Near(eqAl.PisCofinsPercent, 5.91), eqAl.PisCofinsPercent?.ToString("0.####"));
        Check("importacao Equatorial AL: bandeira Vermelha (periodo unico) com nota nula",
            eqAl.ActiveFlag == "red" && eqAl.MixedFlagNote is null);
        Check("importacao Equatorial AL: leituras 17/09, 16/10 e 16/11/2024 e consumo 198 kWh",
            eqAl.PreviousReadingDate == new DateTime(2024, 9, 17) && eqAl.LastReadingDate == new DateTime(2024, 10, 16)
            && eqAl.NextReadingDate == new DateTime(2024, 11, 16) && Near(eqAl.ConsumptionKwh, 198));
        var eqAlSocial = EquatorialBillParser.Parse(EquatorialAlBill.Replace(
            "CONSUMO (KWH) 198 1,146364 0,862930 10,73 45,40 226,98",
            "CONSUMO ATE 30 KWH 30 1,000000 0,800000 5,00 10,00 24,00\nCONSUMO KWH ATE 100 70 1,100000 0,900000 6,00 12,00 63,00"),
            "equatorial-al", "Equatorial Alagoas");
        Check("importacao Equatorial AL: Tarifa Social em faixas soma o consumo e pondera a tarifa ((30x0,80 + 70x0,90) / 100 = 0,87)",
            eqAlSocial.IsCombinedTariff && Near(eqAlSocial.TariffRsKwh, 0.87) && Near(eqAlSocial.ConsumptionKwh, 100),
            eqAlSocial.TariffRsKwh?.ToString("0.000000"));

        // ---------- parser CEA / Equatorial Amapá (reutiliza o parser Equatorial) ----------
        var cea = EquatorialBillParser.Parse(CeaBill, "equatorial-ap", "Equatorial Amapá (CEA)");
        Check("importacao CEA: tarifa combinada = Tarifa Unit. 0,808320 (TE+TUSD somados, sem separar)",
            cea.IsCombinedTariff && Near(cea.TariffRsKwh, 0.80832)
            && cea.TusdRsKwh is null && cea.TeRsKwh is null,
            cea.TariffRsKwh?.ToString("0.000000"));
        Check("importacao CEA: ICMS 18% do bloco de tributos", Near(cea.IcmsPercent, 18));
        Check("importacao CEA: PIS + COFINS somados do bloco de tributos (1,5430 + 7,1162 = 8,6592)",
            Near(cea.PisCofinsPercent, 8.6592), cea.PisCofinsPercent?.ToString("0.####"));
        Check("importacao CEA: sem bloco de periodos e sem linha de adicional, bandeira Verde pelo padrao do modelo",
            cea.ActiveFlag == "green" && cea.MixedFlagNote is null);
        Check("importacao CEA: leituras 26/12/2024, 23/01 e 20/02/2025 e consumo 815 kWh",
            cea.PreviousReadingDate == new DateTime(2024, 12, 26) && cea.LastReadingDate == new DateTime(2025, 1, 23)
            && cea.NextReadingDate == new DateTime(2025, 2, 20) && Near(cea.ConsumptionKwh, 815));

        // ---------- parser CEA Série U (legado 2022) + fallback Equatorial primeiro ----------
        var ceaSerieU = CeaSerieUParser.Parse(CeaSerieUBill, "equatorial-ap", "Equatorial Amapá (CEA)");
        Check("importacao CEA Serie U: tarifa = TUSD + TE (0,712604 + 0,539810 = 1,252414), separados (sem modo combinado)",
            !ceaSerieU.IsCombinedTariff && Near(ceaSerieU.TariffRsKwh, 1.252414)
            && Near(ceaSerieU.TusdRsKwh, 0.712604) && Near(ceaSerieU.TeRsKwh, 0.539810),
            ceaSerieU.TariffRsKwh?.ToString("0.000000"));
        Check("importacao CEA Serie U: consumo 380 kWh da linha Consumo",
            Near(ceaSerieU.ConsumptionKwh, 380));
        Check("importacao CEA Serie U: PIS + COFINS somados do bloco de tributos (1,3491 + 6,2709 = 7,62)",
            Near(ceaSerieU.PisCofinsPercent, 7.62), ceaSerieU.PisCofinsPercent?.ToString("0.####"));
        Check("importacao CEA Serie U: sem aliquota de ICMS no documento e sem bandeira mapeada — ficam para a revisao (nulas, sem chutar)",
            ceaSerieU.IcmsPercent is null && ceaSerieU.ActiveFlag is null);
        var ceaFallback = DistributorRegistry.Models[23].Parse(CeaSerieUBill);
        Check("importacao CEA: o modelo da CEA usa o fallback Serie U quando o Equatorial nao casa nenhuma linha de consumo",
            ceaFallback.DistributorId == "equatorial-ap" && Near(ceaFallback.TariffRsKwh, 1.252414)
            && Near(ceaFallback.ConsumptionKwh, 380), ceaFallback.TariffRsKwh?.ToString("0.000000"));
        var ceaFirst = DistributorRegistry.Models[23].Parse(CeaBill);
        Check("importacao CEA: o modelo da CEA tenta o Equatorial primeiro — na conta DANF3E vale a tarifa combinada 0,808320",
            ceaFirst.IsCombinedTariff && Near(ceaFirst.TariffRsKwh, 0.80832), ceaFirst.TariffRsKwh?.ToString("0.000000"));

        // ---------- parser CPFL Santa Cruz (reutiliza o parser CPFL Paulista) ----------
        var santaCruz = CpflPaulistaBillParser.Parse(CpflSantaCruzBill, "cpfl-santa-cruz", "CPFL Santa Cruz");
        Check("importacao CPFL Santa Cruz: tarifa sem tributos do bloco Consumo (0,37162000 + 0,31884000 = 0,69046)",
            santaCruz.DistributorId == "cpfl-santa-cruz" && Near(santaCruz.TariffRsKwh, 0.69046),
            santaCruz.TariffRsKwh?.ToString("0.00000000"));
        Check("importacao CPFL Santa Cruz: ICMS 18% da linha", Near(santaCruz.IcmsPercent, 18));
        Check("importacao CPFL Santa Cruz: PIS + COFINS somados do cabecalho (0,88 + 4,09 = 4,97)",
            Near(santaCruz.PisCofinsPercent, 4.97), santaCruz.PisCofinsPercent?.ToString("0.##"));
        Check("importacao CPFL Santa Cruz: bandeira Verde (ultima do bloco Dias, dois periodos verdes)",
            santaCruz.ActiveFlag == "green" && santaCruz.MixedFlagNote is null);
        Check("importacao CPFL Santa Cruz: leituras 29/11, 29/12/2023 e 29/01/2024 e consumo 4029 kWh",
            santaCruz.PreviousReadingDate == new DateTime(2023, 11, 29) && santaCruz.LastReadingDate == new DateTime(2023, 12, 29)
            && santaCruz.NextReadingDate == new DateTime(2024, 1, 29) && Near(santaCruz.ConsumptionKwh, 4029));

        // ---------- leitura do texto do PDF ----------
        var pdf = MinimalPdf("EDP SP DISTRIB DE ENERGIA SA TUSD - Consumo kWh 187,0000 0,51234567");
        // ---------- detecção da segunda parte da 13.12 (só pelo CNPJ ou só pelo nome) ----------
        Check("importacao: detecta Âmbar Amazonas pelo CNPJ, sem o nome no texto",
            DistributorRegistry.Detect(CnpjAmbarAm).Model?.Id == "ambar-am");
        Check("importacao: detecta Âmbar Roraima pelo CNPJ, sem o nome no texto",
            DistributorRegistry.Detect(CnpjAmbarRr).Model?.Id == "ambar-rr");
        Check("importacao: detecta Sulgipe pelo CNPJ, sem o nome no texto",
            DistributorRegistry.Detect(CnpjSulgipe).Model?.Id == "sulgipe");
        Check("importacao: detecta ELFSM pelo CNPJ, sem o nome no texto",
            DistributorRegistry.Detect(CnpjElfsm).Model?.Id == "elfsm");
        Check("importacao: detecta Cocel pelo CNPJ, sem o nome no texto",
            DistributorRegistry.Detect(CnpjCocel).Model?.Id == "cocel");
        Check("importacao: detecta Eletrocar pelo CNPJ, sem o nome no texto",
            DistributorRegistry.Detect(CnpjEletrocar).Model?.Id == "eletrocar");
        Check("importacao: detecta Hidropan pelo CNPJ, sem o nome no texto",
            DistributorRegistry.Detect(CnpjHidropan).Model?.Id == "hidropan");
        Check("importacao: detecta Muxenergia pelo CNPJ, sem o nome no texto",
            DistributorRegistry.Detect(CnpjMuxenergia).Model?.Id == "muxenergia");
        Check("importacao: detecta Nova Palma pelo CNPJ, sem o nome no texto",
            DistributorRegistry.Detect(CnpjNovaPalma).Model?.Id == "nova-palma");
        Check("importacao: detecta Âmbar Amazonas pelo nome (AMBAR ENERGIA AMAZONAS S.A.), sem CNPJ",
            DistributorRegistry.Detect("AMBAR ENERGIA AMAZONAS S.A.").Model?.Id == "ambar-am");
        Check("importacao: detecta Âmbar Roraima pelo nome (AMBAR RORAIMA ENERGIA S.A.), sem CNPJ",
            DistributorRegistry.Detect("AMBAR RORAIMA ENERGIA S.A.").Model?.Id == "ambar-rr");
        Check("importacao: detecta Sulgipe pelo nome (COMPANHIA SUL SERGIPANA DE ELETRICIDADE), sem CNPJ",
            DistributorRegistry.Detect("COMPANHIA SUL SERGIPANA DE ELETRICIDADE").Model?.Id == "sulgipe");
        Check("importacao: detecta ELFSM pelo nome (EMPRESA LUZ E FORCA SANTA MARIA S/A), sem CNPJ",
            DistributorRegistry.Detect("EMPRESA LUZ E FORCA SANTA MARIA S/A").Model?.Id == "elfsm");
        Check("importacao: detecta Cocel pelo nome (CIA. CAMPOLARGUENSE DE ENERGIA), sem CNPJ",
            DistributorRegistry.Detect("CIA. CAMPOLARGUENSE DE ENERGIA").Model?.Id == "cocel");
        Check("importacao: detecta Eletrocar pelo nome (CENTRAIS ELETRICAS DE CARAZINHO S/A), sem CNPJ",
            DistributorRegistry.Detect("CENTRAIS ELETRICAS DE CARAZINHO S/A").Model?.Id == "eletrocar");
        Check("importacao: detecta Hidropan pelo nome (HIDROPAN DISTRIBUICAO DE ENERGIA S.A.), sem CNPJ",
            DistributorRegistry.Detect("HIDROPAN DISTRIBUICAO DE ENERGIA S.A.").Model?.Id == "hidropan");
        Check("importacao: detecta Muxenergia pelo nome (MUX ENERGIA), sem CNPJ",
            DistributorRegistry.Detect("MUX ENERGIA").Model?.Id == "muxenergia");
        Check("importacao: detecta Nova Palma pelo nome (NOVA PALMA ENERGIA LTDA), sem CNPJ",
            DistributorRegistry.Detect("NOVA PALMA ENERGIA LTDA").Model?.Id == "nova-palma");

        // ---------- detecção da terceira parte da 13.12 (só pelo CNPJ ou só pelo nome) ----------
        Check("importacao: detecta Energisa Sergipe pelo CNPJ, sem o nome no texto",
            DistributorRegistry.Detect(CnpjEnergisaSe).Model?.Id == "energisa-se");
        Check("importacao: detecta Energisa Sul-Sudeste pelo CNPJ, sem o nome no texto",
            DistributorRegistry.Detect(CnpjEnergisaSulSudeste).Model?.Id == "energisa-sul-sudeste");
        Check("importacao: detecta Energisa Tocantins pelo CNPJ, sem o nome no texto",
            DistributorRegistry.Detect(CnpjEnergisaTo).Model?.Id == "energisa-to");
        Check("importacao: detecta Energisa Rondônia pelo CNPJ, sem o nome no texto",
            DistributorRegistry.Detect(CnpjEnergisaRo).Model?.Id == "energisa-ro");
        Check("importacao: detecta Energisa Minas Rio pelo CNPJ, sem o nome no texto",
            DistributorRegistry.Detect(CnpjEnergisaMinasRio).Model?.Id == "energisa-minas-rio");
        Check("importacao: detecta Energisa Acre pelo CNPJ, sem o nome no texto",
            DistributorRegistry.Detect(CnpjEnergisaAc).Model?.Id == "energisa-ac");
        Check("importacao: detecta Energisa Sergipe pelo nome (ENERGISA SERGIPE-DISTRIB.ENERGIA SA), sem CNPJ",
            DistributorRegistry.Detect("ENERGISA SERGIPE-DISTRIB.ENERGIA SA").Model?.Id == "energisa-se");
        Check("importacao: detecta Energisa Sul-Sudeste pelo nome (ENERGISA SUL-SUDESTE - DISTRIBUIDORA DE ENERGIA S.A.), sem CNPJ",
            DistributorRegistry.Detect("ENERGISA SUL-SUDESTE - DISTRIBUIDORA DE ENERGIA S.A.").Model?.Id == "energisa-sul-sudeste");
        Check("importacao: detecta Energisa Tocantins pelo nome (ENERGISA TOCANTINS - DISTRIBUIDORA DE ENERGIA S.A.), sem CNPJ",
            DistributorRegistry.Detect("ENERGISA TOCANTINS - DISTRIBUIDORA DE ENERGIA S.A.").Model?.Id == "energisa-to");
        Check("importacao: detecta Energisa Rondônia pelo nome (ENERGISA RONDONIA - DISTR. DE ENERGIA S.A.), sem CNPJ",
            DistributorRegistry.Detect("ENERGISA RONDONIA - DISTR. DE ENERGIA S.A.").Model?.Id == "energisa-ro");
        Check("importacao: detecta Energisa Minas Rio pelo nome (ENERGISA MINAS RIO - DISTRIBUIDORA DE ENERGIA S.A.), sem CNPJ",
            DistributorRegistry.Detect("ENERGISA MINAS RIO - DISTRIBUIDORA DE ENERGIA S.A.").Model?.Id == "energisa-minas-rio");
        Check("importacao: detecta Energisa Acre pelo nome (ENERGISA ACRE - DISTRIBUIDORA DE ENERGIA S.A.), sem CNPJ",
            DistributorRegistry.Detect("ENERGISA ACRE - DISTRIBUIDORA DE ENERGIA S.A.").Model?.Id == "energisa-ac");

        // ---------- parser Âmbar Amazonas ----------
        var ambarAm = AmbarBillParser.Parse(AmbarAmBill, "ambar-am", "Âmbar Amazonas");
        Check("importacao Ambar AM: tarifa base recuperada (580,53 − 29,14) / 654, dentro de 0,0001 da REH 0,843040 (bandeira embutida na tarifa impressa)",
            NearTol(ambarAm.TariffRsKwh, 0.843040, 0.0001), ambarAm.TariffRsKwh?.ToString("0.000000"));
        Check("importacao Ambar AM: tarifa combinada (sem TUSD/TE separados) e distribuidora Âmbar Amazonas",
            ambarAm.IsCombinedTariff && ambarAm.TusdRsKwh is null && ambarAm.TeRsKwh is null && ambarAm.DistributorId == "ambar-am");
        Check("importacao Ambar AM: ICMS mascarado como (*) fica nao encontrado e PIS/COFINS nao sao fixados em 0%",
            ambarAm.IcmsPercent is null && ambarAm.PisCofinsPercent is null);
        Check("importacao Ambar AM: bandeira Vermelha patamar 1 da tabela mensal (ultima linha 11/2025)",
            ambarAm.ActiveFlag == "red" && ambarAm.RedFlagLevel == 1 && ambarAm.MixedFlagNote is null);
        Check("importacao Ambar AM: leituras 29/10, 27/11 e 27/12/2025 e consumo 654 kWh (a linha do medidor nao vira consumo)",
            ambarAm.PreviousReadingDate == new DateTime(2025, 10, 29) && ambarAm.LastReadingDate == new DateTime(2025, 11, 27)
            && ambarAm.NextReadingDate == new DateTime(2025, 12, 27) && Near(ambarAm.ConsumptionKwh, 654));
        var ambarNeg = AmbarBillParser.Parse(AmbarAmBill.Replace("ADICIONAL BANDEIRA VERMELHA - 29,14", "ADICIONAL BANDEIRA VERMELHA - 650,00"), "ambar-am", "Âmbar Amazonas");
        Check("importacao Ambar AM: adicional maior que o valor nao vira tarifa negativa — fica para confirmar (null)",
            ambarNeg.TariffRsKwh is null);
        var ambarAmMixed = AmbarBillParser.Parse(AmbarAmMixedBill, "ambar-am", "Âmbar Amazonas");
        Check("importacao Ambar AM: ciclo misto, tarifa base (946,21 − 16,84 − 8,61) / 1092 = 0,843187 (residuo do arredondamento das linhas de Adicional)",
            NearTol(ambarAmMixed.TariffRsKwh, 0.843187, 0.0001), ambarAmMixed.TariffRsKwh?.ToString("0.000000"));
        Check("importacao Ambar AM: ciclo misto, a tabela mensal decide — ultima linha 12/2025 Amarela (nao a Vermelha das linhas de Adicional)",
            ambarAmMixed.ActiveFlag == "yellow" && Near(ambarAmMixed.ConsumptionKwh, 1092));
        var ambarAmGd = AmbarBillParser.Parse(AmbarAmGdBill, "ambar-am", "Âmbar Amazonas");
        Check("importacao Ambar AM: GD soma as duas linhas Consumo (1425 + 1527 = 2952 kWh) e a tarifa base fica dentro de 0,0001 da REH 0,843040",
            Near(ambarAmGd.ConsumptionKwh, 2952) && NearTol(ambarAmGd.TariffRsKwh, 0.843040, 0.0001), ambarAmGd.TariffRsKwh?.ToString("0.000000"));
        Check("importacao Ambar AM: GD, bandeira Vermelha patamar 2 da tabela mensal (ultima linha 08/2025, grafia arabica)",
            ambarAmGd.ActiveFlag == "red" && ambarAmGd.RedFlagLevel == 2);

        // ---------- parser Âmbar Roraima ----------
        var ambarRr = AmbarBillParser.Parse(AmbarRrBill, "ambar-rr", "Âmbar Roraima");
        Check("importacao Ambar RR: tarifa sem impostos e a 2a da linha (0,789470, nao a 1a com tributos 0,986837)",
            Near(ambarRr.TariffRsKwh, 0.789470), ambarRr.TariffRsKwh?.ToString("0.000000"));
        Check("importacao Ambar RR: ICMS 20% do Detalhamento de Tributos e PIS + COFINS 0,0000 lidos do impresso",
            Near(ambarRr.IcmsPercent, 20) && Near(ambarRr.PisCofinsPercent, 0));
        Check("importacao Ambar RR: sem tabela mensal e sem linha de Adicional, bandeira Verde pela regra do modelo",
            ambarRr.ActiveFlag == "green");
        Check("importacao Ambar RR: leituras 14/03, 14/04 e 13/05/2026 e consumo 185 kWh",
            ambarRr.PreviousReadingDate == new DateTime(2026, 3, 14) && ambarRr.LastReadingDate == new DateTime(2026, 4, 14)
            && ambarRr.NextReadingDate == new DateTime(2026, 5, 13) && Near(ambarRr.ConsumptionKwh, 185));
        var ambarRrTwoLines = AmbarBillParser.Parse(
            AmbarRrBill.Replace("CONSUMO 185 KWH A 0,986837 0,789470 182,56",
                "CONSUMO 100 KWH A 0,986837 0,789470 98,68\nCONSUMO 666 KWH A 0,789470 0,789470 525,79"),
            "ambar-rr", "Âmbar Roraima");
        Check("importacao Ambar RR: duas linhas Consumo com precos diferentes somam (100 + 666 = 766 kWh) e a base usa a 2a tarifa de cada uma (0,789470, dentro de 0,0001)",
            Near(ambarRrTwoLines.ConsumptionKwh, 766) && NearTol(ambarRrTwoLines.TariffRsKwh, 0.789470, 0.0001),
            ambarRrTwoLines.TariffRsKwh?.ToString("0.000000"));

        // ---------- parser Sulgipe ----------
        var sulgipe = SulgipeBillParser.Parse(SulgipeBill);
        Check("importacao Sulgipe: tarifa combinada = ultima coluna 0,67933 (TE+TUSD somados, sem separar)",
            Near(sulgipe.TariffRsKwh, 0.67933), sulgipe.TariffRsKwh?.ToString("0.00000"));
        Check("importacao Sulgipe: ICMS 20% da linha", Near(sulgipe.IcmsPercent, 20));
        Check("importacao Sulgipe: PIS + COFINS somados do bloco de tributos (0,57 + 2,63 = 3,20)",
            Near(sulgipe.PisCofinsPercent, 3.20), sulgipe.PisCofinsPercent?.ToString("0.##"));
        Check("importacao Sulgipe: bandeira Vermelha patamar 2 — o rotulo nao traz a cor, ela vem da tarifa unitaria 0,07877",
            sulgipe.ActiveFlag == "red" && sulgipe.RedFlagLevel == 2);
        Check("importacao Sulgipe: leituras 22/08, 23/09 e 20/10/2025 e consumo 175 kWh",
            sulgipe.PreviousReadingDate == new DateTime(2025, 8, 22) && sulgipe.LastReadingDate == new DateTime(2025, 9, 23)
            && sulgipe.NextReadingDate == new DateTime(2025, 10, 20) && Near(sulgipe.ConsumptionKwh, 175));
        Check("importacao Sulgipe: CUSTO DE DISPONIBILIDADE (rotulo confirmado nas 3 contas reais) tambem casa — mesma tarifa",
            Near(SulgipeBillParser.Parse(SulgipeBill.Replace("CONSUMO KWH", "CUSTO DE DISPONIBILIDADE KWH")).TariffRsKwh, 0.67933));
        var sulgipeMeter = SulgipeBillParser.Parse(SulgipeBill.Replace("ENERGIA ATIVA-KWH UNICO 1457 1632 1 175", "ENERGIA ATIVA CONSUMO 5237441 14956 1 175"));
        Check("importacao Sulgipe: linha do medidor com CONSUMO nao vira consumo — tarifa 0,67933 e 175 kWh da linha de itens",
            Near(sulgipeMeter.TariffRsKwh, 0.67933) && Near(sulgipeMeter.ConsumptionKwh, 175),
            sulgipeMeter.TariffRsKwh?.ToString("0.00000"));

        // ---------- parser ELFSM ----------
        var elfsm = ElfsmBillParser.Parse(ElfsmBill);
        Check("importacao ELFSM: tarifa combinada = ultima coluna 0,66477000 (TE+TUSD somados, sem separar)",
            Near(elfsm.TariffRsKwh, 0.66477), elfsm.TariffRsKwh?.ToString("0.00000000"));
        Check("importacao ELFSM: ICMS 17% da linha", Near(elfsm.IcmsPercent, 17));
        Check("importacao ELFSM: PIS + COFINS somados do bloco de tributos (0,93 + 4,27 = 5,20)",
            Near(elfsm.PisCofinsPercent, 5.20), elfsm.PisCofinsPercent?.ToString("0.##"));
        Check("importacao ELFSM: bandeira Verde — a vigente e a do SEGUNDO mes do bloco (dez/2023)",
            elfsm.ActiveFlag == "green");
        Check("importacao ELFSM: leituras com ordem atual | anterior (21/12, 23/11) e proxima 22/01/2024, consumo 151 kWh (a linha do medidor nao vira consumo)",
            elfsm.PreviousReadingDate == new DateTime(2023, 11, 23) && elfsm.LastReadingDate == new DateTime(2023, 12, 21)
            && elfsm.NextReadingDate == new DateTime(2024, 1, 22) && Near(elfsm.ConsumptionKwh, 151));
        var elfsmSet = ElfsmBillParser.Parse(ElfsmBill.Replace("NOV/2023 VERDE R$ - DEZ/2023 VERDE R$",
            "AGO/2024 VERDE R$ 0,00000000 - SET/2024 VERMELHA - PATAMAR 1 R$ 0,04463000"));
        Check("importacao ELFSM: com o bloco de SET/2024 no lugar do de DEZ/2023, a vigente passa a Vermelha patamar 1 (2o mes, grafia com traco)",
            elfsmSet.ActiveFlag == "red" && elfsmSet.RedFlagLevel == 1);

        // ---------- parser Cocel ----------
        var cocel = CocelBillParser.Parse(CocelBill);
        Check("importacao Cocel: tarifa combinada = ultima coluna 0,58853 (TE+TUSD somados, sem separar)",
            Near(cocel.TariffRsKwh, 0.58853), cocel.TariffRsKwh?.ToString("0.00000"));
        Check("importacao Cocel: ICMS 18% da linha (2023)", Near(cocel.IcmsPercent, 18));
        Check("importacao Cocel: PIS + COFINS somados do bloco de tributos (0,98 + 4,53 = 5,51)",
            Near(cocel.PisCofinsPercent, 5.51), cocel.PisCofinsPercent?.ToString("0.##"));
        Check("importacao Cocel: sem linha de adicional, bandeira Verde (mes verde, nas duas contas vistas)",
            cocel.ActiveFlag == "green");
        Check("importacao Cocel: leituras 10/10, 10/11 e 11/12/2023 e consumo 175 kWh",
            cocel.PreviousReadingDate == new DateTime(2023, 10, 10) && cocel.LastReadingDate == new DateTime(2023, 11, 10)
            && cocel.NextReadingDate == new DateTime(2023, 12, 11) && Near(cocel.ConsumptionKwh, 175));
        var cocelYellow = CocelBillParser.Parse(CocelBill.Replace("CONTRIB ILUMINACAO PUBLICA 1 16,77 16,77",
            "ADICIONAL DE BANDEIRA AMARELA 175 0,02473684 4,33 0,11 4,33 18,00 0,78 0,01885\nCONTRIB ILUMINACAO PUBLICA 1 16,77 16,77"));
        Check("importacao Cocel: a linha ADICIONAL DE BANDEIRA AMARELA (rotulo provisorio, por analogia a Sulgipe) e aceita — bandeira Amarela",
            cocelYellow.ActiveFlag == "yellow");
        var cocelMeter = CocelBillParser.Parse(CocelBill.Replace("ENERGIA ATIVA-KWH UNICO 1329 1504 1 175", "ENERGIA ATIVA CONSUMO 5237441 14956 1 175"));
        Check("importacao Cocel: linha do medidor com CONSUMO nao vira consumo — tarifa 0,58853 e 175 kWh da linha de itens",
            Near(cocelMeter.TariffRsKwh, 0.58853) && Near(cocelMeter.ConsumptionKwh, 175),
            cocelMeter.TariffRsKwh?.ToString("0.00000"));

        // ---------- parser RS-Municipais: Eletrocar ----------
        var eletrocar = RsMunicipaisBillParser.Parse(EletrocarBill, "eletrocar", "Eletrocar");
        Check("importacao Eletrocar: tarifa combinada = Tarifa unit. 0,57090 (o preco com tributos tem 8 casas, 0,61157299)",
            Near(eletrocar.TariffRsKwh, 0.57090), eletrocar.TariffRsKwh?.ToString("0.00000"));
        Check("importacao Eletrocar: ICMS 0% do B3 isento e lido (nao tratado como erro)", Near(eletrocar.IcmsPercent, 0));
        Check("importacao Eletrocar: PIS + COFINS somados do bloco de tributos (0,95 + 5,70 = 6,65)",
            Near(eletrocar.PisCofinsPercent, 6.65), eletrocar.PisCofinsPercent?.ToString("0.##"));
        Check("importacao Eletrocar: ciclo misto resolvido pela frase preferencial — Vermelha patamar 1 do mes de faturamento, sem nota de ciclo misto",
            eletrocar.ActiveFlag == "red" && eletrocar.RedFlagLevel == 1 && eletrocar.MixedFlagNote is null);
        Check("importacao Eletrocar: leituras 27/05, 26/06 e 25/07/2025 e consumo 2473 kWh",
            eletrocar.PreviousReadingDate == new DateTime(2025, 5, 27) && eletrocar.LastReadingDate == new DateTime(2025, 6, 26)
            && eletrocar.NextReadingDate == new DateTime(2025, 7, 25) && Near(eletrocar.ConsumptionKwh, 2473));

        // ---------- parser RS-Municipais: Hidropan ----------
        var hidropan = RsMunicipaisBillParser.Parse(HidropanBill, "hidropan", "Hidropan");
        Check("importacao Hidropan: tarifa combinada = Tarifa unit. 0,60519",
            Near(hidropan.TariffRsKwh, 0.60519), hidropan.TariffRsKwh?.ToString("0.00000"));
        Check("importacao Hidropan: ICMS 0% do B3 isento e lido (nao tratado como erro)", Near(hidropan.IcmsPercent, 0));
        Check("importacao Hidropan: PIS + COFINS somados do bloco de tributos (1,07 + 4,93 = 6,00)",
            Near(hidropan.PisCofinsPercent, 6.00), hidropan.PisCofinsPercent?.ToString("0.##"));
        Check("importacao Hidropan: bandeira Vermelha patamar 1 da linha unica de adicional (tarifa unitaria 0,04463)",
            hidropan.ActiveFlag == "red" && hidropan.RedFlagLevel == 1);
        Check("importacao Hidropan: leituras 23/10, 21/11 e 22/12/2025 e consumo 450 kWh",
            hidropan.PreviousReadingDate == new DateTime(2025, 10, 23) && hidropan.LastReadingDate == new DateTime(2025, 11, 21)
            && hidropan.NextReadingDate == new DateTime(2025, 12, 22) && Near(hidropan.ConsumptionKwh, 450));

        // ---------- parser RS-Municipais: Muxenergia ----------
        var mux = RsMunicipaisBillParser.Parse(MuxenergiaBill, "muxenergia", "Muxenergia");
        Check("importacao Muxenergia: tarifa combinada = Tarifa unit. 0,70180 (rotulo ENERGIA kWh NCM 27160000)",
            Near(mux.TariffRsKwh, 0.70180), mux.TariffRsKwh?.ToString("0.00000"));
        Check("importacao Muxenergia: ICMS 0% do B3 isento e lido (nao tratado como erro)", Near(mux.IcmsPercent, 0));
        Check("importacao Muxenergia: PIS + COFINS somados do bloco de tributos (0,60 + 2,76 = 3,36)",
            Near(mux.PisCofinsPercent, 3.36), mux.PisCofinsPercent?.ToString("0.##"));
        Check("importacao Muxenergia: bandeira Amarela da linha unica de adicional",
            mux.ActiveFlag == "yellow");
        Check("importacao Muxenergia: leituras 27/05, 26/06 e 27/07/2026 com o prefixo Lido tolerado, consumo 883 kWh",
            mux.PreviousReadingDate == new DateTime(2026, 5, 27) && mux.LastReadingDate == new DateTime(2026, 6, 26)
            && mux.NextReadingDate == new DateTime(2026, 7, 27) && Near(mux.ConsumptionKwh, 883));
        var muxWeighted = RsMunicipaisBillParser.Parse(MuxenergiaBill.Replace("ADICIONAL BANDEIRA AMARELA 883 0,01949 17,21 0,57 0,01885",
            "ADICIONAL BANDEIRA VERMELHA 792 0,05044 39,95 1,13 0,04902"), "muxenergia", "Muxenergia");
        Check("importacao Muxenergia: linha unica com tarifa rateada (0,04902, dois patamares no ciclo 10/2025) e aceita — Vermelha sem patamar definido",
            muxWeighted.ActiveFlag == "red" && muxWeighted.RedFlagLevel == 1);

        // ---------- parser RS-Municipais: Nova Palma ----------
        var novaPalma = RsMunicipaisBillParser.Parse(NovaPalmaBill, "nova-palma", "Nova Palma Energia");
        Check("importacao Nova Palma: tarifa combinada = Tarifa unit. 0,73436 (rotulo Energia Ativa)",
            Near(novaPalma.TariffRsKwh, 0.73436), novaPalma.TariffRsKwh?.ToString("0.00000"));
        Check("importacao Nova Palma: ICMS 0% do B3 isento e lido (nao tratado como erro)", Near(novaPalma.IcmsPercent, 0));
        Check("importacao Nova Palma: PIS + COFINS somados do bloco de tributos (1,36 + 6,27 = 7,63)",
            Near(novaPalma.PisCofinsPercent, 7.63), novaPalma.PisCofinsPercent?.ToString("0.##"));
        Check("importacao Nova Palma: ciclo misto deixa a bandeira para confirmar (nula) com a nota das cores — a ordem fixa das linhas (Amarela antes de Vermelha) nao e cronologica",
            novaPalma.ActiveFlag is null && novaPalma.MixedFlagNote is not null
            && novaPalma.MixedFlagNote.Contains("Amarela") && novaPalma.MixedFlagNote.Contains("Vermelha"));
        Check("importacao Nova Palma: leituras 24/11, 24/12/2025 e 18/01/2026 e consumo 1153 kWh (a linha do medidor nao vira consumo)",
            novaPalma.PreviousReadingDate == new DateTime(2025, 11, 24) && novaPalma.LastReadingDate == new DateTime(2025, 12, 24)
            && novaPalma.NextReadingDate == new DateTime(2026, 1, 18) && Near(novaPalma.ConsumptionKwh, 1153));
        var novaPalmaPhrase = RsMunicipaisBillParser.Parse(
            NovaPalmaBill.Replace("RESERVADO AO FISCO",
                "NO MES 12/2025 ESTA EM VIGOR A BANDEIRA TARIFARIA AMARELA.\nRESERVADO AO FISCO"),
            "nova-palma", "Nova Palma Energia");
        Check("importacao Nova Palma: a frase do template e preferencial — com ela, a bandeira e Amarela mesmo com linhas de adicional Amarela e Vermelha",
            novaPalmaPhrase.ActiveFlag == "yellow" && novaPalmaPhrase.MixedFlagNote is null);

        // ---------- ajuste Equatorial (13.12): somar linhas Consumo repetidas (tarifa social) ----------
        var ceaSocial = EquatorialBillParser.Parse(CeaSocialBill, "equatorial-ap", "Equatorial Amapá (CEA)");
        Check("importacao Equatorial (ajuste 13.12): Tarifa Social soma as linhas Consumo (100 + 200 = 300 kWh) e pondera a tarifa ((100x0,808320 + 200x0,900000) / 300 = 0,86944)",
            Near(ceaSocial.ConsumptionKwh, 300) && Near(ceaSocial.TariffRsKwh, 0.86944), ceaSocial.TariffRsKwh?.ToString("0.000000"));
        Check("importacao Equatorial (ajuste 13.12): com as faixas somadas, ICMS 18% do bloco e bandeira Verde (sem periodos nem adicional)",
            Near(ceaSocial.IcmsPercent, 18) && ceaSocial.ActiveFlag == "green"
            && ceaSocial.PreviousReadingDate == new DateTime(2024, 12, 26) && ceaSocial.LastReadingDate == new DateTime(2025, 1, 23)
            && ceaSocial.NextReadingDate == new DateTime(2025, 2, 20));

        Check("importacao: PDF valido com texto tem o texto extraido",
            BillPdfReader.TryExtractText(pdf, out var extracted, out var pdfError) && extracted.Contains("EDP SP"), pdfError);
        Check("importacao: bytes que nao sao PDF dao erro amigavel, sem excecao",
            !BillPdfReader.TryExtractText(Encoding.UTF8.GetBytes("isto nao e um PDF"), out _, out var badError)
            && badError.Length > 0, badError);
        var emptyPdf = MinimalPdf(null);
        Check("importacao: PDF sem texto (conta escaneada) avisa para baixar o PDF original",
            !BillPdfReader.TryExtractText(emptyPdf, out _, out var emptyError)
            && emptyError.Contains("foto", StringComparison.OrdinalIgnoreCase), emptyError);
        // Tetos contra PDF malicioso/adulterado (31/12/2026, portados do Mini):
        // arquivo acima de 20 MB é recusado antes de abrir o parser.
        Check("importacao: PDF acima de 20 MB e recusado pelo teto, sem abrir o parser",
            !BillPdfReader.TryExtractText(new byte[BillPdfReader.MaxPdfBytes + 1], out _, out var bigError)
            && bigError.Contains("20 MB"), bigError);
        Check("importacao: tetos de paginas, palavras e texto extraido definidos (50, 20000, 400000)",
            BillPdfReader.MaxPages == 50 && BillPdfReader.MaxWordsPerPage == 20_000
            && BillPdfReader.MaxExtractedChars == 400_000);

        // ---------- lembrete de fim de ciclo ----------
        var today = new DateTime(2026, 12, 5);
        var overdue = new AppSettings { NextReadingDate = new DateTime(2026, 12, 1) };
        Check("lembrete: ciclo vencido e sem dispensa mostra o aviso",
            BillReminder.ShouldShow(overdue, today));
        var dismissed = overdue with { BillReminderDismissedFor = new DateTime(2026, 12, 1) };
        Check("lembrete: dispensado para aquele ciclo nao mostra de novo",
            !BillReminder.ShouldShow(dismissed, today));
        var current = new AppSettings { NextReadingDate = new DateTime(2026, 12, 20) };
        Check("lembrete: ciclo em dia nao mostra o aviso", !BillReminder.ShouldShow(current, today));
        Check("lembrete: sem proxima leitura nao mostra o aviso",
            !BillReminder.ShouldShow(new AppSettings(), today));
        var newCycle = dismissed with { NextReadingDate = new DateTime(2026, 12, 31) };
        Check("lembrete: dispensa do ciclo antigo nao vale para o ciclo novo (vencido)",
            BillReminder.ShouldShow(newCycle, new DateTime(2027, 1, 5)));
        // O aviso tem que voltar a cada fim de ciclo, mesmo sem importar nada: a dispensa vale só
        // para o ciclo dispensado; quando o seguinte fecha (30 dias depois), pede a conta de novo.
        Check("lembrete: dispensado num ciclo, o aviso volta quando o ciclo seguinte fecha (sem importar nada)",
            BillReminder.ShouldShow(dismissed, new DateTime(2027, 1, 5)));
        Check("lembrete: dispensado no ciclo atual nao mostra ate o proximo fechar",
            !BillReminder.ShouldShow(dismissed, new DateTime(2026, 12, 20)));
        Check("lembrete: o aviso e do fim do ultimo ciclo fechado (nao da proxima leitura guardada)",
            BillReminder.LastEndedCycleEnd(overdue, new DateTime(2027, 1, 5)) == new DateTime(2026, 12, 31));

        // Linha final que o testar-tudo.ps1 procura (RodarAutoteste): sem ela, o teste passa nos
        // 53 checks mas a secao 4k marca "terminou sem falhas" como falha — foi o que aconteceu
        // na rodada 002654. Mesmo padrao dos outros autotestes.
        Console.WriteLine(failures == 0 ? "RESULTADO: TUDO OK" : $"RESULTADO: {failures} falha(s)");

        return Task.FromResult(failures);
    }

    // PDF mínimo válido, com um trecho de texto sem compressão e xref correto (o leitor precisa abrir de verdade).
    // Formato igual ao dos PDFs reais: quebras CRLF (entradas do xref com 20 bytes: 18 + CRLF) e fonte com
    // /Encoding /WinAnsiEncoding — o PdfPig 0.1.9-alpha não abria a versão anterior (só LF, sem encoding).
    private static byte[] MinimalPdf(string? text)
    {
        var ascii = Encoding.ASCII;
        string Escape(string s) => s.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");
        var streamText = text is null ? "BT ET" : $"BT /F1 12 Tf 72 720 Td ({Escape(text)}) Tj ET";
        var streamBytes = ascii.GetBytes(streamText);
        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
        };
        using var ms = new MemoryStream();
        void Write(string s)
        {
            var b = ascii.GetBytes(s);
            ms.Write(b, 0, b.Length);
        }
        Write("%PDF-1.4\r\n");
        var offsets = new List<long>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(ms.Position);
            Write($"{i + 1} 0 obj\r\n{objects[i]}\r\nendobj\r\n");
        }
        offsets.Add(ms.Position);
        Write($"5 0 obj\r\n<< /Length {streamBytes.Length} >>\r\nstream\r\n");
        ms.Write(streamBytes, 0, streamBytes.Length);
        Write("\r\nendstream\r\nendobj\r\n");
        var xrefPos = ms.Position;
        Write("xref\r\n0 6\r\n0000000000 65535 f\r\n");
        foreach (var off in offsets) Write($"{off:0000000000} 00000 n\r\n");
        Write("trailer\r\n<< /Size 6 /Root 1 0 R >>\r\nstartxref\r\n" + xrefPos + "\r\n%%EOF\r\n");
        return ms.ToArray();
    }
}
