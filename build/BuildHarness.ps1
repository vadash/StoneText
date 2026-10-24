<#
.SYNOPSIS
    One build harness shared by the three build entry points.

.DESCRIPTION
    build/Invoke-Checks.ps1, build/Invoke-WorkerBundle.ps1, and build/smoke/Invoke-DesktopSmoke.ps1
    all load this file, so exactly one implementation owns the work root, the tool environment,
    the SHA-256 helper, and the robocopy exit-code rule. It dot-sources build/ProcessRunner.ps1,
    so the one bounded child runner is loaded through here as well, build/EvidenceRecorder.ps1,
    so the desktop smoke's parent and worker share one evidence step recorder, and
    build/Verdicts.ps1, so the smoke, the fast check suite, and the self-test share one pure
    scenario verdict, and build/UiaDriver.ps1, so both smoke processes share one UIA
    wait/pattern/screenshot driver.

    The work root splits into two roots:
      .work/cache    survives scratch clears: downloads, pip, hf, nuget, nuget-http,
                     dotnet-home, python (the build interpreter), vendor, vendor-edge
      .work/scratch  deleted on demand: checks, release, worker-bundle, smoke, test-run,
                     probe, obj, bin, agent, tmp/<entry point>

    Every entry point calls Initialize-BuildHarness first. That call migrates legacy .work
    paths, creates the managed directories, and redirects every tool cache, home, and temp
    variable into the two roots before any child process starts.

    Clear the scratch root with build/Clear-WorkRoot.ps1. Clearing the cache too costs a
    network re-download and a full re-resolve; that command names the cost before deleting.
#>

# The runner compiles its job helper through Add-Type at load, and csc.exe writes under the
# inherited TEMP/TMP. Redirect those first so even that compile stays inside the work root.
$script:BuildHarnessBootstrapTemp = Join-Path (Split-Path -Parent $PSScriptRoot) '.work/scratch/tmp/harness'
New-Item -ItemType Directory -Force -Path $script:BuildHarnessBootstrapTemp | Out-Null
$env:TEMP = $script:BuildHarnessBootstrapTemp
$env:TMP = $script:BuildHarnessBootstrapTemp
. (Join-Path $PSScriptRoot 'ProcessRunner.ps1')
. (Join-Path $PSScriptRoot 'EvidenceRecorder.ps1')
. (Join-Path $PSScriptRoot 'Verdicts.ps1')
. (Join-Path $PSScriptRoot 'UiaDriver.ps1')

<#
.SYNOPSIS
    Read-only description of the repository work layout: both roots and every managed child.

.OUTPUT
    pscustomobject with Repo, Work, Cache, Scratch, the cache children, the scratch children,
    and TempRoot (= scratch/tmp).
