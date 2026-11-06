<#
.SYNOPSIS
    The verifier section checks: the layout table and the model sets.

.DESCRIPTION
    Loaded by build/bundle/BundleManifest.ps1 after VerifyHelpers.ps1. Assert-BundleVerifyLayout
    proves the spec 15.2 required table, the forbidden-element evidence, the config.json contract
    and the canonical ._pth contracts from the one disk index, and returns the table and the
    interpreters the entry and the later checks walk. Assert-BundleVerifyModels proves the
    checkpoint, snapshot, spaCy and FFmpeg sets and returns the hub ref paths the whole-tree
    check expects. Only Assert-BundleManifest, in Assertions.ps1, calls these functions.
#>

function Assert-BundleVerifyLayout {
    param(
        [Parameter(Mandatory)] [string]$Release,
        [Parameter(Mandatory)] $Manifest,
        [Parameter(Mandatory)] [string[]]$DiskPaths,
        [Parameter(Mandatory)] $DiskByPath,
        [Parameter(Mandatory)] $DiskDirs
    )
    # --- layout: required elements ------------------------------------------------------
    $layout = $manifest.layout
    if ($null -eq $layout) {
        throw ('this bundle manifest records no layout section (spec 15.2), so the shipped ' +
            'folder layout cannot be proven; this manifest predates the layout section - re-publish.')
    }
    $phonon = $manifest.phonon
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
        $relative = [string]$element.path
        if ([string]$element.kind -eq 'dir') {
            if ($diskDirs.Contains($relative)) { continue }
            if (Test-Path -LiteralPath (Get-BundleFullPath -Release $Release -Relative $relative) -PathType Container) { continue }
            throw "the bundle layout is missing a required directory: $relative"
        }
        if ($diskByPath.ContainsKey($relative)) { continue }
        if (Test-Path -LiteralPath (Get-BundleFullPath -Release $Release -Relative $relative) -PathType Container) {
            throw "the bundle layout requires a file at $relative, but the release holds a directory there."
        }
        throw "the bundle layout is missing a required file: $relative"
    }

    # --- layout: forbidden elements, from the index -------------------------------------
    $recordedMachine = $layout.forbidden.machine_state
    if ($null -eq $recordedMachine) {
        throw 'the layout section records no machine-state scan for the release tree.'
    }
    $machinePatterns = @(
        @{ pattern = '__pycache__'; kind = 'dir' }
        @{ pattern = 'site-packages'; kind = 'dir' }
        @{ pattern = 'pyvenv.cfg'; kind = 'file' }
        @{ pattern = '*.pyc'; kind = 'file' })
    $recordedCounts = @($recordedMachine.counts)
    $forbiddenHits = [System.Collections.Generic.List[string]]::new()
    foreach ($rule in $machinePatterns) {
        $pattern = [string]$rule.pattern
        $observed = if ($rule.kind -eq 'dir') {
            @($diskPaths | Where-Object { (@($_ -split '/') | Where-Object { $_ -eq $pattern }).Count -gt 0 })
        } else {
            @($diskPaths | Where-Object { (Get-BundlePathLeaf $_) -like $pattern })
        }
        foreach ($hit in $observed) { $forbiddenHits.Add($hit) }
        $recordedEntry = @($recordedCounts | Where-Object { [string]$_.pattern -eq $pattern }) | Select-Object -First 1
        if ($null -eq $recordedEntry) {
            throw "the layout section records no scan count for '$pattern' in the release tree."
        }
        if ($observed.Count -ne [int]$recordedEntry.matches) {
            throw "the release tree now holds $($observed.Count) path(s) named '$pattern', the layout section records $($recordedEntry.matches)."
        }
    }
    foreach ($recordedEntry in $recordedCounts) {
        if ([int]$recordedEntry.matches -ne 0) {
            $hits = @($recordedMachine.hits)
            $named = if ($hits.Count -gt 0) { "$($hits -join '; ')" } else { 'the manifest records no path for it' }
            throw "the layout section records $($recordedEntry.matches) path(s) named '$($recordedEntry.pattern)' in the release tree: $named; the bundle may ship none."
        }
    }
    if ($forbiddenHits.Count -gt 0) {
        $shown = @($forbiddenHits | Sort-Object -Unique | Select-Object -First 3)
        $suffix = if ($forbiddenHits.Count -gt $shown.Count) { " (+$($forbiddenHits.Count - $shown.Count) more)" } else { '' }
        throw "the bundle ships machine-state files that cannot be carried: $($shown -join '; ')$suffix."
    }

    $recordedFfplay = $layout.forbidden.ffplay
    if ($null -eq $recordedFfplay) { throw 'the layout section records no ffplay probe.' }
    $ffplayRelative = [string]$recordedFfplay.path
    if (-not $ffplayRelative) { throw 'the layout section records an empty ffplay path.' }
    if ($recordedFfplay.present -ne $false) {
        throw "the layout section records ffplay present at $ffplayRelative; the bundle carries ffmpeg and ffprobe only."
    }
    if ($diskByPath.ContainsKey($ffplayRelative)) {
        throw "the release ships ffplay.exe at $ffplayRelative; the layout section records it absent and the bundle carries ffmpeg and ffprobe only."
    }

    $recordedVenv = $layout.forbidden.development_venv
    if ($null -eq $recordedVenv) { throw 'the layout section records no development-virtualenv scan.' }
    $venvMarkers = @('.venv', 'venv', 'uv.lock', 'pyproject.toml', 'requirements*.txt')
    $venvRoots = [System.Collections.Generic.List[string]]::new()
    $venvRoots.Add('.')
    foreach ($dir in @($diskDirs | Where-Object { $_ -like 'runtime/*' -and $_ -notlike 'runtime/*/*' } | Sort-Object)) {
        $venvRoots.Add($dir)
    }
    $venvMatches = [System.Collections.Generic.List[string]]::new()
    foreach ($relativeRoot in $venvRoots) {
        foreach ($path in $diskPaths) {
            $name = if ($relativeRoot -eq '.') {
                if ($path -match '/') { continue }
                $path
            } else {
                $prefix = "$relativeRoot/"
                if (-not $path.StartsWith($prefix, [System.StringComparison]::Ordinal)) { continue }
                $rest = $path.Substring($prefix.Length)
                if ($rest -match '/') { continue }
                $rest
            }
            foreach ($marker in $venvMarkers) {
                if ($name -like $marker) { $venvMatches.Add($path); break }
            }
        }
    }
    $observedVenv = @($venvMatches | Sort-Object -Unique)
    if ($observedVenv.Count -gt 0) {
        throw "the release carries development-virtualenv content: $($observedVenv -join '; '); the bundle ships a vendored runtime, not a virtualenv."
    }
    $recordedVenvMatches = @($recordedVenv.matches)
    if ($recordedVenvMatches.Count -gt 0) {
        throw "the layout section records development-virtualenv content: $($recordedVenvMatches -join '; '); the bundle ships a vendored runtime, not a virtualenv."
    }

    # --- layout: .pth inventory, from the index -----------------------------------------
    $interpreters = @($manifest.interpreters)
    if ($interpreters.Count -lt 1) { throw 'the bundle manifest records no interpreters.' }
    $interpreterByPath = @{}
    foreach ($interpreter in $interpreters) { $interpreterByPath[[string]$interpreter.pth_path] = $interpreter }
    $recordedPth = $layout.forbidden.pth
    if ($null -eq $recordedPth) { throw 'the layout section records no .pth inventory.' }
    $recordedRuntimePth = @($recordedPth.runtime)
    if ($recordedRuntimePth.Count -ne $interpreterByPath.Count) {
        throw "the layout section records $($recordedRuntimePth.Count) runtime ._pth files, the interpreters section records $($interpreterByPath.Count)."
    }
    foreach ($entry in $recordedRuntimePth) {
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
    }
    $indexPth = @($diskPaths | Where-Object { $_ -match '(?i)\._?pth$' } | Sort-Object)
    $observedRuntimePth = @($indexPth | Where-Object { $_ -match '^runtime/[^/]+/python[0-9]+\._pth$' } | Sort-Object)
    Assert-BundleSet -Label 'runtime ._pth files' -Recorded @($recordedRuntimePth | ForEach-Object { [string]$_.path } | Sort-Object) -OnDisk $observedRuntimePth
    $recordedVendoredPth = @($recordedPth.vendored)
    foreach ($entry in $recordedVendoredPth) {
        if ($entry.recorded_by_package -ne $true) {
            throw "the layout section records $($entry.path) as a shipped .pth that no vendored RECORD lists."
        }
    }
    $observedVendoredPth = @($indexPth | Where-Object { $_ -notmatch '^runtime/[^/]+/python[0-9]+\._pth$' } | Sort-Object)
    Assert-BundleSet -Label 'vendored .pth files' -Recorded @($recordedVendoredPth | ForEach-Object { [string]$_.path } | Sort-Object) -OnDisk $observedVendoredPth
    foreach ($relative in $observedVendoredPth) {
        $coverage = Get-BundlePthCoverage -Release $Release -Relative $relative
        if (-not $coverage.packages_root) {
            throw "the bundle ships an undeclared import-path file: $relative (not a runtime ._pth and outside any vendored packages tree)."
        }
        if (-not $coverage.covered) {
            throw "the bundle ships an undeclared import-path file: $relative (listed in no vendored RECORD and not a runtime ._pth)."
        }
    }

    # --- layout: config.json contract (one small file read, never a hash) ---------------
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

    # --- layout: canonical ._pth contracts (record arithmetic only) ----------------------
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
    return [pscustomobject]@{ table = $table; interpreters = $interpreters }
}

