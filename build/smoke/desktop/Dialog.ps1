<#
.SYNOPSIS
    Message-box reading and dismissal, the main-window lookup, and the app button and
    OS file-picker paths the scenarios drive. These close over the harness-scope $driver,
    $job, and $steps.
#>

# UIA cannot see into this app's native MessageBox subtree (empty Descendants even while
# the dialog paints); read the Static children through Win32 instead, which cannot lie.
function Read-MessageBoxText {
    param([IntPtr]$DialogHwnd)
    $lines = @()
    $prev = [IntPtr]::Zero
    while ($true) {
        # [NullString]::Value, not $null: PowerShell marshals $null string P/Invoke args as
        # an EMPTY title filter (matches only empty captions) instead of no filter.
        $staticHwnd = [StoneTextSmoke.DialogNative]::FindWindowExW($DialogHwnd, $prev, 'Static', [NullString]::Value)
        if ($staticHwnd -eq [IntPtr]::Zero) { break }
        $prev = $staticHwnd
        # WM_GETTEXTLENGTH (0x000E) then WM_GETTEXT (0x000D): SendMessage crosses into the
        # owner process and its modal loop serves it, unlike GetWindowTextW for children.
        $len = [int][StoneTextSmoke.DialogNative]::SendMessageW($staticHwnd, 0x000E, [IntPtr]::Zero, [IntPtr]::Zero)
        if ($len -gt 0) {
            $sb = New-Object System.Text.StringBuilder ($len + 1)
            [void][StoneTextSmoke.DialogNative]::SendMessageGetTextW($staticHwnd, 0x000D, [IntPtr]($len + 1), $sb)
            $t = $sb.ToString()
            if ($t) { $lines += $t }
        }
    }
    return $lines
}

function Invoke-OkButton {
    param([System.Windows.Automation.AutomationElement]$Window)
    $dialogHwnd = [IntPtr]$Window.Current.NativeWindowHandle
    # Retry the caption lookup briefly (the dialog can still be painting its content), then
    # fall back to WM_CLOSE, which dismisses a MessageBox exactly like its OK button.
    $clicked = Wait-UiaCondition -Driver $driver -PollMilliseconds 250 -TimeoutSeconds 5 -Optional `
        -Description ('the OK button of dialog 0x{0:X}' -f $dialogHwnd.ToInt64()) `
        -Probe {
        $buttonHwnd = [StoneTextSmoke.DialogNative]::FindWindowExW($dialogHwnd, [IntPtr]::Zero, 'Button', 'OK')
        if ($buttonHwnd -eq [IntPtr]::Zero) { $null } else { $buttonHwnd }
    } -StateOf {
        param($value)
        if ($null -eq $value) { 'OK button not found' } else { 'OK button found' }
    }
    if ($null -ne $clicked) {
        # BM_CLICK drives the native dialog without needing window-station input access.
        [void][StoneTextSmoke.DialogNative]::PostMessageW([IntPtr]$clicked, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero)
        return $true
    }
    [void][StoneTextSmoke.DialogNative]::PostMessageW($dialogHwnd, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)
    return $true
}

# The window's own title carries the shipped version ("StoneText 4.0.0"), and the process also
# owns unrelated top-level windows on its desktop (the UAC input-indicator overlays sit under the
# same pid), so the main window is the process's one top-level window whose name starts with the
# product name and whose control type is a window.
function Get-MainWindow {
    return Wait-UiaCondition -Driver $driver `
        -Description "the application's main window of process $($job.ProcessId)" -Probe {
        $root = [System.Windows.Automation.AutomationElement]::RootElement
        $pidCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ProcessIdProperty, [int]$job.ProcessId)
        foreach ($candidate in $root.FindAll([System.Windows.Automation.TreeScope]::Children, $pidCondition)) {
            if ($candidate.Current.Name -like 'StoneText*' -and
                $candidate.Current.ControlType -eq [System.Windows.Automation.ControlType]::Window) {
                return $candidate
            }
        }
        return $null
    } -StateOf {
        param($value)
        'the application main window is not in the UIA tree'
    }
}

function Invoke-AppButton {
    param([System.Windows.Automation.AutomationElement]$Window, [string]$AutomationId)
    # A real user waits for the button to become clickable (async import finishes, failure
    # settles); the state report keeps a found-but-disabled button visible in the timeout.
    $seen = @{ element = $null }
    $button = Wait-UiaCondition -Driver $driver -Description "enabled button '$AutomationId'" `
        -Probe {
        $candidate = Find-UiaElement -Driver $driver -Window $Window -AutomationId $AutomationId
        $seen.element = $candidate
        if ($null -ne $candidate -and $candidate.Current.IsEnabled) { $candidate } else { $null }
    } -StateOf {
        param($value)
        if ($null -ne $seen.element) { Get-UiaElementState -Element $seen.element } else { 'element not found' }
    }
    Invoke-UiaElement -Element $button
    return $button
}