#>
function Get-BuildLayout {
    $repo = Split-Path -Parent $PSScriptRoot
    $work = Join-Path $repo '.work'
    $cache = Join-Path $work 'cache'
    $scratch = Join-Path $work 'scratch'
    return [pscustomobject]@{
        Repo              = $repo
        Work              = $work
        Cache             = $cache
        Scratch           = $scratch
        CacheDownloads    = Join-Path $cache 'downloads'
        CachePip          = Join-Path $cache 'pip'
        CacheHf           = Join-Path $cache 'hf'
        CacheNuget        = Join-Path $cache 'nuget'
        CacheNugetHttp    = Join-Path $cache 'nuget-http'
        CacheDotnetHome   = Join-Path $cache 'dotnet-home'
        CachePython       = Join-Path $cache 'python'
        CacheVendor       = Join-Path $cache 'vendor'
        CacheVendorEdge   = Join-Path $cache 'vendor-edge'
        ScratchChecks     = Join-Path $scratch 'checks'
        ScratchRelease    = Join-Path $scratch 'release'
        ScratchWorkerBundle = Join-Path $scratch 'worker-bundle'
        ScratchSmoke      = Join-Path $scratch 'smoke'
        ScratchTestRun    = Join-Path $scratch 'test-run'
        ScratchProbe      = Join-Path $scratch 'probe'
        ScratchObj        = Join-Path $scratch 'obj'
        ScratchBin        = Join-Path $scratch 'bin'
        ScratchAgent      = Join-Path $scratch 'agent'
        TempRoot          = Join-Path $scratch 'tmp'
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

function Remove-BuildChildren {
    param([string]$Root)
    if (-not (Test-Path -LiteralPath $Root)) { return }
    foreach ($child in @(Get-ChildItem -LiteralPath $Root -Force)) {
        Remove-Item -LiteralPath $child.FullName -Recurse -Force
    }
}

<#
.SYNOPSIS
    Prepares the work roots for one entry point and redirects the tool environment into them.

.PARAMETER EntryPoint
    The calling entry point. It selects the per-entry-point temp directory
    (scratch/tmp/<EntryPoint>).

.OUTPUT
    The layout object plus EntryPoint and Temp fields.
#>
function Initialize-BuildHarness {
    param(
        [Parameter(Mandatory)]
        [ValidateSet('checks', 'worker-bundle', 'smoke')]
        [string]$EntryPoint
    )

    $layout = Get-BuildLayout
    $temp = Join-Path $layout.TempRoot $EntryPoint
    New-Item -ItemType Directory -Force -Path $layout.Cache, $layout.Scratch | Out-Null

    # Legacy single-root paths move into the split layout. The destinations are created after
    # this loop, so each move sees a genuinely absent destination and never nests inside it.
    foreach ($move in @(
            @{ source = 'downloads'; destination = $layout.CacheDownloads }
            @{ source = 'nuget'; destination = $layout.CacheNuget }
            @{ source = 'nuget-http'; destination = $layout.CacheNugetHttp }
            @{ source = 'dotnet-home'; destination = $layout.CacheDotnetHome }
            @{ source = 'python'; destination = $layout.CachePython }
            @{ source = 'build/vendor'; destination = $layout.CacheVendor }
            @{ source = 'build/vendor-edge'; destination = $layout.CacheVendorEdge }
            @{ source = '.dotnet'; destination = (Join-Path $layout.CacheDotnetHome '.dotnet') }
            @{ source = 'tmp'; destination = (Join-Path $layout.TempRoot 'legacy') }
            @{ source = 'checks'; destination = $layout.ScratchChecks }
            @{ source = 'release'; destination = $layout.ScratchRelease }
            @{ source = 'worker-bundle'; destination = $layout.ScratchWorkerBundle }
            @{ source = 'smoke'; destination = $layout.ScratchSmoke }
            @{ source = 'test-run'; destination = $layout.ScratchTestRun }
            @{ source = 'probe'; destination = $layout.ScratchProbe }
            @{ source = 'obj'; destination = $layout.ScratchObj }
            @{ source = 'bin'; destination = $layout.ScratchBin }
            @{ source = 'agent'; destination = $layout.ScratchAgent }
            @{ source = 'build/spacy-model'; destination = (Join-Path $layout.TempRoot 'legacy/build-spacy-model') }
        )) {
        Move-BuildLegacyPath -Source (Join-Path $layout.Work $move.source) -Destination $move.destination
    }
    $legacyBuild = Join-Path $layout.Work 'build'
    if ((Test-Path -LiteralPath $legacyBuild) -and @(Get-ChildItem -LiteralPath $legacyBuild -Force).Count -eq 0) {
        Remove-Item -LiteralPath $legacyBuild
    }

    $directories = @(
        $layout.CacheDownloads, $layout.CachePip, $layout.CacheHf, $layout.CacheNuget,
        $layout.CacheNugetHttp, $layout.CacheDotnetHome, $layout.CachePython,
        $layout.CacheVendor, $layout.CacheVendorEdge,
        $layout.ScratchChecks, $layout.ScratchRelease, $layout.ScratchWorkerBundle,
        $layout.ScratchSmoke, $layout.ScratchTestRun, $layout.ScratchProbe,
        $layout.ScratchObj, $layout.ScratchBin, $layout.ScratchAgent,
        $layout.TempRoot, $temp, (Join-Path $temp 'dotnet-bundle'))
    foreach ($directory in $directories) {
        New-Item -ItemType Directory -Force -Path $directory | Out-Null
    }

    $managed = [ordered]@{
        TEMP                          = $temp
        TMP                           = $temp
        DOTNET_CLI_HOME               = $layout.CacheDotnetHome
        DOTNET_BUNDLE_EXTRACT_BASE_DIR = (Join-Path $temp 'dotnet-bundle')
        NUGET_PACKAGES                = $layout.CacheNuget
        NUGET_HTTP_CACHE_PATH         = $layout.CacheNugetHttp
        PIP_CACHE_DIR                 = $layout.CachePip
        HF_HOME                       = $layout.CacheHf
        HF_HUB_CACHE                  = (Join-Path $layout.CacheHf 'hub')
    }
    foreach ($name in $managed.Keys) {
        Assert-BuildContained -Name $name -Path $managed[$name] -Cache $layout.Cache -Scratch $layout.Scratch
        Set-Item -Path "env:$name" -Value $managed[$name]
    }
    $env:DOTNET_NOLOGO = '1'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
    $env:PIP_DISABLE_PIP_VERSION_CHECK = '1'
    $env:PIP_NO_COMPILE = '1'
    $env:PYTHONDONTWRITEBYTECODE = '1'

    # Invoke-BuildRobocopy reads the initialized harness to place its capture files.
    $script:BuildHarness = [pscustomobject]@{ EntryPoint = $EntryPoint; Temp = $temp; Layout = $layout }
    Write-Host "Build harness [$EntryPoint]: cache $($layout.Cache); scratch $($layout.Scratch); temp $temp"

    $result = $layout | Select-Object *
    $result | Add-Member -NotePropertyName EntryPoint -NotePropertyValue $EntryPoint
    $result | Add-Member -NotePropertyName Temp -NotePropertyValue $temp
    return $result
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
    if ($IncludeCache) {
        $files = @(Get-ChildItem -LiteralPath $layout.Cache -Recurse -File -Force -ErrorAction SilentlyContinue)
        $bytes = [double](($files | Measure-Object -Property Length -Sum).Sum)
        $mebibytes = [string]::Format([System.Globalization.CultureInfo]::InvariantCulture, '{0:N1}', ($bytes / 1MB))
        Write-Host ("cache re-download cost: {0} files, {1} bytes ({2} MiB) under {3}" -f
            $files.Count, ([int64]$bytes), $mebibytes, $layout.Cache)
        Write-Host ('A later run re-downloads the pinned Python embeddable zip, get-pip, the spaCy model wheel, ' +
            'the three BookNLP checkpoints, the six pinned Hugging Face snapshot files, and the thirteen pinned ' +
            'Edge wheels, then resolves every pip, NuGet, and Hugging Face package again, including the resolved ' +
            'vendor trees and the build interpreter. A rebuild needs network access and several minutes.')
        if (-not $Force) {
            throw 'Refusing to clear the cache without -Force. Rerun build/Clear-WorkRoot.ps1 -IncludeCache -Force to pay the re-download cost named above.'
        }
    }

    Remove-BuildChildren -Root $layout.Scratch
    New-Item -ItemType Directory -Force -Path $layout.Scratch | Out-Null
    Write-Host "deleted every entry under the scratch root $($layout.Scratch)"
    if ($IncludeCache) {
        Remove-BuildChildren -Root $layout.Cache
        New-Item -ItemType Directory -Force -Path $layout.Cache | Out-Null
        Write-Host "deleted every entry under the cache root $($layout.Cache); the next build re-downloads from the network"
    } else {
        Write-Host "kept the cache root $($layout.Cache)"
    }
}

<#
.SYNOPSIS
    Lowercase hex SHA-256 of a file, streamed so large artifacts never load into memory.

.OUTPUT
    Lowercase hex string, the same form the worker manifest pins.
#>
function Get-BuildSha256 {
    param([Parameter(Mandatory)] [string]$Path)
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $stream = [System.IO.File]::OpenRead($Path)
        try {
            return ([System.BitConverter]::ToString($sha.ComputeHash($stream))).Replace('-', '').ToLowerInvariant()
        } finally {
            $stream.Dispose()
        }
    } finally {
        $sha.Dispose()
    }
}

<#
.SYNOPSIS
    Runs one bounded robocopy child under the shared exit-code rule: 0-7 success, >= 8 failure.

.PARAMETER Name
    Step name. It also names the capture files, sanitized into the entry point's temp directory.

.PARAMETER ArgumentList
    robocopy arguments, passed through unchanged.

.PARAMETER DeadlineSeconds
    Finite hard wall-clock deadline in seconds.

.PARAMETER WorkingDirectory
    Child working directory; omitted means the caller's current directory.
#>
function Invoke-BuildRobocopy {
    param(
        [Parameter(Mandatory)] [string]$Name,
        [Parameter(Mandatory)] [string[]]$ArgumentList,
        [int]$DeadlineSeconds = 1800,
        [string]$WorkingDirectory
    )

    $harness = $script:BuildHarness
    $captureDir = if ($harness -and $harness.Temp) { $harness.Temp } else { Join-Path (Get-BuildLayout).TempRoot 'unspecified' }
    New-Item -ItemType Directory -Force -Path $captureDir | Out-Null
    $safeName = $Name -replace '[^A-Za-z0-9._-]', '-'
    $stdoutFile = Join-Path $captureDir "robocopy-$safeName.out"
    $stderrFile = Join-Path $captureDir "robocopy-$safeName.err"
    Write-Host "==> $Name"
    $result = Invoke-TreeProcess -FilePath 'robocopy.exe' -ArgumentList $ArgumentList `
        -WorkingDirectory $WorkingDirectory -DeadlineSeconds $DeadlineSeconds `
        -StdoutFile $stdoutFile -StderrFile $stderrFile
    if ($result.ExitCode -ge 8) {
        $diagnostics = (Format-RunnerDiagnostics 'stdout' $result.StdOut) + (Format-RunnerDiagnostics 'stderr' $result.StdErr)
        throw "Step '$Name' failed with robocopy exit $($result.ExitCode).$diagnostics`nCaptured output: $stdoutFile and $stderrFile"
    }
}
