using SmartWallpaper.Core;

namespace SmartWallpaper.Daemon;

public sealed class WallpaperController(WallpaperDatabase database)
{
    private readonly object _stateLock = new();
    private readonly object _operationLock = new();
    private readonly Stack<PreviousWallpaperState> _previousMonitorStates = new();
    private readonly SemaphoreSlim _changeSignal = new(0, 1);
    private bool _paused;

    public bool IsPaused
    {
        get
        {
            lock (_stateLock)
            {
                return _paused;
            }
        }
    }

    public bool TogglePause()
    {
        lock (_stateLock)
        {
            _paused = !_paused;
            SignalChanged();
            return _paused;
        }
    }

    public WallpaperItem? ApplyNext()
    {
        lock (_operationLock)
        {
            return ApplyNextCore();
        }
    }

    private WallpaperItem? ApplyNextCore()
    {
        var settings = database.GetSettings();
        var selections = new List<(string? MonitorId, WallpaperItem Item)>();
        var monitorIds = settings.MultiMonitorMode == MultiMonitorMode.DifferentPerMonitor
            ? DesktopWallpaper.GetMonitorIds()
            : Array.Empty<string>();

        if (monitorIds.Count > 1)
        {
            for (var index = 0; index < monitorIds.Count; index++)
            {
                var item = database.GetNextWallpaper(advanceFavoriteSchedule: index == 0);
                if (item is null)
                {
                    break;
                }

                selections.Add((monitorIds[index], item));
            }
        }
        else
        {
            var item = database.GetNextWallpaper();
            if (item is not null)
            {
                selections.Add((null, item));
            }
        }

        if (selections.Count == 0)
        {
            return null;
        }

        PushCurrentMonitorState();
        var displayPaths = new List<(string? MonitorId, string FilePath)>(selections.Count);
        foreach (var (monitorId, item) in selections)
        {
            displayPaths.Add((monitorId, ExifOrientationCorrector.GetDisplayPath(item.FilePath)));
        }

        DesktopWallpaper.Apply(displayPaths, settings.FitMode);
        database.SetCurrentWallpaper(displayPaths[0].FilePath, DateTimeOffset.UtcNow, selections[0].Item.FilePath);
        SignalChanged();
        return selections[0].Item;
    }

    public (bool MatchesSavedWallpaper, WallpaperItem? AppliedWallpaper) ReconcileStartupWallpaper()
    {
        lock (_operationLock)
        {
            var settings = database.GetSettings();
            var activeWallpaper = DesktopWallpaper.GetCurrentWallpaper(
                settings.MultiMonitorMode == MultiMonitorMode.SameOnAll);
            if (SamePath(settings.CurrentWallpaperPath, activeWallpaper))
            {
                return (true, null);
            }

            return (false, ApplyNextCore());
        }
    }

    public WallpaperItem? ApplyPrevious()
    {
        lock (_operationLock)
        {
            return ApplyPreviousCore();
        }
    }

    private WallpaperItem? ApplyPreviousCore()
    {
        var settings = database.GetSettings();
        var previous = database.GetPreviousWallpaper();
        PreviousWallpaperState? previousState = null;
        lock (_stateLock)
        {
            if (_previousMonitorStates.Count > 0)
            {
                previousState = _previousMonitorStates.Pop();
            }
        }

        if (previousState is { MonitorPaths.Count: > 0 })
        {
            var displayPaths = previousState.MonitorPaths
                .Select(pair => (MonitorId: (string?)pair.Key, FilePath: pair.Value))
                .ToArray();
            DesktopWallpaper.Apply(displayPaths, settings.FitMode);
            database.SetCurrentWallpaper(
                displayPaths[0].FilePath,
                DateTimeOffset.UtcNow,
                previousState.Wallpaper?.FilePath ?? displayPaths[0].FilePath);
            SignalChanged();
            return previousState.Wallpaper ?? database.GetWallpapers().FirstOrDefault(item =>
                string.Equals(item.FilePath, displayPaths[0].FilePath, StringComparison.OrdinalIgnoreCase)) ??
                new WallpaperItem(0, 0, displayPaths[0].FilePath, Path.GetFileName(displayPaths[0].FilePath), 0, 0, 0, null, 0, 0, true, false, false);
        }

        if (previous is null)
        {
            return null;
        }

        var path = ExifOrientationCorrector.GetDisplayPath(previous.FilePath);
        var monitorPaths = settings.MultiMonitorMode == MultiMonitorMode.DifferentPerMonitor
            ? DesktopWallpaper.GetMonitorIds().Select(id => ((string?)id, path)).ToArray()
            : new[] { ((string?)null, path) };
        DesktopWallpaper.Apply(monitorPaths, settings.FitMode);
        database.SetCurrentWallpaper(path, DateTimeOffset.UtcNow, previous.FilePath);
        SignalChanged();
        return previous;
    }

