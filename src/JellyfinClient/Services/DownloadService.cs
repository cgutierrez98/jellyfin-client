using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using JellyfinClient.Models;

namespace JellyfinClient.Services;

public sealed class DownloadedItem
{
    public string ItemId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Subtitle { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public long FileSizeBytes { get; set; }
    public DateTime DownloadedAtUtc { get; set; } = DateTime.UtcNow;

    [JsonIgnore]
    public string SizeText
    {
        get
        {
            if (FileSizeBytes <= 0) return string.Empty;
            var gb = FileSizeBytes / (1024.0 * 1024.0 * 1024.0);
            return gb >= 1 ? $"{gb:0.00} GB" : $"{FileSizeBytes / (1024.0 * 1024.0):0.0} MB";
        }
    }

    [JsonIgnore]
    public bool ExistsOnDisk => !string.IsNullOrWhiteSpace(FilePath) && File.Exists(FilePath);
}

public sealed class DownloadService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    private readonly string _downloadsDir;
    private readonly string _manifestPath;

    public DownloadService(string? downloadsDir = null)
    {
        _downloadsDir = downloadsDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CStream",
            "downloads");
        _manifestPath = Path.Combine(_downloadsDir, "downloads.json");
    }

    public string DownloadsDirectory => _downloadsDir;

    public List<DownloadedItem> LoadAll()
    {
        try
        {
            if (!File.Exists(_manifestPath)) return new List<DownloadedItem>();
            var json = File.ReadAllText(_manifestPath);
            var list = JsonSerializer.Deserialize<List<DownloadedItem>>(json, JsonOptions) ?? new List<DownloadedItem>();
            return list.Where(i => i.ExistsOnDisk).OrderByDescending(i => i.DownloadedAtUtc).ToList();
        }
        catch (Exception ex)
        {
            AppLogger.Error("Error loading downloads manifest", ex);
            return new List<DownloadedItem>();
        }
    }

    public async Task<DownloadedItem> DownloadAsync(
        BaseItemDto item,
        string url,
        string containerExtension = "mkv",
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(_downloadsDir);
        var rawExt = string.IsNullOrWhiteSpace(containerExtension) ? "mkv" : containerExtension.Trim().TrimStart('.');
        var ext = new string(rawExt.Where(char.IsAsciiLetterOrDigit).Take(8).ToArray());
        if (string.IsNullOrEmpty(ext)) ext = "mkv";

        var safeName = SanitizeFileName($"{item.DisplayTitle}_{item.Id}");
        var rootDir = Path.GetFullPath(_downloadsDir);
        var targetPath = Path.GetFullPath(Path.Combine(rootDir, $"{safeName}.{ext}"));
        if (!targetPath.StartsWith(rootDir, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Ruta de descarga no válida.");
        }
        var tempPath = targetPath + ".part";

        var isHttpsSource = url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        if (isHttpsSource && response.RequestMessage?.RequestUri is { } finalUri &&
            !string.Equals(finalUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Se bloqueó una redirección insegura HTTP durante la descarga.");
        }

        var totalBytes = response.Content.Headers.ContentLength ?? -1;
        long received = 0;
        try
        {
            await using (var src = await response.Content.ReadAsStreamAsync(ct))
            await using (var dst = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = await src.ReadAsync(buffer, ct)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, read), ct);
                    received += read;
                    if (totalBytes > 0)
                    {
                        progress?.Report(Math.Clamp((double)received / totalBytes * 100.0, 0, 100));
                    }
                }
            }

            if (File.Exists(targetPath)) File.Delete(targetPath);
            File.Move(tempPath, targetPath);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
            catch
            {
                // Best-effort cleanup of incomplete .part file.
            }
            throw;
        }

        var entry = new DownloadedItem
        {
            ItemId = item.Id,
            Title = item.DisplayTitle,
            Subtitle = item.SubtitleText,
            FilePath = targetPath,
            FileSizeBytes = received,
            DownloadedAtUtc = DateTime.UtcNow
        };

        var items = LoadAll();
        items.RemoveAll(i => string.Equals(i.ItemId, item.Id, StringComparison.OrdinalIgnoreCase));
        items.Insert(0, entry);
        SaveManifest(items);
        return entry;
    }

    public void Delete(DownloadedItem item)
    {
        try
        {
            if (File.Exists(item.FilePath)) File.Delete(item.FilePath);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"No se pudo borrar descarga {item.FilePath}: {ex.Message}");
        }

        var items = LoadAll();
        items.RemoveAll(i => string.Equals(i.ItemId, item.ItemId, StringComparison.OrdinalIgnoreCase));
        SaveManifest(items);
    }

    public static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return cleaned.Length > 100 ? cleaned[..100] : cleaned;
    }

    private void SaveManifest(List<DownloadedItem> items)
    {
        Directory.CreateDirectory(_downloadsDir);
        File.WriteAllText(_manifestPath, JsonSerializer.Serialize(items, JsonOptions));
    }
}
