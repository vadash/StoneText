<#
.SYNOPSIS
    The one build kit shared by Fetch, Assemble, Publish, Test, and the pre-push hook.

.DESCRIPTION
    Every build entry point dot-sources this file. It owns the work layout, the tool environment,
    the bounded child runner, the robocopy rule, and the ready markers, so no entry point
    re-derives any of them.

    The build trusts the cache: a fetch unit is skipped only when its marker records the current
    input hash and its final artifact exists, and a child's exit code plus one artifact existing
    at the end are the only checks. A suspected corruption is answered by deleting .work and
    fetching again, never by a hash, size, or manifest gate.

    TEMP/TMP is redirected inside .work before ProcessRunner's Add-Type compiles, because the
    compiler writes a scratch file through the host's temp path. Every later variable is
    redirected by Initialize-BuildEnv before the first child starts.

    Every child runs through core/ProcessRunner.ps1 with a finite wall-clock deadline and
    kill-on-close job ownership; expiry is a named failure, never an unbounded wait.
#>

$script:BuildKitRoot = $PSScriptRoot

# The minimum host: everything here is written for PowerShell 7.4 or later, so the guard runs
# before any part loads. Windows PowerShell 5.1 is never a fallback.
$script:BuildKitMinimumPowerShellVersion = [version]'7.4'
if ($PSVersionTable.PSEdition -ne 'Core' -or $PSVersionTable.PSVersion -lt $script:BuildKitMinimumPowerShellVersion) {
    throw ("StoneText build requires PowerShell 7.4 or later; this host is {0} {1}." -f
        $PSVersionTable.PSEdition, $PSVersionTable.PSVersion)
}

# The one publish triple. The runtime version is pinned so the self-contained publish does not
# drift with a machine-wide runtime patch.
$script:BuildRuntimeVersion = '10.0.13'
$script:BuildRuntimeIdentifier = 'win-x64'
$script:BuildConfiguration = 'Release'
# The portable folder carries no version, so a version change never forces a relink.
$script:BuildPortableFolder = "StoneText-$($script:BuildRuntimeIdentifier)"

# Assemble plus the Publish it calls share one wall-clock budget, and every robocopy keeps its own
# finite deadline.
$script:BuildAssembleBudgetSeconds = 1200
$script:BuildRobocopyDeadlineSeconds = 600

# The bootstrap redirect must happen before ProcessRunner's Add-Type compiles.
$script:BuildKitBootstrapTemp = Join-Path (Split-Path -Parent $PSScriptRoot) '.work/scratch/tmp/buildkit'
New-Item -ItemType Directory -Force -Path $script:BuildKitBootstrapTemp | Out-Null
$env:TEMP = $script:BuildKitBootstrapTemp
$env:TMP = $script:BuildKitBootstrapTemp
$script:BuildKitTemp = $script:BuildKitBootstrapTemp

. (Join-Path $PSScriptRoot 'core/ProcessRunner.ps1')
. (Join-Path $PSScriptRoot 'core/Download.ps1')
. (Join-Path $PSScriptRoot 'core/HardLinks.ps1')

# The host executable for spawning another PowerShell (smoke worker mode). Written as a function
# because a git client or a scheduled task can start the parent from a different install root.
function Get-PowerShellHostPath {
    param([string]$ProcessPath, [string]$InstallRoot)

    if (-not $PSBoundParameters.ContainsKey('ProcessPath')) { $ProcessPath = [Environment]::ProcessPath }
    if (-not $PSBoundParameters.ContainsKey('InstallRoot')) { $InstallRoot = $PSHOME }
    if ($ProcessPath -and (Test-Path -LiteralPath $ProcessPath -PathType Leaf)) { return $ProcessPath }
    $candidate = Join-Path $InstallRoot 'pwsh.exe'
    if (Test-Path -LiteralPath $candidate -PathType Leaf) { return $candidate }
    throw "No PowerShell host found: '$ProcessPath' and '$candidate' are both absent."
}

<#
.SYNOPSIS
    Read-only description of the repository work layout.

.OUTPUT
    pscustomobject with Repo, Work, Cache, the cache children, Scratch, Temp, Portable,
    PortableState, and Generation. Temp is the shared scratch/tmp root; Initialize-BuildEnv
    replaces it with the calling entry point's own directory.
