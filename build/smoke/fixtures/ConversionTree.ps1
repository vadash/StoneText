# The conversion work tree the conversion scenarios observe: a per-conversion directory under the
# run's data root that holds the snapshot and recovery records, and the status line the screen
# shows while that conversion runs. Test infrastructure only; product code untouched.
function Get-ConversionTree {
    # The work directories that hold both records right now, so a directory caught between the
    # two writes is not a tree yet.
    param([string]$Parent)
    if (-not (Test-Path -LiteralPath $Parent)) { return @() }
    return @(Get-ChildItem -LiteralPath $Parent -Directory | Where-Object {
            (Test-Path -LiteralPath (Join-Path $_.FullName 'snapshot.json')) -and
            (Test-Path -LiteralPath (Join-Path $_.FullName 'recovery.json'))
        })
}

function Read-ConversionStatus {
    # The Activity dock owns the live stage since the Conversion page's own status line was
    # removed: "Synthesizing speech · 3 of 23 chunks · 0 of 2 chapter parts".
    param([IntPtr]$MainHwnd)
    $element = Find-ElementById $MainHwnd 'ActivityState'
    if ($null -eq $element) { return '' }
    return [string]$element.Current.Name
}

# The rail's settled word: In progress, Finalized, Cleanup pending, Complete, Failed, Cancelled.
function Read-ConversionRailStatus {
    param([IntPtr]$MainHwnd)
    $element = Find-ElementById $MainHwnd 'RailConversionStatus'
    if ($null -eq $element) { return '' }
    return [string]$element.Current.Name
}

# The dock's row messages in order. The conversion's phase and completion sentences live here
# since the progress moved off the Conversion page; empty while the dock lists nothing.
function Read-ActivityDockLines {
    param([IntPtr]$MainHwnd)
    $list = Find-ElementById $MainHwnd 'ActivityList'
    if ($null -eq $list) { return @() }
    $messageCondition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'ActivityRowMessage')
    $found = @($list.FindAll([System.Windows.Automation.TreeScope]::Descendants, $messageCondition))
    if ($found.Count -eq 0) { return @() }
    $lines = @()
    foreach ($message in $found) {
        try {
            $textPattern = $message.GetCurrentPattern([System.Windows.Automation.TextPattern]::Pattern)
            $lines += [string]$textPattern.DocumentRange.GetText(-1).Trim()
        } catch {
            $lines += [string]$message.Current.Name
        }
    }
    return @($lines | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
}
