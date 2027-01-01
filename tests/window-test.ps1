# Opens the main window off screen on a small made-up library and presses its controls.
# It never changes the desktop, the installed app or its data. Takes about 30 seconds.
$ErrorActionPreference = "Stop"
. "$PSScriptRoot\fake-bing.ps1"
$root = Split-Path -Parent $PSScriptRoot
$work = Join-Path ([IO.Path]::GetTempPath()) ("bw-window-" + [guid]::NewGuid().ToString("N"))
$script:failed = 0
New-Item -ItemType Directory "$work\app", "$work\data", "$work\lib\one", "$work\lib\two" | Out-Null
Add-Type -AssemblyName System.Windows.Forms, System.Drawing, System.Web.Extensions
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$refs = "/r:System.Web.Extensions.dll", "/r:System.Drawing.dll", "/r:System.Windows.Forms.dll"
$flags = [Reflection.BindingFlags]"NonPublic,Public,Instance"

function Test-That([string]$name, [bool]$ok, $detail = "") {
    if ($ok) { Write-Host "PASS $name $detail" } else { $script:failed++; Write-Host "FAIL $name $detail" -ForegroundColor Red }
}
function Get-Part([string]$name) { , $script:type.GetField($name, $flags).GetValue($script:form) }
function Wait-For([scriptblock]$until, [int]$ms = 5000) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    do { [Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 20; if (& $until) { return $true } } while ($sw.ElapsedMilliseconds -lt $ms)
    return $false
}
function Push($control) { $control.GetType().GetMethod("OnClick", $flags).Invoke($control, @([EventArgs]::Empty)) | Out-Null }
function Show-View([string]$name) { $script:type.GetMethod("ShowView", $flags).Invoke($script:form, @($name)) | Out-Null }
function Get-Status { (Get-Part "_status") }
function Read-State { [IO.File]::ReadAllText("$work\data\cycle-state.json") | ConvertFrom-Json }
function Read-Config { [IO.File]::ReadAllText("$work\data\config.json") | ConvertFrom-Json }

