using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using JellyfinClient.Services;

namespace JellyfinClient.Controls;

public static class CachedImage
{
    private const int MaxMemoryCacheEntries = 350;
    private const int EvictBatchSize = 70;
    private static readonly ConcurrentDictionary<string, BitmapImage> MemoryCache = new(StringComparer.Ordinal);
    private static readonly ConcurrentQueue<string> InsertionOrder = new();
    private static readonly System.Windows.Media.Animation.DoubleAnimation SharedFadeIn = CreateSharedFadeIn();

    private static System.Windows.Media.Animation.DoubleAnimation CreateSharedFadeIn()
    {
        var ease = new System.Windows.Media.Animation.CubicEase
        {
            EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut
        };
        ease.Freeze();
        var anim = new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140))
        {
            EasingFunction = ease,
            FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop
        };
        System.Windows.Media.Animation.Timeline.SetDesiredFrameRate(anim, 60);
        anim.Freeze();
        return anim;
    }

    public static readonly DependencyProperty SourceUrlProperty =
        DependencyProperty.RegisterAttached(
            "SourceUrl",
            typeof(string),
            typeof(CachedImage),
            new PropertyMetadata(null, OnSourceUrlChanged));

    public static readonly DependencyProperty DecodeWidthProperty =
        DependencyProperty.RegisterAttached(
            "DecodeWidth",
            typeof(int),
            typeof(CachedImage),
            new PropertyMetadata(0));

    public static string? GetSourceUrl(DependencyObject obj) => (string?)obj.GetValue(SourceUrlProperty);
    public static void SetSourceUrl(DependencyObject obj, string? value) => obj.SetValue(SourceUrlProperty, value);

    public static int GetDecodeWidth(DependencyObject obj) => (int)obj.GetValue(DecodeWidthProperty);
    public static void SetDecodeWidth(DependencyObject obj, int value) => obj.SetValue(DecodeWidthProperty, value);

    public static void ClearMemoryCache()
    {
        MemoryCache.Clear();
        while (InsertionOrder.TryDequeue(out _)) { }
    }

    private static void AddToMemoryCache(string key, BitmapImage bitmap)
    {
        if (MemoryCache.TryAdd(key, bitmap))
        {
            InsertionOrder.Enqueue(key);
            if (MemoryCache.Count > MaxMemoryCacheEntries)
            {
                for (var i = 0; i < EvictBatchSize && InsertionOrder.TryDequeue(out var oldestKey); i++)
                {
                    MemoryCache.TryRemove(oldestKey, out _);
                }
            }
        }
        else
        {
            MemoryCache[key] = bitmap;
        }
    }

    private static async void OnSourceUrlChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Image image)
        {
            return;
        }

        var url = e.NewValue as string;
        if (string.IsNullOrWhiteSpace(url))
        {
            image.Source = null;
            return;
        }

        var decodeWidth = GetDecodeWidth(image);
        var memKey = $"{decodeWidth}|{url}";

        // Instant 0ms hit from in-memory frozen BitmapImage cache
        if (MemoryCache.TryGetValue(memKey, out var cached))
        {
            image.Source = cached;
            return;
        }

        try
        {
            var localPath = await ImageCacheService.GetOrDownloadAsync(url);
            if (localPath is null || !string.Equals(GetSourceUrl(image), url, StringComparison.Ordinal))
            {
                return;
            }

            var bitmap = await Task.Run(() => LoadFrozenBitmap(localPath, decodeWidth));
            if (bitmap is not null)
            {
                AddToMemoryCache(memKey, bitmap);
                if (string.Equals(GetSourceUrl(image), url, StringComparison.Ordinal))
                {
                    image.BeginAnimation(UIElement.OpacityProperty, null);
                    image.Opacity = 1;
                    image.Source = bitmap;
                    if (SystemParameters.ClientAreaAnimation)
                    {
                        image.BeginAnimation(UIElement.OpacityProperty, SharedFadeIn);
                    }
                }
            }
        }
        catch
        {
            // Ignore transient image load errors.
        }
    }

    private static BitmapImage? LoadFrozenBitmap(string filePath, int decodeWidth)
    {
        try
        {
            if (!File.Exists(filePath))
            {
                return null;
            }

            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            if (decodeWidth > 0)
            {
                bitmap.DecodePixelWidth = decodeWidth;
            }
            bitmap.UriSource = new Uri(filePath, UriKind.Absolute);
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;
        }
    }
}
