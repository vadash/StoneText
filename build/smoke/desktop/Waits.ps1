<#
.SYNOPSIS
    Bounded waits on the app's gated buttons, the edge chapter checkbox set, and the staged
    worker python processes. Every poll and deadline delegates to the UIA driver.
#>

# One analysis attempt per conversion: after the attempt settles (success, failure, or
# cancellation) the Analyze command stays gated until a fresh import. Bounded poll of the
# gated (disabled) state so the settle cannot hang the worker.
function Wait-ButtonDisabled {
    param($Window, [string]$AutomationId, [int]$Seconds = 10)
    if ($null -eq $Window) { return $false }
    $gated = Wait-UiaCondition -Driver $driver -Description "button '$AutomationId' to become disabled" `
        -TimeoutSeconds $Seconds -Optional -Probe {
        $button = Find-UiaElement -Driver $driver -Window $Window -AutomationId $AutomationId
        if ($null -eq $button) { $null } else {
            try { -not $button.Current.IsEnabled } catch { $null }
        }
    } -StateOf {
        param($value)
        if ($null -eq $value) { 'button not found' } elseif ($value) { 'disabled' } else { 'enabled' }
    }
    return ($null -ne $gated)
}

# The window also holds three casting accent-filter checkboxes ('US accent', 'UK accent',
# 'Other accents'), so the count is scoped by the chapter row label '<spine>: <href>'
# (ChapterRowViewModel.Label); the filtered sequence stays in row order for the
# index-based toggles.
function Wait-EdgeCheckboxes {
    param([System.Windows.Automation.AutomationElement]$Window, [int]$Expected)
    $checkBoxCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::CheckBox)
    $chapterRowPattern = '^\d+: '
    $lastCount = @{ count = 0 }
    return Wait-UiaCondition -Driver $driver -Description "$Expected edge chapter checkboxes" -Probe {
        $live = Get-UiaLiveElement -Element $Window
        if ($null -eq $live) { $lastCount.count = 0; return @() }
        $found = @($live.FindAll([System.Windows.Automation.TreeScope]::Descendants, $checkBoxCondition) |
                Where-Object { $_.Current.Name -match $chapterRowPattern })
        $lastCount.count = $found.Count
        if ($found.Count -eq $Expected) { return , $found }
        return @()
    } -StateOf {
        param($value)
        "checkbox count $($lastCount.count), expected $Expected"
    }
}

function Wait-WorkerPythonAlive {
    $prefix = ''
    if ($job.AppDir) { $prefix = $job.AppDir.TrimEnd('\').ToLowerInvariant() }
    return Wait-UiaCondition -Driver $driver -Description 'a BookNLP worker python process' -PollMilliseconds 500 `
        -Probe {
        $workers = @(Get-CimInstance Win32_Process -Filter "Name = 'python.exe'" | Where-Object {
                -not $prefix -or ($_.CommandLine -and $_.CommandLine.ToLowerInvariant().Contains($prefix))
            })
        if ($workers.Count -eq 0) { return @() }
        return @($workers | ForEach-Object { "{0}: {1}" -f $_.ProcessId, $_.CommandLine })
    } -StateOf {
        param($value)
        if ($null -eq $value) { 'no worker python process' } else { "$($value.Count) worker python processes" }
    }
}

function Wait-WorkerPythonGone {
    param([int]$Seconds = 60)
    $prefix = ''
    if ($job.AppDir) { $prefix = $job.AppDir.TrimEnd('\').ToLowerInvariant() }
    $gone = Wait-UiaCondition -Driver $driver -Description 'the worker python processes to exit' `
        -TimeoutSeconds $Seconds -Optional -PollMilliseconds 500 -Probe {
        $remaining = @(Get-CimInstance Win32_Process -Filter "Name = 'python.exe'" | Where-Object {
                -not $prefix -or ($_.CommandLine -and $_.CommandLine.ToLowerInvariant().Contains($prefix))
            })
        $remaining.Count -eq 0
    } -StateOf {
        param($value)
        if ($value) { 'no worker python process' } else { 'worker python process running' }
    }
    return ($null -ne $gone)
}
