<#
.SYNOPSIS
    The verifier entry point, payload purity, the interpreters and the spec 15.2 layout.

.DESCRIPTION
    Loaded by build/bundle/BundleManifest.ps1 after Comparisons.ps1. Assert-BundleManifest opens this part's
    list and is the one function callers dot the parent for: it reloads or accepts the manifest, checks
    the schema version, then runs every check in order and returns the manifest it verified. Purity
    and the interpreters re-derive the shipped tree; Assert-BundleLayout re-walks the table and scan
    recorded by Layout.ps1. The record-versus-disk comparisons of the remaining sections live in
    Comparisons.ps1, loaded ahead of this part.
#>

# The shipped tree may carry no machine state: no virtual environment, no site-packages, no
# bytecode cache. Each of these would mean the release depends on something it cannot carry.
function Assert-BundlePurity {
    param([Parameter(Mandatory)] [string]$Release)

    $root = [System.IO.Path]::GetFullPath($Release)
    $forbidden = [System.Collections.Generic.List[string]]::new()
    foreach ($dir in @(Get-ChildItem -LiteralPath $root -Recurse -Directory -Force -ErrorAction Stop)) {
        if ($dir.Name -eq '__pycache__' -or $dir.Name -eq 'site-packages') {
            $forbidden.Add((Get-BundleRelativePath -Release $root -Full $dir.FullName))
        }
    }
    foreach ($file in @(Get-ChildItem -LiteralPath $root -Recurse -File -Force -Filter 'pyvenv.cfg' -ErrorAction Stop)) {
        $forbidden.Add((Get-BundleRelativePath -Release $root -Full $file.FullName))
    }
    foreach ($file in @(Get-ChildItem -LiteralPath $root -Recurse -File -Force -Filter '*.pyc' -ErrorAction Stop)) {
        $forbidden.Add((Get-BundleRelativePath -Release $root -Full $file.FullName))
    }
    if ($forbidden.Count -gt 0) {
        # A leaking proof writes hundreds of these, so name the first few and the total: the
        # one path is what a reader acts on, the count is what tells them the scale.
        $shown = @($forbidden | Select-Object -First 3)
        $suffix = if ($forbidden.Count -gt $shown.Count) { " (+$($forbidden.Count - $shown.Count) more)" } else { '' }
        throw "the bundle ships machine-state files that cannot be carried: $($shown -join '; ')$suffix."
    }

    # Only the two ._pth files plus .pth files a vendored distribution's RECORD itself lists
    # may ship: an unrecorded .pth is an import path the bundle did not declare. A .pth lives
    # beside its distribution at the packages root (setuptools ships one that way), so the
    # RECORDs of the whole packages tree are consulted, not the .pth's own folder. The coverage
    # rule lives in Get-BundlePthCoverage, which the layout record reuses as evidence; this
    # function stays the single place that throws on it.
    $allowed = [System.Collections.Generic.List[string]]::new()
    foreach ($name in @('booknlp', 'edge', 'omnivoice', 'stt')) {
        $allowed.Add("runtime/$name/python312._pth")
    }
    foreach ($file in @(Get-ChildItem -LiteralPath $root -Recurse -File -Force -ErrorAction Stop)) {
        if ($file.Name -notmatch '(?i)\._?pth$') { continue }
        $relative = Get-BundleRelativePath -Release $root -Full $file.FullName
        if ($allowed -contains $relative) { continue }

        $coverage = Get-BundlePthCoverage -Release $root -Relative $relative
        if (-not $coverage.packages_root) {
            throw "the bundle ships an undeclared import-path file: $relative (not a runtime ._pth and outside any vendored packages tree)."
        }
        if (-not $coverage.covered) {
            throw "the bundle ships an undeclared import-path file: $relative (listed in no vendored RECORD and not a runtime ._pth)."
        }
    }
}