#>
function Get-BuildLayout {
    [OutputType([pscustomobject])]
    param()

    $repo = Split-Path -Parent $script:BuildKitRoot
    $work = Join-Path $repo '.work'
    $cache = Join-Path $work 'cache'
    $scratch = Join-Path $work 'scratch'
    $portable = Join-Path $work 'portable'
    return [pscustomobject]@{
        Repo           = $repo
        Work           = $work
        Cache          = $cache
        CacheDownloads = Join-Path $cache 'downloads'
        CacheVendor    = Join-Path $cache 'vendor'
        CachePython    = Join-Path $cache 'python'
        CacheWorker    = Join-Path $cache 'worker'
        Scratch        = $scratch
        Temp           = Join-Path $scratch 'tmp'
        Portable       = $portable
        PortableState  = Join-Path $portable '.state'
        Generation     = Join-Path $cache '.generation'
    }
}

<#
.SYNOPSIS
    Creates the work layout and redirects every tool cache, home, and temp variable into it.

.PARAMETER EntryPoint
    The calling entry point. It selects the per-entry-point temp directory scratch/tmp/<name>.

.OUTPUT
    The layout object with Temp set to the per-entry-point directory.
#>
function Initialize-BuildEnv {
    [OutputType([pscustomobject])]
    param([Parameter(Mandatory = $true)] [string]$EntryPoint)

    $layout = Get-BuildLayout
    $temp = Join-Path $layout.Temp $EntryPoint
    $cache = $layout.Cache

    $dotnetHome = Join-Path $cache 'dotnet-home'
    $nuget = Join-Path $cache 'nuget'
    $nugetHttp = Join-Path $cache 'nuget-http'
    $pip = Join-Path $cache 'pip'
    $hfHome = Join-Path $cache 'hf'
    $hfHub = Join-Path $hfHome 'hub'
    $bundleExtract = Join-Path $temp 'dotnet-bundle'

    # cache/worker is deliberately not created here: Invoke-Fetch's one-time migration moves a
    # legacy scratch/worker-bundle to that path only while it is absent.
    foreach ($directory in @(
            $layout.Work, $cache, $layout.CacheDownloads, $layout.CacheVendor, $layout.CachePython,
            $layout.Scratch, $temp, $layout.Portable, $layout.PortableState,
            (Join-Path $cache '.state'), $dotnetHome, $nuget, $nugetHttp, $pip, $hfHome, $hfHub,
            $bundleExtract
        )) {
        New-Item -ItemType Directory -Force -Path $directory | Out-Null
    }

    $env:TEMP = $temp
    $env:TMP = $temp
    $env:DOTNET_CLI_HOME = $dotnetHome
    $env:DOTNET_BUNDLE_EXTRACT_BASE_DIR = $bundleExtract
    $env:NUGET_PACKAGES = $nuget
    $env:NUGET_HTTP_CACHE_PATH = $nugetHttp
    $env:PIP_CACHE_DIR = $pip
    $env:HF_HOME = $hfHome
    $env:HF_HUB_CACHE = $hfHub

    $script:BuildKitTemp = $temp
    $result = $layout | Select-Object *
    $result.Temp = $temp
    return $result
}

# Formats a captured stream as a bounded tail for a failure message. The whole capture stays in
# the entry point's temp files; the message only carries the signal.
function Format-BuildChildTail {
    param(
        [string]$StdOut,
        [string]$StdErr,
        [int]$MaxChars = 2000
    )

    $parts = @()
    foreach ($pair in @(
            @{ Label = 'stdout'; Text = $StdOut }
            @{ Label = 'stderr'; Text = $StdErr }
        )) {
        $text = [string]$pair.Text
        if ([string]::IsNullOrWhiteSpace($text)) { continue }
        $text = $text.Trim()
        if ($text.Length -gt $MaxChars) { $text = $text.Substring($text.Length - $MaxChars) }
        $parts += ("{0} tail:`n{1}" -f $pair.Label, $text)
    }
    if ($parts.Count -eq 0) { return '' }
    return "`n" + ($parts -join "`n")
}

<#
.SYNOPSIS
    Runs one child with a hard deadline and throws on a nonzero exit with the output tail.

.PARAMETER Name
    The step name used in the failure text and the default capture file names.

.PARAMETER FilePath
    The executable to start.

.PARAMETER ArgumentList
    Arguments passed to the child.

.PARAMETER WorkingDirectory
    The child's working directory.

.PARAMETER DeadlineSeconds
    The finite wall-clock deadline; expiry kills the whole tree and is a named failure.

.PARAMETER StdoutFile
    Where captured stdout lands. Defaults to <entry temp>/<Name>.out.

.PARAMETER StderrFile
    Where captured stderr lands. Defaults to <entry temp>/<Name>.err.
