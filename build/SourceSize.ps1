<#
.SYNOPSIS
    Reports or refuses oversized C# and PowerShell source files.

.DESCRIPTION
    A file past the warn threshold is reported by name on every run; a file past the error
    threshold fails the run. The two thresholds are deliberately far apart: 500 lines asks the
    author to split, 2000 lines says the file has stopped being reviewable.

    Counted from the working tree, at the same physical-line rule LineCount.ps1 uses (newline
    count plus a final unterminated line), so the two reports never disagree.

    No baseline: a recorded list of offenders lets a 499-line file grow to 1900 in silence, and
    the count today is small enough to read.
#>

# A file is counted when it is tracked and carries one of these extensions.
$script:SourceSizeExtensions = @('.cs', '.ps1')

# Past this many lines a file is reported; past the error threshold the run fails.
$script:SourceSizeWarnLines = 500
$script:SourceSizeErrorLines = 2000

<#
.SYNOPSIS
    The line count at which a file stops being reviewable.

.OUTPUT
    [int]. The pre-commit hook reads the threshold from here so there is one number.
#>
function Get-SourceSizeErrorLines {
    return $script:SourceSizeErrorLines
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
    Records of { path; lines }, one per file past the warn threshold.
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
            [pscustomobject]@{ path = $relative; lines = $lines }
        }
    }
    return , @($oversized | Sort-Object -Property lines -Descending)
}

<#
.SYNOPSIS
    Fails on any file past the error threshold and prints every file past the warn threshold.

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
    $over = @($oversized | Where-Object { $_.lines -gt $script:SourceSizeErrorLines })
    $warn = @($oversized | Where-Object { $_.lines -le $script:SourceSizeErrorLines })
    foreach ($file in $warn) {
        Write-Host ("  warning: {0} is {1} lines (split it below {2})" -f $file.path, $file.lines, $script:SourceSizeWarnLines)
    }
    if ($over.Count -gt 0) {
        $lines = $over | ForEach-Object { '  {0} is {1} lines' -f $_.path, $_.lines }
        throw ("{0} source file(s) exceed {1} lines:`n{2}" -f $over.Count, $script:SourceSizeErrorLines, ($lines -join "`n"))
    }
    Write-Host ("Source size: {0} file(s) above {1} lines, none above {2}." -f
        $warn.Count, $script:SourceSizeWarnLines, $script:SourceSizeErrorLines)
}

<#
.SYNOPSIS
    Proves the two thresholds are distinct and that the error threshold is what fails.

.NOTES
    The fixture writes one file under the warn threshold, one between, and one past the error
    threshold, then proves the middle file is only reported and the last one fails by name.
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
            Set-Content -LiteralPath 'src/Small.cs' -Value ((1..400) -join "`n") -NoNewline
            Set-Content -LiteralPath 'src/Middle.cs' -Value ((1..900) -join "`n") -NoNewline
            Set-Content -LiteralPath 'src/Big.ps1' -Value ((1..2100) -join "`n") -NoNewline
            & git add -A
            $null = & git -c user.email=selftest@example.invalid -c user.name=selftest commit --quiet -m fixture
            $oversized = Get-OversizedSourceFile -Repo $probe
            $names = @($oversized | ForEach-Object { $_.path -replace '\\', '/' })
            if ($names.Count -ne 2 -or $names -notcontains 'src/Middle.cs' -or $names -notcontains 'src/Big.ps1') {
                throw "Source-size self-test: expected exactly src/Middle.cs and src/Big.ps1 above the warn threshold; got $($names -join ', ')."
            }
            $failed = $null
            try { Assert-SourceSize -Repo $probe } catch { $failed = [string]$_.Exception.Message }
            if ($null -eq $failed) {
                throw "Source-size self-test: a file past the error threshold did not fail the check."
            }
            if ($failed -notmatch 'src/Big\.ps1' -or $failed -match 'src/Middle\.cs') {
                throw "Source-size self-test: the failure named the wrong file(s): $failed"
            }
        } finally { Pop-Location }
    } finally {
        if (Test-Path -LiteralPath $probe) { Remove-Item -LiteralPath $probe -Recurse -Force }
    }
}
