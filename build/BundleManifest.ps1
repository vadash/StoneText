<#
.SYNOPSIS
    Records the assembled portable bundle and re-verifies it from the release's own files.

.DESCRIPTION
    The worker manifest pins what the bundle pipeline PRODUCED; this manifest records what the
    published folder actually CONTAINS once staging and the runtime proofs have run: the app
    binaries, the .NET host files that prove the runtime patch, both Python interpreters with
    their native DLLs, every vendored distribution's RECORD, the owned patch targets, the model
    checkpoints, tokenizer snapshots, the spaCy pipeline, the FFmpeg pair, and the tree totals.

    Every number here is computed by hashing the release's own files, never re-copied from the
    worker manifest: a staging step that landed the wrong bytes must be visible in this record,
    not laundered through a pin. Assert-BundleManifest then re-derives each number from disk and
    names the concrete path that disagreed.

    The one thing a manifest cannot record is itself, so the manifest file is excluded from the
    bundle totals on both the write and the verify side.

    Invoke-BundleManifestSelfTest proves the acceptance and every named rejection against a
    synthetic release, so the checks cannot rot into prose.
#>

$script:BundleManifestSchemaVersion = 1
$script:BundleManifestFileName = 'bundle-manifest.json'

# --- paths and hashes ----------------------------------------------------------------

# Final path segment of a forward-slash manifest path. Split-Path -Leaf only understands the
# platform separator, and every recorded path uses '/'.
function Get-BundlePathLeaf {
    param([Parameter(Mandatory)] [string]$Path)
    $parts = @($Path -split '[\\/]' | Where-Object { $_ -ne '' })
    return $parts[$parts.Count - 1]
}

# Release-relative (forward-slash) path to a filesystem path under the release folder.
function Get-BundleFullPath {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] [string]$Relative)
    return (Join-Path $Release ($Relative -replace '/', '\'))
}

# Filesystem path back to the forward-slash form every manifest record uses.
function Get-BundleRelativePath {
    param(
        [Parameter(Mandatory)] [string]$Release,
        [Parameter(Mandatory)] [string]$Full
    )
    $root = [System.IO.Path]::GetFullPath($Release).TrimEnd('\') + '\'
    $full = [System.IO.Path]::GetFullPath($Full)
    if (-not $full.StartsWith($root, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "path $full is outside the release root $root."
    }
    return ($full.Substring($root.Length) -replace '\\', '/')
}

# One file's production-relative path, byte count and SHA-256, read from disk now.
function Get-BundleFileRecord {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] [string]$Relative)

    $full = Get-BundleFullPath -Release $Release -Relative $Relative
    if (-not (Test-Path -LiteralPath $full -PathType Leaf)) {
        throw "release file is missing: $Relative (expected at $full)"
    }
    return [ordered]@{
        path   = $Relative
        bytes  = [long](Get-Item -LiteralPath $full).Length
        sha256 = Get-BuildSha256 $full
    }
}

# Re-verifies one recorded file against disk and names both the path and what disagreed.
function Assert-BundleFileRecord {
    param(
        [Parameter(Mandatory)] [string]$Release,
        [Parameter(Mandatory)] $Record,
        [Parameter(Mandatory)] [string]$Label
    )

    $relative = [string]$Record.path
    $full = Get-BundleFullPath -Release $Release -Relative $relative
    if (-not (Test-Path -LiteralPath $full -PathType Leaf)) {
        throw "$Label is missing: $relative (expected at $full)"
    }
    $length = [long](Get-Item -LiteralPath $full).Length
    if ($length -ne [long]$Record.bytes) {
        throw "$Label $relative is $length bytes, the bundle manifest records $($Record.bytes)."
    }
    $actual = Get-BuildSha256 $full
    if ($actual -ne [string]$Record.sha256) {
        throw "$Label $relative has sha256 $actual, the bundle manifest records $($Record.sha256); the release drifted from the recorded bundle."
    }
    return $full
}

# Every file in the release except the manifest itself: the one authority for tree totals.
function Get-BundleFileIndex {
    param([Parameter(Mandatory)] [string]$Release, [string]$ExcludeRelative)

    $root = [System.IO.Path]::GetFullPath($Release)
    if (-not (Test-Path -LiteralPath $root -PathType Container)) {
        throw "release folder is missing: $root"
    }
    $exclude = $null
    if ($ExcludeRelative) {
        $exclude = [System.IO.Path]::GetFullPath((Get-BundleFullPath -Release $root -Relative $ExcludeRelative))
    }
    $records = [System.Collections.Generic.List[object]]::new()
    foreach ($file in @(Get-ChildItem -LiteralPath $root -Recurse -File -Force -ErrorAction Stop)) {
        if ($exclude -and $file.FullName.Equals($exclude, [System.StringComparison]::OrdinalIgnoreCase)) { continue }
        $records.Add([pscustomobject]@{
            path  = (Get-BundleRelativePath -Release $root -Full $file.FullName)
            bytes = [long]$file.Length
        })
    }
    return @($records | Sort-Object -Property path)
}

# Sums and counts an index subset by prefix; the release walk happens once per manifest.
function Measure-BundleIndex {
    param([object[]]$Index, [string]$Prefix)

    $files = @($Index | Where-Object { $_.path.StartsWith($Prefix, [System.StringComparison]::Ordinal) })
    $bytes = [long]0
    foreach ($file in $files) { $bytes += [long]$file.bytes }
    return [ordered]@{ bytes = $bytes; files = $files.Count }
}

# Compares a recorded set against what is on disk and names the concrete difference.
function Assert-BundleSet {
    param(
        [Parameter(Mandatory)] [string]$Label,
        [string[]]$Recorded = @(),
        [string[]]$OnDisk = @()
    )

    $missing = @($Recorded | Where-Object { $OnDisk -notcontains $_ } | Sort-Object)
    if ($missing.Count -gt 0) {
        throw "$Label is missing: $($missing -join '; ')."
    }
    $extra = @($OnDisk | Where-Object { $Recorded -notcontains $_ } | Sort-Object)
    if ($extra.Count -gt 0) {
        throw "$Label carries files the bundle manifest does not record: $($extra -join '; ')."
    }
}

# --- host, app and sdk ----------------------------------------------------------------

# What this manifest was produced on. Fake numbers here would make a bug report worthless.
function Get-BundleHostIdentity {
    $os = Get-CimInstance -ClassName Win32_OperatingSystem -ErrorAction Stop
    $computer = Get-CimInstance -ClassName Win32_ComputerSystem -ErrorAction Stop
    return [ordered]@{
        os_caption          = [string]$os.Caption
        os_version          = [string]$os.Version
        os_build            = [string]$os.BuildNumber
        os_architecture     = [string]$env:PROCESSOR_ARCHITECTURE
        processor_count     = [int][System.Environment]::ProcessorCount
        total_memory_bytes  = [long]$computer.TotalPhysicalMemory
        is_64bit_process    = [bool][System.Environment]::Is64BitProcess
        is_64bit_os         = [bool][System.Environment]::Is64BitOperatingSystem
        powershell_version  = $PSVersionTable.PSVersion.ToString()
    }
}

# The version resource of a shipped binary, commas normalized to dots. An empty string means
# the file carries no version resource (a synthetic fixture binary, never a real tool).
function Get-BundleFileVersion {
    param([Parameter(Mandatory)] [string]$Path)
    $info = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($Path)
    $text = if ($info.ProductVersion) { [string]$info.ProductVersion } else { [string]$info.FileVersion }
    if (-not $text) { return '' }
    return (($text -replace ',', '.') -replace '\s+', ' ').Trim()
}

# The app binaries and what the runtimeconfig says they were built against.
function Get-BundleAppSection {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] $PublishPin)

    $names = @('StoneText.exe', 'StoneText.dll', 'StoneText.runtimeconfig.json')
    $files = [ordered]@{}
    foreach ($name in $names) { $files[$name] = Get-BundleFileRecord -Release $Release -Relative $name }

    $configPath = Get-BundleFullPath -Release $Release -Relative 'StoneText.runtimeconfig.json'
    $config = Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json
    $frameworks = @($config.runtimeOptions.includedFrameworks)
    if ($frameworks.Count -lt 1) {
        throw "StoneText.runtimeconfig.json declares no includedFrameworks; the bundle cannot prove its runtime patch."
    }
    $frameworkNames = @($frameworks | ForEach-Object { [string]$_.name })
    return [ordered]@{
        exe                        = $files['StoneText.exe']
        dll                        = $files['StoneText.dll']
        runtimeconfig              = $files['StoneText.runtimeconfig.json']
        target_framework           = [string]$config.runtimeOptions.tfm
        framework                  = [string]$frameworks[0].name
        framework_version          = [string]$frameworks[0].version
        frameworks                 = $frameworkNames
        pinned_framework_version   = [string]$PublishPin.runtimeVersion
    }
}

