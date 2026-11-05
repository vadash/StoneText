<#
.SYNOPSIS
    The verdict for the cast carry-over surface scenario.

.DESCRIPTION
    A pure verdict: it reads the evidence document it is given, appends every failed criterion
    name to $Failed, and never throws on a missing step.

    The parent records observations only: the nested worker document, the application exit code,
    the leftover worker pids, and the staged substitutions. This seam decides PASS/FAIL and the
    process exit code from them. The scenario proves what no unit seam can see: the rail entry
    that stays shut until a source is attached, the real OS picker over <DATA>/books, the one-time
    switch to the Carry-over screen after a carrying analysis, the five step labels each screen
    renders, the app's own randomize preview wall time at 500 characters, the four row states a
    deterministic carried layer produces, Drop and Restore writing through the cast, and the
    carry-over lock an analyzed book holds while a drop still stages a Replace. The carry-over
    matching rules belong to CarryOver tests, the preview target to the randomize planner's tests;
    no criterion here restates either.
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
    $rows = Get-VerdictStep -Steps $workerSteps -Name 'carry-over-rows'
    $drop = Get-VerdictStep -Steps $workerSteps -Name 'row-drop'
    $castAfterDrop = Get-VerdictStep -Steps $workerSteps -Name 'cast-after-drop'
    $restore = Get-VerdictStep -Steps $workerSteps -Name 'row-restore'
    $castAfterRestore = Get-VerdictStep -Steps $workerSteps -Name 'cast-after-restore'
    $lock = Get-VerdictStep -Steps $workerSteps -Name 'import-lock'

    # The derived reads: the five labels in screen order and the four state words the projection
    # reports, both compared against fixed sequences so a missing or reordered read fails.
    $stepLabels = if ($null -ne $labels) {
        @([string]$labels.book, [string]$labels.review, [string]$labels.carryOver,
            [string]$labels.casting, [string]$labels.conversion)
    } else { @() }
    $expectedLabels = @('Step 1 of 5', 'Step 2 of 5', 'Step 3 of 5', 'Step 4 of 5', 'Step 5 of 5')
    $states = if ($null -ne $rows) { @($rows.states | ForEach-Object { [string]$_ }) } else { @() }
    $expectedStates = @('kept', 'moved', 'yours', 'dropped')

    # The summary sentence carries the counts in a fixed order; the fixture layer is built so
    # exactly one row reads each way, no row is minor, and Frank matched without a voice.
    $summaryText = if ($null -ne $rows) { [string]$rows.summary } else { '' }
    $summaryMatch = [regex]::Match($summaryText,
        '(\d+) kept \u00b7 (\d+) moved \u00b7 (\d+) dropped \u00b7 (\d+) yours \u00b7 (\d+) minor \u00b7 (\d+) matched without a voice')
    $expectedCounts = @(1, 1, 1, 1, 0, 1)
    $summaryOk = $summaryMatch.Success
    if ($summaryOk) {
        for ($index = 0; $index -lt $expectedCounts.Count; $index++) {
            if ([int]$summaryMatch.Groups[$index + 1].Value -ne $expectedCounts[$index]) { $summaryOk = $false }
        }
    }

    # Every criterion, one per line; all of them are collected, none short-circuits.
    Add-VerdictFailure -Failed $Failed -Name 'worker.ok' `
        -Condition ($null -ne $worker -and [bool]$worker.ok)
    Add-VerdictFailure -Failed $Failed -Name 'app-exit.exitCode' `
        -Condition ($null -ne $exit -and $null -ne $exit.exitCode -and [int]$exit.exitCode -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'orphan-workers.pids' `
        -Condition ($null -ne $orphans -and $null -ne $orphans.pids -and @($orphans.pids).Count -eq 0)

    # Before a source is attached the screen is not reachable and has nothing to report.
    Add-VerdictFailure -Failed $Failed -Name 'surface-rail.carryOverEnabled' `
        -Condition ($null -ne $rail -and -not [bool]$rail.carryOverEnabled)
    Add-VerdictFailure -Failed $Failed -Name 'surface-rail.carryOverStatus' `
        -Condition ($null -ne $rail -and [string]$rail.carryOverStatus -eq 'No previous cast')

    # The picker accepted the staged document and the Book screen names it; the rail entry opens.
    Add-VerdictFailure -Failed $Failed -Name 'source-picker.dialogClosed' `
        -Condition ($null -ne $picker -and [bool]$picker.dialogClosed)
    Add-VerdictFailure -Failed $Failed -Name 'source-attached.sourceName' `
        -Condition ($null -ne $attached -and [string]$attached.sourceName -eq 'series-book-1--0f1e2d.json')
    Add-VerdictFailure -Failed $Failed -Name 'source-attached.railEnabled' `
        -Condition ($null -ne $attached -and [bool]$attached.railEnabled)

    # The carrying analysis moves the rail to the report on its own.
    Add-VerdictFailure -Failed $Failed -Name 'analysis-switch.screen' `
        -Condition ($null -ne $switch -and [string]$switch.screen -eq 'Carry-over')

    Add-VerdictFailure -Failed $Failed -Name 'step-labels.allFive' `
        -Condition ($stepLabels.Count -eq 5 -and ($stepLabels -join '|') -eq ($expectedLabels -join '|'))

    # The measurement is positive at 500 characters. The 50 ms target is policy judged on the
    # proving machine, so the recorded target is evidence only and never a bound here.
    Add-VerdictFailure -Failed $Failed -Name 'preview-duration.milliseconds' `
        -Condition ($null -ne $preview -and [double]$preview.milliseconds -gt 0)
    Add-VerdictFailure -Failed $Failed -Name 'preview-duration.characters' `
        -Condition ($null -ne $preview -and [int]$preview.characters -eq 500)

    Add-VerdictFailure -Failed $Failed -Name 'carry-over-rows.states' `
        -Condition (@($expectedStates | Where-Object { $states -notcontains $_ }).Count -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'carry-over-rows.summary' `
        -Condition $summaryOk

    # Drop removes the carried assignment and offers Restore; the cast row reads unassigned.
    Add-VerdictFailure -Failed $Failed -Name 'row-drop.stateAfter' `
        -Condition ($null -ne $drop -and [string]$drop.stateAfter -eq 'dropped')
    Add-VerdictFailure -Failed $Failed -Name 'row-drop.canRestore' `
        -Condition ($null -ne $drop -and [bool]$drop.canRestore)
    Add-VerdictFailure -Failed $Failed -Name 'cast-after-drop.assignment' `
        -Condition ($null -ne $castAfterDrop -and [string]$castAfterDrop.assignment -eq 'not chosen')

    # Restore writes the carried voice back, so the row reads as the user's own and the cast holds
    # the label the source named.
    Add-VerdictFailure -Failed $Failed -Name 'row-restore.state' `
        -Condition ($null -ne $restore -and [string]$restore.state -eq 'yours')
    Add-VerdictFailure -Failed $Failed -Name 'cast-after-restore.matches' `
        -Condition ($null -ne $castAfterRestore -and [bool]$castAfterRestore.matches)

    # An analyzed book spends the carry-over button, while the EPUB import still stages a Replace.
    Add-VerdictFailure -Failed $Failed -Name 'import-lock.carryOverEnabled' `
        -Condition ($null -ne $lock -and -not [bool]$lock.carryOverEnabled)
    Add-VerdictFailure -Failed $Failed -Name 'import-lock.importEnabled' `
        -Condition ($null -ne $lock -and [bool]$lock.importEnabled)
    Add-VerdictFailure -Failed $Failed -Name 'import-lock.replaceBarPresent' `
        -Condition ($null -ne $lock -and [bool]$lock.replaceBarPresent)
}
