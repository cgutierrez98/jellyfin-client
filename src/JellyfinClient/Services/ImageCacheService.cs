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
    private static volatile bool _cacheDirReady;

    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        MaxConnectionsPerServer = 12,
        AutomaticDecompression = System.Net.DecompressionMethods.All
    })
    {
        Timeout = TimeSpan.FromSeconds(15)
    };

    private static readonly ConcurrentDictionary<string, string> PathCache = new(StringComparer.Ordinal);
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

            var count = 0;
            long total = 0;
            foreach (var file in new DirectoryInfo(CacheDirectory).EnumerateFiles("*.img"))
            {
                count++;
                total += file.Length;
            }
            return (count, total);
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
            PathCache.Clear();
            _cacheDirReady = false;
        }
        catch
        {
            // Ignore.
        }
    }

    public static string GetCacheFilePath(string url, string? cacheDirectory = null)
    {
        if (cacheDirectory is null && PathCache.TryGetValue(url, out var cachedPath))
        {
            return cachedPath;
        }

        var dir = cacheDirectory ?? CacheDirectory;
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(url));
        var name = Convert.ToHexString(hash).ToLowerInvariant() + ".img";
        var fullPath = Path.Combine(dir, name);
        if (cacheDirectory is null && PathCache.Count < 4000)
        {
            PathCache.TryAdd(url, fullPath);
        }
        return fullPath;
    }

    public static Task<string?> GetOrDownloadAsync(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return Task.FromResult<string?>(null);
        }

        // Skip Windows filesystem probe for remote HTTP(S) URLs
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult<string?>(File.Exists(url) ? url : null);
        }

        var path = GetCacheFilePath(url);
        var info = new FileInfo(path);
        if (info.Exists && info.Length > 0)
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
            var info = new FileInfo(targetPath);
            if (info.Exists && info.Length > 0)
            {
                return targetPath;
            }

            if (!_cacheDirReady)
            {
                Directory.CreateDirectory(CacheDirectory);
                _cacheDirReady = true;
            }
            using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var tempPath = targetPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            long written;
            await using (var src = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
            await using (var dst = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
            {
                await src.CopyToAsync(dst).ConfigureAwait(false);
                written = dst.Length;
            }
            if (written == 0)
            {
                try { File.Delete(tempPath); } catch { }
                return null;
            }
            File.Move(tempPath, targetPath, overwrite: true);

            // Periodically prune oldest files off-gate if disk cache exceeds 250 MB
            if (Interlocked.Increment(ref _writesSincePrune) >= 25)
            {
                Interlocked.Exchange(ref _writesSincePrune, 0);
                _ = Task.Run(() => PruneCache(DefaultMaxCacheBytes));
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
