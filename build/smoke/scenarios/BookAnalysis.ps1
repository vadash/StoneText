<#
.SYNOPSIS
    BookAnalysis: a committed tome EPUB drives the real analysis review controls.
#>

New-SmokeScenario -Name 'BookAnalysis' -OptIn -TimeoutSeconds 2700 `
    -WorkerFields @('ToggleRows', 'ExpectedRows', 'BookStem', 'AppDir', 'DataRoot', 'AnalysisSnapshot') `
    -Description 'Imports a committed EPUB fixture tome and drives the real analysis review controls, the Activity dock with its worker load, and a fixture-served conversion receipt on a relocated app copy (minutes-scale).' `
    -Prepare {
    param($smoke)
    # Relocated application path with spaces and non-ASCII, as a real copy.
    $appDir = Join-Path $smoke.SmokeRoot 'analysis-app\St one Tëxt Böök Äpp'
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $appDir) | Out-Null
    Invoke-Robocopy -Name 'relocated app staging' `
        -Source $smoke.PublishDir -Destination $appDir `
        -ArgumentList @('/MIR', '/NFL', '/NDL', '/NJH', '/NJS', '/NP') -DeadlineSeconds 600
    if (-not (Test-Path (Join-Path $appDir 'runtime/booknlp/python.exe'))) {
        throw "publish output has no staged worker bundle; run build/Invoke-Assemble.ps1 first."
    }
    # The run ends on a completed conversion, and the candidate's synthesis goes to the Edge
    # provider, so the deterministic fixture worker replaces the bundle's script. 'mixed' serves
    # catalog-ok for catalog requests and defaults synthesis to synthesize-mp3, which is what the
    # canned frames are; the analysis above stays the real offline BookNLP.
    $modeFile = Install-FixtureEdgeWorker -AppDir $appDir -Mode 'mixed'

    $dataRoot = Join-Path $smoke.SmokeRoot 'analysis-data'
    if (Test-Path $dataRoot) { Remove-Item $dataRoot -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $dataRoot | Out-Null
    $bookInfo = Install-FixtureBook -Name 'alice-tome1.epub' -DestinationDir (Join-Path $smoke.SmokeRoot 'book-launch')
    return @{ AppDir = $appDir; DataRoot = $dataRoot; Book = $bookInfo; ModeFile = $modeFile }
} `
    -ParentFlow {
    param($smoke, $fixture)
    $appDir = $fixture.AppDir
    $dataRoot = $fixture.DataRoot
    $bookInfo = $fixture.Book
    # A completed conversion deletes its work root, analysis files included, so the worker copies
    # the analysis area to this path before it starts the conversion and the reads below stay the
    # raw worker artifacts the verdict compares. The worker replaces any earlier copy.
    $analysisSnapshot = Join-Path $smoke.SmokeRoot 'analysis-snapshot'

    # Kernel-enforced network denial needs traverse grants for the container SID along
    # the repo's whole ancestor chain, which needs an elevated console on this layout
    # (docs/agents/smoke.md, Honesty fields). No scenario attempts it; this one exercises
    # the production offline path and records the unexercised block honestly.
    $app = $smoke.StartApp(@{
            AppDir = $appDir; DataRoot = $dataRoot; Tag = 'analysis-run'
            WorkingDirectory = (Join-Path $smoke.SmokeRoot 'book-launch')
        })
    try {
        $job = $smoke.InvokeWorker(@{
                Scenario = 'BookAnalysis'; ProcessId = $app.Pid; TimeoutSeconds = 2700
                ToggleRows = @(1); ExpectedRows = 2; BookStem = 'alice-tome1'; AppDir = $appDir
                DataRoot = $dataRoot; AnalysisSnapshot = $analysisSnapshot
            })
        $exitCode = $smoke.WaitExit($app, 60)

        $inputJson = Get-Content (Join-Path $analysisSnapshot 'input.json') -Raw -Encoding UTF8 | ConvertFrom-Json
        # Keys inside characters.pronouns keep raw pronoun casing ('ME' and 'me'),
        # so the result parses through the case-sensitive reader; only the fields
        # the gates consume are read from it.
        $resultJson = Get-Content (Join-Path $analysisSnapshot 'result.json') -Raw -Encoding UTF8 | ConvertFrom-JsonCaseSensitive
        $excludedInInput = @($inputJson.chapters | Where-Object { $_.spine_index -eq 1 })
        $spansHitExcluded = @($resultJson['characters'] | ForEach-Object { $_['spans'] } | Where-Object { $_.spine_index -eq 1 })
        $bookTxt = Get-Content (Join-Path $analysisSnapshot 'output/book.txt') -Raw -Encoding UTF8
        $inputChapterCount = @($excludedInInput).Count
        $resultSpanCount = @($spansHitExcluded).Count
        $bookTxtContainsExcluded = $bookTxt.Contains($bookInfo.excludedChapterProbe)

        $rowStep = Get-VerdictStep -Steps $job.steps -Name 'review-rows'
        $diskStep = Get-VerdictStep -Steps $job.steps -Name 'work-disk'
        $sampleStep = Get-VerdictStep -Steps $job.steps -Name 'review-samples'
        $limitationStep = Get-VerdictStep -Steps $job.steps -Name 'attribution-limitation'

        $versions = Invoke-RuntimeProbe -RuntimeDir (Join-Path $appDir 'runtime/booknlp') `
            -Script (Get-VersionsProbeSource) -ScriptName 'versions' `
            -Environment @{ HF_HUB_OFFLINE = '1'; TRANSFORMERS_OFFLINE = '1' }
        $policy = Invoke-RuntimeProbe -RuntimeDir (Join-Path $appDir 'runtime/booknlp') `
            -Script (Get-PolicyProbeSource) -ScriptName 'policy'

        $orphanPids = @(Get-WorkerPythonPids -AppDir $appDir)
        # The independent copy of the completion receipt: the run's output as the disk holds it
        # after the app exits, never a value the app's view model supplied.
        $booksRoot = Join-Path $dataRoot 'books'
        $bookFolders = @(if (Test-Path -LiteralPath $booksRoot) { Get-ChildItem -LiteralPath $booksRoot -Directory })
        $outputFolder = if ($bookFolders.Count -eq 1) { $bookFolders[0].FullName } else { '' }
        $outputAudioFiles = if ($outputFolder) {
            @(Get-ChildItem -LiteralPath $outputFolder -File -Filter '*.opus').Count
        } else { 0 }
        $parentMetadataFiles = @(if (Test-Path -LiteralPath $booksRoot) {
                Get-ChildItem -LiteralPath $booksRoot -File -Filter '*.json'
            }).Count
        $steps = New-EvidenceStepList
        Add-EvidenceStep -Steps $steps -Step @{ step = 'app-exit'; exitCode = $exitCode }
        Add-EvidenceStep -Steps $steps -Step @{ step = 'worker'; ok = [bool]$job.ok; error = $job.error; steps = $job.steps }
        Add-EvidenceStep -Steps $steps -Step @{
            step = 'excluded-chapter'; inputChapters = $inputChapterCount
            resultSpans = $resultSpanCount; bookTxtContainsExcluded = $bookTxtContainsExcluded
        }
        Add-EvidenceStep -Steps $steps -Step @{ step = 'orphan-workers'; pids = @($orphanPids) }
        Add-EvidenceStep -Steps $steps -Step @{
            step = 'output-folder'; dataRoot = $dataRoot; folder = $outputFolder
            folderCount = $bookFolders.Count; audioFiles = $outputAudioFiles
            parentMetadataFiles = $parentMetadataFiles
        }
        return @{
            Steps  = $steps
            Report = [ordered]@{
                book                      = $bookInfo
                appPath                   = $appDir
                cwd                       = (Join-Path $smoke.SmokeRoot 'book-launch')
                # The conversion's synthesis is the staged fixture's canned audio; the analysis is
                # the real offline BookNLP. The mode file is the per-spawn control the dispatcher
                # reads, so its path is the staging fact a reviewer can check after the run.
                synthesis                 = 'fixture edge worker staged over workers/edge/worker.py: canned MP3 frames, never the live Edge service'
                synthesisMode             = 'mixed: catalog requests use catalog-ok, synthesis requests default to synthesize-mp3'
                synthesisModeFile         = [string]$fixture.ModeFile
                network                   = [ordered]@{
                    exercised  = $false
                    mechanism  = 'kernel-enforced AppContainer block NOT exercised this run: no scenario attempts the elevated-grant network denial (docs/agents/smoke.md, Honesty fields)'
                    offlineEnv = 'worker sets HF_HUB_OFFLINE=1, TRANSFORMERS_OFFLINE=1, HF_DATASETS_OFFLINE=1 before any transformers import (env-only, not a kernel block)'
                }
                worker                    = $job
                exitCode                  = $exitCode
                reviewRows                = $rowStep.rows
                excludedChapter           = [ordered]@{
                    inputChapters           = $inputChapterCount
                    resultSpans             = $resultSpanCount
                    bookTxtContainsExcluded = $bookTxtContainsExcluded
                    probe                   = $bookInfo.excludedChapterProbe
                }
                measurements              = $resultJson['measurements']
                # Actual sampled peak over the run plus the end size, recorded separately.
                peakAnalysisWorkDiskBytes = $diskStep.peakBytes
                endAnalysisWorkDiskBytes  = $diskStep.endBytes
                workDiskSamples           = $diskStep.samples
                reviewSampleCount         = $sampleStep.count
                reviewSamples             = $sampleStep.samples
                attributionLimitation     = $limitationStep
                orphanWorkerPids          = @($orphanPids)
                versions                  = $versions
                torchPolicy               = $policy
            }
        }
    } finally {
        $smoke.StopApp($app)
    }
} `
    -WorkerFlow {
    param($worker)
    $window = Get-MainWindow
    $mainHwnd = [IntPtr]$window.Current.NativeWindowHandle
    # The v4 screen warms previews in the background, so every worker wait names the analysis
    # worker: an unnamed wait would see a warm-up worker and report the wrong process.
    $booknlpMarker = 'workers\booknlp\worker.py'
    Save-UiaScreenshot -Driver $worker.Driver -Element $window -Name 'analysis-main-window-empty'

    # The window's bindings fire only while an element inside the window holds WPF's keyboard
    # focus, and UIA focus on the window element itself leaves that focus alone. Each gesture
    # therefore starts from a real control on the page it acts on, and the wait below proves the
    # focus landed before the keys are sent.
    function Wait-KeyFocus {
        param($Element, [string]$What, [int]$Seconds = 10)
        $lastFocus = @{ held = $false }
        $settled = Wait-UiaCondition -Driver $worker.Driver -PollMilliseconds 200 -TimeoutSeconds $Seconds -Optional `
            -Description "keyboard focus on $What" -Probe {
            $lastFocus.held = [bool]$Element.Current.HasKeyboardFocus
            return $lastFocus.held
        } -StateOf { param($value) "$What keyboard focus is $($lastFocus.held)" }
        if ($null -eq $settled) { throw "keyboard focus never landed on $What." }
    }

    function Set-KeyFocus {
        param([IntPtr]$Handle, [string]$Id, [int]$Seconds = 20)
        $element = Wait-ElementById $Handle $Id -Seconds $Seconds
        $element.SetFocus()
        Wait-KeyFocus $element "element '$Id'"
    }

    # Every realized chapter checkbox in row order, read fresh so a re-rendered row never leaves a
    # stale element behind.
    function Read-ChapterStates {
        param([IntPtr]$Handle)
        $live = [System.Windows.Automation.AutomationElement]::FromHandle($Handle)
        return , @(Get-ChapterCheckboxes -Window $live | ForEach-Object { Get-UiaToggleState -Element $_ })
    }

    # The dock's own expanded state; empty while the toggle is not in the tree.
    function Read-ActivityToggleState {
        param([IntPtr]$Handle)
        $element = Find-ElementById $Handle 'ActivityToggle'
        if ($null -eq $element) { return '' }
        return (Get-UiaToggleState -Element $element)
    }

    # The staged merge bar's Confirm button, on screen and enabled. A collapsed bar can leave its
    # peer in the UIA tree, so presence alone never proves the bar is showing.
    function Wait-StagedMerge {
        param([IntPtr]$Handle, [int]$Seconds = 20)
        $lastStaged = @{ state = '' }
        $staged = Wait-UiaCondition -Driver $worker.Driver -PollMilliseconds 200 -TimeoutSeconds $Seconds -Optional `
            -Description 'the staged merge bar to show its Confirm merge button' -Probe {
            $confirm = Find-ElementById $Handle 'ConfirmMergeButton'
            if ($null -eq $confirm) { $lastStaged.state = 'absent'; return $null }
            $offscreen = [bool]$confirm.Current.IsOffscreen
            $enabled = [bool]$confirm.Current.IsEnabled
            $lastStaged.state = "offscreen=$offscreen enabled=$enabled"
            if (-not $offscreen -and $enabled) { return $true }
            return $null
        } -StateOf { param($value) "Confirm merge button $($lastStaged.state)" }
        if ($null -eq $staged) {
            throw "the staged merge bar never showed its Confirm merge button: $($lastStaged.state)"
        }
        return $true
    }

    # Window gestures: the active page is what the UIA tree shows, so each shortcut is proven by
    # the marker element only its destination page renders. The rail entry named by a step's
    # nextFocus holds focus for the next chord, because a rail button is always present and
    # enabled. Ctrl+comma proves the Settings page, and the last Ctrl+1 returns to Book so the
    # dock, chapter, and import steps below start on the page they expect.
    $null = Set-KeyFocus $mainHwnd 'RailBook'
    $screenProof = @()
    foreach ($gesture in @(
            [ordered]@{ keys = 'Ctrl+2'; key = 'D2'; screen = 'Review'; marker = 'RenameReviewButton'; nextFocus = 'RailReview' }
            [ordered]@{ keys = 'Ctrl+3'; key = 'D3'; screen = 'Casting'; marker = 'CastingHeader'; nextFocus = 'RailCasting' }
            [ordered]@{ keys = 'Ctrl+4'; key = 'D4'; screen = 'Conversion'; marker = 'StartConvertingButton'; nextFocus = 'Settings' }
            [ordered]@{ keys = 'Ctrl+,'; key = 'OemComma'; screen = 'Settings'; marker = 'SettingsEdgeSockets'; nextFocus = 'RailBook' }
            [ordered]@{ keys = 'Ctrl+1'; key = 'D1'; screen = 'Book'; marker = 'ImportButton'; nextFocus = 'RailBook' }
        )) {
        # A posted chord can be lost while the previous screen swap and the preview warm-up hold
        # the UI thread, so each gesture is re-sent until its marker shows. The destination screens
        # make the gesture idempotent: asking for the screen that is already active changes nothing.
        # The attempt count is recorded, because a chord that needed three presses is still a
        # gesture the window honors and a chord that never lands still fails the run.
        $marker = $null
        $attempts = 0
        while ($null -eq $marker -and $attempts -lt 3) {
            $attempts++
            Send-WindowKey $mainHwnd -Key $gesture.key -Modifiers @('Control')
            $marker = Wait-UiaCondition -Driver $worker.Driver -PollMilliseconds 200 -TimeoutSeconds 8 -Optional `
                -Description "the $($gesture.screen) marker after $($gesture.keys)" `
                -Probe { Find-ElementById $mainHwnd $gesture.marker } `
                -StateOf { param($value) "element '$($gesture.marker)' reachable" }
        }
        if ($null -eq $marker) { throw "$($gesture.keys) never reached $($gesture.screen)." }
        $null = Set-KeyFocus $mainHwnd $gesture.nextFocus
        $screenProof += [ordered]@{
            keys = $gesture.keys; screen = $gesture.screen; marker = $gesture.marker
            focus = $gesture.nextFocus; found = ($null -ne $marker); attempts = $attempts
        }
    }
    Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'shortcut-screens'; gestures = @($screenProof) })

    # Ctrl+backtick toggles the dock both ways and ends where it started.
    $toggleStart = Read-ActivityToggleState $mainHwnd
    $toggleHelpText = [string](Wait-ElementById $mainHwnd 'ActivityToggle').Current.HelpText
    Send-WindowKey $mainHwnd -Key 'Oem3' -Modifiers @('Control')
    $toggleAfterFirst = Wait-UiaCondition -Driver $worker.Driver -PollMilliseconds 200 -TimeoutSeconds 15 -Optional `
        -Description 'the Activity dock to toggle on Ctrl+backtick' -Probe {
        $state = Read-ActivityToggleState $mainHwnd
        if ($state -ne '' -and $state -ne $toggleStart) { $state } else { $null }
    } -StateOf { param($value) "Activity toggle is '$(Read-ActivityToggleState $mainHwnd)'" }
    if ($null -eq $toggleAfterFirst) { throw 'Ctrl+backtick did not toggle the Activity dock.' }
    Send-WindowKey $mainHwnd -Key 'Oem3' -Modifiers @('Control')
    $toggleAfterSecond = Wait-UiaCondition -Driver $worker.Driver -PollMilliseconds 200 -TimeoutSeconds 15 -Optional `
        -Description 'the Activity dock to toggle back on Ctrl+backtick' -Probe {
        $state = Read-ActivityToggleState $mainHwnd
        if ($state -eq $toggleStart) { $state } else { $null }
    } -StateOf { param($value) "Activity toggle is '$(Read-ActivityToggleState $mainHwnd)'" }
    if ($null -eq $toggleAfterSecond) { throw 'Ctrl+backtick did not toggle the Activity dock back.' }
    Add-EvidenceStep -Steps $worker.Steps -Step (@{
            step = 'shortcut-dock-toggle'
            before = $toggleStart
            afterFirst = [string]$toggleAfterFirst
            afterSecond = [string]$toggleAfterSecond
            helpText = $toggleHelpText
        })

    # Ctrl+O runs the Import command from the Book page, so the real OS picker opens exactly as
    # the Import button opens it. WM_CLOSE is the picker's own cancel path: the app treats the
    # cancelled pick as no path and changes nothing. The key's message handler stays inside the
    # modal loop until the dialog closes, so the two waits below are the proof that the dialog
    # opened and closed, and a timeout throws before a modal dialog can block the steps after.
    $null = Set-KeyFocus $mainHwnd 'ImportButton'
    Send-WindowKey $mainHwnd -Key 'O' -Modifiers @('Control')
    $importDialogHwnd = Wait-UiaCondition -Driver $worker.Driver -PollMilliseconds 200 -TimeoutSeconds 30 -Optional `
        -Description "the 'Import EPUB' file dialog Ctrl+O opens" `
        -Probe {
        $handle = [StoneTextSmoke.DialogNative]::FileDialogOfPid([uint32]$worker.Job.ProcessId)
        if ($handle -eq [IntPtr]::Zero) { $null } else { $handle }
    } -StateOf {
        param($value)
        if ($null -eq $value) { 'the file dialog is not open' } else { 'the file dialog is open' }
    }
    if ($null -eq $importDialogHwnd) { throw 'Ctrl+O did not open the Import EPUB file dialog.' }
    [void][StoneTextSmoke.DialogNative]::PostMessageW([IntPtr]$importDialogHwnd, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)
    $importDialogClosed = Wait-UiaCondition -Driver $worker.Driver -PollMilliseconds 200 -TimeoutSeconds 30 -Optional `
        -Description 'the file dialog to close after Ctrl+O is dismissed' `
        -Probe { [StoneTextSmoke.DialogNative]::FileDialogOfPid([uint32]$worker.Job.ProcessId) -eq [IntPtr]::Zero } `
        -StateOf { param($value) if ($value) { 'file dialog closed' } else { 'file dialog still open' } }
    if ($null -eq $importDialogClosed) { throw 'the Import EPUB file dialog stayed open after WM_CLOSE.' }
    Add-EvidenceStep -Steps $worker.Steps -Step (@{
            step = 'shortcut-import'
            gesture = 'Ctrl+O'
            focus = 'ImportButton'
            dialogOpened = ($importDialogHwnd -ne [IntPtr]::Zero)
            dialogClosed = ($null -ne $importDialogClosed)
        })

    Import-EpubThroughPicker $window $worker.Job.BookStem

    $boxes = Wait-ChapterCheckboxes ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) ([int]$worker.Job.ExpectedRows)
    $names = @()
    foreach ($box in $boxes) { $names += $box.Current.Name }
    Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'edge-rows'; count = $boxes.Count; names = $names })

    # Space flips the focused chapter row and Ctrl+A includes every row, both from the chapter
    # list's own keyboard surface.
    $chapterBoxes = @(Get-ChapterCheckboxes -Window ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)))
    $chapterBoxes[0].SetFocus()
    $focusedRowName = [string]$chapterBoxes[0].Current.Name
    Wait-KeyFocus $chapterBoxes[0] "chapter row '$focusedRowName'"
    $statesBefore = Read-ChapterStates $mainHwnd
    Send-WindowKey $mainHwnd -Key 'Space'
    $spaceObserved = @{ states = @(); flippedRow = $false; otherRowsKept = $false }
    $spaceFlip = Wait-UiaCondition -Driver $worker.Driver -PollMilliseconds 200 -TimeoutSeconds 10 -Optional `
        -Description 'Space to flip only the focused chapter row' -Probe {
        $after = Read-ChapterStates $mainHwnd
        $spaceObserved.states = $after
        if ($after.Count -eq 0 -or $after.Count -ne $statesBefore.Count) { return $null }
        if ($after[0] -eq $statesBefore[0]) { return $null }
        for ($index = 1; $index -lt $after.Count; $index++) {
            if ($after[$index] -ne $statesBefore[$index]) { return $null }
        }
        $spaceObserved.flippedRow = $true
        $spaceObserved.otherRowsKept = $true
        return $true
    } -StateOf { param($value) "chapter states '$(@($spaceObserved.states) -join ',')'" }
    if ($null -eq $spaceFlip) { throw 'Space did not flip exactly the focused chapter row.' }
    Send-WindowKey $mainHwnd -Key 'Space'
    $restoreObserved = @{ states = @() }
    $restored = Wait-UiaCondition -Driver $worker.Driver -PollMilliseconds 200 -TimeoutSeconds 10 -Optional `
        -Description 'Space to restore the focused chapter row' -Probe {
        $after = Read-ChapterStates $mainHwnd
        $restoreObserved.states = $after
        if (($after -join ',') -eq ($statesBefore -join ',')) { return $true }
        return $null
    } -StateOf { param($value) "chapter states '$(@($restoreObserved.states) -join ',')'" }
    if ($null -eq $restored) { throw 'Space did not restore the focused chapter row.' }
    $ctrlAObserved = @{ states = @(); focused = $false }
    Send-WindowKey $mainHwnd -Key 'A' -Modifiers @('Control')
    $allOn = Wait-UiaCondition -Driver $worker.Driver -PollMilliseconds 200 -TimeoutSeconds 10 -Optional `
        -Description 'Ctrl+A to include every chapter row' -Probe {
        $after = Read-ChapterStates $mainHwnd
        $ctrlAObserved.states = $after
        $ctrlAObserved.focused = [bool]$chapterBoxes[0].Current.HasKeyboardFocus
        if ($after.Count -gt 0 -and @($after | Where-Object { $_ -ne 'On' }).Count -eq 0) { return $true }
        return $null
    } -StateOf { param($value) "chapter states '$(@($ctrlAObserved.states) -join ',')'" }
    if ($null -eq $allOn) { throw 'Ctrl+A did not include every chapter row.' }
    Add-EvidenceStep -Steps $worker.Steps -Step (@{
            step = 'shortcut-chapter-selection'
            focusedRow = $focusedRowName
            checkboxFocusHeld = [bool]$ctrlAObserved.focused
            statesBefore = @($statesBefore)
            statesAfterSpace = @($spaceObserved.states)
            statesRestored = @($restoreObserved.states)
            statesAfterCtrlA = @($ctrlAObserved.states)
            spaceFlippedRow = [bool]$spaceObserved.flippedRow
            spaceKeptOtherRows = [bool]$spaceObserved.otherRowsKept
            spaceRestored = ($null -ne $restored)
            ctrlAAllOn = ($null -ne $allOn)
        })

    foreach ($index in @($worker.Job.ToggleRows)) {
        [void](Set-UiaToggle -Element $boxes[$index] -Want $false)
        Wait-UiaSettle -Driver $worker.Driver -Milliseconds 200 -Reason 'chapter toggle settle'
    }
    $expectedOff = @{}
    foreach ($index in @($worker.Job.ToggleRows)) { $expectedOff[[int]$index] = $true }
    $lastMismatches = @{ value = @() }
    $verified = Wait-UiaCondition -Driver $worker.Driver -PollMilliseconds 300 -TimeoutSeconds 5 -Optional `
        -Description 'the excluded chapter toggles to settle' `
        -Probe {
        $mismatches = @()
        for ($index = 0; $index -lt $boxes.Count; $index++) {
            $state = Get-UiaToggleState -Element $boxes[$index]
            $want = if ($expectedOff.ContainsKey($index)) { 'Off' } else { 'On' }
            if ($state -ne $want) { $mismatches += "row $index is $state, expected $want" }
        }
        $lastMismatches.value = $mismatches
        $mismatches.Count -eq 0
    } -StateOf {
        param($value)
        if ($value) { 'all chapter toggles match' } else { $lastMismatches.value -join '; ' }
    }
    if ($null -eq $verified) { throw ('excluded chapter toggles wrong: ' + ($lastMismatches.value -join '; ')) }
    Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'chapters-excluded'; toggledOff = @($worker.Job.ToggleRows) })
    Save-UiaScreenshot -Driver $worker.Driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'analysis-edge-rows'

    # The rail entry's marker and title are its first two Text descendants in visual order; the
    # status phrase and the lock mark follow, so the pair is read positionally, not by id.
    function Read-RailTexts {
        param([IntPtr]$Handle, [string]$RailId)
        $button = Find-ElementById $Handle $RailId
        if ($null -eq $button) { return @{ present = $false; marker = ''; title = '' } }
        $texts = @($button.FindAll([System.Windows.Automation.TreeScope]::Descendants,
                (New-Object System.Windows.Automation.PropertyCondition(
                    [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                    [System.Windows.Automation.ControlType]::Text))))
        return @{
            present = $true
            marker  = if ($texts.Count -ge 1) { [string]$texts[0].Current.Name } else { '' }
            title   = if ($texts.Count -ge 2) { [string]$texts[1].Current.Name } else { '' }
        }
    }

    # The dock's reachable surface before the analysis runs, and the old bottom strip's absence
    # before it. No field is added to this step after it is recorded: the settled absence is read
    # again in the activity-worker-load step below, where the settled header read happens.
    $bookRail = Read-RailTexts $mainHwnd 'RailBook'
    $reviewRail = Read-RailTexts $mainHwnd 'RailReview'
    $castingRail = Read-RailTexts $mainHwnd 'RailCasting'
    $conversionRail = Read-RailTexts $mainHwnd 'RailConversion'
    $carryOverRail = Read-RailTexts $mainHwnd 'RailCarryOver'
    $surfaceStep = @{
        step                 = 'activity-surface'
        dockPresent          = ($null -ne (Find-ElementById $mainHwnd 'ActivityDock'))
        togglePresent        = ($null -ne (Find-ElementById $mainHwnd 'ActivityToggle'))
        statePresent         = ($null -ne (Find-ElementById $mainHwnd 'ActivityState'))
        listPresent          = ($null -ne (Find-ElementById $mainHwnd 'ActivityList'))
        copyPresent          = ($null -ne (Find-ElementById $mainHwnd 'ActivityCopy'))
        bottomStatusAbsent   = ($null -eq (Find-ElementById $mainHwnd 'BottomStatusLine'))
        railCarryOverPresent = [bool]$carryOverRail.present
        railCarryOverMarker  = [string]$carryOverRail.marker
        railCarryOverTitle   = [string]$carryOverRail.title
        railBookMarker       = [string]$bookRail.marker
        railReviewMarker     = [string]$reviewRail.marker
        railCastingMarker    = [string]$castingRail.marker
        railConversionMarker = [string]$conversionRail.marker
    }
    Add-EvidenceStep -Steps $worker.Steps -Step $surfaceStep

    # The Book page's primary action from the keyboard: Ctrl+1 returns to Book, and Ctrl+Enter
    # replaces the Analyze click, so the worker-alive wait is what proves the gesture ran.
    $null = Set-KeyFocus $mainHwnd 'ChapterList'
    Send-WindowKey $mainHwnd -Key 'D1' -Modifiers @('Control')
    $bookMarker = Wait-ElementById $mainHwnd 'ImportButton' -Seconds 20
    Send-WindowKey $mainHwnd -Key 'Enter' -Modifiers @('Control')

    $workers = Wait-WorkerPythonAlive -Marker $booknlpMarker
    Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'worker-python-running'; workers = $workers })
    Add-EvidenceStep -Steps $worker.Steps -Step (@{
            step = 'shortcut-primary'
            gesture = 'Ctrl+Enter'
            analyzeClicked = $false
            bookMarker = 'ImportButton'
            bookMarkerFound = ($null -ne $bookMarker)
            analysisStarted = (@($workers).Count -ge 1)
        })

    # The live header while the offline BookNLP worker runs: the gauge is the header TextBlock
    # beside the state, bound to Activity.WorkerLoadText and shown only while HasWorkerLoad, so its
    # own text is the observation. The state element's reachable name is the stage text only.
    function Find-WorkerLoadText {
        param([IntPtr]$Handle)
        $live = [System.Windows.Automation.AutomationElement]::FromHandle($Handle)
        if ($null -eq $live) { return '' }
        $textCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::Text)
        foreach ($element in $live.FindAll([System.Windows.Automation.TreeScope]::Descendants, $textCondition)) {
            $name = [string]$element.Current.Name
            # The same shape MainWindowViewModel.Analysis formats: RAM, then CPU percent of one
            # core. The first tick after the child starts can still read zero for both, which
            # proves the gauge rendered, not that the process was working, so it is not the reading.
            if ($name -match '^· RAM (\d+(?:\.\d+)? (?:GB|MB)) · CPU \d+%$' -and $name -notmatch '^· RAM 0 MB · CPU 0%$') { return $name }
        }
        return ''
    }
    $liveHeader = @{ load = ''; state = '' }
    $liveLoad = Wait-UiaCondition -Driver $worker.Driver -PollMilliseconds 500 -TimeoutSeconds 300 -Optional `
        -Description 'the Activity header to show the running BookNLP worker load' -Probe {
        $liveHeader.load = Find-WorkerLoadText $mainHwnd
        $liveHeader.state = Read-ElementName $mainHwnd 'ActivityState'
        if ($liveHeader.load -match '^· RAM (\d+(?:\.\d+)? (?:GB|MB)) · CPU \d+%$') { $liveHeader.load } else { $null }
    } -StateOf { param($value) "worker load '$($liveHeader.load)' with state '$($liveHeader.state)'" }
    if ($null -eq $liveLoad) {
        throw "the Activity header never showed the BookNLP worker load: load '$($liveHeader.load)' state '$($liveHeader.state)'."
    }

    # Actual peak analysis work disk, sampled while the model runs: the peak of the
    # conversion's work tree over the whole run, not the final size mislabeled.
    # One recursive file-size walk every 5 seconds, the same cadence as before.
    function Measure-WorkDiskBytes {
        param([string]$Root)
        $total = 0
        foreach ($file in @(Get-ChildItem $Root -Recurse -File -ErrorAction SilentlyContinue)) { $total += $file.Length }
        return $total
    }
    $diskRoot = Join-Path $worker.Job.DataRoot 'work'
    $sampler = @{ peak = [int64]0; end = [int64]0; samples = 0; previousRows = '' }
    $rows = Wait-UiaCondition -Driver $worker.Driver -PollMilliseconds 5000 `
        -Description 'the review rows to stabilize after analysis' `
        -Probe {
        $current = Measure-WorkDiskBytes -Root $diskRoot
        if ($current -gt $sampler.peak) { $sampler.peak = $current }
        $sampler.end = $current
        $sampler.samples++
        $liveWindow = [System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)
        if ($null -ne $liveWindow) {
            $names = Get-ReviewRowsOnce $liveWindow
            $joined = $names -join "`n"
            if ($names.Count -ge 1 -and $joined -eq $sampler.previousRows) { return , $names }
            $sampler.previousRows = $joined
        }
        return @()
    } -StateOf {
        param($value)
        "disk samples $($sampler.samples), last rows '$((@($sampler.previousRows -split "`n") | Where-Object { $_ }) -join ' | ')'"
    }
    Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'work-disk'; peakBytes = $sampler.peak; endBytes = $sampler.end; samples = $sampler.samples })
    Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'review-rows'; rows = $rows })
    Save-UiaScreenshot -Driver $worker.Driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'review-rows'

    # The settled header: the analysis finally block clears the state text and the gauge, so an
    # empty pair is the proof the dock left the run behind. The bottom strip is read again here
    # for the same reason, so its settled absence is recorded beside the settled header rather
    # than written back into a step that is already recorded.
    $settledHeader = @{ load = ''; state = '' }
    $settled = Wait-UiaCondition -Driver $worker.Driver -PollMilliseconds 500 -TimeoutSeconds 60 -Optional `
        -Description 'the Activity header to settle after the analysis' -Probe {
        $settledHeader.load = Find-WorkerLoadText $mainHwnd
        $settledHeader.state = Read-ElementName $mainHwnd 'ActivityState'
        if ($settledHeader.load -eq '' -and $settledHeader.state -eq '') { 'settled' } else { $null }
    } -StateOf { param($value) "worker load '$($settledHeader.load)' with state '$($settledHeader.state)'" }
    $bottomStatusAbsentSettled = ($null -eq (Find-ElementById $mainHwnd 'BottomStatusLine'))
    Add-EvidenceStep -Steps $worker.Steps -Step @{
        step                      = 'activity-worker-load'
        load                      = [string]$liveHeader.load
        state                     = [string]$liveHeader.state
        duringAnalysis            = ([string]$liveHeader.load -match '^· RAM \d+(?:\.\d+)? (?:GB|MB) · CPU \d+%$')
        settledLoad               = [string]$settledHeader.load
        settledState              = [string]$settledHeader.state
        cleared                   = ($null -ne $settled)
        bottomStatusAbsentSettled = $bottomStatusAbsentSettled
    }

    # The review UI must show up to three source-span dialogue samples per row and
    # state the best-effort attribution limitation next to the review.
    $sampleCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'ReviewSample')
    $liveWindow = [System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)
    $sampleTexts = @()
    foreach ($element in $liveWindow.FindAll([System.Windows.Automation.TreeScope]::Descendants, $sampleCondition)) {
        $sampleTexts += $element.Current.Name
    }
    Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'review-samples'; count = $sampleTexts.Count; samples = @($sampleTexts | Select-Object -First 12) })
    $limitationCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'AttributionLimitation')
    $limitation = $liveWindow.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $limitationCondition)
    $limitationText = if ($null -ne $limitation) { $limitation.Current.Name } else { '' }
    Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'attribution-limitation'; present = ($limitationText.Length -gt 0); text = $limitationText })

    # The client contract is worker-exit-before-review: prove it live. The worker
    # process must be gone at the moment the review is on screen.
    $workerGone = Wait-WorkerPythonGone -Seconds 90 -Marker $booknlpMarker
    Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'worker-exited-before-review'; workerGone = $workerGone })

    # One analysis attempt per conversion: after the completed run the Analyze
    # command stays gated until a fresh import; the review rows above remain the
    # valid result. The button lives on the Book page and the completed analysis moved the shell
    # to Review, so the gate is read where it renders and the Review page is restored for the
    # edits below.
    $null = Invoke-RailEntry $mainHwnd 'RailBook' 'ImportButton'
    $analyzeGated = Wait-ButtonDisabled ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'AnalyzeButton'
    $null = Invoke-RailEntry $mainHwnd 'RailReview' 'RenameReviewButton'
    Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'analyze-gated-after-success'; gated = $analyzeGated })

    # --- Review edits through the real WPF controls: rename one row, then merge two. ---
    # Deterministic targets: rename the top-ranked row, then merge the two top-ranked
    # rows of the rebuilt list (rank order is deterministic for identical inputs).
    $before = Wait-ReviewRows $mainHwnd { param($rows) $rows.Count -ge 2 }
    Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'review-before'; rows = $before })
    $gates = Wait-EditButtonState $mainHwnd $false $false
    Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'edit-gates-no-selection'; renameEnabled = $gates.renameEnabled; mergeEnabled = $gates.mergeEnabled })

    $renameTarget = $before[0]
    $newName = 'Renamed By Smoke'
    Set-ReviewRowSelected $mainHwnd $renameTarget.rowId $true
    $gates = Wait-EditButtonState $mainHwnd $true $false
    $oneSelected = Read-ReviewRowState $mainHwnd
    Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'edit-gates-one-selected'; renameEnabled = $gates.renameEnabled; mergeEnabled = $gates.mergeEnabled; selectedIds = @($oneSelected | Where-Object { $_.selected } | ForEach-Object { $_.characterId }) })

    Set-ReviewRowProposedName $mainHwnd $renameTarget.rowId $newName
    Invoke-AppButton ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'RenameReviewButton'
    $afterRename = Wait-ReviewRows $mainHwnd { param($rows) @($rows | Where-Object { $_.rowId -eq $renameTarget.rowId -and $_.parsed -and $_.parsed.name -eq $newName }).Count -eq 1 }
    Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'review-after-rename'; renamedId = $renameTarget.characterId; newName = $newName; rows = $afterRename })
    Save-UiaScreenshot -Driver $worker.Driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'review-after-rename'

    $beforeMerge = Wait-ReviewRows $mainHwnd { param($rows) $rows.Count -ge 2 }
    Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'review-before-merge'; rows = $beforeMerge })
    $mergeRowIds = @($beforeMerge[0].rowId, $beforeMerge[1].rowId)
    Set-ReviewRowSelected $mainHwnd $mergeRowIds[0] $true
    Set-ReviewRowSelected $mainHwnd $mergeRowIds[1] $true
    $gates = Wait-EditButtonState $mainHwnd $false $true
    $twoSelected = Read-ReviewRowState $mainHwnd
    Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'edit-gates-two-selected'; renameEnabled = $gates.renameEnabled; mergeEnabled = $gates.mergeEnabled; selectedIds = @($twoSelected | Where-Object { $_.selected } | ForEach-Object { $_.characterId }) })

    Invoke-AppButton ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'MergeReviewButton'
    $stagedMerge = Wait-StagedMerge $mainHwnd
    $null = Set-KeyFocus $mainHwnd 'ReviewList'
    Send-WindowKey $mainHwnd -Key 'Escape'
    $dismissed = Wait-UiaCondition -Driver $worker.Driver -PollMilliseconds 200 -TimeoutSeconds 15 -Optional `
        -Description 'Escape to dismiss the staged merge bar' -Probe {
        $confirm = Find-ElementById $mainHwnd 'ConfirmMergeButton'
        if ($null -eq $confirm) { return $true }
        try { return [bool]$confirm.Current.IsOffscreen } catch { return $true }
    } -StateOf { param($value) 'the Confirm merge button still stands on screen' }
    if ($null -eq $dismissed) { throw 'Escape did not dismiss the staged merge bar.' }
    Add-EvidenceStep -Steps $worker.Steps -Step (@{
            step = 'shortcut-escape-merge'
            staged = [bool]$stagedMerge
            dismissed = [bool]$dismissed
        })

    # The same merge is staged and confirmed through its buttons, so the rest of the flow is
    # unchanged after the dismissal.
    Set-ReviewRowSelected $mainHwnd $mergeRowIds[0] $true
    Set-ReviewRowSelected $mainHwnd $mergeRowIds[1] $true
    $null = Wait-EditButtonState $mainHwnd $false $true
    Invoke-AppButton ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'MergeReviewButton'
    $null = Wait-StagedMerge $mainHwnd
    Invoke-AppButton ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'ConfirmMergeButton'
    $afterMerge = Wait-ReviewRows $mainHwnd { param($rows) $rows.Count -eq ($beforeMerge.Count - 1) }
    Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'review-after-merge'; mergedIds = @($beforeMerge[0].characterId, $beforeMerge[1].characterId); rows = $afterMerge })
    Save-UiaScreenshot -Driver $worker.Driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'review-after-merge'
    $gates = Wait-EditButtonState $mainHwnd $false $false
    Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'edit-gates-after-merge'; renameEnabled = $gates.renameEnabled; mergeEnabled = $gates.mergeEnabled })

    # The dock body is its own keyboard surface: focusable, with PageUp, PageDown, Home, and End
    # scrolling it while the dock stays expanded. The rows are this run's own activity lines.
    $activityList = Wait-ElementById $mainHwnd 'ActivityList'
    $activityRows = Wait-UiaCondition -Driver $worker.Driver -PollMilliseconds 300 -TimeoutSeconds 60 -Optional `
        -Description 'the Activity dock to list at least one row' -Probe {
        $list = Find-ElementById $mainHwnd 'ActivityList'
        if ($null -eq $list) { return $null }
        $itemCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::ListItem)
        $items = @($list.FindAll([System.Windows.Automation.TreeScope]::Descendants, $itemCondition))
        if ($items.Count -gt 0) { $items.Count } else { $null }
    } -StateOf { param($value) "activity row count '$value'" }
    if ($null -eq $activityRows) { throw 'the Activity dock listed no rows to scroll.' }
    $activityList.SetFocus()
    Wait-KeyFocus $activityList 'the Activity list'
    $activityKeys = @()
    foreach ($key in @('PageUp', 'PageDown', 'Home', 'End')) {
        Send-WindowKey $mainHwnd -Key $key
        Wait-UiaSettle -Driver $worker.Driver -Milliseconds 150 -Reason "activity $key settle"
        $activityKeys += [ordered]@{
            key = $key
            focusKept = [bool]$activityList.Current.HasKeyboardFocus
            expanded = ((Read-ActivityToggleState $mainHwnd) -eq 'On')
        }
    }

    # Ctrl+C runs the list's own copy command. One row is selected through its provider, the chord
    # is sent, and the recorded facts are that the gesture was delivered, how many rows the list
    # reported selected, and that keyboard focus stayed on the list. The copied text stays with
    # its view-model test, so this reads no clipboard content.
    $copyItemCondition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::ListItem)
    $copyItem = $activityList.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $copyItemCondition)
    if ($null -eq $copyItem) { throw 'the Activity dock listed no row to select for Ctrl+C.' }
    Select-UiaItem -Element $copyItem
    $copySelection = @{ count = 0 }
    $copySelected = Wait-UiaCondition -Driver $worker.Driver -PollMilliseconds 100 -TimeoutSeconds 10 -Optional `
        -Description 'the Activity list to report its selected rows' -Probe {
        $selectionPattern = $activityList.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern)
        $copySelection.count = @($selectionPattern.Current.GetSelection()).Count
        if ($copySelection.count -ge 1) { $copySelection.count } else { $null }
    } -StateOf { param($value) "selected Activity rows $($copySelection.count)" }
    if ($null -eq $copySelected) { throw 'the Activity list reported no selected row for Ctrl+C.' }
    Send-WindowKey $mainHwnd -Key 'C' -Modifiers @('Control')
    $copyFocusKept = [bool]$activityList.Current.HasKeyboardFocus
    Add-EvidenceStep -Steps $worker.Steps -Step (@{
            step = 'activity-accessibility'
            rows = [int]$activityRows
            focusable = [bool]$activityList.Current.IsKeyboardFocusable
            copyPresent = ($null -ne (Find-ElementById $mainHwnd 'ActivityCopy'))
            toggleHelpText = [string](Find-ElementById $mainHwnd 'ActivityToggle').Current.HelpText
            keys = @($activityKeys)
            copySent = $true
            copyFocusKept = $copyFocusKept
            selectionCount = [int]$copySelected
        })

    # --- The staged cast, one conversion, and the completion receipt. ---
    # A completed conversion deletes its work root, so the raw analysis artifacts are copied out
    # first: the parent flow reads this copy after the app exits, and the excluded-chapter
    # verdict compares those same files.
    $workRoot = @(Get-ChildItem -LiteralPath (Join-Path $worker.Job.DataRoot 'work') -Directory |
            Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'analysis') })[0]
    if ($null -eq $workRoot) { throw 'the analysis work root is missing, so its artifacts cannot be copied out.' }
    $snapshotPath = [string]$worker.Job.AnalysisSnapshot
    if (Test-Path -LiteralPath $snapshotPath) { Remove-Item -LiteralPath $snapshotPath -Recurse -Force }
    Copy-Item -LiteralPath (Join-Path $workRoot.FullName 'analysis') -Destination $snapshotPath -Recurse -Force

    # ActivityReceipt is set only by a completed conversion, so R4 needs a real run to the end.
    # The catalog and every synthesized chunk come from the fixture edge worker staged in
    # Prepare; the analysis above stayed the real offline BookNLP.
    $null = Invoke-RailEntry $mainHwnd 'RailCasting' 'CastingHeader'
    # The picker lists voices for the selected role, so the narrator is selected before the
    # refresh: without a selection the row set is empty and no refresh read can be seen.
    Select-RoleRow $mainHwnd 'CastingRoleRow:narrator'
    [void](Wait-PickerTitle $mainHwnd 'Narrator')
    # The refresh is a real user's press: wait for the button to become clickable, because a
    # disabled press changes nothing and the row wait below would run to its timeout.
    $null = Invoke-AppButton $window 'CastingRefreshButton'
    $catalogIds = @(Wait-CastingRows $mainHwnd {
            param($ids)
            @($ids | Where-Object { $_ -in 'en-US-AriaNeural', 'en-GB-RyanNeural', 'en-GB-SoniaNeural' }).Count -eq 3
        })
    # Randomize plans the characters only: the press stays unavailable until every static role
    # holds a manual voice, so the narrator, both fallback reservations, and the unknown speaker
    # each take one through the picker. The Other accent group is enabled because the default
    # US+UK rows run out before the fourth role, and every row's own select control says whether
    # the voice is still free.
    Set-FilterToggle $mainHwnd 'CastingFilterOtherAccents' $true
    $staticRoles = @(
        'CastingRoleRow:narrator', 'CastingRoleRow:fallback-female',
        'CastingRoleRow:fallback-male', 'CastingRoleRow:unknown-speaker')
    $manualVoices = [ordered]@{}
    foreach ($roleId in $staticRoles) {
        Select-RoleRow $mainHwnd $roleId
        $voiceIds = @(Wait-CastingRows $mainHwnd { param($ids) $ids.Count -ge 1 })
        $chosen = ''
        foreach ($voiceId in $voiceIds) {
            $rowState = Get-CastingRowState $mainHwnd $voiceId
            if ($null -eq $rowState -or -not $rowState.selectEnabled -or $rowState.heldByOther -or $rowState.currentChoice) { continue }
            Invoke-CastingRowSelect $mainHwnd $voiceId
            Wait-UiaSettle -Driver $worker.Driver -Milliseconds 300 -Reason "manual voice settle for $roleId"
            $chosen = [string]$voiceId
            break
        }
        if ($chosen.Length -eq 0) { throw "no free voice row was selectable for $roleId." }
        $manualVoices[$roleId] = $chosen
    }
    $countBeforePress = [string](Invoke-CastingRandomize $mainHwnd)
    # The press fills the characters; the reserved fallback rows join only when a participating
    # provider needs them, so the predicate reads the speaking rows and requires the automatic
    # provenance on the character rows alone, because the static rows above were chosen by hand.
    $castAfter = @(Wait-CastingRoleVector $mainHwnd {
            param($roles)
            $speaking = @($roles | Where-Object { $_.roleId -notlike '*fallback*' })
            $characters = @($speaking | Where-Object { $_.roleId -match '^CastingRoleRow:\d+$' })
            ($speaking.Count -ge 2) -and ($characters.Count -ge 1) -and
            (@($speaking | Where-Object { $_.assignment -eq 'not chosen' }).Count -eq 0) -and
            (@($characters | Where-Object { $_.provenance -ne 'auto' }).Count -eq 0)
        })
    $ready = Wait-ReadinessText $mainHwnd { param($text) $text -eq 'The cast is ready.' }
    Add-EvidenceStep -Steps $worker.Steps -Step @{
        step             = 'activity-cast'
        catalogVoiceIds  = @($catalogIds)
        manualVoices     = $manualVoices
        roleRowIds       = @($castAfter | ForEach-Object { [string]$_.roleId })
        countBeforePress = $countBeforePress
        readinessText    = $ready
    }

    $null = Invoke-RailEntry $mainHwnd 'RailConversion' 'StartConvertingButton'
    Invoke-AppButton ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'StartConvertingButton'

    # The receipt's folder line and its two affordances are read under the exposed ActivityReceipt
    # element itself: its first Text descendant, and the two buttons whose accessible names are
    # their content. A same-named control elsewhere in the window can never stand in for the
    # receipt. A failed conversion writes its own line, which ends the wait by name instead of
    # letting it run to the timeout.
    # The wait is optional so a missing receipt is recorded as reachable=false instead of ending
    # the run before the independent disk read the parent flow makes after the app exits.
    $receipt = @{ reachable = $false; folder = ''; openFolder = $false; copyPath = $false }
    $null = Wait-UiaCondition -Driver $worker.Driver -PollMilliseconds 500 -TimeoutSeconds 1200 -Optional `
        -Description 'the conversion to finish and the Activity dock to show its receipt' -Probe {
        $element = Find-ElementById $mainHwnd 'ActivityReceipt'
        $receipt.reachable = ($null -ne $element)
        $receipt.folder = ''
        $receipt.openFolder = $false
        $receipt.copyPath = $false
        if (-not $receipt.reachable) { return $null }
        $folderText = $element.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
            (New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                [System.Windows.Automation.ControlType]::Text)))
        $receipt.folder = if ($null -ne $folderText) { [string]$folderText.Current.Name } else { '' }
        $buttonCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::Button)
        foreach ($button in @($element.FindAll([System.Windows.Automation.TreeScope]::Descendants, $buttonCondition))) {
            switch ([string]$button.Current.Name) {
                'Open folder' { $receipt.openFolder = $true }
                'Copy path' { $receipt.copyPath = $true }
            }
        }
        if ($receipt.reachable -and $receipt.folder.Length -gt 0 -and
            $receipt.openFolder -and $receipt.copyPath) { $true } else { $null }
    } -StateOf {
        param($value)
        "receipt reachable=$($receipt.reachable), open folder=$($receipt.openFolder), copy path=$($receipt.copyPath), folder '$($receipt.folder)'"
    } -EachPoll {
        $failure = Read-ElementName $mainHwnd 'ConversionFailure'
        if ($failure.Length -gt 0) { throw "the conversion failed before a receipt appeared: $failure" }
        $lines = Read-AppDialogLines
        if ($null -ne $lines) { throw ('unexpected conversion failure dialog: ' + ($lines -join ' | ')) }
    }

    # The receipt text is the app's answer; these reads only check it against the disk the run
    # itself left, and the parent flow repeats the same read after the app exits.
    $receiptFolder = [string]$receipt.folder
    $receiptFolderExists = $receiptFolder.Length -gt 0 -and (Test-Path -LiteralPath $receiptFolder)
    # The data root can be configured with either separator, so the prefix check compares the
    # path's meaning rather than its spelling.
    $dataRootPrefix = ([string]$worker.Job.DataRoot).Replace('/', '\')
    $receiptUnderDataRoot = $receiptFolder.Length -gt 0 -and
        $receiptFolder.Replace('/', '\').TrimEnd('\').StartsWith(
            $dataRootPrefix.TrimEnd('\') + '\', [System.StringComparison]::OrdinalIgnoreCase)
    $receiptAudioFiles = if ($receiptFolderExists) {
        @(Get-ChildItem -LiteralPath $receiptFolder -File -Filter '*.opus').Count
    } else { 0 }
    Add-EvidenceStep -Steps $worker.Steps -Step @{
        step                = 'activity-receipt'
        reachable           = [bool]$receipt.reachable
        folder              = $receiptFolder
        folderExists        = $receiptFolderExists
        folderUnderDataRoot = $receiptUnderDataRoot
        audioFiles          = $receiptAudioFiles
        openFolderPresent   = [bool]$receipt.openFolder
        copyPathPresent     = [bool]$receipt.copyPath
    }

    # Review edits must never re-run the NLP worker: it exited before the review
    # appeared, and it must still be gone after rename and merge touched the rows.
    Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'no-rerun-after-edits'; workerGone = (Wait-WorkerPythonGone -Seconds 15 -Marker $booknlpMarker) })

    Close-AppWindow $window
    Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'window-closed' })
} `
    -Verdict 'Invoke-BookAnalysisVerdict'
