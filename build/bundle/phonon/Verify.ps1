<#
.SYNOPSIS
    Re-verifies every published Phonon component without network, and publishes them from the
    vendor tree.

.DESCRIPTION
    Loaded third by build/bundle/PhononBundle.ps1, after the pin validators and the installer.

    Assert-PhononStage is the no-network half: it reads the pin, then proves each component's
    staged tools, libraries, model directory, catalog and its tensors, and finally that each
    component's staged tree carries nothing that component does not name. A component staged
    inside another's folder is expected there, so the tree walk skips files under a strictly
    nested staged path and the nested component's own walk proves them. Every failure names the
    component and the file, so a drifted stage cannot pass as a byte-count change in some other
    section.

    Publish-PhononStage is the network half: it installs into the vendor tree, stages a
    deterministic copy of every component under the release, and then runs the same no-network
    assertions plus one execution of every staged tool per component. Libraries are copied and
    recorded but never executed.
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
    Verifies the staged catalog and every tensor it names against the component pin.

.PARAMETER CatalogPath
    The staged catalog, <release>/<component staged_path>/voices.jsonl.

.PARAMETER Component
    The component whose catalog and voices are judged.
#>
function Assert-PhononCatalog {
    param(
        [Parameter(Mandatory)] [string]$CatalogPath,
        [Parameter(Mandatory)] $Component
    )

    $label = "component '$([string]$Component.id)'"
    Assert-PinnedPhononFile -Path $CatalogPath -Bytes ([long]$Component.catalog.staged_bytes) `
        -Sha256 ([string]$Component.catalog.staged_sha256) -Label "Staged Phonon $label catalog"
    $base = Split-Path -Parent $CatalogPath
    $entries = @()
    foreach ($line in ((Get-Content -LiteralPath $CatalogPath -Raw) -split "`n")) {
        if ([string]::IsNullOrWhiteSpace($line)) { continue }
        try {
            $entries += , ($line | ConvertFrom-Json)
        } catch {
            throw "Staged Phonon $label catalog carries an unreadable line in $($CatalogPath): $($_.Exception.Message)"
        }
    }
    $pinned = @($Component.catalog.voices)
    if ($entries.Count -ne $pinned.Count) {
        throw "Staged Phonon $label catalog carries $($entries.Count) lines; the manifest pins $($pinned.Count) voices."
    }
    for ($index = 0; $index -lt $pinned.Count; $index++) {
        $voiceId = [string]$pinned[$index].voice_id
        $expected = [string]$pinned[$index].filename
        $entry = $entries[$index]
        if ([string]$entry.filename -ne $expected) {
            throw "Staged Phonon $label catalog names voice '$([string]$entry.voice_id)' as '$($entry.filename)'; the manifest pins '$expected' for '$voiceId'."
        }
        Assert-PinnedPhononFile -Path (Join-PhononRelativePath -Directory $base -Name $expected) `
            -Bytes ([long]$pinned[$index].bytes) -Sha256 ([string]$pinned[$index].sha256) `
            -Label "Staged Phonon $label tensor '$expected'"
    }
}

<#
.SYNOPSIS
    Compares one reported version line with the component's pinned one.

.PARAMETER Line
    The line the staged tool printed.

.PARAMETER Component
    The component whose reported_version is the expected line verbatim.
#>
function Assert-PhononVersionLine {
    param(
        [Parameter(Mandatory)] [AllowEmptyString()] [string]$Line,
        [Parameter(Mandatory)] $Component
    )

    $label = "component '$([string]$Component.id)'"
    $trimmed = $Line.Trim()
    if ($trimmed -ne [string]$Component.reported_version) {
        throw "Staged Phonon $label tool reports '$trimmed'; the manifest pins '$($Component.reported_version)'."
    }
}

<#
.SYNOPSIS
    Executes every staged tool once and proves the component's pinned version line.

.PARAMETER BinDir
    The component's staged directory, holding its tools.

.PARAMETER Component
    The component whose tools are run.

.PARAMETER TempDir
    Scratch directory for the captured streams.
