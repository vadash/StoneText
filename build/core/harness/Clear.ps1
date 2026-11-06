<#
.SYNOPSIS
    The guarded clears: the target guard, the staging folder, the robocopy delete, and the two
    clear entry points build/Invoke-Check.ps1 -Clear calls.

.DESCRIPTION
    Loaded second by build/BuildHarness.ps1, after build/core/harness/Layout.ps1 has defined
    Get-BuildLayout, because every guard here derives its roots from that layout.

    The delete is one robocopy /MIR pass from an empty folder: Explorer and Remove-Item walk a
    huge tree file by file, while /MIR deletes the same tree in one pass. The staging folder
    lives under .work/.clear, outside both work roots, so the delete never touches its own
    source. A target must pass Assert-BuildClearTarget before anything is deleted, and a root
    that is not empty afterwards is a named failure listing the leftovers, never a silent
    success.
#>

<#
.SYNOPSIS
    Proves a clear target is exactly one of the two work roots before anything deletes it.

.DESCRIPTION
    The clear path is reachable from a command line, so every guard is explicit and the
    function refuses rather than guesses: absolute path, no wildcards, a leaf named
    scratch, cache, portable, or release, a strict child of .work, exactly one of the
    layout's own roots, a real repository (StoneText.slnx beside .work), a folder that is
    not a reparse point, and never a drive root, the repository root, or .work itself.

.OUTPUT
    The normalized root path.
