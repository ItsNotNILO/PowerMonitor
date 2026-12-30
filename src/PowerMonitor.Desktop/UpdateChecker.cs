using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace PowerMonitor.Desktop;

/// <summary>
/// Atualizador automático (13.16): verifica se há versão nova no GitHub Releases, baixa o instalador
/// (PowerMonitor-Setup.exe) e roda ele por cima — o Inno Setup fecha o programa, troca os arquivos e
/// mantém o histórico. A verificação nunca trava o programa: sem internet, sem repositório ou com
/// resposta inválida, ela só falha em silêncio (a automática) ou com uma mensagem curta (a manual).
/// Endurecido na 13.26: só o asset com nome exato, só download https de host do GitHub (inclusive
/// depois do redirect) e só executa com o SHA256 da release conferindo — sem o arquivo .sha256,
/// ou com hash divergente, não baixa nem executa. O hash vem na mesma release: é prova de
/// integridade do download, não assinatura de quem publicou.
/// </summary>
public static class UpdateChecker
{
    // >>> PREENCHER ANTES DE PUBLICAR: o dono e o nome do repositório no GitHub (ex.: "seu-usuario", "PowerMonitor").
    // O repositório ainda não existe — enquanto ele não for criado e essas duas constantes não apontarem para
    // ele, a verificação falha silenciosamente e o programa segue normal (nunca é um erro para o usuário).
    // As releases devem ter a tag no formato v13.20.0 (ou 13.20.0) e o arquivo PowerMonitor-Setup.exe anexado.
    public const string GitHubOwner = "ItsNotNILO";
    public const string GitHubRepo = "PowerMonitor";

    /// <summary>Versão desta instalação, comparável por número (a tag da release usa o mesmo formato: v13.26.0).</summary>
    public static readonly Version CurrentVersion = new(13, 26, 0);

    /// <summary>Versão para mostrar na tela (rodapé, avisos de atualização).</summary>
    public const string DisplayVersion = "13.26";

    /// <summary>Nome do instalador anexado a cada release no GitHub.</summary>
    public const string SetupFileName = "PowerMonitor-Setup.exe";

    /// <summary>Nome do arquivo com o SHA256 do instalador, anexado junto em cada release (13.26).</summary>
    public const string Sha256FileName = SetupFileName + ".sha256";

    /// <summary>Hosts de onde o instalador pode vir: o GitHub e o armazenamento das releases dele.
    /// Qualquer outro host — mesmo vindo no JSON da API ou num redirect — é recusado.</summary>
    private static readonly string[] AllowedDownloadHosts =
        { "github.com", "objects.githubusercontent.com", "release-assets.githubusercontent.com" };

