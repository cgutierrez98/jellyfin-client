using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;

namespace JellyfinClient.Services;

public static class ImageCacheService
{
    private const long DefaultMaxCacheBytes = 250L * 1024 * 1024; // 250 MB
    private static int _writesSincePrune;

    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(15)
    };

    private static readonly ConcurrentDictionary<string, Task<string?>> InFlight = new(StringComparer.Ordinal);
    private static readonly SemaphoreSlim DownloadGate = new(8, 8);

    public static string CacheDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "JellyfinClient",
        "cache",
        "images");

    public static (int FileCount, long TotalBytes) GetCacheStats()
    {
        try
        {
            if (!Directory.Exists(CacheDirectory))
            {
                return (0, 0);
            }

            var files = new DirectoryInfo(CacheDirectory).EnumerateFiles("*.img").ToList();
            return (files.Count, files.Sum(f => f.Length));
        }
        catch
        {
            return (0, 0);
        }
    }

    public static string GetCacheSummary()
    {
        var (count, bytes) = GetCacheStats();
        var mb = bytes / (1024.0 * 1024.0);
        return $"{count} imágenes en caché ({mb:0.0} MB)";
    }

    public static void ClearCache()
    {
        try
        {
            if (!Directory.Exists(CacheDirectory))
            {
                return;
            }

            foreach (var file in Directory.EnumerateFiles(CacheDirectory))
            {
                try { File.Delete(file); } catch { /* Ignore locked files. */ }
            }
        }
        catch
        {
            // Ignore.
        }
    }

    public static string GetCacheFilePath(string url, string? cacheDirectory = null)
    {
        var dir = cacheDirectory ?? CacheDirectory;
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(url));
        var name = Convert.ToHexString(hash).ToLowerInvariant() + ".img";
        return Path.Combine(dir, name);
    }

    public static Task<string?> GetOrDownloadAsync(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return Task.FromResult<string?>(null);
        }

        if (File.Exists(url))
        {
            return Task.FromResult<string?>(url);
        }

        var path = GetCacheFilePath(url);
        if (File.Exists(path) && new FileInfo(path).Length > 0)
        {
            return Task.FromResult<string?>(path);
        }

        return InFlight.GetOrAdd(url, key => DownloadAndCacheAsync(key, path));
    }

    private static async Task<string?> DownloadAndCacheAsync(string url, string targetPath)
    {
        await DownloadGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (File.Exists(targetPath) && new FileInfo(targetPath).Length > 0)
            {
                return targetPath;
            }

            Directory.CreateDirectory(CacheDirectory);
            var bytes = await Http.GetByteArrayAsync(url).ConfigureAwait(false);
            if (bytes.Length == 0)
            {
                return null;
            }

            var tempPath = targetPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            await File.WriteAllBytesAsync(tempPath, bytes).ConfigureAwait(false);
            File.Move(tempPath, targetPath, overwrite: true);

            // Periodically prune oldest files if disk cache exceeds 250 MB
            if (Interlocked.Increment(ref _writesSincePrune) >= 25)
            {
                Interlocked.Exchange(ref _writesSincePrune, 0);
                PruneCache(DefaultMaxCacheBytes);
            }

            return targetPath;
        }
        catch
        {
            return null;
        }
        finally
        {
            DownloadGate.Release();
            InFlight.TryRemove(url, out _);
        }
    }

    public static void PruneCache(long maxBytes = DefaultMaxCacheBytes, string? cacheDirectory = null)
    {
        try
        {
            var dir = cacheDirectory ?? CacheDirectory;
            if (!Directory.Exists(dir))
            {
                return;
            }

            var files = new DirectoryInfo(dir)
                .EnumerateFiles("*.img")
                .OrderBy(f => f.LastWriteTimeUtc)
                .ToList();

            var total = files.Sum(f => f.Length);
            if (total <= maxBytes)
            {
                return;
            }

            foreach (var file in files)
            {
                if (total <= maxBytes)
                {
                    break;
                }

                try
                {
                    var len = file.Length;
                    file.Delete();
                    total -= len;
                }
                catch
                {
                    // Ignore locked files.
                }
            }
        }
        catch
        {
            // Ignore pruning errors.
        }
    }
}
