using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace DlrowOptimizer;

public sealed record UpdateCheckResult(bool Available, Version? Version, string? InstallerUrl, string? Sha256, string Message);

public sealed class UpdateService
{
    private const string RepositoryApi = "https://api.github.com/repos/dlrowdetrevni1-boop/dlrow-optimizer/releases/latest";
    private const string PublicChecksumUrl = "https://raw.githubusercontent.com/dlrowdetrevni1-boop/dlrow-optimizer/main/dist/SHA256SUMS.txt";
    private static readonly HttpClient Client = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("aetheris-system-optimizer", "1.5.3"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    public async Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await Client.GetAsync(RepositoryApi, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return new(false, null, null, null, "Não foi possível consultar atualizações agora.");
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            var root = document.RootElement;
            var tag = root.TryGetProperty("tag_name", out var tagElement) ? tagElement.GetString() : null;
            if (!TryParseVersion(tag, out var remoteVersion)) return new(false, null, null, null, "A release disponível não possui uma versão válida.");

            var currentVersion = typeof(UpdateService).Assembly.GetName().Version ?? new Version(1, 0);
            if (remoteVersion <= currentVersion) return new(false, remoteVersion, null, null, "O aplicativo já está atualizado.");
            if (!root.TryGetProperty("assets", out var assets))
                return new(false, remoteVersion, null, null, "A release não contém assets publicados do Aetheris; a atualização automática está temporariamente indisponível.");

            string? installerUrl = null;
            string? checksumUrl = null;
            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var nameElement) ? nameElement.GetString() : null;
                var url = asset.TryGetProperty("browser_download_url", out var urlElement) ? urlElement.GetString() : null;
                if (string.Equals(name, "Aetheris-Setup.exe", StringComparison.OrdinalIgnoreCase) || string.Equals(name, "Aetheris-Setup.exe.zip", StringComparison.OrdinalIgnoreCase)) installerUrl = url;
                if (name is not null && name.EndsWith("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase)) checksumUrl = url;
            }
            if (string.IsNullOrWhiteSpace(installerUrl))
                return new(false, remoteVersion, null, null, $"A release {remoteVersion} ainda não contém um instalador Aetheris; nenhum pacote legado será executado.");
            var sha256 = string.IsNullOrWhiteSpace(checksumUrl) ? null : await ReadChecksumAsync(checksumUrl, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(sha256))
                return new(false, remoteVersion, null, null, "O instalador da release não possui checksum SHA-256 verificável; a atualização foi bloqueada.");
            return new(true, remoteVersion, installerUrl, sha256, $"A versão {remoteVersion} do Aetheris está disponível.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            Trace.WriteLine($"[aetheris] UpdateService.CheckAsync: {exception}");
            return new(false, null, null, null, "Atualização não consultada; o aplicativo continuará funcionando normalmente.");
        }
    }

    public async Task<string?> DownloadAndValidateAsync(UpdateCheckResult update, CancellationToken cancellationToken = default)
    {
        if (!update.Available || string.IsNullOrWhiteSpace(update.InstallerUrl)) return null;
        if (string.IsNullOrWhiteSpace(update.Sha256))
            throw new InvalidDataException("A atualização não possui checksum SHA-256; download bloqueado.");
        if (!IsAllowedUpdateUrl(update.InstallerUrl))
            throw new InvalidDataException("A origem da atualização não foi reconhecida como um asset oficial do GitHub.");
        var extension = update.InstallerUrl.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? ".zip" : ".exe";
        var path = Path.Combine(Path.GetTempPath(), "Aetheris-Setup-" + update.Version + extension);
        await using (var source = await Client.GetStreamAsync(update.InstallerUrl, cancellationToken).ConfigureAwait(false))
        await using (var destination = File.Create(path))
            await source.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(update.Sha256))
        {
            await using var file = File.OpenRead(path);
            var actual = Convert.ToHexString(await SHA256.HashDataAsync(file, cancellationToken).ConfigureAwait(false));
            if (!actual.Equals(update.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(path);
                throw new InvalidDataException("A validação SHA-256 do instalador falhou.");
            }
        }
        if (!path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) return path;
        var extractionDirectory = Path.Combine(Path.GetTempPath(), "Aetheris-update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(extractionDirectory);
        using var archive = ZipFile.OpenRead(path);
        var entry = archive.Entries.FirstOrDefault(item => string.Equals(item.FullName, "Aetheris-Setup.exe", StringComparison.OrdinalIgnoreCase));
        if (entry is null) throw new InvalidDataException("O pacote de atualização não contém o instalador Aetheris esperado.");
        var extractedPath = Path.Combine(extractionDirectory, "Aetheris-Setup.exe");
        using var input = entry.Open();
        using var output = File.Create(extractedPath);
        input.CopyTo(output);
        return extractedPath;
    }

    public static void LaunchInstaller(string path)
    {
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    private static bool IsAllowedUpdateUrl(string url)
    {
        return Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttps
            && (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
                || uri.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase)
                || uri.Host.Equals("raw.githubusercontent.com", StringComparison.OrdinalIgnoreCase));
    }

    private static async Task<string?> ReadChecksumAsync(string url, CancellationToken cancellationToken)
    {
        if (!IsAllowedUpdateUrl(url)) return null;
        var text = await Client.GetStringAsync(url, cancellationToken).ConfigureAwait(false);
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && (parts[1].EndsWith("Aetheris-Setup.exe", StringComparison.OrdinalIgnoreCase) || parts[1].EndsWith("Aetheris-Setup.exe.zip", StringComparison.OrdinalIgnoreCase))) return parts[0];
        }
        return null;
    }

    private static bool TryParseVersion(string? text, out Version version)
    {
        version = new Version();
        if (string.IsNullOrWhiteSpace(text)) return false;
        text = text.Trim().TrimStart('v', 'V');
        if (!Version.TryParse(text, out var parsed) || parsed is null) return false;
        version = parsed;
        return true;
    }
}