#>
function Assert-PhononToolsRun {
    param(
        [Parameter(Mandatory)] [string]$BinDir,
        [Parameter(Mandatory)] $Component,
        [Parameter(Mandatory)] [string]$TempDir
    )

    New-Item -ItemType Directory -Force -Path $TempDir | Out-Null
    $id = [string]$Component.id
    foreach ($tool in @($Component.tools)) {
        $name = [string]$tool.name
        $stem = "$id-$($name -replace '[^A-Za-z0-9._-]', '_')"
        $stdout = Join-Path $TempDir "phonon-$stem-version.out"
        $stderr = Join-Path $TempDir "phonon-$stem-version.err"
        $result = Invoke-TreeProcess -FilePath (Join-Path $BinDir $name) `
            -ArgumentList @('--version') -WorkingDirectory $BinDir -DeadlineSeconds 120 `
            -StdoutFile $stdout -StderrFile $stderr
        if ($result.ExitCode -ne 0) {
            throw "Phonon component '$id' tool '$name' --version failed with exit $($result.ExitCode): $($result.StdErr)"
        }
        $line = [string](@($result.StdOut -split "`r?`n") | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1)
        if ([string]::IsNullOrWhiteSpace($line)) {
            $line = [string](@($result.StdErr -split "`r?`n") | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1)
        }
        Assert-PhononVersionLine -Line $line -Component $Component
    }
}

<#
.SYNOPSIS
    Verifies every staged Phonon component against the pin without touching the cache or network.

.PARAMETER ManifestPath
    Path to build/phonon-manifest.json.

.PARAMETER Release
    The published application folder.

.OUTPUT
    The components' staged directories, in pin order.
