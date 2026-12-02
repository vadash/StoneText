<#
.SYNOPSIS
    OnlineAnalysis worker phase: the Settings Test LLM probe, the Online source switch, an
    online analysis of the tiny dialogue book, its Review rows and GenderTag prefill, and the
    one FailedBlocks Activity warning the stub's malformed block produces.
#>

<#
.SYNOPSIS
    Runs the OnlineAnalysis worker flow, adding its evidence steps to $worker.Steps.

.PARAMETER worker
    The worker context: Name, Job, Driver, Steps, Repo, SmokeTemp.
#>
function Invoke-OnlineAnalysisWorkerFlow {
    param($worker)
    $job = $worker.Job
    $driver = $worker.Driver
    $steps = $worker.Steps

    $window = Get-MainWindow
    $mainHwnd = [IntPtr]$window.Current.NativeWindowHandle
    # No full-window shots: the ghost desktop's frames are blank by design, so the UIA reads
    # below are this scenario's evidence of record.
    Assert-SmokeAutomationIds -MainHwnd $mainHwnd -Ids @('RailBook', 'ImportButton', 'AnalyzeButton')

    # ---- The Settings Test LLM probe over the staged stub entry. ----
    $null = Invoke-RailEntry $mainHwnd 'Settings' 'SettingsEdgeSockets'
    Invoke-ButtonById $mainHwnd 'SettingsTestLlm' -Seconds 60
    $probeStatus = Wait-UiaCondition -Driver $driver -PollMilliseconds 300 -TimeoutSeconds 90 `
        -Description 'the Test LLM probe to report LLM ok' -Probe {
        $text = Read-ElementName $mainHwnd 'SettingsStatus'
        if ($text -match 'LLM ok') { $text } else { $null }
    } -StateOf { param($value) "settings status '$(Read-ElementName $mainHwnd 'SettingsStatus')'" }
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step       = 'probe-status'
            statusText = [string]$probeStatus
            llmOk      = ([string]$probeStatus -match 'LLM ok')
        })

    # ---- The Online source switch on the Book screen. ----
    $null = Invoke-RailEntry $mainHwnd 'RailBook' 'ImportButton'
    $onlineRadio = Wait-ElementById $mainHwnd 'AttributionSourceOnline' -Seconds 20
    $selectPattern = $onlineRadio.GetCurrentPattern(
        [System.Windows.Automation.SelectionItemPattern]::Pattern)
    $selectPattern.Select()
    # The Online options expander renders only while the Online source is selected, so its
    # appearance is the proof the switch landed.
    $expander = Wait-ElementById $mainHwnd 'OnlineOptionsExpander' -Seconds 20
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step            = 'online-source'
            selected        = ($null -ne $expander)
            expanderPresent = ($null -ne $expander)
        })

    # ---- Import and the online analysis over the local stub. ----
    # Online analysis runs in-process: there is no analysis worker python to wait on, so the
    # stabilized Review rows are the proof the run finished.
    Import-EpubThroughPicker $window ([string]$job.BookStem)
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'import'; bookStem = [string]$job.BookStem })
    Invoke-AppButton ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'AnalyzeButton' | Out-Null
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'analyze-clicked'; source = 'online' })
    $reviewRows = Wait-ReviewRows $mainHwnd { param($all) $all.Count -ge 1 }
    $reviewNames = @($reviewRows | ForEach-Object { if ($_.parsed) { [string]$_.parsed.name } else { '' } })
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step      = 'review-rows'
            count     = $reviewRows.Count
            names     = @($reviewNames)
            summaries = @($reviewRows | ForEach-Object { [string]$_.summary })
        })

    # ---- The GenderTag prefill on the Casting screen. ----
    $null = Invoke-RailEntry $mainHwnd 'RailCasting' 'CastingHeader'
    $roleIds = Get-RoleRowIds $mainHwnd
    $specialIds = @('CastingRoleRow:narrator', 'CastingRoleRow:unknown-speaker',
        'CastingRoleRow:fallback-female', 'CastingRoleRow:fallback-male')
    $characterIds = @($roleIds | Where-Object { $specialIds -notcontains $_ })
    $genderRows = @()
    foreach ($roleId in $characterIds) {
        $state = Get-RoleRowState $mainHwnd $roleId
        if ($null -eq $state) { continue }
        $genderRows += [ordered]@{
            roleId         = $roleId
            assignment     = [string]$state.assignment
            preferenceChip = [string]$state.preferenceChip
            accessibleName = [string]$state.accessibleName
        }
    }
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step          = 'gender-tag'
            roleRowIds    = @($roleIds)
            characterRows = @($genderRows)
        })

    # ---- The one FailedBlocks Activity warning the stub's malformed block produces. ----
    Set-FilterToggle $mainHwnd 'ActivityProblemsOnly' $false
    $warning = Wait-UiaCondition -Driver $driver -PollMilliseconds 400 -TimeoutSeconds 60 `
        -Description 'the Activity dock to list the unanalyzed-block warning' -Probe {
        $list = Find-ElementById $mainHwnd 'ActivityList'
        if ($null -eq $list) { return $null }
        $itemCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::ListItem)
        $names = @($list.FindAll(
                [System.Windows.Automation.TreeScope]::Descendants, $itemCondition) |
            ForEach-Object { [string]$_.Current.Name })
        $match = @($names | Where-Object { $_ -match 'could not be analyzed' })
        if ($match.Count -ge 1) { [string]$match[0] } else { $null }
    } -StateOf { param($value) 'the Activity list rows without the warning line' }
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step        = 'activity-warning'
            warningText = [string]$warning
            found       = ($null -ne $warning)
        })

    # Ghost-desktop close: UIA WindowPattern.Close() is lossy there, so post WM_CLOSE and prove
    # the window gone; the parent's exit code is the proof.
    Close-AppWindow $window
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'window-closed' })
}
