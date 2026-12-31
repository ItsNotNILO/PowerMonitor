using System.Text;
using UglyToad.PdfPig;

namespace PowerMonitor.Core.Billing;

/// <summary>
/// Lê o texto de um PDF de conta de luz, só na memória: recebe os bytes, devolve o texto e descarta.
/// O arquivo original nunca é copiado, guardado ou alterado — continua na pasta do usuário, intacto.
/// </summary>
public static class BillPdfReader
{
    /// <summary>Tetos contra PDF malicioso/adulterado (conta circula por WhatsApp/e-mail):
    /// arquivo, páginas, palavras por página e texto total extraído.</summary>
    public const int MaxPdfBytes = 20 * 1024 * 1024;
    public const int MaxPages = 50;
    public const int MaxWordsPerPage = 20_000;
    public const int MaxExtractedChars = 400_000;

    /// <summary>Extrai o texto do PDF. False com mensagem quando não dá para ler (PDF inválido, ou só imagem sem texto).</summary>
    public static bool TryExtractText(byte[] pdfBytes, out string text, out string error)
    {
        text = "";
        error = "";
        if (pdfBytes is null || pdfBytes.Length == 0)
        {
            error = "O arquivo está vazio.";
            return false;
        }
        if (pdfBytes.Length > MaxPdfBytes)
        {
            error = "Este PDF passa de 20 MB — conta de luz não é isso tudo. Confira se escolheu o arquivo certo.";
            return false;
        }

        try
        {
            using var document = PdfDocument.Open(pdfBytes);
            // teto de páginas ANTES de expandir qualquer página
            if (document.NumberOfPages > MaxPages)
            {
                error = "Este PDF tem páginas demais para ser uma conta de luz. Confira se escolheu o arquivo certo.";
                return false;
            }
            var sb = new StringBuilder();
            // NÃO usar page.Text: ele cola as palavras sem espaço ("ConsumokWh228,0000...") e os
            // parsers (que esperam "TUSD - Consumo kWh 228,0000 0,59210526") não casam nada na conta
            // real. Reconstrói o texto a partir das palavras, com espaço entre elas (como o pdftotext).
            foreach (var page in document.GetPages())
            {
                // Uma página só pode expandir sem limite: teto de palavras e de
                // caracteres conferido DURANTE a extração, não depois.
                var words = 0;
                foreach (var word in page.GetWords())
                {
                    if (++words > MaxWordsPerPage || sb.Length + word.Text.Length > MaxExtractedChars)
                    {
                        error = "Este PDF é grande demais para ser uma conta de luz. Confira se escolheu o arquivo certo.";
                        return false;
                    }
                    sb.Append(word.Text);
                    sb.Append(' ');
                }
                sb.AppendLine();
            }
            text = sb.ToString();
        }
        catch (Exception)
        {
            error = "Não consegui abrir este arquivo como PDF. Confira se é o PDF da conta, baixado do site ou do aplicativo da distribuidora.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(text) || text.Trim().Length < 50)
        {
            error = "Não encontrei texto neste PDF — a conta parece ser uma foto ou um escaneamento. Baixe o PDF original no site ou no aplicativo da distribuidora e tente de novo.";
            return false;
        }
        return true;
    }
}
