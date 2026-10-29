<#
.SYNOPSIS
    Re-verifies a published Phonon stage without network, and publishes one from the vendor tree.

.DESCRIPTION
    Loaded third by build/bundle/PhononBundle.ps1, after the pin validators and the installer.

    Assert-PhononStage is the no-network half: it reads the pin, then proves the staged executable,
    the model directory, the catalog and its tensors, and finally that the staged tree carries
    nothing the pin does not name. Every failure names the file, so a drifted stage cannot pass
    as a byte-count change in some other section.

    Publish-PhononStage is the network half: it installs into the vendor tree, stages a
    deterministic copy under the release, and then runs the same no-network assertions plus one
    execution of the staged tool.
#>

<#
.SYNOPSIS
    Joins a directory and a slash-separated relative file name into a filesystem path.

.PARAMETER Directory
    The base directory.

.PARAMETER Name
    The relative name, '/'-separated.
#>
function Join-PhononRelativePath {
    param(
        [Parameter(Mandatory)] [string]$Directory,
        [Parameter(Mandatory)] [string]$Name
    )

    return Join-Path $Directory ($Name -replace '/', '\')
}

<#
.SYNOPSIS
    Verifies the staged catalog and every tensor it names against the pin.

.PARAMETER CatalogPath
    The staged catalog, <release>/runtime/phonon/voices.jsonl.

.PARAMETER Pin
    The manifest pin.
#>
function Assert-PhononCatalog {
    param(
        [Parameter(Mandatory)] [string]$CatalogPath,
        [Parameter(Mandatory)] $Pin
    )

    Assert-PinnedPhononFile -Path $CatalogPath -Bytes ([long]$Pin.catalog.staged_bytes) `
        -Sha256 ([string]$Pin.catalog.staged_sha256) -Label 'Staged Phonon catalog'
    $base = Split-Path -Parent $CatalogPath
    $entries = @()
    foreach ($line in ((Get-Content -LiteralPath $CatalogPath -Raw) -split "`n")) {
        if ([string]::IsNullOrWhiteSpace($line)) { continue }
        try {
            $entries += , ($line | ConvertFrom-Json)
        } catch {
            throw "Staged Phonon catalog carries an unreadable line in $($CatalogPath): $($_.Exception.Message)"
        }
    }
    $pinned = @($Pin.catalog.voices)
    if ($entries.Count -ne $pinned.Count) {
        throw "Staged Phonon catalog carries $($entries.Count) lines; the manifest pins $($pinned.Count) voices."
    }
    for ($index = 0; $index -lt $pinned.Count; $index++) {
        $voiceId = [string]$pinned[$index].voice_id
        $expected = [string]$pinned[$index].filename
        $entry = $entries[$index]
        if ([string]$entry.filename -ne $expected) {
            throw "Staged Phonon catalog names voice '$([string]$entry.voice_id)' as '$($entry.filename)'; the manifest pins '$expected' for '$voiceId'."
        }
        Assert-PinnedPhononFile -Path (Join-PhononRelativePath -Directory $base -Name $expected) `
            -Bytes ([long]$pinned[$index].bytes) -Sha256 ([string]$pinned[$index].sha256) `
            -Label "Staged Phonon tensor '$expected'"
    }
}

<#
.SYNOPSIS
    Compares one reported version line with the pinned one.

.PARAMETER Line
    The line the staged tool printed.

.PARAMETER Pin
    The manifest pin, whose reported_version is the expected line verbatim.
#>
function Assert-PhononVersionLine {
    param(
        [Parameter(Mandatory)] [AllowEmptyString()] [string]$Line,
        [Parameter(Mandatory)] $Pin
    )

    $trimmed = $Line.Trim()
    if ($trimmed -ne [string]$Pin.reported_version) {
        throw "Staged ptts reports '$trimmed'; the manifest pins '$($Pin.reported_version)'."
    }
}

<#
.SYNOPSIS
    Executes the staged ptts.exe once and proves the pinned version line.

.PARAMETER BinDir
    Directory holding ptts.exe.

.PARAMETER Pin
    The manifest pin.

.PARAMETER TempDir
    Scratch directory for the captured streams.
