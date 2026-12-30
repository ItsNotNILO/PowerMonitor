using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using PowerMonitor.Core.Billing;
using PowerMonitor.Core.Collection;
using PowerMonitor.Core.Data;
using PowerMonitor.Core.Estimation;
using PowerMonitor.Core.Models;
using PowerMonitor.Core.Plugs;
using PowerMonitor.Core.Settings;
using PowerMonitor.Core.Update;
using PowerMonitor.Data;
using PowerMonitor.Sensors;

namespace PowerMonitor.Desktop;

/// <summary>
/// Autoteste do painel (usado pelo testar-tudo, com a opcao --smoke): abre a janela de verdade, confere a tela, as abas, a linha de
/// tomadas, os temas, as alturas e grava o resultado em um arquivo. Fica separado para o MainWindow ter so o que o painel faz; nao muda
/// o comportamento do programa.
/// </summary>
public partial class MainWindow
{
    // ---------- autoteste (usado pelo teste geral) ----------
    private async Task RunSmokeAsync()
    {
        var results = new List<string>();
        void Check(string name, bool ok, string detail = "") =>
            results.Add($"{(ok ? "OK" : "FAIL")} {name} {detail}".TrimEnd());
        void Info(string text) => results.Add("INFO " + text);

        // O selo do widget tem o mesmo texto e as mesmas cores do selo do painel (13.15 Corrigido3): compara o texto e a cor
        // do fundo e do texto com os recursos do tema (a cor muda com o tema claro/escuro, por isso se compara com o recurso).
        bool WidgetBadgeIs(string text, string bgKey, string fgKey) => _widget is not null
            && _widget.BadgeTextValue == text
            && _widget.BadgeBackground is SolidColorBrush { Color: var bg }
            && Application.Current.Resources[bgKey] is SolidColorBrush { Color: var bgRes } && bg == bgRes
            && _widget.BadgeForeground is SolidColorBrush { Color: var fg }
            && Application.Current.Resources[fgKey] is SolidColorBrush { Color: var fgRes } && fg == fgRes;

        try
        {
            var started = DateTime.Now;
            while ((DateTime.Now - started).TotalSeconds < 45)
            {
                var saved0 = await _repo.GetLastAsync(1);
                if (saved0.Count > 0 && _readings > 0) break;
                await Task.Delay(1000);
            }
            await RefreshAsync();
            var general = _views[GeneralId];

            Info($"Windows {Environment.OSVersion.Version}, .NET {Environment.Version}, cultura {CultureInfo.CurrentCulture.Name}, DPI {VisualTreeHelper.GetDpi(this).DpiScaleX * 96:0}");
            Info($"tema do Windows: {(WindowsTheme.UsesLightTheme() ? "claro" : "escuro")}; tema do painel: {(TitleBarTheme.ThemeIsDark() ? "escuro" : "claro")}");
            Info("area de trabalho agora: " + DesktopState.Describe());

            // ----- painel -----
            Check("janela carregada", IsLoaded);
            Check("titulo da janela e PowerMonitor", Title == "PowerMonitor", Title);
            Check("hardware detectado", _inventory is not null && _inventory.Cpu.Name.Length > 0, _inventory?.Cpu.Name ?? "");
            Check("leitura de potencia recebida", _readings > 0 && _lastWatts > 20, $"{_lastWatts:0.0} W");
            Check("painel mostra os watts", int.TryParse(general.WattsTextValue, NumberStyles.Any, Pt, out var shown) && shown > 20, general.WattsTextValue);
            Check("amostra gravada no banco", (await _repo.GetLastAsync(1)).Count > 0);
            Check("grafico por hora desenhado", general.ChartElementCount > 0);
            ViewTabs.ApplyTemplate();
            var headerHidden = ViewTabs.Template.FindName("HeaderPanel", ViewTabs) is FrameworkElement { Visibility: Visibility.Collapsed };
            var barTitles0 = SourceBarTitles();
            Check("sem tomadas: a barra do topo tem Geral e Estimado (sem Medido) e nao ha abas de tomada",
                barTitles0.SequenceEqual(new[] { "Geral", "Estimado" }) && ViewTabs.Items.Count == 2 && headerHidden, string.Join(" | ", barTitles0));
            Check("aviso de valores estimados aparece ao abrir",
                EstimateBanner.Visibility == Visibility.Visible && _lastOrigin == PowerOrigin.Estimated);
            Check("logos do painel (claro e escuro) carregam e aparecem no cabecalho",
                AppLogo.Load(true) is not null && AppLogo.Load(false) is not null && LogoImage.Visibility == Visibility.Visible);

            // ----- impostos -----
            var sample = new AppSettings { TariffRsKwh = 0.7867, IcmsPercent = 18, PisCofinsPercent = 5.95 };
            var taxDialog = new TaxDialog(sample);
            Check("janela de impostos calcula 1,0201", taxDialog.PreviewValue.Contains("1,0201"), taxDialog.PreviewValue);
            Check("janela de impostos aceita os valores", taxDialog.TryBuild(out var built, out _) && Math.Abs(built.EffectiveRateRsKwh - 1.0201) < 0.0002);

            // ----- importação da conta em PDF (conta fictícia, só o formato é o da EDP) -----
            var billParsed = EdpBillParser.Parse("""
                EDP SP DISTRIB DE ENERGIA SA
                FULANO EXEMPLO 04/10/2026 04/11/2026 31 05/12/2026
                0605 TUSD - Consumo kWh 187,0000 0,51234567 95,81 4,79 95,81 18,000 17,25
                0601 TE - Consumo kWh 187,0000 0,39876543 74,57 3,73 74,57 18,000 13,42
                PIS 170,38 0,98 1,67
                COFINS 170,38 4,52 7,70
                VERDE: 05/10/2026 a 04/11/2026-31 dias
                """);
            Check("importacao: a janela de impostos tem o botao Importar da conta (PDF)",
                taxDialog.ImportButton is not null);
            var billDialog = new BillImportDialog(billParsed, new AppSettings(), true);
            Check("importacao: a tela de conferencia mostra a distribuidora identificada e o consumo da conta",
                billDialog.DistributorText.Text.Contains("EDP São Paulo") && billDialog.ConsumptionText.Text.Contains("187"));
            Check("importacao: confirmar na tela de conferencia devolve tarifa, bandeira e datas",
                billDialog.TryConfirm(out var billConfirmed, out _)
                && Math.Abs(billConfirmed.TariffRsKwh.GetValueOrDefault() - 0.9111) < 1e-9 // a tela mostra 4 casas, como o resto do programa
                && billConfirmed.ActiveFlag == "green"
                && billConfirmed.LastReadingDate == new DateTime(2026, 11, 4)
                && billConfirmed.NextReadingDate == new DateTime(2026, 12, 5));
            billDialog.Close();
            var billNoTariff = new BillImportDialog(billParsed with { TariffRsKwh = null }, new AppSettings(), true);
            Check("importacao: sem tarifa na conta e sem preencher, confirmar recusa",
                !billNoTariff.TryConfirm(out _, out var billError) && billError.Length > 0);
            billNoTariff.Close();
            // A tela de conferência mostra a tarifa única da Cemig (sem TUSD/TE separados).
            var cemigParsed = CemigBillParser.Parse("""
                CEMIG DISTRIBUICAO S.A.
                CNPJ 06.981.180/0001-16
                REFERENTE A JAN/2024 27/02/2024 180,99
                DATAS DE LEITURA: ANTERIOR ATUAL N DE DIAS PROXIMA
                26/12 25/01 30 24/02
                ENERGIA ELETRICA KWH 228 0,74860466 170,68 9,38 170,68 18 30,72 0,65313000
                INFORMACOES GERAIS
                DEZ/23 BAND. VERDE - JAN/24 BAND. VERDE.
                RESERVADO AO FISCO
                PIS 170,68 0,98 1,67
                COFINS 170,68 4,52 7,71
                ICMS 170,68 18,00 30,72
                """);
            var cemigDialog = new BillImportDialog(cemigParsed, new AppSettings(), true);
            Check("importacao: a tela de conferencia mostra a tarifa unica da conta Cemig e o consumo",
                cemigDialog.DistributorText.Text.Contains("Cemig") && cemigDialog.TariffBox.Text.Contains("0,6531")
                && cemigDialog.ConsumptionText.Text.Contains("228"));
            cemigDialog.Close();
            // A tela de conferência mostra a tarifa da Coelba (TUSD + TE da coluna TARIFA UNIT.).
            var coelbaParsed = NeoenergiaBillParser.Parse("""
                NEOENERGIA COELBA
                CNPJ 15.139.629/0001-94
                DATAS DE LEITURAS: LEITURA ANTERIOR LEITURA ATUAL N DE DIAS PROXIMA LEITURA
                10/03/2026 08/04/2026 29 09/05/2026
                CONSUMO - TUSD KWH 76 0,57337503 43,58 2,48 43,58 20 8,72 0,43260000
                CONSUMO - TE KWH 76 0,41305269 31,39 1,79 31,39 20 6,28 0,31164000
                PIS 59,96 1,02 0,61
                COFINS 59,96 4,67 2,80
                ICMS 59,96 20,00 11,99
                """, "neoenergia-coelba", "Neoenergia Coelba");
            var coelbaDialog = new BillImportDialog(coelbaParsed, new AppSettings(), true);
            Check("importacao: a tela de conferencia mostra a tarifa da conta Coelba e o consumo",
                coelbaDialog.DistributorText.Text.Contains("Neoenergia Coelba") && coelbaDialog.TariffBox.Text.Contains("0,7442")
                && coelbaDialog.ConsumptionText.Text.Contains("76"));
            coelbaDialog.Close();
            // A tela de conferência da Celesc em ciclo misto pede a bandeira (não encontrada na conta).
            var celescParsed = CelescBillParser.Parse("""
                CELESC DISTRIBUICAO S.A.
                CNPJ 08.336.783/0001-90
                16/06/2025 07/07/2025 21 16/07/2025
                (0D) CONSUMO TE KWH 150 0,397710 59,66 2,98 59,66 12 7,16 0,321930
                (0P) CONSUMO TE KWH 65 0,387870 25,21 1,26 25,21 17 4,29 0,321930
                (0E) CONSUMO TUSD KWH 150 0,461756 69,26 3,46 69,26 12 8,31 0,373750
                (0S) CONSUMO TUSD KWH 65 0,451450 29,34 1,47 29,34 17 4,99 0,373750
                (2L) BANDEIRA AMARELA KWH 215 0,02469000 5,31 0,27 5,31 17 0,90 0,01885000
                (2U) BAND. VERMELHA KWH 215 0,05844000 12,57 0,63 12,57 17 2,14 0,04465100
                ETAPA VERMELHA - PATAMAR 1 R$ 0,04463 17 AMARELA R$ 0,01885 12
                PIS 101,77 1,43 1,46
                COFINS 101,77 6,59 6,71
                """);
            var celescDialog = new BillImportDialog(celescParsed, new AppSettings(), true);
            Check("importacao: a tela de conferencia da Celesc em ciclo misto pede a bandeira e mostra o consumo somado",
                celescDialog.DistributorText.Text.Contains("Celesc") && celescDialog.FlagHint.Visibility == Visibility.Visible
                && celescDialog.ConsumptionText.Text.Contains("215"));
            celescDialog.Close();
            // A tela de conferência da Equatorial mostra a tarifa única combinada (TE+TUSD somados).
            var eqPaParsed = EquatorialBillParser.Parse("""
                EQUATORIAL PARA DISTRIBUIDORA DE ENERGIA S.A.
                CNPJ: 04.895.728/0001-80
                DATA DAS LEITURAS: LEITURA ANTERIOR LEITURA ATUAL N DE DIAS PROXIMA LEITURA
                29/12/2025 28/01/2026 30 26/02/2026
                CONSUMO (KWH) 236,00 1,258051 0,978300 9,62 56,41 296,90
                TRIBUTO BASE(R$) ALIQUOTA(%) VALOR(R$)
                ICMS 297,27 19,0000 56,48
                PIS 240,79 0,7134 1,72
                COFINS 240,79 3,2894 7,92
                PERIODOS: BAND. TARIF.: AMARELA : 30/12 - 31/12 VERDE : 01/01 - 28/01
                """, "equatorial-pa", "Equatorial Pará");
            var eqPaDialog = new BillImportDialog(eqPaParsed, new AppSettings(), true);
            Check("importacao: a tela de conferencia da Equatorial mostra a tarifa unica combinada e o consumo",
                eqPaDialog.DistributorText.Text.Contains("Equatorial Pará") && eqPaDialog.TariffBox.Text.Contains("0,9783")
                && eqPaDialog.CombinedTariffText.Visibility == Visibility.Visible
                && eqPaDialog.ConsumptionText.Text.Contains("236"));
            eqPaDialog.Close();
            // A tela de conferência da RGE mostra a tarifa (1ª coluna) e o consumo.
            var rgeParsed = RgeBillParser.Parse("""
                RGE SUL DISTRIBUIDORA DE ENERGIA S.A.
                CNPJ 02.016.440/0001-62
                REFERENCIA AGO/2026 VENCIMENTO 08/09/2026 TOTAL A PAGAR R$ 135,25
                DATAS DE LEITURA: LEITURA ATUAL 07/08/2026 LEITURA ANTERIOR 08/07/2026 N DE DIAS 30 PROXIMA LEITURA 08/09/2026
                CONSUMO USO SISTEMA [KWH]-TUSD AGO/26 KWH 242,0000 0,58850000 0,74396695 180,04 180,04 17,00 30,61 1,24 5,77
                CONSUMO - TE AGO/26 KWH 242,0000 0,35611000 0,45016529 108,94 108,94 17,00 18,52 0,75 3,49
                MEDIDOR 123456 AMARELA 23 DIAS AMARELA 07 DIAS
                PIS/PASEP 101,08 0,83 0,84
                COFINS 101,08 3,86 3,90
                """);
            var rgeDialog = new BillImportDialog(rgeParsed, new AppSettings(), true);
            Check("importacao: a tela de conferencia da RGE mostra a tarifa e o consumo",
                rgeDialog.DistributorText.Text.Contains("RGE") && rgeDialog.TariffBox.Text.Contains("0,9446")
                && rgeDialog.ConsumptionText.Text.Contains("242"));
            rgeDialog.Close();
            // A tela de conferência de uma Energisa nova (Sergipe) mostra a tarifa única combinada.
            var energisaSeParsed = EnergisaBillParser.Parse("""
                ENERGISA SERGIPE-DISTRIB.ENERGIA SA
                CNPJ 13.017.462/0001-63
                12/12/2024 13/01/2025 32 12/02/2025
                CONSUMO EM KWH KWH 103,00 0,875320 90,15 4,44 90,15 19 17,12 0,665910
                PIS 73,01 1,0845 0,79
                COFINS 73,01 4,9955 3,65
                ICMS 90,15 19,00 17,12
                """, "energisa-se", "Energisa Sergipe");
            var energisaSeDialog = new BillImportDialog(energisaSeParsed, new AppSettings(), true);
            Check("importacao: a tela de conferencia da Energisa Sergipe mostra a tarifa unica combinada e o consumo",
                energisaSeDialog.DistributorText.Text.Contains("Energisa Sergipe") && energisaSeDialog.TariffBox.Text.Contains("0,6659")
                && energisaSeDialog.CombinedTariffText.Visibility == Visibility.Visible
                && energisaSeDialog.ConsumptionText.Text.Contains("103"));
            energisaSeDialog.Close();
            // A tela de conferência da Âmbar mostra a tarifa base recuperada pela fórmula
            // (Σ Consumo − Σ Adicional) ÷ Σ kWh, não a tarifa impressa com a bandeira embutida.
            var ambarParsed = AmbarBillParser.Parse("""
                AMBAR ENERGIA AMAZONAS S.A.
                CNPJ 02.341.467/0001-20
                LEITURA ANTERIOR 29/10/2025 LEITURA ATUAL 27/11/2025 PROXIMA LEITURA 27/12/2025
                CONSUMO 654 KWH A 0,887670 0,887670 580,53
                ADICIONAL BANDEIRA VERMELHA - 29,14
                ICMS (*) (*) (*)
                MES/ANO BANDEIRA TARIFARIA R$/KWH
                10/2025 VERMELHA PATAMAR I 0,04463
                11/2025 VERMELHA PATAMAR I 0,04463
                """, "ambar-am", "Âmbar Amazonas");
            var ambarDialog = new BillImportDialog(ambarParsed, new AppSettings(), true);
            Check("importacao: a tela de conferencia da Âmbar Amazonas mostra a tarifa base (0,8431, sem a bandeira embutida) e o consumo",
                ambarDialog.DistributorText.Text.Contains("Âmbar Amazonas") && ambarDialog.TariffBox.Text.Contains("0,8431")
                && ambarDialog.CombinedTariffText.Visibility == Visibility.Visible
                && ambarDialog.ConsumptionText.Text.Contains("654"));
            ambarDialog.Close();
            // A tela de conferência de uma RS-Municipal (Eletrocar) mostra a tarifa combinada.
            var eletrocarParsed = RsMunicipaisBillParser.Parse("""
                DANF3E - DOCUMENTO AUXILIAR DA NOTA FISCAL DE ENERGIA ELETRICA ELETRONICA
                CENTRAIS ELETRICAS DE CARAZINHO S/A
                CNPJ 88446034000155
                LEITURA ANTERIOR LEITURA ATUAL Nº DE DIAS PROXIMA LEITURA
                27/05/2025 26/06/2025 30 25/07/2025
                CONSUMO ENERGIA ELETRICA KWH KWH 2473 0,61157299 1.512,42 100,58 0,57090
                BANDEIRA TARIFARIA - AMARELA 330 0,02018182 6,66 0,44 0,01885
                BANDEIRA TARIFARIA VERMELHA PATAMAR 1. 2143 0,04780681 102,45 6,81 0,04463
                PIS/PASEP 1.621,53 0,95 15,40
                COFINS 1.621,53 5,70 92,43
                ICMS 0,00 0,00 0,00
                NO MES 06/2025 ESTA EM VIGOR A BANDEIRA TARIFARIA VERMELHA PATAMAR 1.
                """, "eletrocar", "Eletrocar");
            var eletrocarDialog = new BillImportDialog(eletrocarParsed, new AppSettings(), true);
            Check("importacao: a tela de conferencia da Eletrocar mostra a tarifa unica combinada e o consumo",
                eletrocarDialog.DistributorText.Text.Contains("Eletrocar") && eletrocarDialog.TariffBox.Text.Contains("0,5709")
                && eletrocarDialog.CombinedTariffText.Visibility == Visibility.Visible
                && eletrocarDialog.ConsumptionText.Text.Contains("2473"));
            eletrocarDialog.Close();
            // A tela de conferência da Piratininga mostra TUSD + TE separados (sem o aviso de combinada).
            var piratiningaParsed = CpflPiratiningaBillParser.Parse("""
                COMPANHIA PIRATININGA DE FORCA E LUZ
                CNPJ: 04.172.213/0001-51
                2002773589 09/01/2026 11/12/2025 29
                PROXIMA LEITURA 06/02/2026
                CONSUMO USO SISTEMA [KWH]-TUSD JAN/26 KWH 238,0000 0,39564000 0,50516807 120,23 120,23 18,00 21,64 0,79 3,64
                CONSUMO - TE JAN/26 KWH 238,0000 0,34405000 0,43928572 104,55 104,55 18,00 18,82 0,69 3,16
                ADICIONAL DE BANDEIRA AMARELA JAN/26 KWH 3,95 3,95 18,00 0,71 0,03 0,12
                PIS 187,56 0,80 1,51
                COFINS 187,56 3,69 6,92
                ICMS 228,73 18,00 41,17
                """);
            var piratiningaDialog = new BillImportDialog(piratiningaParsed, new AppSettings(), true);
            Check("importacao: a tela de conferencia da Piratininga mostra a tarifa (TUSD + TE) e o consumo, sem o aviso de tarifa combinada",
                piratiningaDialog.DistributorText.Text.Contains("Piratininga") && piratiningaDialog.TariffBox.Text.Contains("0,7397")
                && piratiningaDialog.CombinedTariffText.Visibility == Visibility.Collapsed
                && piratiningaDialog.ConsumptionText.Text.Contains("238"));
            piratiningaDialog.Close();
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
            var billPicker = new BillDistributorDialog(DistributorRegistry.Models);
            billPicker.DistributorBox.SelectedIndex = 0;
            Check("importacao: o seletor de distribuidora oferece a EDP e confirmar escolhe o modelo EDP",
                billPicker.TryConfirm(out _) && billPicker.SelectedModel?.Id == "edp-sp" && !billPicker.ChoseOther);
            billPicker.DistributorBox.SelectedIndex = 1;
            Check("importacao: o seletor oferece a Cemig e confirmar escolhe o modelo Cemig",
                billPicker.TryConfirm(out _) && billPicker.SelectedModel?.Id == "cemig" && !billPicker.ChoseOther);
            billPicker.DistributorBox.SelectedIndex = 2;
            var lightPicked = billPicker.TryConfirm(out _) && billPicker.SelectedModel?.Id == "light" && !billPicker.ChoseOther;
            billPicker.DistributorBox.SelectedIndex = 3;
            var enelPicked = billPicker.TryConfirm(out _) && billPicker.SelectedModel?.Id == "enel" && !billPicker.ChoseOther;
            Check("importacao: o seletor oferece a Light e a Enel e confirmar escolhe cada modelo",
                lightPicked && enelPicked);
            billPicker.DistributorBox.SelectedIndex = 4;
            var coelbaPicked = billPicker.TryConfirm(out _) && billPicker.SelectedModel?.Id == "neoenergia-coelba" && !billPicker.ChoseOther;
            billPicker.DistributorBox.SelectedIndex = 5;
            var pePicked = billPicker.TryConfirm(out _) && billPicker.SelectedModel?.Id == "neoenergia-pe" && !billPicker.ChoseOther;
            Check("importacao: o seletor oferece a Neoenergia Coelba e a Pernambuco e confirmar escolhe cada modelo",
                coelbaPicked && pePicked);
            billPicker.DistributorBox.SelectedIndex = 6;
            var copelPicked = billPicker.TryConfirm(out _) && billPicker.SelectedModel?.Id == "copel" && !billPicker.ChoseOther;
            billPicker.DistributorBox.SelectedIndex = 7;
            var cpflPicked = billPicker.TryConfirm(out _) && billPicker.SelectedModel?.Id == "cpfl-paulista" && !billPicker.ChoseOther;
            billPicker.DistributorBox.SelectedIndex = 8;
            var celescPicked = billPicker.TryConfirm(out _) && billPicker.SelectedModel?.Id == "celesc" && !billPicker.ChoseOther;
            Check("importacao: o seletor oferece a Copel, a CPFL Paulista e a Celesc e confirmar escolhe cada modelo",
                copelPicked && cpflPicked && celescPicked);
            billPicker.DistributorBox.SelectedIndex = 9;
            var rgePicked = billPicker.TryConfirm(out _) && billPicker.SelectedModel?.Id == "rge" && !billPicker.ChoseOther;
            billPicker.DistributorBox.SelectedIndex = 10;
            var elektroPicked = billPicker.TryConfirm(out _) && billPicker.SelectedModel?.Id == "neoenergia-elektro" && !billPicker.ChoseOther;
            billPicker.DistributorBox.SelectedIndex = 11;
            var eqPaPicked = billPicker.TryConfirm(out _) && billPicker.SelectedModel?.Id == "equatorial-pa" && !billPicker.ChoseOther;
            billPicker.DistributorBox.SelectedIndex = 12;
            var eqMaPicked = billPicker.TryConfirm(out _) && billPicker.SelectedModel?.Id == "equatorial-ma" && !billPicker.ChoseOther;
            billPicker.DistributorBox.SelectedIndex = 13;
            var eqGoPicked = billPicker.TryConfirm(out _) && billPicker.SelectedModel?.Id == "equatorial-go" && !billPicker.ChoseOther;
            Check("importacao: o seletor oferece a RGE, a Elektro e as tres Equatorial e confirmar escolhe cada modelo",
                rgePicked && elektroPicked && eqPaPicked && eqMaPicked && eqGoPicked);
            // O seletor oferece as 40 distribuidoras (as 26 depois das 14 primeiras, da Piratininga
            // à Energisa Acre) e mais "Outra distribuidora": 41 itens no total.
            var allIds = new[] { "cpfl-piratininga", "energisa-mt", "energisa-pb", "energisa-ms", "edp-es",
                "neoenergia-cosern", "neoenergia-brasilia", "equatorial-pi", "equatorial-al", "equatorial-ap",
                "cpfl-santa-cruz", "ambar-am", "ambar-rr", "sulgipe", "elfsm", "cocel", "eletrocar", "hidropan",
                "muxenergia", "nova-palma", "energisa-se", "energisa-sul-sudeste", "energisa-to", "energisa-ro",
                "energisa-minas-rio", "energisa-ac" };
            var allPicked = billPicker.DistributorBox.Items.Count == 41;
            for (var i = 14; i < 40 && allPicked; i++)
            {
                billPicker.DistributorBox.SelectedIndex = i;
                allPicked = billPicker.TryConfirm(out _) && billPicker.SelectedModel?.Id == allIds[i - 14] && !billPicker.ChoseOther;
            }
            Check("importacao: o seletor oferece as 40 distribuidoras (da Piratininga a Energisa Acre) e confirmar escolhe cada modelo",
                allPicked);
            billPicker.DistributorBox.SelectedIndex = 40;
            Check("importacao: escolher outra distribuidora avisa que ainda nao e suportada, sem interpretar",
                billPicker.TryConfirm(out _) && billPicker.ChoseOther && billPicker.SelectedModel is null);
            billPicker.Close();

            // ----- janela de boas-vindas (primeira instalacao): 4 passos, um por tela -----
            Check("boas-vindas: na primeira abertura (banco novo, sem tarifa nem ciclo) a janela deve aparecer",
                WelcomeWindow.ShouldShowWelcome(new AppSettings()));
            Check("boas-vindas: com tarifa e ciclo ja salvos, nao aparece",
                !WelcomeWindow.ShouldShowWelcome(new AppSettings
                {
                    TariffRsKwh = 0.7867, IcmsPercent = 18, PisCofinsPercent = 5.95,
                    LastReadingDate = new DateTime(2026, 11, 20), NextReadingDate = new DateTime(2026, 12, 17)
                }));
            Check("boas-vindas: com o visto marcado, nao aparece mesmo sem tarifa",
                !WelcomeWindow.ShouldShowWelcome(new AppSettings { WelcomeSeen = true }));
            Check("boas-vindas: banco antigo com so a tarifa salva tambem nao aparece (qualquer configuracao de tarifa ou ciclo vale como visto)",
                !WelcomeWindow.ShouldShowWelcome(new AppSettings { TariffRsKwh = 0.5 }));
            Check("boas-vindas: o botao Primeiros passos esta no painel da engrenagem",
                WelcomeButton.IsDescendantOf(SettingsPanel));

            var welcome = new WelcomeWindow(new AppSettings());
            Check("boas-vindas: cabe em 1366x768 (altura maxima 680 px, com rolagem)",
                welcome.Width == 560 && welcome.MaxHeight == 680 && welcome.WelcomeScroll.VerticalScrollBarVisibility == ScrollBarVisibility.Auto);
            Check("importacao: o passo 3 da janela de boas-vindas tem o botao Importar da conta (PDF)",
                welcome.ImportBillButton is not null);
            // Datas vencidas (relativas a hoje, para o teste nunca ficar velho): conta de 58 dias atras
            // com proxima leitura ha 28 dias — o passo 4 mostra a vencida como atual e a proxima estimada.
            var staleToday = DateTime.Today;
            var welcomeStale = new WelcomeWindow(new AppSettings
            {
                LastReadingDate = staleToday.AddDays(-58), NextReadingDate = staleToday.AddDays(-28)
            });
            Check("boas-vindas: passo 4 mostra o ciclo avancado quando a proxima leitura ja passou (vencida vira atual, proxima estimada com 30 dias)",
                welcomeStale.LastBox.Text == staleToday.AddDays(-28).ToString("dd/MM/yyyy", Pt)
                && welcomeStale.NextBox.Text == staleToday.AddDays(2).ToString("dd/MM/yyyy", Pt)
                && welcomeStale.NextHint.Text.Contains("estimativa"),
                welcomeStale.LastBox.Text + " / " + welcomeStale.NextBox.Text);
            // Os rotulos dos RadioButton nao herdavam a cor do tema: o estilo padrao do WPF pinta o texto
            // com a cor do sistema (preto), ilegivel no modo escuro. O Foreground explicito resolve.
            var themeFg = Application.Current.Resources["TextPrimary"] is SolidColorBrush { Color: var fg } ? fg : Colors.Transparent;
            Check("boas-vindas: os rotulos das opcoes usam a cor do tema (nunca preto no modo escuro)",
                new[] { welcome.PlugRadio, welcome.EstimatedRadio, welcome.AutoRadio, welcome.DesktopRadio, welcome.NotebookRadio }
                    .All(r => r.Foreground is SolidColorBrush { Color: var c } && c == themeFg));
            Check("boas-vindas: o passo 1 avisa que a estimativa e aproximada",
                welcome.EstimatedWarningText.Text.Contains("aproximad"));
            Check("boas-vindas: o passo 1 avisa que, com uma tomada so medindo o PC, o programa pergunta sobre o monitor",
                welcome.MonitorNoteText.Text.Contains("monitor") && welcome.MonitorNoteText.Text.Contains("estimado"),
                welcome.MonitorNoteText.Text);
            var welcomeNotebook = new WelcomeWindow(new AppSettings(), notebookMode: true);
            Check("boas-vindas: no modo Notebook o passo 1 diz que a tela ja entra na estimativa e nao ha pergunta sobre o monitor",
                welcomeNotebook.MonitorNoteText.Text.Contains("tela") && welcomeNotebook.MonitorNoteText.Text.Contains("não pergunta"),
                welcomeNotebook.MonitorNoteText.Text);
            welcomeNotebook.Close(); // a janela nunca foi aberta, mas existe: fecha para nao segurar o programa aberto
            var navOk = welcome.Step == 1 && welcome.TryNext(out _) && welcome.Step == 2
                && welcome.TryNext(out _) && welcome.Step == 3
                && welcome.TryBack() && welcome.Step == 2
                && welcome.TryNext(out _) && welcome.Step == 3;
            Check("boas-vindas: Avancar e Voltar andam entre os 4 passos (1-2-3-2-3)", navOk, "passo " + welcome.Step);
            welcome.TariffBox.Text = "abc";
            var badTariff = !welcome.TryNext(out var tariffError) && welcome.Step == 3 && tariffError.Length > 0;
            Check("boas-vindas: passo 3 recusa tarifa invalida e nao avanca", badTariff, tariffError);
            welcome.TariffBox.Text = "0,7867";
            welcome.IcmsBox.Text = "18";
            welcome.PisBox.Text = "5,95";
            welcome.FlagBox.SelectedIndex = 1; // Verde
            var toStep4 = welcome.TryNext(out _) && welcome.Step == 4;
            welcome.LastBox.Text = "17/12/2026";
            welcome.NextBox.Text = "20/11/2026";
            var badDates = !welcome.TryFinish(out var dateError) && welcome.Step == 4 && dateError.Length > 0;
            Check("boas-vindas: passo 4 recusa datas invertidas e nao conclui", badDates, dateError);
            welcome.LastBox.Text = "20/11/2026";
            welcome.NextBox.Text = "17/12/2026";
            var finished = toStep4 && welcome.TryFinish(out _) && welcome.Outcome == "finished"
                && welcome.Result.WelcomeSeen && Math.Abs(welcome.Result.TariffRsKwh - 0.7867) < 0.0001
                && Math.Abs(welcome.Result.IcmsPercent - 18) < 0.001 && Math.Abs(welcome.Result.PisCofinsPercent - 5.95) < 0.001
                && welcome.Result.ActiveFlag == "green" && welcome.Result.DeviceMode == "auto"
                && welcome.Result.LastReadingDate == new DateTime(2026, 11, 20) && welcome.Result.NextReadingDate == new DateTime(2026, 12, 17)
                && !welcome.OpenPlugDialog;
            Check("boas-vindas: Concluir salva as escolhas (tarifa, ICMS, PIS/COFINS, bandeira verde, modo auto, ciclo) e marca visto",
                finished, welcome.Result.EffectiveRateRsKwh.ToString("0.0000", Pt));
            welcome.Close(); // a janela nunca foi aberta, mas existe: fecha para nao segurar o programa aberto

            var skipped = new WelcomeWindow(new AppSettings());
            skipped.TryNext(out _); // passo 2
            skipped.NotebookRadio.IsChecked = true;
            skipped.Skip();
            Check("boas-vindas: Pular marca visto e salva o parcial (modo Notebook escolhido no passo 2)",
                skipped.Outcome == "skipped" && skipped.Result.WelcomeSeen && skipped.Result.NormalizedDeviceMode == "notebook"
                && skipped.Result.TariffRsKwh == 0 && skipped.Result.LastReadingDate is null);
            skipped.Close(); // a janela nunca foi aberta, mas existe: fecha para nao segurar o programa aberto

            var closed = new WelcomeWindow(new AppSettings());
            closed.TreatCloseAsSkip(); // o fechar no X chama este mesmo caminho (Closing)
            Check("boas-vindas: fechar no X sem concluir marca visto e nao reabre",
                closed.Outcome == "skipped" && closed.Result.WelcomeSeen && !WelcomeWindow.ShouldShowWelcome(closed.Result));
            closed.Close(); // a janela nunca foi aberta, mas existe: fecha para nao segurar o programa aberto

            var withPlug = new WelcomeWindow(new AppSettings());
            withPlug.PlugRadio.IsChecked = true;
            withPlug.TryNext(out _);
            withPlug.TryNext(out _);
            withPlug.TryNext(out _); // passos 2, 3 (vazio: mantem) e 4
            var plugFinished = withPlug.Step == 4 && withPlug.TryFinish(out _) && withPlug.OpenPlugDialog;
            Check("boas-vindas: com tomada inteligente escolhida, Concluir pede para abrir a janela Tomadas",
                plugFinished, "passo " + withPlug.Step);
            withPlug.Close(); // a janela nunca foi aberta, mas existe: fecha para nao segurar o programa aberto

            var welcomeRepo = new SqlitePowerRepository(Path.Combine(Path.GetTempPath(), "pm-boasvindas-" + Guid.NewGuid().ToString("N")[..8] + ".db"));
            await welcomeRepo.InitializeAsync();
            await welcomeRepo.SaveAsync(welcome.Result);
            var welcomeLoaded = await welcomeRepo.LoadAsync();
            Check("boas-vindas: o visto, a tarifa e o ciclo sobrevivem a gravar e ler o banco",
                welcomeLoaded.WelcomeSeen && Math.Abs(welcomeLoaded.TariffRsKwh - 0.7867) < 0.0001
                && welcomeLoaded.LastReadingDate == new DateTime(2026, 11, 20) && welcomeLoaded.NextReadingDate == new DateTime(2026, 12, 17));

            // ----- tour guiado (primeira abertura, depois da janela de boas-vindas): destaque + balão -----
            Check("tour guiado: na primeira abertura (banco novo, sem tarifa nem ciclo) o tour deve aparecer",
                GuidedTour.ShouldShowTour(new AppSettings()));
            Check("tour guiado: com o visto marcado, nao aparece mesmo sem tarifa",
                !GuidedTour.ShouldShowTour(new AppSettings { TourSeen = true }));
            Check("tour guiado: com tarifa e ciclo ja salvos, nao aparece",
                !GuidedTour.ShouldShowTour(new AppSettings
                {
                    TariffRsKwh = 0.7867, IcmsPercent = 18, PisCofinsPercent = 5.95,
                    LastReadingDate = new DateTime(2026, 11, 20), NextReadingDate = new DateTime(2026, 12, 17)
                }));
            Check("tour guiado: nao abre sozinho no modo --smoke", _tour is null);
            Check("tour guiado: o botao Ver o tour de novo esta no painel da engrenagem",
                TourButton.IsDescendantOf(SettingsPanel));

            // o destaque fica sobre o elemento, com uma folga de poucos px em cada lado
            // Mesma referência do código do tour: a janela (o TourOverlay é irmão do conteúdo, não ancestral).
            Rect TourBox(FrameworkElement el) => el.TransformToAncestor(this).TransformBounds(new Rect(el.RenderSize));
            bool HighlightOn(FrameworkElement target)
            {
                var hl = TourBox(TourHighlight);
                var box = TourBox(target);
                return hl.Left <= box.Left + 1 && hl.Top <= box.Top + 1 && hl.Right >= box.Right - 1 && hl.Bottom >= box.Bottom - 1
                    && hl.Width <= box.Width + 16 && hl.Height <= box.Height + 16;
            }

            // Avançar no tour: no passo do monitor, sem opção marcada, marca "estimado" (com a sugestão
            // de 20 W) só para o Avançar não ser recusado — sem salvar nada (a escolha em si é testada
            // nos checks do passo do monitor). Nos outros passos, é só o Avançar normal.
            void TourNext()
            {
                if (_tour?.CurrentStep?.Id == "monitor" && TourMonitorSelectedChoice is null)
                {
                    _syncingTourMonitor = true;
                    try { TourMonitorEstimatedRadio.IsChecked = true; }
                    finally { _syncingTourMonitor = false; }
                }
                OnTourNextClick(this, new RoutedEventArgs());
            }

            // 13.14 Corrigido: no Notebook o passo do monitor não existe — 5 passos sem tomada (6 no Desktop).
            var tourTotalSemTomada = _notebookMode ? 5 : 6;
            StartTour();
            var tourStep1 = _tour is { IsActive: true } && _tour.Step == 1 && _tour.TotalSteps == tourTotalSemTomada
                && _tour.CurrentStep?.Id == "now" && TourOverlay.Visibility == Visibility.Visible
                && TourCounterText.Text == "Passo 1 de " + tourTotalSemTomada && HighlightOn(general.NowCardElement);
            Check("tour guiado: StartTour mostra o overlay e o passo 1 destaca o Agora",
                tourStep1, _tour is null ? "sem tour" : "passo " + _tour.Step + " de " + _tour.TotalSteps + ", " + (_tour.CurrentStep?.Id ?? "?"));
            OnTourNextClick(this, new RoutedEventArgs());
            var tourStep2 = _tour is { IsActive: true } && _tour.Step == 2 && _tour.CurrentStep?.Id == "summary"
                && TourCounterText.Text == "Passo 2 de " + tourTotalSemTomada && HighlightOn(general.SummaryCardsElement);
            OnTourBackClick(this, new RoutedEventArgs());
            var tourBackOk = _tour is { IsActive: true } && _tour.Step == 1 && _tour.CurrentStep?.Id == "now"
                && HighlightOn(general.NowCardElement);
            Check("tour guiado: Avancar vai para o passo 2 (Hoje/Mes) e Voltar volta para o passo 1",
                tourStep2 && tourBackOk, "passo " + (_tour?.Step.ToString() ?? "?"));
            OnTourSkipClick(this, new RoutedEventArgs());
            Check("tour guiado: Pular marca visto e esconde o overlay",
                _tour is { IsActive: false, Outcome: "skipped" } && TourOverlay.Visibility == Visibility.Collapsed && _settings.TourSeen);

            // ----- passo do monitor no tour (13.11): escolher as 3 opções dentro do próprio tour -----
            // Sem tomadas: agora são 6 passos (now, summary, flags, history, monitor, gear) — o passo do
            // monitor aparece mesmo sem nenhuma tomada, que é o caso de quem mede o PC por estimativa.
            // 13.14 Corrigido: no Notebook não há passo do monitor — a tela embutida já entra na estimativa.
            if (_notebookMode)
            {
                StartTour();
                Check("tour guiado: no modo Notebook o passo do monitor nao aparece (5 passos sem tomadas)",
                    _tour is { IsActive: true } && _tour.TotalSteps == 5
                    && _tour.VisibleSteps.All(s => s.Id != "monitor") && TourMonitorPanel.Visibility == Visibility.Collapsed,
                    _tour is null ? "sem tour" : _tour.TotalSteps + " passos: " + string.Join(",", _tour.VisibleSteps.Select(s => s.Id)));
                Check("tour guiado: no modo Notebook os passos sao Agora, Hoje/Mes, Bandeira, Historico e Configuracoes",
                    _tour is { IsActive: true } && _tour.VisibleSteps.Select(s => s.Id).SequenceEqual(new[] { "now", "summary", "flags", "history", "gear" }),
                    _tour is null ? "sem tour" : string.Join(",", _tour.VisibleSteps.Select(s => s.Id)));
                OnTourSkipClick(this, new RoutedEventArgs());
            }
            else
            {
                StartTour();
                while (_tour is { IsActive: true } && _tour.CurrentStep?.Id != "monitor") OnTourNextClick(this, new RoutedEventArgs());
                var monitorGeneral = _views[GeneralId];
                Check("tour guiado: o passo do monitor aparece mesmo sem tomadas e destaca o Agora",
                    _tour is { IsActive: true } && _tour.CurrentStep?.Id == "monitor" && HighlightOn(monitorGeneral.NowCardElement),
                    _tour is null ? "sem tour" : "passo " + _tour.Step + " de " + _tour.TotalSteps + ", " + (_tour.CurrentStep?.Id ?? "?"));
                Check("tour guiado: o passo do monitor mostra as 3 opcoes, o aviso de onde ver o consumo e o campo de watts escondido",
                    TourMonitorPanel.Visibility == Visibility.Visible
                    && TourMonitorPlugRadio.Content as string == "Está na tomada (medido)"
                    && TourMonitorEstimatedRadio.Content as string == "Não está — informar o consumo (estimado)"
                    && TourMonitorNoneRadio.Content as string == "Não medir o monitor"
                    && TourMonitorWattsPanel.Visibility == Visibility.Collapsed
                    && TourMonitorNoticeText.Text.Contains("etiqueta") && TourMonitorNoticeText.Text.Contains("típico"),
                    "painel=" + TourMonitorPanel.Visibility + " watts=" + TourMonitorWattsPanel.Visibility);
                OnTourNextClick(this, new RoutedEventArgs());
                Check("tour guiado: no passo do monitor, Avancar sem escolher nada e recusado (fica no passo)",
                    _tour is { IsActive: true } && _tour.CurrentStep?.Id == "monitor" && TourMonitorErrorBox.Visibility == Visibility.Visible,
                    _tour is null ? "sem tour" : "passo " + (_tour.CurrentStep?.Id ?? "?") + ", erro=" + TourMonitorErrorBox.Visibility);
                TourMonitorEstimatedRadio.IsChecked = true;
                Check("tour guiado: no passo do monitor, escolher 'estimado' mostra o campo de watts com a sugestão de 20 W",
                    TourMonitorWattsPanel.Visibility == Visibility.Visible && TourMonitorWattsBox.Text == "20",
                    "watts=" + TourMonitorWattsBox.Text);
                TourMonitorWattsBox.Text = "19,7";
                var monitorSavedAt = DateTime.Now;
                while (_settings.EstimatedMonitorWatts != 19.7 && (DateTime.Now - monitorSavedAt).TotalSeconds < 5) await Task.Delay(100);
                Check("tour guiado: no passo do monitor, estimado com 19,7 W salva a escolha e os watts",
                    _settings.MonitorChoice == EstimatedMonitor.ChoiceEstimated && _settings.EstimatedMonitorWatts == 19.7,
                    "escolha=" + (_settings.MonitorChoice ?? "?") + " watts=" + (_settings.EstimatedMonitorWatts?.ToString() ?? "?"));
                TourMonitorWattsBox.Text = "200";
                OnTourNextClick(this, new RoutedEventArgs());
                Check("tour guiado: no passo do monitor, watts fora da faixa (200) e recusado (fica no passo)",
                    _tour is { IsActive: true } && _tour.CurrentStep?.Id == "monitor" && TourMonitorErrorBox.Visibility == Visibility.Visible
                    && _settings.EstimatedMonitorWatts == 19.7,
                    "watts guardados=" + (_settings.EstimatedMonitorWatts?.ToString() ?? "?"));
                TourMonitorPlugRadio.IsChecked = true;
                var monitorPlugAt = DateTime.Now;
                while (_settings.MonitorChoice != EstimatedMonitor.ChoicePlug && (DateTime.Now - monitorPlugAt).TotalSeconds < 5) await Task.Delay(100);
                Check("tour guiado: no passo do monitor, 'na tomada' salva a escolha sem watts",
                    _settings.MonitorChoice == EstimatedMonitor.ChoicePlug && _settings.EstimatedMonitorWatts is null,
                    "escolha=" + (_settings.MonitorChoice ?? "?"));
                TourMonitorNoneRadio.IsChecked = true;
                var monitorNoneAt = DateTime.Now;
                while (_settings.MonitorChoice != EstimatedMonitor.ChoiceNone && (DateTime.Now - monitorNoneAt).TotalSeconds < 5) await Task.Delay(100);
                Check("tour guiado: no passo do monitor, 'nao medir' salva a escolha sem watts",
                    _settings.MonitorChoice == EstimatedMonitor.ChoiceNone && _settings.EstimatedMonitorWatts is null,
                    "escolha=" + (_settings.MonitorChoice ?? "?"));
                var monitorRepo = new SqlitePowerRepository(Path.Combine(Path.GetTempPath(), "pm-tour-monitor-" + Guid.NewGuid().ToString("N")[..8] + ".db"));
                await monitorRepo.InitializeAsync();
                await monitorRepo.SaveAsync(_settings);
                var monitorLoaded = await monitorRepo.LoadAsync();
                Check("tour guiado: a escolha do monitor feita no tour sobrevive a gravar e ler o banco",
                    monitorLoaded.MonitorChoice == EstimatedMonitor.ChoiceNone && monitorLoaded.EstimatedMonitorWatts is null,
                    "escolha=" + (monitorLoaded.MonitorChoice ?? "?"));
                OnTourSkipClick(this, new RoutedEventArgs());
                StartTour();
                while (_tour is { IsActive: true } && _tour.CurrentStep?.Id != "monitor") OnTourNextClick(this, new RoutedEventArgs());
                Check("tour guiado: com a escolha ja feita, reabrir o tour mostra a opcao marcada no passo do monitor",
                    _tour is { IsActive: true } && _tour.CurrentStep?.Id == "monitor" && TourMonitorNoneRadio.IsChecked == true,
                    _tour is null ? "sem tour" : "passo " + (_tour.CurrentStep?.Id ?? "?"));
                OnTourSkipClick(this, new RoutedEventArgs());
            }
            // deixa o estado como estava antes do bloco (sem escolha), para as seções seguintes
            _settings = _settings with { MonitorChoice = null, EstimatedMonitorWatts = null };
            await SaveSettingsAsync();

            StartTour();
            while (_tour is { IsActive: true } && _tour.Step < _tour.TotalSteps) TourNext();
            var tourLastOk = _tour is { IsActive: true } && _tour.Step == _tour.TotalSteps && _tour.CurrentStep?.Id == "gear"
                && TourFinishButton.Visibility == Visibility.Visible && TourNextButton.Visibility == Visibility.Collapsed
                && HighlightOn(SettingsButton);
            OnTourFinishClick(this, new RoutedEventArgs());
            Check("tour guiado: no ultimo passo aparece Concluir (sem Avancar) sobre a engrenagem, e Concluir marca visto e esconde o overlay",
                tourLastOk && _tour is { IsActive: false, Outcome: "finished" } && TourOverlay.Visibility == Visibility.Collapsed && _settings.TourSeen,
                _tour is null ? "sem tour" : "passo " + _tour.Step + " de " + _tour.TotalSteps + ", " + (_tour.CurrentStep?.Id ?? "?"));

            StartTour();
            var tourNoPlugOk = _tour is { IsActive: true } && _tour.TotalSteps == tourTotalSemTomada
                && _tour.VisibleSteps.All(s => s.Id != "chips") && _tour.VisibleSteps.Any(s => s.Id == "monitor") == !_notebookMode;
            Check("tour guiado: sem tomadas o passo da linha de tomadas e pulado; o do monitor aparece so no Desktop",
                tourNoPlugOk, _tour is null ? "sem tour" : _tour.TotalSteps + " passos: " + string.Join(",", _tour.VisibleSteps.Select(s => s.Id)));
            OnTourSkipClick(this, new RoutedEventArgs());

            // com uma tomada de mentira (mesmo padrao dos testes de tomadas): o passo da linha aparece
            using (var tourShelly = new FakeShellyServer(80.0))
            {
                var tourPlug = PlugConfig.Create("Computador", "shelly", tourShelly.Host);
                _settings = _settings with { Plugs = new[] { tourPlug } };
                await SaveSettingsAsync();
                RebuildTabs();
                StartTour();
                while (_tour is { IsActive: true } && _tour.CurrentStep?.Id != "chips") OnTourNextClick(this, new RoutedEventArgs());
                var tourChipOk = _tour is { IsActive: true } && _tour.TotalSteps == (_notebookMode ? 6 : 7) && _tour.Step == 5
                    && _tour.CurrentStep?.Id == "chips" && _chipHost is not null && HighlightOn(_chipHost);
                Check("tour guiado: com uma tomada o passo da linha aparece (6 passos no Notebook, 7 no Desktop) e o destaque fica nela",
                    tourChipOk, _tour is null ? "sem tour" : "passo " + _tour.Step + " de " + _tour.TotalSteps + ", " + (_tour.CurrentStep?.Id ?? "?"));
                var tourChipsBody = _tour?.CurrentStep?.Body;
                Check("tour guiado: o passo da linha de tomadas explica a pergunta do monitor no Desktop e nao promete nada no Notebook",
                    _notebookMode
                        ? tourChipsBody?.Contains("monitor") == false
                        : tourChipsBody?.Contains("monitor") == true && tourChipsBody.Contains("estimado")
                        && tourChipsBody.Contains("etiqueta"),
                    tourChipsBody ?? "");
                // 13.14 Corrigido: no Notebook, cadastrar uma tomada medindo o PC não pergunta sobre o monitor.
                // Força o modo só para provar o pulo (no notebook de verdade já vale; no desktop volta ao normal).
                var savedNotebookMode = _notebookMode;
                _notebookMode = true;
                try { await MaybeAskEstimatedMonitorAsync(); }
                finally { _notebookMode = savedNotebookMode; }
                Check("monitor estimado: no modo Notebook, com uma tomada medindo o PC o programa nao pergunta sobre o monitor",
                    EstimatedMonitor.ShouldPrompt(_settings) && _settings.MonitorChoice is null && _settings.EstimatedMonitorWatts is null,
                    "perguntaria=" + EstimatedMonitor.ShouldPrompt(_settings) + " escolha=" + (_settings.MonitorChoice ?? "?"));
                OnTourSkipClick(this, new RoutedEventArgs());
                _settings = _settings with { Plugs = Array.Empty<PlugConfig>() };
                await SaveSettingsAsync();
                RebuildTabs();
                var tourBarBack = DateTime.Now;
                while (!SourceBarTitles().SequenceEqual(new[] { "Geral", "Estimado" }) && (DateTime.Now - tourBarBack).TotalSeconds < 15)
                    await Task.Delay(500);
            }

            // o cartao fica dentro da janela em 1366x768, em todos os passos
            var tourSavedWidth = Width;
            var tourSavedHeight = Height;
            Width = 1366;
            Height = 768;
            UpdateLayout();
            await Task.Delay(300);
            UpdateLayout();
            StartTour();
            bool CardInside()
            {
                var card = TourBox(TourCard);
                return card.Left >= 0 && card.Top >= 0 && card.Right <= TourOverlay.ActualWidth + 1 && card.Bottom <= TourOverlay.ActualHeight + 1;
            }
            var cardInsideAll = true;
            var cardFailStep = "";
            while (_tour is { IsActive: true })
            {
                UpdateLayout();
                if (!CardInside())
                {
                    cardInsideAll = false;
                    cardFailStep = "passo " + _tour.Step + " (" + (_tour.CurrentStep?.Id ?? "?") + ")";
                    break;
                }
                if (_tour.Step >= _tour.TotalSteps) break;
                // no passo do monitor, mede o cartão também com o campo de watts aberto (é o estado mais alto)
                // — com a trava _syncingTourMonitor, como no TourNext(): sem ela, o Checked do rádio
                // salvaria "estimado 20 W" de verdade e contaminaria as seções seguintes do painel
                // (foi o que quebrou 3 checks na 13.11: Geral 193,4 W em vez de 173,4 W).
                if (_tour.CurrentStep?.Id == "monitor" && TourMonitorSelectedChoice is null)
                {
                    _syncingTourMonitor = true;
                    try { TourMonitorEstimatedRadio.IsChecked = true; }
                    finally { _syncingTourMonitor = false; }
                    UpdateLayout();
                    if (!CardInside())
                    {
                        cardInsideAll = false;
                        cardFailStep = "passo " + _tour.Step + " (monitor, watts aberto)";
                        break;
                    }
                }
                TourNext();
            }
            OnTourSkipClick(this, new RoutedEventArgs());
            Width = tourSavedWidth;
            Height = tourSavedHeight;
            UpdateLayout();
            await Task.Delay(300);
            UpdateLayout();
            Check("tour guiado: o cartao fica dentro dos limites da janela em 1366x768",
                cardInsideAll, cardFailStep);

            // Esc com o tour aberto é pular: marca visto e esconde o overlay
            StartTour();
            var tourSource = PresentationSource.FromVisual(this);
            if (tourSource is not null)
                RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, tourSource, 0, Key.Escape) { RoutedEvent = UIElement.PreviewKeyDownEvent });
            await Task.Delay(300);
            Check("tour guiado: Esc marca visto e esconde o overlay",
                _tour is { IsActive: false, Outcome: "skipped" } && TourOverlay.Visibility == Visibility.Collapsed && _settings.TourSeen,
                tourSource is null ? "sem fonte de apresentacao" : "passo " + (_tour?.Step.ToString() ?? "?"));