function Assert-BundleVerifyModels {
    param(
        [Parameter(Mandatory)] [string]$Release,
        [Parameter(Mandatory)] $Manifest,
        [Parameter(Mandatory)] [string[]]$DiskPaths,
        [Parameter(Mandatory)] $DiskByPath,
        [Parameter(Mandatory)] $DiskDirs
    )
    # --- models: sets and counts from the index -------------------------------------------
    $models = $manifest.models
    if ($null -eq $models) { throw 'the bundle manifest records no models.' }
    $checkpoints = @($models.checkpoints)
    if ($checkpoints.Count -lt 1) { throw 'the bundle manifest records no BookNLP checkpoints.' }
    if (-not (Test-BundleVerifyDirPresent -Release $Release -Relative 'models/booknlp' -DiskDirs $diskDirs)) { throw 'the release ships no models/booknlp folder.' }
    Assert-BundleSet -Label 'models/booknlp' `
        -Recorded @($checkpoints | ForEach-Object { [string]$_.path }) `
        -OnDisk (Get-BundleVerifySubset -Paths $diskPaths -Prefix 'models/booknlp/')

    $repos = @($models.huggingface)
    if ($repos.Count -lt 1) { throw 'the bundle manifest records no Hugging Face repositories.' }
    $refPaths = [System.Collections.Generic.List[string]]::new()
    foreach ($repo in $repos) {
        $refsRelative = [string]$repo.refs_path
        if (-not $diskByPath.ContainsKey($refsRelative)) {
            throw "Hugging Face repository $($repo.repo) ref is missing: $refsRelative"
        }
        $refPaths.Add($refsRelative)
        $commit = ([System.IO.File]::ReadAllText((Get-BundleFullPath -Release $Release -Relative $refsRelative))).Trim()
        if ($commit -ne [string]$repo.commit) {
            throw "Hugging Face repository $($repo.repo) ref $refsRelative points at $commit, the bundle manifest records $($repo.commit)."
        }
        $files = @($repo.files)
        if ($files.Count -lt 1) { throw "Hugging Face repository $($repo.repo) records no files." }
        $snapshotRelative = if ($repo.snapshot) { [string]$repo.snapshot } else { (Split-Path -Parent $refsRelative) -replace '/refs$', "/snapshots/$commit" }
        if (-not (Test-BundleVerifyDirPresent -Release $Release -Relative $snapshotRelative -DiskDirs $diskDirs)) {
            throw "Hugging Face snapshot is missing: $snapshotRelative"
        }
        Assert-BundleSet -Label "Hugging Face snapshot $snapshotRelative" `
            -Recorded @($files | ForEach-Object { [string]$_.path }) `
            -OnDisk (Get-BundleVerifySubset -Paths $diskPaths -Prefix "$snapshotRelative/")
    }

    $spacy = $models.spacy
    if ($null -eq $spacy) { throw 'the bundle manifest records no spaCy pipeline.' }
    if (-not (Test-BundleVerifyDirPresent -Release $Release -Relative ([string]$spacy.path) -DiskDirs $diskDirs)) { throw "the spaCy pipeline is missing: $($spacy.path)" }
    $spacySubset = Get-BundleVerifySubset -Paths $diskPaths -Prefix "$([string]$spacy.path)/"
    if ($spacySubset.Count -ne [int]$spacy.file_count) {
        throw "the spaCy pipeline $($spacy.path) carries $($spacySubset.Count) files, the bundle manifest records $($spacy.file_count)."
    }
    $spacyTotal = [long]0
    foreach ($path in $spacySubset) { $spacyTotal += [long]$diskByPath[$path].bytes }
    if ($spacyTotal -ne [long]$spacy.total_bytes) {
        throw "the spaCy pipeline $($spacy.path) is $spacyTotal bytes, the bundle manifest records $($spacy.total_bytes)."
    }
    $recordedSpacyFiles = @($spacy.files)
    if ($recordedSpacyFiles.Count -lt 1) { throw "the bundle manifest records no per-file hashes for the spaCy pipeline $($spacy.path)." }
    Assert-BundleSet -Label "spaCy pipeline $($spacy.path)" `
        -Recorded @($recordedSpacyFiles | ForEach-Object { [string]$_.path }) -OnDisk $spacySubset

    # --- FFmpeg ----------------------------------------------------------------------------
    $ffmpeg = $manifest.ffmpeg
    if ($null -eq $ffmpeg) { throw 'the bundle manifest records no FFmpeg tools.' }
    $tools = @($ffmpeg.tools)
    if ($tools.Count -lt 1) { throw 'the bundle manifest records no FFmpeg tools.' }
    if ($ffmpeg.libopus_required -ne $true) {
        throw "the bundle manifest does not record the libopus requirement (required_encoder '$($ffmpeg.required_encoder)')."
    }
    $directory = [string]$ffmpeg.directory
    Assert-BundleSet -Label "FFmpeg directory $directory" `
        -Recorded @($tools | ForEach-Object { [string]$_.name }) `
        -OnDisk (Get-BundleVerifyDirectoryNames -Paths $diskPaths -Directory $directory)
    return @($refPaths)
}