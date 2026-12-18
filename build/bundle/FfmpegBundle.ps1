<#
.SYNOPSIS
    Stages the pinned, static, Opus-capable FFmpeg tools into the assembled application folder.

.DESCRIPTION
    The portable bundle carries its own FFmpeg/FFprobe: no PATH lookup, no user install, no
    first-launch download. This module owns the one pin (build/ffmpeg-manifest.json), the cached
    archive under .work/cache/downloads, the staging copy under .work/cache/vendor/ffmpeg/bin,
    and the exact-path copy into <bundle>/runtime/ffmpeg.

    Install-FfmpegUnit fills the cache; Copy-FfmpegTree copies the pinned tools into an assembled
    release. Both read the same pin, so a tool renamed there is staged rather than silently
    skipped. Nothing here downloads at product run time.
#>

$script:FfmpegManifestFileName = 'ffmpeg-manifest.json'

<#
.SYNOPSIS
    Loads the FFmpeg pin.

.PARAMETER ManifestPath
    Path to build/ffmpeg-manifest.json.

.OUTPUT
    The pin record with schema_version, version, url, archive_root, staged_path, tools, and
    required_encoder.
#>
function Get-FfmpegPin {
    param([Parameter(Mandatory)] [string]$ManifestPath)

    if (-not (Test-Path -LiteralPath $ManifestPath -PathType Leaf)) {
        throw "FFmpeg manifest is missing: $ManifestPath."
    }
    return Get-Content -LiteralPath $ManifestPath -Raw | ConvertFrom-Json
}

<#
.SYNOPSIS
    Materializes the cached tools directory, downloading and extracting on first use.

.PARAMETER Paths
    The build layout record: .Repo, .CacheDownloads and .CacheVendor are read.

.OUTPUT
    The absolute directory holding ffmpeg.exe and ffprobe.exe.
#>
function Install-FfmpegUnit {
    param([Parameter(Mandatory)] $Paths)

    $pin = Get-FfmpegPin -ManifestPath (Join-Path $Paths.Repo ('build/' + $script:FfmpegManifestFileName))
    $tools = @($pin.tools)
    $bin = Join-Path $Paths.CacheVendor 'ffmpeg/bin'
    New-Item -ItemType Directory -Force -Path $Paths.CacheDownloads | Out-Null

    $archiveName = [System.IO.Path]::GetFileName(([uri]$pin.url).AbsolutePath)
    if ([string]::IsNullOrWhiteSpace($archiveName)) {
        throw "FFmpeg manifest URL does not name an archive: $($pin.url)"
    }
    $archive = Join-Path $Paths.CacheDownloads $archiveName
    Get-BuildDownload -Uri ([string]$pin.url) -Path $archive -Label "FFmpeg archive $archiveName" | Out-Null

    # Invoke-Fetch gates skipping with its ready marker, so reaching this unit always means a
    # clean rebuild. The extract tree lives under scratch, never beside the staged binaries.
    $extract = Join-Path $Paths.Temp 'ffmpeg-extract'
    $scratch = Join-Path $Paths.Temp 'ffmpeg-stage'
    foreach ($directory in @($extract, $scratch)) {
        if (Test-Path -LiteralPath $directory) { Remove-Item -LiteralPath $directory -Recurse -Force }
    }
    New-Item -ItemType Directory -Force -Path $extract | Out-Null
    try {
        Expand-Archive -LiteralPath $archive -DestinationPath $extract -Force
        $sourceBin = Join-Path (Join-Path $extract (($pin.archive_root -replace '/', '\'))) 'bin'
        if (-not (Test-Path -LiteralPath $sourceBin -PathType Container)) {
            throw "Pinned FFmpeg archive layout is unexpected: $sourceBin is missing after extraction."
        }
        New-Item -ItemType Directory -Force -Path $scratch | Out-Null
        foreach ($tool in $tools) {
            Copy-Item -LiteralPath (Join-Path $sourceBin ([string]$tool.name)) `
                -Destination (Join-Path $scratch ([string]$tool.name)) -Force
        }
    } finally {
        if (Test-Path -LiteralPath $extract) { Remove-Item -LiteralPath $extract -Recurse -Force }
    }
    Move-BuildVendorTree -Source $scratch -Destination $bin

    $legacyExtract = Join-Path $Paths.CacheVendor 'ffmpeg/extract'
    if (Test-Path -LiteralPath $legacyExtract) {
        Remove-Item -LiteralPath $legacyExtract -Recurse -Force
    }
    return $bin
}

<#
.SYNOPSIS
    Resolves the staged FFmpeg bin folder without downloading or extracting.

.PARAMETER Paths
    The build layout record: .Repo and .CacheVendor are read.

.OUTPUT
    The absolute directory holding the pinned tools.
#>
function Get-FfmpegStagedBin {
    param([Parameter(Mandatory)] $Paths)

    $pin = Get-FfmpegPin -ManifestPath (Join-Path $Paths.Repo ('build/' + $script:FfmpegManifestFileName))
    $bin = Join-Path $Paths.CacheVendor 'ffmpeg/bin'
    if (-not (Test-Path -LiteralPath $bin -PathType Container)) {
        throw 'FFmpeg cache is not ready - run build/Invoke-Fetch.ps1'
    }
    foreach ($tool in @($pin.tools)) {
        if (-not (Test-Path -LiteralPath (Join-Path $bin ([string]$tool.name)) -PathType Leaf)) {
            throw 'FFmpeg cache is not ready - run build/Invoke-Fetch.ps1'
        }
    }
    return $bin
}

<#
.SYNOPSIS
    Copies the pinned tools into <bundle>/runtime/ffmpeg.

.PARAMETER Paths
    The build layout record: .Repo, .CacheDownloads and .CacheVendor are read.

.PARAMETER Destination
    The application folder being assembled.

.OUTPUT
    The absolute staged directory.
#>
function Copy-FfmpegTree {
    param(
        [Parameter(Mandatory)] $Paths,
        [Parameter(Mandatory)] [string]$Destination
    )

    $pin = Get-FfmpegPin -ManifestPath (Join-Path $Paths.Repo ('build/' + $script:FfmpegManifestFileName))
    $bin = Get-FfmpegStagedBin -Paths $Paths
    $staged = Join-Path $Destination (([string]$pin.staged_path) -replace '/', '\')
    New-Item -ItemType Directory -Force -Path $staged | Out-Null
    foreach ($tool in @($pin.tools)) {
        Copy-Item -LiteralPath (Join-Path $bin ([string]$tool.name)) -Destination (Join-Path $staged ([string]$tool.name)) -Force
    }
    return $staged
}
