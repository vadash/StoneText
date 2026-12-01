<#
.SYNOPSIS
    ImportInteraction: the real Import EPUB picker flow on the scenario's per-run ghost desktop.
#>

New-SmokeScenario -Name 'ImportInteraction' -TimeoutSeconds 180 -WorkerFields @('ToggleRows') `
    -Description 'Real Import EPUB picker flow on the per-run ghost desktop: one import entry, 12 chapter rows toggled, bulk include none and all, then a 500-chapter book proving the bounded virtualized chapter list, clean exit.' `
    -Prepare {
    param($smoke)
    # The scenario launches from its own app copy, never from the publish folder:
    # Start-StoneText rewrites the launched config.json in place, so running on the
    # publish folder would leave a scratch data_root in the shipping bundle.
    $appDir = Join-Path $smoke.SmokeRoot 'import-app'
    New-Item -ItemType Directory -Force -Path $appDir | Out-Null
    Invoke-Robocopy -Name 'import app staging' `
        -Source $smoke.PublishDir -Destination $appDir `
        -ArgumentList @('/MIR', '/NFL', '/NDL', '/NJH', '/NJS', '/NP') -DeadlineSeconds 600
    # The picker opens in the app's working directory and its view is virtualized, so both
    # books must be visible where the dialog opens: the 12-chapter book first, the 500-chapter
    # book as the run's second import.
    $fixtureDir = Join-Path $smoke.SmokeRoot 'fixture-import'
    New-Item -ItemType Directory -Force -Path $fixtureDir | Out-Null
    $null = Install-FixtureBook -Name 'fixture.epub' -DestinationDir $fixtureDir
    $null = Install-FixtureBook -Name 'chapter-scale.epub' -DestinationDir $fixtureDir
    $dataRoot = Join-Path $smoke.SmokeRoot 'data-import'
    New-Item -ItemType Directory -Force -Path $dataRoot | Out-Null
    return @{ AppDir = $appDir; FixtureDir = $fixtureDir; DataRoot = $dataRoot }
} `
    -ParentFlow {
    param($smoke, $fixture)
    # The import window runs on this scenario's per-run desktop like every other
    # smoke: the OS file picker works there (proven by the casting scenarios), so no
    # smoke window ever appears on the user's desktop. The final focus check still
    # fails the run if a smoke process ever owned the foreground window.
    # Working directory = the fixture folder: the app's picker starts in the launch
    # directory, so the dialog opens straight at the two staged books.
    $app = $smoke.StartApp(@{
            AppDir = $fixture.AppDir; DataRoot = $fixture.DataRoot
            Tag = 'import-run'; WorkingDirectory = $fixture.FixtureDir
        })
    try {
        # The second import is the 500-chapter book, and its rows must settle before the
        # bounded-list proof, so the worker deadline covers both imports and their waits.
        $job = $smoke.InvokeWorker(@{
                Scenario = 'ImportInteraction'; ProcessId = $app.Pid; TimeoutSeconds = 180
                ToggleRows = @(1, 5)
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

    # One import entry on the empty Book screen: the header's Import button is the only one,
    # and no second 'Choose an EPUB' button competes with it. The wait bounds the read, because
    # the first UIA walk can land before the window publishes its full control tree.
    $buttonCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)
    $entries = @{ import = 0; choose = @() }
    $null = Wait-UiaCondition -Driver $worker.Driver -Description 'exactly one import entry on the empty Book screen' -Probe {
        $buttons = @($window.FindAll([System.Windows.Automation.TreeScope]::Descendants, $buttonCondition))
        $entries.import = @($buttons | Where-Object { ([string]$_.Current.AutomationId) -eq 'ImportButton' }).Count
        $entries.choose = @($buttons | Where-Object { $_.Current.Name -like 'Choose an EPUB*' } | ForEach-Object { $_.Current.Name })
        $entries.import -eq 1 -and $entries.choose.Count -eq 0
    } -StateOf {
        param($value)
        "$($entries.import) ImportButton and $($entries.choose.Count) 'Choose an EPUB' buttons"
    }
    Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'import-entry'; importButtons = $entries.import; chooseEntries = $entries.choose.Count })

    # Real user path: click Import EPUB..., then double-click the fixture in the
    # OS file picker. UIA root-children cannot see the picker (an owned window);
    # discovery goes through Win32 and interaction through its own UIA provider.
    $button = Wait-UiaElement -Driver $worker.Driver -Window $window -AutomationId 'ImportButton' `
        -Description 'the Import button in the main window'
    Invoke-UiaElement -Element $button
    Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'fixture-import-button-invoked' })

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
    Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'fixture-file-dialog-accepted' })

    # The 12-chapter fixture publishes all 12 chapters, but the bounded list realizes only the rows
    # in view, so the proof waits on the count line and then reads that realized set. The count is
    # scoped by the chapter row label '<ordinal>: <title or fallback>' (ChapterRowViewModel.Label)
    # because the window also holds three casting accent-filter checkboxes, and the filtered
    # sequence stays in row order for the index-based toggles below. The reads go through the saved
    # window handle: a root-children re-scan is unreliable after the owned dialog episode, while
    # handle-based element access reads the live subtree.
    $mainHwnd = [IntPtr]$window.Current.NativeWindowHandle
    $null = Wait-ChapterInclusion -WindowHandle $mainHwnd -ExpectedText '12 of 12 chapters included' `
        -State 'On' -Seconds 30
    $boxes = @(Get-ChapterCheckboxes -Window $mainHwnd)
    if ($boxes.Count -eq 0) { throw 'The imported book realized no chapter rows.' }
    $names = @()
    foreach ($box in $boxes) { $names += $box.Current.Name }
    Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'chapter-rows'; count = $boxes.Count; names = $names })
    Save-UiaScreenshot -Driver $worker.Driver -Element $window -Name 'chapter-rows'

    # Every realized row starts included; the toggles switch exactly the requested rows off. The
    # toggle indices must sit inside the realized window, because the list only realizes what is
    # in view.
    $lastToggle = (@($worker.Job.ToggleRows) | Measure-Object -Maximum).Maximum
    if ($boxes.Count -le $lastToggle) {
        throw "Only $($boxes.Count) chapter rows are realized; the toggles need row $lastToggle."
    }
    foreach ($box in $boxes) {
        $state = Get-UiaToggleState -Element $box
        if ($state -ne 'On') { throw "Chapter row '$($box.Current.Name)' did not start included (state: $state)." }
    }
    Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'chapter-rows-initially-included' })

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
    Save-UiaScreenshot -Driver $worker.Driver -Element $window -Name 'chapter-rows-toggled'

    # Bulk inclusion on the real surface: one command moves every chapter, and the count line
    # reports the same snapshot. The wait reads the count text and the realized rows together,
    # so a count that lands before the rows cannot pass.
    $null = Invoke-AppButton $window 'IncludeNoneButton'
    $null = Wait-ChapterInclusion -WindowHandle $mainHwnd -ExpectedText '0 of 12 chapters included' -State 'Off'
    $realizedNone = @(Get-ChapterCheckboxes -Window $mainHwnd).Count
    Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'bulk-include-none'; count = '0 of 12 chapters included'; realized = $realizedNone; state = 'Off' })

    $null = Invoke-AppButton $window 'IncludeAllButton'
    $null = Wait-ChapterInclusion -WindowHandle $mainHwnd -ExpectedText '12 of 12 chapters included' -State 'On'
    $realizedAll = @(Get-ChapterCheckboxes -Window $mainHwnd).Count
    Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'bulk-include-all'; count = '12 of 12 chapters included'; realized = $realizedAll; state = 'On' })
    Save-UiaScreenshot -Driver $worker.Driver -Element $window -Name 'chapter-bulk-inclusion'

    # The 500-chapter book, imported through the same real picker. Its list has to stay bounded:
    # the UIA tree must realize only the rows in view, and the ListBox must remain a fraction of
    # the window instead of growing to 500 rows.
    Import-EpubThroughPicker $window 'chapter-scale'
    $null = Wait-ChapterInclusion -WindowHandle $mainHwnd -ExpectedText '500 of 500 chapters included' -Seconds 60
    Wait-UiaSettle -Driver $worker.Driver -Milliseconds 500 -Reason 'chapter list virtualization settle'

    $list = Wait-ElementById $mainHwnd 'ChapterList'
    $realized = @(Get-ChapterCheckboxes -Window $mainHwnd).Count
    if ($realized -lt 1 -or $realized -ge 500) {
        throw "The 500-chapter book realized $realized chapter rows at once; the list must realize only the rows in view."
    }

    $listHeight = $list.Current.BoundingRectangle.Height
    $windowHeight = ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)).Current.BoundingRectangle.Height
    if ($listHeight -lt 300 -or $listHeight -gt $windowHeight * 0.6) {
        throw ("The chapter list height $listHeight px is outside the bounded range: at least 300 px and at most " +
            "60% of the window's $windowHeight px.")
    }
    Add-EvidenceStep -Steps $worker.Steps -Step (@{
            step = 'chapter-list-bound'; realized = $realized; total = 500
            listHeight = $listHeight; windowHeight = $windowHeight
        })

    # Ghost-desktop close: UIA WindowPattern.Close() is lossy there (docs/agents/smoke.md,
    # Isolation), so post WM_CLOSE and prove the window gone; the parent's exit code is the proof.
    Close-AppWindow $window
    Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'window-closed' })
} `
    -Verdict 'Invoke-ImportInteractionVerdict' -Sample 'ImportInteraction.json' `
    -Mutation @{ Step = 'app-exit'; Field = 'exitCode'; Value = $null; Criterion = 'app-exit.exitCode' }
