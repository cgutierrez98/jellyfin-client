using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace JellyfinClient.Services;

public sealed class UpdateInfo
{
    public string TagName { get; set; } = string.Empty;
    public Version Version { get; set; } = new(0, 0, 0);
    public string? ReleaseNotes { get; set; }
    public string? MsiDownloadUrl { get; set; }
    public string? MsiFileName { get; set; }
    public string? Sha256DownloadUrl { get; set; }
    public string? HtmlUrl { get; set; }
}

public sealed class UpdateService : IDisposable
{
    public const string DefaultGitHubRepo = "cgutierrez98/jellyfin-client";

    private readonly HttpClient _http;

    public UpdateService(HttpMessageHandler? handler = null)
    {
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.Timeout = TimeSpan.FromSeconds(15);
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("CStream", GetCurrentVersionString()));
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
    }

    public static Version GetCurrentVersion()
    {
        var asm = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
        var ver = asm.GetName().Version;
        return ver is null ? new Version(1, 0, 0) : new Version(ver.Major, ver.Minor, Math.Max(0, ver.Build));
    }

    public static string GetCurrentVersionString()
    {
        var v = GetCurrentVersion();
        return $"{v.Major}.{v.Minor}.{v.Build}";
    }

    public static string NormalizeRepo(string? raw)
    {
        var value = (raw ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        // Accept full GitHub URL like https://github.com/owner/repo
        const string prefix = "https://github.com/";
        if (value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            value = value[prefix.Length..];
        }
        value = value.Trim('/').Replace(".git", string.Empty, StringComparison.OrdinalIgnoreCase);
        var parts = value.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return string.Empty;
        var repoSlug = $"{parts[0]}/{parts[1]}";
        return Regex.IsMatch(repoSlug, @"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$") ? repoSlug : string.Empty;
    }

    private static bool IsTrustedGitHubDownloadUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return false;
        }
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        var host = uri.Host;
        return string.Equals(host, "github.com", StringComparison.OrdinalIgnoreCase) ||
               host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);
    }

    public static Version? ParseVersion(string? tagName)
    {
        if (string.IsNullOrWhiteSpace(tagName))
        {
            return null;
        }

        var clean = tagName.Trim().TrimStart('v', 'V').Split('-')[0];
        if (!Version.TryParse(clean, out var parsed))
        {
            return null;
        }

        return new Version(parsed.Major, parsed.Minor, Math.Max(0, parsed.Build));
    }

    public static bool IsNewerVersion(Version current, Version candidate) =>
        new Version(candidate.Major, candidate.Minor, Math.Max(0, candidate.Build)) >
        new Version(current.Major, current.Minor, Math.Max(0, current.Build));

    public async Task<UpdateInfo?> CheckLatestReleaseAsync(string repo, Version? currentVersion = null, CancellationToken ct = default)
    {
        var normalized = NormalizeRepo(repo);
        if (string.IsNullOrEmpty(normalized))
        {
            return null;
        }

        var url = $"https://api.github.com/repos/{normalized}/releases/latest";
        var release = await _http.GetFromJsonAsync<GitHubReleaseDto>(url, ct);
        if (release is null || string.IsNullOrWhiteSpace(release.TagName))
        {
            return null;
        }

        var remoteVer = ParseVersion(release.TagName);
        if (remoteVer is null)
        {
            return null;
        }

        var current = currentVersion ?? GetCurrentVersion();
        if (!IsNewerVersion(current, remoteVer))
        {
            return null;
        }

        var msiAsset = release.Assets.FirstOrDefault(a =>
            !string.IsNullOrWhiteSpace(a.Name) &&
            a.Name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase) &&
            IsTrustedGitHubDownloadUrl(a.BrowserDownloadUrl));

        var shaAsset = msiAsset is null
            ? null
            : release.Assets.FirstOrDefault(a =>
                !string.IsNullOrWhiteSpace(a.Name) &&
                string.Equals(a.Name, msiAsset.Name + ".sha256", StringComparison.OrdinalIgnoreCase) &&
                IsTrustedGitHubDownloadUrl(a.BrowserDownloadUrl));

        return new UpdateInfo
        {
            TagName = release.TagName,
            Version = remoteVer,
            ReleaseNotes = release.Body,
            MsiDownloadUrl = msiAsset?.BrowserDownloadUrl,
            MsiFileName = msiAsset?.Name,
            Sha256DownloadUrl = shaAsset?.BrowserDownloadUrl,
            HtmlUrl = release.HtmlUrl
        };
    }

    public async Task<string> DownloadInstallerAsync(
        UpdateInfo update,
        IProgress<(double Percent, long DownloadedBytes, long TotalBytes)>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(update.MsiDownloadUrl))
        {
            throw new InvalidOperationException("La nueva release no incluye un archivo .msi.");
        }

        if (!IsTrustedGitHubDownloadUrl(update.MsiDownloadUrl))
        {
            throw new InvalidOperationException("La URL de descarga del instalador no es un origen HTTPS válido de GitHub.");
        }

        var rawName = string.IsNullOrWhiteSpace(update.MsiFileName)
            ? $"CStream-Setup-{update.Version.Major}.{update.Version.Minor}.{update.Version.Build}.msi"
            : Path.GetFileName(update.MsiFileName);
        if (string.IsNullOrWhiteSpace(rawName) || !rawName.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Nombre de instalador .msi no válido.");
        }

        var tempDir = Path.GetFullPath(Path.GetTempPath());
        var destPath = Path.GetFullPath(Path.Combine(tempDir, rawName));
        if (!destPath.StartsWith(tempDir, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Ruta de destino de instalador no válida.");
        }
        var tempPath = destPath + ".part";
        using var response = await _http.GetAsync(update.MsiDownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        if (response.RequestMessage?.RequestUri is { } finalUri &&
            !string.Equals(finalUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Se bloqueó una redirección insegura HTTP durante la descarga del instalador.");
        }

        var totalBytes = response.Content.Headers.ContentLength ?? -1;
        long received = 0;

        try
        {
            await using (var source = await response.Content.ReadAsStreamAsync(ct))
            await using (var dest = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = await source.ReadAsync(buffer, ct)) > 0)
                {
                    await dest.WriteAsync(buffer.AsMemory(0, read), ct);
                    received += read;
                    var pct = totalBytes > 0 ? Math.Clamp((double)received / totalBytes * 100.0, 0, 100) : 0;
                    progress?.Report((pct, received, totalBytes));
                }
            }

            if (!string.IsNullOrWhiteSpace(update.Sha256DownloadUrl) && IsTrustedGitHubDownloadUrl(update.Sha256DownloadUrl))
            {
                var expectedRaw = (await _http.GetStringAsync(update.Sha256DownloadUrl, ct)).Trim();
                var expectedHex = expectedRaw.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(expectedHex))
                {
                    await using var verifyStream = File.OpenRead(tempPath);
                    var actualHash = await SHA256.HashDataAsync(verifyStream, ct);
                    var actualHex = Convert.ToHexString(actualHash);
                    if (!string.Equals(actualHex, expectedHex, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException("La verificación de integridad SHA-256 del instalador falló.");
                    }
                }
            }

            if (File.Exists(destPath)) File.Delete(destPath);
            File.Move(tempPath, destPath);
            return destPath;
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
            catch
            {
                // Ignore cleanup failure.
            }
            throw;
        }
    }

    public static void LaunchInstaller(string msiPath)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = "msiexec.exe",
            Arguments = $"/i \"{msiPath}\"",
            UseShellExecute = true
        });
    }

    public static void CleanupOldInstallers()
    {
        try
        {
            var tempDir = Path.GetTempPath();
            foreach (var pattern in new[] { "CStream-Setup-*.msi*", "JellyfinClient-Setup-*.msi*" })
            {
                foreach (var file in Directory.EnumerateFiles(tempDir, pattern))
                {
                    try { File.Delete(file); } catch { /* Ignore locked or in-use files. */ }
                }
            }
        }
        catch
        {
            // Best-effort cleanup only.
        }
    }

    public void Dispose() => _http.Dispose();

    private sealed class GitHubReleaseDto
    {
        [JsonPropertyName("tag_name")]
        public string TagName { get; set; } = string.Empty;

        [JsonPropertyName("body")]
        public string? Body { get; set; }

        [JsonPropertyName("html_url")]
        public string? HtmlUrl { get; set; }

        [JsonPropertyName("assets")]
        public List<GitHubAssetDto> Assets { get; set; } = new();
    }

    private sealed class GitHubAssetDto
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("browser_download_url")]
        public string BrowserDownloadUrl { get; set; } = string.Empty;
    }
}
