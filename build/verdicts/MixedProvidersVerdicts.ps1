<#
.SYNOPSIS
    Verdict for the mixed-provider desktop-smoke scenario.
#>

# MixedProviders: one book is analyzed offline, cast so that the narrator speaks through the
# fixture Edge worker and the unknown speaker and one character speak through the local Phonon
# runtime, then converted and exported. The verdict re-encodes only what a seam cannot see: the
# staged ptts reports the pinned version line with every catalogued tensor present, the committed
# chunk set holds both providers and both native containers, every exported part's own probe
# reports the Ogg container with non-empty audio, the observed speech and export children ran at
# the low scheduling class while the host did not, and the run states that it never exercised the
# network. The child launch plan, the export graph's member-duration arithmetic and the Ogg Opus
# format constants belong to ChildLaunchPlanTests, ExportRealAudioWorkflowTests,
# OpusPartEncoderTests and OutputPolicyTests, so the verdict does not restate them.
function Invoke-MixedProvidersVerdict {
    param($Evidence, $Failed)
    $steps = $Evidence.steps
    $workerStep = Get-VerdictStep -Steps $steps -Name 'worker'
    $innerSteps = if ($null -ne $workerStep) { $workerStep.steps } else { $null }

    $exit = Get-VerdictStep -Steps $steps -Name 'app-exit'
    $orphans = Get-VerdictStep -Steps $steps -Name 'orphan-workers'
    $staging = Get-VerdictStep -Steps $steps -Name 'catalog-staging'
    $network = Get-VerdictStep -Steps $steps -Name 'network'

    $version = Get-VerdictStep -Steps $innerSteps -Name 'phonon-version'
    $review = Get-VerdictStep -Steps $innerSteps -Name 'review-rows'
    $workerGone = Get-VerdictStep -Steps $innerSteps -Name 'analysis-worker-gone'
    $castReady = Get-VerdictStep -Steps $innerSteps -Name 'cast-ready'
    $narrator = Get-VerdictStep -Steps $innerSteps -Name 'narrator-assigned'
    $unknown = Get-VerdictStep -Steps $innerSteps -Name 'unknown-assigned'
    $fallback = Get-VerdictStep -Steps $innerSteps -Name 'fallback-assigned'
    $characters = Get-VerdictStep -Steps $innerSteps -Name 'characters-assigned'
    $conversion = Get-VerdictStep -Steps $innerSteps -Name 'conversion-status'
    $committed = Get-VerdictStep -Steps $innerSteps -Name 'committed-chunks'
    $export = Get-VerdictStep -Steps $innerSteps -Name 'export'
    $children = Get-VerdictStep -Steps $innerSteps -Name 'children'

    # ---- Both the worker job and the application end cleanly, and nothing is left running. ----
    Add-VerdictFailure -Failed $Failed -Name 'worker.ok' `
        -Condition ($null -ne $workerStep -and [bool]$workerStep.ok)
    Add-VerdictFailure -Failed $Failed -Name 'app-exit.exitCode' `
        -Condition ($null -ne $exit -and $null -ne $exit.exitCode -and [int]$exit.exitCode -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'orphan-workers.pids' `
        -Condition ($null -ne $orphans -and $null -ne $orphans.pids -and @($orphans.pids).Count -eq 0)

    # ---- The catalog is the deterministic fixture, and the run says so. ----
    Add-VerdictFailure -Failed $Failed -Name 'catalog-staging.fixtureWorkerPresent' `
        -Condition ($null -ne $staging -and [bool]$staging.fixtureWorkerPresent)
    Add-VerdictFailure -Failed $Failed -Name 'catalog-staging.modeFilePresent' `
        -Condition ($null -ne $staging -and [bool]$staging.modeFilePresent)
    Add-VerdictFailure -Failed $Failed -Name 'catalog-staging.mode' `
        -Condition ($null -ne $staging -and [string]$staging.mode -eq 'mixed')
    Add-VerdictFailure -Failed $Failed -Name 'catalog-staging.synthMode' `
        -Condition ($null -ne $staging -and [string]$staging.synthMode -eq 'synthesize-mp3')
    Add-VerdictFailure -Failed $Failed -Name 'catalog-staging.liveServiceExercised' `
        -Condition ($null -ne $staging -and -not [bool]$staging.liveServiceExercised)

    # ---- The network state is recorded, never inferred. ----
    Add-VerdictFailure -Failed $Failed -Name 'network.exercised' `
        -Condition ($null -ne $network -and -not [bool]$network.exercised)
    Add-VerdictFailure -Failed $Failed -Name 'network.mechanism' `
        -Condition ($null -ne $network -and -not [string]::IsNullOrWhiteSpace([string]$network.mechanism))

    # ---- The staged Phonon runtime reports the pinned line and holds every pinned asset. ----
    Add-VerdictFailure -Failed $Failed -Name 'phonon-version.executablePresent' `
        -Condition ($null -ne $version -and [bool]$version.executablePresent)
    Add-VerdictFailure -Failed $Failed -Name 'phonon-version.exitCode' `
        -Condition ($null -ne $version -and [int]$version.exitCode -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'phonon-version.reportedLine' `
        -Condition ($null -ne $version -and
        -not [string]::IsNullOrWhiteSpace([string]$version.pinnedLine) -and
        [string]$version.reportedLine -eq [string]$version.pinnedLine)
    Add-VerdictFailure -Failed $Failed -Name 'phonon-version.modelFileCount' `
        -Condition ($null -ne $version -and [int]$version.modelFileCount -ge 1)
    Add-VerdictFailure -Failed $Failed -Name 'phonon-version.catalogRowCount' `
        -Condition ($null -ne $version -and [int]$version.catalogRowCount -ge 1)
    Add-VerdictFailure -Failed $Failed -Name 'phonon-version.missingTensorCount' `
        -Condition ($null -ne $version -and [int]$version.missingTensorCount -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'phonon-version.error' `
        -Condition ($null -ne $version -and [string]::IsNullOrEmpty([string]$version.error))
    # Every staged component carries its own record, so a tool the pin lists after the first one
    # is judged by name even when the primary component is healthy. A sample recorded before the
    # probe listed components keeps passing on the top-level criteria alone.
    $versionComponents = @()
    if ($null -ne $version) { $versionComponents = @($version.components) }
    foreach ($component in $versionComponents) {
        if ($null -eq $component) { continue }
        $componentId = [string]$component.id
        Add-VerdictFailure -Failed $Failed -Name ('phonon-version.component.' + $componentId + '.executablePresent') `
            -Condition ([bool]$component.executablePresent)
        Add-VerdictFailure -Failed $Failed -Name ('phonon-version.component.' + $componentId + '.reportedLine') `
            -Condition (-not [string]::IsNullOrWhiteSpace([string]$component.pinnedLine) -and
            [string]$component.reportedLine -eq [string]$component.pinnedLine)
        Add-VerdictFailure -Failed $Failed -Name ('phonon-version.component.' + $componentId + '.missingTensorCount') `
            -Condition ([int]$component.missingTensorCount -eq 0)
        Add-VerdictFailure -Failed $Failed -Name ('phonon-version.component.' + $componentId + '.error') `
            -Condition ([string]::IsNullOrEmpty([string]$component.error))
    }

    # ---- The analysis ran for real and produced the fixture book's two characters. ----
    Add-VerdictFailure -Failed $Failed -Name 'review-rows.count' `
        -Condition ($null -ne $review -and [int]$review.count -ge 2)
    Add-VerdictFailure -Failed $Failed -Name 'analysis-worker-gone.workerGone' `
        -Condition ($null -ne $workerGone -and [bool]$workerGone.workerGone)

    # ---- The cast holds both providers, and every role holds its voice. ----
    Add-VerdictFailure -Failed $Failed -Name 'cast-ready.readinessText' `
        -Condition ($null -ne $castReady -and [string]$castReady.readinessText -eq 'The cast is ready.')
    Add-VerdictFailure -Failed $Failed -Name 'narrator-assigned.assignment' `
        -Condition ($null -ne $narrator -and ([string]$narrator.assignment) -like '* (edge)')
    Add-VerdictFailure -Failed $Failed -Name 'unknown-assigned.assignment' `
        -Condition ($null -ne $unknown -and ([string]$unknown.assignment) -like '* (phonon)')
    Add-VerdictFailure -Failed $Failed -Name 'fallback-assigned.distinctVoices' `
        -Condition ($null -ne $fallback -and [bool]$fallback.distinctVoices -and
        ([string]$fallback.femaleAssignment) -like '* (phonon)' -and
        ([string]$fallback.maleAssignment) -like '* (phonon)')
    Add-VerdictFailure -Failed $Failed -Name 'characters-assigned.providers' `
        -Condition ($null -ne $characters -and
        ([string]$characters.firstAssignment) -like '* (edge)' -and
        ([string]$characters.secondAssignment) -like '* (phonon)')
    $assignments = @()
    foreach ($role in @($narrator, $unknown, $fallback, $characters)) {
        if ($null -eq $role) { continue }
        foreach ($field in @('assignment', 'femaleAssignment', 'maleAssignment', 'firstAssignment', 'secondAssignment')) {
            $value = $role.$field
            if ($null -ne $value) { $assignments += [string]$value }
        }
    }
    Add-VerdictFailure -Failed $Failed -Name 'cast.providers' `
        -Condition (@($assignments | Where-Object { $_ -like '* (edge)' }).Count -ge 1 -and
        @($assignments | Where-Object { $_ -like '* (phonon)' }).Count -ge 1)

    # ---- The conversion finished, and its committed chunks name both providers and containers. ----
    Add-VerdictFailure -Failed $Failed -Name 'conversion-status.statusText' `
        -Condition ($null -ne $conversion -and ([string]$conversion.statusText) -like 'Book complete:*')
    Add-VerdictFailure -Failed $Failed -Name 'conversion-status.samples' `
        -Condition ($null -ne $conversion -and [int]$conversion.samples -ge 1)
    $chunkList = @()
    if ($null -ne $committed) { $chunkList = @($committed.chunks) }
    Add-VerdictFailure -Failed $Failed -Name 'committed-chunks.chunks' `
        -Condition ($chunkList.Count -ge 2 -and
        @($chunkList | Where-Object {
                [string]::IsNullOrWhiteSpace([string]$_.chunkId) -or
                [double]$_.durationSeconds -le 0 -or
                [string]::IsNullOrWhiteSpace([string]$_.provider) -or
                [string]::IsNullOrWhiteSpace([string]$_.container)
            }).Count -eq 0)
    $providers = @($chunkList | ForEach-Object { [string]$_.provider } | Sort-Object -Unique)
    Add-VerdictFailure -Failed $Failed -Name 'committed-chunks.providers' `
        -Condition (($providers -join ',') -eq 'edge,phonon')
    $containers = @($chunkList | ForEach-Object { [string]$_.container } | Sort-Object -Unique)
    Add-VerdictFailure -Failed $Failed -Name 'committed-chunks.containers' `
        -Condition (@($containers | Where-Object { $_ -eq 'mp3' }).Count -eq 1 -and
        @($containers | Where-Object { $_ -eq 'wav' }).Count -eq 1)

    # ---- Every exported part decodes to non-empty audio. ----
    $partList = @()
    if ($null -ne $export) { $partList = @($export.parts) }
    Add-VerdictFailure -Failed $Failed -Name 'export.bookFolderPresent' `
        -Condition ($null -ne $export -and [bool]$export.bookFolderPresent)
    Add-VerdictFailure -Failed $Failed -Name 'export.partCount' `
        -Condition ($null -ne $export -and $partList.Count -ge 1 -and
        $partList.Count -eq @($export.partFileNames).Count)
    foreach ($part in $partList) {
        $fileName = [string]$part.fileName
        # The part's own probe is a live observation: its container and non-empty audio. Its
        # codec name, channel count and sample rate are the output seam's shape, not restated.
        Add-VerdictFailure -Failed $Failed -Name ('export.part.' + $fileName + '.probe') -Condition (
            [bool]$part.probeOk -and
            [string]$part.container -match 'ogg' -and
            [double]$part.durationSeconds -gt 0)
    }

    # ---- The observed children ran at the low class, and the host did not. ----
    $observed = @()
    if ($null -ne $children) { $observed = @($children.observed) }
    $speech = @($observed | Where-Object { @('ptts', 'edge-worker') -contains [string]$_.role })
    $encoders = @($observed | Where-Object { [string]$_.role -eq 'ffmpeg' })
    $phonon = @($observed | Where-Object { [string]$_.role -eq 'ptts' })
    Add-VerdictFailure -Failed $Failed -Name 'children.speech' `
        -Condition (@($speech | Where-Object { [string]$_.role -eq 'edge-worker' }).Count -ge 1)
    Add-VerdictFailure -Failed $Failed -Name 'children.ffmpeg' `
        -Condition ($encoders.Count -ge 1)
    Add-VerdictFailure -Failed $Failed -Name 'children.phonon' `
        -Condition ($phonon.Count -ge 1)
    Add-VerdictFailure -Failed $Failed -Name 'children.priority' `
        -Condition ($speech.Count -ge 1 -and $encoders.Count -ge 1 -and
        @(@($speech) + @($encoders) | Where-Object { [string]$_.priorityClass -ne 'BelowNormal' }).Count -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'children.hostPriority' `
        -Condition ($null -ne $children -and
        -not [string]::IsNullOrWhiteSpace([string]$children.hostPriorityClass) -and
        [string]$children.hostPriorityClass -ne 'BelowNormal' -and
        [string]$children.appPriorityClass -ne 'BelowNormal')
}
