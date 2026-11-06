<#
.SYNOPSIS
    The hard-link primitives: a bundle shares its bytes with the build cache.

.DESCRIPTION
    Immutable tree assets are staged as hard links instead of copies, so the build holds the bytes
    once while the bundle stays a real, archive-transparent tree. Every link goes through
    New-Item -ItemType HardLink, which needs no administrator. A failed link is a named failure
    with both paths, never a fallback copy.

    Only a source that is immutable or replaced whole may be linked. Move-BuildVendorTree
    replaces a cache vendor tree with one directory move, so no file under it is ever rewritten
    in place.
#>

<#
.SYNOPSIS
    Links one existing file at a new path.

.PARAMETER Source
    The existing file whose bytes are shared.

.PARAMETER Destination
    The file to create. An existing file there is removed first; a directory there is refused.
#>
function New-BuildHardLink {
    param(
        [Parameter(Mandatory = $true)] [string]$Source,
        [Parameter(Mandatory = $true)] [string]$Destination
    )

    if (-not (Test-Path -LiteralPath $Source -PathType Leaf)) {
        throw "hard link source '$Source' is not an existing file."
    }
    if (Test-Path -LiteralPath $Destination -PathType Container) {
        throw "hard link destination '$Destination' is a directory."
    }
    if (Test-Path -LiteralPath $Destination) {
        Remove-Item -LiteralPath $Destination -Force
    }
    $parent = Split-Path -Parent $Destination
    if ($parent -and -not (Test-Path -LiteralPath $parent)) {
        New-Item -ItemType Directory -Force -Path $parent | Out-Null
    }

    try {
        New-Item -ItemType HardLink -Path $Destination -Target $Source -ErrorAction Stop | Out-Null
    } catch {
        throw "hard link '$Destination' -> '$Source' failed: $($_.Exception.Message)"
    }
}

<#
.SYNOPSIS
    Links every file of a source tree at the same relative path under a destination tree.

.PARAMETER Source
    The source directory.

.PARAMETER Destination
    The destination root; created when absent.

.PARAMETER ExcludeDirs
    Directory leaf names to skip at any depth, case-insensitive. Every file below a matched
    directory is left out of the destination tree.
#>
function New-BuildHardLinkTree {
    param(
        [Parameter(Mandatory = $true)] [string]$Source,
        [Parameter(Mandatory = $true)] [string]$Destination,
        [string[]]$ExcludeDirs = @()
    )

    if (-not (Test-Path -LiteralPath $Source -PathType Container)) {
        throw "hard link tree source '$Source' is not an existing directory."
    }

    $sourceRoot = [System.IO.Path]::GetFullPath($Source).TrimEnd('\')
    $destinationRoot = [System.IO.Path]::GetFullPath($Destination).TrimEnd('\')
    New-Item -ItemType Directory -Force -Path $destinationRoot | Out-Null

    $excluded = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($name in @($ExcludeDirs)) {
        if ($name) { [void]$excluded.Add([string]$name) }
    }

    foreach ($file in (Get-ChildItem -LiteralPath $sourceRoot -Recurse -File -Force)) {
        $relative = $file.FullName.Substring($sourceRoot.Length + 1)
        $segments = $relative.Split('\')
        $skip = $false
        for ($index = 0; $index -lt $segments.Length - 1; $index++) {
            if ($excluded.Contains($segments[$index])) {
                $skip = $true
                break
            }
        }
        if ($skip) { continue }

        New-BuildHardLink -Source $file.FullName -Destination (Join-Path $destinationRoot $relative)
    }
}

<#
.SYNOPSIS
    Replaces a cache vendor tree whole from a scratch tree and drops its staged consumers.

.DESCRIPTION
    Both roots sit under one work root on one volume, so the move is a rename that holds no copy.

.PARAMETER Source
    The fresh scratch tree. It must be an existing directory, and it no longer exists afterwards.

.PARAMETER Destination
    The cache vendor tree to replace. An existing directory there is removed first.

.PARAMETER Invalidate
    Directories to remove before the move, such as the staged worker bundle runtime, so a crash
    cannot leave a consumer of the old tree reusable. An absent path is ignored.
#>
function Move-BuildVendorTree {
    param(
        [Parameter(Mandatory = $true)] [string]$Source,
        [Parameter(Mandatory = $true)] [string]$Destination,
        [string[]]$Invalidate = @()
    )

    if (-not (Test-Path -LiteralPath $Source -PathType Container)) {
        throw "vendor tree source '$Source' is not an existing directory."
    }

    foreach ($path in @($Invalidate)) {
        if ($path -and (Test-Path -LiteralPath $path)) {
            Remove-Item -LiteralPath $path -Recurse -Force
        }
    }
    if (Test-Path -LiteralPath $Destination) {
        Remove-Item -LiteralPath $Destination -Recurse -Force
    }
    $parent = Split-Path -Parent $Destination
    if ($parent -and -not (Test-Path -LiteralPath $parent)) {
        New-Item -ItemType Directory -Force -Path $parent | Out-Null
    }

    try {
        Move-Item -LiteralPath $Source -Destination $Destination -ErrorAction Stop
    } catch {
        throw "move of vendor tree '$Source' -> '$Destination' failed: $($_.Exception.Message)"
    }
}
