<#
.SYNOPSIS
    The one SDK range rule shared by the checks gate and the bundle manifest.

.DESCRIPTION
    The build accepts any .NET 10 SDK at or above the tested floor, never one exact patch
    (ADR-0010). global.json selects the SDK; this module judges the version the host reports.
    Both callers route here, so a floor change is one edit.
#>

<#
.SYNOPSIS
    Judges whether a version is a .NET 10 SDK at or above the minimum.

.PARAMETER Version
    The version the host reported.

.PARAMETER Minimum
    The tested floor.

.OUTPUT
    True for major 10 at or above Minimum. False for every other version, including malformed input.
#>
function Test-BuildSdkVersion {
    param([Parameter(Mandatory)] [string]$Version, [Parameter(Mandatory)] [string]$Minimum)

    try {
        $actual = [version]$Version
        $floor = [version]$Minimum
    } catch {
        return $false
    }
    return ($actual.Major -eq 10) -and ($actual -ge $floor)
}

<#
.SYNOPSIS
    Refuses an SDK outside the accepted range, naming the version found and the floor.

.PARAMETER Context
    The gate that is checking, so the failure names what refused.
#>
function Assert-BuildSdkVersion {
    param(
        [Parameter(Mandatory)] [string]$Version,
        [Parameter(Mandatory)] [string]$Minimum,
        [Parameter(Mandatory)] [string]$Context
    )

    if (Test-BuildSdkVersion -Version $Version -Minimum $Minimum) { return }
    throw "$Context requires .NET SDK 10.x at or above $Minimum; found '$Version'."
}
