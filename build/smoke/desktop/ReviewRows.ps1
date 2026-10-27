<#
.SYNOPSIS
    Review-row access: the ranked-summary snapshot, the per-row user-visible state, the row
    container and its selection/name controls, the edit-gate wait, and the post-edit settle.
    Every read re-fetches from the window handle because each edit rebuilds all rows.
#>

# Review rows are the ranked Text summaries 'N. Name — M dialogue passages …'; scenarios
# poll Get-ReviewRowsOnce so the bounded disk sampler can interleave with row reads.
function Get-ReviewRowsOnce {
    param([System.Windows.Automation.AutomationElement]$Window)
    $textCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)
    $names = @()
    foreach ($element in $Window.FindAll([System.Windows.Automation.TreeScope]::Descendants, $textCondition)) {
        if ($element.Current.Name -match '^\d+\. .+ dialogue passages?') { $names += $element.Current.Name }
    }
    return , $names
}

# Full user-visible state of every review row: the 'ReviewRow:{CharacterId}' container, its
# selection checkbox, its name editor value, and the ranked summary parsed into fields so the
# parent can gate on consumer behavior (rename moved only the name, merge kept the count sum
# and alias union) instead of raw substrings. Rows are read in document order, which is rank
# order; every call re-fetches from the window handle because each edit rebuilds all rows.
function Read-ReviewRowState {
    param([IntPtr]$MainHwnd)
    $window = [System.Windows.Automation.AutomationElement]::FromHandle($MainHwnd)
    $textCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)
    $selectCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'ReviewRowSelect')
    $nameCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'ReviewRowName')
    $rows = @()
    $seen = @()
    foreach ($element in $window.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
        $rowId = [string]$element.Current.AutomationId
        if ($rowId -notlike 'ReviewRow:*' -or $seen -contains $rowId) { continue }
        $seen += $rowId
        $summary = ''
        foreach ($text in $element.FindAll([System.Windows.Automation.TreeScope]::Descendants, $textCondition)) {
            if ($text.Current.Name -match '^\d+\. ') { $summary = $text.Current.Name; break }
        }
        $parsed = $null
        if ($summary -match '^(\d+)\. (.+?) — (\d+) dialogue passages?(?: — aliases: (.*))?$') {
            # Statement-valued hashtable members unroll in PS 5.1: a single-element array
            # collapses to its scalar and an empty one becomes $null (serialized as {}),
            # which the parent's alias-union gate then reads as junk. Build the array in a
            # variable first so it survives serialization as a real array.
            $aliasList = @()
            if ($Matches[4]) { $aliasList = @($Matches[4] -split ', ') }
            $parsed = @{
                rank    = [int]$Matches[1]
                name    = $Matches[2]
                count   = [int]$Matches[3]
                aliases = $aliasList
            }
        }
        $checkbox = $element.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $selectCondition)
        $editor = $element.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $nameCondition)
        $rows += [ordered]@{
            rowId        = $rowId
            characterId  = $rowId.Substring('ReviewRow:'.Length)
            summary      = $summary
            parsed       = $parsed
            selected     = ($null -ne $checkbox -and (Get-UiaToggleState -Element $checkbox) -eq 'On')
            proposedName = $(if ($null -ne $editor) { $editor.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value } else { '' })
        }
    }
    return , $rows
}

function Get-ReviewRowContainer {
    param([IntPtr]$MainHwnd, [string]$RowId)
    $window = [System.Windows.Automation.AutomationElement]::FromHandle($MainHwnd)
    $condition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $RowId)
    $container = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
    if ($null -eq $container) { throw "review row not found: $RowId" }
    return $container
}

function Set-ReviewRowSelected {
    param([IntPtr]$MainHwnd, [string]$RowId, [bool]$Want)
    $selectCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'ReviewRowSelect')
    $checkbox = (Get-ReviewRowContainer $MainHwnd $RowId).FindFirst([System.Windows.Automation.TreeScope]::Descendants, $selectCondition)
    if ($null -eq $checkbox) { throw "selection checkbox not found in $RowId" }
    [void](Set-UiaToggle -Element $checkbox -Want $Want)
}

# The name editor is driven through the ValuePattern like a real typist's result; the
# PropertyChanged binding carries the text into the row's ProposedName immediately.
function Set-ReviewRowProposedName {
    param([IntPtr]$MainHwnd, [string]$RowId, [string]$Value)
    $nameCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'ReviewRowName')
    $editor = (Get-ReviewRowContainer $MainHwnd $RowId).FindFirst([System.Windows.Automation.TreeScope]::Descendants, $nameCondition)
    if ($null -eq $editor) { throw "name editor not found in $RowId" }
    Set-UiaValue -Element $editor -Value $Value
}

# The edit gates requery through the dispatcher's CommandManager after a selection change;
# the driver wait reads the settled state instead of a pre-requery sample.
function Wait-EditButtonState {
    param([IntPtr]$MainHwnd, [bool]$RenameWant, [bool]$MergeWant, [int]$Seconds = 5)
    $last = @{ renameEnabled = $true; mergeEnabled = $true }
    $result = Wait-UiaCondition -Driver $driver -Description "edit gates rename=$RenameWant merge=$MergeWant" `
        -TimeoutSeconds $Seconds -Probe {
        try {
            $window = [System.Windows.Automation.AutomationElement]::FromHandle($MainHwnd)
            $renameButton = Find-UiaElement -Driver $driver -Window $window -AutomationId 'RenameReviewButton'
            $mergeButton = Find-UiaElement -Driver $driver -Window $window -AutomationId 'MergeReviewButton'
            $last.renameEnabled = ($null -ne $renameButton -and $renameButton.Current.IsEnabled)
            $last.mergeEnabled = ($null -ne $mergeButton -and $mergeButton.Current.IsEnabled)
            if ($last.renameEnabled -eq $RenameWant -and $last.mergeEnabled -eq $MergeWant) {
                @{ renameEnabled = $last.renameEnabled; mergeEnabled = $last.mergeEnabled }
            } else {
                $null
            }
        } catch {
            # Row rebuilds invalidate elements mid-read; the read is retried, not fatal.
            $last.renameEnabled = $false
            $last.mergeEnabled = $false
            $null
        }
    } -StateOf {
        param($value)
        "renameEnabled=$($last.renameEnabled), mergeEnabled=$($last.mergeEnabled)"
    }
    return $result
}

# Every edit rebuilds the rows, so each read is a fresh snapshot instead of stale elements.
# The comma keeps a one-row result an array: without it PowerShell unrolls the single row
# into a hashtable, and callers then read .Count as the hashtable's key count.
function Wait-ReviewRows {
    param([IntPtr]$MainHwnd, [scriptblock]$Predicate)
    $last = @{ count = 0 }
    $rows = Wait-UiaCondition -Driver $driver -Description 'the review rows to reach the expected post-edit state' `
        -Probe {
        $rows = Read-ReviewRowState $MainHwnd
        $last.count = $rows.Count
        if (& $Predicate $rows) { return , $rows }
        return @()
    } -StateOf {
        param($value)
        "review row count $($last.count)"
    }
    return , @($rows)
}
