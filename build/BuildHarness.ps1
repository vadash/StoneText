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
    wait/pattern/screenshot driver. It loads build/BuildParts.ps1, the one loader every split
    build unit lists its parts through, and build/BuildHarnessSelfTest.ps1, which proves the
    host guard and the host-path resolution.

    The work root splits into two roots:
      .work/cache    survives scratch clears: downloads, pip, hf, nuget, nuget-http,
                     dotnet-home, python (the build interpreter), vendor, vendor-edge
      .work/scratch  deleted on demand: checks, release, worker-bundle, smoke, test-run,
                     probe, containment, obj, bin, agent, tmp/<entry point>

    Every entry point calls Initialize-BuildHarness first. That call migrates legacy .work
    paths, creates the managed directories, and redirects every tool cache, home, and temp
    variable into the two roots before any child process starts.

    Clear the scratch root with build/Clear-WorkScratch.ps1 (or build/Clear-WorkRoot.ps1),
    and the cache root alone with build/Clear-WorkCache.ps1 -Force. Every clear deletes with
    one robocopy /MIR pass from .work/.clear: seconds for several GB, and the target must
    pass the layout guards in Assert-BuildClearTarget before anything is deleted.
#>

# The minimum host: every script in this tree is written for PowerShell 7.4 or later, and a
# Windows PowerShell run would meet its first 7-only form as a parse error naming a part file
# instead of the host. The guard runs before anything else loads.
$script:BuildMinimumPowerShellVersion = [version]'7.4'

<#
.SYNOPSIS
    Refuses a host that cannot run this tree, naming the host it found.

.PARAMETER Edition
    The host edition to judge. Defaults to the running host.

.PARAMETER Version
    The host version to judge. Defaults to the running host.

.NOTES
    The parameters exist so the refusal is provable without starting a second host.
#>
function Assert-PowerShellHost {
    param(
        [string]$Edition = $PSVersionTable.PSEdition,
        [version]$Version = $PSVersionTable.PSVersion
    )

    if ($Edition -ne 'Core' -or $Version -lt $script:BuildMinimumPowerShellVersion) {
        $message = ('The build tree requires PowerShell {0} or later (found {1} {2}). ' +
            'Run every entry point with pwsh -NoProfile -NonInteractive -File.') -f
        $script:BuildMinimumPowerShellVersion, $Edition, $Version
        throw $message
    }
}

<#
.SYNOPSIS
    The pwsh executable every child host is started from.

.PARAMETER ProcessPath
    Candidate from the running process. Defaults to this host's own executable.

.PARAMETER InstallRoot
    Candidate installation folder. Defaults to this host's folder. It is not named Home
    because that is a read-only automatic variable.

.OUTPUT
    Absolute path to pwsh.exe, or a named failure when neither candidate exists.
#>
function Get-PowerShellHostPath {
    param([string]$ProcessPath, [string]$InstallRoot)

    if (-not $PSBoundParameters.ContainsKey('ProcessPath')) { $ProcessPath = [Environment]::ProcessPath }
    if (-not $PSBoundParameters.ContainsKey('InstallRoot')) { $InstallRoot = $PSHOME }
    if ($ProcessPath -and (Test-Path -LiteralPath $ProcessPath -PathType Leaf)) { return $ProcessPath }
    $candidate = Join-Path $InstallRoot 'pwsh.exe'
    if (Test-Path -LiteralPath $candidate -PathType Leaf) { return $candidate }
    throw "No PowerShell host found: '$ProcessPath' and '$candidate' are both absent."
}

Assert-PowerShellHost