#>
function Invoke-Child {
    [OutputType([pscustomobject])]
    param(
        [Parameter(Mandatory = $true)] [string]$Name,
        [Parameter(Mandatory = $true)] [string]$FilePath,
        [string[]]$ArgumentList = @(),
        [string]$WorkingDirectory,
        [Parameter(Mandatory = $true)] [ValidateRange(1, [int]::MaxValue)] [int]$DeadlineSeconds,
        [string]$StdoutFile,
        [string]$StderrFile
    )

    $safeName = ($Name -replace '[^A-Za-z0-9._-]', '_')
    if (-not $StdoutFile) { $StdoutFile = Join-Path $script:BuildKitTemp "$safeName.out" }
    if (-not $StderrFile) { $StderrFile = Join-Path $script:BuildKitTemp "$safeName.err" }

    $result = Invoke-TreeProcess -FilePath $FilePath -ArgumentList $ArgumentList `
        -WorkingDirectory $WorkingDirectory -DeadlineSeconds $DeadlineSeconds `
        -StdoutFile $StdoutFile -StderrFile $StderrFile

    if ($result.ExitCode -ne 0) {
        throw ("{0} failed with exit code {1}.{2}" -f
            $Name, $result.ExitCode, (Format-BuildChildTail -StdOut $result.StdOut -StdErr $result.StdErr))
    }
    return $result
}

<#
.SYNOPSIS
    Runs one robocopy pass and fails on exit code 8 or higher.

.DESCRIPTION
    Robocopy reports 0-7 as success (files copied, extras deleted, mismatches seen), so only 8 and
    above are failures. The runner still owns the deadline.

.PARAMETER Name
    The step name used in the failure text and the capture file names.

.PARAMETER Source
    The robocopy source directory.

.PARAMETER Destination
    The robocopy destination directory.

.PARAMETER ArgumentList
    Robocopy switches; /MIR is supplied by the caller.

.PARAMETER DeadlineSeconds
    The finite wall-clock deadline for the whole pass.

.PARAMETER WorkingDirectory
    The child's working directory.