# Each recorded interpreter is re-derived from disk: the exe, the ._pth's exact lines, the
# signature of every native DLL beside it, and the absence of anything new.
function Assert-BundleInterpreters {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] $Manifest)

    $interpreters = @($Manifest.interpreters)
    if ($interpreters.Count -lt 1) { throw 'the bundle manifest records no interpreters.' }
    foreach ($interpreter in $interpreters) {
        $label = "$($interpreter.name) interpreter"
        Assert-BundleFileRecord -Release $Release -Record $interpreter.python_exe -Label "$label python.exe" | Out-Null

        $pthFull = Get-BundleFullPath -Release $Release -Relative ([string]$interpreter.pth_path)
        if (-not (Test-Path -LiteralPath $pthFull -PathType Leaf)) {
            throw "$label ._pth is missing: $($interpreter.pth_path)"
        }
        $recordedLines = @($interpreter.pth_lines | ForEach-Object { [string]$_ })
        $onDiskLines = @(Get-Content -LiteralPath $pthFull | Where-Object { $_.Trim().Length -gt 0 } | ForEach-Object { [string]$_ })
        if ($onDiskLines.Count -ne $recordedLines.Count) {
            throw "$label ._pth $($interpreter.pth_path) has $($onDiskLines.Count) lines on disk, the bundle manifest records $($recordedLines.Count)."
        }
        for ($i = 0; $i -lt $recordedLines.Count; $i++) {
            if ($onDiskLines[$i] -cne $recordedLines[$i]) {
                throw "$label ._pth $($interpreter.pth_path) line $($i + 1) is '$($onDiskLines[$i])' on disk, the bundle manifest records '$($recordedLines[$i])'."
            }
        }
        $pthSha = Get-BuildSha256 $pthFull
        if ($interpreter.pth_sha256 -and $pthSha -ne [string]$interpreter.pth_sha256) {
            throw "$label ._pth $($interpreter.pth_path) has sha256 $pthSha, the bundle manifest records $($interpreter.pth_sha256)."
        }
        # Disk equality alone is not enough: a manifest whose recorded lines are wrong would pass
        # by agreeing with a wrong disk. The record itself must be the canonical four lines.
        $expectedPth = "runtime/$($interpreter.name)/python312._pth"
        if ([string]$interpreter.pth_path -ne $expectedPth) {
            throw "$label ._pth is recorded at $($interpreter.pth_path); the bundle layout puts it at $expectedPth."
        }
        if (-not (Test-BundleCanonicalPthLines -Runtime ([string]$interpreter.name) -Lines $recordedLines)) {
            $canonical = @(Get-BundleCanonicalPthLines -Runtime ([string]$interpreter.name)) -join ' / '
            throw ("$label ._pth $($interpreter.pth_path) is recorded as '$($recordedLines -join ' / ')', which is not the " +
                "canonical four lines for the $($interpreter.name) runtime: '$canonical'.")
        }

        $recordedDlls = @($interpreter.native_dlls)
        foreach ($dll in $recordedDlls) {
            Assert-BundleFileRecord -Release $Release -Record $dll -Label "$label native DLL" | Out-Null
        }
        $onDiskDlls = @(Get-BundleNativeDlls -Release $Release -RuntimeDirectory ([string]$interpreter.runtime_path) |
                ForEach-Object { $_.path })
        Assert-BundleSet -Label "$label native DLLs" -Recorded @($recordedDlls | ForEach-Object { $_.path }) -OnDisk $onDiskDlls
    }
}

