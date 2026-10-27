<#
.SYNOPSIS
    Reports or refuses oversized C# and PowerShell source files.

.DESCRIPTION
    A file past its extension's error threshold fails the run; a file past the warn threshold
    is reported by name on every run. The thresholds differ by language because the two kinds
    of file carry different amounts of ceremony:

      .ps1  error 500   a PowerShell unit is a list of functions, so 500 lines is already several
                        units, and the split is mechanical: parts directory plus a listed loader.
      .cs   error 1000  a C# split costs a real seam decision: a partial part, an extracted type
                        with a constructor to thread, or a helper that must stay private. 500 is
                        still the target, but a file that cannot be split without inventing a seam
                        is allowed to reach 1000 before it fails the run.

    The warn threshold is 500 for both. It is printed, never enforced: a long file is a review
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
    '.ps1' = 500
    '.cs'  = 1000
}

# Past this many lines a file is reported; past its extension's threshold the run fails.
$script:SourceSizeWarnLines = 500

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

<#
.SYNOPSIS
    Proves each extension's threshold fails only its own kind, and that one over its limit is
    what fails the run.

.NOTES
    The fixture writes one PowerShell file just over its own limit, one C# file between the two
    limits, and one C# file past its limit, then proves the middle file is only reported while
    both others behave by their own extension.
#>
function Invoke-SourceSizeSelfTest {
    param([Parameter(Mandatory)] [string]$TempDir)

    $probe = Join-Path $TempDir ('source-size-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force -Path $probe | Out-Null
    try {
        Push-Location $probe
        try {
            & git init --quiet
            $null = New-Item -ItemType Directory -Force -Path 'src'
            $psLimit = Get-SourceSizeErrorLines -Extension '.ps1'
            $csLimit = Get-SourceSizeErrorLines -Extension '.cs'
            Set-Content -LiteralPath 'src/Small.cs' -Value ((1..400) -join "`n") -NoNewline
            Set-Content -LiteralPath 'src/Middle.cs' -Value ((1..900) -join "`n") -NoNewline
            # A PowerShell file one line past its own limit: the gate that was just earned.
            Set-Content -LiteralPath 'src/Long.ps1' -Value ((1..($psLimit + 1)) -join "`n") -NoNewline
            & git add -A
            $null = & git -c user.email=selftest@example.invalid -c user.name=selftest commit --quiet -m fixture

            $oversized = Get-OversizedSourceFile -Repo $probe
            $names = @($oversized | ForEach-Object { $_.path -replace '\\', '/' })
            if ($names.Count -ne 2 -or $names -notcontains 'src/Middle.cs' -or $names -notcontains 'src/Long.ps1') {
                throw "Source-size self-test: expected exactly src/Middle.cs and src/Long.ps1 above the warn threshold; got $($names -join ', ')."
            }
            $middle = @($oversized | Where-Object { $_.path -eq 'src/Middle.cs' })[0]
            if ($middle.error) {
                throw "Source-size self-test: a 900-line C# file was treated as past its $csLimit-line limit."
            }
            $long = @($oversized | Where-Object { $_.path -eq 'src/Long.ps1' })[0]
            if (-not $long.error) {
                throw "Source-size self-test: a PowerShell file at $($psLimit + 1) lines was not past its $psLimit-line limit."
            }

            $failed = $null
            try { Assert-SourceSize -Repo $probe } catch { $failed = [string]$_.Exception.Message }
            if ($null -eq $failed) {
                throw 'Source-size self-test: a file past its extension''s limit did not fail the check.'
            }
            if ($failed -notmatch 'src/Long\.ps1' -or $failed -match 'src/Middle\.cs') {
                throw "Source-size self-test: the failure named the wrong file(s): $failed"
            }

            # The C# limit is the loose one, so a C# file past it fails and names itself.
            Set-Content -LiteralPath 'src/Big.cs' -Value ((1..($csLimit + 1)) -join "`n") -NoNewline
            & git add -A
            $null = & git -c user.email=selftest@example.invalid -c user.name=selftest commit --quiet -m 'add big'
            $failed = $null
            try { Assert-SourceSize -Repo $probe } catch { $failed = [string]$_.Exception.Message }
            if ($failed -notmatch 'src/Big\.cs') {
                throw "Source-size self-test: a C# file past $csLimit lines did not fail naming itself: $failed"
            }

            # An extension with no recorded threshold is a named failure, not a silent pass.
            $failed = $null
            try { Get-SourceSizeErrorLines -Extension '.psm1' } catch { $failed = [string]$_.Exception.Message }
            if ($failed -notlike '*no error threshold*') {
                throw "Source-size self-test: an unrecorded extension did not fail by name. Got: '$failed'"
            }
        } finally { Pop-Location }
    } finally {
        if (Test-Path -LiteralPath $probe) { Remove-Item -LiteralPath $probe -Recurse -Force }
    }
}
