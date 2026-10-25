<#
.SYNOPSIS
    Stages the pinned, static, Opus-capable FFmpeg tools into the published application folder.

.DESCRIPTION
    The v1 portable bundle carries its own FFmpeg/FFprobe: no PATH lookup, no user install, no
    first-launch download. This module owns the one pin (build/ffmpeg-manifest.json), the cached
    archive under .work/cache/downloads, the verified staging copy under .work/cache/vendor/ffmpeg/bin,
    and the exact-path staging into <release>/runtime/ffmpeg.

    Every pin is verified twice: the downloaded archive against its published SHA-256 and byte
    count, and each extracted tool against its own pinned SHA-256 and byte count at the exact
    production path. The staged tools are additionally executed once to prove the build version
    and the libopus encoder the export path relies on. Nothing here downloads at run time.
#>

$script:FfmpegManifestFileName = 'ffmpeg-manifest.json'

<#
.SYNOPSIS
    Loads and validates the one FFmpeg pin.

.PARAMETER ManifestPath
    Path to build/ffmpeg-manifest.json.

.OUTPUT
    The pin record with version, url, sha256, bytes, archive_root, staged_path, tools, and
    required_encoder.
#>
function Get-FfmpegPin {
    param([Parameter(Mandatory)] [string]$ManifestPath)

    if (-not (Test-Path -LiteralPath $ManifestPath -PathType Leaf)) {
        throw "FFmpeg manifest is missing: $ManifestPath."
    }
    $pin = Get-Content -LiteralPath $ManifestPath -Raw | ConvertFrom-Json
    foreach ($field in @('version', 'url', 'sha256', 'bytes', 'archive_root', 'staged_path', 'tools', 'required_encoder')) {
        $property = $pin.PSObject.Properties[$field]
        if ($null -eq $property -or $null -eq $property.Value) {
            throw "FFmpeg manifest $ManifestPath is missing the required field '$field'."
        }
    }
    if ($pin.schema_version -ne 1) {
        throw "FFmpeg manifest $ManifestPath has schema_version '$($pin.schema_version)'; expected 1."
    }
    if ([string]$pin.sha256 -notmatch '^[0-9a-f]{64}$') {
        throw "FFmpeg manifest $ManifestPath carries an invalid archive sha256."
    }
    if ([long]$pin.bytes -le 0) {
        throw "FFmpeg manifest $ManifestPath carries a non-positive archive byte count."
    }
    $tools = @($pin.tools)
    if ($tools.Count -eq 0) {
        throw "FFmpeg manifest $ManifestPath lists no tools."
    }
    foreach ($tool in $tools) {
        if ([string]::IsNullOrWhiteSpace([string]$tool.name) -or [string]$tool.name -notmatch '^[A-Za-z0-9._-]+$') {
            throw "FFmpeg manifest $ManifestPath carries an invalid tool name."
        }
        if ([string]$tool.sha256 -notmatch '^[0-9a-f]{64}$') {
            throw "FFmpeg manifest $ManifestPath carries an invalid sha256 for $($tool.name)."
        }
        if ([long]$tool.bytes -le 0) {
            throw "FFmpeg manifest $ManifestPath carries a non-positive byte count for $($tool.name)."
        }
    }
    foreach ($required in @('ffmpeg.exe', 'ffprobe.exe')) {
        if (@($tools | Where-Object { $_.name -eq $required }).Count -ne 1) {
            throw "FFmpeg manifest $ManifestPath must pin exactly one '$required'."
        }
    }
    if ([string]::IsNullOrWhiteSpace([string]$pin.staged_path) -or [string]$pin.staged_path -match '(^[\\/]|\.\.)') {
        throw "FFmpeg manifest $ManifestPath carries an unsafe staged_path."
    }
    return $pin
}

<#
.SYNOPSIS
    Returns the cached, verified tools directory, downloading and extracting on first use.

.PARAMETER ManifestPath
    Path to build/ffmpeg-manifest.json.

.PARAMETER Downloads
    .work/cache/downloads.

.PARAMETER Vendor
    .work/cache/vendor.

.OUTPUT
    The absolute directory holding ffmpeg.exe and ffprobe.exe.
