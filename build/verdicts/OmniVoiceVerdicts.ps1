<#
.SYNOPSIS
    Verdict for the OmniVoiceSynthesis desktop-smoke scenario.
#>

# OmniVoiceSynthesis: one staged app copy is launched against the pinned CUDA-only OmniVoice
# runtime, the book is analyzed offline, and the narrator, unknown speaker, and both characters
# take distinct designed voices while both fallback rows stay empty. Each criterion below is a
# fact a seam test cannot see: this machine's GPU name, driver, and compute capability; the
# catalog-derived labels the casting screen reported; the device and runtime revision the frozen
# synthesis plan carries; the committed native audio the app wrote; the single resident worker
# process the conversion started; and the same runtime's own one-chunk measurement of this
# machine. The catalog rule, the cast readiness rule, the resident protocol, and the retry policy
# are covered by their seam tests, so the verdict reads only what the run recorded.
function Invoke-OmniVoiceSynthesisVerdict {
    param($Evidence, $Failed)
    $steps = $Evidence.steps

    $gpu = Get-VerdictStep -Steps $steps -Name 'gpu'
    $worker = Get-VerdictStep -Steps $steps -Name 'worker'
    $appExit = Get-VerdictStep -Steps $steps -Name 'app-exit'
    $synthCheck = Get-VerdictStep -Steps $steps -Name 'synth-check'
    $export = Get-VerdictStep -Steps $steps -Name 'export'

    # ---- The machine answered nvidia-smi with a card this provider runs on. ----
    Add-VerdictFailure -Failed $Failed -Name 'gpu.exitCode' `
        -Condition ($null -ne $gpu -and $null -ne $gpu.exitCode -and [int]$gpu.exitCode -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'gpu.name' `
        -Condition ($null -ne $gpu -and -not [string]::IsNullOrWhiteSpace([string]$gpu.name))
    Add-VerdictFailure -Failed $Failed -Name 'gpu.driverVersion' `
        -Condition ($null -ne $gpu -and -not [string]::IsNullOrWhiteSpace([string]$gpu.driverVersion))
    Add-VerdictFailure -Failed $Failed -Name 'gpu.capability' `
        -Condition ($null -ne $gpu -and -not [string]::IsNullOrWhiteSpace([string]$gpu.capability))

    # ---- The worker finished and the app exited cleanly. ----
    Add-VerdictFailure -Failed $Failed -Name 'worker.ok' `
        -Condition ($null -ne $worker -and [bool]$worker.ok)
    Add-VerdictFailure -Failed $Failed -Name 'app-exit.exitCode' `
        -Condition ($null -ne $appExit -and $null -ne $appExit.exitCode -and [int]$appExit.exitCode -eq 0)

    $workerSteps = @()
    if ($null -ne $worker) { $workerSteps = @($worker.steps) }
    $castReady = Get-VerdictStep -Steps $workerSteps -Name 'cast-ready'
    $castRoles = Get-VerdictStep -Steps $workerSteps -Name 'cast-roles'
    $synthesisDevice = Get-VerdictStep -Steps $workerSteps -Name 'synthesis-device'
    $conversion = Get-VerdictStep -Steps $workerSteps -Name 'conversion-status'
    $committed = Get-VerdictStep -Steps $workerSteps -Name 'committed-chunks'
    $resident = Get-VerdictStep -Steps $workerSteps -Name 'resident-worker'

    # ---- The cast holds four distinct designed speaking voices and both fallback rows. ----
    $readinessText = if ($null -ne $castReady) { [string]$castReady.readinessText } else { '' }
    Add-VerdictFailure -Failed $Failed -Name 'cast-ready.readinessText' `
        -Condition ($readinessText -eq 'The cast is ready.')
    $assignments = @()
    $voiceIds = @()
    if ($null -ne $castRoles) {
        if ($null -ne $castRoles.assignments) { $assignments = @($castRoles.assignments) }
        if ($null -ne $castRoles.voiceIds) { $voiceIds = @($castRoles.voiceIds) }
    }
    $labelsCarryProvider = $assignments.Count -eq 4 -and
    @($assignments | Where-Object {
            -not (([string]$_).EndsWith(' (omnivoice)', [System.StringComparison]::Ordinal) -or
                ([string]$_).Contains('OmniVoice-', [System.StringComparison]::Ordinal))
        }).Count -eq 0
    Add-VerdictFailure -Failed $Failed -Name 'cast-roles.assignments' -Condition $labelsCarryProvider
    $distinctVoiceIds = @($voiceIds | Sort-Object -Unique)
    Add-VerdictFailure -Failed $Failed -Name 'cast-roles.voiceIds' `
        -Condition ($voiceIds.Count -eq 4 -and $distinctVoiceIds.Count -eq 4)

    # ---- The frozen plan names the provider's own device and runtime revision. ----
    $providerId = if ($null -ne $synthesisDevice) { [string]$synthesisDevice.providerId } else { '' }
    $device = if ($null -ne $synthesisDevice) { [string]$synthesisDevice.device } else { '' }
    $runtimeRevision = if ($null -ne $synthesisDevice) { [string]$synthesisDevice.runtimeRevision } else { '' }
    Add-VerdictFailure -Failed $Failed -Name 'synthesis-device.providerId' `
        -Condition ($providerId -eq 'omnivoice')
    Add-VerdictFailure -Failed $Failed -Name 'synthesis-device.device' `
        -Condition ([string]::Equals($device, 'cuda', [System.StringComparison]::OrdinalIgnoreCase))
    Add-VerdictFailure -Failed $Failed -Name 'synthesis-device.runtimeRevision' `
        -Condition (-not [string]::IsNullOrWhiteSpace($runtimeRevision))

    # ---- The conversion completed a planned chunk set and committed native audio. ----
    $statusText = if ($null -ne $conversion) { [string]$conversion.statusText } else { '' }
    Add-VerdictFailure -Failed $Failed -Name 'conversion-status.statusText' `
        -Condition ($statusText.StartsWith('Book complete:', [System.StringComparison]::Ordinal))
    $snapshotChunkCount = if ($null -ne $conversion -and $null -ne $conversion.snapshotChunkCount) {
        [int]$conversion.snapshotChunkCount
    } else { 0 }
    Add-VerdictFailure -Failed $Failed -Name 'conversion-status.snapshotChunkCount' `
        -Condition ($snapshotChunkCount -gt 0)

    $chunks = @()
    if ($null -ne $committed -and $null -ne $committed.chunks) { $chunks = @($committed.chunks) }
    Add-VerdictFailure -Failed $Failed -Name 'committed-chunks.chunks' -Condition ($chunks.Count -ge 1)
    $wrongProvider = @($chunks | Where-Object { [string]$_.provider -ne 'omnivoice' })
    Add-VerdictFailure -Failed $Failed -Name 'committed-chunks.providers' `
        -Condition ($chunks.Count -ge 1 -and $wrongProvider.Count -eq 0)
    $wrongContainer = @($chunks | Where-Object { [string]$_.container -ne 'wav' })
    Add-VerdictFailure -Failed $Failed -Name 'committed-chunks.containers' `
        -Condition ($chunks.Count -ge 1 -and $wrongContainer.Count -eq 0)
    $wrongFormat = @($chunks | Where-Object {
            [int]$_.sampleRate -ne 24000 -or [int]$_.channels -ne 1
        })
    Add-VerdictFailure -Failed $Failed -Name 'committed-chunks.formats' `
        -Condition ($chunks.Count -ge 1 -and $wrongFormat.Count -eq 0)
    $emptyChunk = @($chunks | Where-Object { [double]$_.durationSeconds -le 0 })
    Add-VerdictFailure -Failed $Failed -Name 'committed-chunks.durations' `
        -Condition ($chunks.Count -ge 1 -and $emptyChunk.Count -eq 0)

    $partFileNames = @()
    if ($null -ne $export -and $null -ne $export.partFileNames) { $partFileNames = @($export.partFileNames) }
    Add-VerdictFailure -Failed $Failed -Name 'export.partFileNames' -Condition ($partFileNames.Count -ge 1)

    # ---- Every chunk came from one process running the staged OmniVoice runtime. ----
    $residentPids = @()
    $residentExecutables = @()
    if ($null -ne $resident) {
        if ($null -ne $resident.pids) { $residentPids = @($resident.pids) }
        if ($null -ne $resident.executables) { $residentExecutables = @($resident.executables) }
    }
    Add-VerdictFailure -Failed $Failed -Name 'resident-worker.pids' `
        -Condition ($residentPids.Count -eq 1)
    $residentExecutable = if ($residentExecutables.Count -eq 1) { [string]$residentExecutables[0] } else { '' }
    Add-VerdictFailure -Failed $Failed -Name 'resident-worker.executable' `
        -Condition ($residentExecutable.IndexOf('\runtime\omnivoice\', [System.StringComparison]::OrdinalIgnoreCase) -ge 0)

    # ---- The same runtime measured one chunk on this card, off the conversion path. ----
    Add-VerdictFailure -Failed $Failed -Name 'synth-check.exitCode' `
        -Condition ($null -ne $synthCheck -and $null -ne $synthCheck.exitCode -and [int]$synthCheck.exitCode -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'synth-check.device' `
        -Condition ($null -ne $synthCheck -and -not [string]::IsNullOrWhiteSpace([string]$synthCheck.device))
    Add-VerdictFailure -Failed $Failed -Name 'synth-check.driver' `
        -Condition ($null -ne $synthCheck -and -not [string]::IsNullOrWhiteSpace([string]$synthCheck.driver))
    Add-VerdictFailure -Failed $Failed -Name 'synth-check.capability' `
        -Condition ($null -ne $synthCheck -and -not [string]::IsNullOrWhiteSpace([string]$synthCheck.capability))
    Add-VerdictFailure -Failed $Failed -Name 'synth-check.peakVramGiB' `
        -Condition ($null -ne $synthCheck -and [double]$synthCheck.peakVramGiB -gt 0)
    Add-VerdictFailure -Failed $Failed -Name 'synth-check.sampleRateHz' `
        -Condition ($null -ne $synthCheck -and [int]$synthCheck.sampleRateHz -eq 24000)
    Add-VerdictFailure -Failed $Failed -Name 'synth-check.channels' `
        -Condition ($null -ne $synthCheck -and [int]$synthCheck.channels -eq 1)
    Add-VerdictFailure -Failed $Failed -Name 'synth-check.audioSeconds' `
        -Condition ($null -ne $synthCheck -and [double]$synthCheck.audioSeconds -gt 0)
    $wavPath = if ($null -ne $synthCheck) { [string]$synthCheck.wav } else { '' }
    Add-VerdictFailure -Failed $Failed -Name 'synth-check.wav' `
        -Condition (-not [string]::IsNullOrWhiteSpace($wavPath) -and
        $null -ne $synthCheck.wavExists -and [bool]$synthCheck.wavExists)
}
