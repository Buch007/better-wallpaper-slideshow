namespace SmartWallpaper.Core;

public enum PlaybackMode
{
    Shuffle,
    Sequential
}

public enum FitMode
{
    Fill,
    Fit,
    Stretch,
    Tile,
    Center,
    Span
}

public enum MultiMonitorMode
{
    SameOnAll,
    DifferentPerMonitor
}

public enum OrientationFilter
{
    All,
    LandscapeOnly,
    PortraitOnly
}

public sealed record WatchedFolder(int Id, string FolderPath, bool IncludeSubfolders, bool Enabled);

public sealed record FolderImageCount(int FolderId, int ImageCount);

public sealed record WallpaperCycleProgress(int Shown, int Total);

public sealed record WallpaperItem(
    int Id,
    int FolderId,
    string FilePath,
    string FileName,
    int Width,
    int Height,
    double AspectRatio,
    string? FileHash,
    long CycleNumber,
    int ShuffleOrder,
    bool Shown,
    bool Missing,
    bool IsFavorite);

public sealed record WallpaperGalleryItem(int Id, string FilePath, string FileName, int Width, int Height, bool IsFavorite);

public sealed record WallpaperAppSettings(
    string? CurrentWallpaperPath,
    DateTimeOffset? LastChangedUtc,
    int IntervalSeconds,
    PlaybackMode PlaybackMode,
    FitMode FitMode,
    MultiMonitorMode MultiMonitorMode,
    OrientationFilter OrientationFilter,
    bool PauseOnFullscreen,
    long CurrentCycleNumber)
{
    public static WallpaperAppSettings Default { get; } = new(
        null,
        null,
        300,
        PlaybackMode.Shuffle,
        FitMode.Fill,
        MultiMonitorMode.SameOnAll,
        OrientationFilter.All,
        true,
        1);
}

public sealed record ScanResult(int FilesExamined, int ImagesIndexed, int Errors);

public sealed record ScanProgress(int FilesExamined, int ImagesIndexed, int Errors);

public sealed record WallpaperScanStatus(
    bool IsScanning,
    int FilesExamined,
    int ImagesIndexed,
    int Errors,
    bool Completed);