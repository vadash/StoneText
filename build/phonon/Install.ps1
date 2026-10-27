<#
.SYNOPSIS
    Downloads, verifies, and assembles the pinned Phonon runtime under the vendor cache.

.DESCRIPTION
    Loaded second by build/PhononBundle.ps1, after the pin validators.

    Every asset is verified twice: once when it lands in the cache (byte count then SHA-256) and
    again when the staged tree is copied into a release. A cache hit is a per-file pin match, so
    a truncated or corrupted download is re-fetched instead of shipped.

    Nothing here downloads at product run time. The vendor tree exists so a publish re-verifies
    without network, and the downloads cache exists so a second publish avoids the wire.
#>

<#
.SYNOPSIS
    The Hugging Face resolve URL for one pinned asset.

.PARAMETER Repository
    The repository id, 'owner/name'.

.PARAMETER Revision
    The pinned 40-character commit.

.PARAMETER Name
    The file path inside the repository.

.OUTPUT
    The absolute https URL. Large files redirect to the LFS store, which curl follows.
#>
function Get-PhononAssetUrl {
    param(
        [Parameter(Mandatory)] [string]$Repository,
        [Parameter(Mandatory)] [string]$Revision,
        [Parameter(Mandatory)] [string]$Name
    )

    return "https://huggingface.co/$Repository/resolve/$Revision/$Name"
}

<#
.SYNOPSIS
    Verifies one file against its pinned byte count and SHA-256.

.PARAMETER Path
    The file.

.PARAMETER Bytes
    The pinned byte count.

.PARAMETER Sha256
    The pinned SHA-256.

.PARAMETER Label
    What the file is, so a failure names it rather than only its path.
#>
function Assert-PinnedPhononFile {
    param(
        [Parameter(Mandatory)] [string]$Path,
        [Parameter(Mandatory)] [long]$Bytes,
        [Parameter(Mandatory)] [string]$Sha256,
        [Parameter(Mandatory)] [string]$Label
    )

    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw "$Label is missing: $Path."
    }
    $actual = [long](Get-Item -LiteralPath $Path).Length
    if ($actual -ne $Bytes) {
        throw "$Label is $actual bytes; expected $Bytes."
    }
    $hash = Get-BuildSha256 $Path
    if ($hash -ne $Sha256) {
        throw "$Label hash mismatch: expected $Sha256, found $hash."
    }
}

<#
.SYNOPSIS
    Places one pinned asset at a path, downloading it only when the local copy does not match.

.PARAMETER Uri
    The source URL.

.PARAMETER Path
    The destination file.

.PARAMETER Bytes
    The pinned byte count.

.PARAMETER Sha256
    The pinned SHA-256.

.PARAMETER Label
    What the file is, for the download banner and the failure text.
