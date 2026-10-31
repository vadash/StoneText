<#
.SYNOPSIS
    Verdict for the CUDA device-floor desktop-smoke scenario.
#>

# CudaFloor: one staged app copy and data root are launched twice, each launch rewriting its
# config to the selected Phonon device. The CUDA launch must leave the app running long enough
# for the worker to import a book and refresh the catalog, and the casting screen must name the
# Phonon provider unavailable with the required compute capability (8.0) and the value this
# machine reports; the CPU launch must run the production offline analysis and finish a
# conversion with exported parts. The two launches share a data root, so the parts the CPU
# conversion writes are the ones counted. The capability text's exact wording is the provider's
# own declaration (PhononProvider.CapabilityUnavailable), so the verdict only requires the
# provider prefix and the floor value rather than restating the sentence.
function Invoke-CudaFloorVerdict {
    param($Evidence, $Failed)
    $steps = $Evidence.steps

    $cudaExit = Get-VerdictStep -Steps $steps -Name 'cuda-exit'
    $cudaWorker = Get-VerdictStep -Steps $steps -Name 'cuda-worker'
    $reason = Get-VerdictStep -Steps $steps -Name 'capability-reason'
    $cpuExit = Get-VerdictStep -Steps $steps -Name 'cpu-exit'
    $cpuWorker = Get-VerdictStep -Steps $steps -Name 'cpu-worker'
    $conversion = Get-VerdictStep -Steps $steps -Name 'cpu-conversion'
    $export = Get-VerdictStep -Steps $steps -Name 'export'

    # ---- The CUDA launch observed the named floor reason and the application ended cleanly. ----
    Add-VerdictFailure -Failed $Failed -Name 'cuda-worker.ok' `
        -Condition ($null -ne $cudaWorker -and [bool]$cudaWorker.ok)
    Add-VerdictFailure -Failed $Failed -Name 'cuda-exit.exitCode' `
        -Condition ($null -ne $cudaExit -and $null -ne $cudaExit.exitCode -and [int]$cudaExit.exitCode -eq 0)
    $reasonText = ''
    if ($null -ne $reason) { $reasonText = [string]$reason.reason }
    Add-VerdictFailure -Failed $Failed -Name 'capability-reason.reason' `
        -Condition ($reasonText.Contains('phonon:') -and $reasonText.Contains('compute capability 8.0'))

    # ---- The CPU launch converted the same book and left exported parts. ----
    Add-VerdictFailure -Failed $Failed -Name 'cpu-worker.ok' `
        -Condition ($null -ne $cpuWorker -and [bool]$cpuWorker.ok)
    Add-VerdictFailure -Failed $Failed -Name 'cpu-exit.exitCode' `
        -Condition ($null -ne $cpuExit -and $null -ne $cpuExit.exitCode -and [int]$cpuExit.exitCode -eq 0)
    $statusText = ''
    if ($null -ne $conversion) { $statusText = [string]$conversion.statusText }
    Add-VerdictFailure -Failed $Failed -Name 'cpu-conversion.statusText' `
        -Condition ($statusText.StartsWith('Book complete:', [System.StringComparison]::Ordinal))
    $partFileNames = @()
    if ($null -ne $export -and $null -ne $export.partFileNames) { $partFileNames = @($export.partFileNames) }
    Add-VerdictFailure -Failed $Failed -Name 'export.partFileNames' `
        -Condition ($partFileNames.Count -ge 1)
}