            var tourRepo = new SqlitePowerRepository(Path.Combine(Path.GetTempPath(), "pm-tour-" + Guid.NewGuid().ToString("N")[..8] + ".db"));
            await tourRepo.InitializeAsync();
            await tourRepo.SaveAsync(new AppSettings { TourSeen = true });
            var tourLoaded = await tourRepo.LoadAsync();
            Check("tour guiado: o visto sobrevive a gravar e ler o banco", tourLoaded.TourSeen);

            // ----- lembrete de fim de ciclo (importar a conta nova) -----
            // Proxima leitura ha 35 dias: o ultimo ciclo fechado terminou ha 5 dias (avanca de 30 em 30)
            // e e essa data que o aviso mostra — nao a proxima leitura guardada.
            var billSavedSettings = _settings;
            _settings = _settings with { NextReadingDate = DateTime.Today.AddDays(-35) };
            UpdateBillBanner();
            var billShown = BillBanner.Visibility == Visibility.Visible && BillBannerText.Text.Contains("Importe a conta nova")
                && BillBannerText.Text.Contains(DateTime.Today.AddDays(-5).ToString("dd/MM/yyyy", Pt));
            _settings = _settings with { BillReminderDismissedFor = DateTime.Today.AddDays(-5).Date };
            UpdateBillBanner();
            var billDismissed = BillBanner.Visibility != Visibility.Visible;
            _settings = _settings with { NextReadingDate = DateTime.Today.AddDays(10), BillReminderDismissedFor = null };
            UpdateBillBanner();
            var billCurrent = BillBanner.Visibility != Visibility.Visible;
            _settings = billSavedSettings;
            UpdateBillBanner();
            Check("lembrete: ciclo vencido mostra o aviso pedindo a conta nova, dispensar esconde, ciclo em dia nao mostra",
                billShown && billDismissed && billCurrent);

