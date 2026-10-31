<#
.SYNOPSIS
    Downloads, verifies, and assembles the pinned Phonon runtime under the vendor cache.

.DESCRIPTION
    Loaded second by build/bundle/PhononBundle.ps1, after the pin validators.

    Every asset is verified twice: once when it lands in the cache (byte count then SHA-256) and
    again when the staged tree is copied into a release. A cache hit is a per-file pin match, so
    a truncated or corrupted download is re-fetched instead of shipped.

    Nothing here downloads at product run time. The vendor tree exists so a publish re-verifies
    without network, and the downloads cache exists so a second publish avoids the wire.

    The pin is a list of components, each a whole staged folder with its own cache root under
    $Vendor/<component id>; every tool, library, model file, catalog and voice tensor is walked
    per component, so a component added to the pin is installed rather than silently skipped.
    Libraries land beside the tools because that is where the runtime loads them from, and they
    are copied and asserted but never executed.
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
    The caller's token for one component asset, or an empty string when none applies.

.DESCRIPTION
    A component archive published by this repository's own workflow lives on a GitHub release, and
    a private repository serves its assets only to an authorized caller. The token is read from
    the environment, never recorded: GH_TOKEN first, then GITHUB_TOKEN, which is what the workflow
    and the gh CLI already export. Every other asset comes from a public host and needs no token.

.PARAMETER Uri
    The asset URL the pin records.
#>
function Get-PhononAssetToken {
    param([Parameter(Mandatory)] [string]$Uri)

    if ($Uri -notmatch '^https://github\.com/') { return '' }
    $token = [string]$env:GH_TOKEN
    if ([string]::IsNullOrWhiteSpace($token)) { $token = [string]$env:GITHUB_TOKEN }
    if ([string]::IsNullOrWhiteSpace($token)) {
        Write-Host "note: $Uri is a private release asset and no GH_TOKEN or GITHUB_TOKEN is set; the download is expected to fail."
    }
    return $token
}

<#
.SYNOPSIS
    Splits a GitHub release asset URL into the repository, tag and file name it names.

.PARAMETER Uri
    A https://github.com/<owner>/<repo>/releases/download/<tag>/<name> URL.

.OUTPUT
    A record with repository, tag and name, or $null when the URL is not a release asset.
#>
function Get-PhononReleaseQuery {
    param([Parameter(Mandatory)] [string]$Uri)

    $match = [regex]::Match($Uri,
        '^https://github\.com/(?<owner>[^/]+)/(?<repo>[^/]+)/releases/download/(?<tag>[^/]+)/(?<name>[^/]+)$')
    if (-not $match.Success) { return $null }
    return [pscustomobject]@{
        repository = "$($match.Groups['owner'].Value)/$($match.Groups['repo'].Value)"
        tag        = $match.Groups['tag'].Value
        name       = $match.Groups['name'].Value
    }
}

<#
.SYNOPSIS
    Resolves the URL and headers one component archive is downloaded from.

.DESCRIPTION
    GitHub serves a private release asset only through the REST asset endpoint; the browser's
    releases/download path answers a bearer token with 404. The pin keeps the human-readable
    download URL, and this function translates it at download time: the release's tag is read with
    the caller's token, the asset carrying the pinned file name is found by name, and the asset's
    own endpoint is returned with the octet-stream accept header curl needs to follow its redirect
    to the storage host.

.PARAMETER Uri
    The asset URL the pin records.

.PARAMETER Token
    The caller's token, already resolved by Get-PhononAssetToken.

.OUTPUT
    A record with the URL to fetch and the curl -H lines it needs.
