using Microsoft.Extensions.DependencyInjection;
using System.Drawing;
using System.Diagnostics;
using System.Windows.Forms;

namespace SmartWallpaper.Daemon;

internal sealed class TrayApplicationContext : ApplicationContext
{
    private readonly WallpaperController _controller;
    private readonly NotifyIcon _notifyIcon;
    private readonly ToolStripMenuItem _pauseItem;
    private readonly Icon? _trayIcon;

    public TrayApplicationContext(IServiceProvider services)
    {
        _controller = services.GetRequiredService<WallpaperController>();

        var menu = new ContextMenuStrip();
        menu.Items.Add("Next Wallpaper", null, (_, _) => ChangeWallpaper());
        _pauseItem = new ToolStripMenuItem(_controller.IsPaused ? "Resume" : "Pause");
        _pauseItem.Click += (_, _) => TogglePause();
        menu.Items.Add(_pauseItem);
        menu.Items.Add("Open Settings GUI", null, (_, _) => OpenSettings());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitThread());

        var iconPath = Path.Combine(AppContext.BaseDirectory, "SmartWallpaper.Daemon.ico");
        if (File.Exists(iconPath))
        {
            _trayIcon = new Icon(iconPath);
        }

        _notifyIcon = new NotifyIcon
        {
            Icon = _trayIcon ?? SystemIcons.Application,
            Text = "SmartWallpaper background engine",
            ContextMenuStrip = menu,
            Visible = true
        };
        _notifyIcon.MouseClick += (_, args) =>
        {
            if (args.Button == MouseButtons.Left && args.Clicks == 1)
            {
                menu.Show(Cursor.Position);
            }
        };
        _notifyIcon.DoubleClick += (_, _) => OpenSettings();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _trayIcon?.Dispose();
        }

        base.Dispose(disposing);
    }

    private void ChangeWallpaper()
    {
        try
        {
            var wallpaper = _controller.ApplyNext();
            if (wallpaper is null)
            {
                MessageBox.Show("No indexed wallpapers are available. Add a folder and scan it first.", "SmartWallpaper", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
        }
        catch (Exception)
        {
            MessageBox.Show("SmartWallpaper couldn't change the wallpaper. Check that your folders are available and try again.",
                "SmartWallpaper", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    private void TogglePause()
    {
        var paused = _controller.TogglePause();
        _pauseItem.Text = paused ? "Resume" : "Pause";
    }

    private static void OpenSettings()
    {
        var executable = FindUiExecutable();
        if (executable is null)
        {
            MessageBox.Show("Settings aren't available. Reinstall SmartWallpaper and try again.", "SmartWallpaper", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(executable) { UseShellExecute = true });
        }
        catch (Exception)
        {
            MessageBox.Show("Settings couldn't be opened. Try starting SmartWallpaper again.",
                "SmartWallpaper", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    private static string? FindUiExecutable()
    {
        var candidates = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, "SmartWallpaper.UI.exe")
        };

        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            candidates.AddRange(new[] { "Debug", "Release" }.Select(configuration =>
                Path.Combine(directory.FullName, "SmartWallpaper.UI", "bin", configuration, "net8.0-windows", "SmartWallpaper.UI.exe")));
        }

        return candidates.FirstOrDefault(File.Exists);
    }
}