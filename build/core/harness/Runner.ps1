<#
.SYNOPSIS
    The SHA-256 helper and the bounded robocopy runner under the one exit-code rule.

.DESCRIPTION
    Loaded fifth by build/BuildHarness.ps1, after build/core/harness/Layout.ps1 (Get-BuildLayout)
    and build/core/harness/Environment.ps1 ($script:BuildHarness) have defined what these two need.

    Invoke-BuildRobocopy reads $script:BuildHarness to place its capture files. The record is
    assigned only by Initialize-BuildHarness, so a caller that never initialized the harness
    still runs; its captures land under the layout's TempRoot instead of a named entry point.
#>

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
