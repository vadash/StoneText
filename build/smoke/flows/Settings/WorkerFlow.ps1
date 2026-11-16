<#
.SYNOPSIS
    Settings worker phase: opens the rail Settings screen, reads the seeded Edge sockets, edits 3,
    commits by moving focus off the field, reads the restart line, and closes the window through
    WM_CLOSE.
#>

function Read-SettingsValue {
    param([IntPtr]$MainHwnd, [string]$Id)
    $element = Find-ElementById $MainHwnd $Id
    if ($null -eq $element) { return '' }
    try {
        return [string]($element.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value)
    } catch {
        return ''
    }
}

# The status line carries the commit's one sentence; a refusal also lands here, so the wait keeps
# the last text for the evidence trail instead of throwing on a refusal.
function Read-SettingsStatusWhenCommitted {
    param([IntPtr]$MainHwnd, [int]$Seconds = 20)
    $last = @{ text = '' }
    $committed = Wait-UiaCondition -Driver $driver -PollMilliseconds 200 -TimeoutSeconds $Seconds -Optional `
        -Description 'the Settings status line to name the restart requirement' -Probe {
        $last.text = Read-ElementName $MainHwnd 'SettingsStatus'
        if ($last.text -match 'Restart StoneText') { $last.text } else { $null }
    } -StateOf {
        param($value)
        "settings status '$($last.text)'"
    }
    if ($null -ne $committed) { return [string]$committed }
    return [string]$last.text
}

function Invoke-SettingsWorkerFlow {
    param($worker)
    $window = Get-MainWindow
    $mainHwnd = [IntPtr]$window.Current.NativeWindowHandle

    Invoke-ButtonById $mainHwnd 'Settings'
    $null = Wait-ElementById $mainHwnd 'SettingsEdgeSockets' -Seconds 30
    Wait-UiaSettle -Driver $worker.Driver -Milliseconds 300 -Reason 'settings screen swap settle'

    $seeded = Read-SettingsValue $mainHwnd 'SettingsEdgeSockets'
    Add-EvidenceStep -Steps $worker.Steps -Step ([ordered]@{ step = 'seeded-edge'; value = $seeded })

    $edgeBox = Wait-ElementById $mainHwnd 'SettingsEdgeSockets'
    $edgeBox.SetFocus()
    Set-UiaValue -Element $edgeBox -Value '3'
    $edited = Read-SettingsValue $mainHwnd 'SettingsEdgeSockets'
    Add-EvidenceStep -Steps $worker.Steps -Step ([ordered]@{
            step = 'edge-edited'; before = $seeded; after = $edited; expected = '3'
        })

    # Moving focus the way a user does commits the field; there is no save control to press.
    $nextField = Wait-ElementById $mainHwnd 'SettingsPhononGpu'
    $nextField.SetFocus()
    $status = Read-SettingsStatusWhenCommitted -MainHwnd $mainHwnd
    Add-EvidenceStep -Steps $worker.Steps -Step ([ordered]@{ step = 'restart-note'; text = $status })
    # The Preview control proves the audio-chain section survived layout edits: presence
    # alone is the assertion (a click would play audible audio, and sound is not isolated).
    $preview = Wait-ElementById $mainHwnd 'SettingsPreviewAudio' -Seconds 30
    Add-EvidenceStep -Steps $worker.Steps -Step ([ordered]@{
            step = 'preview-button'; present = $true
            enabled = [bool]$preview.Current.IsEnabled
        })

    Close-AppWindow $window
    Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'window-closed' })
}