# The runner compiles its job helper through Add-Type at load. PowerShell 7 compiles it in
# memory, but the inherited TEMP/TMP is redirected first anyway so any tool's scratch file
# still lands inside the work root.
$script:BuildHarnessBootstrapTemp = Join-Path (Split-Path -Parent $PSScriptRoot) '.work/scratch/tmp/harness'
New-Item -ItemType Directory -Force -Path $script:BuildHarnessBootstrapTemp | Out-Null
$env:TEMP = $script:BuildHarnessBootstrapTemp
$env:TMP = $script:BuildHarnessBootstrapTemp
. (Join-Path $PSScriptRoot 'ProcessRunner.ps1')
. (Join-Path $PSScriptRoot 'EvidenceRecorder.ps1')
. (Join-Path $PSScriptRoot 'Verdicts.ps1')
. (Join-Path $PSScriptRoot 'UiaDriver.ps1')
. (Join-Path $PSScriptRoot 'BuildParts.ps1')
. (Join-Path $PSScriptRoot 'BuildHarnessSelfTest.ps1')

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
        CacheVendorEdge     = Join-Path $cache 'vendor-edge'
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

function Assert-BuildClearTarget {
    <#
    .SYNOPSIS
        Proves a clear target is exactly one of the two work roots before anything deletes it.

    .DESCRIPTION
        The clear path is reachable from a command line, so every guard is explicit and the
        function refuses rather than guesses: absolute path, no wildcards, a leaf named
        scratch or cache, a strict child of .work, exactly the layout's own root, a real
        repository (StoneText.slnx beside .work), a folder that is not a reparse point, and
        never a drive root, the repository root, or .work itself.

    .OUTPUT
        The normalized root path.
    #>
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
    if ($leaf -ne 'scratch' -and $leaf -ne 'cache') {
        throw "refusing to clear '$Root': the leaf must be 'scratch' or 'cache', found '$leaf'."
    }
    if (-not $full.StartsWith($work + '\', [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "refusing to clear '$Root': that is not inside the work root $work."
    }
    $allowed = @(
        [System.IO.Path]::GetFullPath($layout.Cache).TrimEnd('\'),
        [System.IO.Path]::GetFullPath($layout.Scratch).TrimEnd('\')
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
        throw 'Refusing to clear the cache without -Force. Rerun build/Clear-WorkCache.ps1 -Force to pay the re-download cost named above.'
    }
    Remove-BuildChildren -Root $layout.Cache
    New-Item -ItemType Directory -Force -Path $layout.Cache | Out-Null
    Write-Host "deleted every entry under the cache root $($layout.Cache); the next build re-downloads from the network"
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
        [ValidateSet('checks', 'worker-bundle', 'smoke', 'containment', 'format', 'hook')]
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
            @{ source = 'containment'; destination = $layout.ScratchContainment }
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
        $layout.ScratchContainment,
        $layout.ScratchObj, $layout.ScratchBin, $layout.ScratchAgent,
        $layout.TempRoot, $temp, (Join-Path $temp 'dotnet-bundle'))
    foreach ($directory in $directories) {
        New-Item -ItemType Directory -Force -Path $directory | Out-Null
    }

    $managed = [ordered]@{
        TEMP                           = $temp
        TMP                            = $temp
        DOTNET_CLI_HOME                = $layout.CacheDotnetHome
        DOTNET_BUNDLE_EXTRACT_BASE_DIR = (Join-Path $temp 'dotnet-bundle')
        NUGET_PACKAGES                 = $layout.CacheNuget
        NUGET_HTTP_CACHE_PATH          = $layout.CacheNugetHttp
        PIP_CACHE_DIR                  = $layout.CachePip
        HF_HOME                        = $layout.CacheHf
        HF_HUB_CACHE                   = (Join-Path $layout.CacheHf 'hub')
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
    if ($IncludeCache -and -not $Force) {
        Write-BuildCacheCost
        throw 'Refusing to clear the cache without -Force. Rerun build/Clear-WorkRoot.ps1 -IncludeCache -Force to pay the re-download cost named above.'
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
    Proves the clear guard refuses the targets that would delete the wrong tree.

.DESCRIPTION
    The clear path is reachable from a command line, so a guard that widened by one branch is
    a delete of the user's repository. The acceptance case is every real clear run.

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
