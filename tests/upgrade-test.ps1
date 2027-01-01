# Runs the new background app on COPIES of your settings, and on a small made-up library.
# It never changes the desktop, the installed app or its data. Takes about 30 seconds.
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$live = "$env:LOCALAPPDATA\BetterWallpaper"
$work = Join-Path ([IO.Path]::GetTempPath()) ("bw-upgrade-" + [guid]::NewGuid().ToString("N"))
$url = "http://127.0.0.1:47822"
$script:failed = 0
$script:proc = $null
New-Item -ItemType Directory "$work\app", "$work\copy", "$work\lib\one", "$work\lib\two", "$work\small" | Out-Null

function Test-That([string]$name, [bool]$ok, $detail = "") {
    if ($ok) { Write-Host "PASS $name $detail" } else { $script:failed++; Write-Host "FAIL $name $detail" -ForegroundColor Red }
}
function Start-App([string]$data) {
    Remove-Item "$data\ipc-key.txt" -ErrorAction SilentlyContinue
    $script:proc = Start-Process "$work\app\BetterWallpaperService.exe" -ArgumentList "--test-data `"$data`"" -PassThru
    $script:data = $data
    for ($i = 0; $i -lt 150; $i++) {
        Start-Sleep -Milliseconds 200
        try { return Send-App "/status" } catch { }
        if ($script:proc.HasExited) { throw "The background app closed." }
    }
    throw "The background app did not answer."
}
function Stop-App { if ($script:proc -and -not $script:proc.HasExited) { $script:proc.Kill(); $script:proc.WaitForExit() } }
function Send-App([string]$command) {
    $key = [IO.File]::ReadAllText("$script:data\ipc-key.txt")
    Invoke-RestMethod "$url$command" -Headers @{ "X-BW-Key" = $key } -TimeoutSec 60
}
function Get-Code([string]$command, $headers) {
    try { (Invoke-WebRequest "$url$command" -Headers $headers -UseBasicParsing -TimeoutSec 20).StatusCode }
    catch { [int]$_.Exception.Response.StatusCode }
}
function Read-Json([string]$path) { [IO.File]::ReadAllText($path) | ConvertFrom-Json }
function New-Picture([string]$path, [int]$n) {
    $b = New-Object Drawing.Bitmap 40, 30
    $b.SetPixel($n % 40, [math]::Floor($n / 40) % 30, [Drawing.Color]::Red)
    $b.Save($path, [Drawing.Imaging.ImageFormat]::Png); $b.Dispose()
}

try {
    Add-Type -AssemblyName System.Drawing
    $csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    & $csc /nologo /target:winexe "/out:$work\app\BetterWallpaperService.exe" /r:System.Web.Extensions.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll "$root\src\BetterWallpaperService.cs" "$root\src\CycleEngine.cs" "$root\src\DailyPhoto.cs" "$root\src\SafeStorage.cs" "$root\src\MoonArt.cs"
    if ($LASTEXITCODE -ne 0) { throw "Did not compile." }

    if (Test-Path "$live\cycle-state.json") {
        Write-Host "`n-- Upgrade on a copy of your settings"
        # Once the installed app has been upgraded, its files from before that are in the backup folder.
        $from = if (Test-Path "$live\backup-before-30-day\cycle-state.json") { "$live\backup-before-30-day" } else { $live }
        Copy-Item "$from\config.json", "$from\cycle-state.json" "$work\copy"
        $old = Read-Json "$work\copy\cycle-state.json"
        $s = Start-App "$work\copy"
        $new = Read-Json "$work\copy\cycle-state.json"
        Test-That "shown images carried over" ($s.shownCount -ge $old.shownPaths.Count - 3 -and $s.shownCount -le $old.shownPaths.Count) "$($old.shownPaths.Count) before, $($s.shownCount) after"
        $all = @($new.queue) + @($new.shownPaths) + @($new.pinned) | Sort-Object -Unique
        Test-That "every image is accounted for" ($all.Count -eq $s.totalCount) "$($all.Count) of $($s.totalCount)"
        Test-That "same wallpaper stays up" ($s.currentWallpaper -eq $old.currentWallpaperPath)
        Test-That "interval is about 25 minutes" ($s.intervalSeconds -ge 1320 -and $s.intervalSeconds -le 1680) "$([math]::Round($s.intervalSeconds / 60, 1)) min, $($s.daysLeft) days left"
        Test-That "nothing reported as a problem" (@($s.problems).Count -eq 0) ($s.problems -join "; ")
        Test-That "old files backed up" ((Test-Path "$work\copy\backup-before-30-day\config.json") -and (Test-Path "$work\copy\backup-before-30-day\cycle-state.json"))
        $seen = @(); $failedBefore = $s.totalCount
        for ($i = 0; $i -lt 10; $i++) { $seen += (Send-App "/next").currentWallpaper }
        $s = Send-App "/status"
        Test-That "next works on real images" (@($seen | Sort-Object -Unique).Count -ge 9 -and $s.totalCount -eq $failedBefore)
        Stop-App
        $again = Start-App "$work\copy"
        Test-That "progress survives a forced stop" ($again.shownCount -eq $s.shownCount -and $again.currentWallpaper -eq $s.currentWallpaper)
        Stop-App
    }

    if (Test-Path "$live\backup-before-30-day\cycle-state.json") {
        Write-Host "`n-- Your current settings, already upgraded"
        New-Item -ItemType Directory "$work\now" | Out-Null
        Copy-Item "$live\config.json", "$live\cycle-state.json" "$work\now"
        $old = Read-Json "$work\now\cycle-state.json"
        $s = Start-App "$work\now"
        Test-That "current progress is kept exactly" ($s.shownCount -eq $old.shownPaths.Count -and $s.cycleNumber -eq $old.cycleNumber -and $s.currentWallpaper -eq $old.currentWallpaperPath) "$($old.shownPaths.Count) before, $($s.shownCount) after"
        Test-That "no second upgrade" (-not (Test-Path "$work\now\backup-before-30-day") -and @($s.problems).Count -eq 0) ($s.problems -join "; ")
        Stop-App
    }

    Write-Host "`n-- Small made-up library"
    1..12 | ForEach-Object { New-Picture "$work\lib\one\a$_.png" $_; New-Picture "$work\lib\two\b$_.png" (100 + $_) }
    $folders = "one", "two" | ForEach-Object { @{ name = $_; path = "$work\lib\$_"; enabled = $true; watchForChanges = $true; includeSubfolders = $true } }
    @{ timingMode = "days"; targetDays = 30; intervalSeconds = 1800; favoriteBoostMultiplier = 3; autoScanNewFiles = $true; avoidConsecutiveDuplicates = $true; folders = $folders; favorites = @("a1.png") } |
        ConvertTo-Json -Depth 5 | Set-Content "$work\small\config.json" -Encoding UTF8
    $s = Start-App "$work\small"
    Test-That "library found" ($s.totalCount -eq 24) $s.totalCount

    $key = [IO.File]::ReadAllText("$work\small\ipc-key.txt")
    Test-That "no key is refused" ((Get-Code "/next" @{}) -eq 403)
    Test-That "wrong key is refused" ((Get-Code "/next" @{ "X-BW-Key" = "x" }) -eq 403)
    Test-That "web page is refused" ((Get-Code "/next" @{ "X-BW-Key" = $key; "Origin" = "https://example.com" }) -eq 403)
    Test-That "refused commands did nothing" ((Send-App "/status").currentWallpaper -eq $s.currentWallpaper)
    $r = Send-App ("/set-active?path=" + [uri]::EscapeDataString("$env:WINDIR\Web\Wallpaper\Windows\img0.jpg"))
    Test-That "image outside the library is refused" ($r.currentWallpaper -eq $s.currentWallpaper)

    $p = "$work\lib\two\b5.png"
    $r = Send-App ("/pin-next?path=" + [uri]::EscapeDataString($p))
    Test-That "play next" ($r.nextWallpaper -eq $p -and (Send-App "/next").currentWallpaper -eq $p)
    $before = (Send-App "/status").queueRemaining
    $r = Send-App ("/favorite?path=" + [uri]::EscapeDataString("$work\lib\one\a2.png"))
    Test-That "favorite adds turns" ($r.queueRemaining -eq $before + 2 -and $r.favoritesCount -eq 2)

    # Many files at once, one identical copy and one broken image.
    13..60 | ForEach-Object { New-Picture "$work\lib\one\a$_.png" $_ }
    Copy-Item "$work\lib\two\b7.png" "$work\lib\one\copy of b7.png"
    Set-Content "$work\lib\one\broken.png" "not an image"
    $stamp = (Get-Item "$work\small\cycle-state.json").LastWriteTimeUtc
    Start-Sleep 5
    $s = Send-App "/status"
    Test-That "new files found, copy counted once" ($s.totalCount -eq 73) $s.totalCount
    Send-App ("/pin-next?path=" + [uri]::EscapeDataString("$work\lib\one\broken.png")) | Out-Null
    $s = Send-App "/next"
    Test-That "broken image skipped and reported" ($s.currentWallpaper -notlike "*broken*" -and ($s.problems -join "") -like "*broken.png*" -and $s.totalCount -eq 72)

    # Disconnect one folder, keep going, then bring it back without asking for a scan.
    $shown = $s.shownCount
    Rename-Item "$work\lib\two" "two-away"
    $s = Send-App "/scan"
    Test-That "missing folder reported" (($s.problems -join "") -like "*not available*") ($s.problems -join "; ")
    1..3 | ForEach-Object { $s = Send-App "/next" }
    Rename-Item "$work\lib\two-away" "two"
    for ($i = 0; $i -lt 30 -and ($s.problems -join "") -like "*not available*"; $i++) { Start-Sleep 1; $s = Send-App "/status" }
    Test-That "folder returns by itself with its progress" ($s.shownCount -ge $shown + 2 -and $s.cycleNumber -eq 1) "$shown before, $($s.shownCount) after"

    # Play everything that is left.
    for ($i = 0; $i -lt 200 -and $s.queueRemaining -gt 0; $i++) { $s = Send-App "/next" }
    Test-That "whole library shown in cycle 1" ($s.cycleNumber -eq 1 -and $s.shownCount -eq $s.totalCount) "$($s.shownCount) of $($s.totalCount)"
    Test-That "next cycle starts" ((Send-App "/next").cycleNumber -eq 2)

    # Change timing the way the main window does.
    $c = Read-Json "$work\small\config.json"; $c.timingMode = "fixed"; $c.intervalSeconds = 900
    [IO.File]::WriteAllText("$work\small\config.json", ($c | ConvertTo-Json -Depth 5))
    $s = Send-App "/reload"
    Test-That "fixed interval" ($s.intervalSeconds -eq 900 -and $s.timingMode -eq "fixed")
    $profile1 = Send-App "/export-profile"
    Test-That "profile export" ($profile1.settings.timingMode -eq "fixed" -and @($profile1.favorites).Count -eq 2)

    # A renamed favorite stays a favorite. Another image that takes its old name does not become one.
    $s = Send-App ("/set-active?path=" + [uri]::EscapeDataString("$work\lib\one\a2.png"))
    Rename-Item "$work\lib\one\a2.png" "kept.png"
    New-Picture "$work\lib\one\a2.png" 500
    New-Picture "$work\lib\two\a1.png" 501
    $r = Send-App "/scan"
    $favorites = @((Send-App "/library?filter=favorites&limit=50").items | ForEach-Object { $_.path.Substring("$work\lib\".Length) } | Sort-Object)
    Test-That "favorites follow the image, not the name" (($favorites -join ", ") -eq "one\a1.png, one\kept.png") ($favorites -join ", ")
    Test-That "renamed image keeps its progress" ($r.shownCount -eq $s.shownCount -and $r.currentWallpaper -eq "$work\lib\one\kept.png") "$($s.shownCount) before, $($r.shownCount) after"

    $s = Send-App "/next"
    Stop-App
    [IO.File]::WriteAllText("$work\small\cycle-state.json", '{"cycleNumber":2,"queue":["C:')
    [IO.File]::WriteAllBytes("$work\small\config.json", (New-Object byte[] 400))
    $r = Start-App "$work\small"
    Test-That "damaged files restored from backup" ($r.cycleNumber -eq 2 -and $r.totalCount -ge 72 -and @($r.problems | Where-Object { $_ -like "*last good copy*" }).Count -eq 2) ($r.problems -join "; ")
}
finally {
    Stop-App
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
if ($script:failed) { Write-Host "$script:failed failed" -ForegroundColor Red; exit 1 }
Write-Host "All passed"