#>
function Resolve-PhononArchiveSource {
    param(
        [Parameter(Mandatory)] [string]$Uri,
        [string]$Token = ''
    )

    $query = Get-PhononReleaseQuery -Uri $Uri
    if ($null -eq $query -or [string]::IsNullOrWhiteSpace($Token)) {
        return [pscustomobject]@{ uri = $Uri; header = @() }
    }
    $header = @("Authorization: Bearer $Token")
    $releaseUri = "https://api.github.com/repos/$($query.repository)/releases/tags/$($query.tag)"
    $release = Invoke-RestMethod -Uri $releaseUri -Headers @{ Authorization = "Bearer $Token" } -TimeoutSec 120
    $asset = @($release.assets | Where-Object { [string]$_.name -eq $query.name })
    if ($asset.Count -ne 1) {
        throw "release $($query.tag) of $($query.repository) carries $($asset.Count) assets named '$($query.name)'; the pin names one."
    }
    return [pscustomobject]@{
        uri    = "https://api.github.com/repos/$($query.repository)/releases/assets/$($asset[0].id)"
        header = $header + @('Accept: application/octet-stream')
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

.PARAMETER Header
    Curl -H lines the host requires. Empty for a public asset.
#>
function Get-PhononAsset {
    param(
        [Parameter(Mandatory)] [string]$Uri,
        [Parameter(Mandatory)] [string]$Path,
        [Parameter(Mandatory)] [long]$Bytes,
        [Parameter(Mandatory)] [string]$Sha256,
        [Parameter(Mandatory)] [string]$Label,
        [string[]]$Header = @()
    )

    Get-PinnedDownload -Uri $Uri -Path $Path -Label $Label -Sha256 $Sha256 -Bytes $Bytes -Retry 4 `
        -Header $Header | Out-Null
}

<#
.SYNOPSIS
    Writes the shipped catalog from the cached upstream catalog and asserts both sides.

.DESCRIPTION
    The upstream catalog lists every voice the provider publishes; the bundle ships the pinned
    subset only. Lines are kept in source order and joined with LF, because the staged byte
    count and hash are pinned and depend on that exact framing.

.PARAMETER Component
    The component whose catalog is written.

.PARAMETER SourcePath
    The cached upstream catalog.

.PARAMETER Destination
    The staged catalog file.
#>
function Write-PhononCatalog {
    param(
        [Parameter(Mandatory)] $Component,
        [Parameter(Mandatory)] [string]$SourcePath,
        [Parameter(Mandatory)] [string]$Destination
    )

    $label = "component '$([string]$Component.id)'"
    Assert-PinnedPhononFile -Path $SourcePath -Bytes ([long]$Component.catalog.source_bytes) `
        -Sha256 ([string]$Component.catalog.source_sha256) -Label "Upstream Phonon catalog for $label"
    $voiceIds = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
    foreach ($voice in @($Component.catalog.voices)) { $voiceIds.Add([string]$voice.voice_id) | Out-Null }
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
    Assert-PinnedPhononFile -Path $Destination -Bytes ([long]$Component.catalog.staged_bytes) `
        -Sha256 ([string]$Component.catalog.staged_sha256) -Label "Staged Phonon catalog for $label"
    $written = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
    foreach ($line in ((Get-Content -LiteralPath $Destination -Raw) -split "`n")) {
        if ([string]::IsNullOrWhiteSpace($line)) { continue }
        $written.Add([string](($line | ConvertFrom-Json).voice_id)) | Out-Null
    }
    foreach ($voice in @($Component.catalog.voices)) {
        if (-not $written.Contains([string]$voice.voice_id)) {
            throw "Staged Phonon catalog for $label is missing the pinned voice '$($voice.voice_id)'."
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
    An ordered record per component, in pin order: { id, root }, where root is $Vendor/<id> holding
    every tool and library, model/, the catalog, and voices/.
#>
function Install-PhononBundle {
    param(
        [Parameter(Mandatory)] [string]$ManifestPath,
        [Parameter(Mandatory)] [string]$Downloads,
        [Parameter(Mandatory)] [string]$Vendor
    )

    $pin = Get-PhononPin -ManifestPath $ManifestPath
    New-Item -ItemType Directory -Force -Path $Downloads, $Vendor | Out-Null
    $records = @()
    foreach ($component in @($pin.components)) {
        $id = [string]$component.id
        $label = "component '$id'"
        # A component cache is its own folder, so the CPU stage can never inherit another
        # component's runtime DLLs.
        $root = Join-Path $Vendor $id
        New-Item -ItemType Directory -Force -Path $root | Out-Null

        $archiveName = [System.IO.Path]::GetFileName(([uri]$component.url).AbsolutePath)
        if ([string]::IsNullOrWhiteSpace($archiveName)) {
            throw "Phonon manifest URL does not name an archive for $label`: $($component.url)"
        }
        $archive = Join-Path $Downloads $archiveName
        $source = Resolve-PhononArchiveSource -Uri ([string]$component.url) `
            -Token (Get-PhononAssetToken -Uri ([string]$component.url))
        Get-PhononAsset -Uri $source.uri -Path $archive -Bytes ([long]$component.bytes) `
            -Sha256 ([string]$component.sha256) -Label "Phonon $label release archive $archiveName" `
            -Header $source.header

        $tools = @($component.tools)
        $libraries = @($component.libraries)
        $assetsPresent = $true
        foreach ($asset in @($tools) + @($libraries)) {
            $assetPath = Join-Path $root ([string]$asset.name)
            if (-not ((Test-Path -LiteralPath $assetPath -PathType Leaf) -and
                    [long](Get-Item -LiteralPath $assetPath).Length -eq [long]$asset.bytes -and
                    (Get-BuildSha256 $assetPath) -eq [string]$asset.sha256)) {
                $assetsPresent = $false
            }
        }
        if (-not $assetsPresent) {
            # One bad asset means the component's archive is extracted once, then every tool and
            # library is copied and asserted, so a partially populated cache heals in one pass.
            $extract = Join-Path $root 'extract'
            if (Test-Path -LiteralPath $extract) { Remove-Item -LiteralPath $extract -Recurse -Force }
            New-Item -ItemType Directory -Force -Path $extract | Out-Null
            Expand-Archive -LiteralPath $archive -DestinationPath $extract -Force
            foreach ($asset in @($tools) + @($libraries)) {
                # The release publishes its tools and libraries at the archive root; a nested
                # layout is a named failure rather than a silent skip, so a changed archive shape
                # cannot ship an empty stage.
                $source = Join-Path (Join-Path $extract ([string]$component.archive_root)) ([string]$asset.name)
                if (-not (Test-Path -LiteralPath $source -PathType Leaf)) {
                    throw "Pinned Phonon archive layout is unexpected for $label`: $source is missing after extraction."
                }
                $assetPath = Join-Path $root ([string]$asset.name)
                Copy-Item -LiteralPath $source -Destination $assetPath -Force
                Assert-PinnedPhononFile -Path $assetPath -Bytes ([long]$asset.bytes) `
                    -Sha256 ([string]$asset.sha256) -Label "Staged Phonon $label asset $($asset.name)"
            }
            Remove-Item -LiteralPath $extract -Recurse -Force
        }

        $modelDir = Join-Path $root ([string]$component.model.directory)
        New-Item -ItemType Directory -Force -Path $modelDir | Out-Null
        foreach ($file in @($component.model.files)) {
            Get-PhononAsset -Uri (Get-PhononAssetUrl -Repository ([string]$component.model.repository) `
                    -Revision ([string]$component.model.revision) -Name ([string]$file.name)) `
                -Path (Join-Path $modelDir ([string]$file.name)) -Bytes ([long]$file.bytes) `
                -Sha256 ([string]$file.sha256) -Label "Phonon $label model file $($file.name)"
        }

        $catalogSource = Join-Path $Downloads ([string]$component.catalog.name)
        Get-PhononAsset -Uri (Get-PhononAssetUrl -Repository ([string]$component.catalog.repository) `
                -Revision ([string]$component.catalog.revision) -Name ([string]$component.catalog.name)) `
            -Path $catalogSource -Bytes ([long]$component.catalog.source_bytes) `
            -Sha256 ([string]$component.catalog.source_sha256) -Label "Upstream Phonon $label catalog $($component.catalog.name)"
        Write-PhononCatalog -Component $component -SourcePath $catalogSource `
            -Destination (Join-Path $root ([string]$component.catalog.name))

        $voiceDir = Join-Path $root ([string]$component.catalog.directory)
        New-Item -ItemType Directory -Force -Path $voiceDir | Out-Null
        foreach ($voice in @($component.catalog.voices)) {
            $fileName = [System.IO.Path]::GetFileName(([string]$voice.filename))
            Get-PhononAsset -Uri (Get-PhononAssetUrl -Repository ([string]$component.catalog.repository) `
                    -Revision ([string]$component.catalog.revision) -Name ([string]$voice.filename)) `
                -Path (Join-Path $voiceDir $fileName) -Bytes ([long]$voice.bytes) `
                -Sha256 ([string]$voice.sha256) -Label "Phonon $label voice $($voice.voice_id)"
        }

        $records += [ordered]@{ id = $id; root = $root }
    }
    return $records
}
