# Draws assets\app-icon.ico and assets\tray-icon.ico from src\MoonArt.cs.
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Add-Type -Path "$root\src\MoonArt.cs" -ReferencedAssemblies System.Drawing
Add-Type -AssemblyName System.Drawing

function Get-Picture([int]$size) {
    $big = New-Object Drawing.Bitmap ($size * 4), ($size * 4)
    $g = [Drawing.Graphics]::FromImage($big)
    $m = [single]($size * 4 * 0.03)
    $rect = New-Object Drawing.RectangleF $m, $m, ($size * 4 - 2 * $m), ($size * 4 - 2 * $m)
    [BetterWallpaper.Ink]::Moon($g, $rect, 0.36, $size -ge 40, [BetterWallpaper.Ink]::Moonlight, [Drawing.Color]::FromArgb(62, 74, 90))
    $g.Dispose()
    $out = New-Object Drawing.Bitmap $size, $size
    $g = [Drawing.Graphics]::FromImage($out)
    $g.InterpolationMode = "HighQualityBicubic"; $g.PixelOffsetMode = "HighQuality"
    $g.DrawImage($big, 0, 0, $size, $size); $g.Dispose(); $big.Dispose()
    return $out
}

# Small sizes are stored as plain bitmaps, which every part of Windows can read. 256 is stored as PNG.
function Get-Bytes([Drawing.Bitmap]$b) {
    $ms = New-Object IO.MemoryStream
    if ($b.Width -ge 256) { $b.Save($ms, [Drawing.Imaging.ImageFormat]::Png); return , $ms.ToArray() }
    $w = New-Object IO.BinaryWriter $ms
    $n = $b.Width
    $w.Write([int]40); $w.Write([int]$n); $w.Write([int]($n * 2)); $w.Write([int16]1); $w.Write([int16]32)
    1..6 | ForEach-Object { $w.Write([int]0) }
    for ($y = $n - 1; $y -ge 0; $y--) { for ($x = 0; $x -lt $n; $x++) { $w.Write([int]$b.GetPixel($x, $y).ToArgb()) } }
    $w.Write((New-Object byte[] ([int]([math]::Floor(($n + 31) / 32)) * 4 * $n)))
    $w.Flush()
    return , $ms.ToArray()
}

$images = @()
foreach ($s in 16, 20, 24, 32, 40, 48, 64, 256) { $p = Get-Picture $s; $images += , @{ Size = $s; Bytes = (Get-Bytes $p) }; $p.Dispose() }
$ms = New-Object IO.MemoryStream; $w = New-Object IO.BinaryWriter $ms
$w.Write([int16]0); $w.Write([int16]1); $w.Write([int16]$images.Count)
$offset = 6 + 16 * $images.Count
foreach ($i in $images) {
    $d = [byte]($i.Size % 256)
    $w.Write($d); $w.Write($d); $w.Write([int16]0); $w.Write([int16]1); $w.Write([int16]32)
    $w.Write([int]$i.Bytes.Length); $w.Write([int]$offset); $offset += $i.Bytes.Length
}
foreach ($i in $images) { $w.Write([byte[]]$i.Bytes) }
$w.Flush()
foreach ($name in "app-icon.ico", "tray-icon.ico") { [IO.File]::WriteAllBytes("$root\assets\$name", $ms.ToArray()) }
Write-Host "Icons written: $($ms.Length) bytes"
