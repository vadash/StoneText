<#
.SYNOPSIS
    Assembles the pinned worker bundles and records the worker manifest.

.DESCRIPTION
    Loaded by build/Invoke-Build.ps1 and, for Get-WorkerPins, by build/Invoke-Checks.ps1.
    It never emits anything at load.

    The parts live in build/bundle/worker-install and are listed below in load order. This file is the unit
    callers dot-source; nothing outside it needs to know the parts exist.
#>

# The part-list validator lives with the harness, which every caller loads first. A bare
# dot-source of this file (a load check) has not, so load it here too: it defines functions only,
# and loading it twice changes nothing.
if (-not (Get-Command Get-BuildPartPath -ErrorAction SilentlyContinue)) {
    . (Join-Path $PSScriptRoot '../core/BuildParts.ps1')
}

foreach ($part in (Get-BuildPartPath -Directory (Join-Path $PSScriptRoot 'worker-install') -Name @(
            'Pins.ps1',
            'Stage.ps1'
        ))) { . $part }

# Pins.ps1   Get-WorkerPins, Get-WorkerPinnedDownloads
# Stage.ps1  Test-WorkerBundleStaged, Install-WorkerBundle
