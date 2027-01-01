# Builds and runs the rule, saving and scanning tests. Does not touch the installed app.
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$out = Join-Path ([IO.Path]::GetTempPath()) "BetterWallpaperTests.exe"
& $csc /nologo /warn:4 /r:System.Web.Extensions.dll "/out:$out" "$root\src\CycleEngine.cs" "$root\src\DailyPhoto.cs" "$root\src\SafeStorage.cs" "$PSScriptRoot\Tests.cs"
if ($LASTEXITCODE -ne 0) { throw "Tests did not compile." }
& $out
exit $LASTEXITCODE
