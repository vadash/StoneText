<#
.SYNOPSIS
    The one downloader: fetch a pinned file into the cache and reuse it when it is already there.

.DESCRIPTION
    Every archive, wheel, model, and runtime asset lands through this function. The build trusts
    the cache: an existing non-empty file is reused, and a missing or empty one is fetched again.
    A partially written transfer never becomes the cache entry because curl writes a .part file
    that is moved into place only after a zero exit.

    The transfer is curl behind build/core/ProcessRunner.ps1, so it carries a finite wall-clock
    deadline and a whole-tree kill on expiry. --max-time is only the supplementary in-tool limit;
    the runner owns the hard deadline. Curl retries a flaky host five times with a three-second
    delay, including transport-level errors.

.PARAMETER Uri
    The URL to fetch.

.PARAMETER Path
    The cache path to write. Its directory is created when missing.

.PARAMETER Label
    What the file is, for the banner and the failure text.

.PARAMETER Header
    Curl -H lines, for an asset the host serves only to an authorized caller.

.PARAMETER MaxTimeSeconds
    The in-tool transfer limit; the runner deadline is this plus sixty seconds.

.OUTPUT
    The cache path.
#>
function Get-BuildDownload {
    param(
        [Parameter(Mandatory = $true)] [string]$Uri,
        [Parameter(Mandatory = $true)] [string]$Path,
        [Parameter(Mandatory = $true)] [string]$Label,
        [string[]]$Header = @(),
        [int]$MaxTimeSeconds = 1800
    )

    if ((Test-Path -LiteralPath $Path -PathType Leaf) -and (Get-Item -LiteralPath $Path).Length -gt 0) {
        return $Path
    }

    $directory = Split-Path -Parent $Path
    New-Item -ItemType Directory -Force -Path $directory | Out-Null

    Write-Host "downloading $Label"
    $arguments = @('-L', '--fail', '--silent', '--show-error', '--retry', '5', '--retry-delay', '3', '--retry-all-errors')
    foreach ($line in @($Header)) {
        if ([string]::IsNullOrWhiteSpace([string]$line)) { continue }
        $arguments += @('-H', [string]$line)
    }
    $arguments += @('--max-time', "$MaxTimeSeconds", '-o', "$Path.part", $Uri)

    try {
        Invoke-Child -Name "download-$Label" -FilePath 'curl.exe' -ArgumentList $arguments `
            -WorkingDirectory $directory -DeadlineSeconds ($MaxTimeSeconds + 60) | Out-Null
    } catch {
        Remove-Item -LiteralPath "$Path.part" -Force -ErrorAction SilentlyContinue
        throw
    }

    Move-Item -LiteralPath "$Path.part" -Destination $Path -Force | Out-Null
    return $Path
}