function Get-BundleSdkSection {
    param([Parameter(Mandatory)] $PublishPin, [Parameter(Mandatory)] [string]$SdkVersion)

    if (-not $SdkVersion) { throw 'the observed SDK version is required to record the bundle.' }
    return [ordered]@{
        pinned                 = [string]$PublishPin.sdkVersion
        observed               = [string]$SdkVersion
        runtime_version_pinned = [string]$PublishPin.runtimeVersion
        runtime_identifier     = [string]$PublishPin.runtimeIdentifier
        configuration          = [string]$PublishPin.configuration
    }
}

# The host files shipped next to the exe that prove which .NET runtime patch is in the folder.
function Get-BundleRuntimePinSection {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] $PublishPin)

    $pinned = [string]$PublishPin.runtimeVersion
    if (-not $pinned) { throw 'publish.json records no runtimeVersion; the runtime patch cannot be proven.' }
    $files = [System.Collections.Generic.List[object]]::new()
    foreach ($name in @('hostfxr.dll', 'hostpolicy.dll', 'coreclr.dll')) {
        if (-not (Test-Path -LiteralPath (Get-BundleFullPath -Release $Release -Relative $name) -PathType Leaf)) { continue }
        $record = Get-BundleFileRecord -Release $Release -Relative $name
        $observed = Get-BundleFileVersion -Path (Get-BundleFullPath -Release $Release -Relative $name)
        $files.Add([ordered]@{
            name               = $name
            path               = $record.path
            bytes              = $record.bytes
            sha256             = $record.sha256
            product_version    = $observed
            version_checked    = [bool]$observed
            version_matches_pin = if ($observed) { $observed.StartsWith($pinned, [System.StringComparison]::Ordinal) } else { $false }
        })
    }
    if ($files.Count -lt 1) {
        throw "the release ships no .NET host files: $Release"
    }
    return [ordered]@{ pinned_version = $pinned; files = @($files) }
}

# --- interpreters --------------------------------------------------------------------

# Every *.dll in the runtime root except the vendored tree: these are the app-local non-OS
# natives the interpreter itself needs, and they are the files a machine-state dependency
# would hide in.
function Get-BundleNativeDlls {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] [string]$RuntimeDirectory)

    $root = Get-BundleFullPath -Release $Release -Relative $RuntimeDirectory
    $packages = [System.IO.Path]::GetFullPath((Join-Path $root 'packages')).TrimEnd('\') + '\'
    $dlls = [System.Collections.Generic.List[object]]::new()
    foreach ($file in @(Get-ChildItem -LiteralPath $root -File -Filter '*.dll' -Force -ErrorAction Stop)) {
        if ($file.FullName.StartsWith($packages, [System.StringComparison]::OrdinalIgnoreCase)) { continue }
        $dlls.Add((Get-BundleFileRecord -Release $Release -Relative (Get-BundleRelativePath -Release $Release -Full $file.FullName)))
    }
    return @($dlls | Sort-Object -Property path)
}

# One entry per worker runtime: the interpreter, its ._pth as it exists on disk, and every
# app-local native beside it. The section name and package map come from the worker manifest,
# so no runtime is named here.
function Get-BundleInterpreterSection {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] $WorkerManifest)

    $interpreters = [System.Collections.Generic.List[object]]::new()
    foreach ($name in @('booknlp', 'edge')) {
        $section = if ($name -eq 'booknlp') { $WorkerManifest.interpreter } else { $WorkerManifest.edge }
        if ($null -eq $section) { throw "worker-manifest.json has no '$name' interpreter record." }
        $runtimeDirectory = "runtime/$name"
        $exe = Get-BundleFileRecord -Release $Release -Relative ([string]$section.pythonExePath)
        $pthRelative = [string]$section.pthPath
        $pthFull = Get-BundleFullPath -Release $Release -Relative $pthRelative
        if (-not (Test-Path -LiteralPath $pthFull -PathType Leaf)) {
            throw "interpreter ._pth is missing: $pthRelative"
        }
        # A "._pth" is the shipped isolation contract: it lists exactly the roots the runtime
        # may import from, so the file is recorded verbatim rather than by hash alone. The lines
        # are cast to plain strings: Get-Content decorates each with PSPath/PSDrive, and
        # ConvertTo-Json would recurse through that provider graph instead of the text.
        $pthLines = [System.Collections.Generic.List[string]]::new()
        foreach ($line in @([System.IO.File]::ReadAllLines($pthFull))) {
            if ($line.Trim().Length -eq 0) { continue }
            $pthLines.Add([string]$line)
        }
        $interpreters.Add([ordered]@{
            name           = $name
            runtime_path   = $runtimeDirectory
            distribution   = [string]$section.distribution
            version        = [string]$section.version
            python_exe     = $exe
            pth_path       = $pthRelative
            pth_lines      = $pthLines
            pth_sha256     = Get-BuildSha256 $pthFull
            native_dlls    = @(Get-BundleNativeDlls -Release $Release -RuntimeDirectory $runtimeDirectory)
        })
    }
    return @($interpreters)
}

# --- packages, patches ----------------------------------------------------------------

# The prefix a RECORD's relative entries resolve against, mirroring the vendoring rule: for
# --target installs a leading "../../" denotes the packages root itself, and any remaining
# parent segment escapes and is refused.
function Resolve-BundleRecordTarget {
    param([Parameter(Mandatory)] [string]$PackagesRoot, [Parameter(Mandatory)] [string]$Relative)

    $stripped = $Relative -replace '^(?:[.][.][/\\])+', ''
    if (($stripped -split '[\\/]') -contains '..') {
        throw "RECORD entry $Relative escapes the vendored packages root: $PackagesRoot"
    }
    return [System.IO.Path]::GetFullPath((Join-Path ([System.IO.Path]::GetFullPath($PackagesRoot)) $stripped))
}

# Re-parses one dist-info RECORD from disk into entry count, byte count and hash, so the
# manifest records what the shipped metadata says, not what the build believed it wrote.
function Get-BundleRecordDigest {
    param([Parameter(Mandatory)] [string]$RecordPath)

    $bytes = [System.IO.File]::ReadAllBytes($RecordPath)
    $text = (New-Object System.Text.UTF8Encoding -ArgumentList $false).GetString($bytes)
    $entries = 0
    foreach ($line in ($text -split "\r?\n")) {
        if ($line -and $line.Trim()) { $entries++ }
    }
    return [ordered]@{
        sha256  = Get-BuildSha256 $RecordPath
        bytes   = [long]$bytes.Length
        entries = $entries
    }
}

# Every vendored distribution per runtime, with its RECORD verified against the tree it claims
# to describe. The package map comes from the worker manifest; the values come from disk.
function Get-BundlePackageSection {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] $WorkerManifest)

    $sections = [ordered]@{}
    foreach ($name in @('booknlp', 'edge')) {
        $key = if ($name -eq 'booknlp') { 'packages' } else { 'edgePackages' }
        $map = $WorkerManifest.$key
        if ($null -eq $map) { throw "worker-manifest.json has no '$key' package map." }
        $packages = [System.Collections.Generic.List[object]]::new()
        foreach ($property in @($map.PSObject.Properties)) {
            $entry = $property.Value
            $distInfo = [string]$entry.path
            $recordRelative = "$distInfo/RECORD"
            $recordFull = Get-BundleFullPath -Release $Release -Relative $recordRelative
            if (-not (Test-Path -LiteralPath $recordFull -PathType Leaf)) {
                throw "vendored distribution $($entry.distribution) $($entry.version) ships no RECORD at $recordRelative"
            }
            $digest = Get-BundleRecordDigest -RecordPath $recordFull
            $packages.Add([ordered]@{
                name          = [string]$entry.distribution
                version       = [string]$entry.version
                path          = $distInfo
                record_path   = $recordRelative
                record_sha256 = $digest.sha256
                record_bytes  = $digest.bytes
                record_entries = $digest.entries
            })
        }
        $sections[$name] = @($packages | Sort-Object -Property name)
    }
    return $sections
}

# Records the owned patches the worker manifest declares, plus each target's on-disk hash: the
# two files that make the pinned BookNLP/edge behaviour work are the ones most worth watching.
function Get-BundlePatchSection {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] $WorkerManifest)

    $patches = [System.Collections.Generic.List[object]]::new()
    foreach ($patch in @($WorkerManifest.patches)) {
        $targets = [System.Collections.Generic.List[object]]::new()
        foreach ($target in @($patch.targets)) {
            $record = Get-BundleFileRecord -Release $Release -Relative ([string]$target.path)
            $targets.Add([ordered]@{
                path   = $record.path
                bytes  = $record.bytes
                sha256 = $record.sha256
            })
        }
        if ($targets.Count -lt 1) { throw "owned patch $($patch.source) declares no targets." }
        $patches.Add([ordered]@{
            source  = [string]$patch.source
            targets = @($targets)
        })
    }
    if ($patches.Count -lt 1) { throw 'worker-manifest.json declares no owned patches.' }
    return @($patches)
}

