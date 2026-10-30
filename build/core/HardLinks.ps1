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

.PARAMETER ExcludeDirs
    Directory leaf names to skip at any depth, case-insensitive. Every file below a matched
    directory is left out of the destination tree.
#>
function New-BuildHardLinkTree {
    param(
        [Parameter(Mandatory)] [string]$Source,
        [Parameter(Mandatory)] [string]$Destination,
        [string[]]$ExcludeDirs = @()
    )

    $sourceRoot = [System.IO.Path]::GetFullPath($Source)
    $destinationRoot = [System.IO.Path]::GetFullPath($Destination)
    if (-not (Test-Path -LiteralPath $sourceRoot -PathType Container)) {
        throw "Hard-link tree refused: source '$sourceRoot' is not an existing directory."
    }
    Assert-BuildNoReparsePoints -Root $sourceRoot
    New-Item -ItemType Directory -Force -Path $destinationRoot | Out-Null
    $excludedNames = @($ExcludeDirs | Where-Object { $_ })
    foreach ($file in @(Get-ChildItem -LiteralPath $sourceRoot -Recurse -File -Force)) {
        $relative = [System.IO.Path]::GetRelativePath($sourceRoot, $file.FullName)
        $skip = $false
        $relativeDirectory = [System.IO.Path]::GetDirectoryName($relative)
        if ($relativeDirectory) {
            foreach ($segment in ($relativeDirectory -split '[\\/]')) {
                if ($excludedNames -contains $segment) {
                    $skip = $true
                    break
                }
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
    ADR-0009 permits links only from a tree that is immutable or replaced whole. This replaces the
    cache vendor tree with one directory move, so no file under it is ever rewritten in place.
    Both roots sit under one work root on one volume, so the move is a rename that holds no copy.

.PARAMETER Source
    The fresh scratch tree. It must be an existing directory, and it no longer exists afterwards.

.PARAMETER Destination
    The cache vendor tree to replace. An existing directory there is removed first.

.PARAMETER Invalidate
    Directories to remove before the move, such as the staged worker bundle runtime, so a crash
    cannot leave a consumer of the old tree reusable. An absent path is ignored.

.NOTES
    A missing source and a failed move each throw a named error naming both paths.
#>
function Move-BuildVendorTree {
    param(
        [Parameter(Mandatory)] [string]$Source,
        [Parameter(Mandatory)] [string]$Destination,
        [string[]]$Invalidate = @()
    )

    $sourcePath = [System.IO.Path]::GetFullPath($Source)
    $destinationPath = [System.IO.Path]::GetFullPath($Destination)
    if (-not (Test-Path -LiteralPath $sourcePath -PathType Container)) {
        throw "Vendor-tree move refused from '$sourcePath' to '$destinationPath': the source is not an existing directory."
    }
    foreach ($path in @($Invalidate)) {
        $fullPath = [System.IO.Path]::GetFullPath($path)
        if (Test-Path -LiteralPath $fullPath) {
            Remove-Item -LiteralPath $fullPath -Recurse -Force
        }
    }
    if (Test-Path -LiteralPath $destinationPath) {
        Remove-Item -LiteralPath $destinationPath -Recurse -Force
    }
    try {
        Move-Item -LiteralPath $sourcePath -Destination $destinationPath -ErrorAction Stop
    } catch {
        throw "Vendor-tree move failed from '$sourcePath' to '$destinationPath': $($_.Exception.Message)"
    }
    if ((Test-Path -LiteralPath $sourcePath) -or -not (Test-Path -LiteralPath $destinationPath -PathType Container)) {
        throw "Vendor-tree move failed from '$sourcePath' to '$destinationPath': the source is still present or the destination is not a directory."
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

        # A worker-bundle link set shares the vendor tree's bytes and skips the excluded
        # directories, so clearing the scratch bundle leaves the cache bytes intact.
        $vendorRoot = Join-Path $tree 'cache/vendor/python'
        $excludedDistInfo = 'en_core_web_sm-3.8.0.dist-info'
        $normalDistInfo = 'pkg/other-1.0.dist-info'
        $pycacheDir = 'pkg/__pycache__'
        $weightsRelative = 'pkg/data/weights.bin'
        foreach ($directory in @('pkg/data', $normalDistInfo, $pycacheDir, $excludedDistInfo)) {
            New-Item -ItemType Directory -Force -Path (Join-Path $vendorRoot $directory) | Out-Null
        }
        [System.IO.File]::WriteAllText((Join-Path $vendorRoot 'pkg/module.py'), 'print(1)', $utf8)
        [System.IO.File]::WriteAllText((Join-Path $vendorRoot $weightsRelative), $content, $utf8)
        [System.IO.File]::WriteAllText((Join-Path $vendorRoot "$normalDistInfo/METADATA"), 'name: other', $utf8)
        [System.IO.File]::WriteAllText((Join-Path $vendorRoot "$pycacheDir/stale.pyc"), 'stale', $utf8)
        [System.IO.File]::WriteAllText((Join-Path $vendorRoot "$excludedDistInfo/METADATA"), 'name: en_core_web_sm', $utf8)

        $bundleRoot = Join-Path $tree 'bundle/runtime/packages'
        New-BuildHardLinkTree -Source $vendorRoot -Destination $bundleRoot -ExcludeDirs @('__pycache__', $excludedDistInfo)
        $linkedFiles = @(Get-ChildItem -LiteralPath $bundleRoot -Recurse -File -Force)
        if ($linkedFiles.Count -ne 3) {
            throw "Hard-link self-test: the worker bundle linked $($linkedFiles.Count) files, expected 3."
        }
        foreach ($file in $linkedFiles) {
            if ($file.LinkType -ne 'HardLink') {
                throw "Hard-link self-test: bundle file '$($file.FullName)' reports LinkType '$($file.LinkType)', not 'HardLink'."
            }
        }
        foreach ($excludedRelative in @($pycacheDir, $excludedDistInfo)) {
            $excludedPath = Join-Path $bundleRoot $excludedRelative
            if (Test-Path -LiteralPath $excludedPath) {
                throw "Hard-link self-test: the excluded directory '$excludedPath' was created in the bundle."
            }
        }
        $linkedBytes = [System.IO.File]::ReadAllBytes((Join-Path $bundleRoot $weightsRelative))
        Remove-Item -LiteralPath $bundleRoot -Recurse -Force
        if ([System.Convert]::ToBase64String([System.IO.File]::ReadAllBytes((Join-Path $vendorRoot $weightsRelative))) -ne [System.Convert]::ToBase64String($linkedBytes)) {
            throw 'Hard-link self-test: clearing the scratch bundle changed the cache vendor bytes.'
        }

        # A rebuild replaces the cache vendor tree whole and drops the staged bundle runtime,
        # so a crash cannot leave a consumer of the old tree reusable.
        $cacheVendor = $vendorRoot
        [System.IO.File]::WriteAllText((Join-Path $cacheVendor 'old-only.txt'), 'old', $utf8)
        $scratchVendor = Join-Path $tree 'scratch-vendor/python'
        New-Item -ItemType Directory -Force -Path $scratchVendor | Out-Null
        [System.IO.File]::WriteAllText((Join-Path $scratchVendor 'new-only.txt'), 'new', $utf8)
        $staleBundle = Join-Path $tree 'worker-bundle/runtime'
        New-Item -ItemType Directory -Force -Path $staleBundle | Out-Null
        [System.IO.File]::WriteAllText((Join-Path $staleBundle 'python.exe'), 'stale', $utf8)
        $absentInvalidate = Join-Path $tree 'worker-bundle/absent'
        Move-BuildVendorTree -Source $scratchVendor -Destination $cacheVendor -Invalidate @($staleBundle, $absentInvalidate)
        if (-not (Test-Path -LiteralPath (Join-Path $cacheVendor 'new-only.txt'))) {
            throw 'Hard-link self-test: the moved vendor tree is missing its new file.'
        }
        foreach ($oldRelative in @('old-only.txt', 'pkg/module.py')) {
            if (Test-Path -LiteralPath (Join-Path $cacheVendor $oldRelative)) {
                throw "Hard-link self-test: the replaced vendor tree still holds '$oldRelative'."
            }
        }
        if (Test-Path -LiteralPath $staleBundle) {
            throw "Hard-link self-test: the invalidated bundle path '$staleBundle' still exists."
        }
        if (Test-Path -LiteralPath $scratchVendor) {
            throw "Hard-link self-test: the moved scratch tree '$scratchVendor' still exists."
        }

        # A missing destination is created by the move itself.
        $freshScratch = Join-Path $tree 'scratch-vendor/ffmpeg'
        $freshDestination = Join-Path $tree 'cache/vendor/ffmpeg'
        New-Item -ItemType Directory -Force -Path $freshScratch | Out-Null
        [System.IO.File]::WriteAllText((Join-Path $freshScratch 'ffmpeg.exe'), 'ffmpeg', $utf8)
        Move-BuildVendorTree -Source $freshScratch -Destination $freshDestination -Invalidate @()
        if (-not (Test-Path -LiteralPath (Join-Path $freshDestination 'ffmpeg.exe'))) {
            throw 'Hard-link self-test: the move did not create the absent destination tree.'
        }

        # A missing source and a failed move are named failures carrying both paths.
        $absentVendor = Join-Path $tree 'absent-vendor'
        $failed = ''
        try { Move-BuildVendorTree -Source $absentVendor -Destination $cacheVendor -Invalidate @() } catch { $failed = [string]$_.Exception.Message }
        if ($failed -notlike "*$absentVendor*" -or $failed -notlike "*$cacheVendor*") {
            throw "Hard-link self-test: a missing vendor source was not refused naming both paths. Got: '$failed'"
        }
        $blocker = Join-Path $tree 'blocker'
        [System.IO.File]::WriteAllText($blocker, 'blocker', $utf8)
        $unmovedScratch = Join-Path $tree 'unmoved-vendor'
        $blockedDestination = Join-Path $blocker 'vendor'
        New-Item -ItemType Directory -Force -Path $unmovedScratch | Out-Null
        [System.IO.File]::WriteAllText((Join-Path $unmovedScratch 'file.txt'), 'unmoved', $utf8)
        $failed = ''
        try { Move-BuildVendorTree -Source $unmovedScratch -Destination $blockedDestination -Invalidate @() } catch { $failed = [string]$_.Exception.Message }
        if ($failed -notlike "*$unmovedScratch*" -or $failed -notlike "*$blockedDestination*") {
            throw "Hard-link self-test: a failed vendor move was not refused naming both paths. Got: '$failed'"
        }

        Write-Host 'Hard-link self-test passed: a link reports HardLink and outlives its source name; a junction and a missing source are refused by name; the worker bundle links from the vendor tree with excluded directories skipped and survives a scratch clear; a vendor rebuild replaces the cache tree whole and drops the stale bundle.'
    } finally {
        if (Test-Path -LiteralPath $junction) { [System.IO.Directory]::Delete($junction) }
        Remove-Item -LiteralPath $tree -Recurse -Force -ErrorAction SilentlyContinue
    }
}
