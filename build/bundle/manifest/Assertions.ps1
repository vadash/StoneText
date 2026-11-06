<#
.SYNOPSIS
    The fast verifier entry point: one size-plus-mtime pass over the release.

.DESCRIPTION
    Loaded by build/bundle/BundleManifest.ps1 after VerifySections.ps1. Assert-BundleManifest opens this part's
    list and is the one function callers dot the parent for: it reloads or accepts the manifest, checks
    the schema version, collects one Get-BundleDiskIndex enumeration plus the mtime sidecar, and derives
    everything else from that in-memory index. A recorded file whose size and sidecar mtime both match
    passes with zero hashes; only a new, size-changed, or mtime-changed path is hashed, and only that one
    file. Missing and extra paths are named by set comparison of index paths against recorded paths.

    Any mtime difference from the sidecar means the file is hashed: NTFS round-trips
    LastWriteTimeUtc exactly through the sidecar round-trip strings, so exact match hides
    no real drift (ADR-0055). A same-length byte swap with a preserved mtime passes silently;
    recovery is nuke-and-relink, never content heuristics.
#>

<#
.SYNOPSIS
    Re-verifies a recorded bundle manifest against the release folder on disk.

.DESCRIPTION
    One Get-BundleDiskIndex enumeration plus the mtime sidecar feed every check: the spec 15.2 layout
    table and kinds, the machine-state, ffplay, development-virtualenv and .pth evidence, the
    config.json contract, the interpreter, package, model, FFmpeg and Phonon sets, the whole-tree set
    against every recorded path, the per-file fast rule, and the tree totals. A recorded file whose
    size and sidecar mtime both match passes with zero hashes; only a new, size-changed, or
    mtime-changed path is hashed, and only that one file. A vendored tree file the manifest does not
    record pin-by-pin is verified against its own RECORD entry, and only when its mtime changed.

    Every failure names the concrete path and what disagreed.

.PARAMETER Release
    The published application folder.

.PARAMETER ManifestPath
    Path to <release>/bundle-manifest.json, or an already-parsed manifest object.

.OUTPUT
    The verified manifest object.