#>
function Get-PhononAsset {
    param(
        [Parameter(Mandatory)] [string]$Uri,
        [Parameter(Mandatory)] [string]$Path,
        [Parameter(Mandatory)] [long]$Bytes,
        [Parameter(Mandatory)] [string]$Sha256,
        [Parameter(Mandatory)] [string]$Label
    )

    if ((Test-Path -LiteralPath $Path -PathType Leaf) -and
        [long](Get-Item -LiteralPath $Path).Length -eq $Bytes -and
        (Get-BuildSha256 $Path) -eq $Sha256) {
        return
    }
    $directory = Split-Path -Parent $Path
    New-Item -ItemType Directory -Force -Path $directory | Out-Null
    Write-Host "downloading $Label"
    # --max-time is the supplementary in-tool limit; the runner owns the hard deadline.
    # --retry covers the transient TLS and connection failures the Hugging Face edge produces;
    # it retries the request, never a partially written --fail body.
    $curl = Invoke-TreeProcess -FilePath 'curl.exe' -ArgumentList @(
        '-L', '--fail', '--silent', '--show-error', '--retry', '4', '--retry-delay', '3',
        '--max-time', '1800', '-o', "$Path.part", $Uri) `
        -WorkingDirectory $directory -DeadlineSeconds 1860
    if ($curl.ExitCode -ne 0) {
        throw "download of $Label failed with curl exit $($curl.ExitCode)."
    }
    Move-Item -LiteralPath "$Path.part" -Destination $Path -Force
    Assert-PinnedPhononFile -Path $Path -Bytes $Bytes -Sha256 $Sha256 -Label $Label
}

<#
.SYNOPSIS
    Writes the shipped catalog from the cached upstream catalog and asserts both sides.

.DESCRIPTION
    The upstream catalog lists every voice the provider publishes; the bundle ships the pinned
    subset only. Lines are kept in source order and joined with LF, because the staged byte
    count and hash are pinned and depend on that exact framing.

.PARAMETER Pin
    The manifest pin.

.PARAMETER SourcePath
    The cached upstream catalog.

.PARAMETER Destination
    The staged catalog file.
#>
function Write-PhononCatalog {
    param(
        [Parameter(Mandatory)] $Pin,
        [Parameter(Mandatory)] [string]$SourcePath,
        [Parameter(Mandatory)] [string]$Destination
    )

    Assert-PinnedPhononFile -Path $SourcePath -Bytes ([long]$Pin.catalog.source_bytes) `
        -Sha256 ([string]$Pin.catalog.source_sha256) -Label 'Upstream Phonon catalog'
    $voiceIds = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
    foreach ($voice in @($Pin.catalog.voices)) { $voiceIds.Add([string]$voice.voice_id) | Out-Null }
    $lines = [System.Collections.Generic.List[string]]::new()
    foreach ($line in ((Get-Content -LiteralPath $SourcePath -Raw) -split "`n")) {
        $text = $line.TrimEnd("`r")
        if ([string]::IsNullOrWhiteSpace($text)) { continue }
        $entry = $text | ConvertFrom-Json
        if ($voiceIds.Contains([string]$entry.voice_id)) { $lines.Add($text) }
    }
    if ($lines.Count -ne $voiceIds.Count) {
        throw "Staged Phonon catalog carries $($lines.Count) voices; expected $($voiceIds.Count)."
    }
    $text = ($lines -join "`n") + "`n"
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $Destination) | Out-Null
    [System.IO.File]::WriteAllText($Destination, $text, [System.Text.UTF8Encoding]::new($false))
    Assert-PinnedPhononFile -Path $Destination -Bytes ([long]$Pin.catalog.staged_bytes) `
        -Sha256 ([string]$Pin.catalog.staged_sha256) -Label 'Staged Phonon catalog'
    $written = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
    foreach ($line in ((Get-Content -LiteralPath $Destination -Raw) -split "`n")) {
        if ([string]::IsNullOrWhiteSpace($line)) { continue }
        $written.Add([string](($line | ConvertFrom-Json).voice_id)) | Out-Null
    }
    foreach ($voice in @($Pin.catalog.voices)) {
        if (-not $written.Contains([string]$voice.voice_id)) {
            throw "Staged Phonon catalog is missing the pinned voice '$($voice.voice_id)'."
        }
    }
}

<#
.SYNOPSIS
    Builds the verified vendor tree for the pinned Phonon runtime.

.PARAMETER ManifestPath
    Path to build/phonon-manifest.json.

.PARAMETER Downloads
    .work/cache/downloads.

.PARAMETER Vendor
    .work/cache/vendor.

.OUTPUT
    The vendor staged root, $Vendor/phonon, holding ptts.exe, model/, voices.jsonl and voices/.
