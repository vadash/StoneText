<#
.SYNOPSIS
    Verdicts for the BookNLP analysis desktop-smoke scenarios.

.DESCRIPTION
    Pure functions of one evidence document. The analysis-edit verdict compares only the rows
    and steps the run records: the recorded rename target and name, the recorded row counts,
    the recorded merged ids, the recorded gate booleans, and the recorded worker-gone boolean.

    CharacterReviewTests and AnalysisWorkflowTests.ReviewEdits own the rename, merge, and gate
    rules, so the verdict does not restate them.
#>

# BookAnalysis: worker document, excluded-chapter evidence from the raw analysis files, and
# the rename/merge/gate behavior the worker observed through the real review controls.
function Invoke-BookAnalysisVerdict {
    param($Evidence, $Failed)
    $steps = $Evidence.steps
    $worker = Get-VerdictStep -Steps $steps -Name 'worker'
    $workerSteps = if ($null -ne $worker) { $worker.steps } else { $null }
    $exit = Get-VerdictStep -Steps $steps -Name 'app-exit'
    $excluded = Get-VerdictStep -Steps $steps -Name 'excluded-chapter'
    $orphans = Get-VerdictStep -Steps $steps -Name 'orphan-workers'

    Add-VerdictFailure -Failed $Failed -Name 'worker.ok' `
        -Condition ($null -ne $worker -and [bool]$worker.ok)
    Add-VerdictFailure -Failed $Failed -Name 'app-exit.exitCode' `
        -Condition ($null -ne $exit -and $null -ne $exit.exitCode -and [int]$exit.exitCode -eq 0)

    $exitStep = Get-VerdictStep -Steps $workerSteps -Name 'worker-exited-before-review'
    Add-VerdictFailure -Failed $Failed -Name 'worker-exited-before-review.workerGone' `
        -Condition ($null -ne $exitStep -and [bool]$exitStep.workerGone)
    $gateStep = Get-VerdictStep -Steps $workerSteps -Name 'analyze-gated-after-success'
    Add-VerdictFailure -Failed $Failed -Name 'analyze-gated-after-success.gated' `
        -Condition ($null -ne $gateStep -and [bool]$gateStep.gated)

    Add-VerdictFailure -Failed $Failed -Name 'excluded-chapter.inputChapters' `
        -Condition ($null -ne $excluded -and $null -ne $excluded.inputChapters -and
        [int]$excluded.inputChapters -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'excluded-chapter.resultSpans' `
        -Condition ($null -ne $excluded -and $null -ne $excluded.resultSpans -and
        [int]$excluded.resultSpans -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'excluded-chapter.bookTxtContainsExcluded' `
        -Condition ($null -ne $excluded -and $null -ne $excluded.bookTxtContainsExcluded -and
        -not [bool]$excluded.bookTxtContainsExcluded)

    $rowStep = Get-VerdictStep -Steps $workerSteps -Name 'review-rows'
    $reviewRows = if ($null -ne $rowStep) { @($rowStep.rows) } else { @() }
    Add-VerdictFailure -Failed $Failed -Name 'review-rows.rows' `
        -Condition ($null -ne $rowStep -and $null -ne $rowStep.rows -and $reviewRows.Count -ge 1)
    Add-VerdictFailure -Failed $Failed -Name 'orphan-workers.pids' `
        -Condition ($null -ne $orphans -and $null -ne $orphans.pids -and @($orphans.pids).Count -eq 0)
    $diskStep = Get-VerdictStep -Steps $workerSteps -Name 'work-disk'
    Add-VerdictFailure -Failed $Failed -Name 'work-disk.peakBytes' `
        -Condition ($null -ne $diskStep -and [int64]$diskStep.peakBytes -gt 0)
    $sampleStep = Get-VerdictStep -Steps $workerSteps -Name 'review-samples'
    Add-VerdictFailure -Failed $Failed -Name 'review-samples.count' `
        -Condition ($null -ne $sampleStep -and [int]$sampleStep.count -ge 2)
    $limitationStep = Get-VerdictStep -Steps $workerSteps -Name 'attribution-limitation'
    Add-VerdictFailure -Failed $Failed -Name 'attribution-limitation.present' `
        -Condition ($null -ne $limitationStep -and [bool]$limitationStep.present)

    Invoke-BookAnalysisEditVerdicts -Steps $workerSteps -Failed $Failed
}

# Compares only the rows and steps the run records: the recorded rename target and name, the
# recorded row counts, the recorded merged ids, the recorded gate booleans, and the recorded
# worker-gone boolean. CharacterReviewTests and AnalysisWorkflowTests.ReviewEdits own the
# rename, merge, and gate rules.
function Invoke-BookAnalysisEditVerdicts {
    param($Steps, $Failed)

    $beforeEdit = Get-VerdictStep -Steps $Steps -Name 'review-before'
    $afterRename = Get-VerdictStep -Steps $Steps -Name 'review-after-rename'
    $beforeMerge = Get-VerdictStep -Steps $Steps -Name 'review-before-merge'
    $afterMerge = Get-VerdictStep -Steps $Steps -Name 'review-after-merge'
    $gatesNoSelection = Get-VerdictStep -Steps $Steps -Name 'edit-gates-no-selection'
    $gatesOneSelected = Get-VerdictStep -Steps $Steps -Name 'edit-gates-one-selected'
    $gatesTwoSelected = Get-VerdictStep -Steps $Steps -Name 'edit-gates-two-selected'
    $gatesAfterMerge = Get-VerdictStep -Steps $Steps -Name 'edit-gates-after-merge'
    $noRerun = Get-VerdictStep -Steps $Steps -Name 'no-rerun-after-edits'

    $beforeRows = @()
    if ($null -ne $beforeEdit) { $beforeRows = @($beforeEdit.rows) }
    $afterRenameRows = @()
    if ($null -ne $afterRename) { $afterRenameRows = @($afterRename.rows) }
    $beforeMergeRows = @()
    if ($null -ne $beforeMerge) { $beforeMergeRows = @($beforeMerge.rows) }
    $afterMergeRows = @()
    if ($null -ne $afterMerge) { $afterMergeRows = @($afterMerge.rows) }

    $renamedId = if ($null -ne $afterRename) { [string]$afterRename.renamedId } else { '' }
    $newName = if ($null -ne $afterRename) { [string]$afterRename.newName } else { '' }
    $renameApplied = $null -ne $afterRename -and $null -ne $afterRename.renamedId -and
    $null -ne $afterRename.newName -and
    (@($afterRenameRows | Where-Object {
            [string]$_.characterId -eq $renamedId -and $null -ne $_.parsed -and
            ([string]$_.parsed.name -eq $newName) }).Count -ge 1)
    $renameRowCount = $null -ne $beforeEdit -and $null -ne $afterRename -and
    ($afterRenameRows.Count -eq $beforeRows.Count)

    $mergedRowIds = @()
    if ($null -ne $afterMerge) {
        foreach ($raw in @($afterMerge.mergedIds)) { $mergedRowIds += [string]$raw }
    }
    $mergedRowsAfter = @($afterMergeRows | Where-Object { $mergedRowIds -contains [string]$_.characterId })
    $mergedIdsAfter = @($mergedRowIds | Where-Object {
            $mergedId = [string]$_
            @($afterMergeRows | Where-Object { [string]$_.characterId -eq $mergedId }).Count -gt 0
        })
    $rowCountReduced = $null -ne $beforeMerge -and $null -ne $afterMerge -and
    $mergedRowIds.Count -ge 1 -and
    ($afterMergeRows.Count -eq ($beforeMergeRows.Count - ($mergedRowIds.Count - 1)))
    $mergedRowsGone = $null -ne $afterMerge -and $mergedRowIds.Count -ge 1 -and
    ($mergedRowsAfter.Count -eq 1) -and ($mergedIdsAfter.Count -eq 1)

    Add-VerdictFailure -Failed $Failed -Name 'review-edits.rename.applied' -Condition $renameApplied
    Add-VerdictFailure -Failed $Failed -Name 'review-edits.rename.rowCountUnchanged' -Condition $renameRowCount
    Add-VerdictFailure -Failed $Failed -Name 'review-edits.merge.rowCountReduced' -Condition $rowCountReduced
    Add-VerdictFailure -Failed $Failed -Name 'review-edits.merge.mergedRowsGone' -Condition $mergedRowsGone

    $noSelectionEditsDisabled = $null -ne $gatesNoSelection -and
    $null -ne $gatesNoSelection.renameEnabled -and $null -ne $gatesNoSelection.mergeEnabled -and
    (-not [bool]$gatesNoSelection.renameEnabled) -and (-not [bool]$gatesNoSelection.mergeEnabled)
    $oneSelectedRenameOnly = $null -ne $gatesOneSelected -and
    $null -ne $gatesOneSelected.renameEnabled -and $null -ne $gatesOneSelected.mergeEnabled -and
    ([bool]$gatesOneSelected.renameEnabled) -and (-not [bool]$gatesOneSelected.mergeEnabled)
    $twoSelectedMergeOnly = $null -ne $gatesTwoSelected -and
    $null -ne $gatesTwoSelected.renameEnabled -and $null -ne $gatesTwoSelected.mergeEnabled -and
    (-not [bool]$gatesTwoSelected.renameEnabled) -and ([bool]$gatesTwoSelected.mergeEnabled)
    $clearedAfterMerge = $null -ne $gatesAfterMerge -and
    $null -ne $gatesAfterMerge.renameEnabled -and $null -ne $gatesAfterMerge.mergeEnabled -and
    (-not [bool]$gatesAfterMerge.renameEnabled) -and (-not [bool]$gatesAfterMerge.mergeEnabled)
    $noRerunAfterEdits = $null -ne $noRerun -and $null -ne $noRerun.workerGone -and [bool]$noRerun.workerGone

    Add-VerdictFailure -Failed $Failed -Name 'review-edits.gates.noSelectionEditsDisabled' -Condition $noSelectionEditsDisabled
    Add-VerdictFailure -Failed $Failed -Name 'review-edits.gates.oneSelectedRenameOnly' -Condition $oneSelectedRenameOnly
    Add-VerdictFailure -Failed $Failed -Name 'review-edits.gates.twoSelectedMergeOnly' -Condition $twoSelectedMergeOnly
    Add-VerdictFailure -Failed $Failed -Name 'review-edits.gates.clearedAfterMerge' -Condition $clearedAfterMerge
    Add-VerdictFailure -Failed $Failed -Name 'review-edits.noRerunAfterEdits' -Condition $noRerunAfterEdits
}

# AnalysisAssets: both variants fail at pre-spawn asset validation with the exact application
# text, and the spent conversion keeps Analyze gated.
function Invoke-AnalysisAssetsVerdict {
    param($Evidence, $Failed)
    $steps = $Evidence.steps

    foreach ($variant in @(
            @{ Tag = 'missing'; Pattern = 'Missing worker bundle assets' }
            @{ Tag = 'corrupt'; Pattern = 'Missing pinned worker asset' })) {
        $step = Get-VerdictStep -Steps $steps -Name $variant.Tag
        $worker = if ($null -ne $step) { $step.worker } else { $null }
        Add-VerdictFailure -Failed $Failed -Name "$($variant.Tag).worker.ok" `
            -Condition ($null -ne $worker -and [bool]$worker.ok)
        Add-VerdictFailure -Failed $Failed -Name "$($variant.Tag).failureText" `
            -Condition ($null -ne $step -and $null -ne $step.failureText -and
            ([string]$step.failureText -match $variant.Pattern))
        Add-VerdictFailure -Failed $Failed -Name "$($variant.Tag).analyzeGated" `
            -Condition ($null -ne $step -and [bool]$step.analyzeGated)
    }
}

# AnalysisInterrupt: each phase proves reaping only when a live worker was seen first; cancel
# and shutdown leave no committed result, and the kill phase proves no late result.
function Invoke-AnalysisInterruptVerdict {
    param($Evidence, $Failed)
    $steps = $Evidence.steps
    $cancel = Get-VerdictStep -Steps $steps -Name 'cancel'
    $kill = Get-VerdictStep -Steps $steps -Name 'kill'
    $shutdown = Get-VerdictStep -Steps $steps -Name 'shutdown'

    Add-VerdictFailure -Failed $Failed -Name 'cancel.worker.ok' `
        -Condition ($null -ne $cancel -and $null -ne $cancel.worker -and [bool]$cancel.worker.ok)
    Add-VerdictFailure -Failed $Failed -Name 'cancel.workerPids' `
        -Condition ($null -ne $cancel -and $null -ne $cancel.workerPids -and @($cancel.workerPids).Count -gt 0)
    Add-VerdictFailure -Failed $Failed -Name 'cancel.orphanPids' `
        -Condition ($null -ne $cancel -and $null -ne $cancel.orphanPids -and @($cancel.orphanPids).Count -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'cancel.committedResults' `
        -Condition ($null -ne $cancel -and $null -ne $cancel.committedResults -and @($cancel.committedResults).Count -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'cancel.analyzeGated' `
        -Condition ($null -ne $cancel -and [bool]$cancel.analyzeGated)

    Add-VerdictFailure -Failed $Failed -Name 'kill.worker.ok' `
        -Condition ($null -ne $kill -and $null -ne $kill.worker -and [bool]$kill.worker.ok)
    Add-VerdictFailure -Failed $Failed -Name 'kill.workerPids' `
        -Condition ($null -ne $kill -and $null -ne $kill.workerPids -and @($kill.workerPids).Count -gt 0)
    Add-VerdictFailure -Failed $Failed -Name 'kill.killIssued' `
        -Condition ($null -ne $kill -and [bool]$kill.killIssued)
    Add-VerdictFailure -Failed $Failed -Name 'kill.beforeKillExitCode' `
        -Condition ($null -ne $kill -and $null -eq $kill.beforeKillExitCode)
    Add-VerdictFailure -Failed $Failed -Name 'kill.postKillExitCode' `
        -Condition ($null -ne $kill -and $null -ne $kill.postKillExitCode)
    Add-VerdictFailure -Failed $Failed -Name 'kill.orphanPids' `
        -Condition ($null -ne $kill -and $null -ne $kill.orphanPids -and @($kill.orphanPids).Count -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'kill.lateResultSeen' `
        -Condition ($null -ne $kill -and $null -ne $kill.lateResultSeen -and -not [bool]$kill.lateResultSeen)

    Add-VerdictFailure -Failed $Failed -Name 'shutdown.worker.ok' `
        -Condition ($null -ne $shutdown -and $null -ne $shutdown.worker -and [bool]$shutdown.worker.ok)
    Add-VerdictFailure -Failed $Failed -Name 'shutdown.workerPids' `
        -Condition ($null -ne $shutdown -and $null -ne $shutdown.workerPids -and @($shutdown.workerPids).Count -gt 0)
    Add-VerdictFailure -Failed $Failed -Name 'shutdown.exitCode' `
        -Condition ($null -ne $shutdown -and $null -ne $shutdown.exitCode -and [int]$shutdown.exitCode -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'shutdown.orphanPids' `
        -Condition ($null -ne $shutdown -and $null -ne $shutdown.orphanPids -and @($shutdown.orphanPids).Count -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'shutdown.committedResults' `
        -Condition ($null -ne $shutdown -and $null -ne $shutdown.committedResults -and @($shutdown.committedResults).Count -eq 0)
}