$proc = $null
$bing = New-Object FakeBing
try {
    [IO.File]::WriteAllText("$work\data\daily-feed.txt", [FakeBing]::Url)
    & $csc /nologo /target:winexe "/out:$work\app\BetterWallpaperService.exe" $refs "$root\src\BetterWallpaperService.cs" "$root\src\CycleEngine.cs" "$root\src\DailyPhoto.cs" "$root\src\SafeStorage.cs" "$root\src\MoonArt.cs"
    if ($LASTEXITCODE -ne 0) { throw "The background app did not compile." }
    & $csc /nologo /target:winexe "/out:$work\app\BetterWallpaperGUI.exe" $refs "$root\src\BetterWallpaperGUI.cs" "$root\src\MoonArt.cs" "$root\src\SafeStorage.cs"
    if ($LASTEXITCODE -ne 0) { throw "The window did not compile." }

    1..20 | ForEach-Object {
        $b = New-Object Drawing.Bitmap 160, 90; $g = [Drawing.Graphics]::FromImage($b)
        $g.Clear([Drawing.Color]::FromArgb(($_ * 37) % 256, ($_ * 91) % 256, ($_ * 53) % 256)); $g.Dispose()
        $b.Save("$work\lib\$(('one', 'two')[$_ % 2])\pic$_.png"); $b.Dispose()
    }
    $folders = @("one", "two" | ForEach-Object { @{ name = $_; path = "$work\lib\$_"; enabled = $true; watchForChanges = $true; includeSubfolders = $true } })
    @{ timingMode = "days"; targetDays = 30; intervalSeconds = 1800; favoriteBoostMultiplier = 3; fitMode = "fill"; startOnBoot = $true; autoScanNewFiles = $true; avoidConsecutiveDuplicates = $true; folders = $folders; favorites = @() } |
        ConvertTo-Json -Depth 5 | Set-Content "$work\data\config.json" -Encoding UTF8
    $proc = Start-Process "$work\app\BetterWallpaperService.exe" -ArgumentList "--test-data `"$work\data`"" -PassThru
    Start-Sleep 2

    $script:type = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes("$work\app\BetterWallpaperGUI.exe")).GetType("BetterWallpaperGUI.MainForm")
    $script:form = [Activator]::CreateInstance($script:type, @([string]"$work\data"))
    $form.StartPosition = "Manual"; $form.Location = New-Object Drawing.Point -6000, 0; $form.ShowInTaskbar = $false; $form.Show()

    Write-Host "-- Now"
    Test-That "shows progress" (Wait-For { (Get-Part "_count").Text -eq "1 of 20" }) (Get-Part "_count").Text
    $first = (Get-Status)["currentWallpaper"]
    $queued = (Get-Part "_nextViews")[2].PicturePath
    Push (Get-Part "_next")
    Test-That "next" (Wait-For { (Get-Part "_count").Text -eq "2 of 20" })
    Push (Get-Part "_previous")
    Test-That "previous" (Wait-For { (Get-Status)["currentWallpaper"] -eq $first })
    Push (Get-Part "_pause")
    Test-That "pause" (Wait-For { (Get-Part "_countdown").Text -eq "Paused" -and (Get-Part "_pause").AccessibleName -eq "Resume" -and (Get-Part "_pause").Active })
    Push (Get-Part "_pause")
    Test-That "resume" (Wait-For { (Get-Part "_countdown").Text -like "Next in*" -and -not (Get-Part "_pause").Active }) (Get-Part "_countdown").Text
    Push (Get-Part "_heart")
    Test-That "favorite" (Wait-For { (Get-Part "_heart").AccessibleName -eq "Remove from favorites" -and (Get-Part "_heart").Active })
    $third = (Get-Part "_nextViews")[2]; $want = $third.PicturePath
    Push $third
    Test-That "click a coming image to play it next" (Wait-For { (Get-Part "_nextViews")[0].PicturePath -eq $want })

    $large = Get-Part "_large"
    Test-That "and it opens larger" ($large -and $large.Visible -and $large.AccessibleName -like "*$([IO.Path]::GetFileNameWithoutExtension($want))")
    if ($large) { $large.Close() }
    Test-That "the larger view closes" (Wait-For { -not (Get-Part "_large") -and $large.IsDisposed })
    $place = $script:type.GetMethod("LargePlace", [Reflection.BindingFlags]"NonPublic,Static")
    $screen = [Drawing.Rectangle]::new(0, 0, 1920, 1040); $size = [Drawing.Size]::new(560, 367)
    $roomy = $place.Invoke($null, [object[]]@([Drawing.Rectangle]::new(900, 800, 78, 50), $size, $screen))
    $edge = $place.Invoke($null, [object[]]@([Drawing.Rectangle]::new(1800, 950, 78, 50), $size, $screen))
    Test-That "it sits right of the image, above the strip and on the screen" ($roomy.X -gt 978 -and $roomy.Y + 367 -lt 800 -and $edge.X + 560 -le 1920 -and $edge.Y + 367 -lt 950)

    Write-Host "-- Library"
    Show-View "library"
    $wall = Get-Part "_wall"
    Test-That "one cell per image" (Wait-For { $wall.Cells.Count -eq 20 }) $wall.Cells.Count
    Test-That "every cell gets a color" (Wait-For { @($wall.Cells | Where-Object { $_.Color -lt 0 }).Count -eq 0 } 15000)
    Test-That "starts on the current image" ($wall.Selected.Current)
    $index = $wall.Cells.FindIndex([Predicate[object]] { param($c) -not $c.Shown })
    $wall.GetType().GetMethod("Point", $flags).Invoke($wall, @([int]$index, [int]$index)) | Out-Null
    $path = $wall.Selected.Path
    Test-That "nothing is lit for an image that is not in use" (-not (Get-Part "_showNow").Active -and -not (Get-Part "_playNext").Active -and -not (Get-Part "_cellHeart").Active)
    Push (Get-Part "_playNext")
    Test-That "play next shows that it worked" (Wait-For { (Get-Status)["nextWallpaper"] -eq $path -and (Get-Part "_playNext").Active -and (Get-Part "_playNext").Text -eq "Plays next" })
    Push (Get-Part "_showNow")
    Test-That "show now" (Wait-For { (Get-Status)["currentWallpaper"] -eq $path })
    Test-That "its cell lights up" (Wait-For { $wall.Selected.Path -eq $path -and $wall.Selected.Shown -and $wall.Selected.Current })
    Test-That "show now shows that it worked" ((Get-Part "_showNow").Active -and (Get-Part "_showNow").Text -eq "On now" -and (Get-Part "_playNext").Text -eq "Play next")
    Push (Get-Part "_cellHeart")
    Test-That "favorite from the wall" (Wait-For { $wall.Selected.Favorite -and (Get-Part "_cellHeart").Active })
    $f = Get-Part "_filters"
    Test-That "filters do not overlap and fit" (@(0..2 | Where-Object { $f[$_].Right -ge $f[$_ + 1].Left }).Count -eq 0 -and $f[3].Right -le (Get-Part "_librarySide").Width - 20)
    (Get-Part "_search").Text = "pic1"
    Test-That "search dims the rest" (Wait-For { @($wall.Cells | Where-Object { $_.Match }).Count -eq 11 }) (Get-Part "_wallCount").Text
    (Get-Part "_search").Text = ""
    Push (Get-Part "_filters")[1]
    Test-That "favorites filter" (Wait-For { @($wall.Cells | Where-Object { $_.Match }).Count -eq 2 }) (Get-Part "_wallCount").Text
    Push (Get-Part "_filters")[0]
    Test-That "all filter" (Wait-For { @($wall.Cells | Where-Object { $_.Match }).Count -eq 20 })

    Write-Host "-- Settings"
    Show-View "settings"
    # Checked without pressing it, because that would open a browser.
    $coffee = Get-Part "_coffee"; $side = Get-Part "_settingsSide"
    $url = $script:type.GetField("CoffeeUrl", [Reflection.BindingFlags]"NonPublic,Static").GetValue($null)
    Test-That "coffee link is at the bottom right" ($coffee.Visible -and $url -eq "https://buymeacoffee.com/buch" -and $coffee.Bottom -gt $side.Height - 30 -and $coffee.Right -gt $side.Width - 30 -and (Get-Part "_author").Right -le $coffee.Left)
    Test-That "a switch says on or off" ((Get-Part "_boot").AccessibleDescription -eq "On" -and (Get-Part "_battery").AccessibleDescription -eq "Off")
    Push (Get-Part "_days")[3]
    Test-That "60 days" (Wait-For { (Get-Status)["targetDays"] -eq 60 -and (Get-Part "_days")[3].Active -and (Get-Part "_days")[3].AccessibleDescription -eq "Selected" })
    Push (Get-Part "_fixed")[1]
    Test-That "15 minutes" (Wait-For { (Get-Status)["intervalSeconds"] -eq 900 -and (Get-Part "_fixed")[1].Active -and -not (Get-Part "_days")[3].Active })
    (Get-Part "_minutes").Text = "abc"
    $script:type.GetMethod("UseMinutes", $flags).Invoke($form, $null) | Out-Null
    Test-That "wrong time is explained" ((Get-Part "_note").Text -like "Enter a time*" -and (Read-Config).intervalSeconds -eq 900)
    (Get-Part "_minutes").Text = "45"
    $script:type.GetMethod("UseMinutes", $flags).Invoke($form, $null) | Out-Null
    Test-That "45 minutes" (Wait-For { (Get-Status)["intervalSeconds"] -eq 2700 }) (Get-Part "_minutes").Text
    Push (Get-Part "_boosts")[2]
    Push (Get-Part "_fits")[1]
    Push (Get-Part "_battery")
    $c = Read-Config
    Test-That "boost, fit and battery saved" ($c.favoriteBoostMultiplier -eq 4 -and $c.fitMode -eq "fit" -and $c.pauseOnBattery -eq $true)
    1..6 | ForEach-Object { Push (Get-Part "_next") }
    Wait-For { -not (Get-Part "_link").Busy } | Out-Null; Wait-For { $false } 400 | Out-Null
    $shownBefore = @((Read-State).shownPaths)
    $switch = @((Get-Part "_folders").Controls | Where-Object { $_.Tag -eq "switch" })[0]
    Push $switch
    Test-That "folder off" (Wait-For { (Get-Status)["totalCount"] -eq 10 }) (Get-Status)["totalCount"]
    $switch = @((Get-Part "_folders").Controls | Where-Object { $_.Tag -eq "switch" })[0]
    Push $switch
    Test-That "folder on" (Wait-For { (Get-Status)["totalCount"] -eq 20 })
    $shownAfter = @((Read-State).shownPaths)
    Test-That "its progress is kept" (@($shownBefore | Where-Object { $_ -notin $shownAfter }).Count -eq 0) "$($shownBefore.Count) before, $($shownAfter.Count) after"
    Test-That "both folders were in that check" (@($shownBefore | Where-Object { $_ -like "*\one\*" }).Count -gt 0 -and @($shownBefore | Where-Object { $_ -like "*\two\*" }).Count -gt 0)
    $switch = @((Get-Part "_folders").Controls | Where-Object { $_.Tag -eq "switch" })[0]
    Rename-Item "$work\lib\two" "away"
    $scan = @((Get-Part "_settingsSide").Controls | Where-Object { $_.Text -eq "Scan folders now" })[0]
    Push $scan
    Test-That "missing folder is explained" (Wait-For { (Get-Part "_problems").Text -like "*not available*" })
    Rename-Item "$work\lib\away" "two"
    Test-That "settings kept both folders and favorites" ((Read-Config).folders.Count -eq 2 -and (Read-Config).favorites.Count -eq 2)

    Write-Host "-- Bing photo of the day"
    $parts = "_dailyModes", "_dailyKeeps" | ForEach-Object { (Get-Part $_)[0] }
    Test-That "off, with its choices out of the way" (-not (Get-Part "_dailyOn").On -and -not ($parts | Where-Object { $_.Visible }) -and -not (Get-Part "_dailyShow").Visible)
    Push (Get-Part "_dailyOn")
    Test-That "switched on, first each day, deleted after" ((Read-Config).dailyPhoto -and (Get-Part "_dailyModes")[0].Active -and (Get-Part "_dailyKeeps")[0].Active -and (Get-Part "_dailyModes")[0].Visible)
    Test-That "its details are shown" (Wait-For { (Get-Part "_dailyText").Text -like "First photo*" }) (Get-Part "_dailyText").Text
    Test-That "the button says it is up" (Wait-For { (Get-Part "_dailyShow").Active -and (Get-Part "_dailyShow").Text -eq "On now" })
    Show-View "now"
    Test-That "Now shows it with its photographer" (Wait-For { (Get-Part "_picture").Title -eq "First photo" -and (Get-Part "_picture").Subtitle -like "*Some One/Agency*" })
    Test-That "save takes the place of the heart" ((Get-Part "_save").Visible -and -not (Get-Part "_heart").Visible)
    Push (Get-Part "_save")
    Test-That "save lights up" (Wait-For { (Get-Part "_save").Active })
    Push (Get-Part "_next")
    Test-That "next brings back your images and the heart" (Wait-For { (Get-Part "_heart").Visible -and -not (Get-Part "_save").Visible -and (Get-Part "_picture").Title -ne "First photo" })
    Show-View "settings"
    Push (Get-Part "_dailyModes")[1]
    Test-That "all day puts it back up" (Wait-For { (Get-Part "_dailyModes")[1].Active -and (Get-Part "_dailyShow").Active -and (Get-Part "_countdown").Text -eq "Bing photo, all day" })
    Push (Get-Part "_dailyKeeps")[1]
    Test-That "keep is saved" (Wait-For { (Get-Part "_dailyKeeps")[1].Active -and (Read-Config).dailyPhotoKeep })
    Push (Get-Part "_dailyOn")
    Test-That "switched off again" (Wait-For { -not (Get-Part "_dailyModes")[0].Visible -and -not (Get-Status)["daily"]["showing"] })

    Write-Host "-- Background app stopped"
    $proc.Kill(); $proc.WaitForExit()
    Show-View "now"
    Test-That "says so and offers to start it" (Wait-For { (Get-Part "_start").Visible -and (Get-Part "_countdown").Text -like "*not running*" } 8000)
    $form.Close(); $form.Dispose()
}
finally {
    $bing.Stop()
    if ($proc -and -not $proc.HasExited) { $proc.Kill(); $proc.WaitForExit() }
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
if ($script:failed) { Write-Host "$script:failed failed" -ForegroundColor Red; exit 1 }
Write-Host "All passed"
exit 0