#>
function Assert-PhononStage {
    param(
        [Parameter(Mandatory)] [string]$ManifestPath,
        [Parameter(Mandatory)] [string]$Release
    )

    $pin = Get-PhononPin -ManifestPath $ManifestPath
    $stagedDirs = @()
    foreach ($component in @($pin.components)) {
        $id = [string]$component.id
        $label = "component '$id'"
        $staged = Join-PhononRelativePath -Directory $Release -Name ([string]$component.staged_path)
        if (-not (Test-Path -LiteralPath $staged -PathType Container)) {
            throw "Staged Phonon directory for $label is missing: $staged. Run build/Invoke-Checks.ps1 -Mode Publish -Manual to stage it."
        }

        foreach ($tool in @($component.tools)) {
            Assert-PinnedPhononFile -Path (Join-Path $staged ([string]$tool.name)) -Bytes ([long]$tool.bytes) `
                -Sha256 ([string]$tool.sha256) -Label "Staged Phonon $label tool $($tool.name)"
        }
        foreach ($library in @($component.libraries)) {
            Assert-PinnedPhononFile -Path (Join-Path $staged ([string]$library.name)) -Bytes ([long]$library.bytes) `
                -Sha256 ([string]$library.sha256) -Label "Staged Phonon $label library $($library.name)"
        }

        $modelDir = Join-PhononRelativePath -Directory $staged -Name ([string]$component.model.directory)
        if (-not (Test-Path -LiteralPath $modelDir -PathType Container)) {
            throw "Staged Phonon $label model directory is missing: $modelDir."
        }
        $pinnedModel = @($component.model.files | ForEach-Object { [string]$_.name })
        $stagedModel = @(Get-ChildItem -LiteralPath $modelDir -File | ForEach-Object { $_.Name })
        $extraModel = @($stagedModel | Where-Object { $pinnedModel -notcontains $_ })
        if ($extraModel.Count -gt 0) {
            throw "Staged Phonon $label model directory carries an unpinned file: $($extraModel[0])."
        }
        foreach ($file in @($component.model.files)) {
            Assert-PinnedPhononFile -Path (Join-Path $modelDir ([string]$file.name)) -Bytes ([long]$file.bytes) `
                -Sha256 ([string]$file.sha256) -Label "Staged Phonon $label model file $($file.name)"
        }

        Assert-PhononCatalog -CatalogPath (Join-Path $staged ([string]$component.catalog.name)) -Component $component

        $voiceDir = Join-PhononRelativePath -Directory $staged -Name ([string]$component.catalog.directory)
        if (-not (Test-Path -LiteralPath $voiceDir -PathType Container)) {
            throw "Staged Phonon $label voices directory is missing: $voiceDir."
        }
        $pinnedVoices = @($component.catalog.voices | ForEach-Object { [System.IO.Path]::GetFileName([string]$_.filename) })
        $stagedVoices = @(Get-ChildItem -LiteralPath $voiceDir -File | ForEach-Object { $_.Name })
        $extraVoice = @($stagedVoices | Where-Object { $pinnedVoices -notcontains $_ })
        if ($extraVoice.Count -gt 0) {
            throw "Staged Phonon $label voices directory carries an unpinned file: $($extraVoice[0])."
        }

        # The tree walk is the rule that catches a file in a directory the pin never mentions,
        # which the per-directory set checks above cannot see. A component may stage inside
        # another's folder, so files under a strictly nested staged path belong to that nested
        # component and its own walk proves them.
        $ownPath = (([string]$component.staged_path) -replace '\\', '/').TrimEnd('/')
        $nestedPrefixes = @()
        foreach ($other in @($pin.components)) {
            $otherPath = (([string]$other.staged_path) -replace '\\', '/').TrimEnd('/')
            if ($otherPath.StartsWith($ownPath + '/', [System.StringComparison]::OrdinalIgnoreCase)) {
                $nestedPrefixes += $otherPath.Substring($ownPath.Length).TrimStart('/') + '/'
            }
        }
        $expected = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
        foreach ($tool in @($component.tools)) { $expected.Add([string]$tool.name) | Out-Null }
        foreach ($library in @($component.libraries)) { $expected.Add([string]$library.name) | Out-Null }
        foreach ($name in $pinnedModel) { $expected.Add([string]$component.model.directory + '/' + $name) | Out-Null }
        $expected.Add([string]$component.catalog.name) | Out-Null
        foreach ($name in $pinnedVoices) {
            $expected.Add([string]$component.catalog.directory + '/' + $name) | Out-Null
        }
        $prefix = [System.IO.Path]::GetFullPath($staged).TrimEnd('\') + '\'
        foreach ($file in @(Get-ChildItem -LiteralPath $staged -Recurse -File)) {
            $relative = $file.FullName.Substring($prefix.Length) -replace '\\', '/'
            if ($expected.Contains($relative)) { continue }
            $nested = $false
            foreach ($nestedPrefix in $nestedPrefixes) {
                if ($relative.StartsWith($nestedPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
                    $nested = $true
                    break
                }
            }
            if (-not $nested) {
                throw "Staged Phonon $label directory carries an unpinned file: $relative."
            }
        }
        $stagedDirs += $staged
    }
    return $stagedDirs
}

<#
.SYNOPSIS
    Stages every verified Phonon component into the release and proves it there.

.PARAMETER ManifestPath
    Path to build/phonon-manifest.json.

.PARAMETER Downloads
    .work/cache/downloads.

.PARAMETER Vendor
    .work/cache/vendor.

.PARAMETER Release
    The published application folder.

.PARAMETER TempDir
    Scratch directory for the staged tools' captured streams.

.OUTPUT
    [ordered]@{ components = @(...) }: one record per component, in pin order, with id, version,
    reported_version, directory, tools, libraries, model and catalog; every path is relative to
    the release.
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
    $installed = @{}
    foreach ($record in @(Install-PhononBundle -ManifestPath $ManifestPath -Downloads $Downloads -Vendor $Vendor)) {
        $installed[[string]$record.id] = [string]$record.root
    }

    $records = @()
    $stagedById = @{}
    foreach ($component in @($pin.components)) {
        $id = [string]$component.id
        $label = "component '$id'"
        if (-not $installed.ContainsKey($id)) {
            throw "Phonon installer returned no vendor root for $label."
        }
        $root = $installed[$id]
        $stagedPath = [string]$component.staged_path
        $staged = Join-PhononRelativePath -Directory $Release -Name $stagedPath
        # The stage is removed first so the tree walk in Assert-PhononStage judges this publish,
        # never a file a previous publish left behind.
        if (Test-Path -LiteralPath $staged) { Remove-Item -LiteralPath $staged -Recurse -Force }
        New-Item -ItemType Directory -Force -Path $staged | Out-Null

        $toolRecords = @()
        foreach ($tool in @($component.tools)) {
            $name = [string]$tool.name
            Copy-Item -LiteralPath (Join-Path $root $name) -Destination (Join-Path $staged $name) -Force
            $executable = Join-Path $staged $name
            $toolRecords += [ordered]@{
                name   = $name
                path   = $stagedPath + '/' + $name
                bytes  = [long](Get-Item -LiteralPath $executable).Length
                sha256 = Get-BuildSha256 $executable
            }
        }

        $libraryRecords = @()
        foreach ($library in @($component.libraries)) {
            $name = [string]$library.name
            Copy-Item -LiteralPath (Join-Path $root $name) -Destination (Join-Path $staged $name) -Force
            $stagedLibrary = Join-Path $staged $name
            $libraryRecords += [ordered]@{
                name   = $name
                path   = $stagedPath + '/' + $name
                bytes  = [long](Get-Item -LiteralPath $stagedLibrary).Length
                sha256 = Get-BuildSha256 $stagedLibrary
            }
        }

        $modelDir = Join-PhononRelativePath -Directory $staged -Name ([string]$component.model.directory)
        New-Item -ItemType Directory -Force -Path $modelDir | Out-Null
        $modelDirFromVendor = Join-PhononRelativePath -Directory $root -Name ([string]$component.model.directory)
        $modelFiles = @()
        foreach ($file in @($component.model.files)) {
            Copy-Item -LiteralPath (Join-Path $modelDirFromVendor ([string]$file.name)) `
                -Destination (Join-Path $modelDir ([string]$file.name)) -Force
            $modelFiles += $stagedPath + '/' + [string]$component.model.directory + '/' + [string]$file.name
        }

        Copy-Item -LiteralPath (Join-Path $root ([string]$component.catalog.name)) `
            -Destination (Join-Path $staged ([string]$component.catalog.name)) -Force
        $voiceDir = Join-PhononRelativePath -Directory $staged -Name ([string]$component.catalog.directory)
        New-Item -ItemType Directory -Force -Path $voiceDir | Out-Null
        $voiceDirFromVendor = Join-PhononRelativePath -Directory $root -Name ([string]$component.catalog.directory)
        foreach ($voice in @($component.catalog.voices)) {
            $name = [System.IO.Path]::GetFileName([string]$voice.filename)
            Copy-Item -LiteralPath (Join-Path $voiceDirFromVendor $name) -Destination (Join-Path $voiceDir $name) -Force
        }

        $catalog = Join-Path $staged ([string]$component.catalog.name)
        $records += [ordered]@{
            id               = $id
            version          = [string]$component.version
            reported_version = [string]$component.reported_version
            directory        = $stagedPath
            tools            = @($toolRecords)
            libraries        = @($libraryRecords | Sort-Object -Property { $_.path })
            model            = [ordered]@{
                directory = $stagedPath + '/' + [string]$component.model.directory
                files     = @($modelFiles)
            }
            catalog          = [ordered]@{
                path   = $stagedPath + '/' + [string]$component.catalog.name
                bytes  = [long](Get-Item -LiteralPath $catalog).Length
                sha256 = Get-BuildSha256 $catalog
                voices = @($component.catalog.voices).Count
            }
        }
        $stagedById[$id] = $staged
    }

    Assert-PhononStage -ManifestPath $ManifestPath -Release $Release | Out-Null
    foreach ($component in @($pin.components)) {
        $id = [string]$component.id
        Assert-PhononToolsRun -BinDir $stagedById[$id] -Component $component -TempDir $TempDir
    }
    foreach ($record in $records) {
        Write-Host "phonon staged: $($record.directory) ($($record.id), $($record.reported_version), $($record.catalog.voices) voices)"
    }
    return [ordered]@{ components = @($records) }
}
