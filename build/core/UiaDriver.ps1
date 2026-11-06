<#
.SYNOPSIS
    One implementation of the UI Automation primitives the desktop smoke scenarios drive.

.DESCRIPTION
    This module owns UIA waits, deadline arithmetic, pattern invocation, window and process
    close waits, and element screenshots. Scenario bodies call these functions instead of
    computing deadlines, sleeping, or polling elements themselves; a timeout always reports
    the element searched for, the elapsed time, and the last observed state.

    The module loads without UIAutomationClient because its self-test must run on a machine
    with no interactive desktop. UIA types are referenced only inside function bodies that a
    live worker calls: PowerShell resolves them at call time, never at dot-source time. For
    the same reason no parameter is typed with a UIA type, since a param() block is resolved
    when the function is called and would fail inside the desktop-free checks run.

    The bodies live in build/core/uia/ and load in dependency order; each part is dot-sourced here
    so its functions land in this session, and no part emits anything at load.
#>

# The parts are listed through the one loader. It is loaded on demand because this file may be
# dot-sourced before build/core/BuildParts.ps1 has loaded (the smoke lane loads both directly).
if (-not (Get-Command Get-BuildPartPath -ErrorAction SilentlyContinue)) {
    . (Join-Path $PSScriptRoot 'BuildParts.ps1')
}

foreach ($part in (Get-BuildPartPath -Directory (Join-Path $PSScriptRoot 'uia') -Name @(
            'Driver.ps1',
            'Conditions.ps1',
            'Elements.ps1',
            'Windows.ps1',
            'Interactions.ps1',
            'Evidence.ps1'
        ))) { . $part }

# Driver.ps1        New-UiaDriver, Get-UiaWaitDeadline, Format-UiaTimeout, Format-UiaObserved
# Conditions.ps1    Test-UiaSatisfied, Get-UiaStableKey, Wait-UiaCondition, Wait-UiaSettle
# Elements.ps1      Get-UiaLiveElement, Find-UiaElement, Wait-UiaElement, Get-UiaElementState
# Windows.ps1       Wait-UiaWindow, Wait-UiaDialog, Wait-UiaWindowClosed, Wait-UiaProcessClosed
# Interactions.ps1  Invoke-UiaElement, Get-UiaToggleState, Set-UiaToggle, Set-UiaValue,
#                   Select-UiaItem, Set-UiaExpanded
# Evidence.ps1      Save-UiaScreenshot
