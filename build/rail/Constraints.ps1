<#
.SYNOPSIS
    True when every package the constraints file pins is present in the vendor tree at that
    exact version.

.DESCRIPTION
    The resolve step used to skip on one guard folder, so a vendor tree missing any other
    pinned package (or carrying the wrong version) was reused silently. The constraints file
    names the tested set, so its satisfied state is the only honest skip signal.

.PARAMETER Vendor
    The resolved vendor tree.

.PARAMETER ConstraintsFile
    The pinned requirements file (name==version lines; comments and blanks ignored).
#>
function Test-WorkerRuntimeConstraintsSatisfied {
    param(
        [Parameter(Mandatory)] [string]$Vendor,
        [Parameter(Mandatory)] [string]$ConstraintsFile
    )

    if (-not (Test-Path -LiteralPath $Vendor -PathType Container)) { return $false }
    if (-not (Test-Path -LiteralPath $ConstraintsFile -PathType Leaf)) { return $false }

    $distInfos = @(Get-ChildItem -LiteralPath $Vendor -Directory -Filter '*.dist-info' -Force |
            ForEach-Object { $_.Name })
    foreach ($line in @(Get-Content -LiteralPath $ConstraintsFile)) {
        $trimmed = $line.Trim()
        if (-not $trimmed -or $trimmed.StartsWith('#')) { continue }
        if ($trimmed -notmatch '^(?<name>[A-Za-z0-9][A-Za-z0-9._-]*)==(?<version>[0-9][^;\s]*)$') {
            return $false
        }
        $expected = ($matches['name'] -replace '-', '_') + '-' + $matches['version'] + '.dist-info'
        $present = @($distInfos | Where-Object { [string]::Equals($_, $expected, [System.StringComparison]::OrdinalIgnoreCase) })
        if ($present.Count -eq 0) { return $false }
    }
    return $true
}