# --- models --------------------------------------------------------------------------

# The BookNLP checkpoints: every model file the worker manifest pins under models/booknlp,
# re-hashed from the release. Nothing else may live there.
function Get-BundleCheckpointSection {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] $WorkerManifest)

    $checkpoints = [System.Collections.Generic.List[object]]::new()
    $recorded = [System.Collections.Generic.List[string]]::new()
    foreach ($property in @($WorkerManifest.models.PSObject.Properties)) {
        $entry = $property.Value
        $relative = [string]$entry.path
        if (-not $relative.StartsWith('models/booknlp/', [System.StringComparison]::Ordinal)) { continue }
        $record = Get-BundleFileRecord -Release $Release -Relative $relative
        $checkpoints.Add([ordered]@{
            name   = [System.IO.Path]::GetFileName($relative)
            path   = $record.path
            bytes  = $record.bytes
            sha256 = $record.sha256
        })
        $recorded.Add($relative)
    }
    if ($checkpoints.Count -lt 1) { throw 'worker-manifest.json pins no BookNLP checkpoints.' }

    # A checkpoint the manifest does not pin is an unpinned model, which is exactly the drift
    # this record exists to catch.
    $root = Get-BundleFullPath -Release $Release -Relative 'models/booknlp'
    if (-not (Test-Path -LiteralPath $root -PathType Container)) { throw "the release ships no models/booknlp folder: $root" }
    $onDisk = @(Get-ChildItem -LiteralPath $root -Recurse -File -Force | ForEach-Object {
            Get-BundleRelativePath -Release $Release -Full $_.FullName })
    Assert-BundleSet -Label 'models/booknlp' -Recorded @($recorded) -OnDisk $onDisk
    return @($checkpoints | Sort-Object -Property path)
}

# Each pinned Hugging Face repository as it sits on disk: the ref, the commit it resolves to,
# and every snapshot file hashed. The ref file is the offline-resolution contract, so it is
# recorded and cross-checked against the snapshot directory it points at.
function Get-BundleHuggingFaceSection {
    param([Parameter(Mandatory)] [string]$Release)

    $hubRelative = 'models/huggingface/hub'
    $hub = Get-BundleFullPath -Release $Release -Relative $hubRelative
    if (-not (Test-Path -LiteralPath $hub -PathType Container)) { throw "the release ships no Hugging Face cache: $hubRelative" }
    $repos = [System.Collections.Generic.List[object]]::new()
    foreach ($repoDir in @(Get-ChildItem -LiteralPath $hub -Directory -Force | Sort-Object -Property Name)) {
        $leaf = $repoDir.Name -replace '^models--', ''
        $repo = $leaf -replace '--', '/'
        $refsPath = "$hubRelative/$($repoDir.Name)/refs/main"
        $refsFull = Get-BundleFullPath -Release $Release -Relative $refsPath
        if (-not (Test-Path -LiteralPath $refsFull -PathType Leaf)) {
            throw "Hugging Face repository $repo ships no refs/main at $refsPath; offline resolution cannot pick a commit."
        }
        $commit = ([System.IO.File]::ReadAllText($refsFull)).Trim()
        if (-not $commit) { throw "Hugging Face repository $repo has an empty ref: $refsPath" }
        $snapshotRelative = "$hubRelative/$($repoDir.Name)/snapshots/$commit"
        $snapshotFull = Get-BundleFullPath -Release $Release -Relative $snapshotRelative
        if (-not (Test-Path -LiteralPath $snapshotFull -PathType Container)) {
            throw "Hugging Face repository $repo refs commit $commit, but $snapshotRelative does not exist."
        }
        $files = [System.Collections.Generic.List[object]]::new()
        foreach ($file in @(Get-ChildItem -LiteralPath $snapshotFull -Recurse -File -Force | Sort-Object -Property FullName)) {
            $record = Get-BundleFileRecord -Release $Release -Relative (Get-BundleRelativePath -Release $Release -Full $file.FullName)
            $files.Add([ordered]@{
                path   = $record.path
                name   = $file.Name
                bytes  = $record.bytes
                sha256 = $record.sha256
            })
        }
        if ($files.Count -lt 1) { throw "Hugging Face snapshot $snapshotRelative is empty." }
        $repos.Add([ordered]@{
            repo      = [string]$repo
            commit    = [string]$commit
            refs_path = $refsPath
            snapshot  = $snapshotRelative
            files     = @($files)
        })
    }
    if ($repos.Count -lt 1) { throw "the Hugging Face cache ships no repositories: $hubRelative" }
    return @($repos)
}

# The spaCy pipeline as it sits on disk, plus the config.cfg the loader reads.
function Get-BundleSpacySection {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] $WorkerManifest)

    $relative = [string]$WorkerManifest.spacyModel.path
    if (-not $relative) { throw 'worker-manifest.json records no spaCy pipeline path.' }
    $root = Get-BundleFullPath -Release $Release -Relative $relative
    if (-not (Test-Path -LiteralPath $root -PathType Container)) { throw "the spaCy pipeline is missing: $relative" }
    $files = @(Get-ChildItem -LiteralPath $root -Recurse -File -Force | Sort-Object -Property FullName)
    $total = [long]0
    $records = [System.Collections.Generic.List[object]]::new()
    foreach ($file in $files) {
        $total += [long]$file.Length
        # Counting files is not proof: a pipeline whose component bytes were swapped is still
        # the right size. Every file is hashed, so the model is pinned, not merely measured.
        $record = Get-BundleFileRecord -Release $Release -Relative (Get-BundleRelativePath -Release $Release -Full $file.FullName)
        $records.Add([ordered]@{
            path   = $record.path
            bytes  = $record.bytes
            sha256 = $record.sha256
        })
    }
    $configRelative = "$relative/config.cfg"
    $config = Get-BundleFileRecord -Release $Release -Relative $configRelative
    return [ordered]@{
        name          = [string]$WorkerManifest.spacyModel.name
        path          = $relative
        file_count    = $files.Count
        total_bytes   = $total
        config_path   = $configRelative
        config_bytes  = $config.bytes
        config_sha256 = $config.sha256
        files         = @($records)
    }
}

function Get-BundleModelsSection {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] $WorkerManifest)

    return [ordered]@{
        checkpoints = @(Get-BundleCheckpointSection -Release $Release -WorkerManifest $WorkerManifest)
        huggingface = @(Get-BundleHuggingFaceSection -Release $Release)
        spacy       = Get-BundleSpacySection -Release $Release -WorkerManifest $WorkerManifest
    }
}

# --- ffmpeg --------------------------------------------------------------------------

# The FFmpeg pair the export path shells out to, hashed where it ships, plus the absence of
# ffplay: a player next to a server binary is dead weight the spec forbids.
function Get-BundleFfmpegSection {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] $FfmpegPin)

    $directory = [string]$FfmpegPin.staged_path
    if (-not $directory) { throw 'ffmpeg-manifest.json records no staged_path.' }
    $tools = [System.Collections.Generic.List[object]]::new()
    foreach ($tool in @($FfmpegPin.tools)) {
        $relative = "$directory/$($tool.name)"
        $record = Get-BundleFileRecord -Release $Release -Relative $relative
        $tools.Add([ordered]@{
            name   = [string]$tool.name
            path   = $record.path
            bytes  = $record.bytes
            sha256 = $record.sha256
        })
    }
    if ($tools.Count -lt 1) { throw 'ffmpeg-manifest.json pins no tools.' }
    $ffplay = "$directory/ffplay.exe"
    if (Test-Path -LiteralPath (Get-BundleFullPath -Release $Release -Relative $ffplay)) {
        throw "the release ships $ffplay; the bundle carries ffmpeg and ffprobe only."
    }
    return [ordered]@{
        version         = [string]$FfmpegPin.version
        directory       = $directory
        tools           = @($tools | Sort-Object -Property name)
        required_encoder = [string]$FfmpegPin.required_encoder
        libopus_required = ([string]$FfmpegPin.required_encoder -eq 'libopus')
        ffplay_present  = $false
    }
}

# --- bundle totals -------------------------------------------------------------------

