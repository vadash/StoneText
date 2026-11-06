<#
.SYNOPSIS
    The one RECORD rule: how a RECORD entry resolves against the vendored packages root, and how
    the launcher rows are stripped from it.

.DESCRIPTION
    Shared by the worker runtime rail and the staging passes, so the --target prefix rule and the
    launcher strip each exist once. Both owners dot-source this file; it defines functions only
    and emits nothing at load.
#>

# The prefix a RECORD's relative entries resolve against, mirroring the vendoring rule: for
# --target installs a leading "../../" denotes the packages root itself, and any remaining
# parent segment escapes and is refused.
function Resolve-BundleRecordTarget {
    param([Parameter(Mandatory)] [string]$PackagesRoot, [Parameter(Mandatory)] [string]$Relative)

    $stripped = $Relative -replace '^(?:[.][.][/\\])+', ''
    if (($stripped -split '[\\/]') -contains '..') {
        throw "RECORD entry $Relative escapes the vendored packages root: $PackagesRoot"
    }
    return [System.IO.Path]::GetFullPath((Join-Path ([System.IO.Path]::GetFullPath($PackagesRoot)) $stripped))
}

# True when a RECORD row's relative path names a console-script launcher: pip writes those
# beside a --target install, under bin/ (Scripts/ on some schemes), and each launcher embeds an
# absolute interpreter path.
function Test-BundleLauncherRecordPath {
    param([Parameter(Mandatory)] [string]$Relative)

    $stripped = ($Relative -replace '^(?:[.][.][/\\])+', '') -replace '\\', '/'
    return [bool]($stripped -match '^(?:bin|Scripts)/')
}

# Drops the console-script launchers pip writes beside a --target install, and the RECORD rows
# that name them. A launcher embeds the absolute path of the interpreter that installed it, so a
# shipped tree carrying one would differ on every machine. The embeddable runtime launches
# python.exe directly and never runs those launchers, so dropping them leaves only wheel bytes.
# Returns how many RECORD rows were dropped.
function Remove-VendoredConsoleScripts {
    param([Parameter(Mandatory)] [string]$PackagesRoot)

    $rootFull = [System.IO.Path]::GetFullPath($PackagesRoot)
    $dropped = 0
    foreach ($dist in @(Get-ChildItem -LiteralPath $rootFull -Directory -Force -Filter '*.dist-info')) {
        $recordPath = Join-Path $dist.FullName 'RECORD'
        if (-not (Test-Path -LiteralPath $recordPath -PathType Leaf)) { continue }
        $kept = [System.Collections.Generic.List[string]]::new()
        foreach ($line in @(Get-Content -LiteralPath $recordPath)) {
            if (-not $line.Trim()) { continue }
            if (Test-BundleLauncherRecordPath -Relative ($line -split ',', 2)[0]) { $dropped++; continue }
            $kept.Add($line)
        }
        [System.IO.File]::WriteAllText($recordPath, (($kept -join "`n") + "`n"), [System.Text.UTF8Encoding]::new($false))
    }
    $scripts = Join-Path $rootFull 'bin'
    if (Test-Path -LiteralPath $scripts) { Remove-Item -LiteralPath $scripts -Recurse -Force }
    return $dropped
}