            // ----- tema, barra de titulo e icone da janela -----
            ApplyTheme("light", false);
            var lightOk = Application.Current.Resources["BgCard"] is SolidColorBrush { Color: var c1 } && c1 == Colors.White;
            var barLight = TitleBarTheme.IsDark(this);
            var iconLight = _iconName;
            ApplyTheme("dark", false);
            var darkOk = Application.Current.Resources["BgCard"] is SolidColorBrush { Color: var c2 } && c2 == Color.FromRgb(0x26, 0x26, 0x24);
            var barDark = TitleBarTheme.IsDark(this);
            var iconDark = _iconName;
            Check("tema claro e escuro trocam as cores", lightOk && darkOk);
            ApplyTheme("light", false);
            var hybridLight = Application.Current.Resources["HybridBg"] is SolidColorBrush { Color: var hl } && hl == Color.FromRgb(0xEE, 0xED, 0xFE);
            ApplyTheme("dark", false);
            var hybridDark = Application.Current.Resources["HybridBg"] is SolidColorBrush { Color: var hd } && hd == Color.FromRgb(0x3C, 0x34, 0x89);
            Check("tema: o roxo do selo Hibrido existe no claro e no escuro", hybridLight && hybridDark);
            Check("barra de titulo acompanha o tema (escuro e claro)",
                (barDark is null && barLight is null) || (barDark == true && barLight == false), $"escuro={barDark} claro={barLight}");
            Check("icone da janela (barra de titulo) troca com o tema",
                iconLight == "Claro" && iconDark == "Escuro" && Icon is not null, $"claro={iconLight} escuro={iconDark} {AppLogo.LastError}".TrimEnd());

            // ----- janelas de tomada -----
            var emptyName = new PlugDialog(null, Array.Empty<string>(), "");
            var duplicate = new PlugDialog(null, new[] { "Monitor" }, "monitor");
            var emptyHost = new PlugDialog(null, Array.Empty<string>(), "Computador");
            var haDialog = new PlugDialog(PlugConfig.Create("Geladeira", "homeassistant", "http://192.168.1.10:8123", "abc", "sensor.x"), Array.Empty<string>(), "Geladeira");
            Check("janela da tomada recusa nome vazio", !emptyName.TryBuild(out _, out _));
            Check("janela da tomada recusa nome repetido", !duplicate.TryBuild(out _, out var dupError) && dupError.Contains("nome"));
            Check("janela da tomada recusa endereco vazio", !emptyHost.TryBuild(out _, out _));
            Check("janela da tomada aceita Home Assistant completo", haDialog.TryBuild(out var haBuilt, out _) && haBuilt.Type == "homeassistant" && haBuilt.Name == "Geladeira");
            var tapoPublicDialog = new PlugDialog(PlugConfig.Create("Tapo", "tapo", "8.8.8.8", "senha", "a@b.com"), Array.Empty<string>(), "Tapo");
            Check("13.26 janela da tomada recusa Tapo com IP publico (login so na rede de casa)",
                !tapoPublicDialog.TryBuild(out _, out var tapoPublicError) && tapoPublicError.Contains("rede de casa"), tapoPublicError);
            var tapoLegacyDialog = new PlugDialog(
                PlugConfig.Create("Tapo", "tapo", "192.168.1.50", "senha", "a@b.com", allowLegacyProtocol: true),
                Array.Empty<string>(), "Tapo");
            Check("13.26 janela da tomada preserva a permissao do protocolo antigo ao editar",
                tapoLegacyDialog.TryBuild(out var tapoLegacyBuilt, out _) && tapoLegacyBuilt.AllowLegacyProtocol
                && tapoLegacyBuilt.Host == "192.168.1.50");

            // ----- varias tomadas (tomadas de mentira locais) -----
            using (var shellyA = new FakeShellyServer(123.4))
            using (var shellyB = new FakeShellyServer(50.0))
            {
                var computer = PlugConfig.Create("Computador", "shelly", shellyA.Host);
                var monitor = PlugConfig.Create("Monitor", "shelly", shellyB.Host);
                _settings = _settings with { Plugs = new[] { computer, monitor } };
                await SaveSettingsAsync();
                RebuildTabs();

                var waitedFrom = DateTime.Now;
                while ((_lastOrigin != PowerOrigin.Measured || Math.Abs(_lastWatts - 173.4) > 0.6) && (DateTime.Now - waitedFrom).TotalSeconds < 25)
                    await Task.Delay(500);
                await RefreshAsync();

                Check("duas tomadas: o painel passa a mostrar valor medido (soma 173,4 W)",
                    _lastOrigin == PowerOrigin.Measured && Math.Abs(_lastWatts - 173.4) < 0.6 && BadgeText.Text == "Medido", $"{_lastWatts:0.0} W");
                Check("com tomadas: o aviso de valores estimados some", EstimateBanner.Visibility != Visibility.Visible);

                var titles = ViewTabs.Items.OfType<TabItem>().Select(t => t.Header?.ToString()).ToList();
                ViewTabs.ApplyTemplate();
                var headerGone = ViewTabs.Template.FindName("HeaderPanel", ViewTabs) is FrameworkElement { Visibility: Visibility.Collapsed };
                var barTitles2 = SourceBarTitles();
                Check("abas: a barra tem Geral e Medido (o Estimado some com o PC medido) e ha uma visao por tomada, com o nome escolhido (os cabecalhos das abas ficam escondidos)",
                    titles.SequenceEqual(new[] { "Geral", "Medido", "Computador", "Monitor" }) && barTitles2.SequenceEqual(new[] { "Geral", "Medido" }) && headerGone,
                    string.Join(" | ", titles) + " / barra: " + string.Join(" | ", barTitles2));
                Check("cada aba mostra a potencia da propria tomada",
                    _views[computer.Id].WattsTextValue == "123" && _views[monitor.Id].WattsTextValue == "50",
                    $"{_views[computer.Id].WattsTextValue} W e {_views[monitor.Id].WattsTextValue} W");
                Check("aba Geral mostra a soma das tomadas", _views[GeneralId].WattsTextValue == "173", _views[GeneralId].WattsTextValue);
                var chipTitles = _chipBar?.ChipTitles() ?? Array.Empty<string>();
                Check("linha de tomadas: Todas e uma por tomada, na ordem do cadastro, visivel no Geral",
                    chipTitles.SequenceEqual(new[] { "Todas", "Computador", "Monitor" }) && _chipHost is { Visibility: Visibility.Visible }, string.Join(" | ", chipTitles));
                var measuredShown = _views.TryGetValue(SourceViews.Measured, out var measuredTabView) ? measuredTabView.WattsTextValue : "(sem aba)";
                Check("aba Medido mostra a soma das tomadas (173 W)", measuredShown == "173", measuredShown);
                SelectSourceView(SourceViews.Measured);
                var badgeOnMeasured = BadgeText.Text;
                SelectSourceView(computer.Id);
                var badgeOnPlug = BadgeText.Text;
                var barOnPlug = SourceBarSelectedId();
                var plugContentShown = ReferenceEquals(ViewTabs.SelectedContent, _views[computer.Id]);
                var chipBar = _chipBar!;
                chipBar.SimulateClick(monitor.Id);
                var chipOnPlug = chipBar.SelectedChipId() == monitor.Id && SelectedViewId == monitor.Id && _chipHost is { Visibility: Visibility.Visible };
                chipBar.SimulateClick(SourceViews.Measured);
                var chipOnAll = chipBar.SelectedChipId() == SourceViews.Measured && SelectedViewId == SourceViews.Measured;
                SelectSourceView(GeneralId);
                var chipOnGeneral = chipBar.SelectedChipId() is null;
                Check("linha de tomadas: clicar numa tomada abre ela, clicar em Todas abre o Medido, e no Geral nenhum botao fica marcado",
                    chipOnPlug && chipOnAll && chipOnGeneral, $"tomada {chipOnPlug}, todas {chipOnAll}, geral {chipOnGeneral}");
                var backOnGeneral = SelectedViewId == GeneralId && SourceBarSelectedId() == GeneralId;
                Check("trocar de visao pela barra: Medido, uma tomada e de volta ao Geral (com a tomada aberta, a aba Medido fica marcada)",
                    badgeOnMeasured == "Medido" && badgeOnPlug == "Medido" && barOnPlug == SourceViews.Measured && plugContentShown && backOnGeneral,
                    $"selos {badgeOnMeasured}/{badgeOnPlug}, barra marcada {barOnPlug}");
                var detailComputer = _views[computer.Id].DetailTextValue;
                Check("tomada: o texto da tela principal nao mostra IP nem porta (so na dica ao passar o mouse)",
                    !System.Text.RegularExpressions.Regex.IsMatch(detailComputer, @"\d+\.\d+\.\d+\.\d+") && _views[computer.Id].DetailTip is string ipTip && ipTip.Contains(computer.Host, StringComparison.Ordinal),
                    "texto: " + detailComputer);

                await Task.Delay(5500); // o motor lê a cada 2 s: precisa de pelo menos duas leituras para ter tempo medido a gravar

                // ----- monitor estimado (13.8) -----
                var monitorFresh = new MonitorDialog(new AppSettings());
                Check("monitor estimado: a janela recusa sem nenhuma opção marcada",
                    !monitorFresh.TryBuild(out _, out _, out _));
                var monitorEstimated = new MonitorDialog(new AppSettings { EstimatedMonitorWatts = 19.7, MonitorChoice = "estimated" });
                Check("monitor estimado: estimado com 19,7 W aceita e devolve a escolha e os watts",
                    monitorEstimated.TryBuild(out var monChoice, out var monWatts, out _) && monChoice == "estimated" && monWatts == 19.7,
                    $"{monChoice} {monWatts}");
                var monitorTooBig = new MonitorDialog(new AppSettings { EstimatedMonitorWatts = 200, MonitorChoice = "estimated" });
                Check("monitor estimado: estimado com 200 W recusa (fora da faixa de 1 a 150 W)",
                    !monitorTooBig.TryBuild(out _, out _, out var monBigError) && monBigError.Contains("150"));
                var monitorPlug = new MonitorDialog(new AppSettings { MonitorChoice = "plug" });
                Check("monitor estimado: na tomada aceita e devolve a escolha sem watts",
                    monitorPlug.TryBuild(out var plugChoice, out var plugWatts, out _) && plugChoice == "plug" && plugWatts is null);
                var monitorNone = new MonitorDialog(new AppSettings { MonitorChoice = "none" });
                Check("monitor estimado: não medir aceita e devolve a escolha sem watts",
                    monitorNone.TryBuild(out var noneChoice, out var noneWatts, out _) && noneChoice == "none" && noneWatts is null);
                Check("monitor estimado: o aviso diz onde ver o consumo e que a etiqueta traz o máximo",
                    monitorFresh.NoticeTextValue.Contains("etiqueta") && monitorFresh.NoticeTextValue.Contains("típico") && monitorFresh.NoticeTextValue.Contains("19,7"));
                Check("monitor estimado: sem nada configurado, o campo já vem com a sugestão de 20 W",
                    monitorFresh.WattsTextValue == "20", monitorFresh.WattsTextValue);
                Check("monitor estimado: a engrenagem tem o botão Monitor estimado",
                    MonitorButton is not null && MonitorButton.Content?.ToString() == "Monitor estimado");

                // com as duas tomadas de mentira ainda ligadas (173,4 W medidos), liga o monitor estimado de 20 W
                _settings = _settings with { EstimatedMonitorWatts = 20, MonitorChoice = EstimatedMonitor.ChoiceEstimated };
                await SaveSettingsAsync();
                RebuildTabs();
                var waitedMon = DateTime.Now;
                while ((Math.Abs(_lastWatts - 193.4) > 0.6 || BadgeText.Text != "Híbrido") && (DateTime.Now - waitedMon).TotalSeconds < 25)
                    await Task.Delay(500);
                await RefreshAsync();
                Check("monitor estimado: com o PC medido, o Geral soma o monitor (173,4 + 20) e o selo vira Híbrido",
                    Math.Abs(_lastWatts - 193.4) < 0.6 && BadgeText.Text == "Híbrido" && _views[GeneralId].DetailTextValue.Contains("Monitor (estimado)"),
                    $"{_lastWatts:0.0} W, selo {BadgeText.Text}");
                // o selo do widget acompanha o selo do Geral (13.15 Corrigido3): PC medido + monitor estimado = Híbrido
                SetWidgetEnabled(true, false);
                await Task.Delay(1500);
                Check("widget: com o PC medido e o monitor estimado, o selo do widget é Híbrido com a cor do painel",
                    WidgetBadgeIs("Híbrido", "HybridBg", "HybridText"),
                    _widget is null ? "(sem widget)" : _widget.BadgeTextValue);
                var barTitlesMon = SourceBarTitles();
                var estimatedMonShown = _views.TryGetValue(SourceViews.Estimated, out var estimatedMonView) ? estimatedMonView.WattsTextValue : "(sem aba)";
                Check("monitor estimado: a aba Estimado aparece com o PC medido e mostra só o monitor (20 W)",
                    barTitlesMon.SequenceEqual(new[] { "Geral", "Estimado", "Medido" }) && estimatedMonShown == "20",
                    string.Join(" | ", barTitlesMon) + " / Estimado: " + estimatedMonShown);

                // desliga o monitor estimado para o resto do teste (a Etapa 4 espera o Geral em 173,4 W)
                _settings = _settings with { EstimatedMonitorWatts = null, MonitorChoice = null };
                await SaveSettingsAsync();
                RebuildTabs();
                var waitedMonOff = DateTime.Now;
                while ((Math.Abs(_lastWatts - 173.4) > 0.6 || BadgeText.Text != "Medido") && (DateTime.Now - waitedMonOff).TotalSeconds < 25)
                    await Task.Delay(500);
                Check("monitor estimado: sem ele, o Geral volta a soma das tomadas (173,4 W) e o selo volta a Medido",
                    Math.Abs(_lastWatts - 173.4) < 0.6 && BadgeText.Text == "Medido", $"{_lastWatts:0.0} W");
                // o mesmo widget, sem o monitor estimado, volta a Medido (o selo acompanha a mudança)
                var widgetMeasuredFrom = DateTime.Now;
                while (_widget?.BadgeTextValue != "Medido" && (DateTime.Now - widgetMeasuredFrom).TotalSeconds < 25)
                    await Task.Delay(500);
                Check("widget: sem o monitor estimado, o selo do widget volta a Medido com a cor do painel",
                    WidgetBadgeIs("Medido", "OkBg", "OkText"),
                    _widget is null ? "(sem widget)" : _widget.BadgeTextValue);

                // ----- 13.17: transparência só do fundo do widget (controle em Configurações, 0–100%, padrão 96%) -----
                // Corrigido2: antes a opacidade ia no cartão inteiro (Root.Opacity) e apagava o texto junto.
                // Agora só o fundo (BgCard) ganha o alfa; o cartão, os watts e o texto ficam sempre opacos.
                // Corrigido4: o piso de 20% virou 0% (fundo totalmente transparente) e o cartão perdeu a borda.
                Check("widget: opacidade padrão é 96%",
                    Math.Abs(new AppSettings().WidgetOpacity - 0.96) < 1e-9,
                    new AppSettings().WidgetOpacity.ToString());
                Check("widget: opacidade abaixo de 0% é limitada a 0%",
                    Math.Abs((new AppSettings() with { WidgetOpacity = -0.5 }).WidgetOpacityClamped - 0.0) < 1e-9,
                    (new AppSettings() with { WidgetOpacity = -0.5 }).WidgetOpacityClamped.ToString());
                Check("widget: opacidade acima de 100% é limitada a 100%",
                    Math.Abs((new AppSettings() with { WidgetOpacity = 1.5 }).WidgetOpacityClamped - 1.0) < 1e-9,
                    (new AppSettings() with { WidgetOpacity = 1.5 }).WidgetOpacityClamped.ToString());
                SetSettingsOpen(true);
                WidgetOpacitySlider.Value = 50;
                Check("widget: o controle de transparência aplica 50% só no fundo (alfa 128) e o cartão/texto ficam opacos",
                    WidgetOpacityLabel.Text == "50%" && _widget is not null && Math.Abs(_widget.WidgetOpacity - 0.5) < 1e-9
                        && _widget.WidgetBackgroundAlpha == 128 && Math.Abs(_widget.WidgetRootOpacity - 1.0) < 1e-9,
                    WidgetOpacityLabel.Text + " / alfa=" + (_widget?.WidgetBackgroundAlpha.ToString() ?? "?") + " / root=" + (_widget?.WidgetRootOpacity.ToString() ?? "?"));
                ApplyTheme("light", false);
                var bgLightOk = _widget is not null && _widget.WidgetBackgroundColor == Color.FromArgb(128, 255, 255, 255);
                ApplyTheme("dark", false);
                var bgDarkOk = _widget is not null && _widget.WidgetBackgroundColor == Color.FromArgb(128, 0x26, 0x26, 0x24);
                Check("widget: trocar o tema reaplica os 50% no fundo com a cor nova (claro e escuro)",
                    bgLightOk && bgDarkOk,
                    (_widget?.WidgetBackgroundColor.ToString() ?? "(sem widget)"));
                await SaveSettingsAsync();
                var savedOpacity = (await _repo.LoadAsync()).WidgetOpacity;
                Check("widget: a opacidade 50% fica gravada e volta ao carregar",
                    Math.Abs(savedOpacity - 0.5) < 1e-9, savedOpacity.ToString());
                WidgetOpacitySlider.Value = 96;
                Check("widget: voltar o controle para 96% deixa o fundo quase opaco de novo (alfa 245) e o texto opaco",
                    WidgetOpacityLabel.Text == "96%" && _widget is not null && Math.Abs(_widget.WidgetOpacity - 0.96) < 1e-9
                        && _widget.WidgetBackgroundAlpha == 245 && Math.Abs(_widget.WidgetRootOpacity - 1.0) < 1e-9,
                    WidgetOpacityLabel.Text + " / alfa=" + (_widget?.WidgetBackgroundAlpha.ToString() ?? "?"));
                WidgetOpacitySlider.Value = 0;
                Check("widget: o controle em 0% deixa o fundo totalmente transparente (alfa 0) e o texto opaco",
                    WidgetOpacityLabel.Text == "0%" && _widget is not null && Math.Abs(_widget.WidgetOpacity - 0.0) < 1e-9
                        && _widget.WidgetBackgroundAlpha == 0 && Math.Abs(_widget.WidgetRootOpacity - 1.0) < 1e-9,
                    WidgetOpacityLabel.Text + " / alfa=" + (_widget?.WidgetBackgroundAlpha.ToString() ?? "?") + " / root=" + (_widget?.WidgetRootOpacity.ToString() ?? "?"));
                Check("widget: o cartão não tem borda (Corrigido4)",
                    _widget is not null && _widget.WidgetBorderThickness == new Thickness(0),
                    _widget is null ? "(sem widget)" : _widget.WidgetBorderThickness.ToString());
                WidgetOpacitySlider.Value = 96;
                SetSettingsOpen(false);
                SetWidgetEnabled(false, false);

                // ----- Etapa 4: fixar, renomear, ocultar e mostrar de verdade (fica gravado no banco) -----
                await SetPlugPinnedAsync(monitor.Id, true);
                var afterPin = _chipBar!.ChipTitles();
                var savedPin = (await _repo.LoadAsync()).Plugs.FirstOrDefault(p => p.Id == monitor.Id)?.Pinned == true;
                Check("fixar: a tomada vai para o comeco da linha (depois de Todas) e fica gravada",
                    afterPin.SequenceEqual(new[] { "Todas", "Monitor", "Computador" }) && savedPin, string.Join(" | ", afterPin));

                await RenamePlugAsync(computer.Id, "  PC do escritorio  ");
                var afterRename = _chipBar.ChipTitles();
                var savedName = (await _repo.LoadAsync()).Plugs.FirstOrDefault(p => p.Id == computer.Id)?.Name == "PC do escritorio";
                var tabHeader = ViewTabs.Items.OfType<TabItem>().FirstOrDefault(tab => tab.Tag as string == computer.Id)?.Header?.ToString();
                Check("renomear: o novo nome aparece na linha e na visao da tomada, sem espacos sobrando, e fica gravado",
                    afterRename.Contains("PC do escritorio") && savedName && tabHeader == "PC do escritorio", string.Join(" | ", afterRename));

                SelectSourceView(monitor.Id);
                await SetPlugHiddenAsync(monitor.Id, true);
                await Task.Delay(2600); // uma leitura: o Geral continua somando as duas tomadas, mesmo com uma oculta
                var afterHide = _chipBar.ChipTitles();
                var moreAfterHide = _chipBar.MoreLabel;
                var generalAfterHide = _views[GeneralId].WattsTextValue;
                var fellBack = SelectedViewId == SourceViews.Measured;
                Check("ocultar: a tomada some da linha, aparece Ocultas (1), a visao que estava nela cai para o Medido e o Geral continua somando as duas (173 W)",
                    afterHide.SequenceEqual(new[] { "PC do escritorio" }) && moreAfterHide == "Ocultas (1)" && fellBack && generalAfterHide == "173",
                    $"{string.Join(" | ", afterHide)}; {moreAfterHide}; visao {SelectedViewId}; Geral {generalAfterHide} W");

                await SetPlugHiddenAsync(monitor.Id, false);
                var afterShow = _chipBar.ChipTitles();
                Check("mostrar de novo: a tomada volta para a linha, ainda fixada, e o botao Ocultas some",
                    afterShow.SequenceEqual(new[] { "Todas", "Monitor", "PC do escritorio" }) && _chipBar.MoreLabel == "", string.Join(" | ", afterShow));

                // ----- PC estimado + tomadas de outros aparelhos = híbrido -----
                _settings = _settings with { Plugs = new[] { computer with { Role = PlugRoles.Other }, monitor with { Role = PlugRoles.Other } } };
                await SaveSettingsAsync();
                RebuildTabs();
                SelectSourceView(GeneralId); // o teste anterior (ocultar) deixou a visao Medido aberta; o selo Hibrido e o do Geral
                var hybridFrom = DateTime.Now;
                while ((BadgeText.Text != "Híbrido" || _lastOrigin != PowerOrigin.Estimated) && (DateTime.Now - hybridFrom).TotalSeconds < 25)
                    await Task.Delay(500);
                await RefreshAsync();
                var hybridBar = SourceBarTitles();
                Check("PC estimado + tomadas de outros aparelhos: selo Hibrido e barra Geral, Estimado e Medido",
                    BadgeText.Text == "Híbrido" && hybridBar.SequenceEqual(new[] { "Geral", "Estimado", "Medido" }),
                    BadgeText.Text + " | " + string.Join(" | ", hybridBar));

                SelectSourceView(SourceViews.Estimated);
                var hybridBadgeEst = BadgeText.Text;
                var chipsOnEstimated = _chipHost is { Visibility: Visibility.Collapsed };
                SelectSourceView(SourceViews.Measured);
                var hybridBadgeMea = BadgeText.Text;
                var chipsOnMeasured = _chipHost is { Visibility: Visibility.Visible };
                SelectSourceView(monitor.Id);
                var hybridBadgePlug = BadgeText.Text;
                SelectSourceView(GeneralId);
                var hybridBadgeGen = BadgeText.Text;
                var chipsOnGeneral = _chipHost is { Visibility: Visibility.Visible };
                Check("linha de tomadas no dia hibrido: aparece no Geral e no Medido e some no Estimado",
                    chipsOnGeneral && chipsOnMeasured && chipsOnEstimated, $"geral {chipsOnGeneral}, medido {chipsOnMeasured}, estimado escondida {chipsOnEstimated}");
                Check("selo no dia hibrido: Geral Hibrido, Estimado Estimado, Medido e tomada Medido",
                    hybridBadgeGen == "Híbrido" && hybridBadgeEst == "Estimado" && hybridBadgeMea == "Medido" && hybridBadgePlug == "Medido",
                    $"{hybridBadgeGen}/{hybridBadgeEst}/{hybridBadgeMea}/{hybridBadgePlug}");

                var hybridEstText = _views.TryGetValue(SourceViews.Estimated, out var hybridEstView) ? hybridEstView.WattsTextValue : "(sem aba)";
                var estWattsOk = int.TryParse(hybridEstText, NumberStyles.Any, Pt, out var hybridEstW);
                var genWattsOk = int.TryParse(_views[GeneralId].WattsTextValue, NumberStyles.Any, Pt, out var hybridGenW);
                var hybridMeaText = _views.TryGetValue(SourceViews.Measured, out var hybridMeaView) ? hybridMeaView.WattsTextValue : "(sem aba)";
                Check("dia hibrido: o Geral soma o PC estimado e as tomadas; o Estimado mostra so o PC e o Medido so as tomadas (173 W)",
                    estWattsOk && genWattsOk && hybridEstW > 20 && Math.Abs(hybridGenW - hybridEstW - 173) <= 2 && hybridMeaText == "173",
                    $"Geral {_views[GeneralId].WattsTextValue} W, Estimado {hybridEstText} W, Medido {hybridMeaText} W");
                Check("cartao do ciclo: roxo no Geral hibrido, laranja no Estimado, verde no Medido e na tomada",
                    _views[GeneralId].Tone == SourceMode.Hybrid && _views[SourceViews.Estimated].Tone == SourceMode.Estimated
                    && _views[SourceViews.Measured].Tone == SourceMode.Measured && _views[monitor.Id].Tone == SourceMode.Measured);

                // ----- Etapa 5: visao hibrida (barra dividida em Agora, barrinha em Hoje e aviso do topo) -----
                var splitView = _views[GeneralId];
                Check("Geral hibrido: a barra dividida de Agora mostra as tomadas (173 W) e o PC estimado",
                    splitView.SplitVisible && Math.Abs(splitView.SplitMeasuredWatts - 173.4) < 1.0 && splitView.SplitEstimatedWatts > 20,
                    $"tomadas {splitView.SplitMeasuredWatts:0.0} W, PC estimado {splitView.SplitEstimatedWatts:0.0} W");
                Check("a barra dividida so aparece no Geral: Estimado, Medido e cada tomada ficam sem ela",
                    !_views[SourceViews.Estimated].SplitVisible && !_views[SourceViews.Measured].SplitVisible && !_views[monitor.Id].SplitVisible);
                Check("Hoje no Geral: a barrinha mostra a parte medida e a estimada do dia, e so o Geral tem essa barrinha",
                    splitView.DayBarVisible && splitView.DayMeasuredShare > 0 && splitView.DayMeasuredShare < 1
                    && !_views[SourceViews.Estimated].DayBarVisible && !_views[SourceViews.Measured].DayBarVisible && !_views[monitor.Id].DayBarVisible,
                    $"parte medida {splitView.DayMeasuredShare:0.000}");
                var hybridBanner = BannerText.Text;
                Check("aviso do topo no dia hibrido: diz que so o PC e estimado e que as tomadas ja medem o resto",
                    EstimateBanner.Visibility == Visibility.Visible && hybridBanner.Contains("PC") && hybridBanner.Contains("tomadas"), hybridBanner);

                _settings = _settings with { Plugs = Array.Empty<PlugConfig>() };
                await SaveSettingsAsync();
                RebuildTabs();
                await Task.Delay(2500); // deixa o motor fechar e gravar o que sobrou das tomadas removidas
                var backFrom = DateTime.Now;
                while (!SourceBarTitles().SequenceEqual(new[] { "Geral", "Estimado" }) && (DateTime.Now - backFrom).TotalSeconds < 15)
                    await Task.Delay(500);
                Check("sem tomadas de novo: voltam so Geral e Estimado", SourceBarTitles().SequenceEqual(new[] { "Geral", "Estimado" }) && ViewTabs.Items.Count == 2,
                    string.Join(" | ", SourceBarTitles()));
                var splitGoneFrom = DateTime.Now;
                while (_views[GeneralId].SplitVisible && (DateTime.Now - splitGoneFrom).TotalSeconds < 15) await Task.Delay(500);
                Check("sem tomadas de novo: some a barra dividida e o aviso volta ao texto de sempre",
                    !_views[GeneralId].SplitVisible && !BannerText.Text.Contains("tomadas"), BannerText.Text);
            }

