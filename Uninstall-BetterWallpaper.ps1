# Better Wallpaper Uninstaller
Get-Process -Name "BetterWallpaperService","BetterWallpaperGUI" -ErrorAction SilentlyContinue | Stop-Process -Force
Remove-ItemProperty -Path "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run" -Name "BetterWallpaperService" -ErrorAction SilentlyContinue
Remove-Item (Join-Path ([Environment]::GetFolderPath("Desktop")) "Better Wallpaper.lnk") -ErrorAction SilentlyContinue
Remove-Item (Join-Path ([Environment]::GetFolderPath("Programs")) "Better Wallpaper") -Recurse -Force -ErrorAction SilentlyContinue
$TargetDir = [Environment]::ExpandEnvironmentVariables("%LOCALAPPDATA%\Programs\BetterWallpaper")
Remove-Item $TargetDir -Recurse -Force -ErrorAction SilentlyContinue
Write-Host "Better Wallpaper uninstalled cleanly."
