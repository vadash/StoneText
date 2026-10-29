<#
.SYNOPSIS
    The named-step helpers every entry point prints with and every bounded child runs through.

.DESCRIPTION
    Invoke-Checks and Invoke-Build share one banner and one child-run factory, so a step fails the
    same way whichever entry point started it. The runner is build/core/ProcessRunner.ps1: a finite
    positive deadline and kill-on-close job ownership, so expiry terminates the whole process tree
    and is a named failure before any success path can run.

    Stream capture is never optional: a failing child must leave its real stdout and stderr on disk
    under .work/scratch/checks and echo them into the failure message, or the console lies by
    silence.
#>

<#
.SYNOPSIS
    Prints a step banner and runs the step in the caller's session.

.PARAMETER Name
    The step name shown in the banner.

.PARAMETER Action
    The work to run.
#>
function Invoke-Step {
    param([Parameter(Mandatory)] [string]$Name, [Parameter(Mandatory)] [scriptblock]$Action)
    Write-Host "==> $Name"
    & $Action
}

<#
.SYNOPSIS
    Runs one bounded child through the process runner and fails the step on a nonzero exit.

.PARAMETER Name
    The step name, also the default capture file stem.

.PARAMETER FilePath
    The executable to start.

.PARAMETER ArgumentList
    Its arguments.

.PARAMETER DeadlineSeconds
    The hard wall-clock deadline. There is no unbounded form.

.PARAMETER WorkingDirectory
    The child's working directory.

.PARAMETER StdoutFile
    Capture path. Defaults to <scratch>/checks/<Name>.out.

.PARAMETER StderrFile
    Capture path. Defaults to <scratch>/checks/<Name>.err.

.OUTPUT
    The runner result, so the caller can read the captured stdout.
#>
function Invoke-ToolStep {
    param(
        [Parameter(Mandatory)] [string]$Name,
        [Parameter(Mandatory)] [string]$FilePath,
        [string[]]$ArgumentList,
        [Parameter(Mandatory)] [int]$DeadlineSeconds,
        [string]$WorkingDirectory,
        [string]$StdoutFile,
        [string]$StderrFile
    )

    $capture = if ($script:BuildHarness) { $script:BuildHarness.Layout.ScratchChecks } else { $PSScriptRoot }
    if (-not $StdoutFile) { $StdoutFile = Join-Path $capture "$Name.out" }
    if (-not $StderrFile) { $StderrFile = Join-Path $capture "$Name.err" }
    Write-Host "==> $Name"
    $result = Invoke-TreeProcess -FilePath $FilePath -ArgumentList $ArgumentList `
        -WorkingDirectory $WorkingDirectory -DeadlineSeconds $DeadlineSeconds `
        -StdoutFile:$StdoutFile -StderrFile:$StderrFile
    if ($result.ExitCode -ne 0) {
        $diagnostics = (Format-RunnerDiagnostics 'stdout' $result.StdOut) + (Format-RunnerDiagnostics 'stderr' $result.StdErr)
        throw "Step '$Name' failed with exit code $($result.ExitCode).$diagnostics`nCaptured output: $StdoutFile and $StderrFile"
    }
    return $result
}