# The release's own tree, measured once: total size and the four areas the spec sizes by.
function Get-BundleTotals {
    param([Parameter(Mandatory)] [string]$Release)

    $index = @(Get-BundleFileIndex -Release $Release -ExcludeRelative $script:BundleManifestFileName)
    $runtime = Measure-BundleIndex -Index $index -Prefix 'runtime/'
    $models = Measure-BundleIndex -Index $index -Prefix 'models/'
    $workers = Measure-BundleIndex -Index $index -Prefix 'workers/'
    $total = [long]0
    foreach ($file in $index) { $total += [long]$file.bytes }
    $app = $total - $runtime.bytes - $models.bytes - $workers.bytes
    return [ordered]@{
        total_bytes = $total
        total_files = $index.Count
        areas       = [ordered]@{
            runtime = $runtime
            models  = $models
            workers = $workers
            app     = [ordered]@{ bytes = $app; files = $index.Count - $runtime.files - $models.files - $workers.files }
        }
    }
}

# --- manifest assembly ---------------------------------------------------------------

# Builds the complete manifest object from the release's own files. Every hash in the result
# was computed by reading the release a moment ago; the three inputs supply only which paths
# and which versions the build intended.
function New-BundleManifest {
    param(
        [Parameter(Mandatory)] [string]$Release,
        [Parameter(Mandatory)] [string]$PublishManifestPath,
        [Parameter(Mandatory)] [string]$WorkerManifestPath,
        [Parameter(Mandatory)] [string]$FfmpegManifestPath,
        [Parameter(Mandatory)] [string]$SdkVersion
    )

    if (-not (Test-Path -LiteralPath $Release -PathType Container)) { throw "release folder is missing: $Release" }
    $publishPin = Get-Content -LiteralPath $PublishManifestPath -Raw | ConvertFrom-Json
    $workerManifest = Get-Content -LiteralPath $WorkerManifestPath -Raw | ConvertFrom-Json
    $ffmpegPin = Get-Content -LiteralPath $FfmpegManifestPath -Raw | ConvertFrom-Json

    $pins = @($workerManifest.pins)
    return [ordered]@{
        schema_version = $script:BundleManifestSchemaVersion
        generated_at   = (Get-Date).ToString('o')
        generator      = 'build/BundleManifest.ps1'
        host           = Get-BundleHostIdentity
        app            = Get-BundleAppSection -Release $Release -PublishPin $publishPin
        sdk            = Get-BundleSdkSection -PublishPin $publishPin -SdkVersion $SdkVersion
        runtime_pin    = Get-BundleRuntimePinSection -Release $Release -PublishPin $publishPin
        interpreters   = @(Get-BundleInterpreterSection -Release $Release -WorkerManifest $workerManifest)
        packages       = Get-BundlePackageSection -Release $Release -WorkerManifest $workerManifest
        patches        = @(Get-BundlePatchSection -Release $Release -WorkerManifest $workerManifest)
        models         = Get-BundleModelsSection -Release $Release -WorkerManifest $workerManifest
        ffmpeg         = Get-BundleFfmpegSection -Release $Release -FfmpegPin $ffmpegPin
        bundle         = Get-BundleTotals -Release $Release
        pins           = [ordered]@{ count = $pins.Count; source = 'worker-manifest.json' }
    }
}

# Writes the manifest into the release without a BOM, then proves the file it just wrote
# parses back to the same totals: a manifest nobody can reload is not evidence.
function Write-BundleManifest {
    param(
        [Parameter(Mandatory)] [string]$Release,
        [Parameter(Mandatory)] [string]$PublishManifestPath,
        [Parameter(Mandatory)] [string]$WorkerManifestPath,
        [Parameter(Mandatory)] [string]$FfmpegManifestPath,
        [Parameter(Mandatory)] [string]$OutputPath,
        [Parameter(Mandatory)] [string]$SdkVersion
    )

    $document = New-BundleManifest -Release $Release -PublishManifestPath $PublishManifestPath `
        -WorkerManifestPath $WorkerManifestPath -FfmpegManifestPath $FfmpegManifestPath `
        -SdkVersion $SdkVersion

    $json = $document | ConvertTo-Json -Depth 12
    $parent = Split-Path -Parent $OutputPath
    if ($parent) { New-Item -ItemType Directory -Force -Path $parent | Out-Null }
    $utf8 = New-Object System.Text.UTF8Encoding -ArgumentList $false
    [System.IO.File]::WriteAllText($OutputPath, $json, $utf8)

    $reloaded = Get-Content -LiteralPath $OutputPath -Raw | ConvertFrom-Json
    if ([int]$reloaded.schema_version -ne $script:BundleManifestSchemaVersion) {
        throw "the written bundle manifest reads back schema_version $($reloaded.schema_version), expected $($script:BundleManifestSchemaVersion)."
    }
    if ([long]$reloaded.bundle.total_bytes -ne [long]$document.bundle.total_bytes) {
        throw "the written bundle manifest reads back total_bytes $($reloaded.bundle.total_bytes), recorded $($document.bundle.total_bytes)."
    }
    return $reloaded
}

# --- verification --------------------------------------------------------------------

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
    # RECORDs of the whole packages tree are consulted, not the .pth's own folder.
    $allowed = [System.Collections.Generic.List[string]]::new()
    foreach ($name in @('booknlp', 'edge')) {
        $allowed.Add("runtime/$name/python312._pth")
    }
    foreach ($file in @(Get-ChildItem -LiteralPath $root -Recurse -File -Force -Filter '*.pth' -ErrorAction Stop)) {
        $relative = Get-BundleRelativePath -Release $root -Full $file.FullName
        if ($allowed -contains $relative) { continue }

        $runtimeMatch = [regex]::Match($relative, '^runtime/([^/]+)/packages/(?<inner>.+)$')
        if (-not $runtimeMatch.Success) {
            throw "the bundle ships an undeclared import-path file: $relative (not a runtime ._pth and outside any vendored packages tree)."
        }
        $inner = $runtimeMatch.Groups['inner'].Value
        $packagesRoot = Get-BundleFullPath -Release $root -Relative "runtime/$($runtimeMatch.Groups[1].Value)/packages"
        $covered = $false
        foreach ($record in @(Get-ChildItem -LiteralPath $packagesRoot -Directory -Force -Filter '*.dist-info' -ErrorAction Stop)) {
            $recordPath = Join-Path $record.FullName 'RECORD'
            if (-not (Test-Path -LiteralPath $recordPath -PathType Leaf)) { continue }
            foreach ($line in @(Get-Content -LiteralPath $recordPath)) {
                if (-not $line.Trim()) { continue }
                $fields = @(ConvertFrom-Csv -InputObject $line -Header 'relativePath', 'hash', 'size')
                $recorded = ($fields[0].relativePath -replace '^(?:[.][.][/\\])+', '') -replace '\\', '/'
                if ($recorded -eq $inner) { $covered = $true; break }
            }
            if ($covered) { break }
        }
        if (-not $covered) {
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

        $recordedDlls = @($interpreter.native_dlls)
        foreach ($dll in $recordedDlls) {
            Assert-BundleFileRecord -Release $Release -Record $dll -Label "$label native DLL" | Out-Null
        }
        $onDiskDlls = @(Get-BundleNativeDlls -Release $Release -RuntimeDirectory ([string]$interpreter.runtime_path) |
                ForEach-Object { $_.path })
        Assert-BundleSet -Label "$label native DLLs" -Recorded @($recordedDlls | ForEach-Object { $_.path }) -OnDisk $onDiskDlls
    }
}

