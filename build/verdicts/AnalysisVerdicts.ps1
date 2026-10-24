<#
.SYNOPSIS
    Verdicts for the BookNLP analysis desktop-smoke scenarios.

.DESCRIPTION
    Pure functions of one evidence document. Raw rows stay raw in the document; every
    consumer comparison (rename, merge, gates) is re-encoded here, so the parent smoke only
    records observations.

    Private helpers mirror the identity/alias rules the workflow enforced parent-side:
    identity order is numeric-then-ordinal, alias unions and row fingerprints compare as sets.
#>

# Numeric ids order before non-numeric; equal numerics by value; otherwise ordinal.
function Get-VerdictSmallerIdentityId {
    param([string]$Left, [string]$Right)
    $leftNumber = [long]0
    $rightNumber = [long]0
    $leftIsNumeric = [long]::TryParse($Left, [ref]$leftNumber)
    $rightIsNumeric = [long]::TryParse($Right, [ref]$rightNumber)
    if ($leftIsNumeric -and -not $rightIsNumeric) { return $Left }
    if ($rightIsNumeric -and -not $leftIsNumeric) { return $Right }
    if ($leftIsNumeric -and $rightIsNumeric -and $leftNumber -ne $rightNumber) {
        if ($leftNumber -lt $rightNumber) { return $Left } else { return $Right }
    }
    if ([string]::CompareOrdinal($Left, $Right) -le 0) { return $Left } else { return $Right }
}

function Get-VerdictAliasKey {
    param([object]$Row)
    $aliases = @()
    if ($null -ne $Row -and $null -ne $Row.parsed -and $null -ne $Row.parsed.aliases) { $aliases = @($Row.parsed.aliases) }
    return (@($aliases | Sort-Object) -join ';')
}

function Get-VerdictRowContentKey {
    # Row identity without the rank: a merge renumbers survivors while content must not move.
    param([object]$Row)
    if ($null -eq $Row -or $null -eq $Row.parsed) { return '<unparsed>' }
    return ("{0}|{1}|{2}" -f $Row.parsed.name, $Row.parsed.count, (Get-VerdictAliasKey $Row))
}

function Get-VerdictRowFingerprint {
    param([object]$Row)
    if ($null -eq $Row -or $null -eq $Row.parsed) { return '<unparsed>' }
    return ("{0}|{1}" -f $Row.parsed.rank, (Get-VerdictRowContentKey $Row))
}

function Get-VerdictFirst {
    param($Items)
    $array = @($Items)
    if ($array.Count -gt 0) { return $array[0] }
    return $null
}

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

