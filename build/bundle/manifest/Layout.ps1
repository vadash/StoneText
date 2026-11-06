<#
.SYNOPSIS
    The spec 15.2 layout evidence: the required table, the ._pth contract and the forbidden scan.

.DESCRIPTION
    Loaded by build/bundle/BundleManifest.ps1 after Release.ps1. The required-element table is the single
    authority the record and the verifier both walk. The one release walk behind Get-BundleLayoutScan
    feeds every forbidden rule at once - machine state, ffplay, development-virtualenv markers and the
    .pth inventory - so recording the layout costs one pass rather than five on a 23,000-file release.
    Only Assert-BundleLayout, in Assertions.ps1, is allowed to throw on what this part observes.
#>

# The spec's 15.2 bundle table in one place: the release section walks it to record what each
# element actually is, and Assert-BundleLayout walks the same table to re-check it, so the record
# and the verifier can never describe two different layouts. Each entry is a release-relative
# path and the kind the table requires there. The Phonon rows come from the pinned components:
# one directory per staged component and one file per tool and per library it carries.
function Get-BundleRequiredLayoutElements {
    param(
        [Parameter(Mandatory)] [AllowEmptyCollection()] [object[]]$PhononComponents
    )

    $components = @($PhononComponents)
    if ($components.Count -lt 1) {
        throw 'the Phonon pin lists no components, so the bundle layout has no Phonon rows; pin at least one component.'
    }
    $elements = [System.Collections.Generic.List[object]]::new()
    foreach ($element in @(
            @{ path = 'StoneText.exe'; kind = 'file' }
            @{ path = 'StoneText.dll'; kind = 'file' }
            @{ path = 'StoneText.runtimeconfig.json'; kind = 'file' }
            @{ path = 'StoneText.deps.json'; kind = 'file' }
            @{ path = 'config.json'; kind = 'file' }
            @{ path = 'worker-manifest.json'; kind = 'file' }
            @{ path = 'workers/booknlp'; kind = 'dir' }
            @{ path = 'workers/edge'; kind = 'dir' }
            @{ path = 'workers/omnivoice'; kind = 'dir' }
            @{ path = 'workers/stt'; kind = 'dir' }
            @{ path = 'workers/booknlp/worker.py'; kind = 'file' }
            @{ path = 'workers/edge/worker.py'; kind = 'file' }
            @{ path = 'workers/omnivoice/worker.py'; kind = 'file' }
            @{ path = 'workers/stt/worker.py'; kind = 'file' }
            @{ path = 'workers/booknlp/protocol.py'; kind = 'file' }
            @{ path = 'workers/edge/protocol.py'; kind = 'file' }
            @{ path = 'workers/omnivoice/protocol.py'; kind = 'file' }
            @{ path = 'workers/stt/protocol.py'; kind = 'file' }
            @{ path = 'workers/shared/protocol.py'; kind = 'file' }
            @{ path = 'runtime/booknlp'; kind = 'dir' }
            @{ path = 'runtime/edge'; kind = 'dir' }
            @{ path = 'runtime/omnivoice'; kind = 'dir' }
            @{ path = 'runtime/stt'; kind = 'dir' }
            @{ path = 'runtime/ffmpeg'; kind = 'dir' }
            @{ path = 'runtime/booknlp/python.exe'; kind = 'file' }
            @{ path = 'runtime/edge/python.exe'; kind = 'file' }
            @{ path = 'runtime/omnivoice/python.exe'; kind = 'file' }
            @{ path = 'runtime/stt/python.exe'; kind = 'file' }
            @{ path = 'runtime/booknlp/python312._pth'; kind = 'file' }
            @{ path = 'runtime/edge/python312._pth'; kind = 'file' }
            @{ path = 'runtime/omnivoice/python312._pth'; kind = 'file' }
            @{ path = 'runtime/stt/python312._pth'; kind = 'file' }
            @{ path = 'runtime/ffmpeg/ffmpeg.exe'; kind = 'file' }
            @{ path = 'runtime/ffmpeg/ffprobe.exe'; kind = 'file' }
            @{ path = 'models/booknlp/big'; kind = 'dir' }
            @{ path = 'models/huggingface'; kind = 'dir' }
            @{ path = 'models/spacy'; kind = 'dir' }
        )) {
        $elements.Add($element)
    }
    foreach ($component in $components) {
        $id = [string]$component.id
        # A pin component carries staged_path; a recorded manifest component carries the same
        # value as directory. Both feed this one table.
        $staged = [string]$component.staged_path
        if (-not $staged) { $staged = [string]$component.directory }
        $directory = ($staged -replace '\\', '/').TrimEnd('/')
        if (-not $directory) { throw "the Phonon component '$id' records no staged path." }
        $tools = @($component.tools)
        if ($tools.Count -lt 1) { throw "the Phonon pin lists no tools for component '$id'." }
        $elements.Add(@{ path = $directory; kind = 'dir' })
        foreach ($tool in $tools) {
            $name = [string]$tool.name
            if (-not $name) { throw "the Phonon pin lists a tool with no name for component '$id'." }
            $elements.Add(@{ path = "$directory/$name"; kind = 'file' })
        }
        foreach ($library in @($component.libraries)) {
            $name = [string]$library.name
            if (-not $name) { throw "the Phonon pin lists a library with no name for component '$id'." }
            $elements.Add(@{ path = "$directory/$name"; kind = 'file' })
        }
    }
    return @($elements)
}