    /// <summary>True só para URL https de host do GitHub, sem usuário/senha embutidos.</summary>
    public static bool IsAllowedDownloadUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && string.IsNullOrEmpty(uri.UserInfo)
        && AllowedDownloadHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase);

    /// <summary>URL da última release no GitHub (API pública, sem login).</summary>
    public static string LatestReleaseUrl => $"https://api.github.com/repos/{GitHubOwner}/{GitHubRepo}/releases/latest";

    /// <summary>Lê uma tag de release ("v13.26.0" ou "13.26.0"; "13.26" vira 13.26.0). Devolve false para tags inválidas.</summary>
    public static bool TryParseVersion(string? tag, out Version version)
    {
        version = new Version(0, 0);
        if (string.IsNullOrWhiteSpace(tag)) return false;
        var text = tag.Trim();
        if (text.StartsWith("v", StringComparison.OrdinalIgnoreCase)) text = text[1..];
        // sufixo de pré-lançamento (ex.: 13.20.0-beta) não entra na comparação
        var dash = text.IndexOf('-');
        if (dash >= 0) text = text[..dash];
        if (!Version.TryParse(text, out var parsed)) return false;
        version = parsed;
        return true;
    }

    /// <summary>True quando a versão da release é mais nova que a instalada.</summary>
    public static bool IsNewer(Version latest, Version current) => latest > current;

    /// <summary>Lê o JSON da release do GitHub (tag_name + assets do instalador e do .sha256 dele).
    /// Só valem os assets com nome exato e link https de host do GitHub; qualquer outro .exe da
    /// release é ignorado. Sem o instalador ou sem o .sha256, a URL correspondente fica null.</summary>
    public static bool TryParseRelease(string json, out Version? version, out string? downloadUrl, out string? sha256Url)
    {
        version = null;
        downloadUrl = null;
        sha256Url = null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("tag_name", out var tag) || tag.ValueKind != JsonValueKind.String) return false;
            if (!TryParseVersion(tag.GetString(), out var parsed)) return false;
            version = parsed;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    if (!asset.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String) continue;
                    if (!asset.TryGetProperty("browser_download_url", out var url) || url.ValueKind != JsonValueKind.String) continue;
                    var assetUrl = url.GetString();
                    if (!IsAllowedDownloadUrl(assetUrl)) continue;
                    if (name.GetString() == SetupFileName) downloadUrl ??= assetUrl;
                    else if (name.GetString() == Sha256FileName) sha256Url ??= assetUrl;
                }
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    public enum CheckStatus
    {
        /// <summary>Há versão mais nova, com o instalador anexado.</summary>
        Available,
        /// <summary>A instalada já é a mais recente.</summary>
        UpToDate,
        /// <summary>Não deu para verificar (sem internet, sem repositório, resposta inválida ou release sem o Setup.exe).</summary>
        Failed
    }

    public sealed record CheckResult(CheckStatus Status, Version? LatestVersion, string? DownloadUrl, string? Error, string? Sha256Url = null);

    /// <summary>Consulta a última release no GitHub. Nunca lança exceção: qualquer falha devolve Failed
    /// (a verificação automática ignora; a manual mostra a mensagem). O cliente é do chamador.</summary>
    public static async Task<CheckResult> CheckAsync(HttpClient client, CancellationToken token = default)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseUrl);
            request.Headers.UserAgent.ParseAdd("PowerMonitor/" + DisplayVersion);
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await client.SendAsync(request, token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return new CheckResult(CheckStatus.Failed, null, null, "o GitHub respondeu " + (int)response.StatusCode);
            var json = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            if (!TryParseRelease(json, out var version, out var url, out var shaUrl) || version is null)
                return new CheckResult(CheckStatus.Failed, null, null, "a resposta do GitHub não trouxe uma versão válida");
            if (!IsNewer(version, CurrentVersion))
                return new CheckResult(CheckStatus.UpToDate, version, null, null);
            if (url is null)
                return new CheckResult(CheckStatus.Failed, version, null, "a versão " + version + " não tem o instalador (" + SetupFileName + ") na release");
            if (shaUrl is null)
                return new CheckResult(CheckStatus.Failed, version, null,
                    "a versão " + version + " não tem o arquivo de conferência (" + Sha256FileName + ") na release; por segurança, a atualização não foi baixada");
            return new CheckResult(CheckStatus.Available, version, url, null, shaUrl);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            return new CheckResult(CheckStatus.Failed, null, null, ex.Message);
        }
    }

    /// <summary>Baixa o instalador e o .sha256 dele, confere o SHA256 e só então deixa o arquivo
    /// no destino. Devolve null se deu certo; senão o motivo, pronto para a tela. Em qualquer falha
    /// apaga o arquivo parcial/divergente — instalador sem conferência nunca é executado (13.26).</summary>
    public static async Task<string?> DownloadAndVerifyAsync(HttpClient client, string url, string sha256Url,
        string destination, IProgress<double>? progress = null, CancellationToken token = default)
    {
        if (!IsAllowedDownloadUrl(url) || !IsAllowedDownloadUrl(sha256Url))
            return "o link de download não é do GitHub; por segurança, nada foi baixado";
        try
        {
            var expectedHash = await DownloadExpectedHashAsync(client, sha256Url, token).ConfigureAwait(false);
            if (expectedHash is null)
                return "não foi possível ler o arquivo de conferência (" + Sha256FileName + ") da release; por segurança, nada foi instalado";

            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return "o GitHub respondeu " + (int)response.StatusCode + " ao baixar o instalador";
            // o link do GitHub redireciona para o armazenamento dele; se o destino final sair
            // dos hosts do GitHub, recusa mesmo com o link inicial certo (o handler real sempre
            // preenche o RequestMessage final; null só acontece em handler de mentira do teste)
            if (response.RequestMessage?.RequestUri is { } finalUri && !IsAllowedDownloadUrl(finalUri.ToString()))
                return "o download foi redirecionado para fora do GitHub; por segurança, nada foi instalado";

            var total = response.Content.Headers.ContentLength;
            await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            await using (var file = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[81920];
                long read = 0;
                int n;
                while ((n = await stream.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
                {
                    await file.WriteAsync(buffer.AsMemory(0, n), token).ConfigureAwait(false);
                    read += n;
                    if (total is > 0) progress?.Report((double)read / total.Value * 100);
                }
            }

            byte[] actualHash;
            await using (var file = File.OpenRead(destination))
                actualHash = await SHA256.HashDataAsync(file, token).ConfigureAwait(false);
            if (!CryptographicOperations.FixedTimeEquals(actualHash, expectedHash))
            {
                try { File.Delete(destination); } catch { }
                return "o instalador baixado não confere com o SHA256 da release (download corrompido ou trocado); ele foi apagado e nada foi instalado";
            }
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or IOException)
        {
            try { File.Delete(destination); } catch { }
            return "falha ao baixar a atualização (" + ex.Message + ")";
        }
    }

    /// <summary>Baixa e lê o .sha256 da release: primeira palavra do arquivo, 64 hex. Null se não der.</summary>
    private static async Task<byte[]?> DownloadExpectedHashAsync(HttpClient client, string sha256Url, CancellationToken token)
    {
        using var response = await client.GetAsync(sha256Url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return null;
        if (response.RequestMessage?.RequestUri is { } finalUri && !IsAllowedDownloadUrl(finalUri.ToString())) return null;
        var text = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        if (text.Length > 4096) return null;
        var first = text.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (first is null || first.Length != 64) return null;
        try { return Convert.FromHexString(first); }
        catch (FormatException) { return null; }
    }

    /// <summary>Roda o instalador elevado (o Inno Setup fecha o programa, troca os arquivos e mantém o histórico).</summary>
    public static bool LaunchInstaller(string setupPath)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = setupPath, UseShellExecute = true, Verb = "runas" });
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Cliente HTTP só para a verificação (timeout curto; o User-Agent vai no pedido, porque o GitHub exige).</summary>
    public static HttpClient CreateClient() => new() { Timeout = TimeSpan.FromSeconds(15) };
}
