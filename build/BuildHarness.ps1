<#
.SYNOPSIS
    One build harness shared by the three build entry points: build/Invoke-Checks.ps1,
    build/Invoke-WorkerBundle.ps1, and build/smoke/Invoke-DesktopSmoke.ps1.

.DESCRIPTION
    Exactly one implementation owns the work root, the tool environment, the SHA-256 helper and the
    robocopy exit-code rule. The shared runners dot-source here in order: ProcessRunner,
    EvidenceRecorder, Verdicts, UiaDriver, BuildParts, BuildHarnessSelfTest. The harness bodies live
    in build/harness and load through that same loader, so this file stays the unit callers dot-source.

    .work/cache survives scratch clears (downloads, pip, hf, nuget, nuget-http, dotnet-home,
    python, vendor, vendor-edge); .work/scratch is deleted on demand (checks, release, worker-bundle,
    smoke, test-run, probe, containment, obj, bin, agent, tmp/<entry point>). Every entry point calls
    Initialize-BuildHarness first: it migrates legacy .work paths, creates the managed directories and
    redirects every tool cache, home and temp variable into the two roots before any child starts.
    Every clear is one robocopy /MIR pass from .work/.clear, after the Assert-BuildClearTarget guards.
#>

# The minimum host: every script in this tree is written for PowerShell 7.4 or later, so the guard
# runs before anything else loads; a 5.1 run would otherwise fail as a parse error in a part file.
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

# Add-Type in the runner compiles in memory on 7, but TEMP/TMP is redirected first anyway so a
# tool's scratch file still lands inside the work root.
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

# The harness bodies, in load order: the layout every part reads, the guarded clears over it, the
# initializer that assigns $script:BuildHarness, the clear self-test, then the helpers that read it.
foreach ($part in (Get-BuildPartPath -Directory (Join-Path $PSScriptRoot 'harness') -Name @(
            'Layout.ps1',
            'Clear.ps1',
            'Environment.ps1',
            'SelfTest.ps1',
            'Runner.ps1'
        ))) { . $part }
