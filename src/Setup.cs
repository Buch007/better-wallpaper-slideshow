// Better Wallpaper setup. The same program installs, upgrades and uninstalls.
// Author: buch
// Target: .NET Framework 4.x (C# 5.0). tools\build.ps1 puts the finished app inside it.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using BetterWallpaper;
using Microsoft.Win32;

[assembly: AssemblyTitle("Better Wallpaper Setup")]
[assembly: AssemblyProduct("Better Wallpaper")]
[assembly: AssemblyVersion(BetterWallpaperSetup.Installer.Version)]

namespace BetterWallpaperSetup
{
    // Everything setup changes on the PC. No windows in here.
    internal sealed class Installer
    {
        public const string Version = "2.0.0";
        private const string Name = "Better Wallpaper";
        private const string Uninstaller = "Uninstall.exe";
        private static readonly string[] Programs = { "BetterWallpaperGUI", "BetterWallpaperService" };
        private static readonly string[] Files = { "BetterWallpaperGUI.exe", "BetterWallpaperService.exe", "app-icon.ico", "config.json" };
        // Left behind by earlier versions.
        private static readonly string[] OldFiles = { "tray-icon.ico", "buch-icon.png", "Uninstall-BetterWallpaper.ps1" };

        private readonly string _testRoot, _desktop, _startMenu, _registry;
        public readonly string DataDir, DefaultDir;

        // testRoot keeps files, shortcuts and registry entries away from the real ones.
        public Installer(string testRoot)
        {
            _testRoot = testRoot;
            string local = testRoot ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            _desktop = testRoot != null ? Path.Combine(testRoot, "Desktop") : Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            _startMenu = Path.Combine(testRoot != null ? Path.Combine(testRoot, "Start Menu") : Environment.GetFolderPath(Environment.SpecialFolder.Programs), Name);
            _registry = testRoot != null ? @"Software\BetterWallpaperSetupTest\" : @"Software\Microsoft\Windows\CurrentVersion\";
            DataDir = Path.Combine(local, "BetterWallpaper");
            DefaultDir = Path.Combine(local, @"Programs\BetterWallpaper");
        }

        private string UninstallKey { get { return _registry + @"Uninstall\BetterWallpaper"; } }
        private string DesktopShortcut { get { return Path.Combine(_desktop, Name + ".lnk"); } }
        private string StartShortcut { get { return Path.Combine(_startMenu, Name + ".lnk"); } }

