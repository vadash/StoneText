<#
.SYNOPSIS
    ImportInteraction: the real Import EPUB picker flow on the scenario's per-run ghost desktop.
#>

New-SmokeScenario -Name 'ImportInteraction' -TimeoutSeconds 90 -WorkerFields @('ToggleRows') `
    -Description 'Real Import EPUB picker flow on the per-run ghost desktop, chapter rows toggled, clean exit.' `
    -Prepare {
        param($smoke)
        # One file per folder: the picker view is virtualized, so the fixture must be the
        # visible item where the dialog opens (the app's working directory).
        $fixtureDir = Join-Path $smoke.SmokeRoot 'fixture-import'
        New-Item -ItemType Directory -Force -Path $fixtureDir | Out-Null
        $null = Install-FixtureBook -Name 'fixture.epub' -DestinationDir $fixtureDir
        $dataRoot = Join-Path $smoke.SmokeRoot 'data-import'
        New-Item -ItemType Directory -Force -Path $dataRoot | Out-Null
        return @{ FixtureDir = $fixtureDir; DataRoot = $dataRoot }
    } `
    -ParentFlow {
        param($smoke, $fixture)
        # The import window runs on this scenario's per-run desktop like every other
        # smoke: the OS file picker works there (proven by the casting scenarios), so no
        # smoke window ever appears on the user's desktop. The final focus check still
        # fails the run if a smoke process ever owned the foreground window.
        # Working directory = the fixture folder: the app's picker starts in the launch
        # directory, so the dialog opens straight at fixture.epub.
        $app = $smoke.StartApp(@{
            AppDir = $smoke.PublishDir; DataRoot = $fixture.DataRoot
            Tag = 'import-run'; WorkingDirectory = $fixture.FixtureDir
        })
        try {
            $job = $smoke.InvokeWorker(@{
                Scenario = 'ImportInteraction'; ProcessId = $app.Pid; TimeoutSeconds = 90
                ToggleRows = @(1, 9)
            })
            $exitCode = $smoke.WaitExit($app, 30)
            $workTrees = @(Get-ChildItem (Join-Path $fixture.DataRoot 'work') -Directory -ErrorAction SilentlyContinue | ForEach-Object {
                [ordered]@{ id = $_.Name; areas = @(Get-ChildItem $_.FullName -Directory | ForEach-Object Name) }
            })
            $steps = New-EvidenceStepList
            Add-EvidenceStep -Steps $steps -Step @{ step = 'app-exit'; exitCode = $exitCode }
            Add-EvidenceStep -Steps $steps -Step @{ step = 'worker'; ok = [bool]$job.ok; error = $job.error; steps = $job.steps }
            Add-EvidenceStep -Steps $steps -Step @{ step = 'work-trees'; trees = @($workTrees) }
            return @{
                Steps  = $steps
                Report = [ordered]@{
                    worker         = $job
                    exitCode       = $exitCode
                    ownedWorkTrees = $workTrees
                }
            }
        } finally {
            $smoke.StopApp($app)
        }
    } `
    -WorkerFlow {
        param($worker)
        $window = Get-MainWindow
        Save-UiaScreenshot -Driver $worker.Driver -Element $window -Name 'main-window-empty'

        # Real user path: click Import EPUB..., then double-click the fixture in the
        # OS file picker. UIA root-children cannot see the picker (an owned window);
        # discovery goes through Win32 and interaction through its own UIA provider.
        $button = Wait-UiaElement -Driver $worker.Driver -Window $window -ControlType ([System.Windows.Automation.ControlType]::Button) `
            -Description 'the Import button in the main window'
        Invoke-UiaElement -Element $button
        Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'import-button-invoked' })

        $dialogHwnd = [IntPtr](Wait-UiaCondition -Driver $worker.Driver `
                -Description "the 'Import EPUB' file dialog of process $($worker.Job.ProcessId)" `
                -Probe {
                $handle = [StoneTextSmoke.DialogNative]::FileDialogOfPid([uint32]$worker.Job.ProcessId)
                if ($handle -eq [IntPtr]::Zero) { $null } else { $handle }
            } -StateOf {
                param($value)
                if ($null -eq $value) { 'file dialog not open' } else { 'file dialog open' }
            })
        $dialog = [System.Windows.Automation.AutomationElement]::FromHandle($dialogHwnd)
        Save-UiaScreenshot -Driver $worker.Driver -Element $dialog -Name 'file-dialog'

        # Double-click the fixture in the shell view: the provider-side invoke is the
        # dialog's own accept path; native message synthesis does not reach it.
        $itemCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)
        $item = Wait-UiaCondition -Driver $worker.Driver -Description "the 'fixture.epub' item in the file dialog" `
            -Probe {
            $liveDialog = [System.Windows.Automation.AutomationElement]::FromHandle($dialogHwnd)
            $match = $null
            foreach ($candidate in $liveDialog.FindAll([System.Windows.Automation.TreeScope]::Descendants, $itemCondition)) {
                $candidateName = $candidate.Current.Name
                if ($candidateName -eq 'fixture' -or $candidateName -eq 'fixture.epub') { $match = $candidate; break }
            }
            $match
        } -StateOf {
            param($value)
            if ($null -eq $value) { 'no fixture list item' } else { Get-UiaElementState -Element $value }
        }
        Invoke-UiaElement -Element $item
        Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'fixture-invoked'; name = $item.Current.Name })

        # The dialog must close. If a visible error MessageBox appears instead, the
        # import failed: surface its text.
        Wait-UiaCondition -Driver $worker.Driver -Description 'the file dialog to close after accepting the fixture' `
            -Probe { [StoneTextSmoke.DialogNative]::FileDialogOfPid([uint32]$worker.Job.ProcessId) -eq [IntPtr]::Zero } `
            -StateOf { param($value) if ($value) { 'file dialog closed' } else { 'file dialog still open' } }
        $failureDialog = Wait-UiaDialog -Driver $worker.Driver -TimeoutSeconds 5 -Optional
        if ($null -ne $failureDialog) {
            $textCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)
            $lines = @()
            foreach ($t in $failureDialog.FindAll([System.Windows.Automation.TreeScope]::Descendants, $textCondition)) { $lines += $t.Current.Name }
            Save-UiaScreenshot -Driver $worker.Driver -Element $failureDialog -Name 'import-failure-dialog'
            throw ('Import failed in the UI: ' + ($lines -join ' | '))
        }
        Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'file-dialog-accepted' })

        # The 12-spine fixture renders ten edge rows: ChapterEdgeRows shows the first
        # five and last five of a book over ten chapters, presentation-only. The window
        # also holds three casting accent-filter checkboxes ('US accent', 'UK accent',
        # 'Other accents'), so the count is scoped by the chapter row label
        # '<spine>: <href>' (ChapterRowViewModel.Label) and stays in row order for the
        # index-based toggles below. Every poll reads through the saved window handle:
        # a root-children re-scan is unreliable after the owned dialog episode, while
        # handle-based element access reads the live subtree.
        $mainHwnd = [IntPtr]$window.Current.NativeWindowHandle
        $checkBoxCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::CheckBox)
        $chapterRowPattern = '^\d+: '
        $lastCount = @{ count = 0 }
        $boxes = Wait-UiaCondition -Driver $worker.Driver -Description '10 edge chapter checkboxes' -Optional -Probe {
            $liveWindow = [System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)
            if ($null -eq $liveWindow) { $lastCount.count = 0; return @() }
            $found = @($liveWindow.FindAll([System.Windows.Automation.TreeScope]::Descendants, $checkBoxCondition) |
                Where-Object { $_.Current.Name -match $chapterRowPattern })
            $lastCount.count = $found.Count
            if ($found.Count -eq 10) { return ,$found }
            return @()
        } -StateOf {
            param($value)
            "edge chapter checkbox count $($lastCount.count), expected 10"
        }
        if ($null -eq $boxes) {
            $window = [System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)
            $types = @{}
            $everything = $window.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
            foreach ($element in $everything) {
                $t = [string]$element.Current.ControlType.ProgrammaticName
                if (-not $types.ContainsKey($t)) { $types[$t] = 0 }
                $types[$t] = $types[$t] + 1
            }
            Save-UiaScreenshot -Driver $worker.Driver -Element $window -Name 'edge-rows-failure'
            $summary = ($types.GetEnumerator() | Sort-Object Name | ForEach-Object { "$($_.Key)=$($_.Value)" }) -join ' '
            throw "Edge rows did not render as 10 chapter checkboxes (last count $($lastCount.count)). Controls: $summary"
        }
        $names = @()
        foreach ($box in $boxes) { $names += $box.Current.Name }
        Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'edge-rows'; count = $boxes.Count; names = $names })
        Save-UiaScreenshot -Driver $worker.Driver -Element $window -Name 'edge-rows'

        # Every row starts included; the toggles switch exactly the requested rows off.
        foreach ($box in $boxes) {
            $state = Get-UiaToggleState -Element $box
            if ($state -ne 'On') { throw "Edge row '$($box.Current.Name)' did not start included (state: $state)." }
        }
        Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'edge-rows-initially-included' })

        foreach ($index in @($worker.Job.ToggleRows)) {
            [void](Set-UiaToggle -Element $boxes[$index] -Want $false)
            Wait-UiaSettle -Driver $worker.Driver -Milliseconds 200 -Reason 'chapter toggle settle'
        }

        $expectedOff = @{}
        foreach ($index in @($worker.Job.ToggleRows)) { $expectedOff[[int]$index] = $true }
        $lastMismatches = @{ value = @() }
        $verified = Wait-UiaCondition -Driver $worker.Driver -PollMilliseconds 300 -TimeoutSeconds 5 -Optional `
            -Description 'the checkbox states after toggling' `
            -Probe {
            $mismatches = @()
            for ($index = 0; $index -lt $boxes.Count; $index++) {
                $state = Get-UiaToggleState -Element $boxes[$index]
                $want = if ($expectedOff.ContainsKey($index)) { 'Off' } else { 'On' }
                if ($state -ne $want) { $mismatches += "row $index ('$($boxes[$index].Current.Name)') is $state, expected $want" }
            }
            $lastMismatches.value = $mismatches
            $mismatches.Count -eq 0
        } -StateOf {
            param($value)
            if ($value) { 'all checkbox states match' } else { $lastMismatches.value -join '; ' }
        }
        if ($null -eq $verified) { throw ("Checkbox states wrong after toggling: " + ($lastMismatches.value -join '; ')) }
        Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'toggle-states-verified'; toggledOff = @($worker.Job.ToggleRows) })
        Save-UiaScreenshot -Driver $worker.Driver -Element $window -Name 'edge-rows-toggled'

        # Ghost-desktop close: UIA WindowPattern.Close() is lossy there (docs/history.md),
        # so post WM_CLOSE and prove the window gone; the parent's exit code is the proof.
        Close-AppWindow $window
        Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'window-closed' })
    } `
    -Verdict 'ImportInteraction'