            // ----- linha de tomadas com 10 tomadas (so a tela: as tomadas sao de mentira e nao vao para o motor) -----
            var tenPlugs = Enumerable.Range(1, 10)
                .Select(i => PlugConfig.Create(i == 7 ? "Ar-condicionado do quarto de hóspedes" : $"Tomada {i}", "shelly", $"10.0.2.{i}", role: PlugRoles.Other) with { Pinned = i == 4 || i == 8 })
                .ToList();
            var tenStatus = tenPlugs.Select((p, i) => new PlugStatus(p, i == 6 ? null : 20.0 + i, i != 6)).ToList();
            var tenBar = _chipBar!;
            _chipHost!.Visibility = Visibility.Visible;
            tenBar.Rebuild(tenPlugs, tenStatus);
            tenBar.UpdateSelection(SourceViews.Measured);
            UpdateLayout();
            await Task.Delay(200);
            UpdateLayout();
            var tenShown = tenBar.VisibleChipIds();
            var tenOverflow = tenBar.OverflowIds();
            Check("10 tomadas: Todas e as fixadas vem primeiro, o resto vai para o +N e nenhuma tomada se perde",
                tenShown.Count >= 3 && tenShown[0] == SourceViews.Measured && tenShown[1] == tenPlugs[3].Id && tenShown[2] == tenPlugs[7].Id
                && tenOverflow.Count > 0 && tenShown.Count + tenOverflow.Count == 11 && tenShown.Concat(tenOverflow).Distinct().Count() == 11
                && tenBar.MoreLabel == "+" + tenOverflow.Count,
                $"{tenShown.Count} na linha, {tenOverflow.Count} no +N ({tenBar.MoreLabel})");

            var hiddenInMore = tenOverflow.Count > 0 ? tenOverflow[tenOverflow.Count - 1] : tenShown[tenShown.Count - 1];
            tenBar.UpdateSelection(hiddenInMore);
            UpdateLayout();
            Check("10 tomadas: a tomada escolhida que estava no +N passa a aparecer na linha",
                tenBar.VisibleChipIds().Contains(hiddenInMore) && tenBar.VisibleChipIds().Count + tenBar.OverflowIds().Count == 11 && tenBar.SelectedChipId() == hiddenInMore);

            var foundUpper = tenBar.PopupIds("QUARTO");
            var foundNoAccent = tenBar.PopupIds("hospedes");
            var foundAll = tenBar.PopupIds("");
            var foundNone = tenBar.PopupIds("zzz");
            Check("lista do +N: a busca acha pelo nome sem ligar para maiusculas e acentos, e as fixadas vem primeiro",
                foundUpper.SequenceEqual(new[] { tenPlugs[6].Id }) && foundNoAccent.SequenceEqual(new[] { tenPlugs[6].Id })
                && foundAll.Count == 10 && foundAll[0] == tenPlugs[3].Id && foundAll[1] == tenPlugs[7].Id && foundNone.Count == 0);

            Check("linha de tomadas: a bolinha mostra quem responde e quem esta sem sinal",
                tenBar.IsOnline(tenPlugs[0].Id) && !tenBar.IsOnline(tenPlugs[6].Id));

            // menu do botao direito, duplo clique, alfinete e renomear (os pedidos saem da linha; as tomadas de mentira nao existem nas configuracoes, entao nada e gravado)
            tenBar.Rebuild(tenPlugs, tenStatus);
            var menuFree = tenBar.MenuLabels(tenPlugs[0].Id);
            var menuPinned = tenBar.MenuLabels(tenPlugs[3].Id);
            Check("menu do botao direito: Renomear, Configuracoes, Fixar (ou Desafixar se ja esta fixada) e Ocultar",
                menuFree.SequenceEqual(new[] { "Renomear", "Configurações", "Fixar", "Ocultar" })
                && menuPinned.SequenceEqual(new[] { "Renomear", "Configurações", "Desafixar", "Ocultar" }),
                string.Join(" | ", menuFree) + " / " + string.Join(" | ", menuPinned));

            string? gotSettings = null, gotHide = null, gotRename = null;
            var pinCalls = new List<string>();
            var renameCalls = 0;
            tenBar.SettingsRequested += id => gotSettings = id;
            tenBar.HideRequested += id => gotHide = id;
            tenBar.PinRequested += (id, pinned) => pinCalls.Add(id + ":" + pinned);
            tenBar.RenameRequested += (id, name) =>
            {
                renameCalls++;
                gotRename = id + ":" + name;
            };
            tenBar.RunMenuItem(tenPlugs[0].Id, "Configurações");
            var settingsFromMenu = gotSettings == tenPlugs[0].Id;
            gotSettings = null;
            tenBar.SimulateDoubleClick(tenPlugs[1].Id);
            var settingsFromDoubleClick = gotSettings == tenPlugs[1].Id;
            tenBar.RunMenuItem(tenPlugs[0].Id, "Fixar");
            tenBar.RunMenuItem(tenPlugs[3].Id, "Desafixar");
            tenBar.SimulatePinClick(tenPlugs[2].Id);
            tenBar.RunMenuItem(tenPlugs[4].Id, "Ocultar");
            Check("cada acao chama o pedido certo: configuracoes (menu e duplo clique), fixar, desafixar, alfinete e ocultar",
                settingsFromMenu && settingsFromDoubleClick && gotHide == tenPlugs[4].Id
                && pinCalls.SequenceEqual(new[] { tenPlugs[0].Id + ":True", tenPlugs[3].Id + ":False", tenPlugs[2].Id + ":True" }),
                string.Join(", ", pinCalls));

            tenBar.SimulateRename(tenPlugs[0].Id, "  Geladeira  ");
            var renamedOk = gotRename == tenPlugs[0].Id + ":Geladeira" && renameCalls == 1;
            tenBar.SimulateRename(tenPlugs[0].Id, "   ");
            tenBar.SimulateRename(tenPlugs[0].Id, tenPlugs[0].Name);
            tenBar.SimulateRename(tenPlugs[1].Id, new string('x', 50));
            var longName = gotRename is not null && gotRename.EndsWith(":" + new string('x', 30), StringComparison.Ordinal) && renameCalls == 2;
            Check("renomear: apara os espacos, nome vazio ou igual ao atual nao muda nada e o nome e cortado em 30 letras",
                renamedOk && longName, $"{renameCalls} pedido(s), ultimo {gotRename}");

            var withHidden = tenPlugs.Select((p, i) => i == 9 ? p with { Hidden = true } : p).ToList();
            tenBar.Rebuild(withHidden, tenStatus);
            tenBar.UpdateSelection(GeneralId);
            UpdateLayout();
            var hiddenIds = tenBar.PopupHiddenIds("");
            var visibleInPopup = tenBar.PopupIds("");
            var hiddenFound = tenBar.PopupHiddenIds("TOMADA 10");
            Check("lista do +N: a tomada oculta fica numa secao propria (com a busca) e nao aparece entre as da linha",
                hiddenIds.SequenceEqual(new[] { tenPlugs[9].Id }) && visibleInPopup.Count == 9 && !visibleInPopup.Contains(tenPlugs[9].Id)
                && hiddenFound.SequenceEqual(new[] { tenPlugs[9].Id }) && tenBar.MoreLabel.Length > 0,
                $"ocultas {hiddenIds.Count}, na lista {visibleInPopup.Count}, botao '{tenBar.MoreLabel}'");

            var widthBefore = tenBar.ChipWidth(tenPlugs[0].Id);
            var idleInteractive = tenBar.PinSlotInteractive(tenPlugs[0].Id);
            tenBar.SimulateHover(tenPlugs[0].Id, true);
            var widthHover = tenBar.ChipWidth(tenPlugs[0].Id);
            var hoverInteractive = tenBar.PinSlotInteractive(tenPlugs[0].Id);
            tenBar.SimulateHover(tenPlugs[0].Id, false);
            var afterHover = tenBar.PinSlotInteractive(tenPlugs[0].Id);
            Check("alfinete ao passar o mouse: so fica clicavel com o mouse em cima, e o botao nao muda de largura",
                !idleInteractive && hoverInteractive && !afterHover && Math.Abs(widthBefore - widthHover) < 0.5,
                $"largura {widthBefore:0.0} e {widthHover:0.0}");

            var panelWindow = new PlugSettingsWindow(tenPlugs[0]);
            string? panelName = null;
            var panelPins = new List<bool>();
            panelWindow.Renamed += (_, name) => panelName = name;
            panelWindow.PinChanged += (_, pinned) => panelPins.Add(pinned);
            panelWindow.SimulateRename("  Nome novo  ");
            panelWindow.SimulateRename("");
            panelWindow.SimulatePinClick();
            panelWindow.SimulatePinClick();
            Check("painel da tomada: o nome salva sozinho (aparado, vazio volta ao atual) e o alfinete vale na hora, nos dois sentidos",
                panelName == "Nome novo" && panelWindow.CurrentName == "Nome novo" && panelPins.SequenceEqual(new[] { true, false }) && !panelWindow.Pinned,
                $"nome {panelName}, alfinete {string.Join("/", panelPins)}");
            panelWindow.Close(); // a janela nunca foi aberta, mas existe: fecha para nao segurar o programa aberto

            tenBar.Rebuild(new[] { tenPlugs[0] }, tenStatus);
            tenBar.UpdateSelection(GeneralId);
            Check("uma tomada so: aparece o botao dela e nao o Todas", tenBar.ChipTitles().SequenceEqual(new[] { tenPlugs[0].Name }));

            RebuildTabs(); // desfaz o teste da tela: volta a linha de verdade (sem tomadas, escondida)

            // ----- Etapa A do modo notebook: diagnostico do computador (so leitura; funciona em qualquer PC) -----
            var diagItems = await BuildDiagnosticAsync();
            var diagNames = diagItems.Select(i => i.Name).ToList();
            Check("diagnostico: aparecem as leituras principais (chassi, CPU, placas de video, bateria, brilho, placa-mae, sonda) e a linha da calibracao",
                diagNames.Contains("Tipo de computador (chassi)") && diagNames.Contains("Potência da CPU") && diagNames.Contains("Placa de vídeo integrada")
                && diagNames.Contains("Placa de vídeo dedicada") && diagNames.Any(n => n.StartsWith("Bateria")) && diagNames.Contains("Brilho da tela")
                && diagNames.Contains("Ventoinhas e tensões da placa-mãe") && diagNames.Contains("Sensores liberados pela sonda")
                && diagNames.Contains("Calibração"), string.Join(" | ", diagNames));
            var diagWindow = new DiagnosticWindow(BuildDiagnosticAsync);
            await diagWindow.LoadAsync();
            var diagText = diagWindow.ReportText();
            Check("diagnostico: a janela mostra uma linha por leitura e o relatorio para copiar traz o nome do computador",
                diagWindow.RowCount == diagItems.Count && diagText.Contains(Environment.MachineName), $"{diagWindow.RowCount} linhas");
            diagWindow.Close(); // a janela nunca foi aberta, mas existe: fecha para nao segurar o programa aberto
            Check("diagnostico: o botao esta no painel da engrenagem", DiagnosticButton.IsDescendantOf(SettingsPanel));

            // ----- Etapa B do modo notebook: seletor, campos condicionais e linha da bateria -----
            var modeBefore = _settings.DeviceMode;
            _settings = _settings with
            {
                DeviceMode = "notebook", ChargerRatedW = 65, ChargerEfficiencyPercent = 85,
                ScreenSizeInches = 15.6, EstimateScreenByBrightness = true, ExcludeBatteryConsumption = true
            };
            await SaveSettingsAsync();
            ApplySettingsToUi();
            Check("notebook: modo Notebook esconde fonte/certificacao/eficiencia e mostra carregador, tela e as opcoes",
                PsuWPanel.Visibility == Visibility.Collapsed && CertPanel.Visibility == Visibility.Collapsed && EffPanel.Visibility == Visibility.Collapsed
                && ChargerWPanel.Visibility == Visibility.Visible && ChargerEffPanel.Visibility == Visibility.Visible
                && ScreenPanel.Visibility == Visibility.Visible && EstimateScreenPanel.Visibility == Visibility.Visible
                && ExcludeBatteryPanel.Visibility == Visibility.Visible);
            Check("notebook: a fonte de estimativa troca para o modo Notebook na hora (hot-swap)",
                _source is not null && _source.NotebookMode && Math.Abs(_source.ChargerEfficiency - 0.85) < 0.001
                && _source.ScreenSizeInches == 15.6 && _source.ExcludeBatteryConsumption);
            Check("calibracao: no modo Notebook aparecem o texto e o botao de redefinir",
                CalibrationPanel.Visibility == Visibility.Visible && ResetCalibrationButton.IsDescendantOf(CalibrationPanel)
                && CalibrationText.Text.StartsWith("Calibração:")
                && (CalibrationText.Text.Contains("sem calibração ainda") || CalibrationText.Text.Contains("calibrado")),
                CalibrationText.Text);
            var loadedNotebook = await _repo.LoadAsync();
            Check("notebook: as configuracoes do modo Notebook sobrevivem a gravar e ler o banco",
                loadedNotebook.NormalizedDeviceMode == "notebook" && loadedNotebook.ChargerRatedW == 65
                && loadedNotebook.ChargerEfficiencyPercent == 85 && loadedNotebook.ScreenSizeInches == 15.6
                && loadedNotebook.EstimateScreenByBrightness && loadedNotebook.ExcludeBatteryConsumption);
            general.SetBattery(44);
            Check("notebook: na bateria, a linha mostra o consumo interno e avisa que nao entra na conta",
                general.BatteryVisible && general.BatteryTextValue.Contains("44") && general.BatteryTextValue.Contains("não entra na conta"));
            general.ClearBattery();
            Check("notebook: fora da bateria, a linha some", !general.BatteryVisible);
            _settings = _settings with { DeviceMode = "desktop" };
            await SaveSettingsAsync();
            ApplySettingsToUi();
            Check("notebook: voltar para Desktop mostra a fonte de novo e esconde os campos do notebook",
                PsuWPanel.Visibility == Visibility.Visible && CertPanel.Visibility == Visibility.Visible && EffPanel.Visibility == Visibility.Visible
                && ChargerWPanel.Visibility == Visibility.Collapsed && ScreenPanel.Visibility == Visibility.Collapsed
                && _source is not null && !_source.NotebookMode);
            Check("calibracao: no modo Desktop o texto e o botao somem com os campos do notebook",
                CalibrationPanel.Visibility == Visibility.Collapsed);
            _settings = _settings with { DeviceMode = modeBefore };
            await SaveSettingsAsync();
            ApplySettingsToUi();

            // ----- bandeiras -----
            _settings = _settings with { TariffRsKwh = 0.7867, IcmsPercent = 18, PisCofinsPercent = 5.95, RateIncludesAll = false, RedFlag1RsKwh = 0.04463, RedFlag2RsKwh = 0.07877, YellowFlagRsKwh = 0.01885 };
            await SetActiveFlagAsync("green");
            var rateGreen = _settings.EffectiveRateRsKwh;
            Check("bandeira verde nao soma adicional e fica com contorno neon",
                Math.Abs(rateGreen - 1.0201) < 0.0002 && FlagGreen.Effect is DropShadowEffect && FlagYellow.Effect is null, F(rateGreen, "0.0000"));
            await SetActiveFlagAsync("yellow");
            Check("bandeira amarela soma o valor definido", Math.Abs(_settings.EffectiveRateRsKwh - 1.0445) < 0.0002 && FlagYellow.Effect is DropShadowEffect, F(_settings.EffectiveRateRsKwh, "0.0000"));
            await SetRedLevelAsync(2);
            Check("bandeira vermelha patamar II usa o valor do patamar II e mostra o indice",
                Math.Abs(_settings.EffectiveRateRsKwh - 1.1222) < 0.0002 && RedLevelText.Visibility == Visibility.Visible && RedLevelText.Text == "²",
                F(_settings.EffectiveRateRsKwh, "0.0000") + " " + RedLevelText.Text);
            await SetRedLevelAsync(1);
            Check("bandeira vermelha patamar I mostra o indice 1", Math.Abs(_settings.EffectiveRateRsKwh - 1.0780) < 0.0002 && RedLevelText.Text == "¹");
            await SetActiveFlagAsync("green");

            var badFlag = new FlagDialog(_settings with { YellowFlagRsKwh = -1 }, "yellow");
            var goodFlag = new FlagDialog(_settings, "red");
            Check("janela da bandeira recusa valor negativo", !badFlag.TryBuild(out _, out _));
            Check("janela da bandeira aceita os dois patamares", goodFlag.TryBuild(out var flagBuilt, out _) && Math.Abs(flagBuilt.RedFlag2RsKwh - 0.07877) < 1e-9);

            // ----- historico (calendario do mes) -----
            await RefreshHistoryAsync(true);
            var histNow = DateTime.Now;
            var histFirst = new DateTime(histNow.Year, histNow.Month, 1);
            var histDays = DateTime.DaysInMonth(histNow.Year, histNow.Month);
            Check("historico: calendario do mes atual com todos os dias",
                _historyDays.Count == histDays && CalendarGrid.Children.Count % 7 == 0 && CalendarGrid.Children.Count >= histDays,
                _historyDays.Count + " dias, " + CalendarGrid.Children.Count + " celulas");
            var histToday = _historyDays.FirstOrDefault(d => d.Date == histNow.Date);
            Check("historico: hoje mostra consumo e a bolinha da origem",
                histToday is not null && histToday.Bucket.TotalKwh > 0 && (histToday.Bucket.HasEstimated || histToday.Bucket.HasMeasured),
                histToday is null ? "sem o dia de hoje" : F(histToday.Bucket.TotalKwh, "0.0000") + " kWh");
            var histEnergy = await _repo.GetEnergyAsync(histFirst, histFirst.AddMonths(1));
            var histSum = _historyDays.Sum(d => d.Bucket.TotalKwh);
            Check("historico: a soma dos dias bate com o consumo do mes",
                Math.Abs(histSum - (histEnergy.EstimatedKwh + histEnergy.MeasuredKwh)) < 0.001,
                F(histSum, "0.0000") + " x " + F(histEnergy.EstimatedKwh + histEnergy.MeasuredKwh, "0.0000"));
            var expectedCycleDays = Enumerable.Range(0, histDays).Count(i => CycleBook.Find(histFirst.AddDays(i), _settings) is not null);
            Check("historico: dias do ciclo da conta ficam sombreados", _historyDays.Count(d => d.InCycle) == expectedCycleDays,
                expectedCycleDays + " dias sombreados no mes");
            Check("historico: o painel da engrenagem lista os ciclos guardados", CycleHistoryText.Text.StartsWith("Ciclos guardados") && ClearCyclesButton.IsEnabled == (_settings.CycleHistory.Count > 0),
                CycleHistoryText.Text);
            Check("historico: bandeiras ficam dentro do cartao de historico",
                FlagGreen.IsDescendantOf(HistoryCard) && FlagYellow.IsDescendantOf(HistoryCard) && FlagRed.IsDescendantOf(HistoryCard));
            Check("historico: resumo do mes preenchido e hora da ultima leitura na dica do mes",
                HistoryKwhText.Text.Contains("kWh") && HistoryMonthBorder.ToolTip is string stampTip && stampTip.Contains("/"),
                HistoryKwhText.Text + " | " + HistoryMonthBorder.ToolTip);
            Check("historico: texto do valor do kWh fica no painel da engrenagem", NoteText.IsDescendantOf(SettingsPanel));

            // ----- historico: ciclo da conta -----
            await SetHistoryModeAsync("cycle");
            UpdateLayout();
            var cyclePeriod = BillingCycle.Current(DateTime.Now, _settings);
            var cycleEnergy = await _repo.GetEnergyAsync(cyclePeriod.Start, cyclePeriod.EndExclusive);
            var cycleExpected = F(cycleEnergy.EstimatedKwh + cycleEnergy.MeasuredKwh, "N2") + " kWh";
            Check("ciclo da conta: o botao troca o calendario pelos calculos do ciclo",
                CyclePanel.Visibility == Visibility.Visible && CalendarPanel.Visibility == Visibility.Collapsed && MonthStats.Visibility == Visibility.Collapsed);
            Check("ciclo da conta: consumo do ciclo bate com o banco", CycleKwhText.Text == cycleExpected, CycleKwhText.Text + " x " + cycleExpected);
            Check("ciclo da conta: periodo, dias e projecao preenchidos",
                CyclePeriodText.Text.Contains(cyclePeriod.Start.ToString("dd/MM/yyyy", Pt)) && CycleDayText.Text.StartsWith("Dia ")
                && CycleDaysText.Text.Contains(" de ") && CycleProjText.Text.Contains("kWh") && CycleCostText.Text.Contains("R$"),
                CyclePeriodText.Text + " | " + CycleDayText.Text + " | proj " + CycleProjText.Text);
            Check("ciclo da conta: as bandeiras continuam visiveis", FlagGreen.IsVisible && FlagYellow.IsVisible && FlagRed.IsVisible);
            MainScroll.UpdateLayout();
            // Tela baixa (por exemplo, notebook 1366x768): a janela fica limitada pela tela e nao chega a 980 px, entao nao da para exigir "sem rolar".
            // Nesse caso a verificacao passa e o texto diz quanto rola; em tela alta continua exigindo que caiba.
            bool ShortScreen() => ActualHeight < 974;
            string ShortNote() => ShortScreen() ? " (tela baixa: janela de " + ActualHeight.ToString("0", Pt) + " px; o conteudo rola, esperado)" : "";
            var cycleBanner = EstimateBanner.Visibility == Visibility.Visible ? EstimateBanner.ActualHeight + 14 : 0;
            Check("ciclo da conta: a tela tambem cabe sem rolar", MainScroll.ScrollableHeight - cycleBanner <= 6 || ShortScreen(),
                "sobram " + Math.Max(0, MainScroll.ScrollableHeight - cycleBanner).ToString("0", Pt) + " px para rolar" + ShortNote());
            await SetHistoryModeAsync("month");
            UpdateLayout();
            Check("ciclo da conta: o botao Mes traz o calendario de volta",
                CalendarPanel.Visibility == Visibility.Visible && CyclePanel.Visibility == Visibility.Collapsed && MonthStats.Visibility == Visibility.Visible);

            // ----- historico: ano -----
            await SetHistoryModeAsync("year");
            UpdateLayout();
            var yearNow = DateTime.Now;
            var yearEnergy = await _repo.GetEnergyAsync(new DateTime(yearNow.Year, 1, 1), new DateTime(yearNow.Year + 1, 1, 1));
            var yearExpected = F(yearEnergy.EstimatedKwh + yearEnergy.MeasuredKwh, "N2") + " kWh";
            Check("ano: o botao troca o calendario pela tabela de meses",
                YearPanel.Visibility == Visibility.Visible && CalendarPanel.Visibility == Visibility.Collapsed
                && CyclePanel.Visibility == Visibility.Collapsed && MonthStats.Visibility == Visibility.Collapsed);
            Check("ano: tabela com cabecalho, 12 meses e a linha de total", YearTable.RowDefinitions.Count == 14 && YearText.Text == yearNow.Year.ToString(Pt),
                YearTable.RowDefinitions.Count + " linhas, ano " + YearText.Text);
            Check("ano: total do ano bate com o banco", _yearTotalKwhText?.Text == yearExpected, _yearTotalKwhText?.Text + " x " + yearExpected);
            var yearMonths = await _repo.GetMonthlyAsync(yearNow.Year, _settings.EffectiveRateRsKwh);
            var yearWithData = yearMonths.Count(x => x.HasData);
            var currentOrigin = _yearOrigins.FirstOrDefault(x => x.Month == yearNow.Month);
            Check("ano: cada mes com dados mostra a origem (estimado, medido ou misto)",
                yearWithData > 0 && _yearOrigins.Count == yearWithData && (currentOrigin.Est || currentOrigin.Mea),
                _yearOrigins.Count + " de " + yearWithData + " meses; mes atual estimado=" + currentOrigin.Est + ", medido=" + currentOrigin.Mea);
            Check("ano: o mes atual aparece como parcial", _yearPartialMonths.Contains(yearNow.Month), string.Join(",", _yearPartialMonths));
            Check("ano: so existem setas para anos com registro", !YearPrevButton.IsEnabled && !YearNextButton.IsEnabled);
            MainScroll.UpdateLayout();
            var yearBanner = EstimateBanner.Visibility == Visibility.Visible ? EstimateBanner.ActualHeight + 14 : 0;
            Check("ano: a tela tambem cabe sem rolar", MainScroll.ScrollableHeight - yearBanner <= 6 || ShortScreen(),
                "sobram " + Math.Max(0, MainScroll.ScrollableHeight - yearBanner).ToString("0", Pt) + " px para rolar" + ShortNote());
            await SetHistoryModeAsync("month");
            UpdateLayout();
            Check("ano: o botao Mes traz o calendario de volta",
                CalendarPanel.Visibility == Visibility.Visible && YearPanel.Visibility == Visibility.Collapsed && MonthStats.Visibility == Visibility.Visible);

            // ----- historico: navegar entre meses -----
            var navNow = DateTime.Now;
            var navPrevStart = new DateTime(navNow.Year, navNow.Month, 1).AddMonths(-1);
            // 2 kWh em um dia do mes passado (tarifa 2,00), so para o teste
            await _repo.AddAsync(new PowerSample(new DateTimeOffset(navPrevStart.AddDays(14).AddHours(12)), 1000, 3600, PowerOrigin.Estimated, "teste", TariffRsKwh: 2.0));
            await _repo.AddAsync(new PowerSample(new DateTimeOffset(navPrevStart.AddDays(14).AddHours(13)), 1000, 3600, PowerOrigin.Estimated, "teste", TariffRsKwh: 2.0));
            await RefreshHistoryAsync(true);
            Check("meses: no mes atual a seta anterior vale (ha dados antes) e a do proximo nao", HistoryPrevMonthButton.IsEnabled && !HistoryNextMonthButton.IsEnabled);
            await MoveMonthAsync(-1);
            UpdateLayout();
            var navDay = _historyDays.FirstOrDefault(d => d.Date == navPrevStart.AddDays(14));
            Check("meses: a seta anterior mostra o calendario do mes passado",
                HistoryMonthText.Text.StartsWith(Pt.DateTimeFormat.GetMonthName(navPrevStart.Month), StringComparison.OrdinalIgnoreCase)
                && _historyDays.Count == DateTime.DaysInMonth(navPrevStart.Year, navPrevStart.Month), HistoryMonthText.Text);
            Check("meses: o dia com consumo no mes passado mostra kWh e custo",
                navDay is not null && Math.Abs(navDay.Bucket.TotalKwh - 2) < 0.001 && Math.Abs(navDay.Bucket.CostRs - 4) < 0.001,
                navDay is null ? "sem o dia" : F(navDay.Bucket.TotalKwh, "0.000") + " kWh, " + Money(navDay.Bucket.CostRs));
            Check("historico: dia com consumo fica clicavel (cursor de mao e a data no calendario)",
                navDay is not null && navDay.Cell.Tag is DateTime tagged && tagged == navDay.Date && navDay.Cell.Cursor == Cursors.Hand);
            var dayDialog = await BuildDayDialogAsync(navPrevStart.AddDays(14));
            dayDialog.Owner = this;
            dayDialog.Show();
            await Task.Delay(300);
            dayDialog.UpdateLayout();
            Check("historico: clicar no dia mostra o consumo por hora daquele dia",
                dayDialog.HoursWithData == 2 && Math.Abs(dayDialog.TotalKwh - 2) < 0.001 && dayDialog.ChartElementCount > 0,
                dayDialog.HoursWithData + " hora(s), " + F(dayDialog.TotalKwh, "0.000") + " kWh, " + dayDialog.ChartElementCount + " elementos");
            dayDialog.Close();
            Check("calendario: cor por intensidade (abaixo, normal, acima e bem acima da media; sem cor com poucos dias)",
                DayIntensity(0.5, 1, 5) == -1 && DayIntensity(1.0, 1, 5) == 0 && DayIntensity(1.3, 1, 5) == 1
                && DayIntensity(1.6, 1, 5) == 2 && DayIntensity(2.0, 1, 2) == 0 && DayIntensity(0, 1, 5) == 0);
            Check("meses: o resumo do mes passado soma so aquele mes", HistoryKwhText.Text == F(2, "N2") + " kWh" && HistoryCostText.Text == Money(4),
                HistoryKwhText.Text + " | " + HistoryCostText.Text);
            Check("meses: no primeiro mes com dados nao ha seta anterior, e ha a do proximo", !HistoryPrevMonthButton.IsEnabled && HistoryNextMonthButton.IsEnabled);
            Check("meses: o mes passado nao tem dias futuros nem o destaque de hoje", _historyDays.All(d => d.Date < navNow.Date));
            await MoveMonthAsync(1);
            UpdateLayout();
            var backLabel = Pt.DateTimeFormat.GetMonthName(navNow.Month);
            Check("meses: a seta do proximo volta ao mes atual e ele passa a acompanhar a data",
                HistoryMonthText.Text.StartsWith(backLabel, StringComparison.OrdinalIgnoreCase) && _historyFollowsNow && !HistoryNextMonthButton.IsEnabled,
                HistoryMonthText.Text);
            await SetHistoryModeAsync("cycle");
            Check("meses: as setas do mes somem fora do calendario", HistoryPrevMonthButton.Visibility == Visibility.Collapsed && HistoryNextMonthButton.Visibility == Visibility.Collapsed);
            await SetHistoryModeAsync("month");
            UpdateLayout();
            Check("meses: as setas voltam no calendario", HistoryPrevMonthButton.Visibility == Visibility.Visible && HistoryNextMonthButton.Visibility == Visibility.Visible);