# The four lines a shipped ._pth must express, in order: the stdlib zip, the runtime directory
# itself, the vendored packages root, and the worker code above it. The fourth line carries the
# runtime's own name, so one runtime's ._pth cannot be pasted into the other and still read as
# canonical.
function Get-BundleCanonicalPthLines {
    param([Parameter(Mandatory)] [string]$Runtime)
    return @('python312.zip', '.', 'packages', "../../workers/$Runtime")
}

# Whether a recorded ._pth line list is exactly the canonical four for that runtime. Compared
# ordinally: a case-folded or reordered list is a different import path, not the same one.
function Test-BundleCanonicalPthLines {
    param(
        [Parameter(Mandatory)] [string]$Runtime,
        [string[]]$Lines = @()
    )

    $canonical = @(Get-BundleCanonicalPthLines -Runtime $Runtime)
    $actual = @($Lines | ForEach-Object { [string]$_ })
    if ($actual.Count -ne $canonical.Count) { return $false }
    for ($i = 0; $i -lt $canonical.Count; $i++) {
        if ($actual[$i] -cne $canonical[$i]) { return $false }
    }
    return $true
}

# One required element against disk. The error names what the path IS instead of what it must
# be, because "there is a file where the directory belongs" is the fact a reader acts on. The
# writer and Assert-BundleLayout both come through here, so neither can disagree about what a
# wrong kind means.
function Resolve-BundleLayoutElement {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] $Element)

    $relative = [string]$Element.path
    $kind = [string]$Element.kind
    $wanted = if ($kind -eq 'dir') { 'directory' } else { 'file' }
    $full = Get-BundleFullPath -Release $Release -Relative $relative
    if (-not (Test-Path -LiteralPath $full)) {
        throw "the bundle layout is missing a required ${wanted}: $relative (expected at $full)"
    }
    $isDirectory = Test-Path -LiteralPath $full -PathType Container
    if ($kind -eq 'dir' -and -not $isDirectory) {
        throw "the bundle layout requires a directory at $relative, but the release holds a file there."
    }
    if ($kind -eq 'file' -and $isDirectory) {
        throw "the bundle layout requires a file at $relative, but the release holds a directory there."
    }
    return [ordered]@{ path = $relative; kind = $kind }
}

# How a shipped .pth is accounted for: a path under runtime/<name>/packages is covered when one
# of that packages tree's RECORDs lists it (setuptools ships distutils-precedence.pth that way).
# A path outside such a tree is covered by nothing. Each RECORD entry resolves through the one
# --target rule, so an entry that escapes the packages root throws instead of quietly failing to
# cover. Assert-BundlePurity throws on the uncovered ones; the layout record stores the observed
# coverage as explicit evidence.
function Get-BundlePthCoverage {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] [string]$Relative)

    $result = [ordered]@{ relative = $Relative; packages_root = ''; covered = $false }
    $match = [regex]::Match($Relative, '^runtime/([^/]+)/packages/.+$')
    if (-not $match.Success) { return $result }
    $packagesRelative = "runtime/$($match.Groups[1].Value)/packages"
    $result.packages_root = $packagesRelative
    $packagesRoot = Get-BundleFullPath -Release $Release -Relative $packagesRelative
    if (-not (Test-Path -LiteralPath $packagesRoot -PathType Container)) { return $result }
    $pthFull = [System.IO.Path]::GetFullPath((Get-BundleFullPath -Release $Release -Relative $Relative))
    foreach ($record in @(Get-ChildItem -LiteralPath $packagesRoot -Directory -Force -Filter '*.dist-info' -ErrorAction Stop)) {
        $recordPath = Join-Path $record.FullName 'RECORD'
        if (-not (Test-Path -LiteralPath $recordPath -PathType Leaf)) { continue }
        foreach ($line in @(Get-Content -LiteralPath $recordPath)) {
            if (-not $line.Trim()) { continue }
            $fields = @(ConvertFrom-Csv -InputObject $line -Header 'relativePath', 'hash', 'size')
            $target = Resolve-BundleRecordTarget -PackagesRoot $packagesRoot -Relative $fields[0].relativePath
            if ($target -eq $pthFull) {
                $result.covered = $true
                return $result
            }
        }
    }
    return $result
}

