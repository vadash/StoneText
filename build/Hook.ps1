<#
.SYNOPSIS
    Pre-commit gate: format and lint the staged C#/PowerShell, and refuse an oversized file.

.DESCRIPTION
    The hook's subject is the INDEX, not the working tree: a commit takes the staged bytes, so a
    partially staged file must be formatted as staged and its unstaged half must stay unstaged.
    Each staged PowerShell file is therefore formatted from its index blob, written back to the
    index, and copied into the working tree only when the working tree still matched the old
    blob — a developer with unstaged edits never has them overwritten.

    Nothing here downloads: the pinned PSScriptAnalyzer must already be staged by
    `build/Invoke-Checks.ps1 -Mode Verify`. A missing module is a named prerequisite, and a
    commit is refused rather than allowed to land unverified.
#>

<#
.SYNOPSIS
    The staged paths added or modified in this commit, repository-relative with forward slashes.

.PARAMETER Repo
    Repository root.

.OUTPUT
    Paths, or an empty array.
#>
function Get-StagedPath {
    param([Parameter(Mandatory)] [string]$Repo)

    $paths = & git -C $Repo diff --cached --name-only --diff-filter=ACMR
    if ($LASTEXITCODE -ne 0) {
        throw "git diff --cached failed with exit $LASTEXITCODE."
    }
    return , @($paths | Where-Object { $_ })
}

<#
.SYNOPSIS
    Whether a path's working-tree copy differs from its index blob.

.PARAMETER Repo
    Repository root.

.PARAMETER Path
    Repository-relative path.
#>
function Test-UnstagedChange {
    param(
        [Parameter(Mandatory)] [string]$Repo,
        [Parameter(Mandatory)] [string]$Path
    )

    & git -C $Repo diff --quiet -- $Path
    return ($LASTEXITCODE -ne 0)
}

<#
.SYNOPSIS
    One index blob's bytes.

.PARAMETER Repo
    Repository root.

.PARAMETER Path
    Repository-relative path.

.PARAMETER TempDir
    Where the captured bytes are written.

.OUTPUT
    [byte[]], exactly as staged.
