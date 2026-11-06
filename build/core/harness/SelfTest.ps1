<#
.SYNOPSIS
    Proves the clear guard refuses the targets that would delete the wrong tree.

.DESCRIPTION
    Loaded fourth by build/BuildHarness.ps1, after build/core/harness/Clear.ps1 has defined
    Assert-BuildClearTarget, which is the one thing this self-test exercises.

    The clear path is reachable from a command line, so a guard that widened by one branch is
    a delete of the user's repository. The acceptance case is every real clear run.
#>

<#
.SYNOPSIS
    Proves the clear guard refuses the targets that would delete the wrong tree.

.OUTPUT
    Writes one 'Build clear self-test passed: ...' line.
#>
function Invoke-BuildClearSelfTest {
    $layout = Get-BuildLayout
    $rejected = [ordered]@{
        'repository root' = $layout.Repo
        'work root'       = $layout.Work
        'wildcard'        = (Join-Path $layout.Scratch '*')
    }
    foreach ($case in $rejected.GetEnumerator()) {
        $message = ''
        try { Assert-BuildClearTarget -Root ([string]$case.Value) | Out-Null } catch { $message = [string]$_.Exception.Message }
        if ($message -notlike 'refusing*') {
            throw "Build clear self-test: the $($case.Key) case '$($case.Value)' was not refused: '$message'"
        }
    }

    Write-Host 'Build clear self-test passed: a repository root, a work root and a wildcard target are refused.'
}

<#
.SYNOPSIS
    Proves Clear-BuildStagingTrash deletes the three trash paths and never the cache.

.OUTPUT
    Writes one 'Build clear trash self-test passed: ...' line.
#>
function Invoke-BuildClearTrashSelfTest {
    param([string]$TempDir)
    $layout = Get-BuildLayout
    $trash = Get-BuildStagingTrashTargets
    foreach ($cachePath in @($layout.CacheDownloads, $layout.CacheVendor)) {
        $cacheFull = [System.IO.Path]::GetFullPath($cachePath).TrimEnd('\')
        foreach ($path in @($trash.TestRun, $trash.ScratchTmp) + @($trash.WpfTemp)) {
            if ($cacheFull.Equals([System.IO.Path]::GetFullPath($path).TrimEnd('\'), [System.StringComparison]::OrdinalIgnoreCase)) {
                throw "Build clear trash self-test: trash '$path' resolves to cache '$cachePath'."
            }
        }
    }
    if (@($trash.WpfTemp | Where-Object { $_ -notlike '*_wpftmp' }).Count -gt 0) {
        throw 'Build clear trash self-test: a non-wpftmp bin child is in the delete set.'
    }
    $failed = ''
    try { Assert-BuildClearTarget -Root $layout.CacheDownloads | Out-Null } catch { $failed = [string]$_.Exception.Message }
    if ($failed -notlike 'refusing*') {
        throw "Build clear trash self-test: a cache child clear was not refused: '$failed'"
    }

    $probe = Join-Path $layout.ScratchBin 'trash-selftest_wpftmp'
    New-Item -ItemType Directory -Force -Path $probe | Out-Null
    New-Item -ItemType File -Force -Path (Join-Path $probe 'litter.txt') -Value 'litter' | Out-Null
    $kept = Join-Path $layout.ScratchBin 'trash-selftest-keep.txt'
    New-Item -ItemType File -Force -Path $kept -Value 'keep' | Out-Null
    $runProbe = Join-Path $trash.TestRun 'trash-selftest.txt'
    New-Item -ItemType Directory -Force -Path $trash.TestRun | Out-Null
    New-Item -ItemType File -Force -Path $runProbe -Value 'trash' | Out-Null
    $ownDir = if ($TempDir) { Split-Path -Leaf ([System.IO.Path]::GetFullPath($TempDir).TrimEnd('\')) } else { '' }
    $siblingProbe = Join-Path $trash.ScratchTmp 'trash-selftest-sibling.txt'
    New-Item -ItemType Directory -Force -Path $trash.ScratchTmp | Out-Null
    New-Item -ItemType File -Force -Path $siblingProbe -Value 'trash' | Out-Null
    $cacheProbe = Join-Path $layout.CacheDownloads 'trash-selftest-keep.txt'
    New-Item -ItemType File -Force -Path $cacheProbe -Value 'keep' | Out-Null

    Clear-BuildStagingTrash -EntryPoint $ownDir

    foreach ($path in @($runProbe, $probe, $siblingProbe)) {
        if (Test-Path -LiteralPath $path) {
            throw "Build clear trash self-test: trash '$path' survived the cleanup."
        }
    }
    foreach ($path in @($kept, $cacheProbe)) {
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
            throw "Build clear trash self-test: '$path' was deleted but must survive."
        }
    }
    if ($TempDir -and -not (Test-Path -LiteralPath $TempDir)) {
        throw "Build clear trash self-test: the caller temp '$TempDir' was not recreated."
    }
    Remove-Item -LiteralPath $kept -Force
    Remove-Item -LiteralPath $cacheProbe -Force

    Clear-BuildStagingTrash -EntryPoint $ownDir

    Write-Host 'Build clear trash self-test passed: test-run, bin litter, and tmp are removed; cache and bin keepers survive; the cache is never in the delete set.'
}
