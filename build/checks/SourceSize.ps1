<#
.SYNOPSIS
    Reports or refuses oversized C# and PowerShell source files.

.DESCRIPTION
    A file past its extension's error threshold fails the run; a file past the warn threshold
    is reported by name on every run. The error threshold is 1500 for both extensions, and each
    kind of file earned the same number for its own reason:

      .ps1  error 1500  a PowerShell unit is a list of functions, so 750 lines is already several
                        units, and the split is mechanical: parts directory plus a listed loader.
      .cs   error 1500  a C# split costs a real seam decision: a partial part, an extracted type
                        with a constructor to thread, or a helper that must stay private. 750 is
                        still the target, but a file that cannot be split without inventing a seam
                        is allowed to reach 1500 before it fails the run.

    The warn threshold is 750 for both. It is printed, never enforced: a long file is a review
    prompt, not a defect.

    Counted from the working tree, at the same physical-line rule LineCount.ps1 uses (newline
    count plus a final unterminated line), so the two reports never disagree.

    No baseline: a recorded list of offenders lets a 499-line file grow to 1900 in silence, and
    the count today is small enough to read.
#>

# A file is counted when it is tracked and carries one of these extensions, and each one fails
# the run past its own threshold.
$script:SourceSizeExtensions = @('.cs', '.ps1')
$script:SourceSizeErrorLinesByExtension = @{
    '.ps1' = 1500
    '.cs'  = 1500
}

# Past this many lines a file is reported; past its extension's threshold the run fails.
$script:SourceSizeWarnLines = 750

<#
.SYNOPSIS
    The line count at which a file of this extension stops being reviewable.

.PARAMETER Extension
    The file's extension, with the dot. Defaults to PowerShell.

.OUTPUT
    [int]. The pre-commit hook reads the threshold from here so there is one table.
#>
function Get-SourceSizeErrorLines {
    param([string]$Extension = '.ps1')

    $key = $Extension.ToLowerInvariant()
    if (-not $script:SourceSizeErrorLinesByExtension.ContainsKey($key)) {
        throw "Source size: no error threshold is recorded for '$Extension'."
    }
    return $script:SourceSizeErrorLinesByExtension[$key]
}

<#
.SYNOPSIS
    The physical-line count of bytes already read: the same rule Get-SourceSizeLineCount uses.

.PARAMETER Bytes
    File content.

.OUTPUT
    [int], 0 for empty content.
#>
function Get-ByteLineCount {
    param([Parameter(Mandatory)] [AllowEmptyCollection()] [byte[]]$Bytes)

    if ($Bytes.Length -eq 0) { return 0 }
    $count = 0
    foreach ($value in $Bytes) {
        if ($value -eq 10) { $count++ }
    }
    if ($Bytes[$Bytes.Length - 1] -ne 10) { $count++ }
    return $count
}

<#
.SYNOPSIS
    One tracked file's line count.

.PARAMETER Path
    The file.

.OUTPUT
    [int], 0 for an empty file.
#>
function Get-SourceSizeLineCount {
    param([Parameter(Mandatory)] [string]$Path)

    return Get-ByteLineCount -Bytes ([System.IO.File]::ReadAllBytes($Path))
}

<#
.SYNOPSIS
    Every tracked oversized file, largest first.

.PARAMETER Repo
    Repository root.

.OUTPUT
    Records of { path; lines; error; limit }, one per file past the warn threshold, where
    `error` says whether the file is past its own extension's threshold and `limit` is that
    threshold.
#>
function Get-OversizedSourceFile {
    param([Parameter(Mandatory)] [string]$Repo)

    $pattern = @($script:SourceSizeExtensions | ForEach-Object { "*$_" })
    $tracked = & git -C $Repo ls-files -- $pattern
    if ($LASTEXITCODE -ne 0) {
        throw "git ls-files failed in $Repo with exit $LASTEXITCODE."
    }
    $oversized = foreach ($relative in @($tracked | Where-Object { $_ })) {
        $path = Join-Path $Repo ($relative -replace '/', '\')
        $lines = Get-SourceSizeLineCount -Path $path
        if ($lines -gt $script:SourceSizeWarnLines) {
            $limit = Get-SourceSizeErrorLines -Extension ([System.IO.Path]::GetExtension($relative))
            [pscustomobject]@{ path = $relative; lines = $lines; error = ($lines -gt $limit); limit = $limit }
        }
    }
    return , @($oversized | Sort-Object -Property lines -Descending)
}

<#
.SYNOPSIS
    Fails on any file past its extension's error threshold and prints every file past the warn
    threshold.

.PARAMETER Repo
    Repository root.
#>
function Assert-SourceSize {
    param([Parameter(Mandatory)] [string]$Repo)

    $oversized = Get-OversizedSourceFile -Repo $Repo
    if ($oversized.Count -eq 0) {
        Write-Host "Source size: no file exceeds $script:SourceSizeWarnLines lines."
        return
    }
    foreach ($file in @($oversized | Where-Object { -not $_.error })) {
        Write-Host ("  warning: {0} is {1} lines (split it below {2})" -f $file.path, $file.lines, $script:SourceSizeWarnLines)
    }
    $over = @($oversized | Where-Object { $_.error })
    if ($over.Count -gt 0) {
        $lines = $over | ForEach-Object { '  {0} is {1} lines (limit {2})' -f $_.path, $_.lines, $_.limit }
        throw ("{0} source file(s) exceed their extension's line limit:`n{1}" -f $over.Count, ($lines -join "`n"))
    }
    Write-Host ("Source size: {0} file(s) above {1} lines, none above their extension's limit." -f
        $oversized.Count, $script:SourceSizeWarnLines)
}