    public ScanResult RescanFolders(CancellationToken cancellationToken = default)
    {
        var result = new WallpaperIndexer(database).ScanAllWatchedFolders(cancellationToken);
        NotifyStateChanged();
        return result;
    }

    public void ApplySettings(WallpaperAppSettings requestedSettings)
    {
        lock (_operationLock)
        {
            ApplySettingsCore(requestedSettings);
        }
    }

    private void ApplySettingsCore(WallpaperAppSettings requestedSettings)
    {
        ArgumentNullException.ThrowIfNull(requestedSettings);
        if (!Enum.IsDefined(requestedSettings.PlaybackMode) ||
            !Enum.IsDefined(requestedSettings.FitMode) ||
            !Enum.IsDefined(requestedSettings.MultiMonitorMode) ||
            !Enum.IsDefined(requestedSettings.OrientationFilter))
        {
            throw new ArgumentOutOfRangeException(nameof(requestedSettings), "One or more settings contain an unsupported value.");
        }

        var currentSettings = database.GetSettings();
        var settings = requestedSettings with
        {
            CurrentWallpaperPath = currentSettings.CurrentWallpaperPath,
            LastChangedUtc = currentSettings.LastChangedUtc,
            CurrentCycleNumber = currentSettings.CurrentCycleNumber
        };
        database.SaveSettings(settings);

        if (settings.CurrentWallpaperPath is { Length: > 0 } currentPath && File.Exists(currentPath))
        {
            IReadOnlyList<(string? MonitorId, string FilePath)> paths;
            if (settings.MultiMonitorMode == MultiMonitorMode.DifferentPerMonitor)
            {
                var existing = DesktopWallpaper.GetCurrentWallpapers();
                paths = existing.Count > 0
                    ? existing.Select(pair => ((string?)pair.Key, pair.Value)).ToArray()
                    : DesktopWallpaper.GetMonitorIds().Select(id => ((string?)id, currentPath)).ToArray();
            }
            else
            {
                paths = new[] { ((string?)null, currentPath) };
            }

            DesktopWallpaper.Apply(paths, settings.FitMode);
        }

        SignalChanged();
    }

    public void NotifyStateChanged() => SignalChanged();

    public void ReshuffleCycle()
    {
        lock (_operationLock)
        {
            database.ReshuffleCurrentCycle();
            SignalChanged();
        }
    }

    public WallpaperStatus GetStatus()
    {
        var settings = database.GetSettings();
        return new WallpaperStatus(
            IsPaused,
            settings.CurrentWallpaperPath,
            settings.LastChangedUtc,
            settings.IntervalSeconds,
            settings.PlaybackMode.ToString(),
            settings.FitMode.ToString(),
            settings.MultiMonitorMode.ToString());
    }

    public async Task WaitForChangeOrTimeoutAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (_changeSignal.Wait(0))
        {
            return;
        }

        using var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var changeTask = _changeSignal.WaitAsync(linkedCancellation.Token);
        var delayTask = Task.Delay(timeout, linkedCancellation.Token);
        await Task.WhenAny(changeTask, delayTask).ConfigureAwait(false);
        linkedCancellation.Cancel();
        try
        {
            await changeTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    private void PushCurrentMonitorState()
    {
        var state = DesktopWallpaper.GetCurrentWallpapers();
        if (state.Count == 0)
        {
            return;
        }

        lock (_stateLock)
        {
            if (_previousMonitorStates.Count == 20)
            {
                var states = _previousMonitorStates.Take(19).Reverse().ToArray();
                _previousMonitorStates.Clear();
                foreach (var item in states)
                {
                    _previousMonitorStates.Push(item);
                }
            }

            _previousMonitorStates.Push(new PreviousWallpaperState(state, database.GetCurrentWallpaper()));
        }
    }

    private sealed record PreviousWallpaperState(
        IReadOnlyDictionary<string, string> MonitorPaths,
        WallpaperItem? Wallpaper);

    private void SignalChanged()
    {
        try
        {
            _changeSignal.Release();
        }
        catch (SemaphoreFullException)
        {
        }
    }

    private static bool SamePath(string? first, string? second)
    {
        if (string.IsNullOrWhiteSpace(first) || string.IsNullOrWhiteSpace(second))
        {
            return false;
        }

        try
        {
            return string.Equals(Path.GetFullPath(first), Path.GetFullPath(second), StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException)
        {
            return string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
        }
    }
}

public sealed record WallpaperStatus(
    bool Paused,
    string? CurrentWallpaperPath,
    DateTimeOffset? LastChangedUtc,
    int IntervalSeconds,
    string PlaybackMode,
    string FitMode,
    string MultiMonitorMode);