#>
function Assert-BuildClearTarget {
    param([Parameter(Mandatory)] [AllowEmptyString()] [string]$Root)

    if ([string]::IsNullOrWhiteSpace($Root)) { throw 'refusing to clear: the target path is empty.' }
    if ($Root.IndexOfAny([char[]]@('*', '?')) -ge 0) { throw "refusing to clear '$Root': wildcard characters are not allowed." }

    $layout = Get-BuildLayout
    $full = [System.IO.Path]::GetFullPath($Root).TrimEnd('\')
    $work = [System.IO.Path]::GetFullPath($layout.Work).TrimEnd('\')
    $repo = [System.IO.Path]::GetFullPath($layout.Repo).TrimEnd('\')
    $driveRoot = [System.IO.Path]::GetPathRoot($full).TrimEnd('\')

    if (-not [System.IO.Path]::IsPathRooted($Root)) {
        throw "refusing to clear '$Root': the target must be an absolute path."
    }
    if ($full -eq '' -or $full -eq $driveRoot) {
        throw "refusing to clear '$Root': that resolves to a drive root."
    }
    if ($full -eq $repo -or $full -eq $work) {
        throw "refusing to clear '$Root': that resolves to the repository or the work root itself."
    }
    $leaf = [System.IO.Path]::GetFileName($full)
    if (@('scratch', 'cache', 'portable', 'release') -notcontains $leaf) {
        throw "refusing to clear '$Root': the leaf must be 'scratch', 'cache', 'portable', or 'release', found '$leaf'."
    }
    if (-not $full.StartsWith($work + '\', [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "refusing to clear '$Root': that is not inside the work root $work."
    }
    $allowed = @(
        [System.IO.Path]::GetFullPath($layout.Cache).TrimEnd('\'),
        [System.IO.Path]::GetFullPath($layout.Scratch).TrimEnd('\'),
        [System.IO.Path]::GetFullPath($layout.Portable).TrimEnd('\'),
        [System.IO.Path]::GetFullPath($layout.ScratchRelease).TrimEnd('\')
    )
    if ($allowed -notcontains $full) {
        throw "refusing to clear '$Root': that is not one of the layout's work roots."
    }
    if (-not (Test-Path -LiteralPath (Join-Path $repo 'StoneText.slnx') -PathType Leaf)) {
        throw "refusing to clear '$Root': $repo does not look like the StoneText repository."
    }
    if (Test-Path -LiteralPath $full) {
        $item = Get-Item -LiteralPath $full -Force
        if (-not $item.PSIsContainer) { throw "refusing to clear '$Root': the target is not a directory." }
        if ($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint) {
            throw "refusing to clear '$Root': the target is a reparse point."
        }
    }
    return $full
}

function Get-BuildClearStaging {
    <#
    .SYNOPSIS
        The empty-source and log folder the fast delete mirrors from, outside both work roots.
    #>
    $layout = Get-BuildLayout
    $work = [System.IO.Path]::GetFullPath($layout.Work).TrimEnd('\')
    $stage = [System.IO.Path]::GetFullPath((Join-Path $work '.clear')).TrimEnd('\')
    if (-not $stage.StartsWith($work + '\', [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "clear staging $stage is not inside the work root $work."
    }
    foreach ($root in @($layout.Cache, $layout.Scratch)) {
        $rootFull = [System.IO.Path]::GetFullPath($root).TrimEnd('\')
        if ($stage.Equals($rootFull, [System.StringComparison]::OrdinalIgnoreCase) -or
            $stage.StartsWith($rootFull + '\', [System.StringComparison]::OrdinalIgnoreCase)) {
            throw "clear staging $stage must stay outside $rootFull."
        }
    }
    return $stage
}

function Remove-BuildChildren {
    <#
    .SYNOPSIS
        Deletes every entry under a guarded work root fast: robocopy mirrors an empty folder.

    .DESCRIPTION
        Explorer and Remove-Item walk huge trees one file at a time. robocopy /MIR from an
        empty source deletes the same tree in one pass. The source, log, and working folder
        live under .work/.clear, outside both roots, so the delete never touches its own
        input. After the pass the root must be empty; anything left (open handle, denied
        delete) is a named failure listing the leftovers, never a silent success.
    #>
    param([Parameter(Mandatory)] [string]$Root)

    $target = Assert-BuildClearTarget -Root $Root
    if (-not (Test-Path -LiteralPath $target)) {
        Write-Host "nothing to clear: $target does not exist"
        return
    }

    $stage = Get-BuildClearStaging
    $empty = Join-Path $stage 'empty'
    New-Item -ItemType Directory -Force -Path $empty | Out-Null

    $entries = @(Get-ChildItem -LiteralPath $target -Force)
    Write-Host ("clearing {0} top-level entries under {1} with robocopy /MIR" -f
        $entries.Count, $target)

    $started = Get-Date
    $result = Invoke-TreeProcess -FilePath 'robocopy.exe' `
        -ArgumentList @($empty, $target, '/MIR', '/NFL', '/NDL', '/NJH', '/NJS', '/NP', '/R:1', '/W:1', '/XJ') `
        -WorkingDirectory $stage -DeadlineSeconds 1800 `
        -StdoutFile (Join-Path $stage 'robocopy.out') -StderrFile (Join-Path $stage 'robocopy.err')
    # robocopy exit codes below 8 are success variants; 8 and above are failures.
    if ($result.ExitCode -ge 8) {
        $diagnostics = (Format-RunnerDiagnostics 'stdout' $result.StdOut) + (Format-RunnerDiagnostics 'stderr' $result.StdErr)
        throw "fast clear of $target failed with robocopy exit code $($result.ExitCode).$diagnostics"
    }

    $left = @(Get-ChildItem -LiteralPath $target -Force)
    if ($left.Count -gt 0) {
        $names = @($left | Select-Object -First 5 | ForEach-Object { $_.Name })
        throw ("fast clear of $target left $($left.Count) entries (a file is probably open): " +
            ($names -join ', '))
    }
    Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
    Write-Host ("cleared {0} in {1:N1}s" -f $target, ((Get-Date) - $started).TotalSeconds)
}

# The one application version: Directory.Build.props <Version> names the portable folder and the
# stale-manifest comparison. Read here so portable and ship share one reader.
function Get-BuildSourceVersion {
    $props = Join-Path (Get-BuildLayout).Repo 'Directory.Build.props'
    $xml = [xml](Get-Content -LiteralPath $props -Raw)
    $version = [string]$xml.Project.PropertyGroup.Version
    if (-not $version) {
        throw 'Directory.Build.props records no <Version>. Set it and re-publish.'
    }
    return $version
}

# The three staging trash paths, derived from the layout so no caller names them. The MarkupCompiler
# litter is matching children of scratch/bin only, never bin itself; cache paths never appear here.
function Get-BuildStagingTrashTargets {
    $layout = Get-BuildLayout
    $wpfTemp = @()
    if (Test-Path -LiteralPath $layout.ScratchBin) {
        $wpfTemp = @(Get-ChildItem -LiteralPath $layout.ScratchBin -Force -ErrorAction SilentlyContinue |
                Where-Object { $_.Name -like '*_wpftmp' } |
                ForEach-Object { $_.FullName })
    }
    return [pscustomobject]@{
        TestRun    = $layout.ScratchTestRun
        ScratchTmp = $layout.TempRoot
        WpfTemp    = $wpfTemp
    }
}

<#
.SYNOPSIS
    Deletes the three staging trash paths before a publish or ship stages a release.

.DESCRIPTION
    Test output, MarkupCompiler litter, and per-entry-point temp folders accumulate every run,
    so repeated runs stay bounded only when each staging run clears them first. The scratch
    root itself passes Assert-BuildClearTarget first, and every trash path reuses its semantics:
    a strict child of .work, never under the cache, and never a reparse point.
    scratch/test-run goes whole, scratch/bin loses its *_wpftmp children only, and scratch/tmp
    goes whole (the caller's own temp directory is recreated empty so its capture folder survives
    the pass). A missing trash path is a silent skip, so repeated runs stay bounded without a
    manual full clear. An open handle is a named failure, like the guarded clear. cache/downloads
    and cache/vendor are never deleted here; the next build would re-download them from the network.
#>
function Remove-BuildTrashTree {
    param([Parameter(Mandatory)] [string]$Path, [Parameter(Mandatory)] [string]$Stage, [Parameter(Mandatory)] [string]$Empty)
    $result = Invoke-TreeProcess -FilePath 'robocopy.exe' `
        -ArgumentList @($Empty, $Path, '/MIR', '/NFL', '/NDL', '/NJH', '/NJS', '/NP', '/R:1', '/W:1', '/XJ') `
        -WorkingDirectory $Stage -DeadlineSeconds 1800 `
        -StdoutFile (Join-Path $Stage 'robocopy.out') -StderrFile (Join-Path $Stage 'robocopy.err')
    if ($result.ExitCode -ge 8) {
        $diagnostics = (Format-RunnerDiagnostics 'stdout' $result.StdOut) + (Format-RunnerDiagnostics 'stderr' $result.StdErr)
        throw "staging trash clear of $Path failed with robocopy exit code $($result.ExitCode).$diagnostics"
    }
    $left = @(Get-ChildItem -LiteralPath $Path -Force)
    if ($left.Count -gt 0) {
        $names = @($left | Select-Object -First 5 | ForEach-Object { $_.Name })
        throw ("staging trash clear of $Path left $($left.Count) entries (a file is probably open): " +
            ($names -join ', '))
    }
    Remove-Item -LiteralPath $Path -Force
}

function Clear-BuildStagingTrash {
    param([string]$EntryPoint)
    $layout = Get-BuildLayout
    Assert-BuildClearTarget -Root $layout.Scratch | Out-Null
    $work = [System.IO.Path]::GetFullPath($layout.Work).TrimEnd('\')
    $targets = Get-BuildStagingTrashTargets
    $delete = @($targets.TestRun, $targets.ScratchTmp) + @($targets.WpfTemp)
    $ownTemp = if ($EntryPoint) { Join-Path $targets.ScratchTmp $EntryPoint } else { '' }
    foreach ($path in $delete + @($ownTemp | Where-Object { $_ })) {
        $full = [System.IO.Path]::GetFullPath($path).TrimEnd('\')
        if (-not $full.StartsWith($work + '\', [System.StringComparison]::OrdinalIgnoreCase)) {
            throw "refusing to delete staging trash '$path': that is not inside the work root $work."
        }
        if ($full.Equals([System.IO.Path]::GetFullPath($layout.Cache).TrimEnd('\'), [System.StringComparison]::OrdinalIgnoreCase) -or
            $full.StartsWith([System.IO.Path]::GetFullPath($layout.Cache).TrimEnd('\') + '\', [System.StringComparison]::OrdinalIgnoreCase)) {
            throw "refusing to delete staging trash '$path': the cache is never staging trash."
        }
    }
    $stage = Get-BuildClearStaging
    $empty = Join-Path $stage 'empty'
    New-Item -ItemType Directory -Force -Path $empty | Out-Null
    $removed = 0
    foreach ($path in $delete) {
        if (-not (Test-Path -LiteralPath $path)) { continue }
        $item = Get-Item -LiteralPath $path -Force
        if ($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint) {
            throw "refusing to delete staging trash '$path': the target is a reparse point."
        }
        Remove-BuildTrashTree -Path $path -Stage $stage -Empty $empty
        $removed++
    }
    Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
    if ($ownTemp) { New-Item -ItemType Directory -Force -Path $ownTemp | Out-Null }
    if ($removed -gt 0) {
        Write-Host ("removed {0} staging trash paths" -f $removed)
    } else {
        Write-Host 'no staging trash to remove'
    }
}

function Write-BuildCacheCost {
    $layout = Get-BuildLayout
    $files = @(Get-ChildItem -LiteralPath $layout.Cache -Recurse -File -Force -ErrorAction SilentlyContinue)
    $bytes = [double](($files | Measure-Object -Property Length -Sum).Sum)
    $mebibytes = [string]::Format([System.Globalization.CultureInfo]::InvariantCulture, '{0:N1}', ($bytes / 1MB))
    Write-Host ("cache re-download cost: {0} files, {1} bytes ({2} MiB) under {3}" -f
        $files.Count, ([int64]$bytes), $mebibytes, $layout.Cache)
    Write-Host ('A later run re-downloads the pinned Python embeddable zip, get-pip, the spaCy model wheel, ' +
        'the three BookNLP checkpoints, the six pinned Hugging Face snapshot files, the thirteen pinned ' +
        'Edge wheels, and the pinned FFmpeg archive, then resolves every pip, NuGet, and Hugging Face ' +
        'package again, including the resolved vendor trees, the staged FFmpeg tools, and the build ' +
        'interpreter. A rebuild needs network access and several minutes.')
}

function Clear-BuildCache {
    param([switch]$Force)
    $layout = Get-BuildLayout
    Write-BuildCacheCost
    if (-not $Force) {
        throw 'Refusing to clear the cache without -Force. Rerun build/Invoke-Check.ps1 -Clear -Force to pay the re-download cost named above.'
    }
    Remove-BuildChildren -Root $layout.Cache
    New-Item -ItemType Directory -Force -Path $layout.Cache | Out-Null
    Write-Host "deleted every entry under the cache root $($layout.Cache); the next build re-downloads from the network"
}

<#
.SYNOPSIS
    Deletes the scratch root, and the cache root only when -IncludeCache -Force is given.

.PARAMETER IncludeCache
    Also clear the cache. The re-download cost is printed first. Without -Force the command
    refuses after naming that cost and deletes nothing.

.PARAMETER Force
    Confirms the cache clear named by -IncludeCache.
#>
function Clear-BuildScratch {
    param(
        [switch]$IncludeCache,
        [switch]$Force
    )

    $layout = Get-BuildLayout
    if ($IncludeCache -and -not $Force) {
        Write-BuildCacheCost
        throw 'Refusing to clear the cache without -Force. Rerun build/Invoke-Check.ps1 -Clear -Force to pay the re-download cost named above.'
    }

    Remove-BuildChildren -Root $layout.Scratch
    New-Item -ItemType Directory -Force -Path $layout.Scratch | Out-Null
    Write-Host "deleted every entry under the scratch root $($layout.Scratch)"
    # The portable bundle is derived from a release, so it is disposable with the scratch root.
    Remove-BuildChildren -Root $layout.Portable
    if ($IncludeCache) {
        Remove-BuildChildren -Root $layout.Cache
        New-Item -ItemType Directory -Force -Path $layout.Cache | Out-Null
        Write-Host "deleted every entry under the cache root $($layout.Cache); the next build re-downloads from the network"
    } else {
        Write-Host "kept the cache root $($layout.Cache)"
    }
}
