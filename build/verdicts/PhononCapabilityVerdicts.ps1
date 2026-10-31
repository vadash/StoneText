<#
.SYNOPSIS
    Verdict for the CUDA device-floor desktop-smoke scenario.
#>

# CudaFloor: one staged app copy is launched twice, each launch rewriting its config to the
# selected Phonon device. The CUDA launch must leave the app running long enough for the worker
# to import a book and refresh the catalog, and the casting screen must name the Phonon provider
# unavailable with the required compute capability (8.0) and the value this machine reports. The
# CPU launch then runs the production offline analysis, casts the book to staged Phonon voices,
# and finishes a conversion with exported parts under its own data root. The capability sentence
# is the provider's own declaration (PhononProvider.CapabilityUnavailable), so the criterion
# matches its shape and requires the reported value to sit below the floor rather than restating
# one machine's number.
function Invoke-CudaFloorVerdict {
    param($Evidence, $Failed)
    $steps = $Evidence.steps

    $cudaExit = Get-VerdictStep -Steps $steps -Name 'cuda-exit'
    $cudaWorker = Get-VerdictStep -Steps $steps -Name 'cuda-worker'
    $cpuExit = Get-VerdictStep -Steps $steps -Name 'cpu-exit'
    $cpuWorker = Get-VerdictStep -Steps $steps -Name 'cpu-worker'
    $export = Get-VerdictStep -Steps $steps -Name 'export'

    # ---- The CUDA launch reported the named floor reason and ended cleanly. ----
    Add-VerdictFailure -Failed $Failed -Name 'cuda-worker.ok' `
        -Condition ($null -ne $cudaWorker -and [bool]$cudaWorker.ok)
    Add-VerdictFailure -Failed $Failed -Name 'cuda-exit.exitCode' `
        -Condition ($null -ne $cudaExit -and $null -ne $cudaExit.exitCode -and [int]$cudaExit.exitCode -eq 0)
    $reasonText = ''
    if ($null -ne $cudaWorker) {
        $reason = Get-VerdictStep -Steps @($cudaWorker.steps) -Name 'capability-reason'
        if ($null -ne $reason) { $reasonText = [string]$reason.text }
    }
    $reasonPattern = '^phonon: The CUDA Phonon runtime needs compute capability 8\.0 or newer; '
    $reasonPattern += 'this machine reports (?<found>\d+\.\d+)\.$'
    $reasonMatch = [regex]::Match($reasonText, $reasonPattern)
    $reported = if ($reasonMatch.Success) { [version]$reasonMatch.Groups['found'].Value } else { $null }
    Add-VerdictFailure -Failed $Failed -Name 'cuda-worker.steps.capability-reason.text' `
        -Condition ($reasonMatch.Success -and $reported -lt [version]'8.0')

    # ---- The CPU launch converted the same book with local voices and left exported parts. ----
    Add-VerdictFailure -Failed $Failed -Name 'cpu-worker.ok' `
        -Condition ($null -ne $cpuWorker -and [bool]$cpuWorker.ok)
    Add-VerdictFailure -Failed $Failed -Name 'cpu-exit.exitCode' `
        -Condition ($null -ne $cpuExit -and $null -ne $cpuExit.exitCode -and [int]$cpuExit.exitCode -eq 0)
    $statusText = ''
    $cast = $null
    if ($null -ne $cpuWorker) {
        $cpuSteps = @($cpuWorker.steps)
        $status = Get-VerdictStep -Steps $cpuSteps -Name 'conversion-status'
        if ($null -ne $status) { $statusText = [string]$status.statusText }
        $cast = Get-VerdictStep -Steps $cpuSteps -Name 'cast-roles'
    }
    Add-VerdictFailure -Failed $Failed -Name 'cpu-worker.steps.conversion-status.statusText' `
        -Condition ($statusText.StartsWith('Book complete:', [System.StringComparison]::Ordinal))
    $assignments = @()
    if ($null -ne $cast) {
        $assignments = @(
            $cast.narratorAssignment, $cast.unknownAssignment,
            $cast.fallbackFemaleAssignment, $cast.fallbackMaleAssignment,
            $cast.firstAssignment, $cast.secondAssignment
        )
    }
    Add-VerdictFailure -Failed $Failed -Name 'cpu-worker.steps.cast-roles.assignments' `
        -Condition ($assignments.Count -eq 6 -and
        @($assignments | Where-Object { [string]$_ -notlike '*(phonon)' }).Count -eq 0)
    $partFileNames = @()
    if ($null -ne $export -and $null -ne $export.partFileNames) { $partFileNames = @($export.partFileNames) }
    Add-VerdictFailure -Failed $Failed -Name 'export.partFileNames' `
        -Condition ($partFileNames.Count -ge 1)
}
