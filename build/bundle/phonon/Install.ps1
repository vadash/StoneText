<#
.SYNOPSIS
    Downloads and assembles the pinned Phonon runtime under the vendor cache.

.DESCRIPTION
    Loaded second by build/bundle/PhononBundle.ps1, after the pin loader.

    Every asset lands in .work/cache/downloads through Get-BuildDownload, which reuses a file only
    when it already exists. The vendor tree exists so staging copies from disk and a second run
    avoids the wire; nothing here downloads at product run time.

    The pin is a list of components, each a whole staged folder with its own cache root under
    $Vendor/<component id>; every tool, library, model file, catalog and voice tensor is fetched
    per component, so a component added to the pin is installed rather than silently skipped.
    Libraries land beside the tools because that is where the runtime loads them from.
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
    Places one pinned asset at a path, downloading it only when the local copy is absent.

.PARAMETER Uri
    The source URL.

.PARAMETER Path
    The destination file.

.PARAMETER Label
    What the file is, for the download banner and the failure text.

.PARAMETER Header
    Curl -H lines the host requires. Empty for a public asset.
#>
function Get-PhononAsset {
    param(
        [Parameter(Mandatory)] [string]$Uri,
        [Parameter(Mandatory)] [string]$Path,
        [Parameter(Mandatory)] [string]$Label,
        [string[]]$Header = @()
    )

    Get-BuildDownload -Uri $Uri -Path $Path -Label $Label -Header $Header | Out-Null
}

<#
.SYNOPSIS
    Writes the shipped catalog from the cached upstream catalog.

.DESCRIPTION
    The upstream catalog lists every voice the provider publishes; the bundle ships the pinned
    subset only. Lines are kept in source order and joined with LF, so the shipped file is the
    exact bytes the provider's line format implies.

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
    Returns one component's pin record.

.PARAMETER Pin
    The root pin record from Get-PhononPin.

.PARAMETER Component
    The pinned component id, 'cpu' or 'cuda'.
#>
function Get-PhononComponent {
    param(
        [Parameter(Mandatory)] $Pin,
        [Parameter(Mandatory)] [string]$Component
    )

    $records = @($Pin.components | Where-Object { [string]$_.id -eq $Component })
    if ($records.Count -ne 1) {
        throw "Phonon manifest pins $($records.Count) components named '$Component'; expected exactly one."
    }
    return $records[0]
}

<#
.SYNOPSIS
    Materializes one component's vendor tree: tools, libraries, model, catalog and voices.

.PARAMETER Paths
    The build layout record: .Repo, .CacheDownloads and .CacheVendor are read.

.PARAMETER Component
    The pinned component id, 'cpu' or 'cuda'.

.OUTPUT
    The absolute vendor root, $Paths.CacheVendor/<id>.
