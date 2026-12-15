using SmartWallpaper.Core;

namespace SmartWallpaper.Daemon;

public sealed class Worker : BackgroundService
{
    private readonly ILogger<Worker> _logger;
    private readonly WallpaperDatabase _database;
    private readonly WallpaperIndexer _indexer;
    private readonly WallpaperController _controller;
    private readonly WallpaperScanCoordinator _scanCoordinator;

    public Worker(
        ILogger<Worker> logger,
        WallpaperDatabase database,
        WallpaperIndexer indexer,
        WallpaperController controller,
        WallpaperScanCoordinator scanCoordinator)
    {
        _logger = logger;
        _database = database;
        _indexer = indexer;
        _controller = controller;
        _scanCoordinator = scanCoordinator;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            if (_scanCoordinator.BeginScan(stoppingToken))
            {
                var scanResult = await Task.Run(
                    () => _indexer.ScanAllWatchedFolders(stoppingToken, _scanCoordinator.ReportProgress),
                    stoppingToken).ConfigureAwait(false);
                _scanCoordinator.CompleteScan(scanResult);
                _logger.LogInformation("Indexed {ImageCount} wallpapers; encountered {ErrorCount} errors.", scanResult.ImagesIndexed, scanResult.Errors);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            _scanCoordinator.CancelScan();
            return;
        }
        catch (Exception exception)
        {
            _scanCoordinator.FailScan(exception);
            _logger.LogError(exception, "The initial wallpaper scan failed.");
        }

        try
        {
            var reconciliation = _controller.ReconcileStartupWallpaper();
            if (!reconciliation.MatchesSavedWallpaper)
            {
                var wallpaper = reconciliation.AppliedWallpaper;
                if (wallpaper is not null)
                {
                    _logger.LogInformation("Applied startup wallpaper {FilePath}.", wallpaper.FilePath);
                }
            }
            else
            {
                _logger.LogInformation("The saved wallpaper is still active; resuming its existing timer.");
            }
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Could not reconcile the wallpaper with the saved startup state.");
        }

        DateTimeOffset? pausedAt = null;
        var pausedDuration = TimeSpan.Zero;
        var observedLastChanged = _database.GetSettings().LastChangedUtc;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var settings = _database.GetSettings();
                var fullscreenPause = settings.PauseOnFullscreen && DesktopWallpaper.IsFullscreenWindowActive();
                var isPaused = _controller.IsPaused || fullscreenPause;
                var now = DateTimeOffset.UtcNow;
                if (settings.LastChangedUtc != observedLastChanged)
                {
                    observedLastChanged = settings.LastChangedUtc;
                    pausedDuration = TimeSpan.Zero;
                    if (pausedAt.HasValue)
                    {
                        pausedAt = now;
                    }
                }

                if (isPaused)
                {
                    pausedAt ??= now;
                    var pauseCheck = fullscreenPause ? TimeSpan.FromSeconds(2) : TimeSpan.FromDays(1);
                    await _controller.WaitForChangeOrTimeoutAsync(pauseCheck, stoppingToken).ConfigureAwait(false);
                    continue;
                }

                if (pausedAt is { } pauseStart)
                {
                    pausedDuration += now - pauseStart;
                    pausedAt = null;
                }

                if (settings.LastChangedUtc is not { } lastChanged)
                {
                    if (!ApplyScheduledWallpaper())
                    {
                        await _controller.WaitForChangeOrTimeoutAsync(TimeSpan.FromMinutes(1), stoppingToken).ConfigureAwait(false);
                    }

                    pausedDuration = TimeSpan.Zero;
                    continue;
                }

                var elapsed = now - lastChanged - pausedDuration;
                var remaining = TimeSpan.FromSeconds(settings.IntervalSeconds) - elapsed;
                if (remaining <= TimeSpan.Zero)
                {
                    if (!ApplyScheduledWallpaper())
                    {
                        await _controller.WaitForChangeOrTimeoutAsync(TimeSpan.FromMinutes(1), stoppingToken).ConfigureAwait(false);
                    }

                    pausedDuration = TimeSpan.Zero;
                    continue;
                }

                var wait = settings.PauseOnFullscreen && remaining > TimeSpan.FromSeconds(2)
                    ? TimeSpan.FromSeconds(2)
                    : remaining;
                await _controller.WaitForChangeOrTimeoutAsync(wait, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "The wallpaper timer failed.");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken).ConfigureAwait(false);
            }
        }
    }

    private bool ApplyScheduledWallpaper()
    {
        var wallpaper = _controller.ApplyNext();
        if (wallpaper is null)
        {
            _logger.LogDebug("No wallpaper is currently available to apply.");
            return false;
        }

        _logger.LogInformation("Changed wallpaper to {FilePath}.", wallpaper.FilePath);
        return true;
    }

}
