<#
.SYNOPSIS
    Bounded waits on the app's gated buttons, the chapter checkbox set, and the staged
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

# Chapters are every row of the book now, and the list virtualizes: only the rows in view are
# realized, so a count is the realized set, never the book's chapter total. The window also holds
# three casting accent-filter checkboxes ('US accent', 'UK accent', 'Other accents'), so the set
# is scoped by the chapter row label '<ordinal>: <title or fallback>' (ChapterRowViewModel.Label); the filtered
# sequence stays in row order for the index-based toggles.
function Get-ChapterCheckboxes {
    param([Parameter(Mandatory)]$Window)
    $live = Get-UiaLiveElement -Element $Window
    if ($null -eq $live) { return @() }
    $checkBoxCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::CheckBox)
    return @($live.FindAll([System.Windows.Automation.TreeScope]::Descendants, $checkBoxCondition) |
            Where-Object { $_.Current.Name -match '^\d+: ' })
}

# A book small enough to fit entirely in the bounded list realizes every chapter row, so the
# exact count is meaningful there; a longer book must use Wait-ChapterInclusion or
# Get-ChapterCheckboxes instead, because only the rows in view exist in the UIA tree.
function Wait-ChapterCheckboxes {
    param([System.Windows.Automation.AutomationElement]$Window, [int]$Expected)
    $lastCount = @{ count = 0 }
    return Wait-UiaCondition -Driver $driver -Description "$Expected chapter checkboxes" -Probe {
        $found = @(Get-ChapterCheckboxes -Window $Window)
        $lastCount.count = $found.Count
        if ($found.Count -eq $Expected) { return , $found }
        return @()
    } -StateOf {
        param($value)
        "checkbox count $($lastCount.count), expected $Expected"
    }
}

# The count line and the chapter rows must agree after one bulk action: 'Include all' and
# 'Include none' move every chapter in one snapshot, and the virtualized list only realizes the
# rows in view, so the row check counts the realized checkboxes. ExpectedCount 0 skips the row
# count and an empty State skips the row states, which lets a caller wait for the count line of a
# book whose realized row count it does not know.
function Wait-ChapterInclusion {
    param(
        [IntPtr]$WindowHandle,
        [string]$ExpectedText,
        [int]$ExpectedCount = 0,
        [string]$State = '',
        [int]$Seconds = 10)
    $observed = @{ text = ''; count = 0; mismatches = @() }
    return Wait-UiaCondition -Driver $driver -PollMilliseconds 300 -TimeoutSeconds $Seconds `
        -Description "the chapter count line '$ExpectedText'" -Probe {
        $live = Get-UiaLiveElement -Element $WindowHandle
        if ($null -eq $live) { $observed.text = ''; $observed.count = 0; $observed.mismatches = @(); return $false }
        $countLine = Find-UiaElement -Driver $driver -Window $live -AutomationId 'ChapterCountText'
        $observed.text = if ($null -eq $countLine) { '' } else { [string]$countLine.Current.Name }
        $boxes = @(Get-ChapterCheckboxes -Window $live)
        $observed.count = $boxes.Count
        $observed.mismatches = if ($State) {
            @($boxes | Where-Object { (Get-UiaToggleState -Element $_) -ne $State })
        } else { @() }
        return ($observed.text -eq $ExpectedText -and
            (-not $ExpectedCount -or $boxes.Count -eq $ExpectedCount) -and
            $observed.mismatches.Count -eq 0)
    } -StateOf {
        param($value)
        $details = @($observed.mismatches | Select-Object -First 5 | ForEach-Object {
                "$($_.Current.Name) is $(Get-UiaToggleState -Element $_)"
            }) -join '; '
        $suffix = if ($details) { ": $details" } else { '' }
        "count line '$($observed.text)', $($observed.count) realized chapter checkboxes, $($observed.mismatches.Count) not $State$suffix"
    }
}

function Wait-WorkerPythonAlive {
    # The v4 screen warms previews in the background, so the app owns live python workers beside
    # the one the caller waits for. A caller that names a command-line marker sees only its worker.
    param([string]$Marker = '')
    $prefix = ''
    if ($job.AppDir) { $prefix = $job.AppDir.TrimEnd('\').ToLowerInvariant() }
    $markerText = $Marker.ToLowerInvariant()
    return Wait-UiaCondition -Driver $driver -Description 'a BookNLP worker python process' -PollMilliseconds 500 `
        -Probe {
        $workers = @(Get-CimInstance Win32_Process -Filter "Name = 'python.exe'" | Where-Object {
                $command = if ($_.CommandLine) { $_.CommandLine.ToLowerInvariant() } else { '' }
                (-not $prefix -or $command.Contains($prefix)) -and (-not $markerText -or $command.Contains($markerText))
            })
        if ($workers.Count -eq 0) { return @() }
        return @($workers | ForEach-Object { "{0}: {1}" -f $_.ProcessId, $_.CommandLine })
    } -StateOf {
        param($value)
        if ($null -eq $value) { 'no worker python process' } else { "$($value.Count) worker python processes" }
    }
}

function Wait-WorkerPythonGone {
    param([int]$Seconds = 60, [string]$Marker = '')
    $prefix = ''
    if ($job.AppDir) { $prefix = $job.AppDir.TrimEnd('\').ToLowerInvariant() }
    $markerText = $Marker.ToLowerInvariant()
    $gone = Wait-UiaCondition -Driver $driver -Description 'the worker python processes to exit' `
        -TimeoutSeconds $Seconds -Optional -PollMilliseconds 500 -Probe {
        $remaining = @(Get-CimInstance Win32_Process -Filter "Name = 'python.exe'" | Where-Object {
                $command = if ($_.CommandLine) { $_.CommandLine.ToLowerInvariant() } else { '' }
                (-not $prefix -or $command.Contains($prefix)) -and (-not $markerText -or $command.Contains($markerText))
            })
        $remaining.Count -eq 0
    } -StateOf {
        param($value)
        if ($value) { 'no worker python process' } else { 'worker python process running' }
    }
    return ($null -ne $gone)
}