# The spec 15.2 bundle table itself: the required elements with their kinds, the forbidden-element
# scan, the config.json data_root contract, and each interpreter's canonical ._pth. Re-walked
# here from the same table and scan the record was written from, so a release that lost an
# element or carries a machine path fails by name instead of only as a byte-count drift.
function Assert-BundleLayout {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] $Manifest)

    $layout = $Manifest.layout
    if ($null -eq $layout) {
        throw ('this bundle manifest records no layout section (spec 15.2), so the shipped ' +
            'folder layout cannot be proven; this manifest predates the layout section - re-publish.')
    }

    # 1. Required elements: the code table is the authority, so the record must cover exactly it
    #    and every entry must be on disk with the kind the table requires. The Phonon rows come
    #    from the recorded components, so the verifier needs the manifest to name them.
    $phonon = $Manifest.phonon
    if ($null -eq $phonon -or @($phonon.components).Count -lt 1) {
        throw ('this bundle manifest records no Phonon components, so the layout table cannot be ' +
            'derived; this manifest predates component recording - re-publish.')
    }
    $table = @(Get-BundleRequiredLayoutElements -PhononComponents @($phonon.components))
    $recordedElements = @($layout.required)
    $tableKeys = @($table | ForEach-Object { "$([string]$_.path)|$([string]$_.kind)" } | Sort-Object)
    $recordedKeys = @($recordedElements | ForEach-Object { "$([string]$_.path)|$([string]$_.kind)" } | Sort-Object)
    $missing = @($tableKeys | Where-Object { $recordedKeys -notcontains $_ })
    if ($missing.Count -gt 0) {
        throw "the layout section does not record required element(s) $($missing -join '; '); the spec 15.2 bundle table requires them."
    }
    $undeclared = @($recordedKeys | Where-Object { $tableKeys -notcontains $_ })
    if ($undeclared.Count -gt 0) {
        throw "the layout section records element(s) the spec 15.2 bundle table does not require: $($undeclared -join '; ')."
    }
    if ([int]$layout.required_count -ne $table.Count) {
        throw "the layout section records required_count $($layout.required_count) for $($table.Count) required elements."
    }
    foreach ($element in $recordedElements) {
        $kind = [string]$element.kind
        if ($kind -ne 'dir' -and $kind -ne 'file') {
            throw "the layout section records $($element.path) as kind '$kind'; only 'dir' and 'file' are layout kinds."
        }
    }
    foreach ($element in $table) {
        Resolve-BundleLayoutElement -Release $Release -Element $element | Out-Null
    }

    # 2. Forbidden elements. The machine-state counts are re-observed here as evidence; the one
    #    throw for an actually leaking tree stays in Assert-BundlePurity, which runs first.
    $scan = Get-BundleLayoutScan -Release $Release
    $recordedMachine = $layout.forbidden.machine_state
    if ($null -eq $recordedMachine) {
        throw 'the layout section records no machine-state scan for the release tree.'
    }
    $recordedCounts = @($recordedMachine.counts)
    foreach ($observed in @($scan.machine_state.counts)) {
        $pattern = [string]$observed.pattern
        $recordedEntry = @($recordedCounts | Where-Object { [string]$_.pattern -eq $pattern }) | Select-Object -First 1
        if ($null -eq $recordedEntry) {
            throw "the layout section records no scan count for '$pattern' in the release tree."
        }
        if ([int]$observed.matches -ne [int]$recordedEntry.matches) {
            throw "the release tree now holds $($observed.matches) path(s) named '$pattern', the layout section records $($recordedEntry.matches)."
        }
    }
    foreach ($recordedEntry in $recordedCounts) {
        if ([int]$recordedEntry.matches -ne 0) {
            $hits = @($recordedMachine.hits)
            $named = if ($hits.Count -gt 0) { "$($hits -join '; ')" } else { 'the manifest records no path for it' }
            throw "the layout section records $($recordedEntry.matches) path(s) named '$($recordedEntry.pattern)' in the release tree: $named; the bundle may ship none."
        }
    }

    # ffplay: the bundle carries the encoder and the probe, never a player.
    $recordedFfplay = $layout.forbidden.ffplay
    if ($null -eq $recordedFfplay) { throw 'the layout section records no ffplay probe.' }
    $ffplayRelative = [string]$recordedFfplay.path
    if (-not $ffplayRelative) { throw 'the layout section records an empty ffplay path.' }
    if ($recordedFfplay.present -ne $false) {
        throw "the layout section records ffplay present at $ffplayRelative; the bundle carries ffmpeg and ffprobe only."
    }
    if ($scan.ffplay.present) {
        throw "the release ships ffplay.exe at $ffplayRelative; the layout section records it absent and the bundle carries ffmpeg and ffprobe only."
    }

    # Development-virtualenv markers, at an application folder's root only. A tree-wide Lib or
    # Scripts scan is deliberately not done: the vendored package trees legitimately contain
    # numpy/lib, torch/lib and googlemock/scripts, so flagging those names anywhere would reject
    # a correct bundle. A venv is what got staged at a root by mistake, and that is what this
    # checks.
    $recordedVenv = $layout.forbidden.development_venv
    if ($null -eq $recordedVenv) { throw 'the layout section records no development-virtualenv scan.' }
    $observedVenv = @($scan.development_venv.matches)
    if ($observedVenv.Count -gt 0) {
        throw "the release carries development-virtualenv content: $($observedVenv -join '; '); the bundle ships a vendored runtime, not a virtualenv."
    }
    $recordedVenvMatches = @($recordedVenv.matches)
    if ($recordedVenvMatches.Count -gt 0) {
        throw "the layout section records development-virtualenv content: $($recordedVenvMatches -join '; '); the bundle ships a vendored runtime, not a virtualenv."
    }

    # .pth inventory: the two runtime ._pth files by path and hash (already hashed for the
    # interpreters section, so no second read), and every other .pth only when a vendored RECORD
    # lists it. Assert-BundlePurity owns the throw for an undeclared one; this proves the record
    # states the same allowance.
    $interpreters = @($Manifest.interpreters)
    $interpreterByPath = @{}
    foreach ($interpreter in $interpreters) { $interpreterByPath[[string]$interpreter.pth_path] = $interpreter }
    $recordedPth = $layout.forbidden.pth
    if ($null -eq $recordedPth) { throw 'the layout section records no .pth inventory.' }
    $recordedRuntimePth = @($recordedPth.runtime)
    if ($recordedRuntimePth.Count -ne $interpreterByPath.Count) {
        throw "the layout section records $($recordedRuntimePth.Count) runtime ._pth files, the interpreters section records $($interpreterByPath.Count)."
    }
    for ($i = 0; $i -lt $recordedRuntimePth.Count; $i++) {
        $entry = $recordedRuntimePth[$i]
        $path = [string]$entry.path
        $runtime = [string]$entry.runtime
        $expected = "runtime/$runtime/python312._pth"
        if ($path -ne $expected) {
            throw "the layout section records the $runtime ._pth at $path; the bundle layout puts it at $expected."
        }
        $interpreter = $interpreterByPath[$path]
        if ($null -eq $interpreter) {
            throw "the layout section records a runtime ._pth at $path that the interpreters section does not record."
        }
        if ([string]$entry.sha256 -ne [string]$interpreter.pth_sha256) {
            throw "the layout section records sha256 $($entry.sha256) for $path, the interpreters section records $($interpreter.pth_sha256)."
        }
        $diskSha = Get-BuildSha256 (Get-BundleFullPath -Release $Release -Relative $path)
        if ($diskSha -ne [string]$interpreter.pth_sha256) {
            throw "the runtime ._pth $path has sha256 $diskSha on disk, the bundle manifest records $($interpreter.pth_sha256)."
        }
    }
    $observedRuntimePth = @($scan.pth_files | Where-Object { $_ -match '^runtime/[^/]+/python[0-9]+\._pth$' } | Sort-Object)
    Assert-BundleSet -Label 'runtime ._pth files' -Recorded @($recordedRuntimePth | ForEach-Object { [string]$_.path } | Sort-Object) -OnDisk $observedRuntimePth

    $recordedVendoredPth = @($recordedPth.vendored)
    foreach ($entry in $recordedVendoredPth) {
        if ($entry.recorded_by_package -ne $true) {
            throw "the layout section records $($entry.path) as a shipped .pth that no vendored RECORD lists."
        }
    }
    $observedVendoredPth = @($scan.pth_files | Where-Object { $_ -notmatch '^runtime/[^/]+/python[0-9]+\._pth$' } | Sort-Object)
    Assert-BundleSet -Label 'vendored .pth files' -Recorded @($recordedVendoredPth | ForEach-Object { [string]$_.path } | Sort-Object) -OnDisk $observedVendoredPth

    # 3. The config.json contract: a shipped example, never this build machine's data path.
    $recordedConfig = $layout.config
    if ($null -eq $recordedConfig) { throw 'the layout section records no config.json contract.' }
    $observedConfig = Get-BundleConfigLayout -Release $Release
    if (-not $observedConfig.present) {
        throw "the bundle layout requires a file at $($observedConfig.path), but the release holds none."
    }
    if (-not $observedConfig.parses) {
        throw "$($observedConfig.path) does not parse as JSON: $($observedConfig.error)"
    }
    if (-not $observedConfig.data_root_present) {
        throw "$($observedConfig.path) carries no data_root property; the shipped example must expose the field with an empty value."
    }
    if (-not $observedConfig.data_root_is_string) {
        throw "$($observedConfig.path) carries a non-string data_root value ($($observedConfig.data_root_value)); the field must be a string."
    }
    if ($observedConfig.is_absolute) {
        throw "$($observedConfig.path) ships an absolute data_root '$($observedConfig.data_root_value)'; the bundle must ship the empty placeholder, never a build machine's path."
    }
    if ($observedConfig.data_root_value.Trim()) {
        throw "$($observedConfig.path) ships data_root '$($observedConfig.data_root_value)'; the bundle must ship the empty placeholder, never a machine path."
    }
    foreach ($field in @('present', 'parses', 'data_root_present', 'data_root_is_string', 'is_absolute')) {
        if ([bool]$recordedConfig.$field -ne [bool]$observedConfig.$field) {
            throw "the layout section records $($observedConfig.path) $field as $($recordedConfig.$field), the file on disk reads $($observedConfig.$field)."
        }
    }
    if ([string]$recordedConfig.data_root_value -ne [string]$observedConfig.data_root_value) {
        throw "the layout section records $($observedConfig.path) data_root '$($recordedConfig.data_root_value)', the file on disk reads '$($observedConfig.data_root_value)'."
    }

    # 4. The canonical ._pth contract for each runtime, proven from the manifest's own record: a
    #    manifest whose lines were recorded wrong cannot pass by agreeing with the disk.
    $recordedPthContract = @($layout.interpreter_pth)
    if ($recordedPthContract.Count -ne $interpreters.Count) {
        throw "the layout section records $($recordedPthContract.Count) interpreter ._pth contracts, the interpreters section records $($interpreters.Count)."
    }
    foreach ($contract in $recordedPthContract) {
        $name = [string]$contract.name
        $path = [string]$contract.path
        $lines = @($contract.lines | ForEach-Object { [string]$_ })
        if (-not (Test-BundleCanonicalPthLines -Runtime $name -Lines $lines)) {
            throw ("the layout section records ._pth lines for the $name interpreter at $path that are not the " +
                "canonical four ('python312.zip', '.', 'packages', '../../workers/$name'): $($lines -join ' / ').")
        }
        if ($contract.conforms -ne $true) {
            throw "the layout section records the $name interpreter ._pth at $path as not conforming to the canonical four lines."
        }
        $interpreter = $interpreterByPath[$path]
        if ($null -eq $interpreter) {
            throw "the layout section records an interpreter ._pth contract for $path that the interpreters section does not record."
        }
        $sectionLines = @($interpreter.pth_lines | ForEach-Object { [string]$_ })
        if (($sectionLines -join "`n") -cne ($lines -join "`n")) {
            throw ("the layout section records ._pth lines for the $name interpreter at $path that differ from the " +
                "interpreters section ('$($lines -join ' / ')' vs '$($sectionLines -join ' / ')'); both must be the canonical four lines.")
        }
    }
}