#>
function Get-IndexBlobBytes {
    param(
        [Parameter(Mandatory)] [string]$Repo,
        [Parameter(Mandatory)] [string]$Path,
        [Parameter(Mandatory)] [string]$TempDir
    )

    $capture = Join-Path $TempDir ('blob-' + [Guid]::NewGuid().ToString('N'))
    $result = Invoke-TreeProcess -FilePath 'git' -ArgumentList @('cat-file', 'blob', ":$Path") `
        -WorkingDirectory $Repo -DeadlineSeconds 120 -StdoutFile $capture
    if ($result.ExitCode -ne 0) {
        throw "git cat-file blob ':$Path' failed with exit $($result.ExitCode)."
    }
    try {
        return , [System.IO.File]::ReadAllBytes($capture)
    }
    finally {
        Remove-Item -LiteralPath $capture -Force -ErrorAction SilentlyContinue
    }
}

<#
.SYNOPSIS
    Replaces one path's index entry with the given bytes, leaving every other entry alone.

.PARAMETER Repo
    Repository root.

.PARAMETER Path
    Repository-relative path.

.PARAMETER Bytes
    The new content.

.PARAMETER TempDir
    Where the blob is staged before hashing.
#>
function Set-IndexBlobBytes {
    param(
        [Parameter(Mandatory)] [string]$Repo,
        [Parameter(Mandatory)] [string]$Path,
        [Parameter(Mandatory)] [byte[]]$Bytes,
        [Parameter(Mandatory)] [string]$TempDir
    )

    $blob = Join-Path $TempDir ('blob-' + [Guid]::NewGuid().ToString('N'))
    [System.IO.File]::WriteAllBytes($blob, $Bytes)
    try {
        $oid = (& git -C $Repo hash-object -w -- $blob)
        if ($LASTEXITCODE -ne 0) {
            throw "git hash-object failed for '$Path' with exit $LASTEXITCODE."
        }
        # The mode is fixed at 100644: this repository is Windows-only and sets
        # core.filemode=false, so no entry carries an executable bit to preserve.
        & git -C $Repo update-index --cacheinfo "100644,$oid,$Path"
        if ($LASTEXITCODE -ne 0) {
            throw "git update-index failed for '$Path' with exit $LASTEXITCODE."
        }
    }
    finally {
        Remove-Item -LiteralPath $blob -Force -ErrorAction SilentlyContinue
    }
}

<#
.SYNOPSIS
    Formats every staged PowerShell file in the index and reports what changed.

.PARAMETER Repo
    Repository root.

.PARAMETER Settings
    The shared PSScriptAnalyzer settings file.

.PARAMETER TempDir
    Scratch directory for the blobs.

.OUTPUT
    The paths the formatter rewrote.
#>
function Format-StagedPowerShell {
    param(
        [Parameter(Mandatory)] [string]$Repo,
        [Parameter(Mandatory)] [string]$Settings,
        [Parameter(Mandatory)] [string]$TempDir
    )

    $rewritten = [System.Collections.Generic.List[string]]::new()
    $candidates = @(Get-StagedPath -Repo $Repo | Where-Object { $_ -match '\.ps(m)?1$|\.psd1$' })
    foreach ($path in $candidates) {
        $staged = Get-IndexBlobBytes -Repo $Repo -Path $path -TempDir $TempDir
        # The staged bytes are what the commit takes, so the BOM and the line endings the file
        # already carries are preserved by decoding with BOM detection and never round-tripping.
        $hasBom = $staged.Length -ge 3 -and $staged[0] -eq 0xEF -and $staged[1] -eq 0xBB -and $staged[2] -eq 0xBF
        $offset = if ($hasBom) { 3 } else { 0 }
        $text = [System.Text.Encoding]::UTF8.GetString($staged, $offset, $staged.Length - $offset)
        $formatted = Invoke-Formatter -ScriptDefinition $text -Settings $Settings
        if ($formatted -eq $text) { continue }

        $body = [System.Text.Encoding]::UTF8.GetBytes($formatted)
        $bytes = if ($hasBom) { [byte[]](0xEF, 0xBB, 0xBF) + $body } else { $body }
        Set-IndexBlobBytes -Repo $Repo -Path $path -Bytes $bytes -TempDir $TempDir
        # Only a file whose working copy still matched the old blob is rewritten on disk; a
        # developer's unstaged edits are never touched.
        if (-not (Test-UnstagedChange -Repo $Repo -Path $path)) {
            [System.IO.File]::WriteAllBytes((Join-Path $Repo ($path -replace '/', '\')), $bytes)
        }
        $rewritten.Add($path)
        Write-Host "  formatted $path"
    }
    return , $rewritten.ToArray()
}

<#
.SYNOPSIS
    Lints the staged PowerShell files as they will be committed.

.PARAMETER Repo
    Repository root.

.PARAMETER Settings
    The shared PSScriptAnalyzer settings file.

.PARAMETER TempDir
    Scratch directory for the staged copies.
#>
function Assert-StagedPowerShellLint {
    param(
        [Parameter(Mandatory)] [string]$Repo,
        [Parameter(Mandatory)] [string]$Settings,
        [Parameter(Mandatory)] [string]$TempDir
    )

    $findings = [System.Collections.Generic.List[string]]::new()
    foreach ($path in @(Get-StagedPath -Repo $Repo | Where-Object { $_ -match '\.ps(m)?1$|\.psd1$' })) {
        $staged = Get-IndexBlobBytes -Repo $Repo -Path $path -TempDir $TempDir
        $copy = Join-Path $TempDir ('lint-' + [Guid]::NewGuid().ToString('N') + '.ps1')
        [System.IO.File]::WriteAllBytes($copy, $staged)
        try {
            foreach ($finding in (Invoke-ScriptAnalyzer -Path $copy -Settings $Settings -Severity Warning, Error)) {
                $findings.Add(('  {0}({1}): {2} {3}' -f $path, $finding.Line, $finding.RuleName, $finding.Message))
            }
        }
        finally {
            Remove-Item -LiteralPath $copy -Force -ErrorAction SilentlyContinue
        }
    }
    if ($findings.Count -gt 0) {
        throw ("{0} PowerShell lint finding(s) in the staged files:`n{1}" -f $findings.Count, ($findings -join "`n"))
    }
}

<#
.SYNOPSIS
    Refuses a staged C# or PowerShell file past the source-size error threshold.

.DESCRIPTION
    The staged blob is counted, not the working tree: a commit takes the staged bytes, and a
    file that is 2100 lines in the index is oversized no matter what the working copy says.

.PARAMETER Repo
    Repository root.

.PARAMETER TempDir
    Scratch directory for the staged copies.
#>
function Assert-StagedSourceSize {
    param(
        [Parameter(Mandatory)] [string]$Repo,
        [Parameter(Mandatory)] [string]$TempDir
    )

    $errorLines = Get-SourceSizeErrorLines
    $over = [System.Collections.Generic.List[string]]::new()
    foreach ($path in @(Get-StagedPath -Repo $Repo | Where-Object { $_ -match '\.cs$|\.ps(m)?1$' })) {
        $bytes = Get-IndexBlobBytes -Repo $Repo -Path $path -TempDir $TempDir
        $lines = Get-ByteLineCount -Bytes $bytes
        if ($lines -gt $errorLines) {
            $over.Add(('  {0} is {1} lines' -f $path, $lines))
        }
    }
    if ($over.Count -gt 0) {
        throw ("{0} staged file(s) exceed {1} lines:`n{2}" -f $over.Count, $errorLines, ($over -join "`n"))
    }
}
