using System.Threading.Channels;
using SmartWallpaper.Core;

namespace SmartWallpaper.Daemon;

internal sealed class FolderWatcherService : BackgroundService
{
    private static readonly TimeSpan ChangeDebounceDelay = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan FileRetryDelay = TimeSpan.FromMilliseconds(250);
    private const int FileIndexAttempts = 4;

    private readonly WallpaperDatabase _database;
    private readonly WallpaperIndexer _indexer;
    private readonly WallpaperController _controller;
    private readonly ILogger<FolderWatcherService> _logger;
    private readonly Dictionary<int, WatchedFolderWatcher> _watchers = new();
    private readonly Channel<FolderChange> _changes = Channel.CreateBounded<FolderChange>(new BoundedChannelOptions(512)
    {
        SingleReader = true,
        SingleWriter = false,
        FullMode = BoundedChannelFullMode.Wait
    });
    private int _rescanRequired;

    public FolderWatcherService(
        WallpaperDatabase database,
        WallpaperIndexer indexer,
        WallpaperController controller,
        ILogger<FolderWatcherService> logger)
    {
        _database = database;
        _indexer = indexer;
        _controller = controller;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var processor = ProcessChangesAsync(stoppingToken);
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
            do
            {
                SyncWatchers();
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            foreach (var watcher in _watchers.Values)
            {
                watcher.Dispose();
            }

            _watchers.Clear();
            _changes.Writer.TryComplete();
        }

        try
        {
            await processor.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private void SyncWatchers()
    {
        var enabledFolders = _database.GetWatchedFolders().Where(folder => folder.Enabled).ToDictionary(folder => folder.Id);
        foreach (var (folderId, watcher) in _watchers.ToArray())
        {
            if (!enabledFolders.TryGetValue(folderId, out var folder) ||
                !string.Equals(folder.FolderPath, watcher.Folder.FolderPath, StringComparison.OrdinalIgnoreCase) ||
                folder.IncludeSubfolders != watcher.Folder.IncludeSubfolders)
            {
                watcher.Dispose();
                _watchers.Remove(folderId);
            }
        }

        foreach (var folder in enabledFolders.Values)
        {
            if (_watchers.ContainsKey(folder.Id) || !Directory.Exists(folder.FolderPath))
            {
                continue;
            }

            try
            {
                var watcher = new FileSystemWatcher(folder.FolderPath)
                {
                    IncludeSubdirectories = folder.IncludeSubfolders,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                    Filter = "*",
                    InternalBufferSize = 32 * 1024,
                    EnableRaisingEvents = false
                };
                var registration = new WatchedFolderWatcher(folder, watcher);
                watcher.Created += (_, args) => Enqueue(registration, args.FullPath, ChangeKind.Changed);
                watcher.Changed += (_, args) => Enqueue(registration, args.FullPath, ChangeKind.Changed);
                watcher.Deleted += (_, args) => Enqueue(registration, args.FullPath, ChangeKind.Deleted);
                watcher.Renamed += (_, args) =>
                {
                    Enqueue(registration, args.OldFullPath, ChangeKind.Deleted);
                    Enqueue(registration, args.FullPath, Directory.Exists(args.FullPath) ? ChangeKind.Rescan : ChangeKind.Changed);
                };
                watcher.Error += (_, _) => Enqueue(registration, folder.FolderPath, ChangeKind.Rescan);
                watcher.EnableRaisingEvents = true;
                _watchers.Add(folder.Id, registration);
                _logger.LogInformation("Watching folder {FolderPath}.", folder.FolderPath);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
            {
                _logger.LogWarning(exception, "Could not watch folder {FolderPath}.", folder.FolderPath);
            }
        }
    }

    private void Enqueue(WatchedFolderWatcher watcher, string path, ChangeKind kind)
    {
        if (!_changes.Writer.TryWrite(new FolderChange(watcher.Folder.Id, watcher.Folder.FolderPath, path, kind)))
        {
            Interlocked.Exchange(ref _rescanRequired, 1);
        }
    }

    private async Task ProcessChangesAsync(CancellationToken cancellationToken)
    {
        await foreach (var firstChange in _changes.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            var batch = new Dictionary<string, FolderChange>(StringComparer.OrdinalIgnoreCase)
            {
                [firstChange.Path] = firstChange
            };

            while (true)
            {
                await Task.Delay(ChangeDebounceDelay, cancellationToken).ConfigureAwait(false);
                var receivedChanges = false;
                while (_changes.Reader.TryRead(out var change))
                {
                    batch[change.Path] = change;
                    receivedChanges = true;
                }

                if (!receivedChanges)
                {
                    break;
                }
            }

            var indexedAny = false;
            foreach (var change in batch.Values)
            {
                try
                {
                    switch (change.Kind)
                    {
                        case ChangeKind.Rescan:
                            var result = _indexer.ScanAllWatchedFolders(cancellationToken);
                            _logger.LogInformation("Watcher recovery indexed {ImageCount} wallpapers; encountered {ErrorCount} errors.", result.ImagesIndexed, result.Errors);
                            _controller.NotifyStateChanged();
                            break;
                        case ChangeKind.Deleted:
                            _database.MarkWallpapersMissingUnderPath(change.Path);
                            break;
                        case ChangeKind.Changed when File.Exists(change.Path) && WallpaperIndexer.IsSupportedImage(change.Path):
                            indexedAny |= await IndexChangedFileAsync(change, cancellationToken).ConfigureAwait(false);
                            break;
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    _logger.LogDebug(exception, "Could not update indexed file {FilePath}.", change.Path);
                }
                catch (Exception exception)
                {
                    _logger.LogWarning(exception, "Failed to process a change under {FolderPath}.", change.FolderPath);
                }
            }

            if (indexedAny)
            {
                _controller.NotifyStateChanged();
            }

            if (Interlocked.Exchange(ref _rescanRequired, 0) != 0)
            {
                var result = _indexer.ScanAllWatchedFolders(cancellationToken);
                _logger.LogInformation("Watcher overflow recovery indexed {ImageCount} wallpapers; encountered {ErrorCount} errors.", result.ImagesIndexed, result.Errors);
                _controller.NotifyStateChanged();
            }
        }
    }

    private async Task<bool> IndexChangedFileAsync(FolderChange change, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < FileIndexAttempts; attempt++)
        {
            if (!File.Exists(change.Path))
            {
                return false;
            }

            try
            {
                if (_indexer.IndexFile(change.FolderId, change.Path, calculateFileHash: false))
                {
                    _logger.LogDebug("Incrementally indexed image {FilePath} from its header.", change.Path);
                    return true;
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                _logger.LogDebug(exception, "Image {FilePath} is not ready to index yet.", change.Path);
            }

            if (attempt < FileIndexAttempts - 1)
            {
                await Task.Delay(FileRetryDelay, cancellationToken).ConfigureAwait(false);
            }
        }

        _logger.LogDebug("Could not read an image header after file-change retries: {FilePath}.", change.Path);
        return false;
    }

    private sealed record WatchedFolderWatcher(WatchedFolder Folder, FileSystemWatcher FileSystemWatcher) : IDisposable
    {
        public void Dispose() => FileSystemWatcher.Dispose();
    }

    private sealed record FolderChange(int FolderId, string FolderPath, string Path, ChangeKind Kind);

    private enum ChangeKind
    {
        Changed,
        Deleted,
        Rescan
    }
}