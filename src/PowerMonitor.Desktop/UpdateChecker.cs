using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace PowerMonitor.Desktop;

/// <summary>
/// Atualizador automático (13.16): verifica se há versão nova no GitHub Releases, baixa o instalador
/// (PowerMonitor-Setup.exe) e roda ele por cima — o Inno Setup fecha o programa, troca os arquivos e
/// mantém o histórico. A verificação nunca trava o programa: sem internet, sem repositório ou com
/// resposta inválida, ela só falha em silêncio (a automática) ou com uma mensagem curta (a manual).
/// </summary>
public static class UpdateChecker
{
    // >>> PREENCHER ANTES DE PUBLICAR: o dono e o nome do repositório no GitHub (ex.: "seu-usuario", "PowerMonitor").
    // O repositório ainda não existe — enquanto ele não for criado e essas duas constantes não apontarem para
    // ele, a verificação falha silenciosamente e o programa segue normal (nunca é um erro para o usuário).
    // As releases devem ter a tag no formato v13.20.0 (ou 13.20.0) e o arquivo PowerMonitor-Setup.exe anexado.
    public const string GitHubOwner = "ItsNotNILO";
    public const string GitHubRepo = "PowerMonitor";

    /// <summary>Versão desta instalação, comparável por número (a tag da release usa o mesmo formato: v13.23.0).</summary>
    public static readonly Version CurrentVersion = new(13, 23, 0);

    /// <summary>Versão para mostrar na tela (rodapé, avisos de atualização).</summary>
    public const string DisplayVersion = "13.23";

    /// <summary>Nome do instalador anexado a cada release no GitHub.</summary>
    public const string SetupFileName = "PowerMonitor-Setup.exe";

    /// <summary>URL da última release no GitHub (API pública, sem login).</summary>
    public static string LatestReleaseUrl => $"https://api.github.com/repos/{GitHubOwner}/{GitHubRepo}/releases/latest";

    /// <summary>Lê uma tag de release ("v13.23.0" ou "13.23.0"; "13.23" vira 13.23.0). Devolve false para tags inválidas.</summary>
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

    /// <summary>Lê o JSON da release do GitHub (tag_name + assets[].browser_download_url do Setup.exe).
    /// Sem o Setup.exe anexado, DownloadUrl fica null (a release existe, mas não dá para instalar por ela).</summary>
    public static bool TryParseRelease(string json, out Version? version, out string? downloadUrl)
    {
        version = null;
        downloadUrl = null;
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
                    if (!name.GetString()!.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                    if (asset.TryGetProperty("browser_download_url", out var url) && url.ValueKind == JsonValueKind.String)
                    {
                        downloadUrl = url.GetString();
                        break;
                    }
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

    public sealed record CheckResult(CheckStatus Status, Version? LatestVersion, string? DownloadUrl, string? Error);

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
            if (!TryParseRelease(json, out var version, out var url) || version is null)
                return new CheckResult(CheckStatus.Failed, null, null, "a resposta do GitHub não trouxe uma versão válida");
            if (url is null)
                return new CheckResult(CheckStatus.Failed, version, null, "a versão " + version + " não tem o instalador (Setup.exe) na release");
            return IsNewer(version, CurrentVersion)
                ? new CheckResult(CheckStatus.Available, version, url, null)
                : new CheckResult(CheckStatus.UpToDate, version, null, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            return new CheckResult(CheckStatus.Failed, null, null, ex.Message);
        }
    }

    /// <summary>Baixa o Setup.exe para o destino (pasta temporária). Devolve false em qualquer falha e,
    /// se o download quebrou no meio, apaga o arquivo parcial. Nunca apaga nada do usuário.</summary>
    public static async Task<bool> DownloadSetupAsync(HttpClient client, string url, string destination, IProgress<double>? progress = null, CancellationToken token = default)
    {
        try
        {
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return false;
            var total = response.Content.Headers.ContentLength;
            await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            await using var file = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None);
            var buffer = new byte[81920];
            long read = 0;
            int n;
            while ((n = await stream.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
            {
                await file.WriteAsync(buffer.AsMemory(0, n), token).ConfigureAwait(false);
                read += n;
                if (total is > 0) progress?.Report((double)read / total.Value * 100);
            }
            return true;
        }
        catch
        {
            try { File.Delete(destination); } catch { }
            return false;
        }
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
