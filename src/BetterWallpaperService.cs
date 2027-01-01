// Better Wallpaper Background Service & System Tray Engine
// Target: .NET Framework 4.x (C# 5.0 - Built-in on Windows 10/11)

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace BetterWallpaper
{
    internal static class NativeMethods
    {
        public const int SPI_SETDESKWALLPAPER = 0x0014;
        public const int SPIF_UPDATEINIFILE = 0x01;
        public const int SPIF_SENDCHANGE = 0x02;

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool SystemParametersInfo(int uAction, int uParam, string lpvParam, int fuWinIni);
    }

    public class FolderConfig
    {
        public string name { get; set; }
        public string path { get; set; }
        public bool enabled { get; set; }
        public bool watchForChanges { get; set; }
        public bool includeSubfolders { get; set; }
    }

    public class ServiceConfig
    {
        public int intervalSeconds { get; set; }
        // "days" finishes the cycle in targetDays. "fixed" uses intervalSeconds.
        public string timingMode { get; set; }
        public int targetDays { get; set; }
        public int favoriteBoostMultiplier { get; set; }
        public string fitMode { get; set; }
        public bool startOnBoot { get; set; }
        public bool autoScanNewFiles { get; set; }
        public bool pauseOnBattery { get; set; }
        public bool avoidConsecutiveDuplicates { get; set; }
        // The Bing photo of the day. "first" shows it for one turn, "day" until the next one.
        public bool dailyPhoto { get; set; }
        public string dailyPhotoMode { get; set; }
        public bool dailyPhotoKeep { get; set; }
        public List<FolderConfig> folders { get; set; }
        // File names, kept for older versions. favoriteFiles is the real list.
        public List<string> favorites { get; set; }
        public List<FavoriteFile> favoriteFiles { get; set; }

        public ServiceConfig()
        {
            intervalSeconds = 1800;
            timingMode = "days";
            targetDays = 30;
            favoriteBoostMultiplier = 3;
            fitMode = "fill";
            startOnBoot = true;
            autoScanNewFiles = true;
            pauseOnBattery = false;
            avoidConsecutiveDuplicates = true;
            dailyPhotoMode = "first";
            folders = new List<FolderConfig>();
            favorites = new List<string>();
        }
    }

    public class TrayServiceContext : ApplicationContext
    {
        private const int StateVersion = 2;
        private const int RescanQuietMs = 3000;
        private const int SaveEverySeconds = 60;
        private const int ReconnectEveryTicks = 60;
        private static readonly int[] TargetDayChoices = { 7, 14, 30, 60, 90 };

        private readonly bool _testMode;
        private readonly int _port;
        private readonly string _dataDir;
        private readonly string _configPath;
        private readonly string _statePath;
        private readonly string _indexPath;
        private readonly object _syncLock = new object();
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        private ServiceConfig _config;
        private PersistedCycleState _state;
        private CycleEngine _engine;
        private readonly DuplicateIndex _index = new DuplicateIndex();
        private ScanResult _scan = new ScanResult();
        private readonly FavoriteStore _favorites = new FavoriteStore();
        private readonly List<string> _notices = new List<string>();
        private string _saveProblem;
        private bool _fileMissing;

        private DailyPhoto _daily = new DailyPhoto();
        private readonly string _dailyPath, _dailyCache, _dailyKept, _dailyServer;
        private DateTime _dailyNextUtc = DateTime.MinValue;
        private int _dailyBusy, _dailyFailures;
        private string _dailyProblem;

        private readonly List<FileSystemWatcher> _watchers = new List<FileSystemWatcher>();
        private readonly HashSet<string> _changedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly System.Threading.Timer _rescanTimer;
        private volatile bool _restartWatchers;
        private int _reconnectBusy;

        private NotifyIcon _trayIcon;
        private ToolStripMenuItem _pauseMenuItem;
        private NextImageItem _nextItem;
        private Font _menuFont;
        private string _trayLook;
        private System.Windows.Forms.Timer _tickTimer;
        private DateTime _lastTick = DateTime.UtcNow;
        private double _partialSecond;
        private int _secondsSinceSave;
        private int _ticks;
        private HttpListener _ipcListener;
        private Thread _ipcThread;
        private string _ipcKey;

        // testDataDir runs the app on separate data, with no tray icon, wallpaper or startup changes.
        public TrayServiceContext(string testDataDir)
        {
            _testMode = testDataDir != null;
            _port = _testMode ? 47822 : 47821;
            _dataDir = testDataDir ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "BetterWallpaper");
            Directory.CreateDirectory(_dataDir);

            _configPath = Path.Combine(_dataDir, "config.json");
            _statePath = Path.Combine(_dataDir, "cycle-state.json");
            _indexPath = Path.Combine(_dataDir, "duplicate-index.json");
            _dailyPath = Path.Combine(_dataDir, "daily-photo.json");
            _dailyCache = Path.Combine(_dataDir, "daily-photo");
            _dailyKept = _testMode ? Path.Combine(_dataDir, "saved-photos")
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Bing Wallpapers");
            _dailyServer = DailyPhotos.Bing;
            if (_testMode)
            {
                // Tests only go online when this file says where.
                string feed = Path.Combine(_dataDir, "daily-feed.txt");
                _dailyServer = File.Exists(feed) ? File.ReadAllText(feed).Trim() : null;
            }
            _rescanTimer = new System.Threading.Timer(delegate { RescanAfterChanges(); });

            bool upgrading = BackupBeforeUpgrade();
            LoadConfig();
            LoadState();
            _engine = new CycleEngine(_state, new Random());
            if (upgrading) SaveConfig();
            LoadDaily();

            Rescan(false);
            if (_state.intervalInUse <= 0)
            {
                // First run of this version: never wait longer than the new timing.
                _state.intervalInUse = CurrentInterval();
                _state.remainingSeconds = Math.Max(1, Math.Min(_state.remainingSeconds, _state.intervalInUse));
                SaveState();
            }
            ApplyCurrentWallpaper();

            if (!_testMode) InitTrayIcon();
            InitWatchers();
            StartIpcServer();

            _tickTimer = new System.Windows.Forms.Timer { Interval = 1000 };
            _tickTimer.Tick += OnTimerTick;
            _tickTimer.Start();

            if (_trayIcon != null && _notices.Count > 0)
                _trayIcon.ShowBalloonTip(8000, "Better Wallpaper", string.Join("\n", _notices.ToArray()), ToolTipIcon.Warning);
        }

        private void InitTrayIcon()
        {
            _menuFont = Ink.Type(14);
            var menu = new ContextMenuStrip
            {
                Renderer = new MoonMenuRenderer(),
                BackColor = Ink.Raised,
                ForeColor = Ink.Text,
                Font = _menuFont,
                ImageScalingSize = new Size(Ink.U(18), Ink.U(18)),
                Padding = new Padding(Ink.U(4))
            };
            _nextItem = new NextImageItem { AccessibleName = "Show the next wallpaper" };
            _nextItem.Click += delegate { NextWallpaper(); };
            menu.Items.Add(_nextItem);
            AddMenuItem(menu, "Next wallpaper", "next", NextWallpaper);
            AddMenuItem(menu, "Previous wallpaper", "previous", PreviousWallpaper);
            _pauseMenuItem = AddMenuItem(menu, "Pause", "pause", TogglePause);
            AddMenuItem(menu, "Scan folders now", "scan", delegate { Rescan(true); });
            menu.Items.Add(new ToolStripSeparator());
            AddMenuItem(menu, "Open Better Wallpaper", "open", LaunchMainGui);
            AddMenuItem(menu, "Exit", "exit", ExitService);

            menu.Opening += delegate
            {
                SetMenuItem(_pauseMenuItem, _state.isPaused ? "Resume" : "Pause", _state.isPaused ? "play" : "pause");
                ShowNextImage();
            };
            menu.Closed += delegate { _nextItem.SetPicture(null, null); };

            _trayIcon = new NotifyIcon { ContextMenuStrip = menu };
            UpdateTrayIcon();
            _trayIcon.Visible = true;
            _trayIcon.DoubleClick += delegate { LaunchMainGui(); };
        }

        private static ToolStripMenuItem AddMenuItem(ContextMenuStrip menu, string text, string glyph, Action press)
        {
            var item = new ToolStripMenuItem { Padding = new Padding(0, Ink.U(4), 0, Ink.U(4)), ForeColor = Ink.Text };
            SetMenuItem(item, text, glyph);
            item.Click += delegate { press(); };
            menu.Items.Add(item);
            return item;
        }

        private static void SetMenuItem(ToolStripMenuItem item, string text, string glyph)
        {
            if (item.Text == text) return;
            var old = item.Image;
            item.Text = text;
            item.Image = Ink.GlyphImage(glyph, Ink.U(18), Ink.Moonlight);
            if (old != null) old.Dispose();
        }

        // Loads the preview only while the menu is open, away from the menu's own thread.
        private void ShowNextImage()
        {
            string path;
            lock (_syncLock) { path = NextUp().FirstOrDefault(); }
            _nextItem.Available = path != null;
            if (path == null) return;
            _nextItem.SetPicture(path, null);
            Size size = NextImageItem.PictureSize;
            var menu = _trayIcon != null ? _trayIcon.ContextMenuStrip : null;
            ThreadPool.QueueUserWorkItem(delegate
            {
                Bitmap small = null;
                try
                {
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var img = Image.FromStream(fs, false, false)) small = Ink.Cover(img, size);
                    menu.BeginInvoke((Action)delegate
                    {
                        if (menu.Visible && _nextItem.ImagePath == path) _nextItem.SetPicture(path, small);
                        else small.Dispose();
                    });
                }
                catch { if (small != null) small.Dispose(); }
            });
        }

        // The moon fills as the cycle goes on. It is drawn again only when it would look different.
        private void UpdateTrayIcon()
        {
            if (_trayIcon == null) return;
            int shown = _engine.ShownCount, total = _engine.TotalCount;
            string look = shown + "/" + total + _state.isPaused;
            if (look == _trayLook) return;
            _trayLook = look;
            var old = _trayIcon.Icon;
            _trayIcon.Icon = Ink.TrayMoon(total > 0 ? shown / (double)total : 0, _state.isPaused, SystemInformation.SmallIconSize.Width);
            _trayIcon.Text = _state.isPaused ? "Better Wallpaper, paused" : "Better Wallpaper, " + shown + " of " + total + " shown";
            if (old != null) old.Dispose();
        }

        // ---- settings and progress ----

        // Copies the old settings and progress once, before this version first changes them.
        private bool BackupBeforeUpgrade()
        {
            if (!File.Exists(_statePath)) return false;
            string backupDir = Path.Combine(_dataDir, "backup-before-30-day");
            if (Directory.Exists(backupDir)) return false;
            try { if (File.ReadAllText(_statePath, Encoding.UTF8).Contains("\"schemaVersion\":" + StateVersion)) return false; }
            catch { }
            try
            {
                Directory.CreateDirectory(backupDir);
                foreach (string file in new[] { _configPath, _statePath })
                    if (File.Exists(file)) File.Copy(file, Path.Combine(backupDir, Path.GetFileName(file)), true);
            }
            catch (Exception ex) { _notices.Add("Could not back up the old settings: " + ex.Message); }
            return true;
        }

        private void LoadConfig()
        {
            LoadResult result;
            var cfg = SafeFile.Load<ServiceConfig>(_configPath, delegate(string t) { return _json.Deserialize<ServiceConfig>(t); }, out result);
            bool save = cfg == null;
            if (cfg == null)
            {
                string bundled = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.json");
                try { if (File.Exists(bundled)) cfg = _json.Deserialize<ServiceConfig>(File.ReadAllText(bundled, Encoding.UTF8)); }
                catch { }
                if (cfg == null) cfg = new ServiceConfig();
            }
            if (cfg.folders == null) cfg.folders = new List<FolderConfig>();
            if (cfg.favorites == null) cfg.favorites = new List<string>();
            cfg.folders.RemoveAll(delegate(FolderConfig f) { return f == null || string.IsNullOrEmpty(f.path); });
            if (cfg.folders.Count == 0)
            {
                cfg.folders.Add(new FolderConfig
                {
                    name = "Pictures",
                    path = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
                    enabled = true,
                    watchForChanges = true,
                    includeSubfolders = true
                });
                save = true;
            }
            cfg.intervalSeconds = Math.Max(5, Math.Min(86400, cfg.intervalSeconds));
            cfg.favoriteBoostMultiplier = Math.Max(1, Math.Min(4, cfg.favoriteBoostMultiplier));
            if (cfg.timingMode != "fixed") cfg.timingMode = "days";
            if (cfg.dailyPhotoMode != "day") cfg.dailyPhotoMode = "first";
            if (!TargetDayChoices.Contains(cfg.targetDays)) cfg.targetDays = 30;

            if (result == LoadResult.FromBackup)
                _notices.Add("Settings were damaged, so the last good copy was restored.");
            if (result == LoadResult.Damaged)
            {
                _notices.Add("Settings were damaged and could not be restored. Please add your folders again.");
                // The default folders would clear the saved progress, so keep a copy of it.
                try { if (File.Exists(_statePath)) File.Copy(_statePath, _statePath + ".before-reset", true); } catch { }
            }
            _config = cfg;
            _favorites.Files = cfg.favoriteFiles ?? FavoriteStore.FromNames(cfg.favorites);
            if (save) SaveConfig();
        }

        private void LoadState()
        {
            LoadResult result;
            _state = SafeFile.Load<PersistedCycleState>(_statePath, delegate(string t) { return _json.Deserialize<PersistedCycleState>(t); }, out result);
            if (result == LoadResult.FromBackup) _notices.Add("Progress was damaged, so the last good copy was restored.");
            if (result == LoadResult.Damaged) _notices.Add("Progress was damaged and could not be restored, so a new cycle has started.");
            if (_state == null) _state = new PersistedCycleState();
            _state.FillMissing();
            if (_state.schemaVersion < StateVersion || string.IsNullOrEmpty(_state.targetStartUtc))
            {
                _state.schemaVersion = StateVersion;
                _state.targetStartUtc = DateTime.UtcNow.ToString("o");
            }

            LoadResult ignored;
            var entries = SafeFile.Load<List<HashEntry>>(_indexPath, delegate(string t) { return _json.Deserialize<List<HashEntry>>(t); }, out ignored);
            if (entries != null) _index.Entries = entries;
        }

        private void SaveConfig()
        {
            _config.favoriteFiles = _favorites.Files;
            _config.favorites = _favorites.Files.Select(delegate(FavoriteFile f) { return FavoriteStore.NameOf(f.path); }).ToList();
            TrySave(_configPath, _config);
        }

        private void SaveState()
        {
            _state.lastUpdatedUtc = DateTime.UtcNow.ToString("o");
            _secondsSinceSave = 0;
            TrySave(_statePath, _state);
        }

        private void TrySave(string path, object data)
        {
            try
            {
                SafeFile.Save(path, _json.Serialize(data));
                _saveProblem = null;
            }
            catch (Exception ex)
            {
                _saveProblem = "Could not save " + Path.GetFileName(path) + ": " + ex.Message;
            }
        }

        private void SyncStartupRegistry()
        {
            if (_testMode) return;
            try
            {
                using (RegistryKey runKey = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (runKey == null) return;
                    if (_config.startOnBoot)
                    {
                        string exePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "BetterWallpaperService.exe");
                        runKey.SetValue("BetterWallpaperService", "\"" + exePath + "\"");
                    }
                    else
                    {
                        runKey.DeleteValue("BetterWallpaperService", false);
                    }
                }
            }
            catch { }
        }

        // ---- scanning ----

        private void ScanLibrary()
        {
            lock (_syncLock)
            {
                var roots = _config.folders.Where(delegate(FolderConfig f) { return f.enabled; })
                    .Select(delegate(FolderConfig f)
                    {
                        return new ScanRoot { Path = Environment.ExpandEnvironmentVariables(f.path), Recursive = f.includeSubfolders };
                    }).ToList();
                var scan = LibraryScanner.Scan(roots);
                foreach (var f in _config.folders)
                {
                    string dir = Environment.ExpandEnvironmentVariables(f.path ?? "").Trim();
                    if (dir.Length == 0) continue;
                    if (!f.enabled) scan.SwitchedOff.Add(dir);
                    else if (!f.includeSubfolders) scan.SubfoldersOff.Add(dir);
                }
                string before = _json.Serialize(_index.Entries);
                _index.Build(scan.Files);
                if (_json.Serialize(_index.Entries) != before) TrySave(_indexPath, _index.Entries);
                _scan = scan;
                if (_favorites.Update(_index)) SaveConfig();

                _state.failed.RemoveAll(delegate(string p) { return _changedFiles.Contains(p); });
                _changedFiles.Clear();
                UpdateEngine();
                _favorites.ForgetMoves();
            }
        }

        // Applies the current library, favorites and settings to the queue.
        private void UpdateEngine()
        {
            lock (_syncLock)
            {
                var scan = _scan;
                _engine.Library = new LibraryView
                {
                    Images = _index.Images,
                    Resolve = delegate(string p) { return _favorites.MovedTo(p) ?? _index.Resolve(p); },
                    IsUnavailable = scan.IsUnavailable
                };
                _engine.IsFavorite = _favorites.Images.Contains;
                _engine.Boost = _config.favoriteBoostMultiplier;
                _engine.AvoidRepeats = _config.avoidConsecutiveDuplicates;
                _engine.Reconcile();
            }
        }

        private void Rescan(bool retryFailed)
        {
            bool needImage;
            lock (_syncLock)
            {
                if (retryFailed) _state.failed.Clear();
                ScanLibrary();
                // Also move on when the folder of the image on screen was just switched off.
                string current = _state.currentWallpaperPath;
                needImage = _index.Images.Count > 0
                    && (string.IsNullOrEmpty(current) || (_index.Resolve(current) == null && _scan.IsSwitchedOff(current)));
                SaveState();
            }
            if (needImage) Advance();
        }

        private void RescanAfterChanges()
        {
            try
            {
                Rescan(false);
                if (_restartWatchers)
                {
                    _restartWatchers = false;
                    InitWatchers();
                }
            }
            catch (Exception ex) { _saveProblem = "Scan failed: " + ex.Message; }
        }

        private void InitWatchers()
        {
            lock (_syncLock)
            {
                foreach (var w in _watchers) w.Dispose();
                _watchers.Clear();
                if (!_config.autoScanNewFiles) return;

                foreach (var folder in _config.folders)
                {
                    if (!folder.enabled || !folder.watchForChanges) continue;
                    string expanded = Environment.ExpandEnvironmentVariables(folder.path);
                    if (!Directory.Exists(expanded)) continue;
                    try
                    {
                        var watcher = new FileSystemWatcher(expanded)
                        {
                            IncludeSubdirectories = folder.includeSubfolders,
                            InternalBufferSize = 65536
                        };
                        FileSystemEventHandler handler = delegate(object s, FileSystemEventArgs e) { FilesChanged(e.FullPath); };
                        watcher.Created += handler;
                        watcher.Changed += handler;
                        watcher.Deleted += handler;
                        watcher.Renamed += delegate(object s, RenamedEventArgs e) { FilesChanged(e.FullPath); };
                        watcher.Error += delegate { _restartWatchers = true; FilesChanged(null); };
                        watcher.EnableRaisingEvents = true;
                        _watchers.Add(watcher);
                    }
                    catch { }
                }
            }
        }

        // Many changes together cause one scan, once they have stopped for 3 seconds.
        private void FilesChanged(string path)
        {
            _rescanTimer.Change(RescanQuietMs, Timeout.Infinite);
            if (path == null) return;
            lock (_syncLock) { _changedFiles.Add(path); }
        }

        private void CheckForReturningFolders()
        {
            List<string> missing = _scan.Unavailable;
            if (missing.Count == 0 || Interlocked.Exchange(ref _reconnectBusy, 1) == 1) return;
            // A disconnected network folder can take a long time to answer.
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    foreach (string dir in missing)
                    {
                        try { Directory.GetFiles(dir); }
                        catch { continue; }
                        _restartWatchers = true;
                        RescanAfterChanges();
                        break;
                    }
                }
                finally { Interlocked.Exchange(ref _reconnectBusy, 0); }
            });
        }

        // ---- showing images ----

        private int CurrentInterval()
        {
            if (_config.timingMode == "fixed") return _config.intervalSeconds;
            return CycleTiming.IntervalSeconds(_state, _engine.TurnsLeft, _config.targetDays, DateTime.UtcNow, DateTime.Now);
        }

        private void RestartCountdown()
        {
            _state.intervalInUse = CurrentInterval();
            _state.remainingSeconds = _state.intervalInUse;
        }

        private OpenResult OpenImage(string path, bool lastTry)
        {
            if (!File.Exists(path))
            {
                if (lastTry) return OpenResult.Bad;
                _fileMissing = true;
                return OpenResult.Missing;
            }
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (Image.FromStream(fs, false, true)) { }
                return OpenResult.Ok;
            }
            catch { return OpenResult.Bad; }
        }

        private void ApplyCurrentWallpaper()
        {
            string path;
            lock (_syncLock) { path = OnDesktop; }
            if (_testMode || string.IsNullOrEmpty(path) || !File.Exists(path)) return;

            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop", true))
            {
                if (key != null)
                {
                    string style = "10";
                    string tile = "0";
                    switch ((_config.fitMode ?? "fill").ToLowerInvariant())
                    {
                        case "fit": style = "6"; break;
                        case "stretch": style = "2"; break;
                        case "center": style = "0"; break;
                        case "span": style = "22"; break;
                        default: style = "10"; break;
                    }
                    key.SetValue("WallpaperStyle", style);
                    key.SetValue("TileWallpaper", tile);
                }
            }

            NativeMethods.SystemParametersInfo(
                NativeMethods.SPI_SETDESKWALLPAPER,
                0,
                path,
                NativeMethods.SPIF_UPDATEINIFILE | NativeMethods.SPIF_SENDCHANGE);
        }

        public void NextWallpaper()
        {
            bool dismissed;
            lock (_syncLock) { dismissed = DismissDaily(); }
            if (!Advance() && dismissed) ApplyCurrentWallpaper();
        }

        // Moves the slideshow on. It can do this behind the photo of the day.
        private bool Advance()
        {
            bool changed = false;
            lock (_syncLock)
            {
                for (int attempt = 1; attempt <= 3 && !changed; attempt++)
                {
                    bool lastTry = attempt == 3;
                    _fileMissing = false;
                    changed = _engine.Next(delegate(string p) { return OpenImage(p, lastTry); }, DateTime.UtcNow);
                    if (!changed && !_fileMissing) break;
                    if (!changed) ScanLibrary();
                }
                RestartCountdown();
                SaveState();
            }
            if (changed) ApplyCurrentWallpaper();
            return changed;
        }

        public void PreviousWallpaper()
        {
            lock (_syncLock)
            {
                // The image from before the photo of the day is still the current one.
                if (!DismissDaily() && !_engine.Previous()) return;
                RestartCountdown();
                SaveState();
            }
            ApplyCurrentWallpaper();
        }

        public void TogglePause()
        {
            lock (_syncLock)
            {
                _state.isPaused = !_state.isPaused;
                SaveState();
            }
        }

        public void SetActivePath(string path)
        {
            lock (_syncLock)
            {
                if (!_engine.SetActive(path)) return;
                DismissDaily();
                RestartCountdown();
                SaveState();
            }
            ApplyCurrentWallpaper();
        }

        public void PinNextPath(string path)
        {
            lock (_syncLock)
            {
                if (_engine.Pin(path)) SaveState();
            }
        }

        public void ToggleFavoritePath(string path)
        {
            lock (_syncLock)
            {
                string image = _index.Resolve(path);
                if (image == null) return;
                if (_favorites.Images.Contains(image)) _favorites.Remove(image, _index);
                else _favorites.Add(image);
                UpdateEngine();
                SaveConfig();
                SaveState();
            }
        }

        public void ResetCycle()
        {
            lock (_syncLock)
            {
                if (_index.Images.Count == 0) return;
                _engine.Reset(DateTime.UtcNow);
                NextWallpaper();
            }
        }

        private void ReloadConfig()
        {
            bool fitChanged;
            lock (_syncLock)
            {
                var old = _config;
                LoadConfig();
                fitChanged = !string.Equals(old.fitMode, _config.fitMode, StringComparison.OrdinalIgnoreCase);
                Rescan(false);
                ApplyTimingChange(old.timingMode, old.targetDays, old.intervalSeconds);
                InitWatchers();
                SyncStartupRegistry();
                fitChanged |= DailySettingsChanged(old);
                SaveState();
            }
            if (fitChanged) ApplyCurrentWallpaper();
            ClearDailyCache();
        }

        // ---- photo of the day ----
        // It is shown in front of the slideshow, which keeps its own current image and order.

        private bool DailyReady { get { return _daily.id != null && File.Exists(_daily.file); } }
        private bool DailyShowing { get { return _config.dailyPhoto && _daily.showing && DailyReady; } }
        private bool DailyAllDay { get { return _config.dailyPhotoMode == "day"; } }
        private string OnDesktop { get { return DailyShowing ? _daily.file : _state.currentWallpaperPath; } }

        private void LoadDaily()
        {
            LoadResult ignored;
            _daily = SafeFile.Load<DailyPhoto>(_dailyPath, delegate(string t)
            {
                var p = _json.Deserialize<DailyPhoto>(t);
                if (p.id != null) DailyPhotos.Start(p);
                return p;
            }, out ignored) ?? new DailyPhoto();
            if (!DailyReady) _daily = new DailyPhoto { waitingSinceUtc = _daily.waitingSinceUtc };
            else if (_config.dailyPhoto) _dailyNextUtc = DailyPhotos.Start(_daily).AddHours(24);
            TrackWaiting();
        }

        private void SaveDaily()
        {
            TrackWaiting();
            TrySave(_dailyPath, _daily);
        }

        // Time spent waiting behind an all-day photo does not count toward "finish in X days".
        private void TrackWaiting()
        {
            bool waiting = DailyShowing && DailyAllDay;
            DateTime now = DateTime.UtcNow, since, start;
            if (waiting && _daily.waitingSinceUtc == null) _daily.waitingSinceUtc = now.ToString("o");
            if (waiting || _daily.waitingSinceUtc == null) return;
            if (TryUtc(_daily.waitingSinceUtc, out since) && TryUtc(_state.targetStartUtc, out start) && now > since)
                _state.targetStartUtc = (start + (now - (since > start ? since : start))).ToString("o");
            _daily.waitingSinceUtc = null;
        }

        private static bool TryUtc(string text, out DateTime utc)
        {
            return DateTime.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out utc);
        }

        private bool DismissDaily()
        {
            if (!DailyShowing || _index.Images.Count == 0) return false;
            _daily.showing = false;
            SaveDaily();
            return true;
        }

        private void ShowDaily()
        {
            _daily.showing = true;
            SaveDaily();
            RestartCountdown();
            SaveState();
        }

        // Called with the lock held. True means the desktop has to change.
        private bool DailySettingsChanged(ServiceConfig old)
        {
            if (!_config.dailyPhoto)
            {
                if (_daily.id == null) return false;
                bool wasUp = _daily.showing;
                _daily.showing = false;
                TrackWaiting();
                _daily = new DailyPhoto();
                _dailyProblem = null;
                SaveDaily();
                return wasUp;
            }
            if (!old.dailyPhoto) { _dailyNextUtc = DateTime.MinValue; _dailyFailures = 0; }
            if (!DailyReady) return false;
            if (_config.dailyPhotoKeep && !old.dailyPhotoKeep) KeepDaily();
            if (_config.dailyPhotoMode == old.dailyPhotoMode) return false;
            // Choosing all day puts it back up. Leaving all day gives it one more turn.
            bool change = DailyAllDay && !_daily.showing;
            if (change || _daily.showing) ShowDaily();
            return change;
        }

        private void KeepDaily()
        {
            if (!DailyReady) return;
            try { _daily.savedAs = DailyPhotos.SaveCopy(_daily.file, _dailyKept, DailyPhotos.NameFor(_daily)); _dailyProblem = null; }
            catch (Exception ex) { _dailyProblem = "The photo could not be kept: " + ex.Message; }
            SaveDaily();
        }

        // Shows today's photo again, after looking for a newer one when it is a day old.
        private void ShowDailyNow()
        {
            bool old;
            lock (_syncLock)
            {
                if (!_config.dailyPhoto) return;
                old = !DailyReady || DateTime.UtcNow >= DailyPhotos.Start(_daily).AddHours(24);
                if (DailyReady) ShowDaily();
            }
            if (DailyReady) ApplyCurrentWallpaper();
            if (!old) return;
            _dailyNextUtc = DateTime.MinValue;
            CheckDaily();
        }

        private void CheckDaily()
        {
            if (!_config.dailyPhoto || _dailyServer == null || _state.isPaused) return;
            DateTime now = DateTime.UtcNow;
            // A wait of more than two days means the clock was changed.
            if (now < _dailyNextUtc && _dailyNextUtc < now.AddHours(48)) return;
            if (Interlocked.Exchange(ref _dailyBusy, 1) == 1) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { FetchDaily(); }
                catch (Exception ex)
                {
                    _dailyNextUtc = DateTime.UtcNow + DailyPhotos.RetryDelay(++_dailyFailures);
                    _dailyProblem = "Could not get the Bing photo. Trying again soon. " + ex.Message;
                }
                finally { Interlocked.Exchange(ref _dailyBusy, 0); }
            });
        }

        private void FetchDaily()
        {
            var latest = DailyPhotos.Latest(_dailyServer);
            bool same;
            lock (_syncLock)
            {
                same = DailyReady && latest.id == _daily.id;
                if (same) DailyFetched(latest);
            }
            if (!same)
            {
                Directory.CreateDirectory(_dailyCache);
                string file = Path.Combine(_dailyCache, Guid.NewGuid().ToString("N") + ".jpg");
                DailyPhotos.Download(_dailyServer, latest, file, delegate(string p) { return OpenImage(p, true) == OpenResult.Ok; });
                lock (_syncLock)
                {
                    // It may have been switched off or paused during the download.
                    if (!_config.dailyPhoto || _state.isPaused) { File.Delete(file); return; }
                    latest.file = file;
                    latest.waitingSinceUtc = _daily.waitingSinceUtc;
                    _daily = latest;
                    DailyFetched(latest);
                    if (_config.dailyPhotoKeep) KeepDaily();
                    ShowDaily();
                }
                ApplyCurrentWallpaper();
            }
            ClearDailyCache();
        }

        private void DailyFetched(DailyPhoto latest)
        {
            _dailyFailures = 0;
            _dailyProblem = null;
            _dailyNextUtc = DailyPhotos.NextCheck(latest, DateTime.UtcNow);
        }

        // Deletes photos that are no longer today's. Only this app's own cache folder is touched.
        private void ClearDailyCache()
        {
            lock (_syncLock)
            {
                if (!Directory.Exists(_dailyCache) || (_dailyBusy == 1 && _config.dailyPhoto && !DailyReady)) return;
                foreach (string f in Directory.GetFiles(_dailyCache, "*.jpg"))
                    if (!string.Equals(f, _daily.file, StringComparison.OrdinalIgnoreCase)) try { File.Delete(f); } catch { }
            }
        }

        private object DailyStatus()
        {
            return new
            {
                enabled = _config.dailyPhoto,
                allDay = DailyAllDay,
                showing = DailyShowing,
                ready = DailyReady,
                title = _daily.title,
                place = _daily.place,
                credit = _daily.credit,
                saved = _daily.savedAs != null && File.Exists(_daily.savedAs),
                folder = _dailyKept,
                problem = _config.dailyPhoto ? _dailyProblem : null
            };
        }

        // Choosing "finish in X days" counts from the moment it is chosen.
        private void ApplyTimingChange(string oldMode, int oldDays, int oldInterval)
        {
            bool modeChanged = oldMode != _config.timingMode;
            if (_config.timingMode == "days")
            {
                if (!modeChanged && oldDays == _config.targetDays) return;
                _state.targetStartUtc = DateTime.UtcNow.ToString("o");
            }
            else if (!modeChanged && oldInterval == _config.intervalSeconds) return;
            RestartCountdown();
        }

        private void OnTimerTick(object sender, EventArgs e)
        {
            if (++_ticks % (_testMode ? 5 : ReconnectEveryTicks) == 0) CheckForReturningFolders();

            CheckDaily();

            // A long gap means the PC was asleep, which does not count.
            DateTime now = DateTime.UtcNow;
            double elapsed = (now - _lastTick).TotalSeconds;
            _lastTick = now;
            if (elapsed < 0 || elapsed > 5) elapsed = 1;

            // Skip this tick when a scan is running, so the tray stays responsive.
            if (!Monitor.TryEnter(_syncLock)) return;
            bool shouldAdvance = false;
            try
            {
                UpdateTrayIcon();
                if (_state.isPaused || _index.Images.Count == 0) return;
                if (_config.pauseOnBattery && SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Offline) return;

                _partialSecond += elapsed;
                int seconds = (int)_partialSecond;
                if (seconds == 0) return;
                _partialSecond -= seconds;

                CycleTiming.AddUsage(_state, seconds, DateTime.Now);
                _secondsSinceSave += seconds;
                bool waiting = DailyShowing && DailyAllDay;
                if (!waiting) _state.remainingSeconds -= seconds;
                if (!waiting && _state.remainingSeconds <= 0) shouldAdvance = true;
                else if (_secondsSinceSave >= SaveEverySeconds) SaveState();
            }
            finally { Monitor.Exit(_syncLock); }
            if (shouldAdvance) NextWallpaper();
        }

        private List<string> Problems()
        {
            var list = new List<string>(_notices);
            if (_saveProblem != null) list.Add(_saveProblem);
            list.AddRange(_scan.Problems);
            foreach (string p in _state.failed.Take(5)) list.Add("Image would not open: " + p);
            if (_state.failed.Count > 5) list.Add((_state.failed.Count - 5) + " more images would not open.");
            return list;
        }

        private static string GetQueryParam(Uri url, string key)
        {
            string q = url.Query;
            if (string.IsNullOrEmpty(q)) return "";
            foreach (string part in q.TrimStart('?').Split('&'))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                if (string.Equals(Uri.UnescapeDataString(part.Substring(0, eq)), key, StringComparison.OrdinalIgnoreCase))
                {
                    return Uri.UnescapeDataString(part.Substring(eq + 1).Replace('+', ' '));
                }
            }
            return "";
        }

        // Only the main window knows the key. Browsers add these headers to requests made by web pages.
        private bool IsAllowed(HttpListenerRequest req)
        {
            return req.Headers["X-BW-Key"] == _ipcKey
                && req.Headers["Origin"] == null
                && req.Headers["Sec-Fetch-Site"] == null;
        }

        private void StartIpcServer()
        {
            try
            {
                var bytes = new byte[32];
                using (var rng = System.Security.Cryptography.RandomNumberGenerator.Create()) rng.GetBytes(bytes);
                _ipcKey = BitConverter.ToString(bytes).Replace("-", "");
                File.WriteAllText(Path.Combine(_dataDir, "ipc-key.txt"), _ipcKey);

                _ipcListener = new HttpListener();
                _ipcListener.Prefixes.Add("http://127.0.0.1:" + _port + "/");
                _ipcListener.Start();
                _ipcThread = new Thread(delegate()
                {
                    while (_ipcListener != null && _ipcListener.IsListening)
                    {
                        HttpListenerContext ctx = null;
                        try
                        {
                            ctx = _ipcListener.GetContext();
                            string payload;
                            if (IsAllowed(ctx.Request)) payload = HandleCommand(ctx.Request);
                            else
                            {
                                ctx.Response.StatusCode = 403;
                                payload = "{\"error\":\"Not allowed\"}";
                            }
                            byte[] body = Encoding.UTF8.GetBytes(payload);
                            ctx.Response.ContentType = "application/json";
                            ctx.Response.ContentLength64 = body.Length;
                            ctx.Response.OutputStream.Write(body, 0, body.Length);
                            ctx.Response.Close();
                        }
                        catch
                        {
                            try { if (ctx != null) ctx.Response.Abort(); } catch { }
                        }
                    }
                });
                _ipcThread.IsBackground = true;
                _ipcThread.Start();
            }
            catch { }
        }

        private string HandleCommand(HttpListenerRequest req)
        {
            string path = req.Url.AbsolutePath.ToLowerInvariant();
            string target = GetQueryParam(req.Url, "path");

            if (path == "/export-profile") return ExportProfileJson();
            if (path == "/import-profile")
            {
                using (var reader = new StreamReader(req.InputStream, Encoding.UTF8))
                    return ImportProfileJson(reader.ReadToEnd());
            }

            if (path == "/next") NextWallpaper();
            else if (path == "/prev") PreviousWallpaper();
            else if (path == "/pause") TogglePause();
            else if (path == "/daily-show") ShowDailyNow();
            else if (path == "/daily-save") lock (_syncLock) { KeepDaily(); }
            else if (path == "/favorite" && string.IsNullOrEmpty(target) && DailyShowing) { }
            else if (path == "/favorite") ToggleFavoritePath(string.IsNullOrEmpty(target) ? _state.currentWallpaperPath : target);
            else if (path == "/set-active") SetActivePath(target);
            else if (path == "/pin-next") PinNextPath(target);
            else if (path == "/reset-cycle") ResetCycle();
            else if (path == "/scan") Rescan(true);
            else if (path == "/reload") ReloadConfig();

            lock (_syncLock)
            {
                return path == "/library" ? LibraryJson(req) : StatusJson();
            }
        }

        private string LibraryJson(HttpListenerRequest req)
        {
            string filter = GetQueryParam(req.Url, "filter").ToLowerInvariant();
            string search = GetQueryParam(req.Url, "q");
            int page = 0;
            int limit = 12;
            int.TryParse(GetQueryParam(req.Url, "page"), out page);
            int.TryParse(GetQueryParam(req.Url, "limit"), out limit);
            if (page < 0) page = 0;
            if (limit <= 0) limit = 12;

            var shownSet = new HashSet<string>(_state.shownPaths, StringComparer.OrdinalIgnoreCase);
            string next = NextUp().FirstOrDefault();
            var matching = _index.Images.Where(delegate(string file)
            {
                if (search != "" && !_index.Members(file).Any(delegate(string m) { return m.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0; })) return false;
                if (filter == "favorites") return _favorites.Images.Contains(file);
                if (filter == "shown") return shownSet.Contains(file);
                if (filter == "remaining") return !shownSet.Contains(file);
                return true;
            }).ToList();

            var items = new List<object>();
            foreach (string file in matching.Skip(page * limit).Take(limit))
            {
                items.Add(new
                {
                    path = file,
                    name = Path.GetFileNameWithoutExtension(file),
                    folder = Path.GetFileName(Path.GetDirectoryName(file) ?? ""),
                    isFavorite = _favorites.Images.Contains(file),
                    shown = shownSet.Contains(file),
                    isCurrent = string.Equals(file, OnDesktop, StringComparison.OrdinalIgnoreCase),
                    isNext = string.Equals(file, next, StringComparison.OrdinalIgnoreCase)
                });
            }
            return _json.Serialize(new { total = matching.Count, page = page, limit = limit, items = items });
        }

        private List<string> NextUp()
        {
            return _state.pinned.Concat(_state.queue).Take(6).ToList();
        }

        private string StatusJson()
        {
            var next = NextUp();
            int turns = _engine.TurnsLeft;
            int interval = _state.intervalInUse > 0 ? _state.intervalInUse : CurrentInterval();
            return _json.Serialize(new
            {
                cycleNumber = _state.cycleNumber,
                currentWallpaper = OnDesktop,
                daily = DailyStatus(),
                nextWallpaper = next.FirstOrDefault(),
                upcoming = next.Skip(1).ToList(),
                queueRemaining = turns,
                shownCount = _engine.ShownCount,
                totalCount = _engine.TotalCount,
                favoritesCount = _favorites.Files.Count,
                remainingSeconds = _state.remainingSeconds,
                intervalSeconds = interval,
                timingMode = _config.timingMode,
                targetDays = _config.targetDays,
                daysLeft = CycleTiming.DaysLeft(_state, turns, interval, DateTime.Now),
                isPaused = _state.isPaused,
                isFavorite = !DailyShowing && _state.currentWallpaperPath != null && _favorites.Images.Contains(_state.currentWallpaperPath),
                historyCount = _state.history.Count,
                problems = Problems()
            });
        }

        private string ExportProfileJson()
        {
            lock (_syncLock)
            {
                ScanLibrary();
                var favorites = _favorites.Files.Where(delegate(FavoriteFile f) { return _index.Resolve(f.path) != null; }).ToList();

                var foldersOut = new List<object>();
                foreach (var f in _config.folders)
                {
                    foldersOut.Add(new
                    {
                        name = f.name,
                        path = f.path,
                        enabled = f.enabled,
                        watchForChanges = f.watchForChanges,
                        includeSubfolders = f.includeSubfolders
                    });
                }

                return _json.Serialize(new
                {
                    format = "better-wallpaper-profile",
                    version = 1,
                    exportedAt = DateTime.UtcNow.ToString("o"),
                    settings = new
                    {
                        intervalSeconds = _config.intervalSeconds,
                        timingMode = _config.timingMode,
                        targetDays = _config.targetDays,
                        favoriteBoostMultiplier = _config.favoriteBoostMultiplier,
                        fitMode = _config.fitMode,
                        startOnBoot = _config.startOnBoot,
                        autoScanNewFiles = _config.autoScanNewFiles,
                        pauseOnBattery = _config.pauseOnBattery,
                        avoidConsecutiveDuplicates = _config.avoidConsecutiveDuplicates,
                        dailyPhotoMode = _config.dailyPhotoMode,
                        dailyPhotoKeep = _config.dailyPhotoKeep
                    },
                    folders = foldersOut,
                    favorites = favorites.Select(delegate(FavoriteFile f) { return FavoriteStore.NameOf(f.path); }).ToList(),
                    favoritePaths = favorites.Select(delegate(FavoriteFile f) { return f.path; }).ToList(),
                    favoriteFiles = favorites
                });
            }
        }

        // The favorites in a profile, or null when it has none listed. Older profiles have names and paths only.
        private List<FavoriteFile> ProfileFavorites(Dictionary<string, object> root)
        {
            object value;
            if (root.TryGetValue("favoriteFiles", out value) && value != null)
                return _json.ConvertToType<List<FavoriteFile>>(value);
            List<FavoriteFile> found = null;
            foreach (string field in new[] { "favorites", "favoritePaths", "favoriteRelativePaths" })
            {
                if (!root.TryGetValue(field, out value)) continue;
                if (found == null) found = new List<FavoriteFile>();
                var list = value as System.Collections.ArrayList;
                if (list == null) continue;
                found.AddRange(list.Cast<object>().Select(delegate(object o) { return new FavoriteFile { path = Convert.ToString(o ?? "").Trim() }; }));
            }
            return found;
        }

        private string ImportProfileJson(string rawBody)
        {
            bool needApply = false;
            int favoritesMatched = 0;
            int favoritesMissing = 0;
            int totalCandidates = 0;
            int totalScanned = 0;
            int foldersAdded = 0;

            try
            {
                var root = _json.Deserialize<Dictionary<string, object>>(rawBody);
                if (root == null) return _json.Serialize(new { ok = false, error = "Invalid JSON profile file." });

                var settingsObj = (root.ContainsKey("settings") ? root["settings"] as Dictionary<string, object> : null) ?? root;

                lock (_syncLock)
                {
                    string oldFit = _config.fitMode;
                    int oldInterval = _config.intervalSeconds;
                    string oldMode = _config.timingMode;
                    int oldDays = _config.targetDays;

                    if (settingsObj.ContainsKey("intervalSeconds"))
                    {
                        int iv = Convert.ToInt32(settingsObj["intervalSeconds"]);
                        _config.intervalSeconds = Math.Max(5, Math.Min(86400, iv));
                    }
                    if (settingsObj.ContainsKey("timingMode"))
                    {
                        string tm = Convert.ToString(settingsObj["timingMode"]);
                        if (tm == "days" || tm == "fixed") _config.timingMode = tm;
                    }
                    if (settingsObj.ContainsKey("targetDays"))
                    {
                        int td = Convert.ToInt32(settingsObj["targetDays"]);
                        if (TargetDayChoices.Contains(td)) _config.targetDays = td;
                    }
                    if (settingsObj.ContainsKey("favoriteBoostMultiplier"))
                    {
                        int boost = Convert.ToInt32(settingsObj["favoriteBoostMultiplier"]);
                        _config.favoriteBoostMultiplier = (boost == 2 || boost == 3 || boost == 4) ? boost : _config.favoriteBoostMultiplier;
                    }
                    if (settingsObj.ContainsKey("fitMode"))
                    {
                        string fm = Convert.ToString(settingsObj["fitMode"]).Trim().ToLowerInvariant();
                        if (fm == "fill" || fm == "fit" || fm == "stretch" || fm == "center" || fm == "span")
                            _config.fitMode = fm;
                    }
                    if (settingsObj.ContainsKey("startOnBoot")) _config.startOnBoot = Convert.ToBoolean(settingsObj["startOnBoot"]);
                    if (settingsObj.ContainsKey("autoScanNewFiles")) _config.autoScanNewFiles = Convert.ToBoolean(settingsObj["autoScanNewFiles"]);
                    if (settingsObj.ContainsKey("pauseOnBattery")) _config.pauseOnBattery = Convert.ToBoolean(settingsObj["pauseOnBattery"]);
                    if (settingsObj.ContainsKey("avoidConsecutiveDuplicates")) _config.avoidConsecutiveDuplicates = Convert.ToBoolean(settingsObj["avoidConsecutiveDuplicates"]);

                    // Whether the photo of the day is on stays as it is here, because it goes online.
                    if (settingsObj.ContainsKey("dailyPhotoMode")) _config.dailyPhotoMode = Convert.ToString(settingsObj["dailyPhotoMode"]) == "day" ? "day" : "first";
                    if (settingsObj.ContainsKey("dailyPhotoKeep")) _config.dailyPhotoKeep = Convert.ToBoolean(settingsObj["dailyPhotoKeep"]);

                    var importedFolders = root.ContainsKey("folders") ? root["folders"] as System.Collections.ArrayList : null;
                    if (importedFolders != null)
                    {
                        var existingFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var f in _config.folders) existingFolders.Add((f.path ?? "").Trim());
                        foreach (object item in importedFolders)
                        {
                            var fd = item as Dictionary<string, object>;
                            if (fd == null || !fd.ContainsKey("path")) continue;
                            string p = Convert.ToString(fd["path"]).Trim();
                            if (string.IsNullOrEmpty(p) || existingFolders.Contains(p)) continue;
                            string expanded = Environment.ExpandEnvironmentVariables(p);
                            if (!Directory.Exists(expanded)) continue;
                            existingFolders.Add(p);
                            foldersAdded++;
                            _config.folders.Add(new FolderConfig
                            {
                                name = fd.ContainsKey("name") ? Convert.ToString(fd["name"]) : Path.GetFileName(expanded),
                                path = p,
                                enabled = !fd.ContainsKey("enabled") || Convert.ToBoolean(fd["enabled"]),
                                watchForChanges = !fd.ContainsKey("watchForChanges") || Convert.ToBoolean(fd["watchForChanges"]),
                                includeSubfolders = !fd.ContainsKey("includeSubfolders") || Convert.ToBoolean(fd["includeSubfolders"])
                            });
                        }
                    }

                    ScanLibrary();
                    totalScanned = _scan.Files.Count;

                    var wanted = ProfileFavorites(root);
                    if (wanted != null)
                    {
                        favoritesMissing = _favorites.Import(wanted, _index, _scan.IsUnavailable);
                        favoritesMatched = _favorites.Images.Count;
                        totalCandidates = favoritesMatched + favoritesMissing;
                    }
                    UpdateEngine();

                    ApplyTimingChange(oldMode, oldDays, oldInterval);
                    needApply = !string.Equals(oldFit, _config.fitMode, StringComparison.OrdinalIgnoreCase);

                    SaveConfig();
                    SaveState();
                    InitWatchers();
                    SyncStartupRegistry();
                }

                if (needApply) ApplyCurrentWallpaper();

                return _json.Serialize(new
                {
                    ok = true,
                    favoritesMatched = favoritesMatched,
                    favoritesMissing = favoritesMissing,
                    totalCandidates = totalCandidates,
                    totalScanned = totalScanned,
                    foldersAdded = foldersAdded
                });
            }
            catch (Exception ex)
            {
                return _json.Serialize(new { ok = false, error = ex.Message });
            }
        }

        private void LaunchMainGui()
        {
            string guiExe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "BetterWallpaperGUI.exe");
            if (File.Exists(guiExe))
            {
                System.Diagnostics.Process.Start(guiExe);
            }
        }

        private void ExitService()
        {
            lock (_syncLock) { SaveState(); }
            if (_tickTimer != null) _tickTimer.Stop();
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            try
            {
                if (_ipcListener != null) _ipcListener.Stop();
            }
            catch { }
            Application.Exit();
        }
    }

    // The menu's look: dark, flat, with a moonlit edge on the item under the pointer.
    internal sealed class MoonMenuRenderer : ToolStripRenderer
    {
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            using (var b = new SolidBrush(Ink.Raised)) e.Graphics.FillRectangle(b, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            using (var p = new Pen(Ink.Shade)) e.Graphics.DrawRectangle(p, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected) return;
            using (var b = new SolidBrush(Ink.Line)) e.Graphics.FillRectangle(b, Ink.U(2), 0, e.Item.Width - Ink.U(4), e.Item.Height);
            using (var b = new SolidBrush(Ink.Moonlight)) e.Graphics.FillRectangle(b, Ink.U(2), 0, Ink.U(2), e.Item.Height);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = Ink.Text;
            // This font sits high in its line, so bring it level with the icons.
            var r = e.TextRectangle;
            e.TextRectangle = new Rectangle(r.X, r.Y + Ink.U(2), r.Width, r.Height);
            base.OnRenderItemText(e);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            using (var p = new Pen(Ink.Shade)) e.Graphics.DrawLine(p, Ink.U(8), e.Item.Height / 2, e.Item.Width - Ink.U(8), e.Item.Height / 2);
        }
    }

    // The next wallpaper, shown at the top of the menu.
    internal sealed class NextImageItem : ToolStripMenuItem
    {
        private Bitmap _picture;
        public string ImagePath { get; private set; }
        public static Size PictureSize { get { return new Size(Ink.U(224), Ink.U(126)); } }

        public NextImageItem()
        {
            AutoSize = false;
            Size = new Size(Ink.U(232), Ink.U(134));
        }

        public void SetPicture(string path, Bitmap picture)
        {
            if (_picture != null) _picture.Dispose();
            _picture = picture;
            ImagePath = path;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Size s = PictureSize;
            var r = new Rectangle((Width - s.Width) / 2, Ink.U(3), s.Width, s.Height);
            using (var b = new SolidBrush(Ink.Night)) g.FillRectangle(b, r);
            if (_picture != null) g.DrawImage(_picture, r);
            var strip = new Rectangle(r.X, r.Bottom - Ink.U(28), r.Width, Ink.U(28));
            using (var b = new SolidBrush(Color.FromArgb(190, Ink.Night))) g.FillRectangle(b, strip);
            strip.Inflate(-Ink.U(8), 0);
            TextRenderer.DrawText(g, "Next: " + Path.GetFileNameWithoutExtension(ImagePath ?? ""), Font, strip, Ink.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            if (Selected) using (var p = new Pen(Ink.Moonlight, Ink.U(2)) { Alignment = System.Drawing.Drawing2D.PenAlignment.Inset }) g.DrawRectangle(p, r);
        }
    }

    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            string testData = args.Length == 2 && args[0] == "--test-data" ? args[1] : null;
            bool createdNew;
            using (var mutex = new Mutex(true, "BetterWallpaperServiceSingleton_Buch" + (testData != null ? "_Test" : ""), out createdNew))
            {
                if (!createdNew) return;
                Ink.UseRealPixels();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new TrayServiceContext(testData));
            }
        }
    }
}
