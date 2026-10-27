<#
.SYNOPSIS
    Close requests and teardown for the app window, plus the two element lookups the
    casting helpers start from. Threads that drive the window own the process proof.
#>

# UIA WindowPattern.Close() is lossy on a ghost desktop: it reports success while the window
# stays open and the process stays alive (docs/history.md, "UIA WindowPattern.Close() is
# lossy on a ghost win32 desktop"). Close requests therefore post WM_CLOSE directly; the
# parent's app-exit and exit-code evidence remains the process proof, not these helpers.
function Request-AppClose {
    param([System.Windows.Automation.AutomationElement]$Window)
    [void][StoneTextSmoke.DialogNative]::PostMessageW([IntPtr]$Window.Current.NativeWindowHandle, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)
}

function Close-AppWindow {
    param([System.Windows.Automation.AutomationElement]$Window, [int]$Seconds = 20)
    $hwnd = [IntPtr]$Window.Current.NativeWindowHandle
    Request-AppClose $Window
    $closed = Wait-UiaWindowClosed -Driver $driver -WindowHandle $hwnd -TimeoutSeconds $Seconds -Optional
    if ($null -eq $closed) {
        throw ("the application window 0x{0:X} did not close after WM_CLOSE." -f $hwnd.ToInt64())
    }
}

function Find-ElementById {
    param([IntPtr]$MainHwnd, [string]$Id)
    if ($MainHwnd -eq [IntPtr]::Zero) { return $null }
    return Find-UiaElement -Driver $driver -Window $MainHwnd `
        -Where { param($element) ([string]$element.Current.AutomationId) -eq $Id }
}

function Wait-ElementById {
    param([IntPtr]$MainHwnd, [string]$Id, [int]$Seconds = 30)
    return Wait-UiaElement -Driver $driver -Window $MainHwnd -TimeoutSeconds $Seconds `
        -Description "element '$Id' reachable through the UIA tree" `
        -Where { param($element) ([string]$element.Current.AutomationId) -eq $Id }
}
