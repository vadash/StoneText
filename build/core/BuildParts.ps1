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
