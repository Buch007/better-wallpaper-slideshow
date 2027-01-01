# Builds BetterWallpaper-Setup.exe with the C# compiler included in Windows. It installs nothing.
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$src = "$root\src"
$icon = "$root\assets\app-icon.ico"
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { $csc = "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\csc.exe" }
$temp = Join-Path ([IO.Path]::GetTempPath()) ("bw-build-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory $temp | Out-Null

function Build([string]$out, [string[]]$more) {
    & $csc /nologo /optimize+ /target:winexe "/win32icon:$icon" "/out:$out" /r:System.Web.Extensions.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll $more
    if ($LASTEXITCODE -ne 0) { throw "$(Split-Path -Leaf $out) did not compile." }
}

try {
    Build "$temp\BetterWallpaperGUI.exe" "$src\BetterWallpaperGUI.cs", "$src\SafeStorage.cs", "$src\MoonArt.cs"
    Build "$temp\BetterWallpaperService.exe" "$src\BetterWallpaperService.cs", "$src\CycleEngine.cs", "$src\DailyPhoto.cs", "$src\SafeStorage.cs", "$src\MoonArt.cs"
    Build "$root\BetterWallpaper-Setup.exe" /r:Microsoft.CSharp.dll, "$src\Setup.cs", "$src\MoonArt.cs",
        "/resource:$temp\BetterWallpaperGUI.exe,BetterWallpaperGUI.exe",
        "/resource:$temp\BetterWallpaperService.exe,BetterWallpaperService.exe",
        "/resource:$icon,app-icon.ico",
        "/resource:$root\assets\buch-icon.png,buch-icon.png",
        "/resource:$root\config.json,config.json"
    Write-Host "Built $root\BetterWallpaper-Setup.exe"
}
finally { Remove-Item $temp -Recurse -Force }
