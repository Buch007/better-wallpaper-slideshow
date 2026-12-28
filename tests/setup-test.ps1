# Clicks through the real setup file: update, uninstall, install elsewhere, uninstall with data.
# Everything goes in a temporary folder and its own registry key. The installed app is not touched.
param([string]$Shots)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$setup = "$root\BetterWallpaper-Setup.exe"
$work = Join-Path ([IO.Path]::GetTempPath()) ("bw setup " + [guid]::NewGuid().ToString("N"))
$reg = "HKCU:\Software\BetterWallpaperSetupTest"
$entry = "$reg\Uninstall\BetterWallpaper"
$data = "$work\BetterWallpaper"
$script:failed = 0
Add-Type -AssemblyName System.Drawing
Add-Type @'
using System;using System.Text;using System.Collections.Generic;using System.Runtime.InteropServices;
public class SetupUi{public delegate bool CB(IntPtr h,IntPtr l);[StructLayout(LayoutKind.Sequential)]public struct R{public int L,T,Rt,B;}
[DllImport("user32.dll")]static extern bool EnumWindows(CB c,IntPtr l);[DllImport("user32.dll")]static extern bool EnumChildWindows(IntPtr p,CB c,IntPtr l);
[DllImport("user32.dll")]static extern bool IsWindowVisible(IntPtr h);[DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern int GetWindowText(IntPtr h,StringBuilder s,int n);
[DllImport("user32.dll")]static extern bool GetWindowRect(IntPtr h,out R r);[DllImport("user32.dll")]static extern bool PrintWindow(IntPtr h,IntPtr dc,uint f);
[DllImport("user32.dll")]public static extern bool PostMessage(IntPtr h,uint m,IntPtr w,IntPtr l);
[DllImport("user32.dll",CharSet=CharSet.Unicode)]public static extern IntPtr SendMessage(IntPtr h,uint m,IntPtr w,string l);
[DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern IntPtr SendMessage(IntPtr h,uint m,IntPtr w,StringBuilder l);
public static string Text(IntPtr h){var s=new StringBuilder(500);SendMessage(h,0xD,(IntPtr)500,s);return s.ToString();}
static string Title(IntPtr h){var s=new StringBuilder(200);GetWindowText(h,s,200);return s.ToString();}
public static IntPtr Top(string t){IntPtr f=IntPtr.Zero;EnumWindows((h,l)=>{if(IsWindowVisible(h)&&Title(h)==t){f=h;return false;}return true;},IntPtr.Zero);return f;}
public static List<IntPtr> Kids(IntPtr p){var r=new List<IntPtr>();EnumChildWindows(p,(h,l)=>{r.Add(h);return true;},IntPtr.Zero);return r;}
public static IntPtr Kid(IntPtr p,string t){foreach(var h in Kids(p))if(Text(h)==t)return h;return IntPtr.Zero;}
public static void Shot(IntPtr h,string file){R r;GetWindowRect(h,out r);using(var b=new System.Drawing.Bitmap(r.Rt-r.L,r.B-r.T)){using(var g=System.Drawing.Graphics.FromImage(b)){var dc=g.GetHdc();PrintWindow(h,dc,2);g.ReleaseHdc(dc);}b.Save(file);}}}
'@ -ReferencedAssemblies System.Drawing

function Test-That([string]$name, [bool]$ok, $detail = "") {
    if ($ok) { Write-Host "PASS $name $detail" } else { $script:failed++; Write-Host "FAIL $name $detail" -ForegroundColor Red }
}
function Wait-For([scriptblock]$until, [int]$seconds = 15) {
    for ($i = 0; $i -lt $seconds * 10; $i++) { if (& $until) { return $true }; Start-Sleep -Milliseconds 100 }
    return $false
}
function Get-Window([string]$title) {
    if (-not (Wait-For { [SetupUi]::Top($title) -ne [IntPtr]::Zero })) { throw "The '$title' window did not open." }
    Start-Sleep -Milliseconds 400; [SetupUi]::Top($title)
}
function Push($window, [string]$text) {
    $b = [SetupUi]::Kid($window, $text); if ($b -eq [IntPtr]::Zero) { throw "No '$text' button." }
    [SetupUi]::PostMessage($b, 0xF5, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null; Start-Sleep -Milliseconds 200
}
function Open-Uninstall {
    $command = (Get-ItemProperty $entry).UninstallString
    if ($command -notmatch '^"([^"]+)" (.*)$') { throw "Bad uninstall command: $command" }
    Start-Process $Matches[1] -ArgumentList $Matches[2]
    Get-Window "Uninstall Better Wallpaper"
}
function Get-Live {
    $run = (Get-ItemProperty "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run" -ErrorAction SilentlyContinue).BetterWallpaperService
    $files = Get-ChildItem "$env:LOCALAPPDATA\Programs\BetterWallpaper" -ErrorAction SilentlyContinue | Get-FileHash | ForEach-Object { $_.Hash }
    "$run|$((Get-Process BetterWallpaperService, BetterWallpaperGUI -ErrorAction SilentlyContinue | Where-Object { $_.Path -notlike "$work*" } | Sort-Object Id | ForEach-Object { $_.Id }) -join ',')|$($files -join ',')"
}

if ([SetupUi]::Top("Better Wallpaper Setup") -ne [IntPtr]::Zero) { throw "Close the open setup window first." }
$live = Get-Live
$app = "$work\Programs\BetterWallpaper"
New-Item -ItemType Directory $app, $data, "$work\Desktop", "$work\Start Menu" | Out-Null
New-Item "$reg\Run" -Force | Out-Null
$old = $null
try {
    Write-Host "-- Update from the previous version"
    $a = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($setup)).GetManifestResourceStream("BetterWallpaperService.exe")
    $f = [IO.File]::Create("$app\BetterWallpaperService.exe"); $a.CopyTo($f); $f.Close()
    "old" | Set-Content "$app\Uninstall-BetterWallpaper.ps1"; "old" | Set-Content "$app\tray-icon.ico"; "mine" | Set-Content "$app\notes.txt"
    "progress" | Set-Content "$data\cycle-state.json"
    New-ItemProperty "$reg\Run" -Name BetterWallpaperService -Value "x" | Out-Null
    New-Item -ItemType Directory "$work\running" | Out-Null
    $old = Start-Process "$app\BetterWallpaperService.exe" -ArgumentList "--test-data `"$work\running`"" -PassThru; Start-Sleep 2
    Start-Process $setup -ArgumentList "--test-root `"$work`""
    $w = Get-Window "Better Wallpaper Setup"
    if ($Shots) { [SetupUi]::Shot($w, "$Shots\setup-update.png") }
    Test-That "running app is there first" (-not $old.HasExited)
    Push $w "Update"
    Test-That "setup finishes" (Wait-For { [SetupUi]::Top("Better Wallpaper Setup") -eq [IntPtr]::Zero })
    Test-That "running app was stopped" $old.HasExited
    Test-That "app files are in place" (@("BetterWallpaperGUI.exe", "BetterWallpaperService.exe", "Uninstall.exe", "app-icon.ico", "config.json" | Where-Object { -not (Test-Path "$app\$_") }).Count -eq 0)
    Test-That "old leftovers are gone" (-not (Test-Path "$app\Uninstall-BetterWallpaper.ps1") -and -not (Test-Path "$app\tray-icon.ico"))
    Test-That "deleted desktop shortcut stays deleted" (-not (Test-Path "$work\Desktop\Better Wallpaper.lnk"))
    $link = (New-Object -ComObject WScript.Shell).CreateShortcut("$work\Start Menu\Better Wallpaper\Better Wallpaper.lnk")
    Test-That "start menu shortcut" ($link.TargetPath -eq "$app\BetterWallpaperGUI.exe")
    $e = Get-ItemProperty $entry
    Test-That "listed in Windows apps" ($e.DisplayName -eq "Better Wallpaper" -and $e.InstallLocation -eq $app) "$($e.DisplayVersion), $($e.EstimatedSize) KB"

    Write-Host "-- Uninstall, keep settings"
    $w = Open-Uninstall
    if ($Shots) { [SetupUi]::Shot($w, "$Shots\setup-remove.png") }
    Push $w "Cancel"
    Test-That "cancel removes nothing" ((Wait-For { [SetupUi]::Top("Uninstall Better Wallpaper") -eq [IntPtr]::Zero }) -and (Test-Path "$app\BetterWallpaperGUI.exe") -and (Test-Path $entry))
    Push (Open-Uninstall) "Remove"
    Test-That "uninstall finishes" (Wait-For { [SetupUi]::Top("Uninstall Better Wallpaper") -eq [IntPtr]::Zero })
    Test-That "only the app's files are removed" ((Get-ChildItem $app).Name -join "," -eq "notes.txt") ((Get-ChildItem $app).Name -join ",")
    Test-That "progress kept" ((Get-Content "$data\cycle-state.json") -eq "progress")
    Test-That "entry, startup and shortcut are gone" (-not (Test-Path $entry) -and -not (Get-ItemProperty "$reg\Run").BetterWallpaperService -and -not (Test-Path "$work\Start Menu\Better Wallpaper"))

    Write-Host "-- Install in another folder, then move it"
    Start-Process $setup -ArgumentList "--test-root `"$work`""
    $w = Get-Window "Better Wallpaper Setup"
    if ($Shots) { [SetupUi]::Shot($w, "$Shots\setup-install.png") }
    [SetupUi]::SendMessage([SetupUi]::Kid($w, $app), 0xC, [IntPtr]::Zero, "$work\My Apps\BW") | Out-Null
    Push $w "Install"
    Test-That "installed there" ((Wait-For { [SetupUi]::Top("Better Wallpaper Setup") -eq [IntPtr]::Zero }) -and (Test-Path "$work\My Apps\BW\BetterWallpaperGUI.exe") -and (Test-Path "$work\Desktop\Better Wallpaper.lnk"))
    Start-Process $setup -ArgumentList "--test-root `"$work`""
    $w = Get-Window "Better Wallpaper Setup"
    $box = [SetupUi]::Kid($w, "$work\My Apps\BW")
    Test-That "next setup finds that folder" ($box -ne [IntPtr]::Zero)
    [SetupUi]::SendMessage($box, 0xC, [IntPtr]::Zero, "$work\Moved") | Out-Null
    Push $w "Update"
    Test-That "moving leaves no second copy" ((Wait-For { [SetupUi]::Top("Better Wallpaper Setup") -eq [IntPtr]::Zero }) -and (Test-Path "$work\Moved\BetterWallpaperGUI.exe") -and -not (Test-Path "$work\My Apps\BW"))

    Write-Host "-- Uninstall with settings"
    $w = Open-Uninstall
    Push $w "Also delete my settings and progress"
    Push $w "Remove"
    Test-That "everything is gone" ((Wait-For { [SetupUi]::Top("Uninstall Better Wallpaper") -eq [IntPtr]::Zero }) -and -not (Test-Path "$work\Moved") -and -not (Test-Path $data) -and -not (Test-Path $entry) -and -not (Test-Path "$work\Desktop\Better Wallpaper.lnk"))
    Test-That "no temporary copy left" (Wait-For { @(Get-ChildItem ([IO.Path]::GetTempPath()) -Filter "BetterWallpaperUninstall-*").Count -eq 0 })
    Test-That "the installed app was not touched" ((Get-Live) -eq $live)
}
finally {
    if ($old -and -not $old.HasExited) { $old.Kill() }
    foreach ($t in "Better Wallpaper Setup", "Uninstall Better Wallpaper") { $h = [SetupUi]::Top($t); if ($h -ne [IntPtr]::Zero) { [SetupUi]::PostMessage($h, 0x10, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null } }
    Start-Sleep -Milliseconds 500
    Remove-Item $reg -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
if ($script:failed) { Write-Host "$script:failed failed" -ForegroundColor Red; exit 1 }
Write-Host "All passed"
exit 0