            // ----- tamanho da tela (modo compacto) -----
            MainScroll.UpdateLayout();
            var bannerExtra = EstimateBanner.Visibility == Visibility.Visible ? EstimateBanner.ActualHeight + 14 : 0;
            var overflow = MainScroll.ScrollableHeight - bannerExtra;
            var chromeHeight = ActualHeight - MainScroll.ViewportHeight;
            var neededHeight = MainScroll.ExtentHeight + chromeHeight - bannerExtra;
            Check("conteudo cabe numa janela de 980 px (altura padrao)", neededHeight <= 986,
                "o conteudo precisa de " + neededHeight.ToString("0", Pt) + " px de janela");
            Check("tela cabe sem rolar na janela padrao", overflow <= 6 || ShortScreen(),
                "janela " + ActualHeight.ToString("0", Pt) + " px de altura; sobram " + Math.Max(0, overflow).ToString("0", Pt) + " px para rolar" + (ShortScreen() ? " (tela baixa: o conteudo rola, esperado)" : ""));
            ApplyDensity(true);
            UpdateLayout();
            var comfyCell = (FrameworkElement)CalendarGrid.Children[CalendarGrid.Children.Count - 1];
            var comfyOk = Math.Abs(comfyCell.MinHeight - 64) < 0.5;
            ApplyDensity(false);
            UpdateLayout();
            _comfortable = false;
            var compactCell = (FrameworkElement)CalendarGrid.Children[CalendarGrid.Children.Count - 1];
            Check("densidade: o calendario troca entre o modo confortavel e o compacto", comfyOk && Math.Abs(compactCell.MinHeight - 48) < 0.5,
                "confortavel " + comfyCell.MinHeight.ToString("0", Pt) + ", compacto " + compactCell.MinHeight.ToString("0", Pt));

            // ----- cabecalho na largura padrao e na minima -----
            UpdateLayout();
            UpdateHeaderLayout();
            UpdateLayout();
            Check("cabecalho: na largura padrao a barra Geral/Estimado fica na mesma linha do logo e dos controles",
                SourceBar.Visibility == Visibility.Visible && Grid.GetRow(SourceBar) == 0, "linha " + Grid.GetRow(SourceBar));
            var savedWidth = Width;
            Width = 680;
            UpdateLayout();
            await Task.Delay(300);
            UpdateLayout();
            Rect Box(FrameworkElement el) => el.TransformToAncestor(this).TransformBounds(new Rect(el.RenderSize));
            var themeBox = Box(ThemeGroup);
            var gearBox = Box(SettingsButton);
            var badgeBox = Box(BadgeBorder);
            Check("cabecalho: tema, engrenagem e selo nao se sobrepoem na largura minima",
                !themeBox.IntersectsWith(gearBox) && !gearBox.IntersectsWith(badgeBox) && !themeBox.IntersectsWith(badgeBox));
            var barBox = Box(SourceBar);
            Check("cabecalho: a barra Geral/Estimado nao se sobrepoe ao logo nem aos controles na largura minima",
                SourceBar.Visibility == Visibility.Visible && barBox.Width > 0 && !barBox.IntersectsWith(Box(HeaderLeft)) && !barBox.IntersectsWith(Box(HeaderRight)),
                "linha " + Grid.GetRow(SourceBar) + ", barra " + barBox.Left.ToString("0", Pt) + "-" + barBox.Right.ToString("0", Pt));
            var navBox = Box(HistoryMonthNav);
            var modeBox = Rect.Union(Box(HistoryMonthButton), Box(HistoryYearButton));
            var historyBox = Box(HistoryCard);
            Check("historico: cabecalho (setas do mes e botoes) cabe na largura minima",
                !navBox.IntersectsWith(modeBox) && modeBox.Right <= historyBox.Right + 1 && navBox.Left >= historyBox.Left,
                "setas " + navBox.Left.ToString("0", Pt) + "-" + navBox.Right.ToString("0", Pt) + ", botoes " + modeBox.Left.ToString("0", Pt) + "-" + modeBox.Right.ToString("0", Pt)
                + ", cartao ate " + historyBox.Right.ToString("0", Pt));

            // ----- engrenagem de configuracoes -----
            Check("engrenagem comeca fechada", SettingsPanel.Visibility == Visibility.Collapsed);
            SetSettingsOpen(true);
            UpdateLayout();
            await Task.Delay(300);
            UpdateLayout();
            // Etapa B: os campos da fonte dependem do modo — no Notebook valem carregador e tela, no Desktop a fonte.
            var desktopFields = PsuWBox.ActualWidth > 0 && CertBox.ActualWidth > 0 && EffBox.ActualWidth > 0;
            var notebookFields = ChargerWBox.ActualWidth > 0 && ChargerEffBox.ActualWidth > 0 && ScreenBox.ActualWidth > 0;
            var panelOk = SettingsPanel.Visibility == Visibility.Visible
                && WidgetButton.ActualWidth > 0 && PlugButton.ActualWidth > 0 && TaxButton.ActualWidth > 0
                && LastBox.ActualWidth > 0 && NextBox.ActualWidth > 0
                && (desktopFields || notebookFields);
            Check("engrenagem abre Widget, Tomadas, Impostos e as configuracoes da fonte", panelOk);
            SetSettingsOpen(false);
            UpdateLayout();
            Check("engrenagem fecha o painel de novo", SettingsPanel.Visibility == Visibility.Collapsed);
            Width = savedWidth;

            // ----- janela larga em duas colunas -----
            var narrowTabsHeight = Box(ViewTabs).Height;
            var narrowChartHeight = _views[GeneralId].ChartHeight;
            Width = 1500;
            UpdateLayout();
            await Task.Delay(300);
            UpdateLayout();
            UpdateLayoutMode();
            UpdateLayout();
            var tabsBox = Box(ViewTabs);
            var wideHistoryBox = Box(HistoryCard);
            Check("janela larga: consumo e historico ficam lado a lado, cada um com 560 px ou mais",
                _wideLayout && Grid.GetColumn(HistoryCard) == 1 && tabsBox.Right <= wideHistoryBox.Left + 1 && tabsBox.Width >= 560 && wideHistoryBox.Width >= 560,
                "consumo " + tabsBox.Left.ToString("0", Pt) + "-" + tabsBox.Right.ToString("0", Pt) + ", historico " + wideHistoryBox.Left.ToString("0", Pt) + "-" + wideHistoryBox.Right.ToString("0", Pt));
            var wideNav = Box(HistoryMonthNav);
            var wideModes = Rect.Union(Box(HistoryMonthButton), Box(HistoryYearButton));
            Check("janela larga: o cabecalho do historico cabe na coluna da direita",
                !wideNav.IntersectsWith(wideModes) && wideModes.Right <= wideHistoryBox.Right + 1 && wideNav.Left >= wideHistoryBox.Left);
            // ----- cartoes extras da janela larga -----
            await RefreshInsightsAsync();
            UpdateLayout();
            await Task.Delay(200);
            UpdateLayout();
            var dailyDb = await _repo.GetEnergyAsync(_dailyStart, DateTime.Today.AddDays(1));
            var dailyDbKwh = dailyDb.EstimatedKwh + dailyDb.MeasuredKwh;
            var dailySum = _dailyBuckets.Sum(b => b.TotalKwh);
            Check("janela larga: o grafico dos ultimos 30 dias soma o mesmo que o banco",
                _insightsError is null && _dailyBuckets.Length == 30 && Math.Abs(dailySum - dailyDbKwh) < 0.001 && _dailyCanvas.Children.Count >= 30,
                F(dailySum, "0.000") + " kWh x " + F(dailyDbKwh, "0.000") + ", " + _dailyCanvas.Children.Count + " elementos" + (_insightsError is null ? "" : ", erro: " + _insightsError));

            var todayT = DateTime.Today;
            var monthStartT = new DateTime(todayT.Year, todayT.Month, 1);
            var prevMonthT = monthStartT.AddMonths(-1);
            var kMonthT = Math.Min(todayT.Day - 1, DateTime.DaysInMonth(prevMonthT.Year, prevMonthT.Month));
            var monthRow = _compareRows.FirstOrDefault(r => r.Title.StartsWith("Mês", StringComparison.Ordinal));
            var monthCur = kMonthT >= 1 ? await _repo.GetEnergyAsync(monthStartT, monthStartT.AddDays(kMonthT)) : null;
            var monthPrev = kMonthT >= 1 ? await _repo.GetEnergyAsync(prevMonthT, prevMonthT.AddDays(kMonthT)) : null;
            var compareOk = kMonthT < 1
                ? monthRow is null
                : monthRow is not null && monthRow.Days == kMonthT && monthCur is not null && monthPrev is not null
                  && Math.Abs(monthRow.Current.TotalKwh - monthCur.TotalKwh) < 0.001 && Math.Abs(monthRow.Previous.TotalKwh - monthPrev.TotalKwh) < 0.001;
            Check("janela larga: este mes x mes passado compara os mesmos dias completos e bate com o banco",
                _insightsError is null && compareOk && _compareBody.Children.Count > 0,
                monthRow is null ? "sem linha do mes (dia " + todayT.Day + ")" : monthRow.Days + " dia(s): " + F(monthRow.Current.TotalKwh, "0.000") + " x " + F(monthRow.Previous.TotalKwh, "0.000") + " kWh");

            var keptT = (1 - _settings.IcmsPercent / 100.0) * (1 - _settings.PisCofinsPercent / 100.0);
            var flagNeedsMessage = _settings.RateIncludesAll || _settings.TariffRsKwh <= 0 || _flagProjectedKwh <= 0;
            var flagOk = flagNeedsMessage
                ? _flagRows.Count == 0 && _flagBody.Children.Count > 0
                : _flagRows.Count == 3 && keptT > 0
                  && Math.Abs(_flagRows[0].CostRs - _flagProjectedKwh * _settings.TariffRsKwh / keptT) < 0.005
                  && _flagRows[0].CostRs <= _flagRows[1].CostRs && _flagRows[1].CostRs <= _flagRows[2].CostRs;
            Check("janela larga: simulacao por bandeira (verde <= amarela <= vermelha) ou mensagem explicando por que nao ha",
                _insightsError is null && flagOk,
                _flagRows.Count == 0 ? "sem simulacao (tarifa " + F(_settings.TariffRsKwh, "0.0000") + ", projecao " + F(_flagProjectedKwh, "0.0") + " kWh)"
                    : string.Join(" | ", _flagRows.Select(r => r.Label + " " + Money(r.CostRs))));

            // ----- Etapa 1b: grade alinhada -----
            var tabsNow = Box(ViewTabs);
            var historyNow = Box(HistoryCard);
            Check("janela larga: o bloco da esquerda desce ate o fim do Historico (mesma borda de baixo)",
                Math.Abs(tabsNow.Bottom - historyNow.Bottom) <= 1.5,
                "consumo termina em " + tabsNow.Bottom.ToString("0", Pt) + ", historico em " + historyNow.Bottom.ToString("0", Pt));
            var chartWide = _views[GeneralId].ChartHeight;
            var extraRoom = historyNow.Height - narrowTabsHeight;
            Check("janela larga: o grafico por hora estica para ocupar a altura que sobra",
                chartWide >= narrowChartHeight - 1 && (extraRoom < 40 || chartWide > narrowChartHeight + extraRoom * 0.6),
                "grafico com " + narrowChartHeight.ToString("0", Pt) + " px na janela estreita e " + chartWide.ToString("0", Pt) + " px na larga");
            var leftRow2 = Box(LeftExtra);
            var rightRow2 = Box(RightExtra);
            Check("janela larga: a segunda linha comeca e termina na mesma altura nas duas colunas",
                Math.Abs(leftRow2.Top - rightRow2.Top) <= 1.5 && Math.Abs(leftRow2.Bottom - rightRow2.Bottom) <= 1.5 && leftRow2.Top >= tabsNow.Bottom - 1,
                "esquerda " + leftRow2.Top.ToString("0", Pt) + "-" + leftRow2.Bottom.ToString("0", Pt) + ", direita " + rightRow2.Top.ToString("0", Pt) + "-" + rightRow2.Bottom.ToString("0", Pt));
            var flagStripBox = Box(BottomExtra);
            Check("janela larga: a faixa das bandeiras ocupa a largura toda, abaixo das duas colunas",
                flagStripBox.Top >= Math.Max(leftRow2.Bottom, rightRow2.Bottom) - 1 && flagStripBox.Left <= tabsNow.Left + 1 && flagStripBox.Right >= historyNow.Right - 1,
                "faixa " + flagStripBox.Left.ToString("0", Pt) + "-" + flagStripBox.Right.ToString("0", Pt) + " a partir de " + flagStripBox.Top.ToString("0", Pt));

            // ----- altura: a janela larga tem de caber numa tela 1080p maximizada (1032 px com a barra de tarefas) sem rolar -----
            MainScroll.UpdateLayout();
            var bannerExtraWide = EstimateBanner.Visibility == Visibility.Visible ? EstimateBanner.ActualHeight + 14 : 0;
            var neededWide = MainScroll.ExtentHeight + (ActualHeight - MainScroll.ViewportHeight) - bannerExtraWide;
            Check("janela larga: o conteudo cabe numa janela de 1080p maximizada (1032 px) sem rolar", neededWide <= 1032,
                "o conteudo precisa de " + neededWide.ToString("0", Pt) + " px de janela");

            // ----- Etapa 1b: modos do grafico (12 meses, mes atual, cores por intensidade) -----
            _chartPeriod = "12m";
            await RefreshInsightsAsync();
            var first12 = new DateTime(todayT.Year, todayT.Month, 1).AddMonths(-11);
            var db12 = await _repo.GetEnergyAsync(first12, monthStartT.AddMonths(1));
            var sum12 = _dailyBuckets.Sum(b => b.TotalKwh);
            Check("grafico em 12 meses: 12 barras que somam o mesmo que o banco",
                _insightsError is null && _dailyBuckets.Length == 12 && Math.Abs(sum12 - (db12.EstimatedKwh + db12.MeasuredKwh)) < 0.001,
                _dailyBuckets.Length + " barras, " + F(sum12, "0.000") + " kWh x " + F(db12.EstimatedKwh + db12.MeasuredKwh, "0.000") + (_insightsError is null ? "" : ", erro: " + _insightsError));
            _chartPeriod = "month";
            await RefreshInsightsAsync();
            var dbMonthChart = await _repo.GetEnergyAsync(monthStartT, monthStartT.AddMonths(1));
            var sumMonthChart = _dailyBuckets.Sum(b => b.TotalKwh);
            Check("grafico do mes atual: uma barra por dia do mes, somando o mesmo que o banco",
                _insightsError is null && _dailyBuckets.Length == DateTime.DaysInMonth(todayT.Year, todayT.Month) && Math.Abs(sumMonthChart - (dbMonthChart.EstimatedKwh + dbMonthChart.MeasuredKwh)) < 0.001,
                _dailyBuckets.Length + " barras, " + F(sumMonthChart, "0.000") + " kWh x " + F(dbMonthChart.EstimatedKwh + dbMonthChart.MeasuredKwh, "0.000") + (_insightsError is null ? "" : ", erro: " + _insightsError));
            _chartPeriod = "30d";
            await RefreshInsightsAsync();

            DayBucket[] Kwhs(params double[] values) => values.Select(k => new DayBucket(k, 0, 0, true, false)).ToArray();
            var levelsMain = BarIntensities(Kwhs(1.0, 1.0, 1.0, 1.0, 0.5, 1.6, 1.3), -1);
            var levelsFew = BarIntensities(Kwhs(1.0, 3.0), -1);
            var levelsToday = BarIntensities(Kwhs(1.0, 1.0, 1.0, 1.0, 5.0), 4);
            Check("grafico por intensidade: abaixo, normal, acima e bem acima da media; a barra em andamento e poucos dias ficam sem cor",
                levelsMain.SequenceEqual(new[] { 0, 0, 0, 0, -1, 2, 1 }) && levelsFew.All(l => l == 0) && levelsToday[4] == 0 && levelsToday[0] == 0,
                string.Join(",", levelsMain));

            _chartColor = "intensity";
            UpdateChartLegend();
            DrawDailyChart();
            var intensityElements = _dailyCanvas.Children.Count;
            _chartColor = "origin";
            UpdateChartLegend();
            DrawDailyChart();
            Check("grafico: alternar entre origem e intensidade redesenha as barras (4 botoes de periodo e 2 de cor)",
                intensityElements >= 30 && _dailyCanvas.Children.Count >= 30 && _periodButtons.Count == 4 && _colorButtons.Count == 2,
                intensityElements + " e " + _dailyCanvas.Children.Count + " elementos");

            // ----- Etapa 2: perfil por hora -----
            // registros de mentira: hora parcial (10h, dois dias), duas tomadas no mesmo instante (15h) e um registro que atravessa a virada de hora (22h e 23h)
            var profDay1 = new DateTime(2026, 3, 10);
            var profDay2 = profDay1.AddDays(1);
            var profSamples = new List<PowerSample>
            {
                new(new DateTimeOffset(profDay1.AddHours(10).AddMinutes(30)), 1000, 1800, PowerOrigin.Estimated, "teste"),
                new(new DateTimeOffset(profDay2.AddHours(11)), 2000, 3600, PowerOrigin.Estimated, "teste"),
                new(new DateTimeOffset(profDay1.AddHours(16)), 500, 3600, PowerOrigin.Measured, "teste", PlugId: "a", PlugName: "A"),
                new(new DateTimeOffset(profDay1.AddHours(16)), 500, 3600, PowerOrigin.Measured, "teste", PlugId: "b", PlugName: "B"),
                new(new DateTimeOffset(profDay1.AddHours(23).AddMinutes(30)), 600, 3600, PowerOrigin.Estimated, "teste")
            };
            var prof = UsageCalculator.HourProfile(profSamples, profDay1, 2, 1.0);
            Check("perfil por hora: media por hora cheia, hora parcial, tomadas simultaneas contadas uma vez e hora sem registro",
                Math.Abs(prof[10].AvgKwhPerHour - 2.5 / 1.5) < 1e-6 && prof[10].DaysWithData == 2 && Math.Abs(prof[10].CoveredSeconds - 5400) < 1e-6
                && Math.Abs(prof[15].TotalKwh - 1.0) < 1e-6 && Math.Abs(prof[15].CoveredSeconds - 3600) < 1e-6 && Math.Abs(prof[15].AvgKwhPerHour - 1.0) < 1e-6
                && Math.Abs(prof[22].AvgKwhPerHour - 0.6) < 1e-6 && Math.Abs(prof[23].AvgKwhPerHour - 0.6) < 1e-6 && !prof[3].HasData,
                "10h " + F(prof[10].AvgKwhPerHour, "0.0000") + " (esperado 1,6667), 15h " + F(prof[15].AvgKwhPerHour, "0.0000") + " em " + F(prof[15].CoveredSeconds, "0") + " s, 22h "
                + F(prof[22].AvgKwhPerHour, "0.0000") + ", 23h " + F(prof[23].AvgKwhPerHour, "0.0000"));

            // contra o banco: dois registros de mentira nos dias anteriores (um deles atravessa a virada de hora)
            var profToday = DateTime.Now.Date;
            await _repo.AddAsync(new PowerSample(new DateTimeOffset(profToday.AddDays(-1).AddHours(10).AddMinutes(30)), 800, 3600, PowerOrigin.Estimated, "teste", TariffRsKwh: 2.0));
            await _repo.AddAsync(new PowerSample(new DateTimeOffset(profToday.AddDays(-2).AddHours(10).AddMinutes(15)), 1200, 900, PowerOrigin.Estimated, "teste", TariffRsKwh: 2.0));
            _chartPeriod = "profile";
            StyleChartButtons();
            UpdateChartLegend();
            await RefreshInsightsAsync();
            UpdateLayout();
            await Task.Delay(200);
            UpdateLayout();
            var profStart = profToday.AddDays(-30);
            var profRows = await _repo.GetRangeAsync(profStart, profToday);
            var perHourDb = new double[24];
            for (var d = 0; d < 30; d++)
            {
                var hoursOfDay = UsageCalculator.Hourly(profRows, profStart.AddDays(d), _settings.EffectiveRateRsKwh);
                for (var hh = 0; hh < 24; hh++) perHourDb[hh] += hoursOfDay[hh].TotalKwh;
            }
            var profDbEnergy = await _repo.GetEnergyAsync(profStart, profToday);
            var profDbKwh = profDbEnergy.EstimatedKwh + profDbEnergy.MeasuredKwh;
            var profSum = _profileAvg.Sum(b => b.TotalKwh);
            var profHoursMatch = _profileAvg.Length == 24 && Enumerable.Range(0, 24).All(hh => Math.Abs(_profileAvg[hh].TotalKwh - perHourDb[hh]) < 1e-6);
            Check("perfil por hora: a energia de cada hora bate com o banco e a soma das 24 horas com o total dos 30 dias anteriores",
                _insightsError is null && profHoursMatch && Math.Abs(profSum - profDbKwh) < 0.001 && _profileAvg[9].HasData && _profileAvg[10].HasData,
                "soma " + F(profSum, "0.0000") + " kWh x banco " + F(profDbKwh, "0.0000") + " kWh" + (_insightsError is null ? "" : ", erro: " + _insightsError));

            var profHits = _dailyCanvas.Children.OfType<System.Windows.Shapes.Rectangle>().Where(r => r.Tag is int).ToList();
            var hit10 = profHits.FirstOrDefault(r => r.Tag is int t && t == 10);
            if (hit10 is not null) OnProfileBarEnter(hit10, null!);
            var profColorsHidden = _colorButtons.All(b => b.Visibility == Visibility.Collapsed) && _chartSeparator.Visibility == Visibility.Collapsed;
            var profTipOk = _dailyTip.Text.StartsWith("10h", StringComparison.Ordinal) && _dailyTip.Text.Contains("kWh/h", StringComparison.Ordinal);
            _chartPeriod = "30d";
            StyleChartButtons();
            UpdateChartLegend();
            await RefreshInsightsAsync();
            UpdateLayout();
            Check("perfil por hora: 24 faixas com dica por hora, botoes de cor escondidos no modo e de volta ao sair dele",
                profHits.Count == 24 && profTipOk && profColorsHidden && _colorButtons.All(b => b.Visibility == Visibility.Visible)
                && _dailyBuckets.Length == 30 && _dailyCanvas.Children.Count >= 30,
                profHits.Count + " faixas, dica: " + _dailyTip.Text);

            // ----- Etapa 3: funcao da tomada e rosca "Consumo por fonte" -----
            var srcPcPlug = PlugConfig.Create("Computador", "shelly", "127.0.0.1:9");
            var srcOtherPlug = PlugConfig.Create("Monitor", "shelly", "127.0.0.1:9", role: PlugRoles.Other);
            var oneSource = new[] { new SourceTotal("PC", true, 1.0, 2.0) };
            var twoSources = new[] { new SourceTotal("PC", true, 3.0, 6.0), new SourceTotal("Monitor", false, 1.0, 2.0) };
            Check("rosca por fonte: so aparece com 2 ou mais fontes (so o PC, estimado ou numa tomada, fica escondida)",
                !SourceCardVisible(new[] { srcPcPlug }, oneSource) && SourceCardVisible(new[] { srcPcPlug, srcOtherPlug }, oneSource)
                && SourceCardVisible(new[] { srcPcPlug }, twoSources));

            var manySources = new[]
            {
                new SourceTotal("PC", true, 5.0, 10.0), new SourceTotal("A", false, 2.0, 4.0), new SourceTotal("B", false, 1.5, 3.0),
                new SourceTotal("C", false, 1.0, 2.0), new SourceTotal("D", false, 0.5, 1.0)
            };
            var slicesMany = MakeSourceSlices(manySources);
            Check("rosca por fonte: no maximo 4 fatias (as 3 maiores e \"Outras\"), percentuais somam 100 e a maior vem primeiro",
                slicesMany.Count == 4 && slicesMany[0].Name == "PC" && slicesMany[3].Name == "Outras (2)" && Math.Abs(slicesMany[3].Kwh - 1.5) < 1e-9
                && Math.Abs(slicesMany.Sum(sl => sl.Percent) - 100) < 1e-6 && Math.Abs(slicesMany[0].Percent - 50) < 1e-6,
                string.Join("; ", slicesMany.Select(sl => sl.Name + " " + F(sl.Percent, "0.0") + "%")));

            ApplySources(twoSources, true);
            UpdateLayout();
            var donutPaths = _sourceCanvas.Children.OfType<System.Windows.Shapes.Path>().Count();
            var legendText = string.Join(" | ", _sourceLegend.Children.OfType<StackPanel>().SelectMany(sp => sp.Children.OfType<TextBlock>()).Select(tb => tb.Text));
            Check("rosca por fonte: uma fatia e uma linha de legenda (kWh, R$ e %) por fonte, e o cartao fica visivel",
                _sourceCard.Visibility == Visibility.Visible && donutPaths == 2 && _sourceLegend.Children.Count == 2
                && legendText.Contains("75%", StringComparison.Ordinal) && legendText.Contains("25%", StringComparison.Ordinal)
                && legendText.Contains("3,00 kWh", StringComparison.Ordinal) && legendText.Contains("R$ 6,00", StringComparison.Ordinal),
                legendText);

            // com o banco: um "Outro aparelho" com registro hoje aparece como fonte, no ciclo e em "Hoje"
            var plugsBeforeSources = _settings.Plugs;
            await _repo.AddAsync(new PowerSample(new DateTimeOffset(DateTime.Now.AddMinutes(-5)), 100, 300, PowerOrigin.Measured, "teste",
                TariffRsKwh: 2.0, PlugId: srcOtherPlug.Id, PlugName: "Monitor"));
            _settings = _settings with { Plugs = new[] { srcPcPlug, srcOtherPlug } };
            await RefreshInsightsAsync();
            var cycleSlices = _sourceSlices;
            var cycleVisible = _sourceCard.Visibility == Visibility.Visible;
            _sourcePeriod = "today";
            StyleSourceButtons();
            await RefreshInsightsAsync();
            var todaySlices = _sourceSlices;
            _sourcePeriod = "cycle";
            StyleSourceButtons();
            _settings = _settings with { Plugs = plugsBeforeSources };
            await RefreshInsightsAsync();
            var monitorCycle = cycleSlices.FirstOrDefault(sl => sl.Name == "Monitor");
            var monitorToday = todaySlices.FirstOrDefault(sl => sl.Name == "Monitor");
            Check("rosca por fonte: o outro aparelho do banco vira fonte no ciclo e em Hoje, e a soma dos percentuais e 100",
                _insightsError is null && cycleVisible && monitorCycle is not null && monitorToday is not null
                && Math.Abs(monitorCycle.Kwh - 100 * 300 / 3_600_000.0) < 1e-9 && Math.Abs(monitorToday.Kwh - 100 * 300 / 3_600_000.0) < 1e-9
                && Math.Abs(cycleSlices.Sum(sl => sl.Percent) - 100) < 1e-6 && Math.Abs(todaySlices.Sum(sl => sl.Percent) - 100) < 1e-6,
                cycleSlices.Count + " fontes no ciclo, " + todaySlices.Count + " hoje" + (_insightsError is null ? "" : ", erro: " + _insightsError));

