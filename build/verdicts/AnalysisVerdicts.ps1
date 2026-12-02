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
    Invoke-BookAnalysisActivityVerdicts -WorkerSteps $workerSteps -Steps $steps -Failed $Failed
}
# The Activity dock's real WPF surface and the completion receipt, read through UI Automation on
# the running app: the five ids the dock exposes, the removed bottom strip read before the run and
# again after it settled, the rail's optional Carry-over entry beside the four numbered markers,
# the live worker gauge with its cleared settled state, and the receipt whose folder text must
# match the folder the parent flow read from the disk after the app exited. The criteria read the
# recorded observations only; the app's own formatting and folder derivation stay with their tests.
function Invoke-BookAnalysisActivityVerdicts {
    param($WorkerSteps, $Steps, $Failed)

    $surface = Get-VerdictStep -Steps $WorkerSteps -Name 'activity-surface'
    $idsPresent = $null -ne $surface -and
    [bool]$surface.dockPresent -and [bool]$surface.togglePresent -and
    [bool]$surface.statePresent -and [bool]$surface.listPresent -and
    [bool]$surface.copyPresent
    Add-VerdictFailure -Failed $Failed -Name 'activity-surface.ids' -Condition $idsPresent

    $load = Get-VerdictStep -Steps $WorkerSteps -Name 'activity-worker-load'
    $bottomAbsent = $null -ne $surface -and [bool]$surface.bottomStatusAbsent -and
    $null -ne $load -and [bool]$load.bottomStatusAbsentSettled
    Add-VerdictFailure -Failed $Failed -Name 'bottom-status.absent' -Condition $bottomAbsent

    $railMarkers = if ($null -ne $surface) {
        @([string]$surface.railBookMarker, [string]$surface.railReviewMarker,
            [string]$surface.railCastingMarker, [string]$surface.railConversionMarker)
    } else { @() }
    $carryOverEntry = $null -ne $surface -and [bool]$surface.railCarryOverPresent -and
    ([string]$surface.railCarryOverMarker) -eq 'Optional' -and ($railMarkers -join ',') -eq '1,2,3,4'
    Add-VerdictFailure -Failed $Failed -Name 'rail-carryover.marker' -Condition $carryOverEntry

    $loadText = if ($null -ne $load) { [string]$load.load } else { '' }
    $duringAnalysis = $null -ne $load -and [bool]$load.duringAnalysis -and
    $loadText -match '^· RAM \d+(?:\.\d+)? (?:GB|MB) · CPU \d+%$'
    Add-VerdictFailure -Failed $Failed -Name 'activity-worker-load.duringAnalysis' -Condition $duringAnalysis
    $loadCleared = $null -ne $load -and [bool]$load.cleared -and
    ([string]$load.settledLoad).Length -eq 0 -and ([string]$load.settledState).Length -eq 0
    Add-VerdictFailure -Failed $Failed -Name 'activity-worker-load.cleared' -Condition $loadCleared

    $receipt = Get-VerdictStep -Steps $WorkerSteps -Name 'activity-receipt'
    $disk = Get-VerdictStep -Steps $Steps -Name 'output-folder'
    Add-VerdictFailure -Failed $Failed -Name 'activity-receipt.reachable' `
        -Condition ($null -ne $receipt -and [bool]$receipt.reachable)

    $receiptFolder = if ($null -ne $receipt) { [string]$receipt.folder } else { '' }
    $diskFolder = if ($null -ne $disk) { [string]$disk.folder } else { '' }
    $dataRoot = if ($null -ne $disk) { [string]$disk.dataRoot } else { '' }
    # The app resolves the books parent from the data root as configured, so the receipt can carry
    # the configured separators inside the data-root part and Windows separators below it. Only
    # the path's meaning is under test, so both sides are compared with one separator.
    $separator = [string][System.IO.Path]::DirectorySeparatorChar
    $receiptFolder = $receiptFolder.Replace('/', '\')
    $diskFolder = $diskFolder.Replace('/', '\')
    $dataRoot = $dataRoot.Replace('/', '\')
    $underDataRoot = $receiptFolder.Length -gt 0 -and $dataRoot.Length -gt 0 -and
    $receiptFolder.TrimEnd('\', '/').StartsWith($dataRoot.TrimEnd('\', '/') + $separator,
        [System.StringComparison]::OrdinalIgnoreCase)
    $sameFolder = [string]::Equals($receiptFolder, $diskFolder, [System.StringComparison]::OrdinalIgnoreCase)
    $folderCriterion = $null -ne $receipt -and $null -ne $disk -and
    $receiptFolder.Length -gt 0 -and $underDataRoot -and [bool]$receipt.folderUnderDataRoot -and
    [bool]$receipt.folderExists -and [int]$receipt.audioFiles -ge 1 -and $sameFolder -and
    [int]$disk.folderCount -eq 1
    Add-VerdictFailure -Failed $Failed -Name 'activity-receipt.folder' -Condition $folderCriterion

    $affordances = $null -ne $receipt -and [bool]$receipt.openFolderPresent -and
    [bool]$receipt.copyPathPresent
    Add-VerdictFailure -Failed $Failed -Name 'activity-receipt.affordances' -Condition $affordances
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
