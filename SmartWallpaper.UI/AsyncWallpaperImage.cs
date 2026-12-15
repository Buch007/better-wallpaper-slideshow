using System.IO;
using System.Security;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace SmartWallpaper.UI;

public sealed class AsyncWallpaperImage : Image
{
    private static readonly object CacheLock = new();
    private static readonly Dictionary<string, LinkedListNode<ThumbnailCacheEntry>> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly LinkedList<ThumbnailCacheEntry> LeastRecentlyUsed = new();
    private const int MaximumCachedThumbnails = 64;
    private const long MaximumCacheBytes = 8 * 1024 * 1024;
    private static long _cacheSizeBytes;
    private int _loadVersion;

    public static readonly DependencyProperty FilePathProperty = DependencyProperty.Register(
        nameof(FilePath), typeof(string), typeof(AsyncWallpaperImage), new PropertyMetadata(null, OnImagePropertyChanged));

    public static readonly DependencyProperty DecodePixelWidthProperty = DependencyProperty.Register(
        nameof(DecodePixelWidth), typeof(int), typeof(AsyncWallpaperImage), new PropertyMetadata(1000, OnImagePropertyChanged));

    public string? FilePath
    {
        get => (string?)GetValue(FilePathProperty);
        set => SetValue(FilePathProperty, value);
    }

    public int DecodePixelWidth
    {
        get => (int)GetValue(DecodePixelWidthProperty);
        set => SetValue(DecodePixelWidthProperty, value);
    }

    public event EventHandler? ImageReady;
    public event EventHandler? ImageUnavailable;

    private static void OnImagePropertyChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs eventArgs)
    {
        if (dependencyObject is AsyncWallpaperImage image)
        {
            image.LoadImage();
        }
    }

    private void LoadImage()
    {
        var loadVersion = Interlocked.Increment(ref _loadVersion);
        Source = null;
        var filePath = FilePath;
        if (string.IsNullOrWhiteSpace(filePath))
        {
            ImageUnavailable?.Invoke(this, EventArgs.Empty);
            return;
        }

        _ = LoadImageAsync(filePath, Math.Max(1, DecodePixelWidth), loadVersion);
    }

    private async Task LoadImageAsync(string filePath, int decodePixelWidth, int loadVersion)
    {
        BitmapSource? bitmap = null;
        try
        {
            bitmap = await Task.Run(() => LoadBitmap(filePath, decodePixelWidth));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SecurityException or NotSupportedException or ArgumentException or InvalidOperationException or FormatException)
        {
        }

        if (loadVersion != Volatile.Read(ref _loadVersion))
        {
            return;
        }

        await Dispatcher.InvokeAsync(() =>
        {
            if (loadVersion != Volatile.Read(ref _loadVersion))
            {
                return;
            }

            Source = bitmap;
            if (bitmap is null)
            {
                ImageUnavailable?.Invoke(this, EventArgs.Empty);
            }
            else
            {
                ImageReady?.Invoke(this, EventArgs.Empty);
            }
        });
    }

    private static BitmapSource LoadBitmap(string filePath, int decodePixelWidth)
    {
        var file = new FileInfo(filePath);
        if (!file.Exists)
        {
            throw new FileNotFoundException("Wallpaper image was not found.", filePath);
        }

        var cacheKey = $"{file.FullName}|{file.Length}|{file.LastWriteTimeUtc.Ticks}|{decodePixelWidth}";
        lock (CacheLock)
        {
            if (Cache.TryGetValue(cacheKey, out var cached))
            {
                LeastRecentlyUsed.Remove(cached);
                LeastRecentlyUsed.AddFirst(cached);
                return cached.Value.Image;
            }
        }

        using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelWidth = decodePixelWidth;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        CacheBitmap(cacheKey, image, Math.Max(1L, (long)image.PixelWidth * image.PixelHeight * 4));
        return image;
    }

    private static void CacheBitmap(string cacheKey, BitmapSource image, long imageSizeBytes)
    {
        if (imageSizeBytes > MaximumCacheBytes)
        {
            return;
        }

        lock (CacheLock)
        {
            if (Cache.TryGetValue(cacheKey, out var existing))
            {
                LeastRecentlyUsed.Remove(existing);
                LeastRecentlyUsed.AddFirst(existing);
                return;
            }

            var entry = new ThumbnailCacheEntry(cacheKey, image, imageSizeBytes);
            var node = LeastRecentlyUsed.AddFirst(entry);
            Cache.Add(cacheKey, node);
            _cacheSizeBytes += imageSizeBytes;

            while (_cacheSizeBytes > MaximumCacheBytes || Cache.Count > MaximumCachedThumbnails)
            {
                var leastRecent = LeastRecentlyUsed.Last!;
                LeastRecentlyUsed.RemoveLast();
                Cache.Remove(leastRecent.Value.Key);
                _cacheSizeBytes -= leastRecent.Value.SizeBytes;
            }
        }
    }

    private sealed record ThumbnailCacheEntry(string Key, BitmapSource Image, long SizeBytes);
}