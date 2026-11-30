#Requires -Version 5.1
<#
.SYNOPSIS
    Builds the desktop app's installer and update packages with Velopack.

.DESCRIPTION
    1. Publishes src/Dvc.Desktop self-contained for 64-bit Windows, so the
       installed app needs no .NET of its own.
    2. Downloads the ffmpeg build named by -FfmpegRelease from the
       repository's GitHub Releases (once; it's kept in the output folder),
       checks it against the release's SHA256SUMS, and puts ffmpeg.exe,
       ffprobe.exe and the build's licence files in the published app's
       ffmpeg folder, where the app looks for them.
    3. Packs the published app with vpk (the version pinned in
       dotnet-tools.json), at the version MinVer gave the build: Setup.exe,
       the full update package, and the release files the app's updater
       reads. If the releases folder already holds the previous release's
       full package, vpk also makes a delta package from it, so an update
       only downloads what changed. There's no portable zip: the app is
       only meant to be installed.

    Everything goes under -OutputDir:
      publish\    the published app, ffmpeg included
      ffmpeg\     the downloaded ffmpeg build
      releases\   what to publish: DynamicVideoCompressor-win-Setup.exe,
                  the .nupkg packages, releases.win.json and the rest

.PARAMETER OutputDir
    Where everything goes. Defaults to build/desktop/out, which git ignores.

.PARAMETER FfmpegRelease
    The ffmpeg build to bundle: the version and revision of an ffmpeg/<...>
    release in this repository. Defaults to the one in ffmpeg-release.txt
    next to this script, which the release workflow reads too.

.PARAMETER Version
    A version to build instead of the one MinVer works out from the
    desktop/vX.Y.Z tags, for trying an update between two local builds.

.PARAMETER FfmpegZip
    A local ffmpeg-<version>-<revision>-win64.zip to bundle instead of
    downloading one, for trying a build that isn't published yet. It isn't
    checked against a checksum.

.EXAMPLE
    ./build/desktop/Pack-Desktop.ps1
#>
[CmdletBinding()]
param(
    [string]$OutputDir,
    [string]$FfmpegRelease,
    [string]$Version,
    [string]$FfmpegZip
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$repoUrl = 'https://github.com/CasperWretenstam/dynamic-video-compressor'
$packId = 'DynamicVideoCompressor'
$packTitle = 'Dynamic Video Compressor'
$mainExe = 'Dvc.Desktop.exe'

# Windows PowerShell has no $PSScriptRoot yet while it fills in defaults.
if (-not $OutputDir) { $OutputDir = Join-Path $PSScriptRoot 'out' }
if (-not $FfmpegRelease) { $FfmpegRelease = (Get-Content (Join-Path $PSScriptRoot 'ffmpeg-release.txt') -TotalCount 1).Trim() }
$OutputDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDir)
$publishDir = Join-Path $OutputDir 'publish'
$ffmpegDir = Join-Path $OutputDir 'ffmpeg'
$releasesDir = Join-Path $OutputDir 'releases'

function Invoke-Native {
    param([string]$Description, [scriptblock]$Command)
    Write-Host "==> $Description"
    & $Command
    if ($LASTEXITCODE -ne 0) { throw "$Description failed with exit code $LASTEXITCODE." }
}

New-Item -ItemType Directory -Force $OutputDir, $ffmpegDir, $releasesDir | Out-Null

# dotnet finds the vpk tool through the repository's dotnet-tools.json.
Push-Location $repoRoot
try {
    # A fresh publish each time, so no file from an earlier build is packed.
    if (Test-Path $publishDir) { Remove-Item -Recurse -Force $publishDir }
    $versionArgs = @(if ($Version) { "-p:MinVerVersionOverride=$Version" })
    Invoke-Native 'Publishing the app' {
        dotnet publish (Join-Path $repoRoot 'src\Dvc.Desktop') -c Release -r win-x64 --self-contained -o $publishDir -nologo @versionArgs
    }

    # MinVer stamps the version on the exe; the part after + is the commit.
    $packVersion = ([Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $publishDir $mainExe)).ProductVersion -split '\+')[0]
    Write-Host "Version: $packVersion"

    if ($FfmpegZip) {
        $zip = (Resolve-Path $FfmpegZip).Path
    }
    else {
        $zipName = "ffmpeg-$FfmpegRelease-win64.zip"
        $zip = Join-Path $ffmpegDir $zipName
        $sums = Join-Path $ffmpegDir "SHA256SUMS-$FfmpegRelease"
        $base = "$repoUrl/releases/download/ffmpeg/$FfmpegRelease"
        if (-not (Test-Path $zip)) {
            Write-Host "==> Downloading $zipName"
            Invoke-WebRequest "$base/$zipName" -OutFile "$zip.download" -UseBasicParsing
            Move-Item "$zip.download" $zip
        }
        Invoke-WebRequest "$base/SHA256SUMS" -OutFile $sums -UseBasicParsing
        $expected = (Get-Content $sums | Where-Object { $_ -match "^([0-9a-f]{64})\s+\*?$([regex]::Escape($zipName))$" } | ForEach-Object { $Matches[1] })
        if (-not $expected) { throw "SHA256SUMS of ffmpeg/$FfmpegRelease doesn't list $zipName." }
        $actual = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($actual -ne $expected) {
            Remove-Item $zip
            throw "$zipName doesn't match its checksum (expected $expected, got $actual). It's been deleted; run again to download it afresh."
        }
    }

    # The zip holds one folder, ffmpeg-<version>-<revision>-win64, with the exes
    # in bin\ and the licence files beside it. The app wants them all in one
    # ffmpeg folder next to its exe.
    $unpacked = Join-Path $ffmpegDir 'unpacked'
    if (Test-Path $unpacked) { Remove-Item -Recurse -Force $unpacked }
    Expand-Archive $zip -DestinationPath $unpacked
    $build = Get-ChildItem $unpacked -Directory | Select-Object -First 1
    $bundled = New-Item -ItemType Directory -Force (Join-Path $publishDir 'ffmpeg')
    Copy-Item (Join-Path $build.FullName 'bin\ffmpeg.exe'), (Join-Path $build.FullName 'bin\ffprobe.exe') $bundled
    Copy-Item (Join-Path $build.FullName '*.txt') $bundled
    Write-Host "Bundled ffmpeg: $((Get-ChildItem $bundled).Name -join ', ')"

    Invoke-Native 'Restoring vpk' { dotnet tool restore }
    Invoke-Native "Packing version $packVersion" {
        dotnet vpk pack `
            --packId $packId `
            --packVersion $packVersion `
            --packTitle $packTitle `
            --packAuthors 'Casper Wretenstam' `
            --packDir $publishDir `
            --mainExe $mainExe `
            --runtime win-x64 `
            --noPortable `
            --outputDir $releasesDir
    }
}
finally {
    Pop-Location
}

Write-Host "Done: $releasesDir"