#>
function Assert-PhononToolsRun {
    param(
        [Parameter(Mandatory)] [string]$BinDir,
        [Parameter(Mandatory)] $Pin,
        [Parameter(Mandatory)] [string]$TempDir
    )

    New-Item -ItemType Directory -Force -Path $TempDir | Out-Null
    $stdout = Join-Path $TempDir 'phonon-version.out'
    $stderr = Join-Path $TempDir 'phonon-version.err'
    $tool = @($Pin.tools)[0]
    $result = Invoke-TreeProcess -FilePath (Join-Path $BinDir ([string]$tool.name)) `
        -ArgumentList @('--version') -WorkingDirectory $BinDir -DeadlineSeconds 120 `
        -StdoutFile $stdout -StderrFile $stderr
    if ($result.ExitCode -ne 0) {
        throw "ptts --version failed with exit $($result.ExitCode): $($result.StdErr)"
    }
    $line = [string](@($result.StdOut -split "`r?`n") | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1)
    if ([string]::IsNullOrWhiteSpace($line)) {
        $line = [string](@($result.StdErr -split "`r?`n") | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1)
    }
    Assert-PhononVersionLine -Line $line -Pin $Pin
}

<#
.SYNOPSIS
    Verifies the staged Phonon runtime against the pin without touching the cache or network.

.PARAMETER ManifestPath
    Path to build/phonon-manifest.json.

.PARAMETER Release
    The published application folder.

.OUTPUT
    The staged directory.
#>
function Assert-PhononStage {
    param(
        [Parameter(Mandatory)] [string]$ManifestPath,
        [Parameter(Mandatory)] [string]$Release
    )

    $pin = Get-PhononPin -ManifestPath $ManifestPath
    $staged = Join-PhononRelativePath -Directory $Release -Name ([string]$pin.staged_path)
    if (-not (Test-Path -LiteralPath $staged -PathType Container)) {
        throw "Staged Phonon directory is missing: $staged. Run build/Invoke-Checks.ps1 -Mode Publish to stage it."
    }
    $tool = @($pin.tools)[0]
    Assert-PinnedPhononFile -Path (Join-Path $staged ([string]$tool.name)) -Bytes ([long]$tool.bytes) `
        -Sha256 ([string]$tool.sha256) -Label "Staged Phonon tool $($tool.name)"

    $modelDir = Join-PhononRelativePath -Directory $staged -Name ([string]$pin.model.directory)
    if (-not (Test-Path -LiteralPath $modelDir -PathType Container)) {
        throw "Staged Phonon model directory is missing: $modelDir."
    }
    $pinnedModel = @($pin.model.files | ForEach-Object { [string]$_.name })
    $stagedModel = @(Get-ChildItem -LiteralPath $modelDir -File | ForEach-Object { $_.Name })
    $extraModel = @($stagedModel | Where-Object { $pinnedModel -notcontains $_ })
    if ($extraModel.Count -gt 0) {
        throw "Staged Phonon model directory carries an unpinned file: $($extraModel[0])."
    }
    foreach ($file in @($pin.model.files)) {
        Assert-PinnedPhononFile -Path (Join-Path $modelDir ([string]$file.name)) -Bytes ([long]$file.bytes) `
            -Sha256 ([string]$file.sha256) -Label "Staged Phonon model file $($file.name)"
    }

    Assert-PhononCatalog -CatalogPath (Join-Path $staged ([string]$pin.catalog.name)) -Pin $pin

    $voiceDir = Join-PhononRelativePath -Directory $staged -Name ([string]$pin.catalog.directory)
    if (-not (Test-Path -LiteralPath $voiceDir -PathType Container)) {
        throw "Staged Phonon voices directory is missing: $voiceDir."
    }
    $pinnedVoices = @($pin.catalog.voices | ForEach-Object { [System.IO.Path]::GetFileName([string]$_.filename) })
    $stagedVoices = @(Get-ChildItem -LiteralPath $voiceDir -File | ForEach-Object { $_.Name })
    $extraVoice = @($stagedVoices | Where-Object { $pinnedVoices -notcontains $_ })
    if ($extraVoice.Count -gt 0) {
        throw "Staged Phonon voices directory carries an unpinned file: $($extraVoice[0])."
    }

    # The tree walk is the rule that catches a file in a directory the pin never mentions, which
    # the per-directory set checks above cannot see.
    $expected = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    $expected.Add([string]$tool.name) | Out-Null
    foreach ($name in $pinnedModel) { $expected.Add([string]$pin.model.directory + '/' + $name) | Out-Null }
    $expected.Add([string]$pin.catalog.name) | Out-Null
    foreach ($name in $pinnedVoices) {
        $expected.Add([string]$pin.catalog.directory + '/' + $name) | Out-Null
    }
    $prefix = [System.IO.Path]::GetFullPath($staged).TrimEnd('\') + '\'
    foreach ($file in @(Get-ChildItem -LiteralPath $staged -Recurse -File)) {
        $relative = $file.FullName.Substring($prefix.Length) -replace '\\', '/'
        if (-not $expected.Contains($relative)) {
            throw "Staged Phonon directory carries an unpinned file: $relative."
        }
    }
    return $staged
}

