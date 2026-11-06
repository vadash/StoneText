<#
.SYNOPSIS
    The fast verifier helpers: the record map, the mtime rule, and the index queries.

.DESCRIPTION
    Loaded by build/bundle/BundleManifest.ps1 before VerifySections.ps1. Every helper here is
    stateless over the one disk index Assert-BundleManifest collects: the record map turns the
    manifest's per-section file records into one path-keyed table, Test-BundleVerifyMtimeChanged
    applies the exact-match mtime rule, and the subset, directory and RECORD-entry helpers read
    from the index without re-walking the release. Assert-BundleVerifyRecordEntry hashes only
    the one mtime-changed RECORD-covered file it is given.
#>
# One entry per recorded file, keyed by manifest-relative path. The value carries the recorded byte
# count, hash and the label the refusal names, so the fast loop below throws the same path-first
# message for every section.
function Add-BundleVerifyRecord {
    param(
        [Parameter(Mandatory)] $Map,
        [Parameter(Mandatory)] [string]$Path,
        [Parameter(Mandatory)] [long]$Bytes,
        [Parameter(Mandatory)] [string]$Sha256,
        [Parameter(Mandatory)] [string]$Label
    )
    $Map[$Path] = [pscustomobject]@{ bytes = $Bytes; sha256 = $Sha256; label = $Label }
}
function Get-BundleVerifyRecordMap {
    param([Parameter(Mandatory)] $Manifest)

    $map = [ordered]@{}
    foreach ($record in @($Manifest.app.exe, $Manifest.app.dll, $Manifest.app.runtimeconfig)) {
        Add-BundleVerifyRecord -Map $map -Path ([string]$record.path) -Bytes ([long]$record.bytes) `
            -Sha256 ([string]$record.sha256) -Label 'application file'
    }
    foreach ($file in @($Manifest.app.publish_files | Where-Object { $_ -and $_.path })) {
        Add-BundleVerifyRecord -Map $map -Path ([string]$file.path) -Bytes ([long]$file.bytes) `
            -Sha256 ([string]$file.sha256) -Label 'publish output file'
    }
    foreach ($hostFile in @($Manifest.runtime_pin.files)) {
        Add-BundleVerifyRecord -Map $map -Path ([string]$hostFile.path) -Bytes ([long]$hostFile.bytes) `
            -Sha256 ([string]$hostFile.sha256) -Label '.NET host file'
    }
    foreach ($interpreter in @($Manifest.interpreters)) {
        $label = "$($interpreter.name) interpreter"
        Add-BundleVerifyRecord -Map $map -Path ([string]$interpreter.python_exe.path) -Bytes ([long]$interpreter.python_exe.bytes) `
            -Sha256 ([string]$interpreter.python_exe.sha256) -Label "$label python.exe"
        foreach ($dll in @($interpreter.native_dlls)) {
            Add-BundleVerifyRecord -Map $map -Path ([string]$dll.path) -Bytes ([long]$dll.bytes) `
                -Sha256 ([string]$dll.sha256) -Label "$label native DLL"
        }
        foreach ($file in @($interpreter.embed_files | Where-Object { $_ -and $_.path })) {
            Add-BundleVerifyRecord -Map $map -Path ([string]$file.path) -Bytes ([long]$file.bytes) `
                -Sha256 ([string]$file.sha256) -Label "$label embed file"
        }
    }
    foreach ($file in @($Manifest.worker_files | Where-Object { $_ -and $_.path })) {
        Add-BundleVerifyRecord -Map $map -Path ([string]$file.path) -Bytes ([long]$file.bytes) `
            -Sha256 ([string]$file.sha256) -Label 'worker source file'
    }
    foreach ($property in @($Manifest.packages.PSObject.Properties)) {
        foreach ($package in @($property.Value)) {
            Add-BundleVerifyRecord -Map $map -Path ([string]$package.record_path) -Bytes ([long]$package.record_bytes) `
                -Sha256 ([string]$package.record_sha256) -Label "vendored distribution $($package.name) $($package.version) RECORD"
        }
    }
    foreach ($patch in @($Manifest.patches)) {
        foreach ($target in @($patch.targets)) {
            Add-BundleVerifyRecord -Map $map -Path ([string]$target.path) -Bytes ([long]$target.bytes) `
                -Sha256 ([string]$target.sha256) -Label "owned patch target ($($patch.source))"
        }
    }
    foreach ($checkpoint in @($Manifest.models.checkpoints)) {
        Add-BundleVerifyRecord -Map $map -Path ([string]$checkpoint.path) -Bytes ([long]$checkpoint.bytes) `
            -Sha256 ([string]$checkpoint.sha256) -Label 'model checkpoint'
    }
    foreach ($repo in @($Manifest.models.huggingface)) {
        foreach ($file in @($repo.files)) {
            Add-BundleVerifyRecord -Map $map -Path ([string]$file.path) -Bytes ([long]$file.bytes) `
                -Sha256 ([string]$file.sha256) -Label "Hugging Face file ($($repo.repo))"
        }
    }
    foreach ($record in @($Manifest.models.spacy.files)) {
        Add-BundleVerifyRecord -Map $map -Path ([string]$record.path) -Bytes ([long]$record.bytes) `
            -Sha256 ([string]$record.sha256) -Label 'spaCy pipeline file'
    }
    $spacy = $Manifest.models.spacy
    if ($null -ne $spacy) {
        Add-BundleVerifyRecord -Map $map -Path ([string]$spacy.config_path) -Bytes ([long]$spacy.config_bytes) `
            -Sha256 ([string]$spacy.config_sha256) -Label 'spaCy pipeline config'
    }
    foreach ($tool in @($Manifest.ffmpeg.tools)) {
        Add-BundleVerifyRecord -Map $map -Path ([string]$tool.path) -Bytes ([long]$tool.bytes) `
            -Sha256 ([string]$tool.sha256) -Label 'FFmpeg tool'
    }
    foreach ($component in @($Manifest.phonon.components)) {
        $label = "Phonon component '$([string]$component.id)'"
        foreach ($tool in @($component.tools)) {
            Add-BundleVerifyRecord -Map $map -Path ([string]$tool.path) -Bytes ([long]$tool.bytes) `
                -Sha256 ([string]$tool.sha256) -Label "$label tool '$([string]$tool.name)'"
        }
        foreach ($library in @($component.libraries)) {
            Add-BundleVerifyRecord -Map $map -Path ([string]$library.path) -Bytes ([long]$library.bytes) `
                -Sha256 ([string]$library.sha256) -Label "$label library '$([string]$library.name)'"
        }
        foreach ($file in @($component.model.files)) {
            Add-BundleVerifyRecord -Map $map -Path ([string]$file.path) -Bytes ([long]$file.bytes) `
                -Sha256 ([string]$file.sha256) -Label "$label model file"
        }
        $catalog = $component.catalog
        if ($null -ne $catalog) {
            Add-BundleVerifyRecord -Map $map -Path ([string]$catalog.path) -Bytes ([long]$catalog.bytes) `
                -Sha256 ([string]$catalog.sha256) -Label "$label catalog"
            foreach ($voice in @($catalog.voices)) {
                Add-BundleVerifyRecord -Map $map -Path ([string]$voice.path) -Bytes ([long]$voice.bytes) `
                    -Sha256 ([string]$voice.sha256) -Label "$label voice '$([string]$voice.voice_id)'"
            }
        }
    }
    return $map
}

# True when the on-disk mtime differs from the sidecar by any amount. Both sides parse
# through [datetime] and normalize to UTC, never by string compare: DateTime subtraction ignores
# Kind, so a round-trip 'Z' string parsed as local and the sidecar's UTC value would otherwise
# differ by the machine offset. A missing or unparseable sidecar entry counts as changed, so the
# file is hashed rather than trusted.
function Test-BundleVerifyMtimeChanged {
    param(
        [Parameter(Mandatory)] [string]$DiskMtime,
        [Parameter(Mandatory)] $SidecarMtimes,
        [Parameter(Mandatory)] [string]$Path
    )

    if (-not $SidecarMtimes.ContainsKey($Path)) { return $true }
    try { $reference = ([datetime]$SidecarMtimes[$Path]).ToUniversalTime() } catch { return $true }
    $observed = ([datetime]$DiskMtime).ToUniversalTime()
    return ($observed -ne $reference)
}

# The index paths under a prefix, sorted. Every section set comparison runs on these strings, so no
# section re-walks the release.
function Get-BundleVerifySubset {
    param([string[]]$Paths = @(), [Parameter(Mandatory)] [string]$Prefix)

    return @($Paths | Where-Object { $_.StartsWith($Prefix, [System.StringComparison]::Ordinal) } | Sort-Object)
}

# True when a directory exists: implied by an index path or still on disk but emptied by a
# deletion the set comparison below names. A deleted last file must fail by name, not as a
# missing folder.
function Test-BundleVerifyDirPresent {
    param([Parameter(Mandatory)] [string]$Release, [Parameter(Mandatory)] [string]$Relative, [Parameter(Mandatory)] $DiskDirs)

    if ($DiskDirs.Contains($Relative)) { return $true }
    return (Test-Path -LiteralPath (Get-BundleFullPath -Release $Release -Relative $Relative) -PathType Container)
}

# The file-name leaves directly under one directory of the index: paths with the prefix and no
# further separator. Proves a component, model, voices or tool directory holds exactly its records.
function Get-BundleVerifyDirectoryNames {
    param([string[]]$Paths = @(), [Parameter(Mandatory)] [string]$Directory)

    $prefix = "$Directory/"
    $names = [System.Collections.Generic.List[string]]::new()
    foreach ($path in $Paths) {
        if (-not $path.StartsWith($prefix, [System.StringComparison]::Ordinal)) { continue }
        $rest = $path.Substring($prefix.Length)
        if ($rest -notmatch '/') { $names.Add($rest) }
    }
    return @($names | Sort-Object)
}

# Every file the vendored RECORDs describe, keyed by manifest-relative path. Parsed once from the
# RECORD text; only an mtime-changed file is ever hashed against its entry. An entry that escapes
# the packages root throws here, through the one resolve rule the staged bundle shares.
function Get-BundleVerifyRecordEntries {
    param(
        [Parameter(Mandatory)] [string]$Release,
        [Parameter(Mandatory)] [string]$PackagesRelative,
        [string[]]$Paths = @(),
        [string[]]$PatchedRelative = @()
    )

    $root = [System.IO.Path]::GetFullPath($Release).TrimEnd('\') + '\'
    $packagesRoot = Get-BundleFullPath -Release $Release -Relative $PackagesRelative
    $prefix = "$PackagesRelative/"
    $distInfos = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
    foreach ($path in $Paths) {
        if (-not $path.StartsWith($prefix, [System.StringComparison]::Ordinal)) { continue }
        $rest = $path.Substring($prefix.Length)
        $slash = $rest.IndexOf('/')
        if ($slash -lt 0) { continue }
        $leaf = $rest.Substring(0, $slash)
        if ($leaf -like '*.dist-info') { [void]$distInfos.Add($leaf) }
    }
    $entries = @{}
    $patchedTargets = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($relative in @($PatchedRelative | Where-Object { $_ })) {
        [void]$patchedTargets.Add([System.IO.Path]::GetFullPath((Resolve-BundleRecordTarget -PackagesRoot $packagesRoot -Relative ([string]$relative))))
    }
    foreach ($leaf in @($distInfos | Sort-Object)) {
        $recordRelative = "$PackagesRelative/$leaf/RECORD"
        $recordFull = Get-BundleFullPath -Release $Release -Relative $recordRelative
        if (-not (Test-Path -LiteralPath $recordFull -PathType Leaf)) {
            throw "vendored distribution $leaf ships no RECORD at $recordRelative"
        }
        foreach ($line in @(Get-Content -LiteralPath $recordFull)) {
            if (-not $line.Trim()) { continue }
            $fields = @(ConvertFrom-Csv -InputObject $line -Header 'relativePath', 'hash', 'size')
            $relative = $fields[0].relativePath
            $hashField = $fields[0].hash
            if (-not $hashField) { continue }
            $target = Resolve-BundleRecordTarget -PackagesRoot $packagesRoot -Relative $relative
            if ($patchedTargets.Contains([System.IO.Path]::GetFullPath($target))) { continue }
            $manifestRelative = ([System.IO.Path]::GetFullPath($target).Substring($root.Length) -replace '\\', '/')
            $entries[$manifestRelative] = [pscustomobject]@{
                dist     = $leaf
                relative = $relative
                size     = [string]$fields[0].size
                hash     = [string]$hashField
            }
        }
    }
    return $entries
}

# One RECORD-covered file whose mtime changed, verified against its own RECORD entry: the recorded
# size first, then the single hash. Mirrors the shared RECORD rule's messages for that file.
function Assert-BundleVerifyRecordEntry {
    param(
        [Parameter(Mandatory)] [string]$Release,
        [Parameter(Mandatory)] $Entry,
        [Parameter(Mandatory)] [long]$DiskBytes,
        [Parameter(Mandatory)] [string]$ManifestRelative
    )

    if ($Entry.size -and $DiskBytes -ne [int64]$Entry.size) {
        throw "vendored distribution $($Entry.dist) file $($Entry.relative) is $DiskBytes bytes, RECORD records $($Entry.size)."
    }
    if (-not ([string]$Entry.hash).StartsWith('sha256=')) {
        throw "vendored distribution $($Entry.dist) file $($Entry.relative) carries an unsupported RECORD hash: $($Entry.hash)."
    }
    $base64 = ([string]$Entry.hash).Substring(7).Replace('-', '+').Replace('_', '/')
    switch ($base64.Length % 4) {
        2 { $base64 += '==' }
        3 { $base64 += '=' }
    }
    $expected = [System.BitConverter]::ToString([System.Convert]::FromBase64String($base64)).Replace('-', '').ToLowerInvariant()
    $actual = Get-BuildSha256 (Get-BundleFullPath -Release $Release -Relative $ManifestRelative)
    if ($actual -ne $expected) {
        throw "vendored distribution $($Entry.dist) file $($Entry.relative) has sha256 $actual, RECORD records $expected; the shipped package tree is corrupt."
    }
}