            var roleOtherDialog = new PlugDialog(srcOtherPlug, Array.Empty<string>(), "Monitor");
            var rolePcDialog = new PlugDialog(srcPcPlug, Array.Empty<string>(), "Computador");
            Check("janela da tomada: a funcao escolhida e guardada (Outro aparelho e Mede o PC)",
                roleOtherDialog.TryBuild(out var builtOther, out _) && builtOther.Role == PlugRoles.Other && !builtOther.MeasuresPc
                && rolePcDialog.TryBuild(out var builtPc, out _) && builtPc.Role == PlugRoles.Pc && builtPc.MeasuresPc);

            // ----- 13.18: gráfico em tempo real e rosca "Para onde vão os watts" -----
            // matemática pura (mesma cobertura do harness, sem depender de hardware)
            Check("tempo real: 7 faixas (5m a 24h); as curtas usam o buffer em memória e as longas o banco",
                LiveChartMath.Ranges.Length == 7 && LiveChartMath.RangeSpan("5m") == TimeSpan.FromMinutes(5)
                && LiveChartMath.RangeSpan("24h") == TimeSpan.FromHours(24)
                && LiveChartMath.RangeUsesBuffer("5m") && LiveChartMath.RangeUsesBuffer("30m") && !LiveChartMath.RangeUsesBuffer("1h"),
                string.Join(",", LiveChartMath.Ranges));

            var dsMany = Enumerable.Range(0, 500).Select(i => new PowerSample(
                new DateTimeOffset(new DateTime(2026, 12, 7, 10, 0, 0).AddSeconds(i * 60)), 100, 60, PowerOrigin.Estimated, "teste",
                CpuW: 40, GpuW: 30, RestW: 20, LossW: 10)).ToArray();
            var dsDown = LiveChartMath.Downsample(dsMany);
            Check("tempo real: downsample reduz 500 pontos para 200 sem mudar a média",
                dsDown.Count == 200 && dsDown.All(s => Math.Abs(s.Watts - 100) < 1e-9) && Math.Abs((dsDown[0].CpuW ?? -1) - 40) < 1e-9,
                dsDown.Count + " baldes");

            var compDay = new DateTime(2026, 12, 7, 10, 0, 0);
            var compSamples = new[]
            {
                new PowerSample(new DateTimeOffset(compDay), 120, 60, PowerOrigin.Estimated, "teste", CpuW: 50, GpuW: 30, RestW: 20, LossW: 10, ScreenW: 15),
                new PowerSample(new DateTimeOffset(compDay.AddMinutes(1)), 100, 60, PowerOrigin.Estimated, "teste", CpuW: 30, GpuW: null, RestW: null, LossW: 5, ScreenW: null),
                new PowerSample(new DateTimeOffset(compDay.AddMinutes(2)), 110, 60, PowerOrigin.Measured, "teste"),
                new PowerSample(new DateTimeOffset(compDay.AddMinutes(3)), 90, 60, PowerOrigin.Estimated, "teste", CpuW: 40, GpuW: 20, RestW: 10, LossW: 5, ScreenW: 5, InternalWatts: 8),
            };
            var compAvg = LiveChartMath.Averages(compSamples);
            var compSlices = LiveChartMath.MakeSlices(compAvg, cpuEstimated: true, gpuEstimated: false);
            Check("rosca por componente: médias ignoram registros sem o componente e as fatias somam 100",
                Math.Abs((compAvg.CpuW ?? -1) - 40) < 1e-9 && Math.Abs((compAvg.GpuW ?? -1) - 25) < 1e-9 && Math.Abs((compAvg.RestW ?? -1) - 19) < 1e-9
                && compSlices.Count == 5 && Math.Abs(compSlices.Sum(s => s.Percent) - 100) < 1e-6,
                "cpu " + F(compAvg.CpuW ?? -1, "0.0") + " gpu " + F(compAvg.GpuW ?? -1, "0.0") + " rest " + F(compAvg.RestW ?? -1, "0.0"));
            Check("rosca por componente: '(estimativa)' só onde o valor é estimado; sem componentes não há fatias",
                compSlices[0].Name == "Processador (estimativa)" && compSlices[1].Name == "Placa gráfica"
                && LiveChartMath.MakeSlices(new ComponentAverages(null, null, null, null, null), true, true).Count == 0
                && !LiveChartMath.Averages(new[] { new PowerSample(new DateTimeOffset(compDay), 100, 60, PowerOrigin.Measured, "teste") }).HasAny,
                compSlices[0].Name + " / " + compSlices[1].Name);

            // modo "Tempo real": botões e troca de modo (mesmo cartão do gráfico, sem altura nova)
            _chartPeriod = "live";
            StyleChartButtons();
            UpdateChartLegend();
            await RefreshInsightsAsync();
            UpdateLayout();
            Check("tempo real: modo e 7 botões de faixa no mesmo cartão do gráfico; no modo, as faixas aparecem e os botões de cor somem",
                _periodButtons.Count == 4 && _liveRangeButtons.Count == 7 && _liveButton is not null
                && _liveRangeButtons.All(b => b.Visibility == Visibility.Visible) && _colorButtons.All(b => b.Visibility == Visibility.Collapsed)
                && _chartTitle.Text.StartsWith("Potência na tomada em tempo real", StringComparison.Ordinal),
                _liveRangeButtons.Count + " faixas, título: " + _chartTitle.Text + (_insightsError is null ? "" : ", erro: " + _insightsError));

            // caminho do buffer: 5 amostras medidas sem componentes, nos últimos 4 min
            var bufBase = DateTime.Now.AddMinutes(-4);
            var bufTimes = Enumerable.Range(0, 5).Select(i => bufBase.AddSeconds(i * 30)).ToArray();
            for (var i = 0; i < bufTimes.Length; i++)
                _liveBuffer.Add(new PowerSample(new DateTimeOffset(bufTimes[i]), 100 + i * 5, 2, PowerOrigin.Measured, "teste"));
            _liveRange = "5m";
            await RefreshInsightsAsync();
            UpdateLayout();
            var livePoly = _dailyCanvas.Children.OfType<System.Windows.Shapes.Polyline>().FirstOrDefault();
            Check("tempo real: a linha desenha os pontos do buffer (5 min) com as amostras semeadas",
                livePoly is not null && livePoly.Points.Count >= 5 && _liveWindow.Count(s => bufTimes.Contains(s.Timestamp.LocalDateTime)) == 5,
                (livePoly?.Points.Count ?? 0) + " pontos, " + _liveWindow.Count + " amostras na janela");

            // caminho do banco: 4 registros estimados com componentes (2h, 1h, 30min e 4min atrás)
            var repoNow = DateTime.Now;
            var repoSeeds = new[]
            {
                new PowerSample(new DateTimeOffset(repoNow.AddHours(-2)), 120, 60, PowerOrigin.Estimated, "teste", CpuW: 50, GpuW: 30, RestW: 20, LossW: 10, TariffRsKwh: 2.0),
                new PowerSample(new DateTimeOffset(repoNow.AddHours(-1)), 110, 60, PowerOrigin.Estimated, "teste", CpuW: 40, GpuW: 25, RestW: 15, LossW: 8, TariffRsKwh: 2.0),
                new PowerSample(new DateTimeOffset(repoNow.AddMinutes(-30)), 100, 60, PowerOrigin.Estimated, "teste", CpuW: 30, GpuW: 20, RestW: 10, LossW: 6, TariffRsKwh: 2.0),
                new PowerSample(new DateTimeOffset(repoNow.AddMinutes(-4)), 130, 60, PowerOrigin.Estimated, "teste", CpuW: 20, GpuW: 15, RestW: 5, LossW: 4, TariffRsKwh: 2.0),
            };
            foreach (var s in repoSeeds) await _repo.AddAsync(s);
            _liveBuffer.Clear(); // sem buffer, o 24h vem do banco
            _liveRange = "24h";
            await RefreshInsightsAsync();
            UpdateLayout();
            var win24 = _liveWindow;
            var slices24 = _liveSlices;
            var donutPaths24 = _componentCanvas.Children.OfType<System.Windows.Shapes.Path>().ToList();
            var legend24 = string.Join(" | ", _componentLegend.Children.OfType<StackPanel>().SelectMany(sp => sp.Children.OfType<TextBlock>()).Select(tb => tb.Text));
            var tip24 = donutPaths24.Count > 0 ? donutPaths24[0].ToolTip?.ToString() ?? "" : "";
            Check("rosca por componente: as fatias do banco somam 100, a legenda mostra W e % e o tooltip tem média em W e %",
                slices24.Count >= 4 && Math.Abs(slices24.Sum(s => s.Percent) - 100) < 1e-6 && donutPaths24.Count == slices24.Count
                && legend24.Contains(F(slices24[0].Percent, "0") + "%", StringComparison.Ordinal) && legend24.Contains("W ·", StringComparison.Ordinal)
                && tip24.Contains("W", StringComparison.Ordinal) && tip24.Contains("%", StringComparison.Ordinal),
                legend24 + " || " + tip24);
            var earliest24 = win24.Count > 0 ? win24.Min(s => s.Timestamp.LocalDateTime) : DateTime.Now;
            _liveRange = "5m";
            await RefreshInsightsAsync();
            UpdateLayout();
            var win5 = _liveWindow;
            Check("tempo real: trocar a faixa muda a janela (24h tem amostras de 2h atrás; 5m só dos últimos 5 min)",
                win24.Count >= 4 && earliest24 <= repoNow.AddHours(-1.5) && win5.Count >= 1
                && win5.All(s => s.Timestamp.LocalDateTime >= DateTime.Now.AddMinutes(-6)),
                "24h: " + win24.Count + " amostras desde " + earliest24.ToString("HH:mm", Pt) + "; 5m: " + win5.Count + " amostras");

            // estado vazio da rosca (desenho direto, sem depender do banco): nenhuma fatia, só a mensagem
            _liveSlices = Array.Empty<ComponentSlice>();
            DrawComponentDonut();
            var emptyPaths = _componentCanvas.Children.OfType<System.Windows.Shapes.Path>().Count();
            var emptyText = string.Join(" ", _componentLegend.Children.OfType<TextBlock>().Select(tb => tb.Text));
            Check("rosca por componente: sem componentes registrados, mostra 'Sem dados ainda neste período.' e não desenha fatias",
                emptyPaths == 0 && emptyText.Contains("Sem dados ainda neste período.", StringComparison.Ordinal),
                emptyText);
            var (cpuEst, gpuEst) = ComponentEstimatedFlags();
            _liveSlices = LiveChartMath.MakeSlices(_liveAverages, cpuEst, gpuEst);
            DrawComponentDonut();

            // volta ao modo normal e limpa as amostras semeadas no buffer
            _liveBuffer.RemoveAll(s => s.Source == "teste");
            _chartPeriod = "30d";
            _liveRange = "5m";
            StyleChartButtons();
            UpdateChartLegend();
            _componentLegend.Children.Clear();
            await RefreshInsightsAsync();
            var compLegend30 = string.Join(" | ", _componentLegend.Children.OfType<StackPanel>()
                .SelectMany(sp => sp.Children.OfType<TextBlock>()).Select(tb => tb.Text));
            Check("13.25 Corrigido rosca por componente: fora do tempo real o cartao carrega e nao fica em branco",
                _componentLegend.Children.Count > 0 && compLegend30.Contains("W ·", StringComparison.Ordinal),
                compLegend30);

            // ----- Etapa 4a: diagnostico do historico da tomada -----
            var histCanned = new CannedRawSource();
            var histDialog = new HistoryDialog(histCanned, "Ryzen-PC");
            await histDialog.RunAsync();
            Check("diagnostico do historico: a janela mostra os contadores, o que a tomada recusou e o resumo, e os botoes voltam a ficar ativos",
                histCanned.Calls == 5 && histDialog.ReportText.Contains("today_energy: 1234", StringComparison.Ordinal)
                && histDialog.ReportText.Contains("recusado (error_code -1002)", StringComparison.Ordinal)
                && histDialog.ReportText.Contains("== RESUMO ==", StringComparison.Ordinal)
                && histDialog.RunButton.IsEnabled && histDialog.CopyButton.IsEnabled,
                histCanned.Calls + " pedidos");

            var histTapo = PlugConfig.Create("Ryzen-PC", "tapo", "192.168.0.5", "senha", "conta@exemplo.com");
            var histShelly = PlugConfig.Create("Monitor", "shelly", "192.168.0.6");
            var histPlugsDialog = new PlugsDialog(new[] { histTapo, histShelly });
            histPlugsDialog.PlugList.SelectedIndex = 0;
            var historyOnTapo = histPlugsDialog.HistoryButton.IsEnabled;
            histPlugsDialog.PlugList.SelectedIndex = 1;
            var historyOnShelly = histPlugsDialog.HistoryButton.IsEnabled;
            Check("diagnostico do historico: o botao so vale para tomada Tapo (ligado na Tapo, desligado na Shelly)",
                historyOnTapo && !historyOnShelly, "Tapo " + historyOnTapo + ", Shelly " + historyOnShelly);

            // ----- 13.25: restaurar historico pelo menu, pergunta unica e escolha preservada na edicao -----
            histPlugsDialog.PlugList.SelectedIndex = 0;
            var restoreOnTapo = histPlugsDialog.RestoreHistoryButton.IsEnabled;
            histPlugsDialog.PlugList.SelectedIndex = 1;
            var restoreOnShelly = histPlugsDialog.RestoreHistoryButton.IsEnabled;
            Check("13.25 restaurar historico: o botao so vale para tomada Tapo (ligado na Tapo, desligado na Shelly)",
                restoreOnTapo && !restoreOnShelly, "Tapo " + restoreOnTapo + ", Shelly " + restoreOnShelly);
            var restoreDetection25 = new HistoryDetectionResult("Ryzen-PC", 12, 40, 18.5,
                new DateTime(2026, 9, 20), new DateTime(2026, 12, 19), null);
            var restoreDialog25 = new HistoryRestoreDialog("Ryzen-PC", restoreDetection25) { Owner = this };
            Check("13.25 pergunta unica: mostra total, periodo, horas/dias e os botoes Restaurar agora e Agora nao",
                restoreDialog25.MessageText.Text.Contains("18,500 kWh", StringComparison.Ordinal)
                && restoreDialog25.MessageText.Text.Contains("20/09/2026", StringComparison.Ordinal)
                && restoreDialog25.MessageText.Text.Contains("19/12/2026", StringComparison.Ordinal)
                && restoreDialog25.MessageText.Text.Contains("sem detalhe por hora", StringComparison.Ordinal)
                && (string)restoreDialog25.RestoreButton.Content == "Restaurar agora"
                && (string)restoreDialog25.LaterButton.Content == "Agora não",
                restoreDialog25.MessageText.Text);
            var acceptedPlug25 = histTapo.WithHistoryRecoveryChoice(PlugHistoryChoices.Accepted);
            var editPlugDialog25 = new PlugDialog(acceptedPlug25, Array.Empty<string>(), acceptedPlug25.Name) { Owner = this };
            var editBuilt25 = editPlugDialog25.TryBuild(out var editedPlug25, out var editError25);
            Check("13.25 escolha: editar nome, IP, senha ou funcao preserva o sim da restauracao",
                editBuilt25 && editedPlug25.Id == acceptedPlug25.Id && editedPlug25.HistoryRecoveryAccepted,
                editError25);

