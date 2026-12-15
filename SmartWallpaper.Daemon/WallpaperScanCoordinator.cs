using SmartWallpaper.Core;

namespace SmartWallpaper.Daemon;

public sealed class WallpaperScanCoordinator(
    WallpaperIndexer indexer,
    WallpaperController controller,
    ILogger<WallpaperScanCoordinator> logger)
{
    private readonly object _gate = new();
    private WallpaperScanStatus _status = new(false, 0, 0, 0, false);
    private CancellationToken _activeScanToken;
    private bool _rescanRequested;

    public WallpaperScanStatus GetStatus()
    {
        lock (_gate)
        {
            return _status;
        }
    }

    public bool TryStart(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_status.IsScanning)
            {
                _rescanRequested = true;
                return false;
            }

            _activeScanToken = cancellationToken;
            _status = new WallpaperScanStatus(true, 0, 0, 0, false);
        }

        _ = Task.Run(() => Scan(cancellationToken));
        return true;
    }

    public bool BeginScan(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_status.IsScanning)
            {
                return false;
            }

            _activeScanToken = cancellationToken;
            _status = new WallpaperScanStatus(true, 0, 0, 0, false);
            return true;
        }
    }

    public void ReportProgress(ScanProgress progress)
    {
        lock (_gate)
        {
            _status = new WallpaperScanStatus(
                true,
                progress.FilesExamined,
                progress.ImagesIndexed,
                progress.Errors,
                false);
        }
    }

    public void CompleteScan(ScanResult result)
    {
        controller.NotifyStateChanged();
        var followUpToken = FinalizeScan(new WallpaperScanStatus(
            false,
            result.FilesExamined,
            result.ImagesIndexed,
            result.Errors,
            true));

        logger.LogInformation(
            "Indexed {ImageCount} wallpapers from {FileCount} files; encountered {ErrorCount} errors.",
            result.ImagesIndexed,
            result.FilesExamined,
            result.Errors);

        StartFollowUpScan(followUpToken);
    }

    public void CancelScan()
    {
        lock (_gate)
        {
            _rescanRequested = false;
            _status = _status with { IsScanning = false, Completed = false };
        }
    }

    public void FailScan(Exception exception)
    {
        logger.LogError(exception, "The wallpaper folder scan failed.");
        var status = GetStatus();
        var followUpToken = FinalizeScan(status with
        {
            IsScanning = false,
            Errors = status.Errors + 1,
            Completed = true
        });
        StartFollowUpScan(followUpToken);
    }

    private void Scan(CancellationToken cancellationToken)
    {
        try
        {
            var result = indexer.ScanAllWatchedFolders(cancellationToken, ReportProgress);
            CompleteScan(result);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            CancelScan();
        }
        catch (Exception exception)
        {
            FailScan(exception);
        }
    }

    private CancellationToken? FinalizeScan(WallpaperScanStatus completedStatus)
    {
        lock (_gate)
        {
            if (_rescanRequested && !_activeScanToken.IsCancellationRequested)
            {
                _rescanRequested = false;
                _status = new WallpaperScanStatus(true, 0, 0, 0, false);
                return _activeScanToken;
            }

            _rescanRequested = false;
            _status = completedStatus;
            return null;
        }
    }

    private void StartFollowUpScan(CancellationToken? cancellationToken)
    {
        if (cancellationToken is { } token)
        {
            _ = Task.Run(() => Scan(token));
        }
    }
}
