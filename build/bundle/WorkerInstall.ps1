<#
.SYNOPSIS
    Loads the worker staging modules: the pins, the staging passes, the runtime specs, the RECORD
    rule and the assembly rail.

.DESCRIPTION
    Loaded by build/Invoke-Fetch.ps1 (the download units) and build/Invoke-Assemble.ps1 (the
    staging passes). It never emits anything at load.

    The parts live in build/bundle/worker-install, build/bundle/rail and build/bundle itself and
    are listed below in load order. This file is the unit callers dot-source; nothing outside it
    needs to know the parts exist.
#>

foreach ($part in @('Pins.ps1', 'Stage.ps1')) {
    . (Join-Path (Join-Path $PSScriptRoot 'worker-install') $part)
}

. (Join-Path $PSScriptRoot 'WorkerRuntimes.ps1')
. (Join-Path $PSScriptRoot 'PackageRecord.ps1')

foreach ($part in @('Templates.ps1', 'Plan.ps1', 'Assembly.ps1')) {
    . (Join-Path (Join-Path $PSScriptRoot 'rail') $part)
}

# Pins.ps1          Get-WorkerPins, Get-WorkerDownloadUnits, Install-WorkerDownloadUnit
# Stage.ps1         Install-WorkerBuildPython, Install-WorkerRuntimeUnit, Install-WorkerModelsUnit,
#                   Copy-WorkerSources, Write-WorkerManifest
# WorkerRuntimes.ps1 Get-WorkerRuntimeSpecs
# PackageRecord.ps1 Resolve-BundleRecordTarget, Test-BundleLauncherRecordPath,
#                   Remove-VendoredConsoleScripts
# Templates.ps1     Expand-WorkerRuntimeTemplate, Expand-WorkerRuntimeList
# Plan.ps1          Get-WorkerRuntimePlan
# Assembly.ps1      Invoke-WorkerRuntimeAssembly