<#
.SYNOPSIS
    Stages the verified Phonon runtime into the release and proves it there.

.PARAMETER ManifestPath
    Path to build/phonon-manifest.json.

.PARAMETER Downloads
    .work/cache/downloads.

.PARAMETER Vendor
    .work/cache/vendor.

.PARAMETER Release
    The published application folder.

.PARAMETER TempDir
    Scratch directory for the staged tool's captured streams.

.OUTPUT
    An ordered record of what the release now carries, with paths relative to the release.
#>
function Publish-PhononStage {
    param(
        [Parameter(Mandatory)] [string]$ManifestPath,
        [Parameter(Mandatory)] [string]$Downloads,
        [Parameter(Mandatory)] [string]$Vendor,
        [Parameter(Mandatory)] [string]$Release,
        [Parameter(Mandatory)] [string]$TempDir
    )

    $pin = Get-PhononPin -ManifestPath $ManifestPath
    $root = Install-PhononBundle -ManifestPath $ManifestPath -Downloads $Downloads -Vendor $Vendor

    $stagedPath = [string]$pin.staged_path
    $staged = Join-PhononRelativePath -Directory $Release -Name $stagedPath
    # The stage is removed first so the tree walk in Assert-PhononStage judges this publish,
    # never a file a previous publish left behind.
    if (Test-Path -LiteralPath $staged) { Remove-Item -LiteralPath $staged -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $staged | Out-Null

    $tool = @($pin.tools)[0]
    Copy-Item -LiteralPath (Join-Path $root ([string]$tool.name)) -Destination (Join-Path $staged ([string]$tool.name)) -Force

    $modelDir = Join-PhononRelativePath -Directory $staged -Name ([string]$pin.model.directory)
    New-Item -ItemType Directory -Force -Path $modelDir | Out-Null
    $modelFiles = @()
    foreach ($file in @($pin.model.files)) {
        Copy-Item -LiteralPath (Join-Path (Join-PhononRelativePath -Directory $root -Name ([string]$pin.model.directory)) ([string]$file.name)) `
            -Destination (Join-Path $modelDir ([string]$file.name)) -Force
        $modelFiles += $stagedPath + '/' + [string]$pin.model.directory + '/' + [string]$file.name
    }

    Copy-Item -LiteralPath (Join-Path $root ([string]$pin.catalog.name)) -Destination (Join-Path $staged ([string]$pin.catalog.name)) -Force
    $voiceDir = Join-PhononRelativePath -Directory $staged -Name ([string]$pin.catalog.directory)
    New-Item -ItemType Directory -Force -Path $voiceDir | Out-Null
    foreach ($voice in @($pin.catalog.voices)) {
        $name = [System.IO.Path]::GetFileName([string]$voice.filename)
        Copy-Item -LiteralPath (Join-Path (Join-PhononRelativePath -Directory $root -Name ([string]$pin.catalog.directory)) $name) `
            -Destination (Join-Path $voiceDir $name) -Force
    }

    Assert-PhononStage -ManifestPath $ManifestPath -Release $Release | Out-Null
    Assert-PhononToolsRun -BinDir $staged -Pin $pin -TempDir $TempDir

    $executable = Join-Path $staged ([string]$tool.name)
    $catalog = Join-Path $staged ([string]$pin.catalog.name)
    Write-Host "phonon staged: $staged ($($pin.reported_version), $(@($pin.catalog.voices).Count) voices)"
    return [ordered]@{
        version          = [string]$pin.version
        reported_version = [string]$pin.reported_version
        directory        = $stagedPath
        executable       = [ordered]@{
            name   = [string]$tool.name
            path   = $stagedPath + '/' + [string]$tool.name
            bytes  = [long](Get-Item -LiteralPath $executable).Length
            sha256 = Get-BuildSha256 $executable
        }
        model            = [ordered]@{
            directory = $stagedPath + '/' + [string]$pin.model.directory
            files     = $modelFiles
        }
        catalog          = [ordered]@{
            path   = $stagedPath + '/' + [string]$pin.catalog.name
            bytes  = [long](Get-Item -LiteralPath $catalog).Length
            sha256 = Get-BuildSha256 $catalog
            voices = @($pin.catalog.voices).Count
        }
    }
}
