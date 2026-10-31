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
    # Strings unroll, which is what every caller wants: `@(Get-StagedPath ...)` re-wraps them.
    # The comma-wrapped form used for object arrays would hand back one nested array instead.
    return @($paths | Where-Object { $_ })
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

    # checkout-index writes the index blob with no text translation. A captured stdout stream
    # would arrive through the runner's text decoder, which turns every LF into CRLF and makes
    # Invoke-Formatter refuse the mixed result; the file on disk is the staged bytes exactly.
    $scratch = Join-Path $TempDir ('blob-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force -Path $scratch | Out-Null
    $result = Invoke-TreeProcess -FilePath 'git' `
        -ArgumentList @('checkout-index', '--force', "--prefix=$scratch/", '--', $Path) `
        -WorkingDirectory $Repo -DeadlineSeconds 120
    if ($result.ExitCode -ne 0) {
        throw "git checkout-index '$Path' failed with exit $($result.ExitCode)."
    }
    try {
        $written = Join-Path $scratch ($Path -replace '/', '\')
        if (-not (Test-Path -LiteralPath $written -PathType Leaf)) {
            throw "git checkout-index wrote no blob for '$Path' under $scratch."
        }
        return , [System.IO.File]::ReadAllBytes($written)
    } finally {
        Remove-Item -LiteralPath $scratch -Recurse -Force -ErrorAction SilentlyContinue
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
    } finally {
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
        # The staged bytes are what the commit takes, so the line endings the file already
        # carries are preserved by decoding and never round-tripping, and a byte-order mark is
        # stripped because the repository's PowerShell carries none.
        $hasBom = Test-Utf8Mark -Bytes $staged
        $offset = if ($hasBom) { 3 } else { 0 }
        $text = [System.Text.Encoding]::UTF8.GetString($staged, $offset, $staged.Length - $offset)
        $formatted = Get-FormattedText -Text $text -Settings $Settings
        if ($formatted -eq $text -and -not $hasBom) { continue }

        $bytes = [System.Text.Encoding]::UTF8.GetBytes($formatted)
        # Asked before the index moves: once the blob is replaced the index differs from every
        # working copy, so the same question afterwards always answers yes.
        $worktreeClean = -not (Test-UnstagedChange -Repo $Repo -Path $path)
        Set-IndexBlobBytes -Repo $Repo -Path $path -Bytes $bytes -TempDir $TempDir
        # Only a file whose working copy still matched the old blob is rewritten on disk; a
        # developer's unstaged edits are never touched.
        if ($worktreeClean) {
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
        # The copy keeps the original file name under its own root: a rule that names the file
        # in its message then names the file the developer is looking at.
        $root = Join-Path $TempDir ('lint-' + [Guid]::NewGuid().ToString('N'))
        $copy = Join-Path $root ($path -replace '/', '\')
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $copy) | Out-Null
        [System.IO.File]::WriteAllBytes($copy, $staged)
        try {
            foreach ($finding in (Invoke-ScriptAnalyzer -Path $copy -Settings $Settings -Severity Warning, Error)) {
                $findings.Add(('  {0}({1}): {2} {3}' -f $path, $finding.Line, $finding.RuleName, $finding.Message))
            }
        } finally {
            Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
    if ($findings.Count -gt 0) {
        throw ("{0} PowerShell lint finding(s) in the staged files:`n{1}" -f $findings.Count, ($findings -join "`n"))
    }
}

<#
.SYNOPSIS
    Refuses a staged C# or PowerShell file past its own extension's source-size error threshold.

.DESCRIPTION
    The staged blob is counted, not the working tree: a commit takes the staged bytes, and a
    file that is 1100 lines in the index is oversized no matter what the working copy says. A
    PowerShell file answers to 500 lines and a C# file to 1000, so the same commit can carry a
    900-line C# file and must not carry a long PowerShell one.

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

    $over = [System.Collections.Generic.List[string]]::new()
    foreach ($path in @(Get-StagedPath -Repo $Repo | Where-Object { $_ -match '\.cs$|\.ps(m)?1$' })) {
        $bytes = Get-IndexBlobBytes -Repo $Repo -Path $path -TempDir $TempDir
        $lines = Get-ByteLineCount -Bytes $bytes
        # Each kind of file answers to its own threshold, so a 600-line C# file is still fine
        # while a 600-line PowerShell file is not.
        $limit = Get-SourceSizeErrorLines -Extension ([System.IO.Path]::GetExtension($path))
        if ($lines -gt $limit) {
            $over.Add(('  {0} is {1} lines (limit {2})' -f $path, $lines, $limit))
        }
    }
    if ($over.Count -gt 0) {
        throw ("{0} staged file(s) exceed their extension's line limit:`n{1}" -f $over.Count, ($over -join "`n"))
    }
}

<#
.SYNOPSIS
    Proves the rejections the pre-commit gate exists to make, on one throwaway repository.

.DESCRIPTION
    Four blocks, one defect class each: a staged file the formatter would change, a staged file
    the linter refuses, a staged blob past the size threshold, and a partially staged file whose
    unstaged half must never be committed or overwritten. The gate's acceptance is proven by the
    real runs that use it, so nothing here asserts the shape of the formatted output.

    The caller imports the pinned PSScriptAnalyzer first: the formatter and the linter both
    resolve rules from it, and a self-test that fetched it would make Verify's first step depend
    on the network.

.PARAMETER TempDir
    Scratch directory for the fixture repository.
#>
function Invoke-HookSelfTest {
    param([Parameter(Mandatory)] [string]$TempDir)

    $probe = Join-Path $TempDir ('hook-' + [Guid]::NewGuid().ToString('N'))
    $blobs = Join-Path $TempDir ('hook-blobs-' + [Guid]::NewGuid().ToString('N'))
    $settings = Join-Path $PSScriptRoot 'PSScriptAnalyzerSettings.psd1'
    $utf8 = [System.Text.UTF8Encoding]::new($false)
    New-Item -ItemType Directory -Force -Path $probe, $blobs | Out-Null

    $write = {
        param([string]$Name, [string]$Text)
        [System.IO.File]::WriteAllText((Join-Path $probe $Name), $Text, $utf8)
    }

    try {
        & git -C $probe init --quiet
        & git -C $probe config user.email selftest@example.invalid
        & git -C $probe config user.name selftest
        # The probe proves byte fidelity through checkout-index, which applies working-tree eol
        # rules: on a machine with core.autocrlf=true the blob comes back CRLF and the capture
        # looks translated. The probe states its own rule instead of inheriting the machine's.
        & git -C $probe config core.autocrlf false
        & git -C $probe config core.eol lf

        # An unformatted staged file: the whole-tree gate names it, and the hook rewrites the
        # index to the formatted bytes so the commit carries what the gate would accept.
        $unformatted = "function Get-Thing {param(`$x) return `$x}`n"
        & $write -Name 'plain.ps1' -Text $unformatted
        & git -C $probe add plain.ps1
        if ($LASTEXITCODE -ne 0) { throw "Hook self-test: staging plain.ps1 failed." }

        $failed = $null
        try { Assert-PowerShellFormat -Repo $probe -Settings $settings } catch { $failed = [string]$_.Exception.Message }
        if ($null -eq $failed -or $failed -notmatch 'plain\.ps1') {
            throw "Hook self-test: an unformatted file did not fail the format gate naming itself. Got: $failed"
        }
        # No @() around the call: the function returns a preserved array, and wrapping it again
        # would make one nested array instead of the paths.
        $rewritten = Format-StagedPowerShell -Repo $probe -Settings $settings -TempDir $blobs
        if (@($rewritten) -notcontains 'plain.ps1') {
            throw "Hook self-test: the hook did not report rewriting the staged unformatted file. Got: $($rewritten -join ', ')"
        }
        $stagedBytes = Get-IndexBlobBytes -Repo $probe -Path 'plain.ps1' -TempDir $blobs
        if (Test-Utf8Mark -Bytes $stagedBytes) {
            throw 'Hook self-test: the rewritten index blob came back with a byte-order mark.'
        }
        $stagedText = [System.Text.Encoding]::UTF8.GetString($stagedBytes, 0, $stagedBytes.Length)
        if ($stagedText.Contains([char]13)) {
            throw 'Hook self-test: the rewritten index blob came back with CR in it, so the capture translated the bytes.'
        }
        if ($stagedText -eq $unformatted) {
            throw 'Hook self-test: the index still holds the unformatted text.'
        }
        $failed = $null
        try { Assert-PowerShellFormat -Repo $probe -Settings $settings } catch { $failed = [string]$_.Exception.Message }
        if ($null -ne $failed) {
            throw "Hook self-test: the formatted file still fails the format gate. Got: $failed"
        }

        # A stray byte-order mark is a formatting change: the gate strips it from the index, so
        # an editor that defaults to "UTF-8 with BOM" cannot leave one behind in a commit.
        $marked = [System.Text.UTF8Encoding]::new($true)
        [System.IO.File]::WriteAllText((Join-Path $probe 'marked.ps1'), "function Get-Marked { return 1 }`n", $marked)
        & git -C $probe add marked.ps1
        $null = Format-StagedPowerShell -Repo $probe -Settings $settings -TempDir $blobs
        $markedBytes = Get-IndexBlobBytes -Repo $probe -Path 'marked.ps1' -TempDir $blobs
        if (Test-Utf8Mark -Bytes $markedBytes) {
            throw 'Hook self-test: a staged byte-order mark survived the formatter.'
        }
        if ((Get-Content -LiteralPath (Join-Path $probe 'marked.ps1') -Raw) -notmatch 'Get-Marked') {
            throw 'Hook self-test: stripping the mark lost the file content.'
        }
        & git -C $probe reset --quiet marked.ps1
        Remove-Item -LiteralPath (Join-Path $probe 'marked.ps1')

        # A partially staged file: the commit takes the index, the developer's unstaged edit
        # stays in the working copy exactly as written.
        & $write -Name 'partial.ps1' -Text "function Get-A {param(`$x) return `$x}`n"
        & git -C $probe add partial.ps1
        $unstaged = "function Get-A {param(`$x) return `$x}`nWrite-Host 'unstaged'`n"
        & $write -Name 'partial.ps1' -Text $unstaged
        $null = Format-StagedPowerShell -Repo $probe -Settings $settings -TempDir $blobs
        if ([System.IO.File]::ReadAllText((Join-Path $probe 'partial.ps1')) -cne $unstaged) {
            throw 'Hook self-test: the rewrite touched a working copy that had unstaged edits.'
        }
        $committed = [System.Text.Encoding]::UTF8.GetString((Get-IndexBlobBytes -Repo $probe -Path 'partial.ps1' -TempDir $blobs))
        if ($committed.Contains('unstaged')) {
            throw 'Hook self-test: the index took the unstaged half of a partially staged file.'
        }
        & git -C $probe checkout -- partial.ps1
        if ($LASTEXITCODE -ne 0) { throw 'Hook self-test: restoring the working copy failed.' }

        # A lint finding refuses the commit, and the whole-tree gate refuses too.
        & $write -Name 'lint.ps1' -Text "`$Error = 1`n"
        & git -C $probe add lint.ps1
        $failed = $null
        try { Assert-StagedPowerShellLint -Repo $probe -Settings $settings -TempDir $blobs } catch { $failed = [string]$_.Exception.Message }
        if ($null -eq $failed -or $failed -notmatch 'lint\.ps1') {
            throw "Hook self-test: a staged lint finding did not refuse the commit naming its file. Got: $failed"
        }
        $failed = $null
        try { Assert-PowerShellLint -Repo $probe -Settings $settings } catch { $failed = [string]$_.Exception.Message }
        if ($null -eq $failed -or $failed -notmatch 'lint\.ps1') {
            throw "Hook self-test: a tracked lint finding did not fail the whole-tree gate. Got: $failed"
        }

        # The size gate counts the index, not the working copy, and each extension answers to
        # its own limit: a PowerShell file just past 500 refuses while a C# file of the same
        # length staged in the same commit does not.
        $psBig = ((1..((Get-SourceSizeErrorLines -Extension '.ps1') + 1)) -join "`n")
        $csMiddle = ((1..900) -join "`n")
        & $write -Name 'big.ps1' -Text $psBig
        & $write -Name 'middle.cs' -Text $csMiddle
        & git -C $probe add big.ps1 middle.cs
        & $write -Name 'big.ps1' -Text "`$null = 1`n"
        $failed = $null
        try { Assert-StagedSourceSize -Repo $probe -TempDir $blobs } catch { $failed = [string]$_.Exception.Message }
        if ($null -eq $failed -or $failed -notmatch 'big\.ps1') {
            throw "Hook self-test: an oversized staged PowerShell blob did not refuse naming its file. Got: $failed"
        }
        if ($failed -match 'middle\.cs') {
            throw "Hook self-test: a 900-line staged C# file was refused by the PowerShell limit. Got: $failed"
        }
        & git -C $probe reset --quiet big.ps1 middle.cs
        Remove-Item -LiteralPath (Join-Path $probe 'big.ps1'), (Join-Path $probe 'middle.cs')
    } finally {
        Remove-Item -LiteralPath $probe -Recurse -Force -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath $blobs -Recurse -Force -ErrorAction SilentlyContinue
    }
}