# One walk of the release feeds every layout rule: the machine-state counts Assert-BundlePurity
# refuses to ship, the ffplay probe, the development-virtualenv markers and the .pth inventory.
# Doing it once keeps the record affordable on a 23,000-file release.
function Get-BundleLayoutScan {
    param([Parameter(Mandatory)] [string]$Release)

    $root = [System.IO.Path]::GetFullPath($Release)
    if (-not (Test-Path -LiteralPath $root -PathType Container)) { throw "release folder is missing: $root" }
    $dirs = @(Get-ChildItem -LiteralPath $root -Recurse -Directory -Force -ErrorAction Stop)
    $files = @(Get-ChildItem -LiteralPath $root -Recurse -File -Force -ErrorAction Stop)

    $machineCounts = [System.Collections.Generic.List[object]]::new()
    $machineHits = [System.Collections.Generic.List[string]]::new()
    foreach ($pattern in @(
            @{ pattern = '__pycache__'; kind = 'dir' }
            @{ pattern = 'site-packages'; kind = 'dir' }
            @{ pattern = 'pyvenv.cfg'; kind = 'file' }
            @{ pattern = '*.pyc'; kind = 'file' })) {
        $found = if ($pattern.kind -eq 'dir') {
            @($dirs | Where-Object { $_.Name -like $pattern.pattern })
        } else {
            @($files | Where-Object { $_.Name -like $pattern.pattern })
        }
        $machineCounts.Add([ordered]@{ pattern = $pattern.pattern; kind = $pattern.kind; matches = $found.Count })
        # A leaking proof writes hundreds of these; the first ten still name the tree that leaked
        # while keeping the record small.
        foreach ($item in @($found | Select-Object -First 10)) {
            $machineHits.Add((Get-BundleRelativePath -Release $root -Full $item.FullName))
        }
    }

    # Development-virtualenv markers are only meaningful at an application folder's root: a venv
    # is what got staged there by mistake. "Lib"/"Scripts" are deliberately NOT scanned - the
    # vendored package trees legitimately carry numpy/lib, torch/lib and googlemock/scripts, so a
    # tree-wide Lib/Scripts scan would flag correct content. Those two names only mark a venv when
    # they sit beside a .venv/venv/pyvenv.cfg at the release root, and pyvenv.cfg is already
    # refused tree-wide by Assert-BundlePurity.
    $venvRoots = [System.Collections.Generic.List[string]]::new()
    $venvRoots.Add('.')
    $runtimeRoot = Join-Path $root 'runtime'
    foreach ($dir in @($dirs | Where-Object { $_.Parent -and $_.Parent.FullName -eq $runtimeRoot })) {
        $venvRoots.Add((Get-BundleRelativePath -Release $root -Full $dir.FullName))
    }
    $venvMarkers = @('.venv', 'venv', 'uv.lock', 'pyproject.toml', 'requirements*.txt')
    $venvMatches = [System.Collections.Generic.List[string]]::new()
    foreach ($relativeRoot in $venvRoots) {
        $rootFull = Get-BundleFullPath -Release $root -Relative $relativeRoot
        # Names are compared here rather than through -Filter: the filesystem's filter also matches
        # 8.3 short names, which would let an unrelated entry report itself as a marker.
        foreach ($item in @(Get-ChildItem -LiteralPath $rootFull -Force -ErrorAction SilentlyContinue)) {
            foreach ($marker in $venvMarkers) {
                if ($item.Name -like $marker) {
                    $venvMatches.Add((Get-BundleRelativePath -Release $root -Full $item.FullName))
                    break
                }
            }
        }
    }

    # ".pth" and "._pth" are different suffixes to a filesystem filter, so the inventory tests the
    # name rather than trusting one wildcard to catch both.
    $pthFiles = [System.Collections.Generic.List[string]]::new()
    foreach ($file in $files) {
        if ($file.Name -match '(?i)\._?pth$') {
            $pthFiles.Add((Get-BundleRelativePath -Release $root -Full $file.FullName))
        }
    }

    $ffplayRelative = 'runtime/ffmpeg/ffplay.exe'
    return [ordered]@{
        machine_state    = [ordered]@{
            scope  = 'release tree, recursive'
            counts = @($machineCounts)
            hits   = @($machineHits | Sort-Object -Unique)
        }
        ffplay           = [ordered]@{
            path    = $ffplayRelative
            present = [bool](Test-Path -LiteralPath (Get-BundleFullPath -Release $root -Relative $ffplayRelative))
        }
        development_venv = [ordered]@{
            scope   = 'release root and each runtime/* root, not recursive'
            roots   = @($venvRoots)
            markers = @($venvMarkers)
            matches = @($venvMatches | Sort-Object -Unique)
        }
        pth_files        = @($pthFiles | Sort-Object)
    }
}