#>
function Invoke-Robocopy {
    param(
        [Parameter(Mandatory = $true)] [string]$Name,
        [Parameter(Mandatory = $true)] [string]$Source,
        [Parameter(Mandatory = $true)] [string]$Destination,
        [string[]]$ArgumentList = @(),
        [Parameter(Mandatory = $true)] [ValidateRange(1, [int]::MaxValue)] [int]$DeadlineSeconds,
        [string]$WorkingDirectory
    )

    $safeName = ($Name -replace '[^A-Za-z0-9._-]', '_')
    $result = Invoke-TreeProcess -FilePath 'robocopy' -ArgumentList (@($Source, $Destination) + @($ArgumentList)) `
        -WorkingDirectory $WorkingDirectory -DeadlineSeconds $DeadlineSeconds `
        -StdoutFile (Join-Path $script:BuildKitTemp "$safeName.out") `
        -StderrFile (Join-Path $script:BuildKitTemp "$safeName.err")

    if ($result.ExitCode -ge 8) {
        throw ("robocopy {0} failed with exit code {1}.{2}" -f
            $Name, $result.ExitCode, (Format-BuildChildTail -StdOut $result.StdOut -StdErr $result.StdErr))
    }
}

<#
.SYNOPSIS
    Removes every child of a root with one robocopy /MIR pass from an empty stage.

.DESCRIPTION
    The root itself stays; only its contents are removed. One mirror pass from an empty directory
    is the whole delete, so there is no per-entry walk and no partial-delete loop. /XJ keeps the
    pass from traversing junctions and deleting their targets; -ExcludeDirs keeps named children
    (and everything under them) in place.

.PARAMETER Root
    The directory whose children are removed. It is created when absent.

.PARAMETER ExcludeDirs
    Directory names (or absolute paths) to leave untouched, relative to Root when not rooted.
#>
function Remove-BuildChildren {
    param(
        [Parameter(Mandatory = $true)] [string]$Root,
        [string[]]$ExcludeDirs = @()
    )

    if (-not (Test-Path -LiteralPath $Root)) {
        New-Item -ItemType Directory -Force -Path $Root | Out-Null
        return
    }

    $stage = Join-Path $script:BuildKitTemp ('empty-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force -Path $stage | Out-Null
    $arguments = @('/MIR', '/XJ', '/NFL', '/NDL', '/NJH', '/NJS', '/NP', '/R:1', '/W:1')
    $excludedPaths = [System.Collections.Generic.List[string]]::new()
    foreach ($exclude in @($ExcludeDirs)) {
        if ([string]::IsNullOrWhiteSpace([string]$exclude)) { continue }
        $path = if ([System.IO.Path]::IsPathRooted([string]$exclude)) {
            [string]$exclude
        } else {
            Join-Path $Root ([string]$exclude)
        }
        $excludedPaths.Add([System.IO.Path]::GetFullPath($path).TrimEnd('\'))
        $arguments += @('/XD', $path)
    }
    try {
        # robocopy /XJ still purges through a junction on Windows, so remove reparse points
        # (junctions and symlinks) first: deleting the link leaves the target untouched.
        foreach ($item in @(Get-ChildItem -LiteralPath $Root -Recurse -Force -ErrorAction SilentlyContinue)) {
            if (-not ($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint)) { continue }
            $full = [System.IO.Path]::GetFullPath($item.FullName)
            $skip = $false
            foreach ($excludedPath in $excludedPaths) {
                if ($full.Equals($excludedPath, [System.StringComparison]::OrdinalIgnoreCase) -or
                    $full.StartsWith($excludedPath + '\', [System.StringComparison]::OrdinalIgnoreCase)) {
                    $skip = $true
                    break
                }
            }
            if ($skip) { continue }
            if ($item.PSIsContainer) {
                [System.IO.Directory]::Delete($item.FullName, $false)
            } else {
                [System.IO.File]::Delete($item.FullName)
            }
        }
        Invoke-Robocopy -Name 'clear' -Source $stage -Destination $Root `
            -ArgumentList $arguments `
            -DeadlineSeconds $script:BuildRobocopyDeadlineSeconds | Out-Null
    } finally {
        if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
    }
}

<#
.SYNOPSIS
    Compresses a directory's files with NTFS WOF through compact.exe.

.DESCRIPTION
    Runs compact.exe through the bounded child runner with a finite deadline. By default /s
    recurses through the directory; -TopLevelOnly compacts only the files directly in Path so an
    incremental publish stays fast without rescanning the hard-linked runtime and model trees.
    New files never inherit compression, so every materializing writer compacts after staging.

.PARAMETER Path
    The directory whose files are compressed.

.PARAMETER Algorithm
    The WOF algorithm: xpress4k, xpress8k (default), xpress16k, or lzx.

.PARAMETER TopLevelOnly
    Compacts only files directly in Path instead of recursing.

.PARAMETER DeadlineSeconds
    The finite wall-clock deadline for the compact.exe child.
#>
function Invoke-BuildCompact {
    param(
        [Parameter(Mandatory = $true)] [string]$Path,
        [ValidateSet('xpress4k', 'xpress8k', 'xpress16k', 'lzx')] [string]$Algorithm = 'xpress8k',
        [switch]$TopLevelOnly,
        [ValidateRange(1, [int]::MaxValue)] [int]$DeadlineSeconds = 600
    )

    if (-not (Test-Path -LiteralPath $Path -PathType Container)) { return }
    if ($TopLevelOnly) {
        Invoke-Child -Name 'compact' -FilePath 'compact.exe' `
            -ArgumentList @('/c', '/i', '/q', "/exe:$Algorithm") `
            -WorkingDirectory $Path -DeadlineSeconds $DeadlineSeconds | Out-Null
    } else {
        Invoke-Child -Name 'compact' -FilePath 'compact.exe' `
            -ArgumentList @('/c', "/s:$Path", '/i', '/q', "/exe:$Algorithm") `
            -DeadlineSeconds $DeadlineSeconds | Out-Null
    }
}

<#
.SYNOPSIS
    Reads a ready marker, or returns $null when it is absent or unreadable.

.PARAMETER Path
    The marker file. An unreadable marker is a cache miss, never a failed build.
#>
function Get-BuildReady {
    param([Parameter(Mandatory = $true)] [string]$Path)

    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { return $null }
    try {
        return Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json
    } catch {
        return $null
    }
}

<#
.SYNOPSIS
    Writes a ready marker as UTF-8 JSON with LF line endings.

.PARAMETER Path
    The marker file; its directory is created when missing.

.PARAMETER Content
    The object to serialize. Defaults to an empty object.
#>
function Set-BuildReady {
    param(
        [Parameter(Mandatory = $true)] [string]$Path,
        $Content
    )

    $directory = Split-Path -Parent $Path
    if ($directory -and -not (Test-Path -LiteralPath $directory)) {
        New-Item -ItemType Directory -Force -Path $directory | Out-Null
    }
    if ($null -eq $Content) { $Content = [ordered]@{} }
    $json = $Content | ConvertTo-Json -Depth 8
    [System.IO.File]::WriteAllText($Path, ($json -replace "`r`n", "`n"),
        [System.Text.UTF8Encoding]::new($false))
}

