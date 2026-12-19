<#
.SYNOPSIS
    The test lane: one Debug build, then the default test tier.

.DESCRIPTION
    Builds StoneText.slnx once and runs the tests against that build, so the single build above is
    the build for the whole lane. The default Fast tier runs in-process .NET tests only
    (Tier!=Integration&Tier!=Slow); -Integration adds fixture Python/Calibre/subprocess tests
    (Tier!=Slow); -Slow runs every test.
    This lane never fetches and never assembles: it needs a tree the build already prepared.
    The lane owns test-run disposal at lane start per ADR-0063 (see docs/agents/build.md).

    STONETEXT_FFMPEG_DIR points at the cached FFmpeg bin folder before dotnet starts, and every
    child runs through build/core/ProcessRunner.ps1 with a finite wall-clock deadline.

    A green fast or integration run is cached under .work/cache/test-cache.json keyed by the
    exact tree (a throwaway-index write-tree of the worktree), the effective filter, the FFmpeg
    binary stamp, the cache generation stamp, the .env hash, and the SDK version. An unchanged
    tree reuses the cached pass instead of rebuilding; -Slow is never cached because its bundle
    state is not in the tree. -NoCache always runs for real.

.PARAMETER Integration
    Runs Fast + Integration tests (Tier!=Slow), including fixture Python workers, Calibre, and
    subprocess tests.

.PARAMETER Slow
    Runs every test, including the Tier=Integration and Tier=Slow sets.

.PARAMETER Filter
    A vstest filter expression passed to dotnet test as --filter. Composes with the selected
    tier: default narrows Fast ("(<Filter>)&(Tier!=Integration&Tier!=Slow)"), -Integration
    narrows Fast + Integration ("(<Filter>)&(Tier!=Slow)"), and -Slow passes <Filter> through
    unchanged.

.PARAMETER NoCache
    Ignore the green-result cache and run for real. The cache is keyed on the exact tree
    plus its environment inputs, so a hit means the identical content already passed.

.EXAMPLE
    pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Test.ps1
#>
[CmdletBinding()]
param(
    [switch]$Integration,
    [switch]$Slow,
    [string]$Filter = '',
    [switch]$NoCache
)

$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot 'BuildKit.ps1')

function Get-TestCacheKey {
    param(
        [string] $Repo,
        [string] $TempRoot,
        [string] $CacheVendor,
        [string] $Generation,
        [string] $FilterKey
    )

    # Snapshot the worktree (uncommitted and untracked-not-ignored included) into a throwaway
    # index and hash its tree: the key is exactly the content a commit would carry, so stat
    # churn, CRLF-only worktree edits (normalized by .gitattributes), and file ordering can
    # never split or merge keys. Any failure returns $null and the lane simply runs uncached.
    $indexPath = Join-Path $TempRoot "test-cache-index-$PID"
    $previousIndex = $env:GIT_INDEX_FILE
    try {
        $env:GIT_INDEX_FILE = $indexPath
        & git -C $Repo add -A -- . | Out-Null
        if ($LASTEXITCODE -ne 0) {
            return $null
        }
        $tree = (& git -C $Repo write-tree).Trim()
        if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($tree)) {
            return $null
        }
    } finally {
        if ($null -eq $previousIndex) {
            Remove-Item Env:GIT_INDEX_FILE -ErrorAction SilentlyContinue
        } else {
            $env:GIT_INDEX_FILE = $previousIndex
        }
        Remove-Item -LiteralPath $indexPath -Force -ErrorAction SilentlyContinue
    }

    $ffmpegPath = Join-Path $CacheVendor 'ffmpeg/bin/ffmpeg.exe'
    $ffmpegStamp = if (Test-Path -LiteralPath $ffmpegPath) {
        $ffmpegItem = Get-Item -LiteralPath $ffmpegPath
        "$($ffmpegItem.Length):$($ffmpegItem.LastWriteTimeUtc.Ticks)"
    } else {
        'missing'
    }
    $generationHash = if (Test-Path -LiteralPath $Generation) {
        (Get-Item -LiteralPath $Generation).LastWriteTimeUtc.Ticks.ToString()
    } else {
        'missing'
    }
    $dotEnvPath = Join-Path $Repo '.env'
    $dotEnvHash = if (Test-Path -LiteralPath $dotEnvPath) {
        (Get-FileHash -LiteralPath $dotEnvPath -Algorithm SHA256).Hash
    } else {
        'missing'
    }
    $sdk = (& dotnet --version).Trim()
    $material = "tree=$tree`nfilter=$FilterKey`nffmpeg=$ffmpegStamp`ngeneration=$generationHash`ndotenv=$dotEnvHash`nsdk=$sdk"
    return [Convert]::ToHexString(
        [System.Security.Cryptography.SHA256]::HashData([System.Text.Encoding]::UTF8.GetBytes($material))).ToLowerInvariant()
}

