<#
.SYNOPSIS
    The one hard-link primitive: staged bundle assets share their bytes with the build cache.

.DESCRIPTION
    ADR-0009 stages immutable tree assets as hard links instead of copies, so the build holds the
    bytes once while the release stays a real, archive-transparent tree. Every link is created
    through New-Item -ItemType HardLink, which needs no administrator and is not a reparse point.
    A failed link is a named failure with both paths, never a fallback copy. Only a source that is
    immutable or rebuilt by delete-and-replace may be linked; the tree helper refuses any reparse
    point in the source so a junction cannot smuggle a second tree into a bundle.
#>

<#
.SYNOPSIS
    Links one existing file at a new path, refusing anything that is not a real hard link.

.PARAMETER Source
    The existing file whose bytes are shared.

.PARAMETER Destination
    The file to create. An existing file there is removed first; a directory there is refused.

.NOTES
    Source, directory source, directory destination and a failed link creation each throw a named
    error naming both paths. After creation the destination must report LinkType=HardLink.
#>
function New-BuildHardLink {
    param(
        [Parameter(Mandatory)] [string]$Source,
        [Parameter(Mandatory)] [string]$Destination
    )

    $sourcePath = [System.IO.Path]::GetFullPath($Source)
    $destinationPath = [System.IO.Path]::GetFullPath($Destination)
    if (-not (Test-Path -LiteralPath $sourcePath)) {
        throw "Hard link refused from '$sourcePath' to '$destinationPath': the source does not exist."
    }
    if (Test-Path -LiteralPath $sourcePath -PathType Container) {
        throw "Hard link refused from '$sourcePath' to '$destinationPath': the source is a directory, not a file."
    }
    if (Test-Path -LiteralPath $destinationPath -PathType Container) {
        throw "Hard link refused from '$sourcePath' to '$destinationPath': the destination is a directory."
    }
    if (Test-Path -LiteralPath $destinationPath -PathType Leaf) {
        Remove-Item -LiteralPath $destinationPath -Force
    }
    $parent = Split-Path -Parent $destinationPath
    if ($parent) { New-Item -ItemType Directory -Force -Path $parent | Out-Null }
    try {
        New-Item -ItemType HardLink -Path $destinationPath -Target $sourcePath -ErrorAction Stop | Out-Null
    } catch {
        throw "Hard link failed from '$sourcePath' to '$destinationPath': $($_.Exception.Message)"
    }
    $linkType = (Get-Item -LiteralPath $destinationPath).LinkType
    if ($linkType -ne 'HardLink') {
        throw "Hard link at '$destinationPath' reports LinkType '$linkType', not 'HardLink' (source '$sourcePath')."
    }
}

<#
.SYNOPSIS
    Links every file of a source tree at the same relative path under a destination tree.

.PARAMETER Source
    The source directory; it must contain no reparse point.

.PARAMETER Destination
    The destination root; created when absent.
#>
function New-BuildHardLinkTree {
    param(
        [Parameter(Mandatory)] [string]$Source,
        [Parameter(Mandatory)] [string]$Destination
    )

    $sourceRoot = [System.IO.Path]::GetFullPath($Source)
    $destinationRoot = [System.IO.Path]::GetFullPath($Destination)
    if (-not (Test-Path -LiteralPath $sourceRoot -PathType Container)) {
        throw "Hard-link tree refused: source '$sourceRoot' is not an existing directory."
    }
    Assert-BuildNoReparsePoints -Root $sourceRoot
    New-Item -ItemType Directory -Force -Path $destinationRoot | Out-Null
    foreach ($file in @(Get-ChildItem -LiteralPath $sourceRoot -Recurse -File -Force)) {
        $relative = [System.IO.Path]::GetRelativePath($sourceRoot, $file.FullName)
        New-BuildHardLink -Source $file.FullName -Destination (Join-Path $destinationRoot $relative)
    }
}

<#
.SYNOPSIS
    Refuses any entry under a tree whose attributes include ReparsePoint.

