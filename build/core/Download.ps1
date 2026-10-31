<#
.SYNOPSIS
    The one downloader: fetch a pinned file into the cache and reuse it only when its bytes match.

.DESCRIPTION
    Every pinned archive, wheel, model and runtime asset lands through this function. A cache hit
    is decided by content, not by presence: a file that is the right size and hash is reused, and
    anything else is fetched again, so a truncated or corrupted cache entry heals itself instead
    of failing every later run with a hash mismatch.

    The transfer is curl behind build/core/ProcessRunner.ps1, so it carries a finite wall-clock
    deadline and a whole-tree kill on expiry like every other child. --max-time is only the
    supplementary in-tool limit; the runner owns the hard deadline.

.PARAMETER Uri
    The URL to fetch.

.PARAMETER Path
    The cache path to write. Its directory is created when missing.

.PARAMETER Label
    What the file is, for the download banner and the failure text.

.PARAMETER Sha256
    The pinned lowercase SHA-256. Verification is skipped only when omitted.

.PARAMETER Bytes
    The pinned byte count. Verification is skipped when negative.

.PARAMETER MaxTimeSeconds
    The in-tool transfer limit; the runner deadline is this plus sixty seconds.

.PARAMETER Retry
    Curl retries for a flaky host. Zero means one attempt.

.PARAMETER Header
    Curl -H lines, for an asset the host serves only to an authorized caller. Empty for a public one.

.OUTPUT
    The absolute cache path, verified against the pin.
#>
function Get-PinnedDownload {
    param(
        [Parameter(Mandatory)] [string]$Uri,
        [Parameter(Mandatory)] [string]$Path,
        [Parameter(Mandatory)] [string]$Label,
        [string]$Sha256,
        [long]$Bytes = -1,
        [int]$MaxTimeSeconds = 1800,
        [int]$Retry = 0,
        [string[]]$Header = @()
    )

    $directory = Split-Path -Parent $Path
    New-Item -ItemType Directory -Force -Path $directory | Out-Null
    if (Test-PinnedDownload -Path $Path -Sha256 $Sha256 -Bytes $Bytes) { return $Path }

    Write-Host "downloading $Label"
    $arguments = @('-L', '--fail', '--silent', '--show-error')
    foreach ($line in @($Header)) {
        if ([string]::IsNullOrWhiteSpace([string]$line)) { continue }
        $arguments += @('-H', [string]$line)
    }
    if ($Retry -gt 0) { $arguments += @('--retry', "$Retry", '--retry-delay', '3') }
    $arguments += @('--max-time', "$MaxTimeSeconds", '-o', "$Path.part", $Uri)
    $curl = Invoke-TreeProcess -FilePath 'curl.exe' -ArgumentList $arguments `
        -WorkingDirectory $directory -DeadlineSeconds ($MaxTimeSeconds + 60)
    if ($curl.ExitCode -ne 0) {
        Remove-Item -LiteralPath "$Path.part" -Force -ErrorAction SilentlyContinue
        throw "download of $Label failed with curl exit $($curl.ExitCode)."
    }
    Move-Item -LiteralPath "$Path.part" -Destination $Path -Force
    Assert-PinnedDownload -Path $Path -Label $Label -Sha256 $Sha256 -Bytes $Bytes
    return $Path
}

<#
.SYNOPSIS
    Reports whether a cached file already matches its pin.

.PARAMETER Path
    The cache path to judge.

.PARAMETER Sha256
    The pinned hash; skipped when empty.

.PARAMETER Bytes
    The pinned byte count; skipped when negative.
#>
function Test-PinnedDownload {
    param(
        [Parameter(Mandatory)] [string]$Path,
        [string]$Sha256,
        [long]$Bytes = -1
    )

    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { return $false }
    if ($Bytes -ge 0 -and [long](Get-Item -LiteralPath $Path).Length -ne $Bytes) { return $false }
    if ($Sha256 -and (Get-BuildSha256 $Path) -ne $Sha256) { return $false }
    return $true
}

<#
.SYNOPSIS
    Fails a cache file that disagrees with its pin, naming both values.

.PARAMETER Path
    The file to judge.

.PARAMETER Label
    What the file is, for the failure text.

.PARAMETER Sha256
    The pinned hash; skipped when empty.

.PARAMETER Bytes
    The pinned byte count; skipped when negative.
#>
function Assert-PinnedDownload {
    param(
        [Parameter(Mandatory)] [string]$Path,
        [Parameter(Mandatory)] [string]$Label,
        [string]$Sha256,
        [long]$Bytes = -1
    )

    if ($Bytes -ge 0) {
        $actualBytes = [long](Get-Item -LiteralPath $Path).Length
        if ($actualBytes -ne $Bytes) {
            throw "Pinned $Label is $actualBytes bytes; expected $Bytes. Delete $Path and rerun."
        }
    }
    if ($Sha256) {
        $actualHash = Get-BuildSha256 $Path
        if ($actualHash -ne $Sha256) {
            throw "Pinned $Label hash mismatch: expected $Sha256, found $actualHash. Delete $Path and rerun."
        }
    }
}