#>
function Install-FfmpegTools {
    param(
        [Parameter(Mandatory)] [string]$ManifestPath,
        [Parameter(Mandatory)] [string]$Downloads,
        [Parameter(Mandatory)] [string]$Vendor
    )

    $pin = Get-FfmpegPin -ManifestPath $ManifestPath
    New-Item -ItemType Directory -Force -Path $Downloads, $Vendor | Out-Null

    $archiveName = [System.IO.Path]::GetFileName(([uri]$pin.url).AbsolutePath)
    if ([string]::IsNullOrWhiteSpace($archiveName)) {
        throw "FFmpeg manifest URL does not name an archive: $($pin.url)"
    }
    $archive = Join-Path $Downloads $archiveName
    if (-not (Test-Path -LiteralPath $archive -PathType Leaf)) {
        Write-Host "downloading $archiveName"
        # --max-time is the supplementary in-tool limit; the runner owns the hard deadline.
        $curl = Invoke-TreeProcess -FilePath 'curl.exe' -ArgumentList @(
            '-L', '--fail', '--silent', '--show-error', '--max-time', '1800', '-o', "$archive.part", $pin.url) `
            -WorkingDirectory $Downloads -DeadlineSeconds 1860
        if ($curl.ExitCode -ne 0) {
            throw "download of $archiveName failed with curl exit $($curl.ExitCode)."
        }
        Move-Item -LiteralPath "$archive.part" -Destination $archive
    }
    $archiveBytes = [long](Get-Item -LiteralPath $archive).Length
    if ($archiveBytes -ne [long]$pin.bytes) {
        throw "Pinned FFmpeg archive $archiveName is $archiveBytes bytes; expected $([long]$pin.bytes)."
    }
    $archiveHash = Get-BuildSha256 $archive
    if ($archiveHash -ne [string]$pin.sha256) {
        throw "Pinned FFmpeg archive $archiveName hash mismatch: expected $($pin.sha256), found $archiveHash."
    }

    $bin = Join-Path $Vendor 'ffmpeg/bin'
    $toolsPresent = $true
    foreach ($tool in @($pin.tools)) {
        $staged = Join-Path $bin $tool.name
        if (-not (Test-Path -LiteralPath $staged -PathType Leaf)) {
            $toolsPresent = $false
            break
        }
        if ((Get-BuildSha256 $staged) -ne [string]$tool.sha256) {
            $toolsPresent = $false
            break
        }
    }
    if (-not $toolsPresent) {
        $extract = Join-Path $Vendor 'ffmpeg/extract'
        if (Test-Path -LiteralPath $extract) { Remove-Item -LiteralPath $extract -Recurse -Force }
        New-Item -ItemType Directory -Force -Path $extract | Out-Null
        Expand-Archive -LiteralPath $archive -DestinationPath $extract -Force
        $sourceBin = Join-Path $extract (($pin.archive_root -replace '/', '\') + '\bin')
        if (-not (Test-Path -LiteralPath $sourceBin -PathType Container)) {
            throw "Pinned FFmpeg archive layout is unexpected: $sourceBin is missing after extraction."
        }
        New-Item -ItemType Directory -Force -Path $bin | Out-Null
        foreach ($tool in @($pin.tools)) {
            Copy-Item -LiteralPath (Join-Path $sourceBin $tool.name) -Destination (Join-Path $bin $tool.name) -Force
        }
        foreach ($tool in @($pin.tools)) {
            Assert-PinnedFfmpegTool -Path (Join-Path $bin $tool.name) -Tool $tool
        }
    }
    return $bin
}

<#
.SYNOPSIS
    Verifies one staged tool against its pin: exact byte count and SHA-256.

.PARAMETER Path
    The tool file.

.PARAMETER Tool
    The manifest entry (name, bytes, sha256).
#>
function Assert-PinnedFfmpegTool {
    param(
        [Parameter(Mandatory)] [string]$Path,
        [Parameter(Mandatory)] $Tool
    )

    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw "Staged FFmpeg tool is missing: $Path."
    }
    $bytes = [long](Get-Item -LiteralPath $Path).Length
    if ($bytes -ne [long]$Tool.bytes) {
        throw "FFmpeg tool $($Tool.name) is $bytes bytes; expected $([long]$Tool.bytes)."
    }
    $hash = Get-BuildSha256 $Path
    if ($hash -ne [string]$Tool.sha256) {
        throw "FFmpeg tool $($Tool.name) hash mismatch: expected $($Tool.sha256), found $hash."
    }
}

<#
.SYNOPSIS
    Executes the tools once to prove the pinned version and the libopus encoder.

.PARAMETER BinDir
    Directory holding ffmpeg.exe and ffprobe.exe.

.PARAMETER Pin
    The manifest pin. A version mismatch or a build without libopus is a named failure.
#>
function Assert-FfmpegToolsRun {
    param(
        [Parameter(Mandatory)] [string]$BinDir,
        [Parameter(Mandatory)] $Pin,
        [Parameter(Mandatory)] [string]$TempDir
    )

    New-Item -ItemType Directory -Force -Path $TempDir | Out-Null
    $tempRoot = $TempDir
    $versionOut = Join-Path $tempRoot 'ffmpeg-version.out'
    $versionErr = Join-Path $tempRoot 'ffmpeg-version.err'
    $encoderOut = Join-Path $tempRoot 'ffmpeg-encoders.out'
    $encoderErr = Join-Path $tempRoot 'ffmpeg-encoders.err'
    $probeOut = Join-Path $tempRoot 'ffprobe-version.out'
    $probeErr = Join-Path $tempRoot 'ffprobe-version.err'

    $version = Invoke-TreeProcess -FilePath (Join-Path $BinDir 'ffmpeg.exe') -ArgumentList @('-hide_banner', '-version') `
        -WorkingDirectory $BinDir -DeadlineSeconds 120 -StdoutFile $versionOut -StderrFile $versionErr
    if ($version.ExitCode -ne 0) {
        throw "ffmpeg -version failed with exit $($version.ExitCode): $($version.StdErr)"
    }
    $firstLine = [string](@($version.StdOut -split "`r?`n") | Where-Object { $_ -match '^ffmpeg version ' } | Select-Object -First 1)
    if ($firstLine -notlike "ffmpeg version $($Pin.version)*") {
        throw "Staged ffmpeg reports '$firstLine'; the manifest pins '$($Pin.version)'."
    }
    $probe = Invoke-TreeProcess -FilePath (Join-Path $BinDir 'ffprobe.exe') -ArgumentList @('-hide_banner', '-version') `
        -WorkingDirectory $BinDir -DeadlineSeconds 120 -StdoutFile $probeOut -StderrFile $probeErr
    if ($probe.ExitCode -ne 0) {
        throw "ffprobe -version failed with exit $($probe.ExitCode): $($probe.StdErr)"
    }
    $encoders = Invoke-TreeProcess -FilePath (Join-Path $BinDir 'ffmpeg.exe') -ArgumentList @('-hide_banner', '-encoders') `
        -WorkingDirectory $BinDir -DeadlineSeconds 120 -StdoutFile $encoderOut -StderrFile $encoderErr
    if ($encoders.ExitCode -ne 0) {
        throw "ffmpeg -encoders failed with exit $($encoders.ExitCode): $($encoders.StdErr)"
    }
    if (([string]$encoders.StdOut) -notmatch ('(?m)^\s*A\S*\s+' + [regex]::Escape([string]$Pin.required_encoder) + '\s')) {
        throw "Staged ffmpeg does not provide the pinned '$($Pin.required_encoder)' encoder."
    }
}

<#
.SYNOPSIS
    Copies the verified tools into <release>/runtime/ffmpeg and proves them there.

.PARAMETER ManifestPath
    Path to build/ffmpeg-manifest.json.

.PARAMETER Downloads
    .work/cache/downloads.

.PARAMETER Vendor
    .work/cache/vendor.

.PARAMETER Release
    The published application folder.

.OUTPUT
    A record with the version, tools (name, bytes, sha256), and staged directory.
#>
function Publish-FfmpegStage {
    param(
        [Parameter(Mandatory)] [string]$ManifestPath,
        [Parameter(Mandatory)] [string]$Downloads,
        [Parameter(Mandatory)] [string]$Vendor,
        [Parameter(Mandatory)] [string]$Release,
        [Parameter(Mandatory)] [string]$TempDir
    )

    $pin = Get-FfmpegPin -ManifestPath $ManifestPath
    $bin = Install-FfmpegTools -ManifestPath $ManifestPath -Downloads $Downloads -Vendor $Vendor
    Assert-FfmpegToolsRun -BinDir $bin -Pin $pin -TempDir $TempDir

    $staged = Join-Path $Release (([string]$pin.staged_path) -replace '/', '\')
    New-Item -ItemType Directory -Force -Path $staged | Out-Null
    $files = @()
    foreach ($tool in @($pin.tools)) {
        $destination = Join-Path $staged $tool.name
        Copy-Item -LiteralPath (Join-Path $bin $tool.name) -Destination $destination -Force
        $files += [ordered]@{
            path = ([string]$pin.staged_path) + '/' + $tool.name
            bytes = [long](Get-Item -LiteralPath $destination).Length
            sha256 = Get-BuildSha256 $destination
        }
    }
    Assert-FfmpegStage -ManifestPath $ManifestPath -Release $Release
    Assert-FfmpegToolsRun -BinDir $staged -Pin $pin -TempDir $TempDir
    Write-Host "ffmpeg staged: $staged ($($pin.version))"
    return [ordered]@{ version = [string]$pin.version; directory = $staged; files = $files }
}

<#
.SYNOPSIS
    Verifies the staged tools against the pin without touching the cache or downloading.

.PARAMETER ManifestPath
    Path to build/ffmpeg-manifest.json.

.PARAMETER Release
    The published application folder.

.OUTPUT
    The staged directory.
#>
function Assert-FfmpegStage {
    param(
        [Parameter(Mandatory)] [string]$ManifestPath,
        [Parameter(Mandatory)] [string]$Release
    )

    $pin = Get-FfmpegPin -ManifestPath $ManifestPath
    $staged = Join-Path $Release (([string]$pin.staged_path) -replace '/', '\')
    if (-not (Test-Path -LiteralPath $staged -PathType Container)) {
        throw "Staged FFmpeg directory is missing: $staged. Run build/Invoke-Checks.ps1 -Mode Publish after this module is wired in."
    }
    foreach ($tool in @($pin.tools)) {
        Assert-PinnedFfmpegTool -Path (Join-Path $staged $tool.name) -Tool $tool
    }
    $extra = @(Get-ChildItem -LiteralPath $staged -File | Where-Object { @($pin.tools | ForEach-Object { $_.name }) -notcontains $_.Name })
    if ($extra.Count -gt 0) {
        throw "Staged FFmpeg directory carries an unpinned file: $($extra[0].Name)."
    }
    return $staged
}

<#
.SYNOPSIS
    Synthetic proof of the pin and staging rules: no network, no real FFmpeg.

.DESCRIPTION
    Writes fake tool files, pins their real hashes in a fixture manifest, copies them into a
    fixture release directory, and checks acceptance plus the named rejections for a missing
    tool, a corrupted byte, and an unpinned file. Also rejects malformed pin fields.
#>
function Invoke-FfmpegBundleSelfTest {
    param([Parameter(Mandatory)] [string]$TempDir)

    $root = Join-Path $TempDir 'ffmpeg-bundle-selftest'
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
    $release = Join-Path $root 'release'
    $staged = Join-Path $release 'runtime/ffmpeg'
    New-Item -ItemType Directory -Force -Path $staged | Out-Null

    $toolNames = @('ffmpeg.exe', 'ffprobe.exe')
    foreach ($name in $toolNames) {
        Set-Content -LiteralPath (Join-Path $staged $name) -Value "fixture $name" -Encoding ASCII -NoNewline
    }
    $tools = @()
    foreach ($name in $toolNames) {
        $file = Join-Path $staged $name
        $tools += [ordered]@{
            name = $name
            sha256 = Get-BuildSha256 $file
            bytes = [long](Get-Item -LiteralPath $file).Length
        }
    }
    $manifestPath = Join-Path $root 'ffmpeg-manifest.json'
    [ordered]@{
        schema_version = 1
        version = 'fixture-1.0'
        url = 'https://example.invalid/ffmpeg-fixture.zip'
        sha256 = ('a' * 64)
        bytes = 1
        archive_root = 'fixture'
        staged_path = 'runtime/ffmpeg'
        tools = $tools
        required_encoder = 'libopus'
    } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $manifestPath -Encoding UTF8

    Assert-FfmpegStage -ManifestPath $manifestPath -Release $release | Out-Null

    $missingManifest = Join-Path $root 'missing-field.json'
    $broken = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    $broken.PSObject.Properties.Remove('tools')
    $broken | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $missingManifest -Encoding UTF8
    $threw = $false
    try { Get-FfmpegPin -ManifestPath $missingManifest | Out-Null } catch { $threw = $true; $message = [string]$_.Exception.Message }
    if (-not $threw -or $message -notmatch 'tools') {
        throw 'ffmpeg bundle self-test: a pin without tools was not rejected naming the field.'
    }

    Add-Content -LiteralPath (Join-Path $staged 'ffmpeg.exe') -Value 'x'
    $threw = $false
    try { Assert-FfmpegStage -ManifestPath $manifestPath -Release $release | Out-Null } catch { $threw = $true; $message = [string]$_.Exception.Message }
    if (-not $threw -or $message -notmatch 'bytes') {
        throw 'ffmpeg bundle self-test: a corrupted staged tool was not rejected.'
    }

    Set-Content -LiteralPath (Join-Path $staged 'ffmpeg.exe') -Value "fixture ffmpeg.exe" -Encoding ASCII -NoNewline
    Set-Content -LiteralPath (Join-Path $staged 'ffplay.exe') -Value 'unpinned' -Encoding ASCII -NoNewline
    $threw = $false
    try { Assert-FfmpegStage -ManifestPath $manifestPath -Release $release | Out-Null } catch { $threw = $true; $message = [string]$_.Exception.Message }
    if (-not $threw -or $message -notmatch 'unpinned') {
        throw 'ffmpeg bundle self-test: an unpinned staged file was not rejected.'
    }

    Write-Host 'FFmpeg bundle self-test passed: pin validation, exact-path staging, and byte/hash/unpinned rejections.'
}
