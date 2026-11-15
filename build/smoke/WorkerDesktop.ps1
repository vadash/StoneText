<#
.SYNOPSIS
    Worker-only Win32/audio interop and the on-desktop UIA interaction helpers; the
    harness dot-sources this inside worker mode after the driver exists, so the helpers
    close over the harness-scope $driver, $job, and $steps.

.DESCRIPTION
    The bodies live in build/smoke/desktop/ and load in dependency order; each part is
    dot-sourced here so its functions land in the session that calls them, and no part emits
    anything at load. The C# interop types keep their own Add-Type guards, so a session that
    already compiled them loads the rest without a second compile.
#>

# The parts are listed through the one build loader. It is loaded on demand because a plain
# dot-source of this file may run before build/BuildKit.ps1 has loaded it.
if (-not (Get-Command Get-BuildPartPath -ErrorAction SilentlyContinue)) {
    . (Join-Path (Split-Path -Parent $PSScriptRoot) 'core/BuildParts.ps1')
}

foreach ($part in (Get-BuildPartPath -Directory (Join-Path $PSScriptRoot 'desktop') -Name @(
            'Interop.ps1',
            'Dialog.ps1',
            'Waits.ps1',
            'ReviewRows.ps1',
            'Close.ps1',
            'Casting.ps1',
            'CastingShell.ps1',
            'CastingFlow.ps1',
            'CastingProof.ps1',
            'CarryOver.ps1',
            'DragDrop.ps1',
            'WorkerFixture.ps1',
            'Providers.ps1'
        ))) { . $part }

# Interop.ps1        StoneTextSmoke.DialogNative, StoneTextSmoke.AudioMeter (compiled once)
# Dialog.ps1         Read-MessageBoxText, Invoke-OkButton, Get-MainWindow, Invoke-AppButton,
#                    Import-EpubThroughPicker, Read-AppDialogLines
# Waits.ps1          Wait-ButtonDisabled, Get-ChapterCheckboxes, Wait-ChapterCheckboxes,
#                    Wait-ChapterInclusion, Wait-WorkerPythonAlive, Wait-WorkerPythonGone
# ReviewRows.ps1     Get-ReviewRowsOnce, Read-ReviewRowState, Get-ReviewRowContainer,
#                    Set-ReviewRowSelected, Set-ReviewRowProposedName, Wait-EditButtonState,
#                    Wait-ReviewRows
# Close.ps1          Request-AppClose, Close-AppWindow, Find-ElementById, Wait-ElementById
# Casting.ps1        Invoke-ButtonById, Get-CastingRowIds, Get-PhononFallbackVoiceId,
#                    Get-DesignedVoiceId, Wait-CastingRows, Get-RoleRowIds,
#                    Get-RoleRowState, Wait-RoleAssignment, Select-RoleRow, Wait-PickerTitle,
#                    Get-CastingRowState, Invoke-CastingRowSelect, Invoke-ReservedRowSelect,
#                    Set-FilterToggle, Read-ReadinessText, Wait-CastingCatalogProblem,
#                    Wait-ReadinessText, Set-RolePreference
# CastingShell.ps1   the rail, live region, Replace bar, Randomize, preview label, warm-up,
#                    name filter, and keyboard-focus reads
# CastingFlow.ps1    Wait-CastingRandomizeOffer, the static-voice idiom, and the six
#                    automatic-casting phases the CastingAutomatic flow calls in order
# CastingProof.ps1   Import-BookThroughPicker, Invoke-CastingRandomizeProof,
#                    Invoke-CastingKeyboardProof, Invoke-CastingPreviewProof,
#                    Read-CastingAccessibleProof, Invoke-CastingReplaceProof
# CarryOver.ps1      Get-CarryOverRowIds, Get-CarryOverRowState, Wait-CarryOverRows,
#                    Wait-CarryOverRowState, Invoke-CarryOverRowAction, Read-StepLabel,
#                    Read-PreviewDurationMilliseconds
# DragDrop.ps1       Send-FileDrop, Send-WindowKey, Send-ChordUntil
# WorkerFixture.ps1  Set-FixtureMode, Get-FixtureCatalogLogPath, Reset-FixtureCatalogLog,
#                    Read-FixtureCatalogLog, Wait-CastingRefreshObserved, Invoke-EdgeCatalogProbe
# Providers.ps1      Invoke-SmokeBoundedTool, Invoke-SmokePttsVersionProbe,
#                    Get-SmokeChildObservation, Get-SmokeOpusPartProbe
