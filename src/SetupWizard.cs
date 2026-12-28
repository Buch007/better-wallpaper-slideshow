// Better Wallpaper Standalone Windows Setup Wizard
// Author: buch
// Target: .NET Framework 4.x (C# 5.0) - embeds all payloads inside BetterWallpaper-Setup.exe

using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using Microsoft.Win32;

namespace BetterWallpaperSetup
{
    public class SetupForm : Form
    {
        private TextBox _dirBox;
        private CheckBox _desktopChk;
        private CheckBox _startMenuChk;
        private CheckBox _startupChk;
        private CheckBox _launchChk;
        private ProgressBar _progress;
        private Label _statusLbl;
        private Button _installBtn;

        public SetupForm()
        {
            Text = "Better Wallpaper Setup";
            Size = new Size(560, 410);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(248, 250, 252);
            Font = new Font("Segoe UI", 9.5f);

            using (Stream icoStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("BW.app.ico"))
            {
                if (icoStream != null) Icon = new Icon(icoStream);
            }

            BuildUi();
        }

        private void BuildUi()
        {
            var banner = new Panel { Dock = DockStyle.Top, Height = 84, BackColor = Color.White };
            var iconBox = new PictureBox { Location = new Point(22, 14), Size = new Size(42, 42), SizeMode = PictureBoxSizeMode.Zoom };
            using (Stream icoStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("BW.app.ico"))
            {
                if (icoStream != null) iconBox.Image = new Icon(icoStream, 48, 48).ToBitmap();
            }
            PictureBox buchBox = null;
            using (Stream buchStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("BW.buch.png"))
            {
                if (buchStream != null)
                {
                    using (var tmp = Image.FromStream(buchStream))
                    {
                        buchBox = new PictureBox { Location = new Point(10, 62), Size = new Size(14, 14), SizeMode = PictureBoxSizeMode.Zoom, Image = new Bitmap(tmp) };
                        banner.Controls.Add(buchBox);
                    }
                }
            }
            var authorLbl = new Label { Text = "author:buch", Font = new Font("Segoe UI", 7.5f), ForeColor = Color.FromArgb(100, 116, 139), Location = new Point(buchBox != null ? 27 : 16, 61), AutoSize = true };
            var hdrTitle = new Label { Text = "Install Better Wallpaper", Font = new Font("Segoe UI Semibold", 13.5f), ForeColor = Color.FromArgb(15, 23, 42), Location = new Point(82, 16), AutoSize = true };
            var hdrSub = new Label { Text = "Guaranteed-cycle wallpaper engine + persistent tray service", ForeColor = Color.FromArgb(71, 85, 105), Location = new Point(83, 44), AutoSize = true };
            banner.Controls.AddRange(new Control[] { iconBox, authorLbl, hdrTitle, hdrSub });

            var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(24) };
            var dirLbl = new Label { Text = "Install Folder:", Location = new Point(24, 18), AutoSize = true };
            string defaultDir = Environment.ExpandEnvironmentVariables("%LOCALAPPDATA%\\Programs\\BetterWallpaper");
            _dirBox = new TextBox { Text = defaultDir, Location = new Point(24, 40), Width = 405 };
            var browseBtn = new Button { Text = "Browse...", Location = new Point(437, 38), Width = 80, Height = 26 };
            browseBtn.Click += delegate
            {
                using (var dlg = new FolderBrowserDialog())
                {
                    if (dlg.ShowDialog() == DialogResult.OK) _dirBox.Text = Path.Combine(dlg.SelectedPath, "BetterWallpaper");
                }
            };

            _desktopChk = new CheckBox { Text = "Create Desktop Shortcut (Better Wallpaper)", Checked = true, Location = new Point(24, 82), AutoSize = true };
            _startMenuChk = new CheckBox { Text = "Create Start Menu Shortcut", Checked = true, Location = new Point(24, 110), AutoSize = true };
            _startupChk = new CheckBox { Text = "Start Background Service automatically on Windows Boot", Checked = true, Location = new Point(24, 138), AutoSize = true };
            _launchChk = new CheckBox { Text = "Launch Better Wallpaper right after installation", Checked = true, Location = new Point(24, 166), AutoSize = true };