#>
function Assert-BundleManifest {
    param(
        [Parameter(Mandatory)] [string]$Release,
        [Parameter(Mandatory)] $ManifestPath
    )

    $manifest = if ($ManifestPath -is [string]) {
        if (-not (Test-Path -LiteralPath $ManifestPath -PathType Leaf)) {
            throw "bundle manifest is missing: $ManifestPath"
        }
        Get-Content -LiteralPath $ManifestPath -Raw | ConvertFrom-Json
    } else {
        $ManifestPath
    }

    if ([int]$manifest.schema_version -ne $script:BundleManifestSchemaVersion) {
        throw "bundle manifest schema_version $($manifest.schema_version) is not $($script:BundleManifestSchemaVersion); this verifier cannot read it."
    }

    $diskIndex = @(Get-BundleDiskIndex -Release $Release)
    $sidecarPath = if ($ManifestPath -is [string]) {
        $sidecarDir = Split-Path -Parent ([string]$ManifestPath)
        if ($sidecarDir) { Join-Path $sidecarDir $script:BundleMtimeSidecarFileName } else { Join-Path $Release $script:BundleMtimeSidecarFileName }
    } else {
        Join-Path $Release $script:BundleMtimeSidecarFileName
    }
    $sidecar = Read-BundleMtimeSidecar -Path $sidecarPath
    $sidecarMtimes = @{}
    foreach ($property in @($sidecar.files.PSObject.Properties)) {
        $sidecarMtimes[$property.Name] = $property.Value
    }

    # The manifest and the sidecar describe the tree, so both stay out of every set, total and
    # file check below, on the verify side exactly as on the write side.
    $diskPaths = @($diskIndex | Where-Object {
            $_.path -ne $script:BundleManifestFileName -and $_.path -ne $script:BundleMtimeSidecarFileName
        } | ForEach-Object { [string]$_.path } | Sort-Object)
    $diskByPath = @{}
    foreach ($entry in $diskIndex) { $diskByPath[[string]$entry.path] = $entry }

    # Every directory the index implies, so a required directory is a set lookup, not a walk. A
    # directory left empty by a deletion implies nothing, so the table loop stats exactly those
    # paths as a fallback rather than re-walking the tree.
    $diskDirs = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
    foreach ($path in $diskPaths) {
        $slash = $path.IndexOf('/')
        while ($slash -ge 0) {
            [void]$diskDirs.Add($path.Substring(0, $slash))
            $slash = $path.IndexOf('/', $slash + 1)
        }
    }

    $recordMap = Get-BundleVerifyRecordMap -Manifest $manifest
    $layoutState = Assert-BundleVerifyLayout -Release $Release -Manifest $manifest `
        -DiskPaths $diskPaths -DiskByPath $diskByPath -DiskDirs $diskDirs
    $table = @($layoutState.table)
    $interpreters = @($layoutState.interpreters)

    # --- interpreters: ._pth text plus canonical contract --------------------------------
    # The ._pth files are four-line contracts, so their text is always read; their hash is
    # mtime-gated in the fast loop below.
    foreach ($interpreter in $interpreters) {
        $label = "$($interpreter.name) interpreter"
        $pthRelative = [string]$interpreter.pth_path
        if (-not $diskByPath.ContainsKey($pthRelative)) {
            throw "$label ._pth is missing: $pthRelative"
        }
        $pthFull = Get-BundleFullPath -Release $Release -Relative $pthRelative
        $recordedLines = @($interpreter.pth_lines | ForEach-Object { [string]$_ })
        $onDiskLines = [System.Collections.Generic.List[string]]::new()
        foreach ($line in @([System.IO.File]::ReadAllLines($pthFull))) {
            if ($line.Trim().Length -eq 0) { continue }
            $onDiskLines.Add([string]$line)
        }
        if ($onDiskLines.Count -ne $recordedLines.Count) {
            throw "$label ._pth $pthRelative has $($onDiskLines.Count) lines on disk, the bundle manifest records $($recordedLines.Count)."
        }
        for ($i = 0; $i -lt $recordedLines.Count; $i++) {
            if ($onDiskLines[$i] -cne $recordedLines[$i]) {
                throw "$label ._pth $pthRelative line $($i + 1) is '$($onDiskLines[$i])' on disk, the bundle manifest records '$($recordedLines[$i])'."
            }
        }
        $expectedPth = "runtime/$($interpreter.name)/python312._pth"
        if ($pthRelative -ne $expectedPth) {
            throw "$label ._pth is recorded at $pthRelative; the bundle layout puts it at $expectedPth."
        }
        if (-not (Test-BundleCanonicalPthLines -Runtime ([string]$interpreter.name) -Lines $recordedLines)) {
            $canonical = @(Get-BundleCanonicalPthLines -Runtime ([string]$interpreter.name)) -join ' / '
            throw ("$label ._pth $pthRelative is recorded as '$($recordedLines -join ' / ')', which is not the " +
                "canonical four lines for the $($interpreter.name) runtime: '$canonical'.")
        }
    }

    # --- packages: dist-info sets from the index -----------------------------------------
    $sections = $manifest.packages
    if ($null -eq $sections) { throw 'the bundle manifest records no vendored packages.' }
    $recordEntries = @{}
    foreach ($property in @($sections.PSObject.Properties)) {
        $runtime = $property.Name
        $packages = @($property.Value)
        if ($packages.Count -lt 1) { throw "the bundle manifest records no packages for the $runtime runtime." }
        $packagesRelative = "runtime/$runtime/packages"
        if (-not $diskDirs.Contains($packagesRelative)) {
            throw "the $runtime vendored packages root is missing: $packagesRelative"
        }
        $recordedDirs = @($packages | ForEach-Object { Get-BundlePathLeaf ([string]$_.path) } | Sort-Object -Unique)
        $onDiskDirs = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
        foreach ($path in (Get-BundleVerifySubset -Paths $diskPaths -Prefix "$packagesRelative/")) {
            $rest = $path.Substring($packagesRelative.Length + 1)
            $slash = $rest.IndexOf('/')
            if ($slash -lt 0) { continue }
            $leaf = $rest.Substring(0, $slash)
            if ($leaf -like '*.dist-info') { [void]$onDiskDirs.Add($leaf) }
        }
        Assert-BundleSet -Label "$runtime vendored distributions" -Recorded $recordedDirs -OnDisk @($onDiskDirs | Sort-Object)
        $patchedRelative = @($manifest.patches | ForEach-Object { @($_.targets) } | ForEach-Object { [string]$_.path } |
                Where-Object { $_.StartsWith("$packagesRelative/", [System.StringComparison]::Ordinal) } |
                ForEach-Object { $_.Substring($packagesRelative.Length + 1) })
        foreach ($entry in (Get-BundleVerifyRecordEntries -Release $Release -PackagesRelative $packagesRelative -Paths $diskPaths -PatchedRelative $patchedRelative).GetEnumerator()) {
            $recordEntries[$entry.Key] = $entry.Value
        }
    }

    # --- patches -------------------------------------------------------------------------
    $patches = @($manifest.patches)
    if ($patches.Count -lt 1) { throw 'the bundle manifest records no owned patches.' }
    foreach ($patch in $patches) {
        if (@($patch.targets).Count -lt 1) { throw "the bundle manifest records owned patch $($patch.source) with no targets." }
    }

    $refPaths = @(Assert-BundleVerifyModels -Release $Release -Manifest $manifest `
            -DiskPaths $diskPaths -DiskByPath $diskByPath -DiskDirs $diskDirs)
    # --- Phonon ------------------------------------------------------------------------------
    $phononSection = $manifest.phonon
    if ($null -eq $phononSection) {
        throw 'the bundle manifest records no Phonon components; re-publish the bundle manifest.'
    }
    $components = @($phononSection.components)
    if ($components.Count -lt 1) {
        throw 'the bundle manifest records no Phonon components; re-publish the bundle manifest.'
    }
    $ids = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
    $directories = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($component in $components) {
        $id = [string]$component.id
        if ([string]::IsNullOrWhiteSpace($id)) {
            throw 'the bundle manifest records a Phonon component with no id; re-publish the bundle manifest.'
        }
        $label = "Phonon component '$id'"
        if (-not $ids.Add($id)) { throw "the bundle manifest records the Phonon component '$id' twice." }
        if ([string]::IsNullOrWhiteSpace([string]$component.version)) {
            throw "$label records no version."
        }
        if ([string]::IsNullOrWhiteSpace([string]$component.reported_version)) {
            throw "$label records no reported_version."
        }
        $componentDirectory = [string]$component.directory
        if ([string]::IsNullOrWhiteSpace($componentDirectory)) { throw "$label records no directory." }
        if (-not $directories.Add($componentDirectory)) {
            throw "the bundle manifest records the Phonon staged directory $componentDirectory for more than one component."
        }

        $componentTools = @($component.tools)
        if ($componentTools.Count -lt 1) { throw "$label records no tools." }
        $toolNames = [System.Collections.Generic.List[string]]::new()
        foreach ($tool in $componentTools) {
            $name = [string]$tool.name
            if ([string]::IsNullOrWhiteSpace($name)) { throw "$label records a tool with no name." }
            $expectedPath = "$componentDirectory/$name"
            if ([string]$tool.path -ne $expectedPath) {
                throw "$label records the tool $name at $($tool.path); the stage puts it at $expectedPath."
            }
            $toolNames.Add($name)
        }

        $libraryNames = [System.Collections.Generic.List[string]]::new()
        foreach ($library in @($component.libraries)) {
            $name = [string]$library.name
            if ([string]::IsNullOrWhiteSpace($name)) { throw "$label records a library with no name." }
            if ($toolNames -contains $name) {
                throw "$label records $name as both a tool and a library; they cannot share $componentDirectory/$name."
            }
            $expectedPath = "$componentDirectory/$name"
            if ([string]$library.path -ne $expectedPath) {
                throw "$label records the library $name at $($library.path); the stage puts it at $expectedPath."
            }
            $libraryNames.Add($name)
        }

        $model = $component.model
        if ($null -eq $model) { throw "$label records no model." }
        $modelDirectory = [string]$model.directory
        if ([string]::IsNullOrWhiteSpace($modelDirectory)) { throw "$label records no model directory." }
        $modelFiles = @($model.files)
        if ($modelFiles.Count -lt 1) { throw "$label records no model files." }
        $recordedModel = @($modelFiles | ForEach-Object { [System.IO.Path]::GetFileName([string]$_.path) } | Sort-Object)
        Assert-BundleSet -Label "$label model directory $modelDirectory" -Recorded $recordedModel `
            -OnDisk (Get-BundleVerifyDirectoryNames -Paths $diskPaths -Directory $modelDirectory)

        $catalog = $component.catalog
        if ($null -eq $catalog) { throw "$label records no catalog." }
        $voices = @($catalog.voices)
        if ($voices.Count -lt 1) { throw "$label records no voices." }
        $voiceNames = [System.Collections.Generic.List[string]]::new()
        foreach ($voice in $voices) {
            if ([string]::IsNullOrWhiteSpace([string]$voice.voice_id)) {
                throw "$label records a voice at $($voice.path) with no voice_id."
            }
            $voiceNames.Add([System.IO.Path]::GetFileName([string]$voice.path))
        }
        $voicesDirectory = [string]$catalog.directory
        if ([string]::IsNullOrWhiteSpace($voicesDirectory)) {
            throw "$label records no voices directory."
        }
        Assert-BundleSet -Label "$label voices directory $voicesDirectory" -Recorded @($voiceNames | Sort-Object) `
            -OnDisk (Get-BundleVerifyDirectoryNames -Paths $diskPaths -Directory $voicesDirectory)

        # The recorded total must equal this component's own file records: a hand-edited or
        # drifted total becomes a named refusal here instead of a tree-total drift elsewhere.
        $stagedRecords = @($componentTools) + @($component.libraries) + @($modelFiles) + @($voices)
        $summedBytes = [long]$catalog.bytes
        foreach ($record in $stagedRecords) { $summedBytes += [long]$record.bytes }
        if ([long]$component.bytes -ne $summedBytes) {
            throw "$label records $([long]$component.bytes) staged bytes; its own file records sum to $summedBytes."
        }

        $directFiles = [System.Collections.Generic.List[string]]::new()
        foreach ($name in $toolNames) { $directFiles.Add($name) }
        foreach ($name in $libraryNames) { $directFiles.Add($name) }
        $directFiles.Add([System.IO.Path]::GetFileName([string]$catalog.path))
        Assert-BundleSet -Label "$label directory $componentDirectory" -Recorded @($directFiles | Sort-Object) `
            -OnDisk (Get-BundleVerifyDirectoryNames -Paths $diskPaths -Directory $componentDirectory)
    }
    # --- interpreters: native DLL and embed file sets from the index -------------------------
    foreach ($interpreter in $interpreters) {
        $label = "$($interpreter.name) interpreter"
        $runtimeDirectory = [string]$interpreter.runtime_path
        $recordedDlls = @($interpreter.native_dlls)
        $onDiskDlls = [System.Collections.Generic.List[string]]::new()
        foreach ($path in (Get-BundleVerifySubset -Paths $diskPaths -Prefix "$runtimeDirectory/")) {
            $rest = $path.Substring($runtimeDirectory.Length + 1)
            if ($rest -match '/' -or $rest -notlike '*.dll') { continue }
            $onDiskDlls.Add($path)
        }
        Assert-BundleSet -Label "$label native DLLs" `
            -Recorded @($recordedDlls | ForEach-Object { [string]$_.path }) -OnDisk @($onDiskDlls | Sort-Object)
        Assert-BundleSet -Label "$label embed files" `
            -Recorded @($interpreter.embed_files | ForEach-Object { [string]$_.path } | Sort-Object) `
            -OnDisk @((Get-BundleVerifySubset -Paths $diskPaths -Prefix "$runtimeDirectory/") | Where-Object {
                $rest = $_.Substring($runtimeDirectory.Length + 1)
                -not ($rest -match '/') -and $_ -notlike '*.dll' -and
                (Get-BundlePathLeaf $_) -ne 'python.exe' -and $_ -notlike '*._pth'
            } | Sort-Object)
    }


    # --- the whole tree: nothing unaccounted, nothing missing --------------------------------
    # Every index path is either a hashed record, an interpreter ._pth, a hub ref, a file a
    # vendored RECORD describes, or a layout-table file the verifier proves by kind rather than
    # by hash (the worker manifest, the shipped configs). Worker sources, publish outputs and
    # embed files all carry their own hashes in the record map above. This is the one check
    # that catches drift anywhere, including files no section names.
    $expectedPaths = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
    foreach ($path in $recordMap.Keys) { [void]$expectedPaths.Add([string]$path) }
    foreach ($interpreter in $interpreters) { [void]$expectedPaths.Add([string]$interpreter.pth_path) }
    foreach ($refPath in $refPaths) { [void]$expectedPaths.Add($refPath) }
    foreach ($key in $recordEntries.Keys) { [void]$expectedPaths.Add([string]$key) }
    foreach ($element in $table) {
        if ([string]$element.kind -eq 'file') { [void]$expectedPaths.Add([string]$element.path) }
    }
    Assert-BundleSet -Label 'the release tree' -Recorded @($expectedPaths | Sort-Object) -OnDisk $diskPaths

    # --- fast rule: size, then mtime, then one hash -------------------------------------------
    # Runs before the totals so a changed file fails by name instead of as a byte-count drift.
    # Any mtime difference from the sidecar hashes the file; only an exact size-plus-mtime
    # match skips the hash.
    foreach ($path in @($recordMap.Keys | Sort-Object)) {
        $record = $recordMap[$path]
        $disk = $diskByPath[$path]
        if ([long]$disk.bytes -ne [long]$record.bytes) {
            throw "$($record.label) $path is $($disk.bytes) bytes, the bundle manifest records $($record.bytes)."
        }
        if (Test-BundleVerifyMtimeChanged -DiskMtime ([string]$disk.mtime_utc) -SidecarMtimes $sidecarMtimes -Path $path) {
            $actual = Get-BuildSha256 (Get-BundleFullPath -Release $Release -Relative $path)
            if ($actual -ne [string]$record.sha256) {
                throw "$($record.label) $path has sha256 $actual, the bundle manifest records $($record.sha256); the release drifted from the recorded bundle."
            }
        }
    }
    foreach ($interpreter in $interpreters) {
        $label = "$($interpreter.name) interpreter"
        $pthRelative = [string]$interpreter.pth_path
        if (Test-BundleVerifyMtimeChanged -DiskMtime ([string]$diskByPath[$pthRelative].mtime_utc) -SidecarMtimes $sidecarMtimes -Path $pthRelative) {
            $pthSha = Get-BuildSha256 (Get-BundleFullPath -Release $Release -Relative $pthRelative)
            if ($interpreter.pth_sha256 -and $pthSha -ne [string]$interpreter.pth_sha256) {
                throw "$label ._pth $pthRelative has sha256 $pthSha, the bundle manifest records $($interpreter.pth_sha256)."
            }
        }
    }

    # A RECORD-covered tree file with a changed mtime is verified against its own RECORD entry,
    # and only then: unchanged files already passed by timestamp above.
    foreach ($key in @($recordEntries.Keys | Sort-Object)) {
        if ($recordMap.Contains([string]$key)) { continue }
        $disk = $diskByPath[[string]$key]
        if ($null -eq $disk) { continue }
        if (Test-BundleVerifyMtimeChanged -DiskMtime ([string]$disk.mtime_utc) -SidecarMtimes $sidecarMtimes -Path ([string]$key)) {
            Assert-BundleVerifyRecordEntry -Release $Release -Entry $recordEntries[$key] `
                -DiskBytes ([long]$disk.bytes) -ManifestRelative ([string]$key)
        }
    }

    # --- totals, summed from the index -------------------------------------------------------
    $bundle = $manifest.bundle
    if ($null -eq $bundle) { throw 'the bundle manifest records no bundle totals.' }
    $treeEntries = @($diskIndex | Where-Object {
            $_.path -ne $script:BundleManifestFileName -and $_.path -ne $script:BundleMtimeSidecarFileName
        })
    $freshTotal = [long]0
    foreach ($file in $treeEntries) { $freshTotal += [long]$file.bytes }
    if ([long]$bundle.total_bytes -ne $freshTotal) {
        throw "the release is $freshTotal bytes, the bundle manifest records $($bundle.total_bytes); the shipped tree changed after the manifest was written."
    }
    if ([int]$bundle.total_files -ne $treeEntries.Count) {
        throw "the release holds $($treeEntries.Count) files, the bundle manifest records $($bundle.total_files)."
    }
    $runtime = Measure-BundleIndex -Index $treeEntries -Prefix 'runtime/'
    $modelsArea = Measure-BundleIndex -Index $treeEntries -Prefix 'models/'
    $workers = Measure-BundleIndex -Index $treeEntries -Prefix 'workers/'
    $areas = [ordered]@{
        runtime = $runtime
        models  = $modelsArea
        workers = $workers
        app     = [ordered]@{
            bytes = $freshTotal - $runtime.bytes - $modelsArea.bytes - $workers.bytes
            files = $treeEntries.Count - $runtime.files - $modelsArea.files - $workers.files
        }
    }
    foreach ($area in @('runtime', 'models', 'workers', 'app')) {
        $recorded = $bundle.areas.$area
        $actual = $areas[$area]
        if ([long]$recorded.bytes -ne [long]$actual.bytes) {
            throw "the $area area is $($actual.bytes) bytes, the bundle manifest records $($recorded.bytes)."
        }
        if ([int]$recorded.files -ne [int]$actual.files) {
            throw "the $area area holds $($actual.files) files, the bundle manifest records $($recorded.files)."
        }
    }

    # --- app: runtimeconfig text, host versions, SDK floor (small reads, no hashes) -----------
    $app = $manifest.app
    if ($null -eq $app) { throw 'the bundle manifest records no application files.' }
    $configPath = Get-BundleFullPath -Release $Release -Relative ([string]$app.runtimeconfig.path)
    $config = Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json
    $frameworks = @($config.runtimeOptions.includedFrameworks)
    if ($frameworks.Count -lt 1) { throw "StoneText.runtimeconfig.json at $($app.runtimeconfig.path) declares no includedFrameworks." }
    $version = [string]$frameworks[0].version
    if ($version -ne [string]$app.pinned_framework_version) {
        throw "the shipped runtimeconfig targets framework version $version, the bundle manifest pins $($app.pinned_framework_version) (and records $($app.framework_version))."
    }
    if ([string]$app.framework_version -ne $version) {
        throw "the bundle manifest records framework version $($app.framework_version), the shipped runtimeconfig says $version."
    }
    # --- app: publish outputs named by the shipped deps.json ----------------------------------
    $publishFiles = @($app.publish_files)
    if ($publishFiles.Count -lt 1 -and (Test-Path -LiteralPath ([System.IO.Path]::GetFullPath($Release)) -PathType Container)) {
        $strayRoot = @(Get-ChildItem -LiteralPath ([System.IO.Path]::GetFullPath($Release)) -File -Force |
                Where-Object { @('StoneText.exe', 'StoneText.dll', 'StoneText.runtimeconfig.json', 'StoneText.deps.json',
                        'config.json', 'worker-manifest.json', $script:BundleManifestFileName, $script:BundleMtimeSidecarFileName) -notcontains $_.Name })
        if ($strayRoot.Count -gt 0) {
            throw "the bundle manifest records no publish output files, but the release ships $($strayRoot.Count) at its root."
        }
    }
    $localeDirs = @($diskDirs | Where-Object { $_ -notmatch '/' -and @('runtime', 'models', 'workers') -notcontains $_ } | Sort-Object)
    $publishOnDisk = [System.Collections.Generic.List[string]]::new()
    foreach ($path in $diskPaths) {
        if ($path -match '/') {
            $top = $path.Substring(0, $path.IndexOf('/'))
            if ($localeDirs -contains $top) { $publishOnDisk.Add($path) }
            continue
        }
        if (@('StoneText.exe', 'StoneText.dll', 'StoneText.runtimeconfig.json', 'StoneText.deps.json',
                'config.json', 'worker-manifest.json', $script:BundleManifestFileName, $script:BundleMtimeSidecarFileName,
                'hostfxr.dll', 'hostpolicy.dll', 'coreclr.dll') -contains $path) { continue }
        $publishOnDisk.Add($path)
    }
    Assert-BundleSet -Label 'publish output files' `
        -Recorded @($publishFiles | ForEach-Object { [string]$_.path } | Sort-Object) `
        -OnDisk @($publishOnDisk | Sort-Object)
    foreach ($locale in $localeDirs) {
        $onDiskLocale = @(Get-BundleVerifySubset -Paths $diskPaths -Prefix "$locale/" | Sort-Object)
        $recordedLocale = @($publishFiles | Where-Object { [string]$_.path -like "$locale/*" } | ForEach-Object { [string]$_.path } | Sort-Object)
        Assert-BundleSet -Label "locale directory $locale" -Recorded $recordedLocale -OnDisk $onDiskLocale
    }
    # The recorded publish files must be exactly the assets the shipped deps.json names: a
    # manifest that lists a file the publish inventory does not name is hand-edited drift.
    $deps = Get-Content -LiteralPath (Get-BundleFullPath -Release $Release -Relative 'StoneText.deps.json') -Raw | ConvertFrom-Json
    $depsNames = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($property in @($deps.targets.PSObject.Properties)) {
        foreach ($library in @($property.Value.PSObject.Properties)) {
            foreach ($kind in @('runtime', 'native')) {
                $section = $library.Value.$kind
                if ($null -eq $section) { continue }
                foreach ($asset in @($section.PSObject.Properties)) { [void]$depsNames.Add(($asset.Name -split '/')[-1]) }
            }
        }
    }
    $recordedRootNames = @($publishFiles | Where-Object { [string]$_.path -notmatch '/' } | ForEach-Object { [string]$_.path } | Sort-Object)
    foreach ($name in $recordedRootNames) {
        # Debug symbols ride with the publish but deps.json names no asset for them (see the writer).
        if ($name -like '*.pdb') { continue }
        if (-not $depsNames.Contains($name)) {
            throw "the bundle manifest records publish output file $name, but the shipped StoneText.deps.json names no runtime or native asset for it."
        }
    }

    # --- workers: staged sources from the index ------------------------------------------------
    $workerFiles = @($manifest.worker_files)
    if ($workerFiles.Count -lt 1) { throw 'the bundle manifest records no worker source files.' }
    Assert-BundleSet -Label 'worker source files' `
        -Recorded @($workerFiles | ForEach-Object { [string]$_.path } | Sort-Object) `
        -OnDisk (Get-BundleVerifySubset -Paths $diskPaths -Prefix 'workers/')


    $runtimePin = $manifest.runtime_pin
    if ($null -eq $runtimePin) { throw 'the bundle manifest records no runtime pin.' }
    $pinned = [string]$runtimePin.pinned_version
    if (-not $pinned) { throw 'the bundle manifest records an empty pinned runtime version.' }
    $hostFiles = @($runtimePin.files)
    if ($hostFiles.Count -lt 1) { throw 'the bundle manifest records no .NET host files.' }
    foreach ($hostFile in $hostFiles) {
        if ($hostFile.version_checked) {
            $observed = Get-BundleFileVersion -Path (Get-BundleFullPath -Release $Release -Relative ([string]$hostFile.path))
            if ($observed -ne [string]$hostFile.product_version) {
                throw ".NET host file $($hostFile.path) reports version '$observed', the bundle manifest records '$($hostFile.product_version)'."
            }
        }
    }

    $sdk = $manifest.sdk
    if ($null -eq $sdk) { throw 'the bundle manifest records no SDK identity.' }
    $sdkMinimum = [string]$sdk.minimum
    $sdkObserved = [string]$sdk.observed
    if (-not $sdkMinimum -or -not $sdkObserved) {
        throw "the bundle manifest records an incomplete SDK identity: minimum '$sdkMinimum', observed '$sdkObserved'."
    }
    Assert-BuildSdkVersion -Version $sdkObserved -Minimum $sdkMinimum -Context 'the bundle manifest'
    if ([string]$sdk.runtime_version_pinned -ne $pinned) {
        throw "the bundle manifest records runtime_version_pinned $($sdk.runtime_version_pinned) but a runtime pin of $pinned."
    }

    return $manifest
}
