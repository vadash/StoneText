<#
.SYNOPSIS
    Verdict for the online LLM pipeline desktop-smoke scenario.

.DESCRIPTION
    A pure verdict: it reads the evidence document it is given, appends every failed criterion
    name to $Failed, and never throws on a missing step.

    The parent records observations only: the nested worker document, the application exit
    code, the leftover worker pids, and the local stub's request counts. This seam decides
    PASS/FAIL and the process exit code from them. The scenario proves what no seam can see:
    the Settings Test LLM probe line, the Online source switch on the real Book screen, the
    online Review rows, the GenderTag prefill on the Casting rows, and the FailedBlocks
    Activity warning for the one block the stub answered with malformed JSON. The prompt
    shapes, the retry rule, the projection, and the GenderTag classification belong to their
    unit seams (OnlineAnalysisRunnerTests, StageOneCastTests, AnalysisResultTests), so no
    criterion here restates them. The stub request counts prove the probe, the good blocks,
    and both attempts of the malformed block all reached the local stub and never a live
    service.
#>

function Invoke-OnlineAnalysisVerdict {
    param($Evidence, $Failed)
    $steps = $Evidence.steps
    $worker = Get-VerdictStep -Steps $steps -Name 'worker'
    $workerSteps = if ($null -ne $worker) { $worker.steps } else { $null }
    $exit = Get-VerdictStep -Steps $steps -Name 'app-exit'
    $orphans = Get-VerdictStep -Steps $steps -Name 'orphan-workers'
    $stub = Get-VerdictStep -Steps $steps -Name 'stub'

    $probe = Get-VerdictStep -Steps $workerSteps -Name 'probe-status'
    $source = Get-VerdictStep -Steps $workerSteps -Name 'online-source'
    $review = Get-VerdictStep -Steps $workerSteps -Name 'review-rows'
    $gender = Get-VerdictStep -Steps $workerSteps -Name 'gender-tag'
    $warning = Get-VerdictStep -Steps $workerSteps -Name 'activity-warning'

    $reviewNames = if ($null -ne $review) { @($review.names) } else { @() }
    $genderRows = if ($null -ne $gender) { @($gender.characterRows) } else { @() }
    $genderMarked = @($genderRows | Where-Object {
            [string]$_.preferenceChip -match 'gender tag' -or
            [string]$_.accessibleName -match 'gender tag'
        })

    Add-VerdictFailure -Failed $Failed -Name 'worker.ok' `
        -Condition ($null -ne $worker -and [bool]$worker.ok)
    Add-VerdictFailure -Failed $Failed -Name 'app-exit.exitCode' `
        -Condition ($null -ne $exit -and $null -ne $exit.exitCode -and [int]$exit.exitCode -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'orphan-workers.pids' `
        -Condition ($null -ne $orphans -and $null -ne $orphans.pids -and @($orphans.pids).Count -eq 0)

    Add-VerdictFailure -Failed $Failed -Name 'probe-status.llmOk' `
        -Condition ($null -ne $probe -and [bool]$probe.llmOk -and
        [string]$probe.statusText -match 'LLM ok')
    Add-VerdictFailure -Failed $Failed -Name 'online-source.selected' `
        -Condition ($null -ne $source -and [bool]$source.selected -and [bool]$source.expanderPresent)

    Add-VerdictFailure -Failed $Failed -Name 'review-rows.count' `
        -Condition ($null -ne $review -and $null -ne $review.count -and [int]$review.count -ge 1)
    Add-VerdictFailure -Failed $Failed -Name 'review-rows.names' `
        -Condition ($reviewNames.Count -ge 1 -and
        @($reviewNames | Where-Object { [string]::IsNullOrWhiteSpace([string]$_) }).Count -eq 0)

    Add-VerdictFailure -Failed $Failed -Name 'gender-tag.prefilled' `
        -Condition ($genderMarked.Count -ge 1)

    Add-VerdictFailure -Failed $Failed -Name 'activity-warning.found' `
        -Condition ($null -ne $warning -and [bool]$warning.found -and
        [string]$warning.warningText -match 'could not be analyzed')

    Add-VerdictFailure -Failed $Failed -Name 'stub.probeServed' `
        -Condition ($null -ne $stub -and [int]$stub.probeHits -ge 1)
    Add-VerdictFailure -Failed $Failed -Name 'stub.blocksServed' `
        -Condition ($null -ne $stub -and [int]$stub.stage1Total -ge 1)
    Add-VerdictFailure -Failed $Failed -Name 'stub.malformedRetried' `
        -Condition ($null -ne $stub -and [int]$stub.stage1Malformed -ge 2)
    Add-VerdictFailure -Failed $Failed -Name 'stub.liveNotExercised' `
        -Condition ($null -ne $stub -and -not [bool]$stub.liveExercised)
}
