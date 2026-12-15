using Microsoft.Win32;
using SmartWallpaper.Core;
using System.Windows;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace SmartWallpaper.UI;

public partial class MainWindow : Window
{
    private const int WallpaperGalleryPageSize = 80;
    private const string StartupTaskName = "SmartWallpaper";
    private const string StartupRunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupRunValueName = "SmartWallpaper";
    private readonly WallpaperDatabase _database = new();
    private readonly WallpaperIndexer _indexer;
    private readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private WallpaperAppSettings _settings = WallpaperAppSettings.Default;
    private DateTimeOffset? _lastChangedUtc;
    private int _intervalSeconds;
    private bool _isLoading;
    private bool _pollingDaemon;
    private bool _daemonOnline;
    private bool _paused;
    private int _pollCountdown;
    private int _consecutiveDaemonFailures;
    private int _galleryRefreshVersion;
    private int _wallpaperGalleryPageIndex;
    private FitMode _fitMode;
    private string? _lastPreviewPath;

    public MainWindow()
    {
        InitializeComponent();
        _indexer = new WallpaperIndexer(_database);

        _isLoading = true;
        ConfigureSettingChoices();
        LoadSettingsIntoControls();
        RefreshFolders();
        RefreshWallpaperPreview();
        RefreshCycleProgress();
        var startupStatus = RunScheduledTask(query: true);
        StartupTaskToggle.IsChecked = startupStatus.Success;
        StartupTaskStatusText.Text = startupStatus.Success ? startupStatus.Message : "Not enabled";
        _isLoading = false;

        _refreshTimer.Tick += RefreshTimer_Tick;
        _refreshTimer.Start();
        Loaded += MainWindow_Loaded;
        _ = RefreshDaemonStatusAsync();
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e) =>
        await RefreshWallpaperGalleryAsync();

    private void ConfigureSettingChoices()
    {
        PlaybackModeCombo.ItemsSource = new[]
        {
            new SettingChoice<PlaybackMode>("Smart Shuffle (No Repeats)", PlaybackMode.Shuffle),
            new SettingChoice<PlaybackMode>("Sequential (Alphabetical)", PlaybackMode.Sequential)
        };
        MultiMonitorCombo.ItemsSource = new[]
        {
            new SettingChoice<MultiMonitorMode>("Same wallpaper on all displays", MultiMonitorMode.SameOnAll),
            new SettingChoice<MultiMonitorMode>("Unique wallpaper per display", MultiMonitorMode.DifferentPerMonitor)
        };
        OrientationCombo.ItemsSource = new[]
        {
            new SettingChoice<OrientationFilter>("All orientations", OrientationFilter.All),
            new SettingChoice<OrientationFilter>("Landscape only", OrientationFilter.LandscapeOnly),
            new SettingChoice<OrientationFilter>("Portrait only", OrientationFilter.PortraitOnly)
        };
    }

    private void LoadSettingsIntoControls()
    {
        _settings = _database.GetSettings();
        _intervalSeconds = _settings.IntervalSeconds;
        _lastChangedUtc = _settings.LastChangedUtc;
        PlaybackModeCombo.SelectedValue = _settings.PlaybackMode;
        MultiMonitorCombo.SelectedValue = _settings.MultiMonitorMode;
        OrientationCombo.SelectedValue = _settings.OrientationFilter;
        PauseFullscreenCheckBox.IsChecked = _settings.PauseOnFullscreen;
        SetFitMode(_settings.FitMode);

        var (value, unit) = GetIntervalDisplay(_settings.IntervalSeconds);
        IntervalValueBox.Text = value.ToString(CultureInfo.InvariantCulture);
        IntervalUnitCombo.SelectedItem = IntervalUnitCombo.Items
            .OfType<ComboBoxItem>()
            .First(item => string.Equals(item.Tag?.ToString(), unit, StringComparison.Ordinal));
        PlaybackSummaryText.Text = _settings.PlaybackMode == PlaybackMode.Shuffle
            ? "Smart Shuffle"
            : "Sequential";
        FitSummaryText.Text = _settings.FitMode.ToString();
    }

    private static (int Value, string Unit) GetIntervalDisplay(int intervalSeconds)
    {
        if (intervalSeconds % 86_400 == 0)
        {
            return (intervalSeconds / 86_400, "Days");
        }

        if (intervalSeconds % 3_600 == 0)
        {
            return (intervalSeconds / 3_600, "Hours");
        }

        if (intervalSeconds % 60 == 0)
        {
            return (intervalSeconds / 60, "Minutes");
        }

        return (intervalSeconds, "Seconds");
    }