            // ----- 13.15 Corrigido: botão Comprar tomada (links de afiliado, só o nome, sem preço) -----
            var buyDialog = new PlugsDialog(Array.Empty<PlugConfig>());
            Check("comprar tomada: a janela de tomadas tem o botão Comprar tomada",
                buyDialog.BuyButton is not null && (string)buyDialog.BuyButton.Content == "Comprar tomada");
            Check("comprar tomada: a lista de tomadas para comprar começa escondida",
                buyDialog.BuyPanel.Visibility == Visibility.Collapsed);
            buyDialog.BuyButton?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var buyButtons = buyDialog.BuyPanel.Children.OfType<Button>().ToList();
            Check("comprar tomada: clicar no botão mostra as 3 tomadas para comprar",
                buyDialog.BuyPanel.Visibility == Visibility.Visible && buyButtons.Count == 3, buyButtons.Count + " opções");
            Check("comprar tomada: a 1a opção é a Tapo P110 (só o nome, sem preço)",
                buyButtons.Count > 0 && (string)buyButtons[0].Content == "TP-Link Tapo P110",
                buyButtons.Count > 0 ? (string)buyButtons[0].Content : "(sem opções)");
            Check("comprar tomada: a 2a opção é a tomada Smart Life (Ekaza) (só o nome, sem preço)",
                buyButtons.Count > 1 && (string)buyButtons[1].Content == "Tomada Inteligente Wi-Fi 16A Smart Life (Ekaza)",
                buyButtons.Count > 1 ? (string)buyButtons[1].Content : "(sem 2a opção)");
            Check("comprar tomada: a 3a opção é o kit 3 SMART PLUG Tuya (só o nome, sem preço)",
                buyButtons.Count > 2 && (string)buyButtons[2].Content == "Kit 3 SMART PLUG Wi-Fi Tuya 16A",
                buyButtons.Count > 2 ? (string)buyButtons[2].Content : "(sem 3a opção)");
            var buyOpened = new List<string>();
            var buyOpenBefore = PlugsDialog.OpenUrl;
            PlugsDialog.OpenUrl = url => { buyOpened.Add(url); return true; };
            try
            {
                if (buyButtons.Count == 3)
                    foreach (var b in buyButtons) b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            finally { PlugsDialog.OpenUrl = buyOpenBefore; }
            Check("comprar tomada: clicar na Tapo P110 abre o link de afiliado dela",
                buyOpened.Count > 0 && buyOpened[0] == "https://s.shopee.com.br/70MI0fYfuM?share_channel_code=1",
                buyOpened.Count > 0 ? buyOpened[0] : "(nada aberto)");
            Check("comprar tomada: clicar na Ekaza abre o link de afiliado dela",
                buyOpened.Count > 1 && buyOpened[1] == "https://s.shopee.com.br/6VQ1PjjmWk?share_channel_code=1",
                buyOpened.Count > 1 ? buyOpened[1] : "(nada aberto)");
            Check("comprar tomada: clicar no kit Tuya abre o link de afiliado dele",
                buyOpened.Count > 2 && buyOpened[2] == "https://s.shopee.com.br/5Audpllbhg?share_channel_code=1",
                buyOpened.Count > 2 ? buyOpened[2] : "(nada aberto)");

            // ----- 13.16: atualizador automático (GitHub Releases; os testes usam HTTP de mentira, nunca tocam na rede) -----
            // 13.19: verificação em toda abertura + a cada 4 h com o app rodando (a decisão é UpdateSchedule.ShouldCheck).
            // 13.26: só asset com nome exato, só host do GitHub e só executa com o SHA256 conferindo.
            Check("atualizador: versão 13.26.1 é mais nova que a atual 13.26.0",
                UpdateChecker.IsNewer(new Version(13, 26, 1), UpdateChecker.CurrentVersion));
            Check("atualizador: versão igual (13.26.0) não é atualização",
                !UpdateChecker.IsNewer(new Version(13, 26, 0), UpdateChecker.CurrentVersion));
            Check("atualizador: versão mais antiga (13.25.0) não é atualização",
                !UpdateChecker.IsNewer(new Version(13, 25, 0), UpdateChecker.CurrentVersion));
            Check("atualizador: a tag 'v13.26.0' é lida como 13.26.0",
                UpdateChecker.TryParseVersion("v13.26.0", out var tagV) && tagV == new Version(13, 26, 0));
            Check("atualizador: a tag '13.26' (sem patch) é lida como 13.26",
                UpdateChecker.TryParseVersion("13.26", out var tag2) && tag2.Major == 13 && tag2.Minor == 26);
            Check("atualizador: tag inválida ('abc') não é lida como versão",
                !UpdateChecker.TryParseVersion("abc", out _));
            var releaseJson = "{\"tag_name\":\"v13.26.0\",\"assets\":[{\"name\":\"PowerMonitor-Setup.exe\",\"browser_download_url\":\"https://github.com/x/y/releases/download/v13.26.0/PowerMonitor-Setup.exe\"},{\"name\":\"PowerMonitor-Setup.exe.sha256\",\"browser_download_url\":\"https://github.com/x/y/releases/download/v13.26.0/PowerMonitor-Setup.exe.sha256\"}]}";
            Check("atualizador: o JSON da release traz a versão, o link do Setup.exe e o do .sha256",
                UpdateChecker.TryParseRelease(releaseJson, out var relV, out var relUrl, out var relShaUrl)
                && relV == new Version(13, 26, 0)
                && relUrl == "https://github.com/x/y/releases/download/v13.26.0/PowerMonitor-Setup.exe"
                && relShaUrl == "https://github.com/x/y/releases/download/v13.26.0/PowerMonitor-Setup.exe.sha256",
                relUrl ?? "(sem link)");
            var releaseNoAsset = "{\"tag_name\":\"v13.26.0\",\"assets\":[]}";
            Check("atualizador: release sem o Setup.exe não tem link para baixar",
                UpdateChecker.TryParseRelease(releaseNoAsset, out _, out var noUrl, out _) && noUrl is null);
            var releaseWrongName = "{\"tag_name\":\"v13.26.0\",\"assets\":[{\"name\":\"outro-instalador.exe\",\"browser_download_url\":\"https://github.com/x/y/releases/download/v13.26.0/outro-instalador.exe\"}]}";
            Check("13.26 atualizador: asset .exe com nome diferente do Setup e ignorado",
                UpdateChecker.TryParseRelease(releaseWrongName, out _, out var wrongNameUrl, out _) && wrongNameUrl is null);
            var releaseBadHost = "{\"tag_name\":\"v13.26.0\",\"assets\":[{\"name\":\"PowerMonitor-Setup.exe\",\"browser_download_url\":\"https://exemplo.invalid/PowerMonitor-Setup.exe\"}]}";
            Check("13.26 atualizador: link de download fora dos hosts do GitHub e ignorado",
                UpdateChecker.TryParseRelease(releaseBadHost, out _, out var badHostUrl, out _) && badHostUrl is null);
            var releaseNoSha = "{\"tag_name\":\"v13.26.0\",\"assets\":[{\"name\":\"PowerMonitor-Setup.exe\",\"browser_download_url\":\"https://github.com/x/y/releases/download/v13.26.0/PowerMonitor-Setup.exe\"}]}";
            Check("13.26 atualizador: release sem o .sha256 nao tem link de conferencia (nao instala)",
                UpdateChecker.TryParseRelease(releaseNoSha, out _, out var noShaSetupUrl, out var noShaUrl)
                && noShaSetupUrl is not null && noShaUrl is null);
            using var offlineClient = new HttpClient(new ThrowingHandler());
            var offline = await UpdateChecker.CheckAsync(offlineClient);
            Check("atualizador: sem internet, a verificação falha sem travar (HTTP de mentira)",
                offline.Status == UpdateChecker.CheckStatus.Failed, offline.Error ?? "");
            var fakeBytes = new byte[1234];
            new Random(7).NextBytes(fakeBytes);
            var fakeShaText = Convert.ToHexString(SHA256.HashData(fakeBytes)).ToLowerInvariant() + "  PowerMonitor-Setup.exe";
            var fakeDownloadPath = Path.Combine(Path.GetTempPath(), "pm-update-test-" + Guid.NewGuid().ToString("N")[..8] + ".exe");
            using var updateClient = new HttpClient(new UpdateFakeHandler(fakeBytes, fakeShaText));
            var downloadError26 = await UpdateChecker.DownloadAndVerifyAsync(updateClient,
                "https://github.com/x/y/releases/download/v13.26.0/PowerMonitor-Setup.exe",
                "https://github.com/x/y/releases/download/v13.26.0/PowerMonitor-Setup.exe.sha256",
                fakeDownloadPath);
            var downloadedSize = downloadError26 is null && File.Exists(fakeDownloadPath) ? new FileInfo(fakeDownloadPath).Length : -1;
            try { File.Delete(fakeDownloadPath); } catch { }
            Check("atualizador: download com HTTP de mentira e SHA256 certo grava o Setup.exe no temp",
                downloadError26 is null && downloadedSize == fakeBytes.Length,
                (downloadError26 ?? downloadedSize + " bytes"));
            var wrongHashPath = Path.Combine(Path.GetTempPath(), "pm-update-test-" + Guid.NewGuid().ToString("N")[..8] + ".exe");
            using var wrongHashClient = new HttpClient(new UpdateFakeHandler(fakeBytes, new string('0', 64) + "  PowerMonitor-Setup.exe"));
            var wrongHashError = await UpdateChecker.DownloadAndVerifyAsync(wrongHashClient,
                "https://github.com/x/y/releases/download/v13.26.0/PowerMonitor-Setup.exe",
                "https://github.com/x/y/releases/download/v13.26.0/PowerMonitor-Setup.exe.sha256",
                wrongHashPath);
            Check("13.26 atualizador: SHA256 divergente recusa e apaga o instalador baixado",
                wrongHashError is not null && wrongHashError.Contains("SHA256") && !File.Exists(wrongHashPath),
                wrongHashError ?? "(sem erro)");
            var badHostPath = Path.Combine(Path.GetTempPath(), "pm-update-test-" + Guid.NewGuid().ToString("N")[..8] + ".exe");
            var badHostError = await UpdateChecker.DownloadAndVerifyAsync(updateClient,
                "https://exemplo.invalid/PowerMonitor-Setup.exe",
                "https://exemplo.invalid/PowerMonitor-Setup.exe.sha256",
                badHostPath);
            Check("13.26 atualizador: download fora dos hosts do GitHub e recusado sem baixar",
                badHostError is not null && !File.Exists(badHostPath), badHostError ?? "(sem erro)");

            // ----- 13.19: agendamento da verificação (abertura sempre; rodando, só 4 h depois da última) -----
            var agora = new DateTime(2026, 12, 7, 21, 0, 0);
            Check("atualizador: na abertura, verifica mesmo com verificação há 1 h",
                UpdateSchedule.ShouldCheck(agora.AddHours(-1), agora, isStartup: true));
            Check("atualizador: com o app rodando, não verifica de novo 1 h depois da última",
                !UpdateSchedule.ShouldCheck(agora.AddHours(-1), agora, isStartup: false));
            Check("atualizador: com o app rodando, verifica 4 h depois da última",
                UpdateSchedule.ShouldCheck(agora.AddHours(-4), agora, isStartup: false));
            Check("atualizador: com o app rodando e nunca verificado, verifica",
                UpdateSchedule.ShouldCheck(null, agora, isStartup: false));
            Check("atualizador: com o app rodando, última verificação no futuro não dispara verificação",
                !UpdateSchedule.ShouldCheck(agora.AddHours(1), agora, isStartup: false));

            // ----- 13.20: seletor de tipo de gráfico no tempo real (Linha / Barras) -----
            var (barStep200, barW200) = LiveChartMath.BarLayout(200, 600);
            var (barStep5, barW5) = LiveChartMath.BarLayout(5, 600);
            Check("barras: 200 pontos em 600 px cabem sem sobreposição (largura ≤ passo, sem negativos); 5 pontos dão colunas largas",
                Math.Abs(barStep200 - 3) < 1e-9 && barW200 == 2 && barW200 <= barStep200 && barW200 >= 0
                && Math.Abs(barStep5 - 120) < 1e-9 && Math.Abs(barW5 - 118) < 1e-9,
                "200: passo " + F(barStep200, "0.0") + " largura " + F(barW200, "0.0") + "; 5: passo " + F(barStep5, "0.0") + " largura " + F(barW5, "0.0"));
            var (barStep1, barW1) = LiveChartMath.BarLayout(1, 600);
            var (barStep0, barW0) = LiveChartMath.BarLayout(0, 600);
            var (barStepNoW, barWNoW) = LiveChartMath.BarLayout(5, 0);
            Check("barras: 1 ponto não ocupa o canvas (largura fixa de 24 px); sem pontos ou sem largura, zero nos dois",
                Math.Abs(barW1 - 24) < 1e-9 && barStep0 == 0 && barW0 == 0 && barStepNoW == 0 && barWNoW == 0,
                "1 ponto: largura " + F(barW1, "0.0") + "; 0 pontos: passo " + F(barStep0, "0.0"));

            // persistência: padrão, valor desconhecido e ida e volta no banco
            Check("tipo do gráfico: o padrão é linha",
                new AppSettings().NormalizedLiveChartType == "line" && new AppSettings().LiveChartType == "line",
                new AppSettings().LiveChartType);
            Check("tipo do gráfico: valor desconhecido (de versão futura) volta para linha; maiúsculas e espaços não atrapalham; o antigo donut também vira linha",
                new AppSettings { LiveChartType = "pizza" }.NormalizedLiveChartType == "line"
                && new AppSettings { LiveChartType = " Bar " }.NormalizedLiveChartType == "bar"
                && new AppSettings { LiveChartType = "DONUT" }.NormalizedLiveChartType == "line",
                new AppSettings { LiveChartType = "pizza" }.NormalizedLiveChartType);
            var typeRepo = new SqlitePowerRepository(Path.Combine(Path.GetTempPath(), "pm-livetype-" + Guid.NewGuid().ToString("N")[..8] + ".db"));
            await typeRepo.InitializeAsync();
            await typeRepo.SaveAsync(new AppSettings { LiveChartType = "donut" });
            var typeLoaded = await typeRepo.LoadAsync();
            Check("tipo do gráfico: donut gravado no banco volta como linha (o valor bruto fica, o normalizado cai para line)",
                typeLoaded.LiveChartType == "donut" && typeLoaded.NormalizedLiveChartType == "line",
                typeLoaded.LiveChartType);
            var typeRepoFresh = new SqlitePowerRepository(Path.Combine(Path.GetTempPath(), "pm-livetype-" + Guid.NewGuid().ToString("N")[..8] + ".db"));
            await typeRepoFresh.InitializeAsync();
            var typeFresh = await typeRepoFresh.LoadAsync();
            Check("tipo do gráfico: banco novo (sem a chave) lê linha, o padrão",
                typeFresh.LiveChartType == "line" && typeFresh.NormalizedLiveChartType == "line",
                typeFresh.LiveChartType);

            // botões de tipo: só no modo live, 2 botões (Linha/Barras)
            _chartPeriod = "live";
            StyleChartButtons();
            var typeVisibleInLive = _liveTypeButtons.Count == 2 && _liveTypeButtons.All(b => b.Visibility == Visibility.Visible);
            _chartPeriod = "30d";
            StyleChartButtons();
            var typeHiddenOutsideLive = _liveTypeButtons.All(b => b.Visibility == Visibility.Collapsed);
            Check("tipo do gráfico: 2 botões Linha/Barras aparecem no modo live e somem no modo normal",
                typeVisibleInLive && typeHiddenOutsideLive,
                _liveTypeButtons.Count + " botões");

            // desenho: barras e linha com as amostras semeadas no buffer
            _chartPeriod = "live";
            _liveRange = "5m";
            var typeBase = DateTime.Now.AddMinutes(-4);
            var typeTimes = Enumerable.Range(0, 5).Select(i => typeBase.AddSeconds(i * 30)).ToArray();
            for (var i = 0; i < typeTimes.Length; i++)
                _liveBuffer.Add(new PowerSample(new DateTimeOffset(typeTimes[i]), 100 + i * 5, 2,
                    i < 3 ? PowerOrigin.Measured : PowerOrigin.Estimated, "teste"));
            await RefreshInsightsAsync();
            UpdateLayout();
            OnLiveTypeClick("bar");
            var barRects = _dailyCanvas.Children.OfType<System.Windows.Shapes.Rectangle>().Count();
            var barPolys = _dailyCanvas.Children.OfType<System.Windows.Shapes.Polyline>().Count();
            Check("tipo do gráfico: Barras desenha um retângulo por ponto e nenhuma linha",
                barRects >= 5 && barPolys == 0,
                barRects + " retângulos, " + barPolys + " polylines");
            OnLiveTypeClick("line");
            var lineRects = _dailyCanvas.Children.OfType<System.Windows.Shapes.Rectangle>().Count();
            var linePolys = _dailyCanvas.Children.OfType<System.Windows.Shapes.Polyline>().Count();
            Check("tipo do gráfico: Linha desenha a Polyline e nenhum retângulo; o clique salva a escolha",
                linePolys >= 1 && lineRects == 0 && _liveType == "line" && _settings.LiveChartType == "line",
                linePolys + " polylines, " + lineRects + " retângulos");
            // volta ao modo normal e limpa as amostras semeadas no buffer
            _liveBuffer.RemoveAll(s => s.Source == "teste");
            _chartPeriod = "30d";
            _liveRange = "5m";
            _liveType = "line";
            _settings = _settings with { LiveChartType = "line" };
            StyleChartButtons();
            UpdateChartLegend();
            await RefreshInsightsAsync();

            // ----- 13.21: seletor Barra/Linha na janela do dia + cor sempre AccentText no tempo real -----
            // janela do dia: padrão, valor desconhecido e ida e volta no banco
            Check("janela do dia: o padrão é barra",
                new AppSettings().NormalizedDayChartType == "bar" && new AppSettings().DayChartType == "bar",
                new AppSettings().DayChartType);
            Check("janela do dia: valor desconhecido (de versão futura) volta para barra; maiúsculas e espaços não atrapalham",
                new AppSettings { DayChartType = "pizza" }.NormalizedDayChartType == "bar"
                && new AppSettings { DayChartType = " Line " }.NormalizedDayChartType == "line"
                && new AppSettings { DayChartType = "LINE" }.NormalizedDayChartType == "line",
                new AppSettings { DayChartType = "pizza" }.NormalizedDayChartType);
            var dayTypeRepo = new SqlitePowerRepository(Path.Combine(Path.GetTempPath(), "pm-daytype-" + Guid.NewGuid().ToString("N")[..8] + ".db"));
            await dayTypeRepo.InitializeAsync();
            await dayTypeRepo.SaveAsync(new AppSettings { DayChartType = "line" });
            var dayTypeLoaded = await dayTypeRepo.LoadAsync();
            Check("janela do dia: grava linha no banco e lê linha de volta",
                dayTypeLoaded.DayChartType == "line" && dayTypeLoaded.NormalizedDayChartType == "line",
                dayTypeLoaded.DayChartType);
            var dayTypeRepoFresh = new SqlitePowerRepository(Path.Combine(Path.GetTempPath(), "pm-daytype-" + Guid.NewGuid().ToString("N")[..8] + ".db"));
            await dayTypeRepoFresh.InitializeAsync();
            var dayTypeFresh = await dayTypeRepoFresh.LoadAsync();
            Check("janela do dia: banco novo (sem a chave) lê barra, o padrão",
                dayTypeFresh.DayChartType == "bar" && dayTypeFresh.NormalizedDayChartType == "bar",
                dayTypeFresh.DayChartType);

            // janela do dia: desenho em Barra e em Linha (a janela é mostrada de verdade, como a de recuperado)
            var dayTypeHours = Enumerable.Range(0, 24)
                .Select(h => h == 13 ? new HourBucket(0.05, 0.2, 0.5) : h == 14 ? new HourBucket(0.1, 0.15, 0.5) : new HourBucket(0, 0, 0)).ToArray();
            string? dayCallbackType = null;
            var dayBarDialog = new DayDialog(new DateTime(2026, 12, 7), dayTypeHours, "bar", t => dayCallbackType = t) { Owner = this };
            dayBarDialog.Show();
            await Task.Delay(300);
            dayBarDialog.UpdateLayout();
            Check("janela do dia: Barra desenha retângulos e nenhuma linha; o botão Barras fica ativo",
                dayBarDialog.ChartType == "bar" && dayBarDialog.BarCount == 4 && dayBarDialog.LineCount == 0
                && dayBarDialog.BarButton.Style == (Style)dayBarDialog.FindResource("AccentButton"),
                dayBarDialog.BarCount + " retângulos, " + dayBarDialog.LineCount + " polylines");
            dayBarDialog.SetChartType("line");
            dayBarDialog.UpdateLayout();
            Check("janela do dia: Linha desenha a Polyline e nenhum retângulo; a dica muda e o clique avisa a mudança",
                dayBarDialog.ChartType == "line" && dayBarDialog.LineCount == 1 && dayBarDialog.BarCount == 0
                && dayBarDialog.TipText.Text.Contains("sobre o gráfico", StringComparison.Ordinal)
                && dayCallbackType == "line"
                && dayBarDialog.LineButton.Style == (Style)dayBarDialog.FindResource("AccentButton"),
                dayBarDialog.LineCount + " polyline, " + dayBarDialog.BarCount + " retângulos");
            dayBarDialog.SetChartType("bar");
            dayBarDialog.UpdateLayout();
            Check("janela do dia: voltar para Barra redesenha as barras e avisa de novo",
                dayBarDialog.ChartType == "bar" && dayBarDialog.BarCount == 4 && dayBarDialog.LineCount == 0 && dayCallbackType == "bar",
                dayBarDialog.BarCount + " retângulos");
            dayBarDialog.Close();
            var dayLineDialog = new DayDialog(new DateTime(2026, 12, 7), dayTypeHours, "line") { Owner = this };
            dayLineDialog.Show();
            await Task.Delay(300);
            dayLineDialog.UpdateLayout();
            Check("janela do dia: construtor com linha já abre em linha",
                dayLineDialog.ChartType == "line" && dayLineDialog.LineCount == 1 && dayLineDialog.BarCount == 0,
                dayLineDialog.LineCount + " polyline");
            dayLineDialog.Close();

            // cor da linha do tempo real: só o valor guardado no banco (a UI não usa mais — o desenho é sempre AccentText)
            Check("cor da linha: o padrão é AccentText",
                new AppSettings().LiveLineColor == "AccentText",
                new AppSettings().LiveLineColor);
            var colorRepo = new SqlitePowerRepository(Path.Combine(Path.GetTempPath(), "pm-linecolor-" + Guid.NewGuid().ToString("N")[..8] + ".db"));
            await colorRepo.InitializeAsync();
            await colorRepo.SaveAsync(new AppSettings { LiveLineColor = "WarnText" });
            var colorLoaded = await colorRepo.LoadAsync();
            Check("cor da linha: grava WarnText no banco e lê WarnText de volta",
                colorLoaded.LiveLineColor == "WarnText",
                colorLoaded.LiveLineColor);
            var colorRepoFresh = new SqlitePowerRepository(Path.Combine(Path.GetTempPath(), "pm-linecolor-" + Guid.NewGuid().ToString("N")[..8] + ".db"));
            await colorRepoFresh.InitializeAsync();
            var colorFresh = await colorRepoFresh.LoadAsync();
            Check("cor da linha: banco novo (sem a chave) lê AccentText, o padrão",
                colorFresh.LiveLineColor == "AccentText",
                colorFresh.LiveLineColor);

            // cor da linha: desenho da linha e das barras com as amostras semeadas no buffer —
            // mesmo com WarnText guardado no banco, o desenho usa sempre AccentText (padrão)
            _chartPeriod = "live";
            _liveRange = "5m";
            _settings = _settings with { LiveLineColor = "WarnText" };
            var colorBase = DateTime.Now.AddMinutes(-4);
            var colorTimes = Enumerable.Range(0, 5).Select(i => colorBase.AddSeconds(i * 30)).ToArray();
            for (var i = 0; i < colorTimes.Length; i++)
                _liveBuffer.Add(new PowerSample(new DateTimeOffset(colorTimes[i]), 100 + i * 5, 2, PowerOrigin.Measured, "teste"));
            await RefreshInsightsAsync();
            UpdateLayout();
            var colorPoly = _dailyCanvas.Children.OfType<System.Windows.Shapes.Polyline>().FirstOrDefault();
            var colorDefaultBrush = (SolidColorBrush)FindResource("AccentText");
            Check("cor da linha: a Polyline do tempo real usa sempre AccentText, mesmo com WarnText guardado",
                colorPoly?.Stroke is SolidColorBrush { Color: var polyColor } && polyColor == colorDefaultBrush.Color,
                colorPoly?.Stroke?.ToString() ?? "(sem polyline)");
            OnLiveTypeClick("bar");
            var colorRects = _dailyCanvas.Children.OfType<System.Windows.Shapes.Rectangle>().ToArray();
            Check("cor da linha: as barras do tempo real usam sempre AccentText, mesmo com WarnText guardado",
                colorRects.Length >= 5 && colorRects.All(r => r.Fill is SolidColorBrush { Color: var rectColor } && rectColor == colorDefaultBrush.Color),
                colorRects.Length + " retângulos");

            // volta ao modo normal e limpa as amostras semeadas no buffer
            _liveBuffer.RemoveAll(s => s.Source == "teste");
            _chartPeriod = "30d";
            _liveRange = "5m";
            _liveType = "line";
            _settings = _settings with { LiveChartType = "line", LiveLineColor = "AccentText" };
            StyleChartButtons();
            await RefreshInsightsAsync();

            // ----- 13.22: tema Automático + explicação do cálculo + exportar CSV + comparação com a conta -----
            var savedSettings22 = _settings;

            // tema automático: padrão, valor desconhecido e ida e volta no banco
            Check("tema automático: o padrão é Automático (null)",
                new AppSettings().NormalizedTheme is null && new AppSettings().Theme is null);
            Check("tema automático: valor desconhecido volta para Automático; maiúsculas e espaços não atrapalham",
                new AppSettings { Theme = "banana" }.NormalizedTheme is null
                && new AppSettings { Theme = " Light " }.NormalizedTheme == "light"
                && new AppSettings { Theme = "DARK" }.NormalizedTheme == "dark",
                new AppSettings { Theme = "banana" }.NormalizedTheme ?? "(null)");
            var themeRepo = new SqlitePowerRepository(Path.Combine(Path.GetTempPath(), "pm-theme-" + Guid.NewGuid().ToString("N")[..8] + ".db"));
            await themeRepo.InitializeAsync();
            await themeRepo.SaveAsync(new AppSettings { Theme = "light" });
            var themeLoaded = await themeRepo.LoadAsync();
            Check("tema automático: grava Claro no banco e lê Claro de volta",
                themeLoaded.Theme == "light" && themeLoaded.NormalizedTheme == "light",
                themeLoaded.Theme ?? "(null)");
            await themeRepo.SaveAsync(new AppSettings { Theme = null });
            var themeAutoLoaded = await themeRepo.LoadAsync();
            Check("tema automático: grava Automático (null) no banco e lê null de volta",
                themeAutoLoaded.Theme is null && themeAutoLoaded.NormalizedTheme is null,
                themeAutoLoaded.Theme ?? "(null)");
            var themeRepoFresh = new SqlitePowerRepository(Path.Combine(Path.GetTempPath(), "pm-theme-" + Guid.NewGuid().ToString("N")[..8] + ".db"));
            await themeRepoFresh.InitializeAsync();
            var themeFresh = await themeRepoFresh.LoadAsync();
            Check("tema automático: banco novo (sem a chave) lê null, o padrão",
                themeFresh.Theme is null && themeFresh.NormalizedTheme is null);

            // tema automático: os 3 botões marcam a escolha (o ativo ganha o estilo de destaque)
            ApplyTheme("dark", false);
            var themeDarkActive = ThemeDarkButton.Style == (Style)FindResource("AccentButton")
                && ThemeAutoButton.Style == (Style)FindResource("SoftButton")
                && (string)ThemeAutoButton.Tag == "auto" && (string)ThemeLightButton.Tag == "light" && (string)ThemeDarkButton.Tag == "dark";
            ApplyTheme(null, false);
            var themeAutoActive = ThemeAutoButton.Style == (Style)FindResource("AccentButton")
                && ThemeLightButton.Style == (Style)FindResource("SoftButton");
            ApplyTheme(_settings.NormalizedTheme, false);
            Check("tema automático: os 3 botões existem e o ativo é o da escolha (Escuro, depois Automático)",
                themeDarkActive && themeAutoActive);

            // ----- 13.23: alto contraste -----
            var hcDict = new ResourceDictionary { Source = new Uri("pack://application:,,,/Themes/HighContrast.xaml", UriKind.Absolute) };
            Check("alto contraste: o dicionário carrega com as 25 chaves",
                hcDict.Count == 25 && hcDict.Contains("BgCard") && hcDict.Contains("TextPrimary") && hcDict.Contains("AccentText"),
                hcDict.Count + " chaves");
            Check("alto contraste: texto branco 21:1 e destaque dourado",
                hcDict["TextPrimary"] is SolidColorBrush { Color: var hcText } && hcText == Colors.White
                && hcDict["AccentText"] is SolidColorBrush { Color: var hcAccent } && hcAccent == Color.FromRgb(0xFF, 0xD7, 0x00)
                && hcDict["BgCard"] is SolidColorBrush { Color: var hcBg } && hcBg == Colors.Black);
            Check("alto contraste: NormalizedTheme aceita contrast",
                new AppSettings { Theme = "contrast" }.NormalizedTheme == "contrast"
                && new AppSettings { Theme = " CONTRAST " }.NormalizedTheme == "contrast");
            ApplyTheme("contrast", false);
            var hcContrastActive = ThemeContrastButton.Style == (Style)FindResource("AccentButton")
                && ThemeAutoButton.Style == (Style)FindResource("SoftButton")
                && Application.Current.Resources["BgCard"] is SolidColorBrush { Color: var hcCard } && hcCard == Colors.Black
                && Application.Current.Resources["TextPrimary"] is SolidColorBrush { Color: var hcFg } && hcFg == Colors.White;
            var hcBar = TitleBarTheme.IsDark(this);
            var hcIcon = _iconName;
            Check("alto contraste: ApplyTheme troca as cores e marca o botão",
                hcContrastActive);
            Check("alto contraste: barra de título e ícone acompanham",
                (hcBar is null || hcBar == true) && hcIcon == "Contraste" && Icon is not null,
                $"barra={hcBar} icone={hcIcon}");
            await themeRepo.SaveAsync(new AppSettings { Theme = "contrast" });
            var hcLoaded = await themeRepo.LoadAsync();
            Check("alto contraste: grava no banco e lê de volta",
                hcLoaded.Theme == "contrast" && hcLoaded.NormalizedTheme == "contrast",
                hcLoaded.Theme ?? "(null)");
            ApplyTheme(null, false);
            Check("alto contraste: voltar para Automático desmarca o botão",
                ThemeAutoButton.Style == (Style)FindResource("AccentButton")
                && ThemeContrastButton.Style == (Style)FindResource("SoftButton"));
            ApplyTheme(_settings.NormalizedTheme, false);

            // ----- 13.23: tamanho da fonte -----
            Check("fonte: o padrão é 100%",
                new AppSettings().NormalizedFontScalePercent == 100);
            Check("fonte: valor desconhecido volta para o passo mais próximo",
                new AppSettings { FontScalePercent = 120 }.NormalizedFontScalePercent == 115
                && new AppSettings { FontScalePercent = 200 }.NormalizedFontScalePercent == 130
                && new AppSettings { FontScalePercent = 50 }.NormalizedFontScalePercent == 90
                && new AppSettings { FontScalePercent = 107 }.NormalizedFontScalePercent == 100);
            var fontRepo23 = new SqlitePowerRepository(Path.Combine(Path.GetTempPath(), "pm-font-23-" + Guid.NewGuid().ToString("N")[..8] + ".db"));
            await fontRepo23.InitializeAsync();
            await fontRepo23.SaveAsync(new AppSettings { FontScalePercent = 115 });
            var fontLoaded23 = await fontRepo23.LoadAsync();
            Check("fonte: grava 115 no banco e lê 115 de volta",
                fontLoaded23.FontScalePercent == 115 && fontLoaded23.NormalizedFontScalePercent == 115,
                fontLoaded23.FontScalePercent.ToString(CultureInfo.InvariantCulture));
            var fontRepoFresh23 = new SqlitePowerRepository(Path.Combine(Path.GetTempPath(), "pm-font-23-" + Guid.NewGuid().ToString("N")[..8] + ".db"));
            await fontRepoFresh23.InitializeAsync();
            var fontFresh23 = await fontRepoFresh23.LoadAsync();
            Check("fonte: banco novo (sem a chave) lê 100, o padrão",
                fontFresh23.FontScalePercent == 100 && fontFresh23.NormalizedFontScalePercent == 100);
            var comfortableBefore23 = _comfortable;
            ApplyDensity(false);
            ApplyFontScale(130);
            var fs12At130 = Application.Current.Resources["Fs12"] is double fs12v ? fs12v : -1;
            var denBigAt130 = Application.Current.Resources["DenBigFont"] is double denBigV ? denBigV : -1;
            var denStatAt130 = Application.Current.Resources["DenStatFont"] is double denStatV ? denStatV : -1;
            Check("fonte: aplicar 130 reescreve os recursos (Fs12, DenBigFont e DenStatFont)",
                Math.Abs(fs12At130 - 15.6) < 0.01 && Math.Abs(denBigAt130 - 39.0) < 0.01 && Math.Abs(denStatAt130 - 19.5) < 0.01,
                $"Fs12={fs12At130} DenBig={denBigAt130} DenStat={denStatAt130}");
            ApplyDensity(comfortableBefore23);
            ApplyFontScale(100);
            var savedSettings23 = _settings;
            _settings = _settings with { FontScalePercent = 115 };
            ApplySettingsToUi();
            var fontBoxShows115 = FontScaleBox.SelectedItem is ComboBoxItem { Tag: string fontTag115 } && fontTag115 == "115";
            _settings = savedSettings23;
            ApplySettingsToUi();
            Check("fonte: o seletor existe com os 4 passos e mostra o passo salvo",
                FontScaleBox.Items.Count == 4 && fontBoxShows115);

            // ----- 13.23: sugestão de alto contraste na primeira abertura -----
            Check("acessibilidade: sugere só com Windows em alto contraste e sem tema escolhido",
                ContrastSuggestion.ShouldSuggestContrast(true, null)
                && !ContrastSuggestion.ShouldSuggestContrast(true, "contrast")
                && !ContrastSuggestion.ShouldSuggestContrast(false, null)
                && ContrastSuggestion.ShouldSuggestContrast(true, "dark"));
            var welcome23 = new WelcomeWindow(new AppSettings(), false);
            Check("acessibilidade: a janela de boas-vindas traz o aviso escondido por padrão",
                welcome23.ContrastSuggestionPanel.Visibility == Visibility.Collapsed);
            welcome23.UseContrastSuggestion();
            Check("acessibilidade: aceitar a sugestão na boas-vindas grava contrast",
                welcome23.Result.Theme == "contrast"
                && welcome23.ContrastSuggestionPanel.Visibility == Visibility.Collapsed
                && welcome23.ContrastAppliedText.Visibility == Visibility.Visible);

            // explicação do cálculo: o diálogo mostra a conta passo a passo
            var costSettings = new AppSettings { TariffRsKwh = 1.02, ActiveFlag = "yellow", IcmsPercent = 18, PisCofinsPercent = 5.95 };
            var costDialog = new CostExplanationDialog(costSettings, 100, 134.70, true);
            Check("custo: o diálogo mostra tarifa, bandeira, ICMS, PIS/COFINS e a tarifa efetiva",
                costDialog.TariffText.Text == "R$ 1,0200 por kWh"
                && costDialog.FlagText.Text.StartsWith("+ R$ 0,018", StringComparison.Ordinal)
                && costDialog.IcmsText.Text == "18%" && costDialog.PisText.Text == "5,95%"
                && costDialog.EffectiveText.Text.Contains("1,347", StringComparison.Ordinal)
                && costDialog.FormulaText.Text.Contains("1,0200", StringComparison.Ordinal)
                && costDialog.FormulaText.Text.Contains("18%", StringComparison.Ordinal),
                costDialog.EffectiveText.Text);
            Check("custo: com medições no ciclo, o diálogo mostra a conta do ciclo",
                costDialog.CyclePanel.Visibility == Visibility.Visible
                && costDialog.CycleText.Text.Contains("100,00 kWh", StringComparison.Ordinal)
                && costDialog.CycleText.Text.Contains("R$ 134,70", StringComparison.Ordinal),
                costDialog.CycleText.Text);
            var costNoData = new CostExplanationDialog(costSettings, 0, 0, false);
            Check("custo: sem medições no ciclo, o bloco do ciclo some",
                costNoData.CyclePanel.Visibility == Visibility.Collapsed);
            var costFinal = new CostExplanationDialog(new AppSettings { TariffRsKwh = 1.5, RateIncludesAll = true }, 0, 0, false);
            Check("custo: no modo valor final, mostra só o valor final sem detalhamento",
                costFinal.FinalModeText.Visibility == Visibility.Visible
                && costFinal.FinalModeText.Text.Contains("1,5000", StringComparison.Ordinal)
                && costFinal.BreakdownPanel.Visibility == Visibility.Collapsed,
                costFinal.FinalModeText.Text);
            Check("custo: o valor do painel é clicável (mão e dica)",
                CycleCostText.Cursor == Cursors.Hand
                && CycleCostText.ToolTip is string costTip && costTip.Contains("Clique", StringComparison.Ordinal),
                CycleCostText.ToolTip?.ToString() ?? "");

            // exportar CSV: conteúdo, janelas do período, aviso sem dados e gravação
            var csvRows = new[]
            {
                new PowerSample(new DateTimeOffset(2026, 12, 8, 10, 30, 0, TimeSpan.FromHours(-3)), 100, 60, PowerOrigin.Measured, "Tomada",
                    CpuW: 40.5, TariffRsKwh: 1.3197, PlugId: "p1", PlugName: "Tapo P110"),
                new PowerSample(new DateTimeOffset(2026, 12, 8, 10, 31, 0, TimeSpan.FromHours(-3)), 0, 60, PowerOrigin.Estimated, "PC", ScreenW: 19.7, OnBattery: true),
            };
            var csvText = CsvExport.BuildCsv(csvRows);
            var csvLines = csvText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            Check("csv: o cabeçalho tem as 15 colunas e uma linha sai com os valores certos",
                csvLines.Length == 3 && csvLines[0] == CsvExport.Header
                && csvLines[1].Contains("100", StringComparison.Ordinal) && csvLines[1].Contains("medido", StringComparison.Ordinal)
                && csvLines[1].Contains("Tapo P110", StringComparison.Ordinal) && csvLines[2].Contains("sim", StringComparison.Ordinal),
                csvLines.Length + " linhas");
            var csvNow = DateTime.Now;
            _chartPeriod = "30d";
            var csvRange30 = CurrentChartRange(csvNow);
            _chartPeriod = "month";
            var csvRangeMonth = CurrentChartRange(csvNow);
            _chartPeriod = "live";
            _liveRange = "1h";
            var csvRangeLive = CurrentChartRange(csvNow);
            _chartPeriod = "30d";
            _liveRange = "5m";
            Check("csv: o período 30 dias, o mês e o tempo real devolvem as janelas certas",
                (csvRange30.To - csvRange30.From).TotalDays == 30
                && csvRangeMonth.From.Day == 1 && csvRangeMonth.To == csvRangeMonth.From.AddMonths(1)
                && Math.Abs((csvRangeLive.To - csvRangeLive.From).TotalHours - 1) < 0.01,
                (csvRange30.To - csvRange30.From).TotalDays + " dias, mês de " + csvRangeMonth.From.ToString("dd/MM", Pt));
            var csvEmpty = await ExportRangeAsync(new DateTime(2020, 1, 1), new DateTime(2020, 1, 2), "teste");
            Check("csv: sem registros no período, avisa na dica em vez de exportar",
                csvEmpty == false && _dailyTip.Text.Contains("Sem registros", StringComparison.Ordinal),
                _dailyTip.Text);
            _dailyTip.Text = _dailyTipDefault;
            var csvPath = Path.Combine(Path.GetTempPath(), "pm-csv-" + Guid.NewGuid().ToString("N")[..8] + ".csv");
            var csvWritten = await ExportCsvToFile(csvRows, csvPath);
            var csvFileText = await File.ReadAllTextAsync(csvPath);
            Check("csv: gravar num arquivo temporário escreve cabeçalho + linhas",
                csvWritten == 2 && csvFileText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length == 3
                && csvFileText.StartsWith(CsvExport.Header, StringComparison.Ordinal),
                csvWritten + " linhas");
            var csvFormulaText = CsvExport.BuildCsv(new[]
            {
                new PowerSample(new DateTimeOffset(2026, 12, 8, 10, 32, 0, TimeSpan.FromHours(-3)), 10, 60, PowerOrigin.Measured, "=2+2",
                    PlugId: "+cmd", PlugName: "@SUM(A1:A9)"),
                new PowerSample(new DateTimeOffset(2026, 12, 8, 10, 33, 0, TimeSpan.FromHours(-3)), 10, 60, PowerOrigin.Measured, "-2+2",
                    PlugName: "Tomada normal"),
            });
            Check("13.26 csv: nome comecando com = + - @ nao vira formula na planilha",
                csvFormulaText.Contains("'=2+2", StringComparison.Ordinal)
                && csvFormulaText.Contains("'+cmd", StringComparison.Ordinal)
                && csvFormulaText.Contains("'@SUM(A1:A9)", StringComparison.Ordinal)
                && csvFormulaText.Contains("'-2+2", StringComparison.Ordinal)
                && csvFormulaText.Contains("Tomada normal", StringComparison.Ordinal)
                && !csvFormulaText.Contains("'Tomada", StringComparison.Ordinal));
            Check("csv: o botão Exportar CSV existe na barra do gráfico",
                _exportCsvButton is not null && (string)_exportCsvButton.Content == "Exportar CSV");

            // comparação com a conta: ApplyTo, ida e volta no banco e o cartão
            var billParsed22 = new BillImportResult
            {
                DistributorId = "edp", DistributorName = "EDP", ConsumptionKwh = 228,
                PreviousReadingDate = new DateTime(2026, 9, 18), LastReadingDate = new DateTime(2026, 10, 20),
            };
            var billApplied = billParsed22.ApplyTo(new AppSettings());
            Check("conta: ApplyTo guarda kWh e ciclo da conta importada",
                billApplied.ImportedBillKwh == 228 && billApplied.ImportedBillCycleStart == new DateTime(2026, 9, 18)
                && billApplied.ImportedBillCycleEnd == new DateTime(2026, 10, 20) && billApplied.HasImportedBill,
                billApplied.ImportedBillKwh + " kWh");
            var billRepo = new SqlitePowerRepository(Path.Combine(Path.GetTempPath(), "pm-bill-" + Guid.NewGuid().ToString("N")[..8] + ".db"));
            await billRepo.InitializeAsync();
            await billRepo.SaveAsync(billApplied);
            var billLoaded = await billRepo.LoadAsync();
            Check("conta: grava no banco e lê de volta",
                billLoaded.ImportedBillKwh == 228 && billLoaded.ImportedBillCycleStart == new DateTime(2026, 9, 18)
                && billLoaded.ImportedBillCycleEnd == new DateTime(2026, 10, 20) && billLoaded.HasImportedBill,
                billLoaded.ImportedBillKwh + " kWh");
            var billRepoFresh = new SqlitePowerRepository(Path.Combine(Path.GetTempPath(), "pm-bill-" + Guid.NewGuid().ToString("N")[..8] + ".db"));
            await billRepoFresh.InitializeAsync();
            var billFresh = await billRepoFresh.LoadAsync();
            Check("conta: banco novo (sem a conta) não tem comparação",
                billFresh.ImportedBillKwh is null && billFresh.HasImportedBill == false);
            _settings = _settings with { ImportedBillKwh = null, ImportedBillCycleStart = null, ImportedBillCycleEnd = null };
            await LoadBillComparisonAsync();
            Check("conta: sem conta importada o cartão some",
                _billCard.Visibility == Visibility.Collapsed);
            _settings = _settings with
            {
                ImportedBillKwh = 228,
                ImportedBillCycleStart = new DateTime(2020, 1, 5),
                ImportedBillCycleEnd = new DateTime(2020, 2, 4),
            };
            await LoadBillComparisonAsync();
            var billBodyText = string.Join(" ", _billBody.Children.OfType<TextBlock>().Select(t => t.Text));
            Check("conta: com conta e sem medições no ciclo, mostra a conta e diz que não há medições",
                _billCard.Visibility == Visibility.Visible
                && billBodyText.Contains("228 kWh", StringComparison.Ordinal)
                && billBodyText.Contains("Sem medições", StringComparison.Ordinal),
                billBodyText);
            Check("conta: a cobertura é a fração do kWh da conta (114 de 228 = 50%)",
                BillComparison.CoveragePercent(114, 228) == 50 && BillComparison.CoveragePercent(50, null) is null,
                BillComparison.CoveragePercent(114, 228)?.ToString("0", Pt) + "%");
            _settings = savedSettings22;
            await LoadBillComparisonAsync();
            StyleChartButtons();

            // ----- 13.24: rosca "Para onde vão os watts" no desktop medido por tomada -----
            // matemática pura + caminho dos dados (mesma cobertura do harness, sem depender de hardware):
            // o breakdown estimado é reescalado para o total medido e anexado à leitura medida.
            var t0_24 = new DateTime(2026, 12, 8, 10, 0, 0);
            var estMedido24 = WallPowerCalculator.Compute(t0_24, 60, "estimado (uso x TDP)", 40, "estimado (GPU sem sensor)", 20, 0.8);
            var rescaled24 = MeasuredBreakdown.Rescale(300, estMedido24);
            Check("rosca no medido: reescala soma o total medido (parede estimada 150 W → medido 300 W, fator 2)",
                rescaled24 is not null
                && Math.Abs(rescaled24.CpuW - 120) < 1e-9 && Math.Abs(rescaled24.GpuW - 80) < 1e-9
                && Math.Abs(rescaled24.RestW - 40) < 1e-9 && Math.Abs(rescaled24.LossW - 60) < 1e-9
                && Math.Abs(rescaled24.CpuW + rescaled24.GpuW + rescaled24.RestW + rescaled24.LossW + rescaled24.ScreenW + rescaled24.ChargeW - 300) < 1e-9,
                "cpu " + F(rescaled24?.CpuW ?? -1, "0.0") + " gpu " + F(rescaled24?.GpuW ?? -1, "0.0") + " perda " + F(rescaled24?.LossW ?? -1, "0.0"));
            var rescaledLow24 = MeasuredBreakdown.Rescale(100, estMedido24);
            Check("rosca no medido: LossW é o resíduo (medido − componentes reescalados) e as fatias somam o medido",
                rescaledLow24 is not null
                && Math.Abs(rescaledLow24.LossW - (100 - (rescaledLow24.CpuW + rescaledLow24.GpuW + rescaledLow24.RestW + rescaledLow24.ScreenW + rescaledLow24.ChargeW))) < 1e-9
                && Math.Abs(rescaledLow24.CpuW + rescaledLow24.GpuW + rescaledLow24.RestW + rescaledLow24.LossW + rescaledLow24.ScreenW + rescaledLow24.ChargeW - 100) < 1e-9
                && Math.Abs(rescaledLow24.CpuW - 40) < 1e-9,
                "perda " + F(rescaledLow24?.LossW ?? -1, "0.00") + " W de 100 W medidos");
            Check("rosca no medido: o breakdown reescalado preserva as fontes 'estimado' (é o que marca '(estimativa)')",
                rescaled24 is not null && rescaled24.CpuSource == "estimado (uso x TDP)" && rescaled24.GpuSource == "estimado (GPU sem sensor)",
                (rescaled24?.CpuSource ?? "") + " / " + (rescaled24?.GpuSource ?? ""));
            var snapMedido24 = new EngineSnapshot(t0_24, Array.Empty<PlugStatus>(), 300, PowerOrigin.Measured, rescaled24, "Tomadas");
            var aggMedido24 = new SampleAggregator(10);
            aggMedido24.Add(new PowerReading(t0_24, 300, PowerOrigin.Measured, rescaled24), "Tomada");
            aggMedido24.Add(new PowerReading(t0_24.AddSeconds(2), 300, PowerOrigin.Measured, rescaled24), "Tomada");
            var sampleMedido24 = aggMedido24.Flush();
            Check("rosca no medido: breakdown anexado à leitura medida e ao snapshot vai para a amostra gravada (origem Medido)",
                snapMedido24.Origin == PowerOrigin.Measured && snapMedido24.Breakdown is not null && snapMedido24.TotalWatts == 300
                && sampleMedido24 is { Origin: PowerOrigin.Measured } && Math.Abs(sampleMedido24.Watts - 300) < 1e-9
                && Math.Abs((sampleMedido24.CpuW ?? -1) - 120) < 1e-9 && Math.Abs((sampleMedido24.GpuW ?? -1) - 80) < 1e-9
                && Math.Abs((sampleMedido24.RestW ?? -1) - 40) < 1e-9 && Math.Abs((sampleMedido24.LossW ?? -1) - 60) < 1e-9,
                "amostra: " + F(sampleMedido24?.Watts ?? -1, "0") + " W, cpu " + F(sampleMedido24?.CpuW ?? -1, "0.0"));
            var avgMedido24 = sampleMedido24 is null
                ? new ComponentAverages(null, null, null, null, null)
                : LiveChartMath.Averages(new[] { sampleMedido24 });
            var slicesMedido24 = LiveChartMath.MakeSlices(avgMedido24, cpuEstimated: true, gpuEstimated: true);
            Check("rosca no medido: fatias do medido com '(estimativa)' em CPU/GPU e percentuais somando 100",
                slicesMedido24.Count == 4 && slicesMedido24[0].Name == "Processador (estimativa)"
                && slicesMedido24[1].Name == "Placa gráfica (estimativa)"
                && Math.Abs(slicesMedido24.Sum(s => s.Percent) - 100) < 1e-6,
                string.Join(" | ", slicesMedido24.Select(s => s.Name + " " + F(s.Percent, "0") + "%")));
            var noBreakdown24 = new PowerReading(t0_24, 150, PowerOrigin.Estimated);
            Check("rosca no medido: estimador sem breakdown → sem componentes (rosca vazia, sem regressão)",
                MeasuredBreakdown.Rescale(300, noBreakdown24) is null);
            var emptyAvg24 = LiveChartMath.Averages(new[] { new PowerSample(new DateTimeOffset(t0_24), 300, 60, PowerOrigin.Measured, "teste") });
            var emptySlices24 = LiveChartMath.MakeSlices(emptyAvg24, true, true);
            Check("rosca no medido: amostras medidas sem componentes → rosca vazia como hoje",
                emptyAvg24.HasAny == false && emptySlices24.Count == 0);
            var aggA24 = new SampleAggregator(10);
            var aggB24 = new SampleAggregator(10);
            aggA24.Add(new PowerReading(t0_24, 200, PowerOrigin.Measured, rescaled24), "Tomada A");
            aggA24.Add(new PowerReading(t0_24.AddSeconds(2), 200, PowerOrigin.Measured, rescaled24), "Tomada A");
            aggB24.Add(new PowerReading(t0_24, 100, PowerOrigin.Measured), "Tomada B");
            aggB24.Add(new PowerReading(t0_24.AddSeconds(2), 100, PowerOrigin.Measured), "Tomada B");
            var sampleA24 = aggA24.Flush();
            var sampleB24 = aggB24.Flush();
            var avgMulti24 = sampleA24 is null || sampleB24 is null
                ? new ComponentAverages(null, null, null, null, null)
                : LiveChartMath.Averages(new[] { sampleA24, sampleB24 });
            Check("rosca no medido: duas tomadas no PC — o breakdown vai só para a primeira e a média não dobra",
                Math.Abs((sampleA24?.CpuW ?? -1) - 120) < 1e-9 && sampleB24?.CpuW is null
                && Math.Abs((avgMulti24.CpuW ?? -1) - 120) < 1e-9,
                "tomada A cpu " + F(sampleA24?.CpuW ?? -1, "0.0") + ", média cpu " + F(avgMulti24.CpuW ?? -1, "0.0"));
            var battEst24 = WallPowerCalculator.Compute(t0_24, 60, "estimado (uso x TDP)", 40, "estimado (GPU sem sensor)", 20, 0.8) with { OnBattery = true };
            Check("rosca no medido: estimador na bateria não vira breakdown (a estimativa é de descarga, não de parede)",
                MeasuredBreakdown.Rescale(300, battEst24) is null);

            // ----- Etapa 4b: recuperar o historico da tomada -----
            var recRepo = new SqlitePowerRepository(Path.Combine(Path.GetTempPath(), "pm-recuperar-" + Guid.NewGuid().ToString("N")[..8] + ".db"));
            await recRepo.InitializeAsync();
            var recPlug = PlugConfig.Create("Geladeira", "tapo", "192.168.0.9", "senha", "conta@exemplo.com", PlugRoles.Other)
                .WithHistoryRecoveryChoice(PlugHistoryChoices.Accepted);
            var recNow = DateTimeOffset.Now;
            var recSource = new HourlyRawSource(recNow);
            var recFirst = await PlugHistoryImporter.RecoverAsync(recRepo, new[] { recPlug }, id => id == recPlug.Id ? recSource : null, recNow, 2.0);
            var recSecond = await PlugHistoryImporter.RecoverAsync(recRepo, new[] { recPlug }, id => id == recPlug.Id ? recSource : null, recNow, 2.0);
            var recExpectedHours = 6 * 24 + recNow.Hour;
            var recRows = await recRepo.GetRangeAsync(recNow.Date.AddDays(-6), recNow.Date.AddDays(1));
            Check("recuperar historico: a primeira rodada completa as horas encerradas dos 7 dias e a segunda nao duplica nada",
                recFirst.Plugs.Count == 1 && recFirst.Hours == recExpectedHours && Math.Abs(recFirst.Kwh - recExpectedHours * 0.010) < 1e-9
                && recSecond.Hours == 0 && recRows.Count == recExpectedHours
                && recRows.All(r => r.Source == "recuperado" && r.PlugId == recPlug.Id && r.Origin == PowerOrigin.Measured),
                recFirst.Hours + " horas (esperado " + recExpectedHours + "), segunda rodada " + recSecond.Hours + ", " + recRows.Count + " registros");
            var recNote = RecoveryNote(recFirst.Hours, recFirst.Days, recFirst.Kwh);
            var recOffline = await PlugHistoryImporter.RecoverAsync(recRepo, new[] { recPlug }, _ => null, recNow, 2.0);
            Check("recuperar historico: o aviso mostra os kWh e as horas recuperadas e a tomada sem resposta fica marcada para tentar de novo",
                recNote.Contains(F(recFirst.Kwh, "0.00") + " kWh", StringComparison.Ordinal) && recNote.Contains(recFirst.Hours + " h", StringComparison.Ordinal)
                && recOffline.AnyUnavailable && recOffline.Hours == 0, recNote);

            // ----- Etapa 4c: marca de "recuperado" no calendario e na janela do dia -----
            var recDays = UsageCalculator.Daily(recRows, recNow.Date.AddDays(-6), 7, 2.0);
            Check("recuperado: os dias do calendario somam o que a recuperacao gravou e ganham a marca (seis dias inteiros)",
                Math.Abs(recDays.Sum(d => d.RecoveredKwh) - recFirst.Kwh) < 1e-9 && recDays.Take(6).All(d => d.HasRecovered)
                && recDays.All(d => Math.Abs(d.MeasuredKwh - d.RecoveredKwh) < 1e-9),
                F(recDays.Sum(d => d.RecoveredKwh), "0.000") + " kWh recuperados nos dias");

            var recCellWith = DayCell(new DateTime(2026, 11, 22), new DayBucket(0, 1.79, 3.98, false, true, 1.1), null, false, false);
            var recCellPlain = DayCell(new DateTime(2026, 11, 21), new DayBucket(0, 0.08, 0.18, false, true), null, false, false);
            int DotCount(Border c) => ((Grid)((StackPanel)c.Child).Children[0]).Children.OfType<StackPanel>().First()
                .Children.OfType<System.Windows.Shapes.Ellipse>().Count();
            Check("calendario: dia com parte recuperada ganha a bolinha azul e a dica diz quanto; dia sem recuperado fica como antes",
                DotCount(recCellWith) == 2 && DotCount(recCellPlain) == 1
                && recCellWith.ToolTip is string tipWith && tipWith.Contains("Recuperado da tomada: 1,100 kWh", StringComparison.Ordinal)
                && recCellPlain.ToolTip is string tipPlain && !tipPlain.Contains("Recuperado", StringComparison.Ordinal),
                DotCount(recCellWith) + " e " + DotCount(recCellPlain) + " bolinhas");

            var recHours = Enumerable.Range(0, 24)
                .Select(h => h == 8 ? new HourBucket(0, 0.103, 0.23, 0.04) : h == 9 ? new HourBucket(0, 0.1, 0.22) : new HourBucket(0, 0, 0)).ToArray();
            var recDialog = new DayDialog(new DateTime(2026, 11, 22), recHours) { Owner = this };
            recDialog.Show();
            await Task.Delay(300);
            recDialog.UpdateLayout();
            Check("janela do dia: a parte recuperada aparece no texto de origem e o total nao soma de novo (0,203 kWh)",
                Math.Abs(recDialog.RecoveredKwh - 0.04) < 1e-9 && Math.Abs(recDialog.TotalKwh - 0.203) < 1e-9
                && recDialog.OriginText.Text.Contains("0,040 kWh recuperados", StringComparison.Ordinal) && recDialog.ChartElementCount > 0,
                recDialog.OriginText.Text);
            recDialog.Close();

            var dailyRecHours25 = Enumerable.Range(0, 24).Select(_ => new HourBucket(0, 0, 0)).ToArray();
            var dailyRecDialog25 = new DayDialog(new DateTime(2026, 9, 10), dailyRecHours25, "bar", null, 1.2, 2.4) { Owner = this };
            Check("13.25 janela do dia: total diario recuperado entra no total e avisa que nao ha detalhe por hora",
                Math.Abs(dailyRecDialog25.TotalKwh - 1.2) < 1e-9 && Math.Abs(dailyRecDialog25.RecoveredKwh - 1.2) < 1e-9
                && Math.Abs(dailyRecDialog25.DailyRecoveredKwh - 1.2) < 1e-9
                && dailyRecDialog25.OriginText.Text.Contains("sem detalhe por hora", StringComparison.Ordinal),
                dailyRecDialog25.OriginText.Text);

            var emptyPrevBlock = BuildCompareBlock(new CompareRow("Teste", 3, new UsageTotals(1, 0, 2, 1, 5, 300), new UsageTotals(0, 0, 0, 0, 0, 0)));
            Check("comparacao: periodo anterior sem registros mostra um aviso em vez de zeros",
                emptyPrevBlock.Children.OfType<TextBlock>().Any(t => t.Text.StartsWith("Sem registros", StringComparison.Ordinal)) && !emptyPrevBlock.Children.OfType<Grid>().Any());

            Width = savedWidth;
            UpdateLayout();
            await Task.Delay(300);
            UpdateLayout();
            UpdateLayoutMode();
            UpdateLayout();
            Check("janela larga: ao estreitar de novo volta para uma coluna (consumo em cima, historico embaixo)",
                !_wideLayout && Grid.GetColumn(HistoryCard) == 0 && Box(HistoryCard).Top >= Box(ViewTabs).Bottom - 1
                && LeftExtra.Visibility == Visibility.Collapsed && RightExtra.Visibility == Visibility.Collapsed && BottomExtra.Visibility == Visibility.Collapsed);

            // ----- widget -----
            SetWidgetEnabled(true, false);
            await Task.Delay(1500);
            var widgetOk = _widget is { IsVisible: true } && int.TryParse(_widget.WattsTextValue, NumberStyles.Any, Pt, out var widgetWatts) && widgetWatts > 20;
            Check("widget abre e mostra os watts", widgetOk, _widget?.WattsTextValue ?? "");
            // sem tomadas, tudo é estimado: o selo do widget é Estimado e igual ao do painel (13.15 Corrigido3)
            Check("widget: sem tomadas, o selo do widget é Estimado com a cor do painel",
                WidgetBadgeIs("Estimado", "WarnBg", "WarnText"),
                _widget is null ? "(sem widget)" : _widget.BadgeTextValue);
            Check("widget: o selo do widget é igual ao selo do painel",
                _widget is not null && _widget.BadgeTextValue == BadgeText.Text,
                (_widget?.BadgeTextValue ?? "(sem widget)") + " / painel " + BadgeText.Text);

            var widgetHandle = _widget?.Handle ?? IntPtr.Zero;
            Native.SetWindowPos(widgetHandle, IntPtr.Zero, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            var mainHandle = new WindowInteropHelper(this).Handle;
            bool IsAbove(IntPtr upper, IntPtr lower)
            {
                var h = Native.GetWindow(lower, Native.GW_HWNDPREV);
                while (h != IntPtr.Zero)
                {
                    if (h == upper) return true;
                    h = Native.GetWindow(h, Native.GW_HWNDPREV);
                }
                return false;
            }
            Check("widget fica atras das outras janelas (so na area de trabalho)",
                widgetHandle != IntPtr.Zero && _widget is { Topmost: false } && IsAbove(mainHandle, widgetHandle));

            Native.ShowWindow(widgetHandle, Native.SW_MINIMIZE);
            await Task.Delay(1200);
            Check("widget minimizado (como no Win+D) volta sozinho", _widget is { IsVisible: true, WindowState: WindowState.Normal }, $"repostos={_widget?.RestoredCount}");

            WindowsTheme.ApplyMenuBrushes();
            var expectedBack = WindowsTheme.UsesLightTheme() ? Color.FromRgb(0xF9, 0xF9, 0xF9) : Color.FromRgb(0x2B, 0x2B, 0x2B);
            Check("menu do widget no padrao: cantos arredondados e cor do tema do Windows",
                _widget is not null && ReferenceEquals(_widget.WidgetMenu.Style, FindResource("PmContextMenu"))
                && Application.Current.Resources["WinMenuBack"] is SolidColorBrush { Color: var menuBack } && menuBack == expectedBack);

            if (_simulateWinD && _widget is not null)
            {
                // O Windows às vezes ignora a primeira tecla simulada (principalmente com o navegador em primeiro plano):
                // espera o estado mudar e, se não mudou, aperta Win+D de novo (no máximo 3 vezes).
                async Task ToggleDesktopAsync(bool wantShown)
                {
                    for (var attempt = 0; attempt < 3; attempt++)
                    {
                        Native.PressWinD();
                        var deadline = DateTime.UtcNow.AddSeconds(4);
                        while (DateTime.UtcNow < deadline)
                        {
                            await Task.Delay(250);
                            var isTop = (Native.GetWindowLong(widgetHandle, Native.GWL_EXSTYLE) & Native.WS_EX_TOPMOST) != 0;
                            if (wantShown ? isTop && _widget!.DesktopShown : !isTop && !_widget!.DesktopShown)
                            {
                                await Task.Delay(500);
                                return;
                            }
                        }
                    }
                }

                await ToggleDesktopAsync(true);
                var topmost = (Native.GetWindowLong(widgetHandle, Native.GWL_EXSTYLE) & Native.WS_EX_TOPMOST) != 0;
                Info($"Win+D: {DesktopState.Describe()}; widget visivel={_widget.IsVisible}, topmost={topmost}, modo area de trabalho={_widget.DesktopShown}, repostos={_widget.RestoredCount}");
                Check("Win+D: o widget continua visivel e acima da area de trabalho",
                    _widget.IsVisible && _widget.WindowState == WindowState.Normal && topmost && _widget.DesktopShown);
                await ToggleDesktopAsync(false);
                var topmost2 = (Native.GetWindowLong(widgetHandle, Native.GWL_EXSTYLE) & Native.WS_EX_TOPMOST) != 0;
                Info($"Win+D de novo: {DesktopState.Describe()}; widget topmost={topmost2}, modo area de trabalho={_widget.DesktopShown}");
                Check("Win+D de novo: com as janelas de volta, o widget volta para o fundo", !topmost2 && !_widget.DesktopShown);
            }
            SetWidgetEnabled(false, false);
            Check("widget fecha ao desativar", _widget is null);

            // ----- bandeja -----
            _tray?.SetFlag("yellow");
            var trayYellow = _tray?.Flag;
            _tray?.SetFlag("red");
            var trayRed = _tray?.Flag;
            _tray?.SetFlag(_settings.ActiveFlag);
            Check("icone da bandeja muda de cor conforme a bandeira", trayYellow == "yellow" && trayRed == "red");
            _tray?.RefreshMenuStyle();
            Check("menu da bandeja segue o tema do Windows e tem bordas arredondadas",
                _tray is { } trayMenu && trayMenu.MenuIsDark == !TrayController.WindowsUsesLightTheme() && trayMenu.MenuIsRounded);
            Check("icone na bandeja do sistema", _tray is { Visible: true });

            _hintShown = true; // sem aviso na tela durante o teste
            HideToTray();
            var hidden = !IsVisible;
            ShowFromTray();
            Check("fechar esconde na bandeja e reabre", hidden && IsVisible);

            // tarefa de teste com nome próprio: não mexe na tarefa real do PowerMonitor
            var taskName = "PowerMonitor-Teste-" + Guid.NewGuid().ToString("N")[..8];
            var installed = StartupTask.Install(Environment.ProcessPath ?? "", taskName);
            var present = StartupTask.IsInstalled(taskName);
            var xml = StartupTask.ReadXml(taskName);
            var removed = StartupTask.Remove(taskName);
            var gone = !StartupTask.IsInstalled(taskName);
            Check("tarefa de inicializacao criada", installed.Ok && present, installed.Ok ? "" : installed.Message.Trim());
            Check("tarefa roda elevada, sem limite de tempo e em segundo plano",
                xml.Contains("HighestAvailable") && xml.Contains("PT0S") && xml.Contains("--background"));
            Check("tarefa de inicializacao removida", removed.Ok && gone);
        }
        catch (Exception ex)
        {
            Check("autoteste do painel terminou sem excecao", false, ex.GetType().Name + ": " + ex.Message);
        }

        var count = results.Count(r => r.StartsWith("OK ") || r.StartsWith("FAIL "));
        results.Add("FIM " + count);
        var exitCode = results.Any(r => r.StartsWith("FAIL ")) ? 1 : 0;
        try { File.WriteAllLines(_smokeFile!, results); }
        catch { exitCode = 1; }
        _exiting = true;
        Application.Current.Shutdown(exitCode);
    }

    // HTTP de mentira para o teste do atualizador (13.16): nunca toca na rede de verdade.
    /// <summary>Simula "sem internet": qualquer pedido lança HttpRequestException.</summary>
    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new HttpRequestException("sem internet (teste)");
    }

    /// <summary>Simula o download da atualização (13.26): o .sha256 devolve o texto do hash,
    /// qualquer outra URL devolve os bytes do instalador de mentira.</summary>
    private sealed class UpdateFakeHandler : HttpMessageHandler
    {
        private readonly byte[] _bytes;
        private readonly string _shaText;
        public UpdateFakeHandler(byte[] bytes, string shaText)
        {
            _bytes = bytes;
            _shaText = shaText;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var isSha = request.RequestUri!.AbsolutePath.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase);
            var content = isSha
                ? new ByteArrayContent(System.Text.Encoding.ASCII.GetBytes(_shaText))
                : new ByteArrayContent(_bytes);
            content.Headers.ContentLength = isSha ? _shaText.Length : _bytes.Length;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = content, RequestMessage = request });
        }
    }
}
