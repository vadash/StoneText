<#
.SYNOPSIS
    The manifest's schema constants and the path, hash, index and set helpers.

.DESCRIPTION
    Loaded first by build/bundle/BundleManifest.ps1, because every part after this one reads the two schema
    constants and calls one of these helpers. Nothing here knows what a section is: the helpers turn
    a release-relative path into a filesystem path and back, hash one file into a record, walk the
    release once into an index, and compare a recorded set against the files on disk.
#>

$script:BundleManifestSchemaVersion = 3
$script:BundleManifestFileName = 'bundle-manifest.json'
$script:BundleMtimeSidecarFileName = 'bundle-manifest.mtimes.json'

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

# Every file in the release except the manifest and the mtime sidecar: the one authority
# for tree totals. Both live beside the tree they describe, so both stay out unconditionally
# on the write and the verify side.
function Get-BundleFileIndex {
    param([Parameter(Mandatory)] [string]$Release, [string[]]$ExcludeRelative = @())

    $root = [System.IO.Path]::GetFullPath($Release)
    if (-not (Test-Path -LiteralPath $root -PathType Container)) {
        throw "release folder is missing: $root"
    }
    $excludes = @($ExcludeRelative | Where-Object { $_ } | ForEach-Object {
            [System.IO.Path]::GetFullPath((Get-BundleFullPath -Release $root -Relative $_))
        })
    $excludes += [System.IO.Path]::GetFullPath((Get-BundleFullPath -Release $root -Relative $script:BundleManifestFileName))
    $excludes += [System.IO.Path]::GetFullPath((Get-BundleFullPath -Release $root -Relative $script:BundleMtimeSidecarFileName))
    $records = [System.Collections.Generic.List[object]]::new()
    foreach ($file in @(Get-ChildItem -LiteralPath $root -Recurse -File -Force -ErrorAction Stop)) {
        $skip = $false
        foreach ($exclude in $excludes) {
            if ($file.FullName.Equals($exclude, [System.StringComparison]::OrdinalIgnoreCase)) { $skip = $true; break }
        }
        if ($skip) { continue }
        $records.Add([pscustomobject]@{
                path  = (Get-BundleRelativePath -Release $root -Full $file.FullName)
                bytes = [long]$file.Length
            })
    }
    return @($records | Sort-Object -Property path)
}

# One filesystem pass over the release. DirectoryInfo.EnumerateFiles with EnumerationOptions
# recurses, ignores inaccessible entries and skips reparse points. Each entry carries the
# manifest-relative forward-slash path, Length and LastWriteTimeUtc straight from the
# enumeration so callers never re-stat a file. Returns sorted pscustomobjects with
# path/bytes/mtime_utc (mtime_utc is the round-trip 'o' string); callers build their own
# lookups. The publish pipeline keeps its separate assert-no-reparse-points step, so skipped
# links lose no coverage.
function Get-BundleDiskIndex {
    param([Parameter(Mandatory)] [string]$Release)

    $root = [System.IO.Path]::GetFullPath($Release)
    if (-not (Test-Path -LiteralPath $root -PathType Container)) {
        throw "release folder is missing: $root"
    }
    $options = New-Object System.IO.EnumerationOptions
    $options.RecurseSubdirectories = $true
    $options.IgnoreInaccessible = $true
    $options.AttributesToSkip = [System.IO.FileAttributes]::ReparsePoint
    $prefix = $root.TrimEnd('\') + '\'
    $records = [System.Collections.Generic.List[object]]::new()
    $rootInfo = New-Object System.IO.DirectoryInfo($root)
    foreach ($info in $rootInfo.EnumerateFiles('*', $options)) {
        $records.Add([pscustomobject]@{
                path      = ($info.FullName.Substring($prefix.Length) -replace '\\', '/')
                bytes     = [long]$info.Length
                mtime_utc = $info.LastWriteTimeUtc.ToString('o')
            })
    }
    return @($records | Sort-Object -Property path)
}

# The mtime sidecar lives beside the manifest and maps every tree file except the manifest
# and the sidecar itself to its LastWriteTimeUtc. Only the writer calls this; slice 2 reads
# the sidecar for the fast verify. Schema version stays with the bundle manifest because
# the sidecar carries mtimes only and must never drift from the manifest naming the tree.
function Write-BundleMtimeSidecar {
    param([Parameter(Mandatory)] [object[]]$DiskIndex, [Parameter(Mandatory)] [string]$OutputPath)
    $entries = [ordered]@{}
    foreach ($file in @($DiskIndex | Sort-Object -Property path)) {
        $path = [string]$file.path
        if ($path -eq $script:BundleManifestFileName) { continue }
        if ($path -eq $script:BundleMtimeSidecarFileName) { continue }
        $entries[$path] = [string]$file.mtime_utc
    }
    $parent = Split-Path -Parent $OutputPath
    if ($parent) { New-Item -ItemType Directory -Force -Path $parent | Out-Null }
    $utf8 = New-Object System.Text.UTF8Encoding -ArgumentList $false
    [System.IO.File]::WriteAllText($OutputPath, ([ordered]@{ files = $entries } | ConvertTo-Json -Depth 12), $utf8)
}

function Read-BundleMtimeSidecar {
    param([Parameter(Mandatory)] [string]$Path)

    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw "mtime sidecar is missing: $Path" }
    return (Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json)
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
