# Better Wallpaper Setup Builder & Installer
param([switch]$NoLaunch)
$ErrorActionPreference = "Stop"
$SourceDir = Split-Path -Parent $MyInvocation.MyCommand.Path

$CscPath = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $CscPath)) {
    $CscPath = "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\csc.exe"
}
if (-not (Test-Path $CscPath)) {
    throw "Could not find Windows built-in .NET C# compiler (csc.exe)."
}

$SetupExe = Join-Path $SourceDir "BetterWallpaper-Setup.exe"
Write-Host "Building standalone BetterWallpaper-Setup.exe..." -ForegroundColor Cyan

& $CscPath /nologo /optimize+ /target:winexe `
    "/win32icon:$SourceDir\assets\app-icon.ico" `
    "/out:$SetupExe" `
    "/resource:$SourceDir\src\BetterWallpaperService.cs,BW.Service.cs" `
    "/resource:$SourceDir\src\BetterWallpaperGUI.cs,BW.GUI.cs" `
    "/resource:$SourceDir\src\CycleEngine.cs,BW.Engine.cs" `
    "/resource:$SourceDir\src\SafeStorage.cs,BW.Storage.cs" `
    "/resource:$SourceDir\src\MoonArt.cs,BW.Art.cs" `
    "/resource:$SourceDir\assets\app-icon.ico,BW.app.ico" `
    "/resource:$SourceDir\assets\tray-icon.ico,BW.tray.ico" `
    "/resource:$SourceDir\assets\buch-icon.png,BW.buch.png" `
    "/resource:$SourceDir\config.json,BW.config.json" `
    "/resource:$SourceDir\Uninstall-BetterWallpaper.ps1,BW.uninstall.ps1" `
    /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:Microsoft.CSharp.dll `
    "$SourceDir\src\SetupWizard.cs"

if ($LASTEXITCODE -ne 0) {
    throw "Failed to build BetterWallpaper-Setup.exe"
}

Write-Host "Created standalone installer: $SetupExe" -ForegroundColor Green
if (-not $NoLaunch) { Start-Process $SetupExe }
