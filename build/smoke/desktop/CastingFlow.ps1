<#
.SYNOPSIS
    The casting-flow phase drivers: the click-wait idiom every casting flow repeats,
    grouped by the invariant each phase proves so the flows stay a sequence of calls.

.DESCRIPTION
    The bodies live in build/smoke/desktop/CastingFlow/ and load in dependency order; each part is
    dot-sourced here so its functions land in the session that calls them, and no part emits
    anything at load. Later slices (Manual, Mixed, Recovery) add further part files in the same
    directory; list each new part below in load order. Like the other desktop parts the parts
    close over the worker session's $driver.
#>

# The parts are listed through the one build loader. It is loaded on demand because a plain
# dot-source of this file may run before build/BuildKit.ps1 has loaded it.
if (-not (Get-Command Get-BuildPartPath -ErrorAction SilentlyContinue)) {
    . (Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'core/BuildParts.ps1')
}

foreach ($part in (Get-BuildPartPath -Directory (Join-Path $PSScriptRoot 'CastingFlow') -Name @(
            'Automatic.ps1',
            'CarryOver.ps1',
            'Manual.ps1',
            'Mixed.ps1'
        ))) { . $part }
# Automatic.ps1  Wait-CastingRandomizeOffer, Get-CastingPromisedCount, Get-CastingChangedRoles,
#                Set-CastingStaticVoice, and the six automatic-casting phases the CastingAutomatic
#                flow calls in order
# Manual.ps1      the six manual-casting phases the CastingManual flow calls in order
# CarryOver.ps1  the seven carry-over phases the CarryOverSurface flow calls in order
# Mixed.ps1      the six mixed-provider phases the MixedProviders flow calls in order