# Re-encodes the review-edit gates the parent used to compute: rename moves only the renamed
# row's name; merge keeps the count sum and alias union on the smallest-id survivor; the
# gates follow selection; no edit re-runs the worker.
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

    $renameReady = ($null -ne $beforeEdit -and $null -ne $afterRename)
    $renamedId = if ($null -ne $afterRename) { [string]$afterRename.renamedId } else { '' }
    $newName = if ($null -ne $afterRename) { [string]$afterRename.newName } else { '' }
    $renamedBefore = Get-VerdictFirst @($beforeRows | Where-Object { [string]$_.characterId -eq $renamedId })
    $renamedAfter = Get-VerdictFirst @($afterRenameRows | Where-Object { [string]$_.characterId -eq $renamedId })

    $renameApplied = $renameReady -and $null -ne $renamedAfter -and $null -ne $renamedAfter.parsed -and
        ([string]$renamedAfter.parsed.name -eq $newName)
    $renameCountUnchanged = $renameReady -and $null -ne $renamedBefore -and $null -ne $renamedAfter -and
        ([int]$renamedBefore.parsed.count -eq [int]$renamedAfter.parsed.count)
    $renameAliasesUnchanged = $renameReady -and
        ((Get-VerdictAliasKey $renamedBefore) -eq (Get-VerdictAliasKey $renamedAfter))
    $renameRankUnchanged = $renameReady -and $null -ne $renamedBefore -and $null -ne $renamedAfter -and
        ([int]$renamedBefore.parsed.rank -eq [int]$renamedAfter.parsed.rank)

    $renameOtherUnchanged = $renameReady
    if ($renameOtherUnchanged) {
        $othersBefore = @($beforeRows | Where-Object { [string]$_.characterId -ne $renamedId })
        $othersAfter = @($afterRenameRows | Where-Object { [string]$_.characterId -ne $renamedId })
        if ($othersBefore.Count -ne $othersAfter.Count) {
            $renameOtherUnchanged = $false
        } else {
            foreach ($otherBefore in $othersBefore) {
                $otherAfter = Get-VerdictFirst @($afterRenameRows | Where-Object {
                        [string]$_.characterId -eq [string]$otherBefore.characterId })
                if ((Get-VerdictRowFingerprint $otherBefore) -ne (Get-VerdictRowFingerprint $otherAfter)) {
                    $renameOtherUnchanged = $false
                    break
                }
            }
        }
    }

    Add-VerdictFailure -Failed $Failed -Name 'review-edits.rename.applied' -Condition $renameApplied
    Add-VerdictFailure -Failed $Failed -Name 'review-edits.rename.countUnchanged' -Condition $renameCountUnchanged
    Add-VerdictFailure -Failed $Failed -Name 'review-edits.rename.aliasesUnchanged' -Condition $renameAliasesUnchanged
    Add-VerdictFailure -Failed $Failed -Name 'review-edits.rename.rankUnchanged' -Condition $renameRankUnchanged
    Add-VerdictFailure -Failed $Failed -Name 'review-edits.rename.otherRowsUnchanged' -Condition $renameOtherUnchanged

    $mergeReady = ($null -ne $beforeMerge -and $null -ne $afterMerge)
    $mergedRowIds = @()
    if ($null -ne $afterMerge) {
        foreach ($raw in @($afterMerge.mergedIds)) { $mergedRowIds += [string]$raw }
    }
    $survivorId = if ($mergedRowIds.Count -gt 0) { $mergedRowIds[0] } else { '' }
    foreach ($candidate in $mergedRowIds) { $survivorId = Get-VerdictSmallerIdentityId $survivorId $candidate }
    $memberRows = @($beforeMergeRows | Where-Object { $mergedRowIds -contains [string]$_.characterId })
    $survivorRow = Get-VerdictFirst @($afterMergeRows | Where-Object { [string]$_.characterId -eq $survivorId })
    $memberCountSum = 0
    foreach ($member in $memberRows) { $memberCountSum += [int]$member.parsed.count }
    $survivorCount = if ($null -ne $survivorRow -and $null -ne $survivorRow.parsed) { [int]$survivorRow.parsed.count } else { -1 }
    $unionAliases = @()
    foreach ($member in $memberRows) {
        if ($null -ne $member.parsed -and $null -ne $member.parsed.aliases) { $unionAliases += @($member.parsed.aliases) }
    }
    $unionKey = (@($unionAliases | Select-Object -Unique | Sort-Object) -join ';')
    $survivorBefore = Get-VerdictFirst @($memberRows | Where-Object { [string]$_.characterId -eq $survivorId })
    $survivorRankBefore = if ($null -ne $survivorBefore -and $null -ne $survivorBefore.parsed) { [int]$survivorBefore.parsed.rank } else { -1 }
    $survivorRankAfter = if ($null -ne $survivorRow -and $null -ne $survivorRow.parsed) { [int]$survivorRow.parsed.rank } else { -1 }
    $rowCountReduced = $mergeReady -and
        ($beforeMergeRows.Count - $afterMergeRows.Count -eq ($mergedRowIds.Count - 1))
    $mergedRowsGone = $mergeReady -and
        (@($afterMergeRows | Where-Object {
                ($mergedRowIds -contains [string]$_.characterId) -and ([string]$_.characterId -ne $survivorId) }).Count -eq 0)
    $countSumPreserved = $mergeReady -and ($survivorCount -eq $memberCountSum)
    $aliasUnionMatched = $mergeReady -and ((Get-VerdictAliasKey $survivorRow) -eq $unionKey)
    $survivorIsSmallestId = $mergeReady -and ($null -ne $survivorRow)
    $rankNotWorse = $mergeReady -and ($survivorRankAfter -le $survivorRankBefore -and $survivorRankBefore -ge 1)

    $mergeOtherUnchanged = $mergeReady
    if ($mergeOtherUnchanged) {
        $otherRowsBefore = @($beforeMergeRows | Where-Object {
                ($mergedRowIds -notcontains [string]$_.characterId) -and ([string]$_.characterId -ne $survivorId) })
        $otherRowsAfter = @($afterMergeRows | Where-Object {
                ($mergedRowIds -notcontains [string]$_.characterId) -and ([string]$_.characterId -ne $survivorId) })
        if ($otherRowsBefore.Count -ne $otherRowsAfter.Count) {
            $mergeOtherUnchanged = $false
        } else {
            foreach ($otherBefore in $otherRowsBefore) {
                $otherAfter = Get-VerdictFirst @($afterMergeRows | Where-Object {
                        [string]$_.characterId -eq [string]$otherBefore.characterId })
                if ((Get-VerdictRowContentKey $otherBefore) -ne (Get-VerdictRowContentKey $otherAfter)) {
                    $mergeOtherUnchanged = $false
                    break
                }
            }
            # Document order is rank order and ranks stay a dense 1..N, so no row hides.
            if ($mergeOtherUnchanged) {
                $expectedRank = 1
                foreach ($mergedRow in $afterMergeRows) {
                    if (-not $mergedRow.parsed -or ([int]$mergedRow.parsed.rank -ne $expectedRank)) {
                        $mergeOtherUnchanged = $false
                        break
                    }
                    $expectedRank++
                }
            }
        }
    }

    Add-VerdictFailure -Failed $Failed -Name 'review-edits.merge.rowCountReduced' -Condition $rowCountReduced
    Add-VerdictFailure -Failed $Failed -Name 'review-edits.merge.mergedRowsGone' -Condition $mergedRowsGone
    Add-VerdictFailure -Failed $Failed -Name 'review-edits.merge.countSumPreserved' -Condition $countSumPreserved
    Add-VerdictFailure -Failed $Failed -Name 'review-edits.merge.aliasUnionMatched' -Condition $aliasUnionMatched
    Add-VerdictFailure -Failed $Failed -Name 'review-edits.merge.survivorIsSmallestId' -Condition $survivorIsSmallestId
    Add-VerdictFailure -Failed $Failed -Name 'review-edits.merge.rankNotWorse' -Condition $rankNotWorse
    Add-VerdictFailure -Failed $Failed -Name 'review-edits.merge.otherRowsUnchanged' -Condition $mergeOtherUnchanged

    $noSelectionEditsDisabled = $null -ne $gatesNoSelection -and
        $null -ne $gatesNoSelection.renameEnabled -and $null -ne $gatesNoSelection.mergeEnabled -and
        (-not [bool]$gatesNoSelection.renameEnabled) -and (-not [bool]$gatesNoSelection.mergeEnabled)
    $oneSelectedRenameOnly = $null -ne $gatesOneSelected -and
        $null -ne $gatesOneSelected.renameEnabled -and $null -ne $gatesOneSelected.mergeEnabled -and
        $null -ne $gatesOneSelected.selectedIds -and
        ([bool]$gatesOneSelected.renameEnabled) -and (-not [bool]$gatesOneSelected.mergeEnabled) -and
        (@($gatesOneSelected.selectedIds).Count -eq 1)
    $twoSelectedMergeOnly = $null -ne $gatesTwoSelected -and
        $null -ne $gatesTwoSelected.renameEnabled -and $null -ne $gatesTwoSelected.mergeEnabled -and
        $null -ne $gatesTwoSelected.selectedIds -and
        (-not [bool]$gatesTwoSelected.renameEnabled) -and ([bool]$gatesTwoSelected.mergeEnabled) -and
        (@($gatesTwoSelected.selectedIds).Count -eq 2)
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
            @{ Tag = 'corrupt'; Pattern = 'failed verification' })) {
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

