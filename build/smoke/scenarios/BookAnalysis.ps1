<#
.SYNOPSIS
    BookAnalysis: a staged whole-book EPUB drives the real analysis review controls.
#>

New-SmokeScenario -Name 'BookAnalysis' -TimeoutSeconds 1800 `
    -WorkerFields @('ToggleRows', 'ExpectedRows', 'BookStem', 'AppDir', 'DataRoot') `
    -Description 'Imports a staged whole-book EPUB and drives the real analysis review controls on a relocated app copy (minutes-scale).' `
    -Prepare {
        param($smoke)
        # Relocated application path with spaces and non-ASCII, as a real copy.
        $appDir = Join-Path $smoke.SmokeRoot 'analysis-app\St one Tëxt Böök Äpp'
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $appDir) | Out-Null
        Invoke-BuildRobocopy -Name 'relocated app staging' -ArgumentList @(
            $smoke.PublishDir, $appDir,
            '/MIR', '/NFL', '/NDL', '/NJH', '/NJS', '/NP') -DeadlineSeconds 1800
        if (-not (Test-Path (Join-Path $appDir 'runtime/booknlp/python.exe'))) {
            throw "publish output has no staged worker bundle; run build/Invoke-Checks.ps1 -Mode Publish first."
        }

        $dataRoot = Join-Path $smoke.SmokeRoot 'analysis-data'
        if (Test-Path $dataRoot) { Remove-Item $dataRoot -Recurse -Force }
        New-Item -ItemType Directory -Force -Path $dataRoot | Out-Null
        $bookInfo = New-WholeBookEpub -BookDir (Join-Path $smoke.SmokeRoot 'books') -LaunchDir (Join-Path $smoke.SmokeRoot 'book-launch')
        return @{ AppDir = $appDir; DataRoot = $dataRoot; Book = $bookInfo }
    } `
    -ParentFlow {
        param($smoke, $fixture)
        $appDir = $fixture.AppDir
        $dataRoot = $fixture.DataRoot
        $bookInfo = $fixture.Book

        # The kernel-enforced network block is the opt-in container probe scenario: an
        # AppContainer launch needs traverse grants for the container SID along the
        # repo's whole ancestor chain, which needs an elevated console on this layout
        # (AGENTS.md, "AppContainer network-block"). This scenario exercises the
        # production offline path and records the unexercised block honestly.
        $app = $smoke.StartApp(@{
            AppDir = $appDir; DataRoot = $dataRoot; Tag = 'analysis-run'
            WorkingDirectory = (Join-Path $smoke.SmokeRoot 'book-launch')
        })
        try {
            $job = $smoke.InvokeWorker(@{
                Scenario = 'BookAnalysis'; ProcessId = $app.Pid; TimeoutSeconds = 1800
                ToggleRows = @(1); ExpectedRows = 2; BookStem = 'alice-tome1'; AppDir = $appDir
                DataRoot = $dataRoot
            })
            $exitCode = $smoke.WaitExit($app, 60)

            $workTree = @(Get-ChildItem (Join-Path $dataRoot 'work') -Directory)[0]
            $analysisArea = Join-Path $workTree.FullName 'analysis'
            $inputJson = Get-Content (Join-Path $analysisArea 'input.json') -Raw -Encoding UTF8 | ConvertFrom-Json
            # Keys inside characters.pronouns keep raw pronoun casing ('ME' and 'me'),
            # so the result parses through the case-sensitive reader; only the fields
            # the gates consume are read from it.
            $resultJson = Get-Content (Join-Path $analysisArea 'result.json') -Raw -Encoding UTF8 | ConvertFrom-JsonCaseSensitive
            $excludedInInput = @($inputJson.chapters | Where-Object { $_.spine_index -eq 1 })
            $spansHitExcluded = @($resultJson['characters'] | ForEach-Object { $_['spans'] } | Where-Object { $_['spine_index'] -eq 1 })
            $bookTxt = Get-Content (Join-Path $analysisArea 'output/book.txt') -Raw -Encoding UTF8
            $inputChapterCount = @($excludedInInput).Count
            $resultSpanCount = @($spansHitExcluded).Count
            $bookTxtContainsExcluded = $bookTxt.Contains($bookInfo.excludedChapterProbe)

            $rowStep = Get-VerdictStep -Steps $job.steps -Name 'review-rows'
            $diskStep = Get-VerdictStep -Steps $job.steps -Name 'work-disk'
            $sampleStep = Get-VerdictStep -Steps $job.steps -Name 'review-samples'
            $limitationStep = Get-VerdictStep -Steps $job.steps -Name 'attribution-limitation'

            $versions = Invoke-RuntimeProbe -RuntimeDir (Join-Path $appDir 'runtime/booknlp') `
                -Script $versionsProbeSource -ScriptName 'versions' `
                -Environment @{ HF_HUB_OFFLINE = '1'; TRANSFORMERS_OFFLINE = '1' }
            $policy = Invoke-RuntimeProbe -RuntimeDir (Join-Path $appDir 'runtime/booknlp') `
                -Script $policyProbeSource -ScriptName 'policy'

            $orphanPids = @(Get-WorkerPythonPids -AppDir $appDir)
            $steps = New-EvidenceStepList
            Add-EvidenceStep -Steps $steps -Step @{ step = 'app-exit'; exitCode = $exitCode }
            Add-EvidenceStep -Steps $steps -Step @{ step = 'worker'; ok = [bool]$job.ok; error = $job.error; steps = $job.steps }
            Add-EvidenceStep -Steps $steps -Step @{
                step = 'excluded-chapter'; inputChapters = $inputChapterCount
                resultSpans = $resultSpanCount; bookTxtContainsExcluded = $bookTxtContainsExcluded
            }
            Add-EvidenceStep -Steps $steps -Step @{ step = 'orphan-workers'; pids = @($orphanPids) }
            return @{
                Steps  = $steps
                Report = [ordered]@{
                    book = $bookInfo
                    appPath = $appDir
                    cwd = (Join-Path $smoke.SmokeRoot 'book-launch')
                    network = [ordered]@{
                        exercised = $false
                        mechanism = 'kernel-enforced AppContainer block NOT exercised this run: opt-in via the container probe scenario (elevated console needed for ancestor traverse grants; see AGENTS.md)'
                        offlineEnv = 'worker sets HF_HUB_OFFLINE=1, TRANSFORMERS_OFFLINE=1, HF_DATASETS_OFFLINE=1 before any transformers import (env-only, not a kernel block)'
                    }
                    worker = $job
                    exitCode = $exitCode
                    reviewRows = $rowStep.rows
                    excludedChapter = [ordered]@{
                        inputChapters = $inputChapterCount
                        resultSpans = $resultSpanCount
                        bookTxtContainsExcluded = $bookTxtContainsExcluded
                        probe = $bookInfo.excludedChapterProbe
                    }
                    measurements = $resultJson['measurements']
                    # Actual sampled peak over the run plus the end size, recorded separately.
                    peakAnalysisWorkDiskBytes = $diskStep.peakBytes
                    endAnalysisWorkDiskBytes = $diskStep.endBytes
                    workDiskSamples = $diskStep.samples
                    reviewSampleCount = $sampleStep.count
                    reviewSamples = $sampleStep.samples
                    attributionLimitation = $limitationStep
                    orphanWorkerPids = @($orphanPids)
                    versions = $versions
                    torchPolicy = $policy
                }
            }
        } finally {
            $smoke.StopApp($app)
        }
    } `
    -WorkerFlow {
        param($worker)
        $window = Get-MainWindow
        Save-UiaScreenshot -Driver $worker.Driver -Element $window -Name 'analysis-main-window-empty'
        Import-EpubThroughPicker $window $worker.Job.BookStem

        $mainHwnd = [IntPtr]$window.Current.NativeWindowHandle
        $boxes = Wait-EdgeCheckboxes ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) ([int]$worker.Job.ExpectedRows)
        $names = @()
        foreach ($box in $boxes) { $names += $box.Current.Name }
        Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'edge-rows'; count = $boxes.Count; names = $names })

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

        Invoke-AppButton ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'AnalyzeButton'
        Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'analyze-clicked' })

        $workers = Wait-WorkerPythonAlive
        Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'worker-python-running'; workers = $workers })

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
                if ($names.Count -ge 1 -and $joined -eq $sampler.previousRows) { return ,$names }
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
        $workerGone = Wait-WorkerPythonGone 90
        Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'worker-exited-before-review'; workerGone = $workerGone })

        # One analysis attempt per conversion: after the completed run the Analyze
        # command stays gated until a fresh import; the review rows above remain the
        # valid result. No repeat click can start a second worker on this conversion.
        Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'analyze-gated-after-success'; gated = (Wait-ButtonDisabled ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'AnalyzeButton') })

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
        $afterMerge = Wait-ReviewRows $mainHwnd { param($rows) $rows.Count -eq ($beforeMerge.Count - 1) }
        Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'review-after-merge'; mergedIds = @($beforeMerge[0].characterId, $beforeMerge[1].characterId); rows = $afterMerge })
        Save-UiaScreenshot -Driver $worker.Driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'review-after-merge'
        $gates = Wait-EditButtonState $mainHwnd $false $false
        Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'edit-gates-after-merge'; renameEnabled = $gates.renameEnabled; mergeEnabled = $gates.mergeEnabled })

        # Review edits must never re-run the NLP worker: it exited before the review
        # appeared, and it must still be gone after rename and merge touched the rows.
        Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'no-rerun-after-edits'; workerGone = (Wait-WorkerPythonGone 15) })

        Close-AppWindow $window
        Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'window-closed' })
    } `
    -Verdict 'BookAnalysis'