<#
.SYNOPSIS
    Re-verifies a recorded bundle manifest against the release folder on disk.

.DESCRIPTION
    Every hash, byte count and set the manifest records is re-derived from the release: the app
    files, the .NET host files, both interpreters, the native DLLs, every vendored RECORD and the
    package trees they describe, the owned patch targets, the model checkpoints, the tokenizer
    snapshots, the spaCy pipeline and config, the FFmpeg pair, and every Phonon component with its
    tools, libraries, model and voice catalog. The tree is additionally proven free of machine state (no pyvenv.cfg, no
    site-packages, no __pycache__, no compiled bytecode, no undeclared .pth), free of ffplay.exe, and
    equal in size to a fresh walk.

    The spec 15.2 layout section is re-walked too: every required element must exist with the kind the
    table requires, no development-virtualenv marker may sit at an application folder root, the
    shipped config.json must carry an empty (never absolute) data_root, and each interpreter's
    recorded ._pth lines must BE the canonical four for that runtime, not merely agree with disk.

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
    Assert-BundlePurity -Release $Release
    Assert-BundleApp -Release $Release -Manifest $manifest
    Assert-BundleLayout -Release $Release -Manifest $manifest
    Assert-BundleInterpreters -Release $Release -Manifest $manifest
    Assert-BundlePackages -Release $Release -Manifest $manifest
    Assert-BundlePatches -Release $Release -Manifest $manifest
    Assert-BundleModels -Release $Release -Manifest $manifest
    Assert-BundleFfmpeg -Release $Release -Manifest $manifest
    Assert-BundlePhonon -Release $Release -Manifest $manifest
    Assert-BundleTotals -Release $Release -Manifest $manifest
    return $manifest
}
