<#
.SYNOPSIS
    The manifest's schema constants and the path, hash, index and set helpers.

.DESCRIPTION
    Loaded first by build/bundle/BundleManifest.ps1, because every part after this one reads the two schema
    constants and calls one of these helpers. Nothing here knows what a section is: the helpers turn
    a release-relative path into a filesystem path and back, hash one file into a record, walk the
    release once into an index, and compare a recorded set against the files on disk.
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