    private async void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choose a wallpaper folder",
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            _database.AddWatchedFolder(dialog.FolderName, includeSubfolders: true);
            RefreshFolders();
            StatusText.Text = "Folder added. Scanning images now.";
            await RunFolderScanAsync();
        }
        catch (Exception)
        {
            StatusText.Text = "That folder could not be added. Check that you can access it and try again.";
        }
    }

    private async void Rescan_Click(object sender, RoutedEventArgs e) => await RunDaemonCommandAsync("RESCAN_FOLDERS");

    private async void NextWallpaper_Click(object sender, RoutedEventArgs e) => await RunDaemonCommandAsync("NEXT");

    private async void Previous_Click(object sender, RoutedEventArgs e) => await RunDaemonCommandAsync("PREVIOUS");

    private async void Reshuffle_Click(object sender, RoutedEventArgs e) => await RunDaemonCommandAsync("RESHUFFLE_CYCLE");

    private async void Pause_Click(object sender, RoutedEventArgs e) => await RunDaemonCommandAsync("TOGGLE_PAUSE");

    private async Task RunDaemonCommandAsync(string command, WallpaperAppSettings? settings = null)
    {
        if (string.Equals(command, "RESCAN_FOLDERS", StringComparison.OrdinalIgnoreCase))
        {
            await RunFolderScanAsync();
            return;
        }

        try
        {
            var response = await Task.Run(() => DaemonClient.Send(command, settings));
            if (!response.Success)
            {
                StatusText.Text = "SmartWallpaper couldn't complete that action. Try again.";
                return;
            }

            _daemonOnline = true;
            _consecutiveDaemonFailures = 0;
            EngineStatusText.Text = "Engine online";
            EngineStatusDot.Fill = (Brush)Application.Current.Resources["AccentBrush"];
            StartEngineButton.Visibility = Visibility.Collapsed;
            StatusText.Text = response.Message;
            if (response.Status is not null)
            {
                ApplyDaemonStatus(response.Status);
            }
            else
            {
                RefreshWallpaperPreview();
                RefreshCycleProgress();
            }

        }
        catch (Exception)
        {
            RegisterDaemonFailure();
            StatusText.Text = "The wallpaper engine could not be reached. Start the engine and try again.";
        }
    }

    private async Task RunFolderScanAsync()
    {
        SetScanInProgress(new ScanProgress(0, 0, 0));
        try
        {
            WallpaperScanStatus scan;
            if (_daemonOnline)
            {
                var response = await Task.Run(() => DaemonClient.Send("RESCAN_FOLDERS"));
                if (!response.Success || response.Scan is null)
                {
                    throw new IOException("The folder scan could not be started.");
                }

                scan = response.Scan;
                while (scan.IsScanning)
                {
                    SetScanInProgress(new ScanProgress(scan.FilesExamined, scan.ImagesIndexed, scan.Errors));
                    await Task.Delay(500);
                    var status = await Task.Run(() => DaemonClient.Send("GET_STATUS"));
                    if (!status.Success || status.Scan is null)
                    {
                        throw new IOException("The folder scan status is unavailable.");
                    }

                    if (status.Status is not null)
                    {
                        ApplyDaemonStatus(status.Status);
                    }

                    scan = status.Scan;
                }
            }
            else
            {
                var result = await Task.Run(() => _indexer.ScanAllWatchedFolders(
                    reportProgress: progress => Dispatcher.Invoke(() => SetScanInProgress(progress))));
                scan = new WallpaperScanStatus(false, result.FilesExamined, result.ImagesIndexed, result.Errors, true);
            }

            if (!scan.Completed)
            {
                throw new IOException("The folder scan did not complete.");
            }

            SetScanComplete(scan);
            RefreshFolders();
            await RefreshWallpaperGalleryAsync();
            RefreshCycleProgress();
        }
        catch (Exception)
        {
            SetScanFailed();
            if (_daemonOnline)
            {
                RegisterDaemonFailure();
            }

            StatusText.Text = "Scanning couldn't finish. Check that your folders are available, then try again.";
        }
    }

    private void SetScanInProgress(ScanProgress progress)
    {
        ScanStatusPanel.Visibility = Visibility.Visible;
        ScanProgressBar.Visibility = Visibility.Visible;
        ScanProgressBar.IsIndeterminate = true;
        RescanButton.IsEnabled = false;
        ScanStatusText.Text = progress.FilesExamined == 0
            ? "Scanning your folders"
            : $"Scanning your folders · {progress.FilesExamined:N0} files checked · {progress.ImagesIndexed:N0} images indexed";
    }

    private void SetScanComplete(WallpaperScanStatus scan)
    {
        ScanStatusPanel.Visibility = Visibility.Visible;
        ScanProgressBar.Visibility = Visibility.Visible;
        ScanProgressBar.IsIndeterminate = false;
        ScanProgressBar.Value = 100;
        RescanButton.IsEnabled = true;
        ScanStatusText.Text = scan.ImagesIndexed == 0
            ? scan.FilesExamined == 0
                ? scan.Errors == 0
                    ? "No supported image files found"
                    : "Folder contents couldn't be read"
                : $"No images indexed from {scan.FilesExamined:N0} supported file(s)"
            : $"Scan complete · {scan.ImagesIndexed:N0} images indexed from {scan.FilesExamined:N0} supported file(s)";
        StatusText.Text = scan.ImagesIndexed == 0
            ? scan.FilesExamined == 0
                ? scan.Errors == 0
                    ? "No supported images found. Use JPG, JPEG, JPE, JFIF, PNG, WebP, BMP, GIF, TIF or TIFF files."
                    : "SmartWallpaper couldn't read one or more folders. Check folder access and try again."
                : $"Found {scan.FilesExamined:N0} supported files, but couldn't read them. Check file access and integrity."
            : scan.Errors == 0
                ? $"Scan complete. {scan.ImagesIndexed:N0} images are ready."
                : $"Scan complete. {scan.ImagesIndexed:N0} images are ready; {scan.Errors:N0} files couldn't be read.";
    }

    private void SetScanFailed()
    {
        ScanStatusPanel.Visibility = Visibility.Visible;
        ScanProgressBar.IsIndeterminate = false;
        ScanProgressBar.Value = 0;
        RescanButton.IsEnabled = true;
        ScanStatusText.Text = "Scan paused. Check folder access and try again.";
    }

    private void Navigate_Checked(object sender, RoutedEventArgs e)
    {
        if (MainTabs is not null && sender is RadioButton radio &&
            int.TryParse(Convert.ToString(radio.Tag, CultureInfo.InvariantCulture), out var selectedIndex) &&
            selectedIndex >= 0 && selectedIndex < MainTabs.Items.Count)
        {
            MainTabs.SelectedIndex = selectedIndex;
        }
    }

    private void RefreshFolders()
    {
        var counts = _database.GetFolderImageCounts().ToDictionary(item => item.FolderId, item => item.ImageCount);
        var folders = _database.GetWatchedFolders()
            .Select(folder => new FolderRow(
                folder.Id,
                folder.FolderPath,
                folder.IncludeSubfolders,
                folder.Enabled,
                counts.GetValueOrDefault(folder.Id)))
            .ToArray();
        FolderList.ItemsSource = folders;
        FoldersEmptyText.Visibility = folders.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        LibrarySummaryText.Text = $"{folders.Length} folder(s) · {folders.Sum(folder => folder.ImageCount):N0} images";
    }

    private void RefreshFolderCounts()
    {
        if (FolderList.ItemsSource is not IEnumerable<FolderRow> currentFolders)
        {
            return;
        }

        var existing = currentFolders.ToArray();
        var counts = _database.GetFolderImageCounts().ToDictionary(item => item.FolderId, item => item.ImageCount);
        var updated = existing
            .Select(folder => folder with { ImageCount = counts.GetValueOrDefault(folder.Id) })
            .ToArray();
        if (existing.SequenceEqual(updated))
        {
            return;
        }

        FolderList.ItemsSource = updated;
        LibrarySummaryText.Text = $"{updated.Length} folder(s) · {updated.Sum(folder => folder.ImageCount):N0} images";
        _ = RefreshWallpaperGalleryAsync();
    }

    private async Task RefreshWallpaperGalleryAsync(int? requestedPageIndex = null)
    {
        var refreshVersion = Interlocked.Increment(ref _galleryRefreshVersion);
        var pageIndex = Math.Max(0, requestedPageIndex ?? _wallpaperGalleryPageIndex);
        (int TotalCount, int PageIndex, int PageCount, WallpaperGalleryRow[] Wallpapers) page;
        try
        {
            page = await Task.Run(() =>
            {
                var totalCount = _database.GetWallpaperGalleryCount();
                var pageCount = (totalCount + WallpaperGalleryPageSize - 1) / WallpaperGalleryPageSize;
                var currentPage = pageCount == 0 ? 0 : Math.Min(pageIndex, pageCount - 1);
                var wallpapers = _database.GetWallpaperGalleryPage(
                        currentPage * WallpaperGalleryPageSize,
                        WallpaperGalleryPageSize)
                    .Where(wallpaper => File.Exists(wallpaper.FilePath))
                    .Select(wallpaper => new WallpaperGalleryRow(
                        wallpaper.Id,
                        wallpaper.FilePath,
                        wallpaper.FileName,
                        wallpaper.Width,
                        wallpaper.Height,
                        wallpaper.IsFavorite))
                    .ToArray();

                return (totalCount, currentPage, pageCount, wallpapers);
            });
        }
        catch (Exception)
        {
            if (refreshVersion == Volatile.Read(ref _galleryRefreshVersion))
            {
                WallpaperGallerySummaryText.Text = "Gallery unavailable";
                WallpaperGalleryList.ItemsSource = Array.Empty<WallpaperGalleryRow[]>();
                WallpaperGalleryPageText.Text = "Page 0 of 0";
                WallpaperGalleryPreviousButton.IsEnabled = false;
                WallpaperGalleryNextButton.IsEnabled = false;
                StatusText.Text = "Wallpaper previews couldn't be loaded. Your folders and settings are still available.";
            }

            return;
        }

        if (refreshVersion != Volatile.Read(ref _galleryRefreshVersion))
        {
            return;
        }

        _wallpaperGalleryPageIndex = page.PageIndex;
        WallpaperGallerySummaryText.Text = $"{page.TotalCount:N0} image(s)";
        WallpaperGalleryPageText.Text = $"Page {(page.PageCount == 0 ? 0 : page.PageIndex + 1)} of {page.PageCount}";
        WallpaperGalleryPreviousButton.IsEnabled = page.PageIndex > 0;
        WallpaperGalleryNextButton.IsEnabled = page.PageIndex + 1 < page.PageCount;
        WallpaperGalleryEmptyText.Text = page.TotalCount == 0
            ? "No indexed wallpapers yet. Add a folder and scan it to see previews here."
            : "No available images on this page. Try another page or rescan your folders.";
        WallpaperGalleryEmptyText.Visibility = page.Wallpapers.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        WallpaperGalleryList.Visibility = page.Wallpapers.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

        if (WallpaperGalleryList.ItemsSource is IEnumerable<WallpaperGalleryRow[]> current &&
            current.SelectMany(row => row).SequenceEqual(page.Wallpapers))
        {
            return;
        }

        WallpaperGalleryList.ItemsSource = page.Wallpapers.Chunk(4).Select(row => row.ToArray()).ToArray();
    }

    private async void WallpaperGalleryPreviousPage_Click(object sender, RoutedEventArgs e) =>
        await RefreshWallpaperGalleryAsync(_wallpaperGalleryPageIndex - 1);

    private async void WallpaperGalleryNextPage_Click(object sender, RoutedEventArgs e) =>
        await RefreshWallpaperGalleryAsync(_wallpaperGalleryPageIndex + 1);

    private void RefreshWallpaperPreview()
    {
        _settings = _database.GetSettings();
        _intervalSeconds = _settings.IntervalSeconds;
        _lastChangedUtc = _settings.LastChangedUtc;
        var wallpaper = _database.GetCurrentWallpaper();
        var displayPath = _settings.CurrentWallpaperPath;
        var previewPath = !string.IsNullOrWhiteSpace(displayPath) && File.Exists(displayPath)
            ? displayPath
            : wallpaper?.FilePath;

        WallpaperNameText.Text = wallpaper?.FileName ??
                                 (!string.IsNullOrWhiteSpace(previewPath) ? Path.GetFileName(previewPath) : "No wallpaper selected");
        WallpaperPathText.Text = wallpaper?.FilePath ?? previewPath ?? "Choose a folder and scan your collection.";
        WallpaperResolutionText.Text = wallpaper is null ? "Resolution unavailable" : $"{wallpaper.Width:N0} × {wallpaper.Height:N0} px";

        if (string.Equals(previewPath, _lastPreviewPath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _lastPreviewPath = previewPath;
        PreviewImage.Source = null;
        if (string.IsNullOrWhiteSpace(previewPath) || !File.Exists(previewPath))
        {
            PreviewImage.Visibility = Visibility.Collapsed;
            PreviewPlaceholder.Visibility = Visibility.Visible;
            return;
        }

        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 1000;
            image.UriSource = new Uri(Path.GetFullPath(previewPath));
            image.EndInit();
            image.Freeze();
            PreviewImage.Source = image;
            PreviewImage.Visibility = Visibility.Visible;
            PreviewPlaceholder.Visibility = Visibility.Collapsed;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            PreviewImage.Visibility = Visibility.Collapsed;
            PreviewPlaceholder.Visibility = Visibility.Visible;
        }
    }

    private void RefreshCycleProgress()
    {
        var progress = _database.GetCurrentCycleProgress();
        CycleProgressText.Text = $"{progress.Shown:N0} / {progress.Total:N0} shown";
        CycleProgressBar.Value = progress.Total == 0 ? 0 : progress.Shown * 100d / progress.Total;
    }

    private async void RefreshTimer_Tick(object? sender, EventArgs e)
    {
        UpdateCountdown();
        if (++_pollCountdown >= 5)
        {
            _pollCountdown = 0;
            await RefreshDaemonStatusAsync();
        }
    }

    private void UpdateCountdown()
    {
        if (_paused)
        {
            CountdownText.Text = "Paused";
            return;
        }

        if (_lastChangedUtc is null || _intervalSeconds <= 0)
        {
            CountdownText.Text = _daemonOnline ? "Waiting for first change" : "Engine is offline";
            return;
        }

        var remaining = _lastChangedUtc.Value.AddSeconds(_intervalSeconds) - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.Zero)
        {
            CountdownText.Text = _daemonOnline ? "Changing shortly" : "Ready when engine starts";
            return;
        }

        CountdownText.Text = remaining.TotalHours >= 24
            ? $"{(int)remaining.TotalDays}d {remaining.Hours:00}:{remaining.Minutes:00}:{remaining.Seconds:00}"
            : $"{(int)remaining.TotalHours:00}:{remaining.Minutes:00}:{remaining.Seconds:00}";
    }

    private async Task RefreshDaemonStatusAsync()
    {
        if (_pollingDaemon)
        {
            return;
        }

        _pollingDaemon = true;
        try
        {
            var response = await Task.Run(() => DaemonClient.Send("GET_STATUS"));
            if (!response.Success || response.Status is null)
            {
                RegisterDaemonFailure();
                return;
            }

            ApplyDaemonStatus(response.Status);
            if (response.Scan is { IsScanning: true } scan)
            {
                SetScanInProgress(new ScanProgress(scan.FilesExamined, scan.ImagesIndexed, scan.Errors));
            }
            else if (response.Scan is { Completed: true } completedScan && ScanStatusPanel.Visibility == Visibility.Visible)
            {
                SetScanComplete(completedScan);
            }
        }
        catch (Exception exception) when (exception is IOException or TimeoutException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException or OperationCanceledException)
        {
            RegisterDaemonFailure();
        }
        finally
        {
            _pollingDaemon = false;
        }
    }

    private void ApplyDaemonStatus(DaemonStatus status)
    {
        _daemonOnline = true;
        _consecutiveDaemonFailures = 0;
        _paused = status.Paused;
        _lastChangedUtc = status.LastChangedUtc;
        _intervalSeconds = status.IntervalSeconds;
        EngineStatusText.Text = "Engine online";
        EngineStatusDot.Fill = (Brush)Application.Current.Resources["AccentBrush"];
        StartEngineButton.Visibility = Visibility.Collapsed;
        PauseButton.Content = _paused ? "Resume" : "Pause";
        PlaybackSummaryText.Text = status.PlaybackMode == nameof(PlaybackMode.Sequential) ? "Sequential" : "Smart Shuffle";
        FitSummaryText.Text = status.FitMode;
        RefreshWallpaperPreview();
        RefreshCycleProgress();
        RefreshFolderCounts();
        UpdateCountdown();
    }

    private void SetDaemonOffline()
    {
        _daemonOnline = false;
        var processRunning = IsDaemonProcessRunning();
        EngineStatusText.Text = processRunning ? "Engine not responding" : "Engine not running";
        EngineStatusDot.Fill = (Brush)Application.Current.Resources["DangerBrush"];
        StartEngineButton.Visibility = processRunning ? Visibility.Collapsed : Visibility.Visible;
        PauseButton.Content = _paused ? "Resume" : "Pause";
        UpdateCountdown();
    }

    private static bool IsDaemonProcessRunning()
    {
        var processes = Process.GetProcessesByName("SmartWallpaper.Daemon");
        foreach (var process in processes)
        {
            process.Dispose();
        }

        return processes.Length > 0;
    }

    private void RegisterDaemonFailure()
    {
        _consecutiveDaemonFailures++;
        if (_consecutiveDaemonFailures >= 2)
        {
            SetDaemonOffline();
        }
    }

    private async void StartEngine_Click(object sender, RoutedEventArgs e)
    {
        var daemonPath = FindDaemonExecutable();
        if (daemonPath is null)
        {
            StatusText.Text = "The wallpaper engine app couldn't be found. Reinstall SmartWallpaper and try again.";
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(daemonPath)
            {
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(daemonPath)!
            });
            StartEngineButton.IsEnabled = false;
            StartEngineButton.Content = "Starting…";
            await Task.Delay(1200);
            await RefreshDaemonStatusAsync();
        }
        catch (Exception)
        {
            StatusText.Text = "The wallpaper engine couldn't start. Try again or reinstall SmartWallpaper.";
        }
        finally
        {
            StartEngineButton.IsEnabled = true;
            StartEngineButton.Content = "Start engine";
        }
    }

    private static string? FindDaemonExecutable()
    {
        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            candidates.Add(Path.Combine(directory.FullName, "SmartWallpaper.Daemon.exe"));
            foreach (var configuration in new[] { "Debug", "Release" })
            {
                candidates.Add(Path.Combine(directory.FullName, "SmartWallpaper.Daemon", "bin", configuration, "net8.0-windows", "SmartWallpaper.Daemon.exe"));
            }
        }

        return candidates.FirstOrDefault(File.Exists);
    }

    private async void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(IntervalValueBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value <= 0)
        {
            StatusText.Text = "Enter a positive whole number for the change interval.";
            IntervalValueBox.Focus();
            return;
        }

        var unit = (IntervalUnitCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        var multiplier = unit switch
        {
            "Seconds" => 1L,
            "Minutes" => 60L,
            "Hours" => 3_600L,
            "Days" => 86_400L,
            _ => 0L
        };
        var seconds = value * multiplier;
        if (seconds is <= 0 or > int.MaxValue)
        {
            StatusText.Text = "The interval must be between 1 second and about 68 years.";
            return;
        }

        var updatedSettings = _database.GetSettings() with
        {
            IntervalSeconds = (int)seconds,
            PlaybackMode = (PlaybackMode)PlaybackModeCombo.SelectedValue,
            FitMode = _fitMode,
            MultiMonitorMode = (MultiMonitorMode)MultiMonitorCombo.SelectedValue,
            OrientationFilter = (OrientationFilter)OrientationCombo.SelectedValue,
            PauseOnFullscreen = PauseFullscreenCheckBox.IsChecked == true
        };

        try
        {
            _database.SaveSettings(updatedSettings);
            _settings = updatedSettings;
            _intervalSeconds = updatedSettings.IntervalSeconds;
            PlaybackSummaryText.Text = updatedSettings.PlaybackMode == PlaybackMode.Shuffle ? "Smart Shuffle" : "Sequential";
            FitSummaryText.Text = updatedSettings.FitMode.ToString();
            if (_daemonOnline)
            {
                await RunDaemonCommandAsync("APPLY_SETTINGS", updatedSettings);
            }
            else
            {
                StatusText.Text = "Settings saved. They will be applied when the engine starts.";
                UpdateCountdown();
            }
        }
        catch (Exception)
        {
            StatusText.Text = "Settings couldn't be saved. Check that your user profile is available and try again.";
        }
    }

    private void FitMode_Checked(object sender, RoutedEventArgs e)
    {
        if (_isLoading || sender is not RadioButton { Tag: string value } || !Enum.TryParse<FitMode>(value, out var fitMode))
        {
            return;
        }

        _fitMode = fitMode;
    }

    private void SetFitMode(FitMode fitMode)
    {
        _fitMode = fitMode;
        var radio = fitMode switch
        {
            FitMode.Fill => FillFitRadio,
            FitMode.Fit => FitFitRadio,
            FitMode.Stretch => StretchFitRadio,
            FitMode.Tile => TileFitRadio,
            FitMode.Center => CenterFitRadio,
            FitMode.Span => SpanFitRadio,
            _ => FillFitRadio
        };
        radio.IsChecked = true;
    }

    private void FolderSubfolders_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox checkBox || checkBox.DataContext is not FolderRow folder)
        {
            return;
        }

        _database.SetWatchedFolderIncludeSubfolders(folder.Id, checkBox.IsChecked == true);
        RefreshFolders();
        if (_daemonOnline)
        {
            _ = RunDaemonCommandAsync("RESCAN_FOLDERS");
        }
    }

    private void FolderEnabled_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox checkBox || checkBox.DataContext is not FolderRow folder)
        {
            return;
        }

        _database.SetWatchedFolderEnabled(folder.Id, checkBox.IsChecked == true);
        RefreshFolders();
        if (_daemonOnline)
        {
            _ = RunDaemonCommandAsync("RESCAN_FOLDERS");
        }
    }

    private async void RemoveFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: FolderRow folder })
        {
            return;
        }

        if (MessageBox.Show(this, $"Remove this folder and its indexed wallpapers?\n\n{folder.FolderPath}",
                "Remove wallpaper folder", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }

        _database.DeleteWatchedFolder(folder.Id);
        RefreshFolders();
        await RefreshWallpaperGalleryAsync();
        RefreshCycleProgress();
        StatusText.Text = "Folder removed from your library.";
        if (_daemonOnline)
        {
            await RunDaemonCommandAsync("RESCAN_FOLDERS");
        }
    }

    private async void StartupTask_Click(object sender, RoutedEventArgs e)
    {
        if (_isLoading)
        {
            return;
        }

        var enable = StartupTaskToggle.IsChecked == true;
        var daemonPath = enable ? FindDaemonExecutable() : null;
        if (enable && daemonPath is null)
        {
            StartupTaskToggle.IsChecked = false;
            StartupTaskStatusText.Text = "Engine app not found";
            StatusText.Text = "The wallpaper engine app couldn't be found. Reinstall SmartWallpaper and try again.";
            return;
        }

        var result = await Task.Run(() => RunScheduledTask(enable, daemonPath));
        if (!result.Success)
        {
            StartupTaskToggle.IsChecked = !enable;
            StartupTaskStatusText.Text = "Could not update startup";
            StatusText.Text = "Windows couldn't update automatic startup. Try again.";
            return;
        }

        StartupTaskStatusText.Text = enable
            ? result.Message.Contains("per-user Run entry", StringComparison.OrdinalIgnoreCase)
                ? "Enabled for this account (Run entry)"
                : "Enabled for this account (scheduled task)"
            : "Not enabled";
        StatusText.Text = enable
            ? "SmartWallpaper will start automatically when you sign in."
            : "Automatic startup is turned off.";
    }

    private static (bool Success, string Message) RunScheduledTask(bool enable = false, string? daemonPath = null, bool query = false)
    {
        if (query)
        {
            var task = RunTaskSchedulerCommand("/Query", "/TN", StartupTaskName);
            if (task.Success)
            {
                return (true, "Enabled via scheduled task.");
            }

            return HasRunKeyStartup()
                ? (true, "Enabled via per-user Run entry.")
                : task;
        }

        if (enable)
        {
            if (string.IsNullOrWhiteSpace(daemonPath))
            {
                return (false, "SmartWallpaper.Daemon.exe could not be found.");
            }

            var task = RunTaskSchedulerCommand(
                "/Create", "/SC", "ONLOGON", "/TN", StartupTaskName,
                "/TR", $"\"{daemonPath}\"", "/RL", "LIMITED", "/F");
            if (task.Success)
            {
                try
                {
                    RemoveRunKeyStartup();
                }
                catch (Exception exception) when (IsRegistryException(exception))
                {
                    return (true, "Enabled via scheduled task; an older per-user startup entry could not be removed.");
                }

                return (true, "Enabled via scheduled task.");
            }

            try
            {
                SetRunKeyStartup(daemonPath);
                return (true, "Task Scheduler did not allow registration; automatic startup is enabled through this account's per-user Run entry.");
            }
            catch (Exception exception) when (IsRegistryException(exception))
            {
                return (false, $"{task.Message} Could not configure per-user startup: {exception.Message}");
            }
        }

        var existingTask = RunTaskSchedulerCommand("/Query", "/TN", StartupTaskName);
        if (existingTask.Success)
        {
            var deletion = RunTaskSchedulerCommand("/Delete", "/TN", StartupTaskName, "/F");
            if (!deletion.Success)
            {
                return deletion;
            }
        }
        else if (!IsTaskNotFound(existingTask.Message))
        {
            return existingTask;
        }

        try
        {
            RemoveRunKeyStartup();
            return (true, "Automatic engine startup is disabled.");
        }
        catch (Exception exception) when (IsRegistryException(exception))
        {
            return (false, $"Could not remove per-user startup: {exception.Message}");
        }
    }

    private static (bool Success, string Message) RunTaskSchedulerCommand(params string[] arguments)
    {
        var startInfo = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        try
        {
            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return (false, "Windows could not start the Scheduled Tasks command.");
            }

            var output = process.StandardOutput.ReadToEnd();
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            var success = process.ExitCode == 0;
            return (success, success ? output.Trim() : string.IsNullOrWhiteSpace(error) ? output.Trim() : error.Trim());
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            return (false, exception.Message);
        }
    }

    private static bool HasRunKeyStartup()
    {
        using var runKey = Registry.CurrentUser.OpenSubKey(StartupRunSubKey);
        return runKey?.GetValue(StartupRunValueName) is string;
    }

    private static void SetRunKeyStartup(string daemonPath)
    {
        using var runKey = Registry.CurrentUser.CreateSubKey(StartupRunSubKey)
            ?? throw new IOException("Windows could not open the per-user startup registry key.");
        runKey.SetValue(StartupRunValueName, $"\"{daemonPath}\"", RegistryValueKind.String);
    }

    private static void RemoveRunKeyStartup()
    {
        using var runKey = Registry.CurrentUser.OpenSubKey(StartupRunSubKey, writable: true);
        runKey?.DeleteValue(StartupRunValueName, throwOnMissingValue: false);
    }

    private static bool IsTaskNotFound(string message) =>
        message.Contains("cannot find", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("does not exist", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("not found", StringComparison.OrdinalIgnoreCase);

    private static bool IsRegistryException(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or System.Security.SecurityException;

    private void OpenWallpaperFolder_Click(object sender, RoutedEventArgs e)
    {
        var path = _database.GetCurrentWallpaper()?.FilePath ?? _database.GetSettings().CurrentWallpaperPath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            StatusText.Text = "There is no active wallpaper file to open.";
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe")
            {
                Arguments = $"/select,\"{path}\"",
                UseShellExecute = true
            });
        }
        catch (Exception)
        {
            StatusText.Text = "File Explorer couldn't open that wallpaper location.";
        }
    }

    private void PreviewWallpaper_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: WallpaperGalleryRow wallpaper })
        {
            return;
        }

        var previewWindow = new WallpaperPreviewWindow(wallpaper.FilePath, wallpaper.FileName, wallpaper.Dimensions)
        {
            Owner = this
        };
        previewWindow.ShowDialog();
    }

    private async void ToggleWallpaperFavorite_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: WallpaperGalleryRow wallpaper } button)
        {
            return;
        }

        button.IsEnabled = false;
        var isFavorite = !wallpaper.IsFavorite;
        try
        {
            var updated = await Task.Run(() => _database.SetWallpaperFavorite(wallpaper.Id, isFavorite));
            await RefreshWallpaperGalleryAsync(_wallpaperGalleryPageIndex);
            StatusText.Text = updated
                ? isFavorite
                    ? $"Added {wallpaper.FileName} to favorites. Favorites may repeat after three regular changes."
                    : $"Removed {wallpaper.FileName} from favorites."
                : "That wallpaper is no longer available in the library.";
        }
        catch (Exception)
        {
            StatusText.Text = "The wallpaper favorite couldn't be updated. Try again.";
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    private async void DeleteWallpaper_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: WallpaperGalleryRow wallpaper } button)
        {
            return;
        }

        if (MessageBox.Show(this,
                $"Permanently delete this wallpaper file?\n\n{wallpaper.FilePath}",
                "Delete wallpaper file", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        button.IsEnabled = false;
        try
        {
            var removedFromLibrary = await Task.Run(() =>
            {
                File.Delete(wallpaper.FilePath);
                return _database.DeleteWallpaper(wallpaper.Id);
            });

            await RefreshWallpaperGalleryAsync();
            RefreshFolders();
            RefreshCycleProgress();
            if (string.Equals(_lastPreviewPath, wallpaper.FilePath, StringComparison.OrdinalIgnoreCase))
            {
                _lastPreviewPath = null;
                RefreshWallpaperPreview();
            }

            StatusText.Text = removedFromLibrary
                ? "Wallpaper file permanently deleted and removed from your library."
                : "Wallpaper file deleted. Its library entry was already removed.";
        }
        catch (Exception)
        {
            StatusText.Text = "The wallpaper couldn't be fully removed. Check file access and rescan your library if needed.";
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

}

internal sealed record SettingChoice<T>(string Label, T Value);

internal sealed record FolderRow(int Id, string FolderPath, bool IncludeSubfolders, bool Enabled, int ImageCount);

internal sealed record WallpaperGalleryRow(int Id, string FilePath, string FileName, int Width, int Height, bool IsFavorite)
{
    public string Dimensions => $"{Width:N0} × {Height:N0} px";
    public string FavoriteGlyph => IsFavorite ? "★" : "☆";
    public string FavoriteTooltip => IsFavorite ? "Remove from favorites" : "Add to favorites";
}

public sealed class WallpaperThumbnailConverter : IValueConverter
{
    private const int MaximumCachedThumbnails = 64;
    private const long MaximumCacheBytes = 8 * 1024 * 1024;
    private static readonly object CacheLock = new();
    private static readonly Dictionary<string, LinkedListNode<ThumbnailCacheEntry>> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly LinkedList<ThumbnailCacheEntry> LeastRecentlyUsed = new();
    private static long _cacheSizeBytes;

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not WallpaperGalleryRow wallpaper)
        {
            return DependencyProperty.UnsetValue;
        }

        try
        {
            var file = new FileInfo(wallpaper.FilePath);
            if (!file.Exists)
            {
                return DependencyProperty.UnsetValue;
            }

            var cacheKey = $"{file.FullName}|{file.Length}|{file.LastWriteTimeUtc.Ticks}";
            if (TryGetCachedThumbnail(cacheKey, out var cachedThumbnail))
            {
                return cachedThumbnail;
            }

            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            var aspectRatio = wallpaper.Width / (double)Math.Max(1, wallpaper.Height);
            image.DecodePixelWidth = Math.Clamp((int)Math.Ceiling(320 * aspectRatio), 1, 240);
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            CacheThumbnail(cacheKey, image, Math.Max(1L, (long)image.PixelWidth * image.PixelHeight * 4));
            return image;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidOperationException or FormatException)
        {
            return DependencyProperty.UnsetValue;
        }
    }

    private static bool TryGetCachedThumbnail(string cacheKey, out BitmapSource thumbnail)
    {
        lock (CacheLock)
        {
            if (Cache.TryGetValue(cacheKey, out var node))
            {
                LeastRecentlyUsed.Remove(node);
                LeastRecentlyUsed.AddFirst(node);
                thumbnail = node.Value.Image;
                return true;
            }
        }

        thumbnail = null!;
        return false;
    }

    private static void CacheThumbnail(string cacheKey, BitmapSource image, long imageSizeBytes)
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

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}