# The shipped config.json contract (spec 15.3/22): the file exists, parses, carries a string
# data_root, and ships the empty placeholder - the bundle carries an example, never a machine
# path. The observed value is recorded even when it is wrong, so the assert can name the value it
# refuses; only the assert is allowed to throw.
function Get-BundleConfigLayout {
    param([Parameter(Mandatory)] [string]$Release)

    $relative = 'config.json'
    $record = [ordered]@{
        path                = $relative
        present             = $false
        parses              = $false
        data_root_present   = $false
        data_root_value     = ''
        data_root_is_string = $false
        is_absolute         = $false
        error               = ''
    }
    $full = Get-BundleFullPath -Release $Release -Relative $relative
    if (-not (Test-Path -LiteralPath $full -PathType Leaf)) { return $record }
    $record.present = $true
    try {
        $config = Get-Content -LiteralPath $full -Raw -ErrorAction Stop | ConvertFrom-Json -ErrorAction Stop
    } catch {
        $record.error = [string]$_.Exception.Message
        return $record
    }
    $record.parses = $true
    $property = $config.PSObject.Properties['data_root']
    if ($null -eq $property) { return $record }
    $record.data_root_present = $true
    if ($property.Value -is [string]) {
        $record.data_root_is_string = $true
        $record.data_root_value = [string]$property.Value
        $record.is_absolute = [System.IO.Path]::IsPathRooted([string]$property.Value)
    } else {
        $record.data_root_value = [string]$property.Value
    }
    return $record
}

# The spec's 15.2 bundle table as its own evidence: every required element with the kind it has,
# the forbidden-element scan (machine state counts, ffplay, development-virtualenv markers, the
# .pth inventory), the config.json data_root contract, and each interpreter's ._pth contract.
# Assert-BundleLayout re-derives all of it from disk.
function Get-BundleLayoutSection {
    param(
        [Parameter(Mandatory)] [string]$Release,
        [Parameter(Mandatory)] [AllowEmptyCollection()] [object[]]$Interpreters,
        [Parameter(Mandatory)] [AllowEmptyCollection()] [object[]]$PhononComponents
    )

    $required = [System.Collections.Generic.List[object]]::new()
    foreach ($element in @(Get-BundleRequiredLayoutElements -PhononComponents $PhononComponents)) {
        $required.Add((Resolve-BundleLayoutElement -Release $Release -Element $element))
    }
    $scan = Get-BundleLayoutScan -Release $Release

    # The two runtime ._pth files are taken from the interpreters section: it already hashed them,
    # so the layout evidence costs no extra read.
    $runtimePth = [System.Collections.Generic.List[object]]::new()
    $interpreterPth = [System.Collections.Generic.List[object]]::new()
    foreach ($interpreter in @($Interpreters)) {
        $name = [string]$interpreter.name
        $path = [string]$interpreter.pth_path
        $lines = @($interpreter.pth_lines | ForEach-Object { [string]$_ })
        $canonical = @(Get-BundleCanonicalPthLines -Runtime $name)
        $conforms = Test-BundleCanonicalPthLines -Runtime $name -Lines $lines
        $runtimePth.Add([ordered]@{
                path    = $path
                runtime = $name
                sha256  = [string]$interpreter.pth_sha256
                lines   = $lines
            })
        $interpreterPth.Add([ordered]@{
                name            = $name
                path            = $path
                lines           = $lines
                canonical_lines = $canonical
                conforms        = $conforms
            })
    }
    $runtimePaths = @($runtimePth | ForEach-Object { [string]$_.path })

    $vendoredPth = [System.Collections.Generic.List[object]]::new()
    foreach ($relative in @($scan.pth_files)) {
        if ($runtimePaths -contains $relative) { continue }
        $coverage = Get-BundlePthCoverage -Release $Release -Relative $relative
        $vendoredPth.Add([ordered]@{
                path                = $relative
                packages_root       = [string]$coverage.packages_root
                recorded_by_package = [bool]$coverage.covered
            })
    }

    return [ordered]@{
        spec            = '15.2'
        required_count  = $required.Count
        required        = @($required)
        forbidden       = [ordered]@{
            machine_state    = $scan.machine_state
            ffplay           = $scan.ffplay
            development_venv = $scan.development_venv
            pth              = [ordered]@{
                runtime  = @($runtimePth)
                vendored = @($vendoredPth)
            }
        }
        config          = Get-BundleConfigLayout -Release $Release
        interpreter_pth = @($interpreterPth)
    }
}