# Every vendored distribution: the recorded RECORD hash and size must equal the file on disk,
# and the RECORD must still describe the tree it ships with. Recorded sets are compared both
# ways, so a package that vanished or appeared is named.
function Assert-BundlePackages {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] $Manifest)

    $sections = $Manifest.packages
    if ($null -eq $sections) { throw 'the bundle manifest records no vendored packages.' }
    foreach ($property in @($sections.PSObject.Properties)) {
        $runtime = $property.Name
        $packages = @($property.Value)
        if ($packages.Count -lt 1) { throw "the bundle manifest records no packages for the $runtime runtime." }
        $packagesRoot = Get-BundleFullPath -Release $Release -Relative "runtime/$runtime/packages"
        if (-not (Test-Path -LiteralPath $packagesRoot -PathType Container)) {
            throw "the $runtime vendored packages root is missing: runtime/$runtime/packages"
        }
        foreach ($package in $packages) {
            $distInfo = [string]$package.path
            $recordFull = Get-BundleFullPath -Release $Release -Relative ([string]$package.record_path)
            if (-not (Test-Path -LiteralPath $recordFull -PathType Leaf)) {
                throw "vendored distribution $($package.name) $($package.version) is missing its RECORD: $($package.record_path)"
            }
            $length = [long](Get-Item -LiteralPath $recordFull).Length
            if ($length -ne [long]$package.record_bytes) {
                throw "vendored distribution $($package.name) $($package.version) RECORD $($package.record_path) is $length bytes, the bundle manifest records $($package.record_bytes)."
            }
            $actual = Get-BuildSha256 $recordFull
            if ($actual -ne [string]$package.record_sha256) {
                throw "vendored distribution $($package.name) $($package.version) RECORD $($package.record_path) has sha256 $actual, the bundle manifest records $($package.record_sha256)."
            }
            Test-BundleRecordTree -Release $Release -PackagesRoot $packagesRoot -DistInfo (Get-BundlePathLeaf $distInfo) `
                -PatchedTargets @($Manifest.patches | ForEach-Object { $_.targets } | ForEach-Object { [string]$_.path })
        }

        # One predicate for both directions: every dist-info on disk is recorded, accounted for
        # by a recorded distribution or by a recorded patch target's own package.
        $recordedDirs = @($packages | ForEach-Object { Get-BundlePathLeaf ([string]$_.path) })
        $onDiskDirs = @(Get-ChildItem -LiteralPath $packagesRoot -Directory -Force -Filter '*.dist-info' |
                ForEach-Object { $_.Name } | Sort-Object)
        Assert-BundleSet -Label "$runtime vendored distributions" -Recorded @($recordedDirs | Sort-Object -Unique) -OnDisk $onDiskDirs
    }
}

# Every RECORD entry of one distribution must still hold on disk, except the owned patch
# targets, which are pinned individually with their after-patch hashes.
function Test-BundleRecordTree {
    param(
        [Parameter(Mandatory)] [string]$Release,
        [Parameter(Mandatory)] [string]$PackagesRoot,
        [Parameter(Mandatory)] [string]$DistInfo,
        [string[]]$PatchedTargets = @()
    )

    $recordPath = Join-Path (Join-Path $PackagesRoot $DistInfo) 'RECORD'
    if (-not (Test-Path -LiteralPath $recordPath -PathType Leaf)) {
        throw "vendored distribution $DistInfo ships no RECORD at $recordPath"
    }
    $distInfoName = Get-BundlePathLeaf $DistInfo
    $rootFull = [System.IO.Path]::GetFullPath($PackagesRoot)
    foreach ($line in @(Get-Content -LiteralPath $recordPath)) {
        if (-not $line.Trim()) { continue }
        $fields = @(ConvertFrom-Csv -InputObject $line -Header 'relativePath', 'hash', 'size')
        $relative = $fields[0].relativePath
        $hashField = $fields[0].hash
        $sizeField = $fields[0].size
        if (-not $hashField) { continue }
        $candidate = Resolve-BundleRecordTarget -PackagesRoot $rootFull -Relative $relative
        $candidateRelative = Get-BundleRelativePath -Release $Release -Full $candidate
        if ($PatchedTargets -contains $candidateRelative) { continue }
        if (-not (Test-Path -LiteralPath $candidate -PathType Leaf)) {
            throw "vendored distribution $distInfoName is missing a recorded file: $relative ($candidate)"
        }
        if ($sizeField -and [long](Get-Item -LiteralPath $candidate).Length -ne [int64]$sizeField) {
            throw "vendored distribution $distInfoName file $relative is $((Get-Item -LiteralPath $candidate).Length) bytes, RECORD records $sizeField."
        }
        if (-not $hashField.StartsWith('sha256=')) {
            throw "vendored distribution $distInfoName file $relative carries an unsupported RECORD hash: $hashField."
        }
        $base64 = $hashField.Substring(7).Replace('-', '+').Replace('_', '/')
        switch ($base64.Length % 4) {
            2 { $base64 += '==' }
            3 { $base64 += '=' }
        }
        $expected = [System.BitConverter]::ToString([System.Convert]::FromBase64String($base64)).Replace('-', '').ToLowerInvariant()
        $actual = Get-BuildSha256 $candidate
        if ($actual -ne $expected) {
            throw "vendored distribution $distInfoName file $relative has sha256 $actual, RECORD records $expected; the shipped package tree is corrupt."
        }
    }
}

# The owned patch targets re-verified from disk: these files are where pinned BookNLP and edge
# behaviour lives, so a re-vendored package that overwrote them must fail here.
function Assert-BundlePatches {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] $Manifest)

    $patches = @($Manifest.patches)
    if ($patches.Count -lt 1) { throw 'the bundle manifest records no owned patches.' }
    foreach ($patch in $patches) {
        $targets = @($patch.targets)
        if ($targets.Count -lt 1) { throw "the bundle manifest records owned patch $($patch.source) with no targets." }
        foreach ($target in $targets) {
            Assert-BundleFileRecord -Release $Release -Record $target -Label "owned patch target ($($patch.source))" | Out-Null
        }
    }
}

# The models: every checkpoint, every tokenizer snapshot file and the spaCy pipeline, each
# re-hashed, plus the on-disk sets compared to catch an undocumented model drop.
function Assert-BundleModels {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] $Manifest)

    $models = $Manifest.models
    if ($null -eq $models) { throw 'the bundle manifest records no models.' }

    $checkpoints = @($models.checkpoints)
    if ($checkpoints.Count -lt 1) { throw 'the bundle manifest records no BookNLP checkpoints.' }
    foreach ($checkpoint in $checkpoints) {
        Assert-BundleFileRecord -Release $Release -Record $checkpoint -Label 'model checkpoint' | Out-Null
    }
    $root = Get-BundleFullPath -Release $Release -Relative 'models/booknlp'
    if (-not (Test-Path -LiteralPath $root -PathType Container)) { throw "the release ships no models/booknlp folder: $root" }
    $onDisk = @(Get-ChildItem -LiteralPath $root -Recurse -File -Force | ForEach-Object {
            Get-BundleRelativePath -Release $Release -Full $_.FullName })
    Assert-BundleSet -Label 'models/booknlp' -Recorded @($checkpoints | ForEach-Object { [string]$_.path }) -OnDisk $onDisk

    $repos = @($models.huggingface)
    if ($repos.Count -lt 1) { throw 'the bundle manifest records no Hugging Face repositories.' }
    foreach ($repo in $repos) {
        $refsFull = Get-BundleFullPath -Release $Release -Relative ([string]$repo.refs_path)
        if (-not (Test-Path -LiteralPath $refsFull -PathType Leaf)) {
            throw "Hugging Face repository $($repo.repo) ref is missing: $($repo.refs_path)"
        }
        $commit = ([System.IO.File]::ReadAllText($refsFull)).Trim()
        if ($commit -ne [string]$repo.commit) {
            throw "Hugging Face repository $($repo.repo) ref $($repo.refs_path) points at $commit, the bundle manifest records $($repo.commit)."
        }
        $files = @($repo.files)
        if ($files.Count -lt 1) { throw "Hugging Face repository $($repo.repo) records no files." }
        foreach ($file in $files) {
            Assert-BundleFileRecord -Release $Release -Record $file -Label "Hugging Face file ($($repo.repo))" | Out-Null
        }
        $snapshotRelative = if ($repo.snapshot) { [string]$repo.snapshot } else { (Split-Path -Parent ([string]$repo.refs_path)) -replace '/refs$', "/snapshots/$commit" }
        $snapshotFull = Get-BundleFullPath -Release $Release -Relative $snapshotRelative
        if (-not (Test-Path -LiteralPath $snapshotFull -PathType Container)) {
            throw "Hugging Face snapshot is missing: $snapshotRelative"
        }
        $onDisk = @(Get-ChildItem -LiteralPath $snapshotFull -Recurse -File -Force | ForEach-Object {
                Get-BundleRelativePath -Release $Release -Full $_.FullName })
        Assert-BundleSet -Label "Hugging Face snapshot $snapshotRelative" -Recorded @($files | ForEach-Object { [string]$_.path }) -OnDisk $onDisk
    }

    $spacy = $models.spacy
    if ($null -eq $spacy) { throw 'the bundle manifest records no spaCy pipeline.' }
    $spacyRoot = Get-BundleFullPath -Release $Release -Relative ([string]$spacy.path)
    if (-not (Test-Path -LiteralPath $spacyRoot -PathType Container)) { throw "the spaCy pipeline is missing: $($spacy.path)" }
    $spacyFiles = @(Get-ChildItem -LiteralPath $spacyRoot -Recurse -File -Force)
    if ($spacyFiles.Count -ne [int]$spacy.file_count) {
        throw "the spaCy pipeline $($spacy.path) carries $($spacyFiles.Count) files, the bundle manifest records $($spacy.file_count)."
    }
    $total = [long]0
    foreach ($file in $spacyFiles) { $total += [long]$file.Length }
    if ($total -ne [long]$spacy.total_bytes) {
        throw "the spaCy pipeline $($spacy.path) is $total bytes, the bundle manifest records $($spacy.total_bytes)."
    }
    $recordedFiles = @($spacy.files)
    if ($recordedFiles.Count -lt 1) { throw "the bundle manifest records no per-file hashes for the spaCy pipeline $($spacy.path)." }
    foreach ($record in $recordedFiles) {
        Assert-BundleFileRecord -Release $Release -Record $record -Label 'spaCy pipeline file' | Out-Null
    }
    $onDisk = @($spacyFiles | ForEach-Object { Get-BundleRelativePath -Release $Release -Full $_.FullName })
    Assert-BundleSet -Label "spaCy pipeline $($spacy.path)" -Recorded @($recordedFiles | ForEach-Object { [string]$_.path }) -OnDisk $onDisk
    $configFull = Get-BundleFullPath -Release $Release -Relative ([string]$spacy.config_path)
    if (-not (Test-Path -LiteralPath $configFull -PathType Leaf)) { throw "the spaCy pipeline config is missing: $($spacy.config_path)" }
    $configSha = Get-BuildSha256 $configFull
    if ($configSha -ne [string]$spacy.config_sha256) {
        throw "the spaCy pipeline config $($spacy.config_path) has sha256 $configSha, the bundle manifest records $($spacy.config_sha256)."
    }
}

# The FFmpeg pair re-hashed where it ships, the libopus requirement still declared, and the
# absence of ffplay proven again from disk.
function Assert-BundleFfmpeg {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] $Manifest)

    $ffmpeg = $Manifest.ffmpeg
    if ($null -eq $ffmpeg) { throw 'the bundle manifest records no FFmpeg tools.' }
    $tools = @($ffmpeg.tools)
    if ($tools.Count -lt 1) { throw 'the bundle manifest records no FFmpeg tools.' }
    if ($ffmpeg.libopus_required -ne $true) {
        throw "the bundle manifest does not record the libopus requirement (required_encoder '$($ffmpeg.required_encoder)')."
    }
    foreach ($tool in $tools) {
        Assert-BundleFileRecord -Release $Release -Record $tool -Label 'FFmpeg tool' | Out-Null
    }
    $directory = [string]$ffmpeg.directory
    $ffplay = Get-BundleFullPath -Release $Release -Relative "$directory/ffplay.exe"
    if (Test-Path -LiteralPath $ffplay) {
        throw "the bundle ships ffplay.exe at $directory/ffplay.exe; only ffmpeg and ffprobe belong in the bundle."
    }
    $onDisk = @(Get-ChildItem -LiteralPath (Get-BundleFullPath -Release $Release -Relative $directory) -File -Force |
            ForEach-Object { $_.Name })
    Assert-BundleSet -Label "FFmpeg directory $directory" -Recorded @($tools | ForEach-Object { [string]$_.name }) -OnDisk @($onDisk | Sort-Object)
}

# The recorded tree totals must equal a fresh walk: this is the one check that catches drift
# anywhere, including files no other section names.
function Assert-BundleTotals {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] $Manifest)

    $bundle = $Manifest.bundle
    if ($null -eq $bundle) { throw 'the bundle manifest records no bundle totals.' }
    $fresh = Get-BundleTotals -Release $Release
    if ([long]$bundle.total_bytes -ne [long]$fresh.total_bytes) {
        throw "the release is $($fresh.total_bytes) bytes, the bundle manifest records $($bundle.total_bytes); the shipped tree changed after the manifest was written."
    }
    if ([int]$bundle.total_files -ne [int]$fresh.total_files) {
        throw "the release holds $($fresh.total_files) files, the bundle manifest records $($bundle.total_files)."
    }
    foreach ($area in @('runtime', 'models', 'workers', 'app')) {
        $recorded = $bundle.areas.$area
        $actual = $fresh.areas.$area
        if ([long]$recorded.bytes -ne [long]$actual.bytes) {
            throw "the $area area is $($actual.bytes) bytes, the bundle manifest records $($recorded.bytes)."
        }
        if ([int]$recorded.files -ne [int]$actual.files) {
            throw "the $area area holds $($actual.files) files, the bundle manifest records $($recorded.files)."
        }
    }
}

# The app binaries, the runtime patch proof and the SDK record, re-read from disk.
function Assert-BundleApp {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] $Manifest)

    $app = $Manifest.app
    if ($null -eq $app) { throw 'the bundle manifest records no application files.' }
    foreach ($record in @($app.exe, $app.dll, $app.runtimeconfig)) {
        Assert-BundleFileRecord -Release $Release -Record $record -Label 'application file' | Out-Null
    }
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

    $runtimePin = $Manifest.runtime_pin
    if ($null -eq $runtimePin) { throw 'the bundle manifest records no runtime pin.' }
    $pinned = [string]$runtimePin.pinned_version
    if (-not $pinned) { throw 'the bundle manifest records an empty pinned runtime version.' }
    $hostFiles = @($runtimePin.files)
    if ($hostFiles.Count -lt 1) { throw 'the bundle manifest records no .NET host files.' }
    foreach ($hostFile in $hostFiles) {
        $full = Assert-BundleFileRecord -Release $Release -Record $hostFile -Label '.NET host file'
        if ($hostFile.version_checked) {
            $observed = Get-BundleFileVersion -Path $full
            if ($observed -ne [string]$hostFile.product_version) {
                throw ".NET host file $($hostFile.path) reports version '$observed', the bundle manifest records '$($hostFile.product_version)'."
            }
        }
    }

    $sdk = $Manifest.sdk
    if ($null -eq $sdk) { throw 'the bundle manifest records no SDK identity.' }
    if ([string]$sdk.pinned -ne [string]$sdk.observed) {
        throw "the bundle was produced with SDK $($sdk.observed), build/publish.json pins $($sdk.pinned)."
    }
    if ([string]$sdk.runtime_version_pinned -ne $pinned) {
        throw "the bundle manifest records runtime_version_pinned $($sdk.runtime_version_pinned) but a runtime pin of $pinned."
    }
}

<#
.SYNOPSIS
    Re-verifies a recorded bundle manifest against the release folder on disk.

.DESCRIPTION
    Every hash, byte count and set the manifest records is re-derived from the release: the app
    files, the .NET host files, both interpreters, the native DLLs, every vendored RECORD and the
    package trees they describe, the owned patch targets, the model checkpoints, the tokenizer
    snapshots, the spaCy pipeline and config, and the FFmpeg pair. The tree is additionally
    proven free of machine state (no pyvenv.cfg, no site-packages, no __pycache__, no compiled
    bytecode, no undeclared .pth), free of ffplay.exe, and equal in size to a fresh walk.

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
    Assert-BundleInterpreters -Release $Release -Manifest $manifest
    Assert-BundlePackages -Release $Release -Manifest $manifest
    Assert-BundlePatches -Release $Release -Manifest $manifest
    Assert-BundleModels -Release $Release -Manifest $manifest
    Assert-BundleFfmpeg -Release $Release -Manifest $manifest
    Assert-BundleTotals -Release $Release -Manifest $manifest
    return $manifest
}

# --- self-test -----------------------------------------------------------------------

# Writes a RECORD line for one file, the way pip does for a --target install.
function New-BundleSelfTestRecordLine {
    param([Parameter(Mandatory)] [string]$Root, [Parameter(Mandatory)] [string]$Relative)

    $full = Join-Path $Root ($Relative -replace '/', '\')
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $stream = [System.IO.File]::OpenRead($full)
        try { $hash = $sha.ComputeHash($stream) } finally { $stream.Dispose() }
    } finally { $sha.Dispose() }
    $url = [System.Convert]::ToBase64String($hash).Replace('+', '-').Replace('/', '_').TrimEnd('=')
    return ('{0},sha256={1},{2}' -f $Relative, $url, [long](Get-Item -LiteralPath $full).Length)
}

<#
.SYNOPSIS
    Synthetic proof of the bundle manifest: acceptance plus every named rejection.

.DESCRIPTION
    Builds a small release under $TempDir with the real bundle layout (app files, two Python
    runtimes, one vendored distribution with a RECORD, one checkpoint, one tokenizer snapshot,
    a spaCy pipeline and the FFmpeg pair), writes the manifest from it, proves the recorded
    numbers match the fixture, then proves each of the seven mutations makes the assert fail
    while naming the offending path. No network, no python, no real binaries.

.PARAMETER TempDir
    Scratch directory for the fixture.
#>
function Invoke-BundleManifestSelfTest {
    param([Parameter(Mandatory)] [string]$TempDir)

    $root = Join-Path $TempDir 'bundle-manifest-selftest'
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
    $release = Join-Path $root 'release'
    $utf8 = New-Object System.Text.UTF8Encoding -ArgumentList $false

    function New-FixtureFile {
        param([string]$Relative, [string]$Content)
        $full = Join-Path $release ($Relative -replace '/', '\')
        $parent = Split-Path -Parent $full
        if ($parent) { New-Item -ItemType Directory -Force -Path $parent | Out-Null }
        [System.IO.File]::WriteAllText($full, $Content, $utf8)
        return $full
    }

    # --- the app shell -----------------------------------------------------------------
    $null = New-FixtureFile 'StoneText.exe' 'fixture exe'
    $null = New-FixtureFile 'StoneText.dll' 'fixture dll'
    $null = New-FixtureFile 'StoneText.pdb' 'fixture symbols'
    $null = New-FixtureFile 'config.json' '{ "fixture": true }'
    $null = New-FixtureFile 'StoneText.runtimeconfig.json' @'
{
  "runtimeOptions": {
    "tfm": "net10.0",
    "includedFrameworks": [
      { "name": "Microsoft.NETCore.App", "version": "10.0.13" },
      { "name": "Microsoft.WindowsDesktop.App", "version": "10.0.13" }
    ]
  }
}
'@
    foreach ($hostFile in @('hostfxr.dll', 'hostpolicy.dll', 'coreclr.dll')) {
        $null = New-FixtureFile $hostFile "fixture $hostFile"
    }

    # --- the two worker runtimes -------------------------------------------------------
    $workerPins = @()
    foreach ($name in @('booknlp', 'edge')) {
        $null = New-FixtureFile "runtime/$name/python.exe" "fixture $name python.exe"
        $null = New-FixtureFile "runtime/$name/python312.dll" "fixture $name python312.dll"
        $null = New-FixtureFile "runtime/$name/vcruntime140.dll" "fixture $name vcruntime140.dll"
        $pth = @('python312.zip', '.', 'packages', "../../workers/$name")
        $null = New-FixtureFile "runtime/$name/python312._pth" (($pth -join "`r`n") + "`r`n")
        $workerPins += @{ path = "runtime/$name/python.exe"; pth = "runtime/$name/python312._pth"; lines = $pth }
    }

    # --- one vendored distribution per runtime, each with a real RECORD ----------------
    # The RECORD is written last so it can hash the files beside it, exactly as pip does. The
    # booknlp tree also carries a .pth at the packages root: setuptools ships one that way, so
    # the purity check must accept a .pth a RECORD lists and reject one nothing lists.
    $packagePins = @{}
    foreach ($name in @('booknlp', 'edge')) {
        $distInfo = "runtime/$name/packages/fixturepkg-1.0.0.dist-info"
        $null = New-FixtureFile "$distInfo/METADATA" "Name: fixturepkg`r`nVersion: 1.0.0`r`n"
        $null = New-FixtureFile "runtime/$name/packages/fixturepkg/__init__.py" "VALUE = '$name'`r`n"
        $recordRoot = Join-Path $release (("runtime/$name/packages") -replace '/', '\')
        $distInfoName = 'fixturepkg-1.0.0.dist-info'
        $lines = @(
            (New-BundleSelfTestRecordLine -Root $recordRoot -Relative 'fixturepkg/__init__.py')
            (New-BundleSelfTestRecordLine -Root $recordRoot -Relative "$distInfoName/METADATA")
            "$distInfoName/RECORD,,"
        )
        if ($name -eq 'booknlp') {
            $null = New-FixtureFile 'runtime/booknlp/packages/fixturepath.pth' "fixture-import-path.pth`r`n"
            $lines += (New-BundleSelfTestRecordLine -Root $recordRoot -Relative 'fixturepath.pth')
        }
        $null = New-FixtureFile "$distInfo/RECORD" (($lines -join "`r`n") + "`r`n")
        $packagePins[$name] = @{ distribution = 'fixturepkg'; version = '1.0.0'; path = $distInfo }
    }

    # --- models, tokenizer snapshot, spaCy pipeline ------------------------------------
    $checkpoint = New-FixtureFile 'models/booknlp/big/fixture_checkpoint.model' 'fixture checkpoint bytes'
    $null = New-FixtureFile 'models/spacy/en_core_web_sm/config.cfg' "[nlp]`r`nlang = `"en`"`r`n"
    $null = New-FixtureFile 'models/spacy/en_core_web_sm/meta.json' '{ "name": "fixture" }'
    $null = New-FixtureFile 'models/spacy/en_core_web_sm/ner/model.bin' 'fixture ner'
    $snapshot = 'models/huggingface/hub/models--fixture--bert/snapshots/abc123'
    $null = New-FixtureFile 'models/huggingface/hub/models--fixture--bert/refs/main' 'abc123'
    $null = New-FixtureFile "$snapshot/config.json" '{ "hidden_size": 6 }'
    $null = New-FixtureFile "$snapshot/vocab.txt" 'fixture vocab'

    # --- owned patch targets and the FFmpeg pair ---------------------------------------
    $null = New-FixtureFile 'runtime/booknlp/packages/fixturepkg/patched.py' 'PATCHED = True' + "`r`n"
    $null = New-FixtureFile 'runtime/edge/packages/fixturepkg/patched.py' 'PATCHED = True' + "`r`n"
    $null = New-FixtureFile 'runtime/ffmpeg/ffmpeg.exe' 'fixture ffmpeg.exe'
    $null = New-FixtureFile 'runtime/ffmpeg/ffprobe.exe' 'fixture ffprobe.exe'

    # --- the three pins the manifest is built from -------------------------------------
    $publishPath = Join-Path $root 'publish.json'
    [ordered]@{
        sdkVersion        = '10.0.303'
        runtimeVersion    = '10.0.13'
        runtimeIdentifier = 'win-x64'
        configuration     = 'Release'
        output            = 'release'
    } | ConvertTo-Json | Set-Content -LiteralPath $publishPath -Encoding UTF8

    $ffmpegPath = Join-Path $root 'ffmpeg-manifest.json'
    $ffmpegTools = @()
    foreach ($name in @('ffmpeg.exe', 'ffprobe.exe')) {
        $file = Join-Path $release (("runtime/ffmpeg/$name") -replace '/', '\')
        $ffmpegTools += [ordered]@{ name = $name; sha256 = Get-BuildSha256 $file; bytes = [long](Get-Item -LiteralPath $file).Length }
    }
    [ordered]@{
        schema_version   = 1
        version          = 'fixture-8.1.2'
        url              = 'https://example.invalid/ffmpeg-fixture.zip'
        sha256           = ('a' * 64)
        bytes            = 1
        archive_root     = 'fixture'
        staged_path      = 'runtime/ffmpeg'
        tools            = $ffmpegTools
        required_encoder = 'libopus'
    } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $ffmpegPath -Encoding UTF8

    # A worker manifest shaped like the real one: the same sections, the same field names.
    $packagesMap = [ordered]@{}
    $edgePackagesMap = [ordered]@{}
    foreach ($name in @('booknlp', 'edge')) {
        $entry = $packagePins[$name]
        $recordFile = Join-Path $release (("$($entry.path)/RECORD") -replace '/', '\')
        $map = [ordered]@{
            "$($entry.distribution)-$($entry.version).dist-info" = [ordered]@{
                distribution = $entry.distribution
                version      = $entry.version
                path         = $entry.path
                recordSha256 = Get-BuildSha256 $recordFile
                recordBytes  = [long](Get-Item -LiteralPath $recordFile).Length
            }
        }
        if ($name -eq 'booknlp') { $packagesMap = $map } else { $edgePackagesMap = $map }
    }
    $interpreterSections = [ordered]@{}
    foreach ($pin in $workerPins) {
        $exeFull = Join-Path $release ($pin.path -replace '/', '\')
        $section = [ordered]@{
            distribution   = 'python-3.12.10-embed-amd64.zip'
            version        = '3.12.10'
            launchArguments = '-I -X utf8 worker.py'
            pth            = @($pin.lines)
            pythonExePath  = $pin.path
            pythonExeSha256 = Get-BuildSha256 $exeFull
            pythonExeBytes = [long](Get-Item -LiteralPath $exeFull).Length
            pthPath        = $pin.pth
        }
        if ($pin.path -like '*booknlp*') {
            $interpreterSections['interpreter'] = $section
        } else {
            $section.provider = 'edge'
            $section.distribution = 'edge-tts==7.3.1'
            $interpreterSections['edge'] = $section
        }
    }
    $patchTargets = @()
    foreach ($name in @('booknlp', 'edge')) {
        $relative = "runtime/$name/packages/fixturepkg/patched.py"
        $full = Join-Path $release ($relative -replace '/', '\')
        $patchTargets += [ordered]@{
            path   = $relative
            sha256 = Get-BuildSha256 $full
            bytes  = [long](Get-Item -LiteralPath $full).Length
        }
    }
    $workerManifestPath = Join-Path $root 'worker-manifest.json'
    [ordered]@{
        generatedAt  = (Get-Date).ToString('o')
        interpreter  = $interpreterSections['interpreter']
        packages     = $packagesMap
        edgePackages = $edgePackagesMap
        edge         = $interpreterSections['edge']
        patches      = @(
            [ordered]@{ source = 'build/patches/fixture/fixture.py'; targets = @($patchTargets[0]) }
            [ordered]@{ source = 'build/patches/fixture/edge.py'; targets = @($patchTargets[1]) }
        )
        models       = [ordered]@{
            fixture_checkpoint = [ordered]@{
                path   = 'models/booknlp/big/fixture_checkpoint.model'
                sha256 = Get-BuildSha256 $checkpoint
                bytes  = [long](Get-Item -LiteralPath $checkpoint).Length
            }
        }
        spacyModel   = [ordered]@{ name = 'fixture-3.8.0'; path = 'models/spacy/en_core_web_sm' }
        pins         = @(
            [ordered]@{ path = 'runtime/booknlp/python.exe'; bytes = 1; sha256 = ('b' * 64); what = 'fixture pin' }
        )
    } | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $workerManifestPath -Encoding UTF8

    # --- write, then prove the recorded numbers ----------------------------------------
    $manifestPath = Join-Path $release 'bundle-manifest.json'
    $written = Write-BundleManifest -Release $release -PublishManifestPath $publishPath `
        -WorkerManifestPath $workerManifestPath -FfmpegManifestPath $ffmpegPath `
        -OutputPath $manifestPath -SdkVersion '10.0.303'
    Assert-BundleManifest -Release $release -ManifestPath $manifestPath | Out-Null

    $onDisk = @(Get-ChildItem -LiteralPath $release -Recurse -File -Force |
            Where-Object { $_.Name -ne 'bundle-manifest.json' })
    $fileCount = $onDisk.Count
    $byteCount = [long]0
    foreach ($file in $onDisk) { $byteCount += [long]$file.Length }
    if ([int]$written.bundle.total_files -ne $fileCount) {
        throw "bundle manifest self-test: recorded total_files $($written.bundle.total_files), the fixture holds $fileCount."
    }
    if ([long]$written.bundle.total_bytes -ne $byteCount) {
        throw "bundle manifest self-test: recorded total_bytes $($written.bundle.total_bytes), the fixture is $byteCount bytes."
    }
    if ([int]@($written.interpreters).Count -ne 2) {
        throw "bundle manifest self-test: recorded $(@($written.interpreters).Count) interpreters, the fixture ships 2."
    }
    if ([int]@($written.packages.booknlp).Count -ne 1 -or [int]@($written.packages.edge).Count -ne 1) {
        throw 'bundle manifest self-test: the vendored package maps were not recorded per runtime.'
    }
    if ([int]@($written.runtime_pin.files).Count -ne 3) {
        throw "bundle manifest self-test: recorded $(@($written.runtime_pin.files).Count) .NET host files, the fixture ships 3."
    }
    if ($written.ffmpeg.ffplay_present -ne $false -or -not $written.ffmpeg.libopus_required) {
        throw 'bundle manifest self-test: the FFmpeg section did not record a player-free libopus pair.'
    }
    if ([int]@($written.models.huggingface).Count -ne 1 -or [int]@($written.models.checkpoints).Count -ne 1) {
        throw 'bundle manifest self-test: the model sections were not recorded.'
    }
    if ([int]@($written.models.spacy.files).Count -ne [int]$written.models.spacy.file_count) {
        throw ('bundle manifest self-test: the spaCy pipeline recorded {0} file hashes for {1} files.' -f `
                @($written.models.spacy.files).Count, $written.models.spacy.file_count)
    }
    if ([int]$written.pins.count -ne 1 -or $written.pins.source -ne 'worker-manifest.json') {
        throw 'bundle manifest self-test: the pin count or source was not recorded.'
    }

    # --- the seven mutations -----------------------------------------------------------
    $checkpointFull = Join-Path $release 'models/booknlp/big/fixture_checkpoint.model'
    $checkpointBytes = [System.IO.File]::ReadAllBytes($checkpointFull)
    $mutations = @(
        @{ name = 'flipped byte in a pinned file'; path = 'models/booknlp/big/fixture_checkpoint.model'; fragment = 'sha256'
            apply = { $copy = [byte[]]$checkpointBytes.Clone(); $copy[0] = $copy[0] -bxor 0xFF; [System.IO.File]::WriteAllBytes($checkpointFull, $copy) }
            revert = { [System.IO.File]::WriteAllBytes($checkpointFull, $checkpointBytes) } }
        @{ name = 'deleted pinned file'; path = 'models/booknlp/big/fixture_checkpoint.model'; fragment = 'missing'
            apply = { Remove-Item -LiteralPath $checkpointFull -Force }
            revert = { [System.IO.File]::WriteAllBytes($checkpointFull, $checkpointBytes) } }
        @{ name = 'ffplay.exe added'; path = 'runtime/ffmpeg/ffplay.exe'; fragment = 'ffplay'
            apply = { Set-Content -LiteralPath (Join-Path $release 'runtime/ffmpeg/ffplay.exe') -Value 'unpinned' -Encoding ASCII -NoNewline }
            revert = { Remove-Item -LiteralPath (Join-Path $release 'runtime/ffmpeg/ffplay.exe') -Force } }
        @{ name = 'pyvenv.cfg added'; path = 'runtime/booknlp/pyvenv.cfg'; fragment = 'pyvenv'
            apply = { Set-Content -LiteralPath (Join-Path $release 'runtime/booknlp/pyvenv.cfg') -Value 'home = C:\python' -Encoding ASCII }
            revert = { Remove-Item -LiteralPath (Join-Path $release 'runtime/booknlp/pyvenv.cfg') -Force } }
        @{ name = 'site-packages directory added'; path = 'runtime/booknlp/packages/site-packages'; fragment = 'site-packages'
            apply = { New-Item -ItemType Directory -Force -Path (Join-Path $release 'runtime/booknlp/packages/site-packages') | Out-Null }
            revert = { Remove-Item -LiteralPath (Join-Path $release 'runtime/booknlp/packages/site-packages') -Recurse -Force } }
        @{ name = '._pth line changed'; path = 'runtime/booknlp/python312._pth'; fragment = '._pth'
            apply = { Set-Content -LiteralPath (Join-Path $release 'runtime/booknlp/python312._pth') `
                    -Value ((@('python312.zip', 'import site', 'packages', '../../workers/booknlp') -join "`r`n") + "`r`n") -Encoding ASCII -NoNewline }
            revert = { Set-Content -LiteralPath (Join-Path $release 'runtime/booknlp/python312._pth') `
                    -Value ((@('python312.zip', '.', 'packages', '../../workers/booknlp') -join "`r`n") + "`r`n") -Encoding ASCII -NoNewline } }
        @{ name = '__pycache__ directory added'; path = 'runtime/edge/packages/fixturepkg/__pycache__'; fragment = '__pycache__'
            apply = { New-Item -ItemType Directory -Force -Path (Join-Path $release 'runtime/edge/packages/fixturepkg/__pycache__') | Out-Null }
            revert = { Remove-Item -LiteralPath (Join-Path $release 'runtime/edge/packages/fixturepkg/__pycache__') -Recurse -Force } }
    )
    foreach ($mutation in $mutations) {
        & $mutation.apply
        $message = ''
        try { Assert-BundleManifest -Release $release -ManifestPath $manifestPath | Out-Null } catch { $message = [string]$_.Exception.Message }
        & $mutation.revert
        if (-not $message) {
            throw "bundle manifest self-test: '$($mutation.name)' was accepted; the verifier does not catch it."
        }
        if ($message -notmatch [regex]::Escape($mutation.fragment)) {
            throw "bundle manifest self-test: '$($mutation.name)' failed for the wrong reason: $message"
        }
        if ($message -notmatch [regex]::Escape($mutation.path)) {
            throw "bundle manifest self-test: '$($mutation.name)' did not name $($mutation.path): $message"
        }
    }
    # The fixture is valid again once every mutation is reverted: a verifier that only ever
    # fails would pass the loop above.
    Assert-BundleManifest -Release $release -ManifestPath $manifestPath | Out-Null

    $summary = ('Bundle manifest self-test passed: {0} files/{1} bytes recorded and re-verified; ' +
        'app + host + 2 interpreters + 2 package trees + patches + models + ffmpeg re-hashed; ' +
        '7 mutations rejected by name ({2}).') -f $fileCount, $byteCount,
        (($mutations | ForEach-Object { $_.name }) -join ', ')
    Write-Host $summary
}