#>
function Install-PhononBundle {
    param(
        [Parameter(Mandatory)] [string]$ManifestPath,
        [Parameter(Mandatory)] [string]$Downloads,
        [Parameter(Mandatory)] [string]$Vendor
    )

    $pin = Get-PhononPin -ManifestPath $ManifestPath
    New-Item -ItemType Directory -Force -Path $Downloads, $Vendor | Out-Null
    $root = Join-Path $Vendor 'phonon'

    $archiveName = [System.IO.Path]::GetFileName(([uri]$pin.url).AbsolutePath)
    if ([string]::IsNullOrWhiteSpace($archiveName)) {
        throw "Phonon manifest URL does not name an archive: $($pin.url)"
    }
    $archive = Join-Path $Downloads $archiveName
    Get-PhononAsset -Uri ([string]$pin.url) -Path $archive -Bytes ([long]$pin.bytes) `
        -Sha256 ([string]$pin.sha256) -Label "Phonon release archive $archiveName"

    $tool = @($pin.tools)[0]
    $toolPath = Join-Path $root $tool.name
    $toolPresent = (Test-Path -LiteralPath $toolPath -PathType Leaf) -and
    [long](Get-Item -LiteralPath $toolPath).Length -eq [long]$tool.bytes -and
    (Get-BuildSha256 $toolPath) -eq [string]$tool.sha256
    if (-not $toolPresent) {
        $extract = Join-Path $root 'extract'
        if (Test-Path -LiteralPath $extract) { Remove-Item -LiteralPath $extract -Recurse -Force }
        New-Item -ItemType Directory -Force -Path $extract | Out-Null
        Expand-Archive -LiteralPath $archive -DestinationPath $extract -Force
        # The release publishes ptts.exe at the archive root; a nested layout is a named failure
        # rather than a silent skip, so a changed archive shape cannot ship an empty stage.
        $source = Join-Path (Join-Path $extract ([string]$pin.archive_root)) $tool.name
        if (-not (Test-Path -LiteralPath $source -PathType Leaf)) {
            throw "Pinned Phonon archive layout is unexpected: $source is missing after extraction."
        }
        New-Item -ItemType Directory -Force -Path $root | Out-Null
        Copy-Item -LiteralPath $source -Destination $toolPath -Force
        Assert-PinnedPhononFile -Path $toolPath -Bytes ([long]$tool.bytes) `
            -Sha256 ([string]$tool.sha256) -Label "Staged Phonon tool $($tool.name)"
    }

    $modelDir = Join-Path $root ([string]$pin.model.directory)
    New-Item -ItemType Directory -Force -Path $modelDir | Out-Null
    foreach ($file in @($pin.model.files)) {
        Get-PhononAsset -Uri (Get-PhononAssetUrl -Repository ([string]$pin.model.repository) `
                -Revision ([string]$pin.model.revision) -Name ([string]$file.name)) `
            -Path (Join-Path $modelDir ([string]$file.name)) -Bytes ([long]$file.bytes) `
            -Sha256 ([string]$file.sha256) -Label "Phonon model file $($file.name)"
    }

    $catalogSource = Join-Path $Downloads ([string]$pin.catalog.name)
    Get-PhononAsset -Uri (Get-PhononAssetUrl -Repository ([string]$pin.catalog.repository) `
            -Revision ([string]$pin.catalog.revision) -Name ([string]$pin.catalog.name)) `
        -Path $catalogSource -Bytes ([long]$pin.catalog.source_bytes) `
        -Sha256 ([string]$pin.catalog.source_sha256) -Label "Upstream Phonon catalog $($pin.catalog.name)"
    Write-PhononCatalog -Pin $pin -SourcePath $catalogSource -Destination (Join-Path $root ([string]$pin.catalog.name))

    $voiceDir = Join-Path $root ([string]$pin.catalog.directory)
    New-Item -ItemType Directory -Force -Path $voiceDir | Out-Null
    foreach ($voice in @($pin.catalog.voices)) {
        $fileName = [System.IO.Path]::GetFileName(([string]$voice.filename))
        Get-PhononAsset -Uri (Get-PhononAssetUrl -Repository ([string]$pin.catalog.repository) `
                -Revision ([string]$pin.catalog.revision) -Name ([string]$voice.filename)) `
            -Path (Join-Path $voiceDir $fileName) -Bytes ([long]$voice.bytes) `
            -Sha256 ([string]$voice.sha256) -Label "Phonon voice $($voice.voice_id)"
    }
    return $root
}
