<#
.SYNOPSIS
    The read-only work layout, the legacy move, and the containment guard the initializer passes.

.DESCRIPTION
    Loaded first by build/BuildHarness.ps1, because every part after this one reads Get-BuildLayout
    and the initializer calls Assert-BuildContained and Move-BuildLegacyPath. Nothing in this part
    touches the filesystem except the one move Move-BuildLegacyPath performs when asked.

    This part lives in build/core/harness, so $PSScriptRoot is too deep to derive the repository
    from; it reads $script:BuildRoot, which build/BuildHarness.ps1 assigns before loading any part,
    and the repository is that directory's parent.

    $script:BuildHarness is the per-run record: Initialize-BuildHarness (Environment.ps1)
    assigns it and Invoke-BuildRobocopy (Runner.ps1) reads it for its capture directory. Both
    parts are dot-sourced into the one session the parent loads for, so the reader sees the
    writer's assignment; the variable is never declared here, and the reader treats a missing
    record as an uninitialized harness.
#>

<#
.SYNOPSIS
    Read-only description of the repository work layout: both roots and every managed child.

.OUTPUT
    pscustomobject with Repo, Work, Cache, Scratch, Portable, the cache children, the scratch
    children, and TempRoot (= scratch/tmp).
#>
function Get-BuildLayout {
    $repo = Split-Path -Parent $script:BuildRoot
    $work = Join-Path $repo '.work'
    $cache = Join-Path $work 'cache'
    $scratch = Join-Path $work 'scratch'
    return [pscustomobject]@{
        Repo                = $repo
        Work                = $work
        Cache               = $cache
        Scratch             = $scratch
        CacheDownloads      = Join-Path $cache 'downloads'
        CachePip            = Join-Path $cache 'pip'
        CacheHf             = Join-Path $cache 'hf'
        CacheNuget          = Join-Path $cache 'nuget'
        CacheNugetHttp      = Join-Path $cache 'nuget-http'
        CacheDotnetHome     = Join-Path $cache 'dotnet-home'
        CachePython         = Join-Path $cache 'python'
        CacheVendor         = Join-Path $cache 'vendor'
        ScratchChecks       = Join-Path $scratch 'checks'
        ScratchRelease      = Join-Path $scratch 'release'
        ScratchWorkerBundle = Join-Path $scratch 'worker-bundle'
        ScratchSmoke        = Join-Path $scratch 'smoke'
        ScratchTestRun      = Join-Path $scratch 'test-run'
        ScratchProbe        = Join-Path $scratch 'probe'
        ScratchContainment  = Join-Path $scratch 'containment'
        ScratchObj          = Join-Path $scratch 'obj'
        ScratchBin          = Join-Path $scratch 'bin'
        ScratchAgent        = Join-Path $scratch 'agent'
        Portable            = Join-Path $work 'portable'
        TempRoot            = Join-Path $scratch 'tmp'
    }
}

# A move happens only when the source exists and the destination does not, so a rerun never
# merges or overwrites a newer tree.
function Move-BuildLegacyPath {
    param([string]$Source, [string]$Destination)
    if (-not (Test-Path -LiteralPath $Source)) { return }
    if (Test-Path -LiteralPath $Destination) { return }
    $parent = Split-Path -Parent $Destination
    if (-not (Test-Path -LiteralPath $parent)) { New-Item -ItemType Directory -Force -Path $parent | Out-Null }
    Move-Item -LiteralPath $Source -Destination $Destination
}

function Assert-BuildContained {
    param([string]$Name, [string]$Path, [string]$Cache, [string]$Scratch)
    $full = [System.IO.Path]::GetFullPath($Path).TrimEnd('\')
    foreach ($root in @($Cache, $Scratch)) {
        $rootFull = [System.IO.Path]::GetFullPath($root).TrimEnd('\')
        if ($full.Equals($rootFull, [System.StringComparison]::OrdinalIgnoreCase) -or
            $full.StartsWith($rootFull + '\', [System.StringComparison]::OrdinalIgnoreCase)) { return }
    }
    throw "Build containment violated: $Name resolves to $full, which is under neither $Cache nor $Scratch."
}