# Real user path through the OS picker: invoke Import, then accept the single book file the
# dialog opens on. Throws if the import itself failed (visible error dialog).
function Import-EpubThroughPicker {
    param([System.Windows.Automation.AutomationElement]$Window, [string]$FileNameStem)
    Invoke-AppButton $Window 'ImportButton' | Out-Null
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'import-button-invoked' })

    $dialogHwnd = [IntPtr](Wait-UiaCondition -Driver $driver `
            -Description "the 'Import EPUB' file dialog of process $($job.ProcessId)" `
            -Probe {
            $handle = [StoneTextSmoke.DialogNative]::FileDialogOfPid([uint32]$job.ProcessId)
            if ($handle -eq [IntPtr]::Zero) { $null } else { $handle }
        } -StateOf {
            param($value)
            if ($null -eq $value) { 'file dialog not open' } else { 'file dialog open' }
        })
    $dialog = [System.Windows.Automation.AutomationElement]::FromHandle($dialogHwnd)
    Save-UiaScreenshot -Driver $driver -Element $dialog -Name 'file-dialog'

    $itemCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)
    $item = Wait-UiaCondition -Driver $driver -Description "book '$FileNameStem' in the file dialog" `
        -Probe {
        $liveDialog = [System.Windows.Automation.AutomationElement]::FromHandle($dialogHwnd)
        $match = $null
        foreach ($candidate in $liveDialog.FindAll([System.Windows.Automation.TreeScope]::Descendants, $itemCondition)) {
            if ($candidate.Current.Name -like "$FileNameStem*") { $match = $candidate; break }
        }
        $match
    } -StateOf {
        param($value)
        if ($null -eq $value) { "no list item named like '$FileNameStem*'" } else { Get-UiaElementState -Element $value }
    }
    Invoke-UiaElement -Element $item
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'book-invoked'; name = $item.Current.Name })

    Wait-UiaCondition -Driver $driver -Description "the file dialog to close after accepting '$FileNameStem'" `
        -Probe { [StoneTextSmoke.DialogNative]::FileDialogOfPid([uint32]$job.ProcessId) -eq [IntPtr]::Zero } `
        -StateOf { param($value) if ($value) { 'file dialog closed' } else { 'file dialog still open' } }
    $failureDialog = Wait-UiaDialog -Driver $driver -TimeoutSeconds 5 -Optional
    if ($null -ne $failureDialog) {
        $textCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)
        $lines = @()
        foreach ($t in $failureDialog.FindAll([System.Windows.Automation.TreeScope]::Descendants, $textCondition)) { $lines += $t.Current.Name }
        Save-UiaScreenshot -Driver $driver -Element $failureDialog -Name 'import-failure-dialog'
        throw ('Import failed in the UI: ' + ($lines -join ' | '))
    }
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'file-dialog-accepted' })
}

# Any app MessageBox during casting is an unexpected failure: fail with its real text. A
# catalog refresh that fails while a catalog is already held surfaces nothing at all, so a
# dialog here always means something the smoke did not anticipate.
function Read-AppDialogLines {
    $dialogHwnd = [StoneTextSmoke.DialogNative]::MessageBoxOfPid([uint32]$job.ProcessId, 'StoneText')
    if ($dialogHwnd -eq [IntPtr]::Zero) { return $null }
    return (Read-MessageBoxText $dialogHwnd)
}