.PARAMETER Root
    The tree to inspect. A junction inside it is named and refused, never followed.
#>
function Assert-BuildNoReparsePoints {
    param([Parameter(Mandatory)] [string]$Root)

    $rootPath = [System.IO.Path]::GetFullPath($Root)
    foreach ($entry in @(Get-ChildItem -LiteralPath $rootPath -Recurse -Force)) {
        if (($entry.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw "Reparse point refused under '$rootPath': '$($entry.FullName)' is a junction or link, not a real entry."
        }
    }
}

<#
.SYNOPSIS
    Proves the hard-link primitive's acceptance and each named refusal on one throwaway tree.

.PARAMETER TempDir
    Scratch parent for the fixture tree; the tree is removed afterwards.
#>
function Invoke-HardLinkSelfTest {
    param([Parameter(Mandatory)] [string]$TempDir)

    $tree = Join-Path $TempDir ('hardlink-' + [Guid]::NewGuid().ToString('N'))
    $sourceRoot = Join-Path $tree 'source'
    $destinationRoot = Join-Path $tree 'destination'
    New-Item -ItemType Directory -Force -Path $sourceRoot, $destinationRoot | Out-Null
    $utf8 = [System.Text.UTF8Encoding]::new($false)
    $content = 'hardlink-selftest-bytes'
    $source = Join-Path $sourceRoot 'linked.bin'
    $destination = Join-Path $destinationRoot 'linked.bin'
    $junction = Join-Path $sourceRoot 'junction'
    [System.IO.File]::WriteAllText($source, $content, $utf8)

    try {
        # Acceptance: the linked file reports HardLink and shares the source's bytes, which
        # survive deleting the source name.
        New-BuildHardLink -Source $source -Destination $destination
        $linkType = (Get-Item -LiteralPath $destination).LinkType
        if ($linkType -ne 'HardLink') {
            throw "Hard-link self-test: the linked file reports LinkType '$linkType', not 'HardLink'."
        }
        Remove-Item -LiteralPath $source -Force
        if ([System.IO.File]::ReadAllText($destination) -ne $content) {
            throw 'Hard-link self-test: deleting the source changed the destination bytes.'
        }

        # A junction inside a source tree is refused by name, and the guard does not follow it.
        New-Item -ItemType Directory -Force -Path (Join-Path $tree 'elsewhere') | Out-Null
        New-Item -ItemType Junction -Path $junction -Target ([System.IO.Path]::GetFullPath((Join-Path $tree 'elsewhere'))) | Out-Null
        $failed = ''
        try { New-BuildHardLinkTree -Source $sourceRoot -Destination (Join-Path $tree 'copied') } catch { $failed = [string]$_.Exception.Message }
        if ($failed -notlike "*$junction*") {
            throw "Hard-link self-test: a junction in the source tree was not refused by name. Got: '$failed'"
        }
        $failed = ''
        try { Assert-BuildNoReparsePoints -Root $sourceRoot } catch { $failed = [string]$_.Exception.Message }
        if ($failed -notlike "*$junction*") {
            throw "Hard-link self-test: the reparse-point guard did not name the junction. Got: '$failed'"
        }

        # A missing source is a named failure carrying both paths.
        $absent = Join-Path $tree 'absent.bin'
        $unused = Join-Path $tree 'unused.bin'
        $failed = ''
        try { New-BuildHardLink -Source $absent -Destination $unused } catch { $failed = [string]$_.Exception.Message }
        if ($failed -notlike "*$absent*" -or $failed -notlike "*$unused*") {
            throw "Hard-link self-test: a missing source was not refused naming both paths. Got: '$failed'"
        }

        Write-Host 'Hard-link self-test passed: a link reports HardLink and outlives its source name; a junction and a missing source are refused by name.'
    } finally {
        if (Test-Path -LiteralPath $junction) { [System.IO.Directory]::Delete($junction) }
        Remove-Item -LiteralPath $tree -Recurse -Force -ErrorAction SilentlyContinue
    }
}
