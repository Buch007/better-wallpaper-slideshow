$ErrorActionPreference = 'Stop'

$projectRoot = $PSScriptRoot
$distDirectory = Join-Path $projectRoot 'dist'
$appsDirectory = Join-Path $distDirectory 'apps'
New-Item -ItemType Directory -Path $appsDirectory -Force | Out-Null

$iconGenerator = Join-Path $projectRoot 'tools\GenerateIcons.ps1'
& powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File $iconGenerator
if ($LASTEXITCODE -ne 0) {
    throw "Generating application icons failed with exit code $LASTEXITCODE."
}

$publishProjects = @(
    'SmartWallpaper.Daemon\SmartWallpaper.Daemon.csproj',
    'SmartWallpaper.UI\SmartWallpaper.UI.csproj'
)

foreach ($project in $publishProjects) {
    $projectPath = Join-Path $projectRoot $project
    & dotnet publish $projectPath --configuration Release --runtime win-x64 --self-contained true `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true --output $appsDirectory
    if ($LASTEXITCODE -ne 0) {
        throw "Publishing '$project' failed with exit code $LASTEXITCODE."
    }
}

$iconAssets = @(
    'SmartWallpaper.Daemon\Assets\SmartWallpaper.Daemon.ico',
    'SmartWallpaper.UI\Assets\SmartWallpaper.UI.ico'
)
foreach ($iconAsset in $iconAssets) {
    $sourceIcon = Join-Path $projectRoot $iconAsset
    if (-not (Test-Path -LiteralPath $sourceIcon -PathType Leaf)) {
        throw "Expected application icon was not generated: $sourceIcon"
    }

    Copy-Item -LiteralPath $sourceIcon -Destination $appsDirectory -Force
}

$expectedExecutables = @(
    (Join-Path $appsDirectory 'SmartWallpaper.Daemon.exe'),
    (Join-Path $appsDirectory 'SmartWallpaper.UI.exe'),
    (Join-Path $appsDirectory 'SmartWallpaper.Daemon.ico'),
    (Join-Path $appsDirectory 'SmartWallpaper.UI.ico')
)
foreach ($executable in $expectedExecutables) {
    if (-not (Test-Path -LiteralPath $executable -PathType Leaf)) {
        throw "Expected published executable was not created: $executable"
    }
}

$innoCompiler = $null
$pathCompiler = Get-Command 'ISCC.exe' -CommandType Application -ErrorAction SilentlyContinue
if ($pathCompiler) {
    $innoCompiler = $pathCompiler.Source
}

if (-not $innoCompiler) {
    $candidatePaths = @(
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe')
    )
    foreach ($candidatePath in $candidatePaths) {
        if (Test-Path -LiteralPath $candidatePath -PathType Leaf) {
            $innoCompiler = $candidatePath
            break
        }
    }
}

if (-not $innoCompiler) {
    Write-Host 'Inno Setup 6 was not found. Installing it with winget...'
    & winget install -e --id JRSoftware.InnoSetup --silent --accept-package-agreements --accept-source-agreements
    if ($LASTEXITCODE -ne 0) {
        throw "Installing Inno Setup with winget failed with exit code $LASTEXITCODE."
    }

    $pathCompiler = Get-Command 'ISCC.exe' -CommandType Application -ErrorAction SilentlyContinue
    if ($pathCompiler) {
        $innoCompiler = $pathCompiler.Source
    }
    if (-not $innoCompiler) {
        foreach ($candidatePath in $candidatePaths) {
            if (Test-Path -LiteralPath $candidatePath -PathType Leaf) {
                $innoCompiler = $candidatePath
                break
            }
        }
    }
}

if (-not $innoCompiler) {
    throw 'Inno Setup installation completed, but ISCC.exe could not be located.'
}

$installerScript = Join-Path $projectRoot 'installer.iss'
& $innoCompiler "/O$distDirectory" $installerScript
if ($LASTEXITCODE -ne 0) {
    throw "Compiling installer.iss failed with exit code $LASTEXITCODE."
}

$installerPath = Join-Path $distDirectory 'SmartWallpaperSetup.exe'
if (-not (Test-Path -LiteralPath $installerPath -PathType Leaf)) {
    throw "Expected installer was not created: $installerPath"
}

Write-Host 'Release artifacts created:'
Get-Item -LiteralPath ($expectedExecutables + $installerPath) |
    Select-Object -ExpandProperty FullName