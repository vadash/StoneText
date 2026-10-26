<#
.SYNOPSIS
    The one validator for every directory of dot-sourced build parts.

.DESCRIPTION
    A build unit that grew past the split threshold becomes a parent script that lists its
    parts and dot-sources them, and a directory of part files. This function is the only
    authority on that list, so the rule is stated once: the listed order is the load order,
    and the directory may hold nothing the list omits.

    It returns the paths instead of dot-sourcing them because a function's dot-source lands in
    the function's own scope, where the parent could never call the part's functions. The
    parent therefore owns one `foreach` over the returned paths, which keeps the definitions
    in the session it is loading for.

    Both directions are validated before any part loads, so a bad list leaves the session
    untouched instead of half-loaded. An unlisted file is a named failure rather than a
    silent omission: a part that never loads surfaces later as a CommandNotFound inside a
    smoke worker or a publish, which is a day of debugging for a one-line mistake.
#>

<#
.SYNOPSIS
    Validates one build unit's part list and returns its parts in load order.

.PARAMETER Directory
    The part directory. It must exist.

.PARAMETER Name
    The part file names, in load order, exactly as they exist on disk.

.OUTPUT
    Absolute part paths in the listed order, for the caller to dot-source.
#>
function Get-BuildPartPath {
    param(
        [Parameter(Mandatory)] [string]$Directory,
        [Parameter(Mandatory)] [string[]]$Name
    )

    if (-not (Test-Path -LiteralPath $Directory -PathType Container)) {
        throw "Build part directory not found: $Directory"
    }
    foreach ($part in $Name) {
        $path = Join-Path $Directory $part
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
            throw "Build part '$part' is listed for $Directory but does not exist: $path"
        }
    }
    foreach ($candidate in @(Get-ChildItem -LiteralPath $Directory -Filter '*.ps1' -File)) {
        if ($Name -notcontains $candidate.Name) {
            throw "Build part file '$($candidate.Name)' exists in $Directory but is not in its list; list it explicitly."
        }
    }
    return , @($Name | ForEach-Object { Join-Path $Directory $_ })
}

<#
.SYNOPSIS
    Proves the loader refuses a list that omits a file and a part that does not exist.

.PARAMETER TempDir
    Scratch directory for the fixture parts; created when missing.
#>
function Invoke-BuildPartsSelfTest {
    param([Parameter(Mandatory)] [string]$TempDir)

    $probe = Join-Path $TempDir ('build-parts-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force -Path $probe | Out-Null
    $lf = [string][char]10
    try {
        Set-Content -LiteralPath (Join-Path $probe 'First.ps1') -Value ('function Get-PartProbeFirst { return "first" }' + $lf) -NoNewline
        Set-Content -LiteralPath (Join-Path $probe 'Second.ps1') -Value ('function Get-PartProbeSecond { return "second" }' + $lf) -NoNewline

        # Listed order is load order, and dot-sourcing here lands the definitions in this scope,
        # which is the same contract the parent scripts rely on.
        foreach ($part in (Get-BuildPartPath -Directory $probe -Name @('First.ps1', 'Second.ps1'))) { . $part }
        if ((Get-PartProbeFirst) -ne 'first' -or (Get-PartProbeSecond) -ne 'second') {
            throw 'Build parts self-test: a listed part did not load.'
        }

        # An unlisted file would silently never load, so the loader refuses it by name.
        Set-Content -LiteralPath (Join-Path $probe 'Unlisted.ps1') -Value ('function Get-PartProbeUnlisted { return "unlisted" }' + $lf) -NoNewline
        $failed = ''
        try { Get-BuildPartPath -Directory $probe -Name @('First.ps1', 'Second.ps1') | Out-Null } catch { $failed = [string]$_.Exception.Message }
        if ($failed -notlike '*Unlisted.ps1*is not in its list*') {
            throw "Build parts self-test: an unlisted part file was not refused by name. Got: '$failed'"
        }
        Remove-Item -LiteralPath (Join-Path $probe 'Unlisted.ps1')

        # A listed part that is absent names the part and the directory.
        $failed = ''
        try { Get-BuildPartPath -Directory $probe -Name @('First.ps1', 'Absent.ps1') | Out-Null } catch { $failed = [string]$_.Exception.Message }
        if ($failed -notlike '*Absent.ps1*does not exist*') {
            throw "Build parts self-test: an absent listed part was not refused by name. Got: '$failed'"
        }

        Write-Host 'Build parts self-test passed: the loader refuses an unlisted file and an absent listed part by name.'
    } finally {
        if (Test-Path -LiteralPath $probe) { Remove-Item -LiteralPath $probe -Recurse -Force }
    }
}
