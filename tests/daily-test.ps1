# Tests the Bing photo of the day with a stand-in for Bing and a small made-up library.
# It never changes the desktop, the installed app or its data. Takes about a minute.
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
. "$PSScriptRoot\fake-bing.ps1"
$work = Join-Path ([IO.Path]::GetTempPath()) ("bw-daily-" + [guid]::NewGuid().ToString("N"))
$data = "$work\data"; $cache = "$data\daily-photo"; $saved = "$data\saved-photos"
$script:failed = 0; $script:proc = $null
New-Item -ItemType Directory "$work\app", $data, "$work\lib" | Out-Null

function Test-That([string]$name, [bool]$ok, $detail = "") {
    if ($ok) { Write-Host "PASS $name $detail" } else { $script:failed++; Write-Host "FAIL $name $detail" -ForegroundColor Red }
}
function Send-App([string]$command) {
    Invoke-RestMethod "http://127.0.0.1:47822$command" -Headers @{ "X-BW-Key" = [IO.File]::ReadAllText("$data\ipc-key.txt") } -TimeoutSec 30
}
function Start-App {
    Remove-Item "$data\ipc-key.txt" -ErrorAction SilentlyContinue
    $script:proc = Start-Process "$work\app\BetterWallpaperService.exe" -ArgumentList "--test-data `"$data`"" -PassThru
    for ($i = 0; $i -lt 100; $i++) { Start-Sleep -Milliseconds 100; try { return Send-App "/status" } catch { } }
    throw "The background app did not answer."
}
function Stop-App { if ($script:proc -and -not $script:proc.HasExited) { $script:proc.Kill(); $script:proc.WaitForExit() } }
function Set-Options([hashtable]$change) {
    $c = [IO.File]::ReadAllText("$data\config.json") | ConvertFrom-Json
    foreach ($k in $change.Keys) { $c | Add-Member $k $change[$k] -Force }
    [IO.File]::WriteAllText("$data\config.json", ($c | ConvertTo-Json -Depth 5))
    Send-App "/reload"
}
function Wait-For([scriptblock]$until, [int]$seconds = 8) {
    for ($i = 0; $i -lt $seconds * 5; $i++) { $script:s = Send-App "/status"; if (& $until) { return $true }; Start-Sleep -Milliseconds 200 }
    return $false
}
function Get-Names([string]$dir) { @(Get-ChildItem $dir -File -ErrorAction SilentlyContinue | ForEach-Object { $_.Name }) }
function Set-Photo([string]$id, [string]$title) { $bing.Id = $id; $bing.Title = $title }

$bing = New-Object FakeBing
try {
    $csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    & $csc /nologo /target:winexe "/out:$work\app\BetterWallpaperService.exe" /r:System.Web.Extensions.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll (Get-ChildItem "$root\src\*.cs" -Exclude BetterWallpaperGUI.cs, Setup.cs).FullName
    if ($LASTEXITCODE -ne 0) { throw "Did not compile." }
    1..12 | ForEach-Object { $b = New-Object Drawing.Bitmap 40, 30; $b.SetPixel($_, 5, [Drawing.Color]::Red); $b.Save("$work\lib\own$_.png"); $b.Dispose() }
    @{ timingMode = "fixed"; intervalSeconds = 600; favoriteBoostMultiplier = 3; autoScanNewFiles = $true; avoidConsecutiveDuplicates = $true; favorites = @()
       folders = @(@{ name = "lib"; path = "$work\lib"; enabled = $true; watchForChanges = $true; includeSubfolders = $true }) } |
        ConvertTo-Json -Depth 5 | Set-Content "$data\config.json" -Encoding UTF8
    [IO.File]::WriteAllText("$data\daily-feed.txt", [FakeBing]::Url)

    Write-Host "-- Off"
    $own = (Start-App).currentWallpaper
    Start-Sleep 3
    Test-That "off at first, and Bing is not contacted" (-not (Send-App "/status").daily.enabled -and $bing.Count -eq 0)

    Write-Host "-- First each day"
    $before = Send-App "/status"
    Set-Options @{ dailyPhoto = $true } | Out-Null
    Test-That "the photo goes up" (Wait-For { $s.daily.showing -and $s.currentWallpaper -like "$cache\*" }) $s.currentWallpaper
    Test-That "in the largest size" ($bing.Last -eq "/th?id=OHR.One_EN-US1_UHD.jpg") $bing.Last
    Test-That "with its details" ($s.daily.title -eq "First photo" -and $s.daily.place -eq "A hill, Somewhere" -and $s.daily.credit -eq "Some One/Agency")
    Test-That "your own progress does not move" ($s.shownCount -eq $before.shownCount -and $s.queueRemaining -eq $before.queueRemaining -and $s.totalCount -eq 12)
    $r = Send-App "/next"
    Test-That "next goes on with your images" ($r.currentWallpaper -like "$work\lib\*" -and -not $r.daily.showing -and $r.shownCount -eq $before.shownCount + 1)
    $mine = $r.currentWallpaper
    Send-App "/daily-show" | Out-Null
    Test-That "it can be shown again" (Wait-For { $s.daily.showing })
    $r = Send-App "/prev"
    Test-That "previous goes back to your image" ($r.currentWallpaper -eq $mine -and $r.shownCount -eq $before.shownCount + 1)
    Set-Options @{ intervalSeconds = 5 } | Out-Null
    Send-App "/daily-show" | Out-Null
    Test-That "it stays for one turn" ((Wait-For { $s.daily.showing }) -and (Wait-For { -not $s.daily.showing -and $s.currentWallpaper -like "$work\lib\*" } 10))

    Write-Host "-- All day"
    Set-Options @{ dailyPhotoMode = "day" } | Out-Null
    Test-That "choosing it puts the photo back up" (Wait-For { $s.daily.showing -and $s.daily.allDay })
    $n = $s.shownCount; Start-Sleep 8; $s = Send-App "/status"
    Test-That "the slideshow waits" ($s.daily.showing -and $s.shownCount -eq $n)
    Stop-App; $s = Start-App
    Test-That "it is still up after a restart" ($s.daily.showing -and $s.currentWallpaper -like "$cache\*")

    Write-Host "-- A new day"
    $old = Get-Names $cache
    Set-Photo "OHR.Two_EN-US2" "Second: photo?"
    Send-App "/daily-show" | Out-Null
    Test-That "the new photo replaces it" (Wait-For { $s.daily.title -eq "Second: photo?" -and $s.daily.showing })
    Start-Sleep 1
    Test-That "the old one is deleted and nothing is kept" ((Get-Names $cache).Count -eq 1 -and (Get-Names $cache)[0] -ne $old[0] -and (Get-Names $saved).Count -eq 0)
    $r = Send-App "/daily-save"
    Test-That "save keeps a copy" ($r.daily.saved -and ((Get-Names $saved) -join ",") -eq "2020-01-02 Second photo.jpg") ((Get-Names $saved) -join ",")
    Set-Options @{ dailyPhotoKeep = $true } | Out-Null
    Set-Photo "OHR.Three_EN-US3" "Third photo"
    Send-App "/daily-show" | Out-Null
    Test-That "keep saves each new photo" ((Wait-For { $s.daily.title -eq "Third photo" }) -and $s.daily.saved -and (Get-Names $saved).Count -eq 2)
    $bing.NoUhd = $true; Set-Photo "OHR.Four_EN-US4" "Fourth photo"
    Send-App "/daily-show" | Out-Null
    Test-That "a smaller size is used when there is no larger one" ((Wait-For { $s.daily.title -eq "Fourth photo" }) -and $bing.Last -like "*_1920x1080.jpg")
    $bing.NoUhd = $false

    Write-Host "-- When something is wrong"
    $expect = @{ Fail = "*(500)*"; UrlBase = "*not an image*" }
    foreach ($case in "Fail", "UrlBase") {
        Set-Photo "OHR.Bad_EN-US$case" "Bad photo"
        if ($case -eq "UrlBase") { $bing.UrlBase = "//example.com/x" } else { $bing.$case = $true }
        $count = $bing.Count; $last = $s.daily.problem
        Send-App "/daily-show" | Out-Null
        Test-That "$case keeps the photo that is up" ((Wait-For { $bing.Count -gt $count -and $s.daily.problem -like $expect[$case] -and $s.daily.problem -ne $last }) -and $s.daily.title -eq "Fourth photo" -and $s.daily.showing -and (Get-Names $cache).Count -eq 1) $s.daily.problem
        if ($case -eq "UrlBase") { $bing.UrlBase = $null } else { $bing.$case = $false }
    }
    Set-Photo "OHR.Five_EN-US5" "Fifth photo"
    Send-App "/pause" | Out-Null; $count = $bing.Count; Start-Sleep 2
    Test-That "nothing is fetched while paused" ($bing.Count -eq $count)
    Send-App "/pause" | Out-Null
    Send-App "/daily-show" | Out-Null
    Test-That "it recovers by itself" ((Wait-For { $s.daily.title -eq "Fifth photo" }) -and -not $s.daily.problem)

    Write-Host "-- Switched off again"
    $kept = (Get-Names $saved).Count
    Set-Options @{ dailyPhoto = $false; intervalSeconds = 600 } | Out-Null
    $s = Send-App "/status"; $count = $bing.Count; Start-Sleep 2
    Test-That "your image is back" ($s.currentWallpaper -like "$work\lib\*" -and -not $s.daily.showing)
    Test-That "the cached photo is gone, kept ones stay" ((Get-Names $cache).Count -eq 0 -and (Get-Names $saved).Count -eq $kept -and $kept -ge 3)
    Test-That "Bing is not contacted any more" ($bing.Count -eq $count)
    Test-That "no problems reported" (@($s.problems).Count -eq 0) ($s.problems -join "; ")
}
finally {
    Stop-App; $bing.Stop()
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
if ($script:failed) { Write-Host "$script:failed failed" -ForegroundColor Red; exit 1 }
Write-Host "All passed"
