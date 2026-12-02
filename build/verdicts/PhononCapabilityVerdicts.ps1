<#
.SYNOPSIS
    Verdicts for the CUDA Phonon desktop-smoke scenarios.
#>

# CudaSynthesis: one staged app copy is launched with phonon.device = cuda, the book is analyzed
# offline, cast to staged Phonon voices, and converted. Each criterion below is a fact a seam test
# cannot see: this machine's GPU name, driver, and compute capability; the CUDA component's own
# reported version line; the ptts child the app actually started from the CUDA component's folder;
# and the device the frozen synthesis plan names. The device-selection branch and the
# capability comparison are covered by their unit tests, so the verdict reads only what the run
# recorded.
function Invoke-CudaSynthesisVerdict {
    param($Evidence, $Failed)
    $steps = $Evidence.steps

    $gpu = Get-VerdictStep -Steps $steps -Name 'gpu'
    $worker = Get-VerdictStep -Steps $steps -Name 'worker'
    $appExit = Get-VerdictStep -Steps $steps -Name 'app-exit'
    $export = Get-VerdictStep -Steps $steps -Name 'export'

    # ---- The machine answered with a card above the runtime's compute-capability floor. ----
    Add-VerdictFailure -Failed $Failed -Name 'gpu.exitCode' `
        -Condition ($null -ne $gpu -and $null -ne $gpu.exitCode -and [int]$gpu.exitCode -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'gpu.name' `
        -Condition ($null -ne $gpu -and -not [string]::IsNullOrWhiteSpace([string]$gpu.name))
    Add-VerdictFailure -Failed $Failed -Name 'gpu.driverVersion' `
        -Condition ($null -ne $gpu -and -not [string]::IsNullOrWhiteSpace([string]$gpu.driverVersion))
    $capability = $null
    if ($null -ne $gpu -and -not [string]::IsNullOrWhiteSpace([string]$gpu.capability)) {
        try { $capability = [version][string]$gpu.capability } catch { $capability = $null }
    }
    Add-VerdictFailure -Failed $Failed -Name 'gpu.capability' `
        -Condition ($null -ne $capability -and $capability -ge [version]'8.0')

    # ---- The worker finished and the app exited cleanly. ----
    Add-VerdictFailure -Failed $Failed -Name 'worker.ok' `
        -Condition ($null -ne $worker -and [bool]$worker.ok)
    Add-VerdictFailure -Failed $Failed -Name 'app-exit.exitCode' `
        -Condition ($null -ne $appExit -and $null -ne $appExit.exitCode -and [int]$appExit.exitCode -eq 0)

    $workerSteps = @()
    if ($null -ne $worker) { $workerSteps = @($worker.steps) }
    $cudaComponent = Get-VerdictStep -Steps $workerSteps -Name 'cuda-component'
    $children = Get-VerdictStep -Steps $workerSteps -Name 'children'
    $synthesisDevice = Get-VerdictStep -Steps $workerSteps -Name 'synthesis-device'
    $conversion = Get-VerdictStep -Steps $workerSteps -Name 'conversion-status'
    $committed = Get-VerdictStep -Steps $workerSteps -Name 'committed-chunks'

    # ---- The staged CUDA component reported its pinned version line and no error. ----
    Add-VerdictFailure -Failed $Failed -Name 'cuda-component.id' `
        -Condition ($null -ne $cudaComponent -and [string]$cudaComponent.id -eq 'cuda')
    Add-VerdictFailure -Failed $Failed -Name 'cuda-component.executablePresent' `
        -Condition ($null -ne $cudaComponent -and [bool]$cudaComponent.executablePresent)
    $reportedLine = ''
    $pinnedLine = ''
    if ($null -ne $cudaComponent) {
        $reportedLine = ([string]$cudaComponent.reportedLine).Trim()
        $pinnedLine = ([string]$cudaComponent.pinnedLine).Trim()
    }
    Add-VerdictFailure -Failed $Failed -Name 'cuda-component.reportedLine' `
        -Condition (-not [string]::IsNullOrEmpty($reportedLine) -and $reportedLine -eq $pinnedLine)
    Add-VerdictFailure -Failed $Failed -Name 'cuda-component.error' `
        -Condition ($null -ne $cudaComponent -and [string]::IsNullOrEmpty([string]$cudaComponent.error))

    # ---- The conversion started the CUDA component's own speech tool, not the CPU one. ----
    $cudaDirectory = if ($null -ne $cudaComponent) { [string]$cudaComponent.directory } else { '' }
    $cudaToolSeen = $false
    if ($null -ne $children -and -not [string]::IsNullOrEmpty($cudaDirectory)) {
        foreach ($observation in @($children.observed)) {
            if ($null -eq $observation -or [string]$observation.role -ne 'ptts') { continue }
            $executable = [string]$observation.executable
            if ($executable.StartsWith($cudaDirectory, [System.StringComparison]::OrdinalIgnoreCase)) {
                $cudaToolSeen = $true
                break
            }
        }
    }
    Add-VerdictFailure -Failed $Failed -Name 'children.cudaTool' -Condition $cudaToolSeen

    # ---- The frozen synthesis plan, the status line, and the committed chunks agree on Phonon. ----
    Add-VerdictFailure -Failed $Failed -Name 'synthesis-device.device' `
        -Condition ($null -ne $synthesisDevice -and
        [string]::Equals([string]$synthesisDevice.device, 'cuda', [System.StringComparison]::OrdinalIgnoreCase))
    $statusText = if ($null -ne $conversion) { [string]$conversion.statusText } else { '' }
    Add-VerdictFailure -Failed $Failed -Name 'conversion-status.statusText' `
        -Condition ($statusText.StartsWith('Book complete:', [System.StringComparison]::Ordinal))
    $chunkProviders = @()
    if ($null -ne $committed -and $null -ne $committed.providers) { $chunkProviders = @($committed.providers) }
    $allPhonon = $chunkProviders.Count -ge 1 -and
    @($chunkProviders | Where-Object { [string]$_ -ne 'phonon' }).Count -eq 0
    Add-VerdictFailure -Failed $Failed -Name 'committed-chunks.providers' -Condition $allPhonon
    $partFileNames = @()
    if ($null -ne $export -and $null -ne $export.partFileNames) { $partFileNames = @($export.partFileNames) }
    Add-VerdictFailure -Failed $Failed -Name 'export.partFileNames' -Condition ($partFileNames.Count -ge 1)
}
