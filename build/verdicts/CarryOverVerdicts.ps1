<#
.SYNOPSIS
    The verdict for the cast carry-over surface scenario.

.DESCRIPTION
    A pure verdict: it reads the evidence document it is given, appends every failed criterion
    name to $Failed, and never throws on a missing step.

    The parent records observations only: the nested worker document, the application exit code,
    the leftover worker pids, and the staged substitutions. This seam decides PASS/FAIL and the
    process exit code from them. The scenario proves what no unit seam can see: the rail entry
    that stays shut until a source is attached, the real OS picker over <DATA>/books, the pending
    review after analysis with zero default selection and conditional groups, the unavailable LLM's
    inline failure with unchanged local selection, Select certain and Apply selected writing an
    applied state, Drop returning a role to unassigned, Refresh and Reconfirm after rename, the
    app's randomize preview wall time at 500 characters, and the analyzed book's Replace behavior.
    Matching rules and the preview target belong to unit tests; no criterion here restates either.
#>

function Invoke-CarryOverSurfaceVerdict {
    param($Evidence, $Failed)
    $steps = $Evidence.steps
    $worker = Get-VerdictStep -Steps $steps -Name 'worker'
    $workerSteps = if ($null -ne $worker) { $worker.steps } else { $null }
    $exit = Get-VerdictStep -Steps $steps -Name 'app-exit'
    $orphans = Get-VerdictStep -Steps $steps -Name 'orphan-workers'

    $rail = Get-VerdictStep -Steps $workerSteps -Name 'surface-rail'
    $picker = Get-VerdictStep -Steps $workerSteps -Name 'source-picker'
    $attached = Get-VerdictStep -Steps $workerSteps -Name 'source-attached'
    $switch = Get-VerdictStep -Steps $workerSteps -Name 'analysis-switch'
    $labels = Get-VerdictStep -Steps $workerSteps -Name 'step-labels'
    $preview = Get-VerdictStep -Steps $workerSteps -Name 'preview-duration'
    $initial = Get-VerdictStep -Steps $workerSteps -Name 'review-initial'
    $semantic = Get-VerdictStep -Steps $workerSteps -Name 'semantic-unavailable'
    $exact = Get-VerdictStep -Steps $workerSteps -Name 'review-exact-conflict'
    $selected = Get-VerdictStep -Steps $workerSteps -Name 'review-selected'
    $applied = Get-VerdictStep -Steps $workerSteps -Name 'review-applied'
    $drop = Get-VerdictStep -Steps $workerSteps -Name 'row-drop'
    $refresh = Get-VerdictStep -Steps $workerSteps -Name 'review-refresh'
    $reconfirm = Get-VerdictStep -Steps $workerSteps -Name 'row-reconfirm'
    $lock = Get-VerdictStep -Steps $workerSteps -Name 'import-lock'

    $stepLabels = if ($null -ne $labels) {
        @([string]$labels.book, [string]$labels.review, [string]$labels.carryOver,
            [string]$labels.casting, [string]$labels.conversion)
    } else { @() }
    $expectedLabels = @('Step 1 of 4', 'Step 2 of 4', 'Optional', 'Step 3 of 4', 'Step 4 of 4')
    $summaryText = if ($null -ne $initial) { [string]$initial.summary } else { '' }
    $summaryMatch = [regex]::Match($summaryText,
        '(\d+) selected \u00b7 (\d+) certain \u00b7 (\d+) uncertain \u00b7 (\d+) minor hidden \u00b7 pending')
    $expectedCounts = @(0, 3, 2, 0)
    $summaryOk = $summaryMatch.Success
    if ($summaryOk) {
        for ($index = 0; $index -lt $expectedCounts.Count; $index++) {
            if ([int]$summaryMatch.Groups[$index + 1].Value -ne $expectedCounts[$index]) { $summaryOk = $false }
        }
    }
    $selectionStates = if ($null -ne $initial) { @($initial.selectionStates) } else { @() }

    Add-VerdictFailure -Failed $Failed -Name 'worker.ok' `
        -Condition ($null -ne $worker -and [bool]$worker.ok)
    Add-VerdictFailure -Failed $Failed -Name 'app-exit.exitCode' `
        -Condition ($null -ne $exit -and $null -ne $exit.exitCode -and [int]$exit.exitCode -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'orphan-workers.pids' `
        -Condition ($null -ne $orphans -and $null -ne $orphans.pids -and @($orphans.pids).Count -eq 0)

    Add-VerdictFailure -Failed $Failed -Name 'surface-rail.carryOverEnabled' `
        -Condition ($null -ne $rail -and -not [bool]$rail.carryOverEnabled)
    Add-VerdictFailure -Failed $Failed -Name 'surface-rail.carryOverStatus' `
        -Condition ($null -ne $rail -and [string]$rail.carryOverStatus -eq 'No previous cast')
    Add-VerdictFailure -Failed $Failed -Name 'source-picker.dialogClosed' `
        -Condition ($null -ne $picker -and [bool]$picker.dialogClosed)
    Add-VerdictFailure -Failed $Failed -Name 'source-attached.sourceName' `
        -Condition ($null -ne $attached -and [string]$attached.sourceName -eq 'series-book-1--0f1e2d.json')
    Add-VerdictFailure -Failed $Failed -Name 'source-attached.railEnabled' `
        -Condition ($null -ne $attached -and [bool]$attached.railEnabled)
    Add-VerdictFailure -Failed $Failed -Name 'analysis-switch.screen' `
        -Condition ($null -ne $switch -and [string]$switch.screen -eq 'Carry-over')
    Add-VerdictFailure -Failed $Failed -Name 'step-labels.allFive' `
        -Condition ($stepLabels.Count -eq 5 -and ($stepLabels -join '|') -eq ($expectedLabels -join '|'))

    Add-VerdictFailure -Failed $Failed -Name 'preview-duration.milliseconds' `
        -Condition ($null -ne $preview -and [double]$preview.milliseconds -gt 0)
    Add-VerdictFailure -Failed $Failed -Name 'preview-duration.characters' `
        -Condition ($null -ne $preview -and [int]$preview.characters -eq 500)

    Add-VerdictFailure -Failed $Failed -Name 'review-initial.summary' `
        -Condition $summaryOk
    Add-VerdictFailure -Failed $Failed -Name 'review-initial.renderedCount' `
        -Condition ($null -ne $initial -and [int]$initial.renderedCount -eq 5)
    Add-VerdictFailure -Failed $Failed -Name 'review-initial.selectionStates' `
        -Condition ($selectionStates.Count -eq 5 -and @($selectionStates | Where-Object { $_ -ne 'Off' }).Count -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'review-initial.certainVisible' `
        -Condition ($null -ne $initial -and [bool]$initial.certainVisible)
    Add-VerdictFailure -Failed $Failed -Name 'review-initial.uncertainVisible' `
        -Condition ($null -ne $initial -and [bool]$initial.uncertainVisible)
    Add-VerdictFailure -Failed $Failed -Name 'review-initial.selectEnabled' `
        -Condition ($null -ne $initial -and [bool]$initial.selectEnabled)
    Add-VerdictFailure -Failed $Failed -Name 'review-initial.applyEnabled' `
        -Condition ($null -ne $initial -and -not [bool]$initial.applyEnabled)

    Add-VerdictFailure -Failed $Failed -Name 'review-exact-conflict.selectable' `
        -Condition ($null -ne $exact -and [bool]$exact.selectable -and
            [string]$exact.match -eq 'exact display name' -and [bool]$exact.ambiguous -and
            [string]$exact.selectedSummary -like '1 selected *' -and
            [string]$exact.resetSummary -like '0 selected *')

    Add-VerdictFailure -Failed $Failed -Name 'semantic-unavailable.buttonName' `
        -Condition ($null -ne $semantic -and [string]$semantic.buttonName -eq 'Check uncertain with LLM')
    Add-VerdictFailure -Failed $Failed -Name 'semantic-unavailable.buttonEnabled' `
        -Condition ($null -ne $semantic -and [bool]$semantic.buttonEnabled)
    Add-VerdictFailure -Failed $Failed -Name 'semantic-unavailable.llmEnvEmpty' `
        -Condition ($null -ne $semantic -and [bool]$semantic.llmEnvEmpty)
    Add-VerdictFailure -Failed $Failed -Name 'semantic-unavailable.matchBefore' `
        -Condition ($null -ne $semantic -and [string]$semantic.matchBefore -eq 'distinctive alias')
    Add-VerdictFailure -Failed $Failed -Name 'semantic-unavailable.stateBefore' `
        -Condition ($null -ne $semantic -and [string]$semantic.stateBefore -eq 'pending')
    Add-VerdictFailure -Failed $Failed -Name 'semantic-unavailable.selectionBefore' `
        -Condition ($null -ne $semantic -and [string]$semantic.selectionBefore -eq 'Off')
    Add-VerdictFailure -Failed $Failed -Name 'semantic-unavailable.failureText' `
        -Condition ($null -ne $semantic -and [string]$semantic.failureText -eq 'No online LLM is configured for semantic carry-over checks.')
    Add-VerdictFailure -Failed $Failed -Name 'semantic-unavailable.failureVisible' `
        -Condition ($null -ne $semantic -and [bool]$semantic.failureVisible)
    Add-VerdictFailure -Failed $Failed -Name 'semantic-unavailable.localUnchanged' `
        -Condition ($null -ne $semantic -and [bool]$semantic.localUnchanged)

    Add-VerdictFailure -Failed $Failed -Name 'review-selected.selectedSummary' `
        -Condition ($null -ne $selected -and [string]$selected.selectedSummary -eq '3 selected · 3 certain · 2 uncertain · 0 minor hidden · pending')
    Add-VerdictFailure -Failed $Failed -Name 'review-selected.readySummary' `
        -Condition ($null -ne $selected -and [string]$selected.readySummary -eq '3 selected · 3 certain · 2 uncertain · 0 minor hidden · pending')
    Add-VerdictFailure -Failed $Failed -Name 'review-selected.applyEnabled' `
        -Condition ($null -ne $selected -and [bool]$selected.applyEnabled)
    Add-VerdictFailure -Failed $Failed -Name 'review-applied.appliedCount' `
        -Condition ($null -ne $applied -and [int]$applied.appliedCount -eq 3)
    Add-VerdictFailure -Failed $Failed -Name 'review-applied.notPending' `
        -Condition ($null -ne $applied -and [bool]$applied.notPending)

    Add-VerdictFailure -Failed $Failed -Name 'row-drop.stateAfter' `
        -Condition ($null -ne $drop -and [string]$drop.stateAfter -eq 'dropped')
    Add-VerdictFailure -Failed $Failed -Name 'row-drop.assignmentAfterDrop' `
        -Condition ($null -ne $drop -and [string]$drop.assignmentAfterDrop -eq 'not chosen')
    Add-VerdictFailure -Failed $Failed -Name 'review-refresh.staleBefore' `
        -Condition ($null -ne $refresh -and [string]$refresh.staleBefore -eq 'stale')
    Add-VerdictFailure -Failed $Failed -Name 'review-refresh.staleAfterRefresh' `
        -Condition ($null -ne $refresh -and [string]$refresh.staleAfterRefresh -eq 'stale')
    Add-VerdictFailure -Failed $Failed -Name 'review-refresh.reconfirmPresent' `
        -Condition ($null -ne $refresh -and [bool]$refresh.reconfirmPresent)
    Add-VerdictFailure -Failed $Failed -Name 'row-reconfirm.stateAfter' `
        -Condition ($null -ne $reconfirm -and [string]$reconfirm.stateAfter -eq 'applied')

    Add-VerdictFailure -Failed $Failed -Name 'import-lock.carryOverEnabled' `
        -Condition ($null -ne $lock -and [bool]$lock.carryOverEnabled)
    Add-VerdictFailure -Failed $Failed -Name 'import-lock.importEnabled' `
        -Condition ($null -ne $lock -and [bool]$lock.importEnabled)
    Add-VerdictFailure -Failed $Failed -Name 'import-lock.replaceBarPresent' `
        -Condition ($null -ne $lock -and [bool]$lock.replaceBarPresent)
}