            _progress = new ProgressBar { Location = new Point(24, 206), Width = 493, Height = 18, Style = ProgressBarStyle.Continuous };
            _statusLbl = new Label { Text = "Ready to install.", ForeColor = Color.FromArgb(71, 85, 105), Location = new Point(24, 232), Width = 493 };

            _installBtn = new Button
            {
                Text = "Install Now",
                Location = new Point(392, 268),
                Width = 125,
                Height = 36,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(37, 99, 235),
                ForeColor = Color.White
            };
            _installBtn.FlatAppearance.BorderSize = 0;
            _installBtn.Click += delegate { RunInstall(); };

            var cancelBtn = new Button { Text = "Cancel", Location = new Point(292, 268), Width = 90, Height = 36, FlatStyle = FlatStyle.Flat, BackColor = Color.White };
            cancelBtn.Click += delegate { Close(); };

            body.Controls.AddRange(new Control[]
            {
                dirLbl, _dirBox, browseBtn,
                _desktopChk, _startMenuChk, _startupChk, _launchChk,
                _progress, _statusLbl, cancelBtn, _installBtn
            });

            Controls.Add(body);
            Controls.Add(banner);
        }

        private void RunInstall()
        {
            _installBtn.Enabled = false;
            try
            {
                string targetDir = Environment.ExpandEnvironmentVariables(_dirBox.Text.Trim());
                string dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BetterWallpaper");
                Directory.CreateDirectory(targetDir);
                Directory.CreateDirectory(dataDir);

                _statusLbl.Text = "Stopping previous instances...";
                _progress.Value = 15;
                Application.DoEvents();
                foreach (var proc in Process.GetProcessesByName("BetterWallpaperService")) { try { proc.Kill(); proc.WaitForExit(2000); } catch { } }
                foreach (var proc in Process.GetProcessesByName("BetterWallpaperGUI")) { try { proc.Kill(); proc.WaitForExit(2000); } catch { } }

                string buildTemp = Path.Combine(Path.GetTempPath(), "BetterWallpaperBuild_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(buildTemp);

                ExtractResource("BW.app.ico", Path.Combine(targetDir, "app-icon.ico"));
                ExtractResource("BW.tray.ico", Path.Combine(targetDir, "tray-icon.ico"));
                if (Assembly.GetExecutingAssembly().GetManifestResourceInfo("BW.buch.png") != null)
                {
                    ExtractResource("BW.buch.png", Path.Combine(targetDir, "buch-icon.png"));
                }
                ExtractResource("BW.config.json", Path.Combine(targetDir, "config.json"));
                ExtractResource("BW.uninstall.ps1", Path.Combine(targetDir, "Uninstall-BetterWallpaper.ps1"));

                string userCfg = Path.Combine(dataDir, "config.json");
                if (!File.Exists(userCfg))
                {
                    File.Copy(Path.Combine(targetDir, "config.json"), userCfg, true);
                }

                string serviceCsPath = Path.Combine(buildTemp, "BetterWallpaperService.cs");
                string guiCsPath = Path.Combine(buildTemp, "BetterWallpaperGUI.cs");
                ExtractResource("BW.Service.cs", serviceCsPath);
                ExtractResource("BW.GUI.cs", guiCsPath);
                string engineCsPath = Path.Combine(buildTemp, "CycleEngine.cs");
                string storageCsPath = Path.Combine(buildTemp, "SafeStorage.cs");
                ExtractResource("BW.Engine.cs", engineCsPath);
                ExtractResource("BW.Storage.cs", storageCsPath);
                string artCsPath = Path.Combine(buildTemp, "MoonArt.cs");
                ExtractResource("BW.Art.cs", artCsPath);

                string csc = FindCsc();
                _statusLbl.Text = "Building Background Service...";
                _progress.Value = 45;
                Application.DoEvents();
                CompileExe(csc, Path.Combine(targetDir, "BetterWallpaperService.exe"), Path.Combine(targetDir, "tray-icon.ico"), serviceCsPath, engineCsPath, storageCsPath, artCsPath);

                _statusLbl.Text = "Building Desktop Studio GUI...";
                _progress.Value = 70;
                Application.DoEvents();
                CompileExe(csc, Path.Combine(targetDir, "BetterWallpaperGUI.exe"), Path.Combine(targetDir, "app-icon.ico"), guiCsPath, storageCsPath, artCsPath);

                try { Directory.Delete(buildTemp, true); } catch { }

                _statusLbl.Text = "Creating shortcuts and startup registration...";
                _progress.Value = 88;
                Application.DoEvents();

                if (_desktopChk.Checked)
                {
                    string desktopLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Better Wallpaper.lnk");
                    CreateShortcut(desktopLnk, Path.Combine(targetDir, "BetterWallpaperGUI.exe"), targetDir, Path.Combine(targetDir, "app-icon.ico"), "Better Wallpaper");
                }

                if (_startMenuChk.Checked)
                {
                    string startDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Better Wallpaper");
                    Directory.CreateDirectory(startDir);
                    CreateShortcut(Path.Combine(startDir, "Better Wallpaper.lnk"), Path.Combine(targetDir, "BetterWallpaperGUI.exe"), targetDir, Path.Combine(targetDir, "app-icon.ico"), "Better Wallpaper");
                }

                if (_startupChk.Checked)
                {
                    using (RegistryKey runKey = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                    {
                        if (runKey != null)
                        {
                            runKey.SetValue("BetterWallpaperService", "\"" + Path.Combine(targetDir, "BetterWallpaperService.exe") + "\"");
                        }
                    }
                }

                if (_launchChk.Checked)
                {
                    Process.Start(Path.Combine(targetDir, "BetterWallpaperService.exe"));
                    System.Threading.Thread.Sleep(400);
                    Process.Start(Path.Combine(targetDir, "BetterWallpaperGUI.exe"));
                }

                _progress.Value = 100;
                _statusLbl.Text = "Installed successfully!";
                MessageBox.Show("Better Wallpaper is installed! Right-click the tray icon near your clock for the next wallpaper, pause, Open Better Wallpaper, or exit.", "Better Wallpaper Setup", MessageBoxButtons.OK, MessageBoxIcon.Information);
                Close();
            }
            catch (Exception ex)
            {
                _installBtn.Enabled = true;
                _statusLbl.Text = "Installation failed.";
                MessageBox.Show(ex.Message, "Setup Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private static string FindCsc()
        {
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string csc64 = Path.Combine(win, @"Microsoft.NET\Framework64\v4.0.30319\csc.exe");
            if (File.Exists(csc64)) return csc64;
            string csc32 = Path.Combine(win, @"Microsoft.NET\Framework\v4.0.30319\csc.exe");
            if (File.Exists(csc32)) return csc32;
            throw new Exception("Built-in .NET Framework csc.exe was not found on this PC.");
        }

        private static void CompileExe(string csc, string outExe, string iconFile, params string[] csFiles)
        {
            string args = string.Format("/nologo /optimize+ /target:winexe /win32icon:\"{0}\" /out:\"{1}\" /r:System.Web.Extensions.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll \"{2}\"", iconFile, outExe, string.Join("\" \"", csFiles));
            var psi = new ProcessStartInfo(csc, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using (var proc = Process.Start(psi))
            {
                string stdout = proc.StandardOutput.ReadToEnd();
                string stderr = proc.StandardError.ReadToEnd();
                proc.WaitForExit();
                if (proc.ExitCode != 0)
                {
                    throw new Exception("Compilation failed: " + stdout + " " + stderr);
                }
            }
        }

        private static void ExtractResource(string resName, string destPath)
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(resName))
            {
                if (s == null) throw new Exception("Missing embedded resource: " + resName);
                using (var fs = new FileStream(destPath, FileMode.Create, FileAccess.Write))
                {
                    s.CopyTo(fs);
                }
            }
        }

        private static void CreateShortcut(string lnkPath, string targetExe, string workDir, string iconPath, string description)
        {
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            dynamic shell = Activator.CreateInstance(shellType);
            dynamic shortcut = shell.CreateShortcut(lnkPath);
            shortcut.TargetPath = targetExe;
            shortcut.WorkingDirectory = workDir;
            shortcut.IconLocation = iconPath;
            shortcut.Description = description;
            shortcut.Save();
        }

        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new SetupForm());
        }
    }
}
