<#
.SYNOPSIS
    ThemeToggle worker phase: reads the rail toggle's UIA name, switches it when asked, and
    closes the window through WM_CLOSE so the close path writes the saved state.
#>

function Get-ThemeToggleElement {
    param($Driver, [IntPtr]$MainHwnd, [int]$Seconds = 30)
    return Wait-UiaElement -Driver $Driver -Window $MainHwnd -AutomationId 'ThemeToggle' `
        -TimeoutSeconds $Seconds -Description "element 'ThemeToggle' reachable through the UIA tree"
}

function Invoke-ThemeToggleWorkerFlow {
    param($worker)
    $job = $worker.Job
    $steps = $worker.Steps
    $window = Get-MainWindow
    $mainHwnd = [IntPtr]$window.Current.NativeWindowHandle
    $toggle = Get-ThemeToggleElement -Driver $worker.Driver -MainHwnd $mainHwnd
    $name = [string]$toggle.Current.Name
    $expected = [string]$job.ExpectedName
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step = 'toggle-name'; name = $name; expected = $expected
        })
    if ($name -ne $expected) {
        throw "the ThemeToggle reads '$name'; this launch expected '$expected'."
    }

    if ([bool]$job.Toggle) {
        Invoke-UiaElement -Element $toggle
        $after = [string](Wait-UiaCondition -Driver $worker.Driver -PollMilliseconds 200 -TimeoutSeconds 30 `
                -Description "the ThemeToggle name to read 'Switch to dark mode'" -Probe {
                $current = Find-ElementById $mainHwnd 'ThemeToggle'
                if ($null -ne $current -and [string]$current.Current.Name -eq 'Switch to dark mode') {
                    return [string]$current.Current.Name
                }
                return $null
            } -StateOf {
                param($value)
                "ThemeToggle name '$(Read-ElementName $mainHwnd 'ThemeToggle')'"
            })
        Add-EvidenceStep -Steps $steps -Step ([ordered]@{
                step = 'toggle-switched'; before = $name; after = $after
            })
    }

    Close-AppWindow $window
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'window-closed' })
}
