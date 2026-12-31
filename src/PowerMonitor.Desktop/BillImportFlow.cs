using System.IO;
using System.Windows;
using PowerMonitor.Core.Billing;
using PowerMonitor.Core.Settings;

namespace PowerMonitor.Desktop;

/// <summary>
/// Fluxo compartilhado da importação da conta em PDF (janela de impostos, passo 3 da boas-vindas e
/// lembrete de fim de ciclo): abre o seletor de arquivo, lê o texto do PDF só na memória, identifica
/// a distribuidora (ou pergunta ao usuário), interpreta os valores e mostra a tela de conferência.
/// Devolve o resultado confirmado ou false (cancelado ou erro, com a mensagem em error).
/// O PDF nunca é copiado nem guardado: o arquivo original continua intacto na pasta do usuário.
/// </summary>
internal static class BillImportFlow
{
    public static bool TryImport(Window owner, AppSettings current, out BillImportResult? result, out string error)
    {
        result = null;
        error = "";

        var fileDialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Importar conta de luz (PDF)",
            Filter = "PDF da conta de luz (*.pdf)|*.pdf",
            CheckFileExists = true,
        };
        if (fileDialog.ShowDialog(owner) != true) return false; // cancelado: sem erro

        byte[] bytes;
        try
        {
            // Teto DURANTE a leitura (mesmo do Mini): antes lia o arquivo inteiro para a
            // memória e só depois conferia — PDF gigante derrubava o programa antes do aviso.
            using var stream = File.OpenRead(fileDialog.FileName);
            using var memory = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (memory.Length + read > BillPdfReader.MaxPdfBytes)
                {
                    error = "Este PDF passa de 20 MB — conta de luz não é isso tudo. Confira se escolheu o arquivo certo.";
                    return false;
                }
                memory.Write(buffer, 0, read);
            }
            bytes = memory.ToArray();
        }
        catch (Exception ex)
        {
            error = "Não consegui ler o arquivo: " + ex.Message;
            return false;
        }
        // O arquivo é lido só na memória e descartado: nenhuma cópia é guardada e o original continua intacto.
        if (!BillPdfReader.TryExtractText(bytes, out var text, out error)) return false;

        var detection = DistributorRegistry.Detect(text);
        DistributorModel? model = detection.Model;
        var detectedAutomatically = model is not null;
        if (model is null)
        {
            var choose = new BillDistributorDialog(detection.Candidates) { Owner = owner };
            if (choose.ShowDialog() != true) return false; // cancelado: sem erro
            if (choose.ChoseOther)
            {
                error = "Ainda só lemos contas da EDP São Paulo, Cemig, Light, Enel, Neoenergia Coelba, Neoenergia Pernambuco, Copel, CPFL Paulista, Celesc, RGE, Neoenergia Elektro, Equatorial Pará, Equatorial Maranhão e Equatorial Goiás. Outras distribuidoras chegam depois.";
                return false;
            }
            model = choose.SelectedModel;
            if (model is null) return false;
        }

        var parsed = model.Parse(text);
        var confirm = new BillImportDialog(parsed, current, detectedAutomatically) { Owner = owner };
        if (confirm.ShowDialog() != true) return false; // cancelado: sem erro
        result = confirm.Result;
        return result is not null;
    }
}