$paths = Initialize-BuildEnv -EntryPoint 'test'
$repo = $paths.Repo
$solution = Join-Path $repo 'StoneText.slnx'

$env:STONETEXT_FFMPEG_DIR = Join-Path $paths.CacheVendor 'ffmpeg/bin'

$testArguments = @('test', $solution, '-c', 'Debug', '--no-build')
$narrowing = $Filter.Trim()
$tierFilter = if ($Slow) {
    ''
} elseif ($Integration) {
    'Tier!=Slow'
} else {
    'Tier!=Integration&Tier!=Slow'
}
if ($narrowing -eq '') {
    $filterKey = if ($tierFilter -ne '') { $tierFilter } else { 'all' }
    if ($tierFilter -ne '') {
        $testArguments += @('--filter', $tierFilter)
    }
} elseif ($tierFilter -eq '') {
    $filterKey = $narrowing
    $testArguments += @('--filter', $narrowing)
} else {
    $filterKey = "($narrowing)&($tierFilter)"
    $testArguments += @('--filter', $filterKey)
}

# The cache holds green fast-tier runs only: a failure never writes an entry, -Slow never
# reads or writes one (its bundle state lives outside the tree), and entries older than
# seven days are pruned on write. A corrupt cache file or a failed key computation degrades
# to a normal run — the cache must never fail the lane it accelerates.
$cachePath = Join-Path $paths.Cache 'test-cache.json'
$cacheData = @{ version = 1; entries = @{} }
$cacheKey = $null
if (-not $Slow -and -not $NoCache) {
    try {
        $cacheKey = Get-TestCacheKey -Repo $repo -TempRoot $paths.Temp `
            -CacheVendor $paths.CacheVendor -Generation $paths.Generation -FilterKey $filterKey
    } catch {
        $cacheKey = $null
    }
    if ($cacheKey -and (Test-Path -LiteralPath $cachePath)) {
        try {
            $loaded = Get-Content -LiteralPath $cachePath -Raw | ConvertFrom-Json -AsHashtable
            if ($loaded.entries) {
                $cacheData.entries = $loaded.entries
            }
        } catch {
            $cacheData = @{ version = 1; entries = @{} }
        }
    }
}

# Timestamps are Unix seconds: numbers survive the JSON round-trip on any locale, unlike
# ISO strings, which ConvertFrom-Json may hand back as culture-formatted DateTime values.
$cacheHitAt = $null
if ($cacheKey -and $cacheData.entries.ContainsKey($cacheKey)) {
    try {
        $candidate = [long]$cacheData.entries[$cacheKey].at
        if ($candidate -gt ([DateTimeOffset]::UtcNow.ToUnixTimeSeconds() - 7 * 24 * 60 * 60)) {
            $cacheHitAt = [DateTimeOffset]::FromUnixTimeSeconds($candidate).ToUniversalTime()
        }
    } catch {
        $cacheHitAt = $null
    }
}

if ($null -ne $cacheHitAt) {
    Write-Host "tests passed. (cached green run for this exact tree at $($cacheHitAt.ToString('o')); use -NoCache to rerun)"
    return
}

Remove-BuildChildren -Root (Join-Path $paths.Scratch 'test-run')
Remove-BuildChildren -Root $paths.Temp
Get-ChildItem -Path (Join-Path $paths.Scratch 'bin') -Filter '*_wpftmp' -Directory -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue

Invoke-Child -Name 'build' -FilePath 'dotnet' -ArgumentList @('build', $solution, '-c', 'Debug') `
    -WorkingDirectory $repo -DeadlineSeconds 900 | Out-Null

Invoke-Child -Name 'test' -FilePath 'dotnet' -ArgumentList $testArguments `
    -WorkingDirectory $repo -DeadlineSeconds 1800 | Out-Null

if ($cacheKey) {
    try {
        $cutoff = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds() - 7 * 24 * 60 * 60
        foreach ($key in @($cacheData.entries.Keys)) {
            if ([long]$cacheData.entries[$key].at -lt $cutoff) {
                $cacheData.entries.Remove($key)
            }
        }
        $cacheData.entries[$cacheKey] = @{ at = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds() }
        $temporaryPath = "$cachePath.$PID.tmp"
        $cacheData | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $temporaryPath -Encoding utf8
        Move-Item -LiteralPath $temporaryPath -Destination $cachePath -Force
    } catch {
        Write-Host "test cache not written: $($_.Exception.Message)"
    }
}

Write-Host 'tests passed.'