        // Where it is installed now, or null.
        public string InstalledDir()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(UninstallKey))
            {
                string dir = key == null ? null : key.GetValue("InstallLocation") as string;
                if (dir != null && IsInstalledIn(dir)) return dir;
            }
            return IsInstalledIn(DefaultDir) ? DefaultDir : null;
        }

        public static bool IsInstalledIn(string dir) { return File.Exists(Path.Combine(dir, Files[1])); }

        public bool HasDesktopShortcut { get { return File.Exists(DesktopShortcut); } }

        // Returns the full path it was installed in.
        public string Install(string dir, bool desktopShortcut)
        {
            dir = Path.GetFullPath(Environment.ExpandEnvironmentVariables(dir.Trim()));
            string old = InstalledDir();
            StopApp(old, dir);

            Directory.CreateDirectory(dir);
            foreach (string f in Files) Extract(f, Path.Combine(dir, f));
            string self = Assembly.GetExecutingAssembly().Location;
            string uninstaller = Path.Combine(dir, Uninstaller);
            if (!string.Equals(self, uninstaller, StringComparison.OrdinalIgnoreCase)) File.Copy(self, uninstaller, true);
            foreach (string f in OldFiles) File.Delete(Path.Combine(dir, f));
            // Moved to another folder, so clear the old one.
            if (old != null && !string.Equals(old.TrimEnd('\\'), dir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) RemoveFiles(old);

            string app = Path.Combine(dir, Files[0]);
            Shortcut(StartShortcut, app);
            if (desktopShortcut) Shortcut(DesktopShortcut, app);
            else File.Delete(DesktopShortcut);

            using (var key = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                key.SetValue("DisplayName", Name);
                key.SetValue("DisplayVersion", Version);
                key.SetValue("Publisher", "buch");
                key.SetValue("DisplayIcon", app);
                key.SetValue("InstallLocation", dir);
                key.SetValue("UninstallString", "\"" + uninstaller + "\" --uninstall" + TestArgument());
                key.SetValue("NoModify", 1);
                key.SetValue("NoRepair", 1);
                key.SetValue("EstimatedSize", (int)(new DirectoryInfo(dir).GetFiles().Where(delegate(FileInfo f) { return IsOurs(f.Name); }).Sum(delegate(FileInfo f) { return f.Length; }) / 1024));
            }
            return dir;
        }

        public void Launch(string dir)
        {
            if (_testRoot != null) return;
            Process.Start(Path.Combine(dir, Files[1]));
            Process.Start(Path.Combine(dir, Files[0]));
        }

        public void Uninstall(string dir, bool deleteData)
        {
            StopApp(dir, null);
            RemoveFiles(dir);
            File.Delete(DesktopShortcut);
            File.Delete(StartShortcut);
            RemoveIfEmpty(_startMenu);
            using (var run = Registry.CurrentUser.OpenSubKey(_registry + "Run", true))
                if (run != null) run.DeleteValue("BetterWallpaperService", false);
            Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
            if (deleteData && Directory.Exists(DataDir)) Directory.Delete(DataDir, true);
        }

        // A running program cannot delete itself, so uninstalling continues from a temporary copy.
        public void ContinueFromTemp(string dir)
        {
            string temp = Path.Combine(Path.GetTempPath(), "BetterWallpaperUninstall-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            string copy = Path.Combine(temp, Uninstaller);
            File.Copy(Assembly.GetExecutingAssembly().Location, copy);
            Process.Start(new ProcessStartInfo(copy, "--uninstall-from \"" + dir.TrimEnd('\\') + "\"" + TestArgument()) { WorkingDirectory = Path.GetTempPath(), UseShellExecute = false });
        }

        // Clears the temporary copy a moment after this program closes.
        public static void RemoveTempCopy()
        {
            string temp = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            if (!Path.GetFileName(temp).StartsWith("BetterWallpaperUninstall-", StringComparison.Ordinal)) return;
            Process.Start(new ProcessStartInfo("cmd.exe", "/c ping 127.0.0.1 -n 3 >nul & rd /s /q \"" + temp + "\"")
            {
                CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Path.GetTempPath()
            });
        }

        private string TestArgument() { return _testRoot == null ? "" : " --test-root \"" + _testRoot + "\""; }

        private static bool IsOurs(string file)
        {
            return Files.Concat(OldFiles).Concat(new[] { Uninstaller }).Contains(file, StringComparer.OrdinalIgnoreCase);
        }

        // Deletes only the app's own files, in case other things are kept in the same folder.
        private static void RemoveFiles(string dir)
        {
            if (!Directory.Exists(dir)) return;
            foreach (string f in Directory.GetFiles(dir)) if (IsOurs(Path.GetFileName(f))) File.Delete(f);
            RemoveIfEmpty(dir);
        }

        private static void RemoveIfEmpty(string dir)
        {
            if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
        }

        private void StopApp(params string[] dirs)
        {
            foreach (var p in Programs.SelectMany(delegate(string n) { return Process.GetProcessesByName(n); }))
                using (p)
                {
                    try
                    {
                        // Tests must leave the real app running.
                        if (_testRoot != null && !dirs.Any(delegate(string d) { return d != null && string.Equals(d.TrimEnd('\\'), Path.GetDirectoryName(p.MainModule.FileName), StringComparison.OrdinalIgnoreCase); })) continue;
                        p.Kill();
                        p.WaitForExit(5000);
                    }
                    catch { }
                }
        }

        private static void Extract(string name, string path)
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            {
                if (s == null) throw new Exception("This setup file is incomplete. Download it again.");
                using (var fs = File.Create(path)) s.CopyTo(fs);
            }
        }

        private static void Shortcut(string path, string app)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            dynamic link = shell.CreateShortcut(path);
            link.TargetPath = app;
            link.WorkingDirectory = Path.GetDirectoryName(app);
            link.Description = Name;
            link.Save();
        }
    }

    internal sealed class SetupForm : Form
    {
        private readonly Installer _installer;
        private readonly string _removeFrom;
        private readonly TextBox _dir;
        private readonly CheckBox _option;
        private readonly Button _go;
        private readonly Label _status;

        // removeFrom is null when installing.
        public SetupForm(Installer installer, string removeFrom)
        {
            _installer = installer;
            _removeFrom = removeFrom;
            bool removing = removeFrom != null;
            string installed = removing ? null : installer.InstalledDir();

            Text = removing ? "Uninstall Better Wallpaper" : "Better Wallpaper Setup";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Ink.Night;
            ForeColor = Ink.Text;
            Font = Ink.Type(14.5f);
            ClientSize = new Size(Ink.U(500), Ink.U(removing ? 236 : 290));
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("app-icon.ico")) if (s != null) Icon = new Icon(s);

            int left = Ink.U(28), y = Ink.U(28), width = ClientSize.Width - 2 * left;
            Put(new Label { Text = removing ? "Remove Better Wallpaper?" : installed != null ? "Update Better Wallpaper" : "Install Better Wallpaper", Font = Ink.Type(24) }, left, y, width, 34); y += Ink.U(38);
            Put(new Label { Text = removing ? "Your image files are not deleted." : installed != null ? "Your folders, favorites and progress are kept." : "See every wallpaper you have, once each cycle.", ForeColor = Ink.Quiet }, left, y, width, 24); y += Ink.U(44);

            if (!removing)
            {
                Put(new Label { Text = "Folder", ForeColor = Ink.Quiet }, left, y, width, 22); y += Ink.U(24);
                _dir = new TextBox { Text = installed ?? installer.DefaultDir, BackColor = Ink.Raised, ForeColor = Ink.Text, BorderStyle = BorderStyle.FixedSingle, AccessibleName = "Folder" };
                Put(_dir, left, y, width - Ink.U(100), 28);
                var browse = Button("Browse", Ink.Raised, Ink.Text);
                Put(browse, left + width - Ink.U(90), y - Ink.U(1), Ink.U(90), 28); y += Ink.U(44);
                browse.Click += delegate
                {
                    using (var dlg = new FolderBrowserDialog())
                        if (dlg.ShowDialog(this) == DialogResult.OK) _dir.Text = Path.Combine(dlg.SelectedPath, "BetterWallpaper");
                };
            }

            // When updating, a desktop shortcut the user deleted does not come back.
            _option = new CheckBox { Text = removing ? "Also delete my settings and progress" : "Add a desktop shortcut", Checked = !removing && (installed == null || installer.HasDesktopShortcut) };
            Put(_option, left, y, width, 26);

            int bottom = ClientSize.Height - Ink.U(58);
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("buch-icon.png"))
                if (s != null)
                    using (var logo = Image.FromStream(s))
                        Put(new PictureBox { Image = Ink.Cover(logo, new Size(Ink.U(18), Ink.U(18))) }, left, bottom + Ink.U(9), Ink.U(18), 18);
            _status = new Label { Text = "author: buch", ForeColor = Ink.Quiet };
            Put(_status, left + Ink.U(24), bottom + Ink.U(9), Ink.U(186), 24);
            _go = Button(removing ? "Remove" : installed != null ? "Update" : "Install", Ink.Moonlight, Ink.Night);
            Put(_go, left + width - Ink.U(110), bottom, Ink.U(110), 36);
            _go.Click += delegate { Go(); };
            var cancel = Button("Cancel", Ink.Raised, Ink.Text);
            Put(cancel, left + width - Ink.U(212), bottom, Ink.U(92), 36);
            cancel.Click += delegate { Close(); };
            AcceptButton = _go;
            CancelButton = cancel;
            ActiveControl = _go;
        }

        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // Dark title bar, matching the window where Windows 11 allows it.
            try
            {
                int on = 1, color = ColorTranslator.ToWin32(Ink.Night);
                DwmSetWindowAttribute(Handle, 20, ref on, 4);
                DwmSetWindowAttribute(Handle, 35, ref color, 4);
            }
            catch { }
        }

        private void Put(Control c, int x, int y, int width, int height)
        {
            c.SetBounds(x, y, width, Ink.U(height));
            Controls.Add(c);
        }

        private static Button Button(string text, Color back, Color fore)
        {
            var b = new Button { Text = text, FlatStyle = FlatStyle.Flat, BackColor = back, ForeColor = fore };
            b.FlatAppearance.BorderSize = 0;
            return b;
        }

        private void Go()
        {
            _go.Enabled = false;
            _status.Text = _removeFrom != null ? "Removing" : "Installing";
            _status.Refresh();
            try
            {
                if (_removeFrom != null) _installer.Uninstall(_removeFrom, _option.Checked);
                else _installer.Launch(_installer.Install(_dir.Text, _option.Checked));
                Close();
            }
            catch (Exception ex)
            {
                _go.Enabled = true;
                _status.Text = "Not finished";
                MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.None);
            }
        }

        [STAThread]
        private static void Main(string[] args)
        {
            Ink.UseRealPixels();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            var installer = new Installer(After(args, "--test-root"));
            string removeFrom = After(args, "--uninstall-from");
            if (args.Contains("--uninstall"))
            {
                installer.ContinueFromTemp(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location));
                return;
            }
            if (removeFrom != null && !Installer.IsInstalledIn(removeFrom))
            {
                MessageBox.Show("Better Wallpaper was not found in " + removeFrom + ".", "Uninstall Better Wallpaper");
                return;
            }
            Application.Run(new SetupForm(installer, removeFrom));
            if (removeFrom != null) Installer.RemoveTempCopy();
        }

        private static string After(string[] args, string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }
    }
}