#>
function Install-PhononUnit {
    param(
        [Parameter(Mandatory)] $Paths,
        [Parameter(Mandatory)] [ValidateSet('cpu', 'cuda')] [string]$Component
    )

    $pin = Get-PhononPin -ManifestPath (Join-Path $Paths.Repo 'build/phonon-manifest.json')
    $pinComponent = Get-PhononComponent -Pin $pin -Component $Component
    $label = "component '$Component'"

    # A component cache is its own folder, so the CPU stage can never inherit another
    # component's runtime DLLs.
    $root = Join-Path $Paths.CacheVendor $Component
    New-Item -ItemType Directory -Force -Path $root, $Paths.CacheDownloads | Out-Null

    $archiveName = [System.IO.Path]::GetFileName(([uri]$pinComponent.url).AbsolutePath)
    if ([string]::IsNullOrWhiteSpace($archiveName)) {
        throw "Phonon manifest URL does not name an archive for $label`: $($pinComponent.url)"
    }
    $archive = Join-Path $Paths.CacheDownloads $archiveName
    $source = Resolve-PhononArchiveSource -Uri ([string]$pinComponent.url) `
        -Token (Get-PhononAssetToken -Uri ([string]$pinComponent.url))
    Get-PhononAsset -Uri $source.uri -Path $archive -Label "Phonon $label release archive $archiveName" `
        -Header $source.header

    $assets = @($pinComponent.tools) + @($pinComponent.libraries)
    $assetsPresent = $true
    foreach ($asset in $assets) {
        if (-not (Test-Path -LiteralPath (Join-Path $root ([string]$asset.name)) -PathType Leaf)) {
            $assetsPresent = $false
            break
        }
    }
    if (-not $assetsPresent) {
        $extract = Join-Path $root 'extract'
        if (Test-Path -LiteralPath $extract) { Remove-Item -LiteralPath $extract -Recurse -Force }
        New-Item -ItemType Directory -Force -Path $extract | Out-Null
        Expand-Archive -LiteralPath $archive -DestinationPath $extract -Force
        foreach ($asset in $assets) {
            # The release publishes its tools and libraries at the archive root; a nested layout
            # is a named failure rather than a silent skip, so a changed archive shape cannot
            # ship an empty stage.
            $assetSource = Join-Path (Join-Path $extract ([string]$pinComponent.archive_root)) ([string]$asset.name)
            if (-not (Test-Path -LiteralPath $assetSource -PathType Leaf)) {
                throw "Pinned Phonon archive layout is unexpected for $label`: $assetSource is missing after extraction."
            }
            Copy-Item -LiteralPath $assetSource -Destination (Join-Path $root ([string]$asset.name)) -Force
        }
        Remove-Item -LiteralPath $extract -Recurse -Force
    }

    $modelDir = Join-Path $root ([string]$pinComponent.model.directory)
    New-Item -ItemType Directory -Force -Path $modelDir | Out-Null
    foreach ($file in @($pinComponent.model.files)) {
        Get-PhononAsset -Uri (Get-PhononAssetUrl -Repository ([string]$pinComponent.model.repository) `
                -Revision ([string]$pinComponent.model.revision) -Name ([string]$file.name)) `
            -Path (Join-Path $modelDir ([string]$file.name)) -Label "Phonon $label model file $($file.name)"
    }

    $catalogSource = Join-Path $Paths.CacheDownloads ([string]$pinComponent.catalog.name)
    Get-PhononAsset -Uri (Get-PhononAssetUrl -Repository ([string]$pinComponent.catalog.repository) `
            -Revision ([string]$pinComponent.catalog.revision) -Name ([string]$pinComponent.catalog.name)) `
        -Path $catalogSource -Label "Upstream Phonon $label catalog $($pinComponent.catalog.name)"
    Write-PhononCatalog -Component $pinComponent -SourcePath $catalogSource `
        -Destination (Join-Path $root ([string]$pinComponent.catalog.name))

    $voiceDir = Join-Path $root ([string]$pinComponent.catalog.directory)
    New-Item -ItemType Directory -Force -Path $voiceDir | Out-Null
    foreach ($voice in @($pinComponent.catalog.voices)) {
        $fileName = [System.IO.Path]::GetFileName(([string]$voice.filename))
        Get-PhononAsset -Uri (Get-PhononAssetUrl -Repository ([string]$pinComponent.catalog.repository) `
                -Revision ([string]$pinComponent.catalog.revision) -Name ([string]$voice.filename)) `
            -Path (Join-Path $voiceDir $fileName) -Label "Phonon $label voice $($voice.voice_id)"
    }

    return $root
}

<#
.SYNOPSIS
    Copies one component's vendor tree to its pinned staged path under an assembled bundle.

.PARAMETER Paths
    The build layout record: .Repo and .CacheVendor are read.

.PARAMETER Component
    The pinned component id, 'cpu' or 'cuda'.

.PARAMETER Destination
    The application folder being assembled.

.OUTPUT
    The absolute staged directory.
#>
function Copy-PhononTree {
    param(
        [Parameter(Mandatory)] $Paths,
        [Parameter(Mandatory)] [ValidateSet('cpu', 'cuda')] [string]$Component,
        [Parameter(Mandatory)] [string]$Destination
    )

    $root = Install-PhononUnit -Paths $Paths -Component $Component
    $pin = Get-PhononPin -ManifestPath (Join-Path $Paths.Repo 'build/phonon-manifest.json')
    $pinComponent = Get-PhononComponent -Pin $pin -Component $Component
    $staged = Join-Path $Destination (([string]$pinComponent.staged_path) -replace '/', '\')
    New-Item -ItemType Directory -Force -Path $staged | Out-Null

    # The extract directory is the install scratch, never part of the component tree.
    $entries = @(Get-ChildItem -LiteralPath $root -Force | Where-Object { $_.Name -ne 'extract' })
    foreach ($entry in $entries) {
        Copy-Item -LiteralPath $entry.FullName -Destination $staged -Recurse -Force
    }
    return $staged
}
