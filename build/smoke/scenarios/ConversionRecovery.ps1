<#
.SYNOPSIS
    ConversionRecovery: resume and discard of an interrupted conversion end to end.
#>

New-SmokeScenario -Name 'ConversionRecovery' -OptIn -TimeoutSeconds 540 `
    -WorkerFields @('AppDir', 'DataRoot', 'BookStem', 'WorkerModeFile', 'Phase',
        'IntactChunkIds', 'DamagedChunkIds', 'MissingChunkIds', 'ProtectedPaths') `
    -Description 'Interrupted conversion: launch offer, resume of validated and missing chunks, finalization of both metadata copies, protected discard, then a new import (minutes-scale analysis).' `
    -Prepare {
        param($smoke)
        # Fresh app copy per run. The deterministic fixture edge worker is staged OVER the
        # bundle's real worker script because the app hardcodes that path and has no provider
        # override seam; in 'mixed' mode it serves the fixture catalog and reads its synthesize
        # mode from smoke-synth-mode.txt at each one-shot spawn. The live Edge service is never
        # exercised, and the evidence says so.
        $appDir = Join-Path $smoke.SmokeRoot 'recovery-app'
        New-Item -ItemType Directory -Force -Path $appDir | Out-Null
        Invoke-BuildRobocopy -Name 'conversion recovery app staging' -ArgumentList @(
            $smoke.PublishDir, $appDir,
            '/MIR', '/NFL', '/NDL', '/NJH', '/NJS', '/NP') -DeadlineSeconds 1800
        if (-not (Test-Path (Join-Path $appDir 'runtime/booknlp/python.exe'))) {
            throw "publish output has no staged BookNLP bundle; run build/Invoke-Checks.ps1 -Mode Publish first."
        }
        $modeFile = Install-FixtureEdgeWorker -AppDir $appDir -Mode 'mixed'
        $edgeWorkerDir = Join-Path $appDir 'workers/edge'
        $synthModeFile = Join-Path $edgeWorkerDir 'smoke-synth-mode.txt'
        $synthDelayFile = Join-Path $edgeWorkerDir 'smoke-synth-delay-ms.txt'
        $synthLogFile = Join-Path $edgeWorkerDir 'smoke-synth-log.txt'
        # Slow synthesis so the first run is still mid-synthesis when the worker kills it.
        Set-Content -Path $synthModeFile -Value 'synthesize-slow' -Encoding Ascii
        Set-Content -Path $synthDelayFile -Value '4000' -Encoding Ascii
        # An existing log file is what makes the fixture append the chunk ids it synthesized.
        Set-Content -Path $synthLogFile -Value '' -Encoding Ascii

        $dataRoot = Join-Path $smoke.SmokeRoot 'recovery-data'
        if (Test-Path $dataRoot) { Remove-Item $dataRoot -Recurse -Force }
        New-Item -ItemType Directory -Force -Path $dataRoot | Out-Null

        # DATA-root files the discard must never touch: custom voices, an unrelated work folder
        # (no snapshot/recovery pair, so discovery ignores it), and finished output files.
        $protected = @(
            'custom-voices/pack.bin'
            'work/keep-out/notes.txt'
            'output/recovery-book--x/audio.opus'
            'output/recovery-book--x.json'
        )
        $protectedState = @()
        foreach ($relative in $protected) {
            $path = Join-Path $dataRoot $relative
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $path) | Out-Null
            Set-Content -Path $path -Value ('protected fixture bytes for ' + $relative) -Encoding ASCII
            $protectedState += [ordered]@{
                relative = $relative
                bytes = [long](Get-Item -LiteralPath $path).Length
                sha256 = Get-BuildSha256 $path
            }
        }

        $bookInfo = Install-FixtureBook -Name 'casting-automatic.epub' -DestinationDir (Join-Path $smoke.SmokeRoot 'book-launch')
        return @{
            AppDir = $appDir; DataRoot = $dataRoot; BookStem = 'casting-automatic'
            ModeFile = $modeFile
            SynthModeFile = $synthModeFile; SynthDelayFile = $synthDelayFile; SynthLogFile = $synthLogFile
            LaunchDir = (Join-Path $smoke.SmokeRoot 'book-launch'); Book = $bookInfo
            Protected = $protectedState
        }
    } `
    -ParentFlow {
        param($smoke, $fixture)
        $appDir = $fixture.AppDir
        $dataRoot = $fixture.DataRoot
        $modeFile = $fixture.ModeFile
        $edgeWorkerDir = Join-Path $appDir 'workers/edge'
        $workParent = Join-Path $dataRoot 'work'
        $protectedList = (@($fixture.Protected | ForEach-Object { [string]$_.relative }) -join ',')

        # The conversion work tree is the one folder under the work parent carrying a valid
        # snapshot/recovery pair; the seeded work/keep-out folder never matches.
        function Get-RecoveryTree {
            param([string]$Parent)
            if (-not (Test-Path -LiteralPath $Parent)) { return @() }
            return @(Get-ChildItem -LiteralPath $Parent -Directory | Where-Object {
                    (Test-Path -LiteralPath (Join-Path $_.FullName 'snapshot.json')) -and
                    (Test-Path -LiteralPath (Join-Path $_.FullName 'recovery.json'))
                })
        }
        function Get-FileFacts {
            param([string]$Path)
            if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
                return [ordered]@{ exists = $false; bytes = [long]0; sha256 = ''; mtimeUtc = '' }
            }
            $item = Get-Item -LiteralPath $Path
            return [ordered]@{
                exists = $true
                bytes = [long]$item.Length
                sha256 = Get-BuildSha256 $Path
                mtimeUtc = $item.LastWriteTimeUtc.ToString('o')
            }
        }

        # ---- First app: import, real analysis, manual cast, start, then a mid-synthesis kill. ----
        $app = $smoke.StartApp(@{
            AppDir = $appDir; DataRoot = $dataRoot; Tag = 'recovery-start'
            WorkingDirectory = $fixture.LaunchDir
        })
        try {
            $startJob = $smoke.InvokeWorker(@{
                Scenario = 'ConversionRecovery'; ProcessId = $app.Pid; TimeoutSeconds = 540
                AppDir = $appDir; DataRoot = $dataRoot; BookStem = $fixture.BookStem
                WorkerModeFile = $modeFile; Phase = 'start'
                IntactChunkIds = ''; DamagedChunkIds = ''; MissingChunkIds = ''
                ProtectedPaths = $protectedList
            })
            # The worker kills the running app; the exit is not a clean one by design.
            $killedExit = $smoke.WaitExit($app, 120)
        } finally {
            $smoke.StopApp($app)
        }

        # A hard kill orphans the one-shot fixture workers that were mid-synthesis. They finish
        # their sleep and exit on their own, but until they do they can still write their
        # partial destination files into the work tree; wait for them so the damage below is the
        # last word on the tree, and record what was seen.
        $stragglersAfterKill = @(Get-WorkerPythonPids -AppDir $appDir)
        $stragglerWatch = [System.Diagnostics.Stopwatch]::StartNew()
        $stragglerSeen = @{ pids = @($stragglersAfterKill) }
        $settled = Wait-UiaCondition -Driver $driver -PollMilliseconds 500 -TimeoutSeconds 90 `
            -Description 'the interrupted run''s in-flight fixture workers to exit' `
            -Probe {
            $stragglerSeen.pids = @(Get-WorkerPythonPids -AppDir $appDir)
            return ($stragglerSeen.pids.Count -eq 0)
        } -StateOf {
            param($value)
            "worker pids: $(@($stragglerSeen.pids) -join ', ')"
        }
        $stragglerWatch.Stop()

        # ---- Parent damage: choose intact/damaged/missing sets and plant the sweep cases. ----
        $trees = @(Get-RecoveryTree $workParent)
        if ($trees.Count -ne 1) {
            throw "Expected exactly one conversion work tree after the kill; found $($trees.Count): $(@($trees | ForEach-Object Name) -join ', ')."
        }
        $workRoot = $trees[0].FullName
        $recovery = Get-Content -LiteralPath (Join-Path $workRoot 'recovery.json') -Raw | ConvertFrom-Json
        $snapshot = Get-Content -LiteralPath (Join-Path $workRoot 'snapshot.json') -Raw | ConvertFrom-Json
        $committedIds = @($recovery.chunks | Sort-Object chunk_index | ForEach-Object { [string]$_.chunk_id })
        $snapshotIds = @($snapshot.chunks | Sort-Object index | ForEach-Object { [string]$_.chunk_id })
        if ($committedIds.Count -lt 3 -or @($committedIds | Where-Object { -not $_ }).Count -gt 0) {
            throw "The killed run committed $($committedIds.Count) identified chunk(s); the scenario needs at least 3 so two can be damaged and one reused."
        }
        $damaged = @($committedIds[0..1])
        $intact = @($committedIds | Select-Object -Skip 2)
        $missingIds = @($snapshotIds | Where-Object { $committedIds -notcontains $_ })
        if ($intact.Count -lt 1) { throw "The killed run left no intact committed chunk to prove reuse." }
        if ($missingIds.Count -lt 1) { throw "The killed run committed every chunk; nothing would be regenerated on resume." }

        $intactBefore = @(foreach ($id in $intact) {
                $facts = Get-FileFacts (Join-Path $workRoot "native/$id.mp3")
                [ordered]@{ id = $id; bytes = $facts.bytes; sha256 = $facts.sha256; mtimeUtc = $facts.mtimeUtc }
            })
        $nativeDir = Join-Path $workRoot 'native'
        Remove-Item -LiteralPath (Join-Path $nativeDir "$($damaged[0]).mp3") -Force
        Set-Content -LiteralPath (Join-Path $nativeDir "$($damaged[1]).mp3") -Value ('not-audio-' * 6) -Encoding ASCII -NoNewline
        Copy-Item -LiteralPath (Join-Path $nativeDir "$($intact[0]).mp3") -Destination (Join-Path $nativeDir 'chunk-999999.mp3') -Force
        Set-Content -LiteralPath (Join-Path $nativeDir 'chunk-999999.json') -Value '{"chunk":"unrecorded"}' -Encoding ASCII
        Set-Content -LiteralPath (Join-Path $nativeDir 'crash-leftover.tmp') -Value 'leftover' -Encoding ASCII
        $strayName = 'recovery.json.' + [Guid]::NewGuid().ToString('N') + '.tmp'
        Set-Content -LiteralPath (Join-Path $workRoot $strayName) -Value '{"phase":"tts"}' -Encoding ASCII
        $extraFiles = @('native/chunk-999999.mp3', 'native/chunk-999999.json', 'native/crash-leftover.tmp', $strayName)
        # The orphaned workers' own partial destinations are real sweep cases too: the resume must
        # delete every temporary file it finds, not only the four planted kinds.
        foreach ($file in @(Get-ChildItem -LiteralPath $workRoot -Recurse -File -Filter '*.tmp')) {
            $relative = $file.FullName.Substring($workRoot.Length + 1).Replace('\', '/')
            if ($extraFiles -notcontains $relative) { $extraFiles += $relative }
        }

        # The resume must synthesize quickly: the slow delay was only for the kill window.
        Set-Content -Path $fixture.SynthLogFile -Value '' -Encoding Ascii
        Set-Content -Path $fixture.SynthModeFile -Value 'synthesize-mp3' -Encoding Ascii
        Set-Content -Path $fixture.SynthDelayFile -Value '0' -Encoding Ascii

        # ---- Second app: the offer, Resume, Discard, and a brand-new import. ----
        $app = $smoke.StartApp(@{
            AppDir = $appDir; DataRoot = $dataRoot; Tag = 'recovery-resume'
            WorkingDirectory = $fixture.LaunchDir
        })
        try {
            $recoverJob = $smoke.InvokeWorker(@{
                Scenario = 'ConversionRecovery'; ProcessId = $app.Pid; TimeoutSeconds = 540
                AppDir = $appDir; DataRoot = $dataRoot; BookStem = $fixture.BookStem
                WorkerModeFile = $modeFile; Phase = 'recover'
                IntactChunkIds = ($intact -join ',')
                DamagedChunkIds = ($damaged -join ',')
                MissingChunkIds = ($missingIds -join ',')
                ProtectedPaths = $protectedList
            })
            $exitCode = $smoke.WaitExit($app, 60)
        } finally {
            $smoke.StopApp($app)
        }

        # ---- Parent observations after the run. ----
        $orphanPids = @(Get-WorkerPythonPids -AppDir $appDir)
        $protectedAfter = @(foreach ($entry in @($fixture.Protected)) {
                $path = Join-Path $dataRoot $entry.relative
                $exists = Test-Path -LiteralPath $path
                $bytes = if ($exists) { [long](Get-Item -LiteralPath $path).Length } else { [long]0 }
                $sha = if ($exists) { Get-BuildSha256 $path } else { '' }
                [ordered]@{
                    relative = $entry.relative; exists = $exists; bytes = $bytes
                    sha256 = $sha; matchesSeed = ($exists -and $sha -eq $entry.sha256)
                }
            })
        $remainingTrees = @(Get-RecoveryTree $workParent)
        $fixtureWorkerPresent = Test-Path (Join-Path $edgeWorkerDir 'edge_fixture_worker.py')
        $modeFilePresent = Test-Path $modeFile
        $synthModeFilePresent = Test-Path $fixture.SynthModeFile

        # Observations only; the pure verdict decides the scenario.
        $steps = New-EvidenceStepList
        Add-EvidenceStep -Steps $steps -Step @{ step = 'killed-app-exit'; exitCode = $killedExit; killed = $true }
        Add-EvidenceStep -Steps $steps -Step ([ordered]@{
                step = 'straggler-workers'
                pidsAfterKill = @($stragglersAfterKill)
                settledSeconds = [math]::Round($stragglerWatch.Elapsed.TotalSeconds, 2)
                orphanTemporaryFiles = @($extraFiles | Where-Object { $_.EndsWith('.tmp') })
            })
        Add-EvidenceStep -Steps $steps -Step @{ step = 'worker-start'; ok = [bool]$startJob.ok; error = $startJob.error; steps = $startJob.steps }
        Add-EvidenceStep -Steps $steps -Step ([ordered]@{
                step = 'damage'
                conversionId = [string]$snapshot.conversion_id
                workTreeName = [string]$trees[0].Name
                totalChunks = $snapshotIds.Count
                committedAtKill = $committedIds.Count
                damagedIds = $damaged
                intactIds = $intact
                missingIds = $missingIds
                extraFiles = $extraFiles
                intactBefore = $intactBefore
            })
        Add-EvidenceStep -Steps $steps -Step @{ step = 'worker-recover'; ok = [bool]$recoverJob.ok; error = $recoverJob.error; steps = $recoverJob.steps }
        Add-EvidenceStep -Steps $steps -Step @{ step = 'app-exit'; exitCode = $exitCode }
        Add-EvidenceStep -Steps $steps -Step @{ step = 'protected-after'; paths = $protectedAfter }
        Add-EvidenceStep -Steps $steps -Step @{ step = 'orphan-workers'; pids = @($orphanPids) }
        Add-EvidenceStep -Steps $steps -Step ([ordered]@{
                step = 'catalog-staging'
                fixtureWorkerPresent = $fixtureWorkerPresent
                modeFilePresent = $modeFilePresent
                synthModeFilePresent = $synthModeFilePresent
                mode = (Get-Content $modeFile -Raw).Trim()
                synthModeFile = (Get-Content $fixture.SynthModeFile -Raw).Trim()
                synthDelayMs = (Get-Content $fixture.SynthDelayFile -Raw).Trim()
            })
        Add-EvidenceStep -Steps $steps -Step ([ordered]@{
                step = 'work-tree'
                abandonedTreePresent = Test-Path -LiteralPath $workRoot
                remainingWorkTrees = @($remainingTrees | ForEach-Object { [string]$_.Name })
            })

        $reportData = [ordered]@{
            book = $fixture.Book
            appPath = $appDir
            release = [ordered]@{
                stoneTextDllLastWriteUtc = (Get-Item (Join-Path $smoke.PublishDir 'StoneText.dll')).LastWriteTimeUtc.ToString('o')
            }
            catalog = [ordered]@{
                mechanism = 'deterministic fixture worker staged over workers/edge/worker.py in this scenario''s app copy; the live Edge service and a real service catalog were NOT exercised'
                fixtureWorker = 'tests/fixtures/workers/edge_fixture_worker.py'
                modeControl = 'workers/edge/smoke-mode.txt (mixed) read per one-shot worker spawn; synthesize mode and delay from workers/edge/smoke-synth-mode.txt and smoke-synth-delay-ms.txt'
                fixtureWorkerPresent = $fixtureWorkerPresent
                modeFilePresent = $modeFilePresent
                sourceRevision = 'fixture-edge-tts 1.0'
            }
            conversion = [ordered]@{
                conversionId = [string]$snapshot.conversion_id
                workTree = [string]$trees[0].Name
                totalChunks = $snapshotIds.Count
                committedAtKill = $committedIds.Count
                damaged = $damaged
                intact = $intact
                missing = $missingIds
                killedExitCode = $killedExit
                stragglerWorkerPids = @($stragglersAfterKill)
                sweepCases = $extraFiles
            }
            resume = [ordered]@{ exitCode = $exitCode }
            protected = $protectedAfter
            orphanWorkerPids = @($orphanPids)
            isolation = [ordered]@{
                ghostDesktop = $smoke.DesktopName
                mechanism = 'both applications and every UIA driver start on the scenario''s per-run win32 desktop (CreateProcessW lpDesktop), so user focus, input, and alt-tab cannot reach the run and the run cannot steal focus'
                screenshots = 'captured by the driver from inside the ghost desktop; a headless desktop can yield black frames, so the JSON steps are the evidence of record'
            }
        }

        return @{ Steps = $steps; Report = $reportData }
    } `
    -WorkerFlow {
        param($worker)
        $job = $worker.Job
        $steps = $worker.Steps
        $edgeWorkerDir = Join-Path $job.AppDir 'workers/edge'
        $workParent = Join-Path $job.DataRoot 'work'

        function Get-RecoveryTree {
            param([string]$Parent)
            if (-not (Test-Path -LiteralPath $Parent)) { return @() }
            return @(Get-ChildItem -LiteralPath $Parent -Directory | Where-Object {
                    (Test-Path -LiteralPath (Join-Path $_.FullName 'snapshot.json')) -and
                    (Test-Path -LiteralPath (Join-Path $_.FullName 'recovery.json'))
                })
        }
        function Read-ConversionStatus {
            param([IntPtr]$MainHwnd)
            $element = Find-ElementById $MainHwnd 'ConversionStatus'
            if ($null -eq $element) { return '' }
            return [string]$element.Current.Name
        }
        function Get-FileFacts {
            param([string]$Path)
            if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
                return [ordered]@{ exists = $false; bytes = [long]0; sha256 = ''; mtimeUtc = '' }
            }
            $item = Get-Item -LiteralPath $Path
            return [ordered]@{
                exists = $true
                bytes = [long]$item.Length
                sha256 = Get-BuildSha256 $Path
                mtimeUtc = $item.LastWriteTimeUtc.ToString('o')
            }
        }
        function Test-IsEnabled {
            param([IntPtr]$MainHwnd, [string]$Id)
            $element = Find-ElementById $MainHwnd $Id
            if ($null -eq $element) { return $false }
            return [bool]$element.Current.IsEnabled
        }
        function Assert-NoFailureDialog {
            $lines = Read-AppDialogLines
            if ($null -ne $lines) { throw ('unexpected failure dialog: ' + ($lines -join ' | ')) }
        }

        $window = Get-MainWindow
        $mainHwnd = [IntPtr]$window.Current.NativeWindowHandle

        if ([string]$job.Phase -eq 'start') {
            # ---- Phase 1: an ordinary book becomes an interrupted conversion. ----
            Save-UiaScreenshot -Driver $worker.Driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'recovery-start-empty'
            Import-EpubThroughPicker $window $job.BookStem

            $readyBefore = Wait-ReadinessText $mainHwnd { param($text) $text -like 'Not ready:*' }
            Add-EvidenceStep -Steps $steps -Step (@{ step = 'readiness-before-analysis'; text = $readyBefore })

            Invoke-AppButton ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'AnalyzeButton'
            $workers = Wait-WorkerPythonAlive
            Add-EvidenceStep -Steps $steps -Step (@{ step = 'worker-python-running'; workers = $workers })

            $analysisRows = Wait-ReviewRows $mainHwnd { param($all) $all.Count -ge 1 }
            Add-EvidenceStep -Steps $steps -Step @{ step = 'review-rows'; count = $analysisRows.Count }
            Save-UiaScreenshot -Driver $worker.Driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'recovery-review-rows'
            # One character role is enough to freeze the cast: merge every ranked row into one.
            if ($analysisRows.Count -ge 2) {
                foreach ($row in $analysisRows) { Set-ReviewRowSelected $mainHwnd $row.rowId $true }
                # With every row selected the merge gate opens and rename stays closed: rename
                # needs exactly one selected row.
                [void](Wait-EditButtonState $mainHwnd $false $true)
                Invoke-AppButton ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'MergeReviewButton'
                $analysisRows = Wait-ReviewRows $mainHwnd { param($all) $all.Count -eq 1 }
                Add-EvidenceStep -Steps $steps -Step @{ step = 'review-merged'; rowsAfter = $analysisRows.Count }
            }
            Add-EvidenceStep -Steps $steps -Step (@{ step = 'analysis-worker-gone'; workerGone = (Wait-WorkerPythonGone 180) })

            # Fixture catalog (mixed mode serves catalog-ok), then one voice per role.
            Invoke-ButtonById $mainHwnd 'CastingRefreshButton'
            $freshIds = Wait-CastingRows $mainHwnd { param($ids) @($ids | Where-Object { $_ -in 'en-US-AriaNeural', 'en-GB-RyanNeural' }).Count -eq 2 }
            Add-EvidenceStep -Steps $steps -Step (@{ step = 'catalog-fresh'; uiVoiceIds = $freshIds })

            $roleLast = @{ ids = @() }
            $roleIds = Wait-UiaCondition -Driver $worker.Driver -PollMilliseconds 400 `
                -Description 'the narrator, unknown-speaker, and character role rows' `
                -Probe {
                $roleLast.ids = Get-RoleRowIds $mainHwnd
                if ($roleLast.ids.Count -ge 3) { return ,$roleLast.ids }
                return @()
            } -StateOf {
                param($value)
                "role rows: $(@($roleLast.ids) -join ', ')"
            }
            $narratorId = 'CastingRoleRow:narrator'
            $unknownId = 'CastingRoleRow:unknown-speaker'
            $characterId = @($roleIds | Where-Object { $_ -ne $narratorId -and $_ -ne $unknownId })[0]
            Add-EvidenceStep -Steps $steps -Step (@{ step = 'cast-roles'; roleRowIds = $roleIds; characterRowId = $characterId })

            Select-RoleRow $mainHwnd $narratorId
            Wait-PickerTitle $mainHwnd 'Narrator' | Out-Null
            Invoke-CastingRowSelect $mainHwnd 'en-US-AriaNeural'
            $narratorAssignment = Wait-RoleAssignment $mainHwnd $narratorId 'en-US-AriaNeural (edge)'
            Add-EvidenceStep -Steps $steps -Step (@{ step = 'narrator-assigned'; assignment = $narratorAssignment })

            Select-RoleRow $mainHwnd $unknownId
            Wait-PickerTitle $mainHwnd 'Unknown speaker' | Out-Null
            Invoke-CastingRowSelect $mainHwnd 'en-GB-RyanNeural'
            $unknownAssignment = Wait-RoleAssignment $mainHwnd $unknownId 'en-GB-RyanNeural (edge)'
            Add-EvidenceStep -Steps $steps -Step (@{ step = 'unknown-assigned'; assignment = $unknownAssignment })

            # The character takes the other-accent voice, so the filter widens first. The picker
            # rows themselves prove the role is active: the fixture catalog only offers Natasha
            # once the row set for the selected role renders.
            Select-RoleRow $mainHwnd $characterId
            Set-FilterToggle $mainHwnd 'CastingFilterOtherAccents' $true
            Wait-CastingRows $mainHwnd { param($ids) @($ids -contains 'en-AU-NatashaNeural') } | Out-Null
            Invoke-CastingRowSelect $mainHwnd 'en-AU-NatashaNeural'
            $characterAssignment = Wait-RoleAssignment $mainHwnd $characterId 'en-AU-NatashaNeural (edge)'
            Add-EvidenceStep -Steps $steps -Step (@{ step = 'character-assigned'; assignment = $characterAssignment })

            $ready = Wait-ReadinessText $mainHwnd { param($text) $text -eq 'The cast is ready.' }
            Add-EvidenceStep -Steps $steps -Step (@{ step = 'cast-ready'; readinessText = $ready })

            # Slow synthesis with a 4s delay, so the kill lands mid-synthesis.
            Set-Content -Path (Join-Path $edgeWorkerDir 'smoke-synth-mode.txt') -Value 'synthesize-slow' -Encoding Ascii
            Set-Content -Path (Join-Path $edgeWorkerDir 'smoke-synth-delay-ms.txt') -Value '4000' -Encoding Ascii
            Add-EvidenceStep -Steps $steps -Step ([ordered]@{
                    step = 'synth-controls'
                    mode = (Get-Content (Join-Path $edgeWorkerDir 'smoke-synth-mode.txt') -Raw).Trim()
                    delayMs = (Get-Content (Join-Path $edgeWorkerDir 'smoke-synth-delay-ms.txt') -Raw).Trim()
                })

            Invoke-AppButton ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'StartConvertingButton'
            $observed = @{ status = ''; committed = 0 }
            $mid = Wait-UiaCondition -Driver $worker.Driver -PollMilliseconds 400 -TimeoutSeconds 120 `
                -Description 'two committed chunks with the status line synthesizing' `
                -Probe {
                $trees = @(Get-RecoveryTree $workParent)
                if ($trees.Count -ne 1) { return $null }
                $recoveryPath = Join-Path $trees[0].FullName 'recovery.json'
                $ids = @()
                if (Test-Path -LiteralPath $recoveryPath) {
                    try {
                        $document = Get-Content -LiteralPath $recoveryPath -Raw | ConvertFrom-Json
                        $ids = @($document.chunks | Sort-Object chunk_index | ForEach-Object { [string]$_.chunk_id })
                    } catch { $ids = @() }
                }
                $observed.status = Read-ConversionStatus $mainHwnd
                $observed.committed = @($ids | Where-Object { $_ }).Count
                # Three committed chunks keep at least one intact chunk to reuse after the two
                # damaged ones are chosen, and the book has far more chunks than that.
                if ($observed.committed -ge 3 -and $observed.status -like 'Synthesizing speech:*') {
                    return [ordered]@{ statusText = $observed.status; committedCount = $ids.Count; committedIds = $ids }
                }
                return $null
            } -StateOf {
                param($value)
                "committed $($observed.committed) chunk(s), status '$($observed.status)'"
            } -EachPoll { Assert-NoFailureDialog }
            Add-EvidenceStep -Steps $steps -Step ([ordered]@{
                step = 'mid-synthesis'
                statusText = [string]$mid.statusText
                committedCount = [int]$mid.committedCount
                committedIds = @($mid.committedIds)
            })

            # Kill the whole application process: the interruption the offer recovers from.
            [System.Diagnostics.Process]::GetProcessById([int]$job.ProcessId).Kill()
            Add-EvidenceStep -Steps $steps -Step ([ordered]@{
                step = 'kill'
                killed = $true
                committedCount = [int]$mid.committedCount
                committedIds = @($mid.committedIds)
                statusText = [string]$mid.statusText
            })
            return
        }

        # ---- Phase 2: the launch offer, Resume, Discard, and a new book. ----
        $notice = Wait-ElementById $mainHwnd 'ConversionRecoveryNotice' -Seconds 60
        $noticeText = [string]$notice.Current.Name
        $resumePresent = $null -ne (Find-ElementById $mainHwnd 'ResumeConversionButton')
        $discardPresent = $null -ne (Find-ElementById $mainHwnd 'DiscardConversionButton')
        $treesBeforeResume = @(Get-RecoveryTree $workParent)
        if ($treesBeforeResume.Count -ne 1) {
            throw "Expected exactly one unfinished conversion work tree at launch; found $($treesBeforeResume.Count): $(@($treesBeforeResume | ForEach-Object Name) -join ', ')."
        }
        $workTreeName = [string]$treesBeforeResume[0].Name
        Add-EvidenceStep -Steps $steps -Step ([ordered]@{
                step = 'offer-shown'
                notice = $noticeText
                noticeNamesBook = $noticeText.Contains($job.BookStem + '.epub')
                importEnabled = (Test-IsEnabled $mainHwnd 'ImportButton')
                resumeButtonPresent = $resumePresent
                discardButtonPresent = $discardPresent
                workTreeName = $workTreeName
                workTreeCount = $treesBeforeResume.Count
            })
        Save-UiaScreenshot -Driver $worker.Driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'recovery-offer'

        # Initial file state: what the resumed run must reuse, regenerate, and sweep away.
        $intactIds = @(@([string]$job.IntactChunkIds) -split ',' | Where-Object { $_ })
        $damagedIds = @(@([string]$job.DamagedChunkIds) -split ',' | Where-Object { $_ })
        $missingIds = @(@([string]$job.MissingChunkIds) -split ',' | Where-Object { $_ })
        $nativeDir = Join-Path $treesBeforeResume[0].FullName 'native'
        $intactInitial = @(foreach ($id in $intactIds) {
                $facts = Get-FileFacts (Join-Path $nativeDir "$id.mp3")
                [ordered]@{ id = $id; exists = $facts.exists; bytes = $facts.bytes; sha256 = $facts.sha256; mtimeUtc = $facts.mtimeUtc }
            })
        $damagedInitial = @(foreach ($id in $damagedIds) {
                $facts = Get-FileFacts (Join-Path $nativeDir "$id.mp3")
                [ordered]@{ id = $id; exists = $facts.exists; bytes = $facts.bytes; sha256 = $facts.sha256 }
            })
        $extrasInitial = @()
        $extraRelatives = New-Object System.Collections.Generic.List[string]
        foreach ($relative in @('native/chunk-999999.mp3', 'native/chunk-999999.json')) {
            $extraRelatives.Add($relative)
        }
        # Every temporary file the kill and the stragglers left behind is a sweep case as well; the
        # parent lists the same set, so the resume's sweep is checked file by file.
        foreach ($file in @(Get-ChildItem -LiteralPath $treesBeforeResume[0].FullName -Recurse -File -Filter '*.tmp' -ErrorAction SilentlyContinue)) {
            $extraRelatives.Add($file.FullName.Substring($treesBeforeResume[0].FullName.Length + 1).Replace('\', '/'))
        }
        foreach ($relative in $extraRelatives) {
            $extrasInitial += [ordered]@{ relative = $relative; exists = (Test-Path -LiteralPath (Join-Path $treesBeforeResume[0].FullName $relative)) }
        }
        Add-EvidenceStep -Steps $steps -Step ([ordered]@{
                step = 'initial-state'
                intact = $intactInitial
                damaged = $damagedInitial
                extras = $extrasInitial
            })

        # Hold one file inside the analysis area open without sharing, so the run's single
        # deletion site cannot remove that area. Nothing in the resume reads the analysis area,
        # so every other step still runs; only cleanup is blocked, which is exactly the
        # cleanup-pending state. The handle is released after the pending line is observed.
        $lockPath = Join-Path $treesBeforeResume[0].FullName 'analysis/cleanup-lock.bin'
        $analysisDir = Split-Path -Parent $lockPath
        if (-not (Test-Path -LiteralPath $analysisDir)) { New-Item -ItemType Directory -Force -Path $analysisDir | Out-Null }
        Set-Content -LiteralPath $lockPath -Value 'held open by the smoke' -Encoding ASCII
        $lockStream = [System.IO.File]::Open($lockPath, [System.IO.FileMode]::Open, [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::None)

        Invoke-ButtonById $mainHwnd 'ResumeConversionButton'
        # The cleanup failure is an expected outcome of this run, not an unexpected failure: it
        # raises one dialog naming the reason. Dismiss it in each poll and keep its text as
        # evidence, so the probe can still read the settled status line.
        $cleanupDialog = @{ lines = @(); seen = $false }
        $pending = Wait-UiaCondition -Driver $worker.Driver -PollMilliseconds 400 -TimeoutSeconds 300 `
            -Description 'the resumed conversion to report cleanup pending' `
            -Probe {
            $status = Read-ConversionStatus $mainHwnd
            if ($status -like 'Cleanup pending:*') { return $status }
            return $null
        } -StateOf {
            param($value)
            "status line: '$(Read-ConversionStatus $mainHwnd)'"
        } -EachPoll {
            $lines = Read-AppDialogLines
            if ($null -ne $lines) {
                $cleanupDialog.lines = @($lines)
                $cleanupDialog.seen = $true
                $dialogHwnd = [StoneTextSmoke.DialogNative]::MessageBoxOfPid([uint32]$job.ProcessId, 'StoneText')
                if ($dialogHwnd -ne [IntPtr]::Zero) {
                    [void][StoneTextSmoke.DialogNative]::PostMessageW($dialogHwnd, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)
                }
            }
        }
        $complete = $pending
        # The dialog can arrive on the same tick as the settled line, after the last poll. Dismiss
        # whatever is still up and record it, so the offer and discard steps below run on an
        # unblocked window.
        for ($attempt = 0; $attempt -lt 40; $attempt++) {
            $lines = Read-AppDialogLines
            if ($null -eq $lines) { break }
            $cleanupDialog.lines = @($lines)
            $cleanupDialog.seen = $true
            $dialogHwnd = [StoneTextSmoke.DialogNative]::MessageBoxOfPid([uint32]$job.ProcessId, 'StoneText')
            if ($dialogHwnd -ne [IntPtr]::Zero) {
                [void][StoneTextSmoke.DialogNative]::PostMessageW($dialogHwnd, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)
            }
            Start-Sleep -Milliseconds 250
        }
        $recovery = Get-Content -LiteralPath (Join-Path $treesBeforeResume[0].FullName 'recovery.json') -Raw | ConvertFrom-Json
        $snapshot = Get-Content -LiteralPath (Join-Path $treesBeforeResume[0].FullName 'snapshot.json') -Raw | ConvertFrom-Json
        $committedAfter = @($recovery.chunks | Sort-Object chunk_index | ForEach-Object { [string]$_.chunk_id })
        $snapshotIds = @($snapshot.chunks | Sort-Object index | ForEach-Object { [string]$_.chunk_id })
        Add-EvidenceStep -Steps $steps -Step ([ordered]@{
                step = 'resume-complete'
                statusText = [string]$complete
                recoveryChunkCount = $committedAfter.Count
                snapshotChunkCount = $snapshotIds.Count
                failureStage = if ($null -ne $recovery.failure) { [string]$recovery.failure.stage } else { '' }
                failureReason = if ($null -ne $recovery.failure) { [string]$recovery.failure.reason } else { '' }
                partCount = @($recovery.parts).Count
                cleanupDialogSeen = [bool]$cleanupDialog.seen
                cleanupDialogLines = @($cleanupDialog.lines)
            })

        # The pending state must keep blocking: the work tree is still there, the offer still
        # stands, and no other book can start.
        $pendingTreePresent = Test-Path -LiteralPath $treesBeforeResume[0].FullName
        $pendingNotice = Find-ElementById $mainHwnd 'ConversionRecoveryNotice'
        Add-EvidenceStep -Steps $steps -Step ([ordered]@{
                step = 'cleanup-blocked'
                workTreePresent = [bool]$pendingTreePresent
                noticePresent = ($null -ne $pendingNotice)
                noticeText = if ($null -ne $pendingNotice) { [string]$pendingNotice.Current.Name } else { '' }
                importEnabled = (Test-IsEnabled $mainHwnd 'ImportButton')
                resumePresent = ($null -ne (Find-ElementById $mainHwnd 'ResumeConversionButton'))
                discardPresent = ($null -ne (Find-ElementById $mainHwnd 'DiscardConversionButton'))
            })
        # Release the handle so the discard's own cleanup can finish.
        $lockStream.Dispose()

        # ---- Export evidence: the resumed run finished synthesis and exported the book's
        # ---- ready chapters through the bundled FFmpeg. Probe the produced parts directly.
        $bookFolder = Join-Path $job.DataRoot (Join-Path 'books' ([string]$snapshot.book.book_stem + '--' + [string]$snapshot.conversion_id))
        $ffprobePath = Join-Path $job.AppDir 'runtime/ffmpeg/ffprobe.exe'
        $ffprobePresent = Test-Path -LiteralPath $ffprobePath
        $partFiles = @()
        if (Test-Path -LiteralPath $bookFolder) {
            $partFiles = @(Get-ChildItem -LiteralPath $bookFolder -File -Filter '*.opus' | Sort-Object Name)
        }
        $probedParts = @()
        foreach ($file in $partFiles) {
            $probe = [ordered]@{
                fileName = $file.Name; probeOk = $false; codec = ''; container = ''
                channels = 0; sampleRate = 0; durationSeconds = 0.0; title = ''; track = ''; tagNames = @()
            }
            if ($ffprobePresent) {
                try {
                    $raw = & $ffprobePath -hide_banner -v error `
                        -show_entries 'stream=codec_name,channels,sample_rate,duration:stream_tags' `
                        -show_entries 'format=format_name' -of json $file.FullName
                    $document = ((@($raw) -join "`n") | ConvertFrom-Json)
                    $stream = @($document.streams)[0]
                    $tags = @($stream.tags.PSObject.Properties)
                    $probe.codec = [string]$stream.codec_name
                    $probe.container = [string]$document.format.format_name
                    $probe.channels = [int]$stream.channels
                    $probe.sampleRate = [int]$stream.sample_rate
                    $probe.durationSeconds = [double]$stream.duration
                    $probe.title = [string]$stream.tags.title
                    $probe.track = [string]$stream.tags.track
                    $probe.tagNames = @($tags | ForEach-Object { [string]$_.Name })
                    $probe.probeOk = $true
                } catch {
                    $probe.error = [string]$_.Exception.Message
                }
            }
            $probedParts += $probe
        }
        $tempLeftovers = @()
        if (Test-Path -LiteralPath $bookFolder) {
            $tempLeftovers = @(Get-ChildItem -LiteralPath $bookFolder -File -Filter '*.tmp' -ErrorAction SilentlyContinue)
        }
        Add-EvidenceStep -Steps $steps -Step ([ordered]@{
                step = 'export'
                statusText = [string]$complete
                bookFolder = $bookFolder
                bookFolderPresent = (Test-Path -LiteralPath $bookFolder)
                ffprobePath = $ffprobePath
                ffprobePresent = $ffprobePresent
                partFileNames = @($partFiles | ForEach-Object { [string]$_.Name })
                parts = @($probedParts)
                recoveryPartCount = @($recovery.parts).Count
                nativeChunkCount = @(Get-ChildItem -LiteralPath $nativeDir -File -Filter '*.mp3' -ErrorAction SilentlyContinue).Count
                snapshotChunkCount = $snapshotIds.Count
                tempFiles = @($tempLeftovers | ForEach-Object { [string]$_.Name })
            })

        # ---- Finalization evidence: both metadata copies, the recovery record's finalize
        # ---- state, and the retained native chunks. A missing copy leaves its fields falsy.
        $folderName = Split-Path -Leaf $bookFolder
        $innerPath = Join-Path $bookFolder ($folderName + '.json')
        $parentPath = Join-Path (Split-Path -Parent $bookFolder) ($folderName + '.json')
        $innerFacts = Get-FileFacts $innerPath
        $parentFacts = Get-FileFacts $parentPath
        $metadataText = ''
        if ($innerFacts.exists) { $metadataText = [System.IO.File]::ReadAllText($innerPath) }
        $metadata = $null
        if ($metadataText.Length -gt 0) {
            try { $metadata = $metadataText | ConvertFrom-Json } catch { $metadata = $null }
        }
        $identical = ($innerFacts.exists -and $parentFacts.exists -and
            [long]$innerFacts.bytes -gt 0 -and [long]$innerFacts.bytes -eq [long]$parentFacts.bytes -and
            -not [string]::IsNullOrEmpty([string]$innerFacts.sha256) -and
            [string]$innerFacts.sha256 -eq [string]$parentFacts.sha256)
        $absoluteNeedles = @()
        foreach ($needle in @([string]$job.DataRoot, [string]$treesBeforeResume[0].FullName)) {
            if ($needle) {
                # A JSON string escapes each backslash, so search the plain and escaped forms.
                $absoluteNeedles += $needle
                $absoluteNeedles += $needle.Replace('\', '\\')
            }
        }
        $containsAbsolutePath = $false
        foreach ($needle in $absoluteNeedles) {
            if ($metadataText.IndexOf($needle, [System.StringComparison]::OrdinalIgnoreCase) -ge 0) {
                $containsAbsolutePath = $true
            }
        }
        $metadataPartCount = if ($null -ne $metadata) { @($metadata.parts).Count } else { 0 }
        $recoveryPartCount = @($recovery.parts).Count
        $schemaVersion = if ($null -ne $metadata) { [int]$metadata.schema_version } else { 0 }
        $metadataConversionId = if ($null -ne $metadata) { [string]$metadata.conversion_id } else { '' }
        $conversionIdMatches = ($metadataConversionId -eq [string]$snapshot.conversion_id)
        $chapterCount = if ($null -ne $metadata) { @($metadata.chapters).Count } else { 0 }
        $characterCount = if ($null -ne $metadata) { @($metadata.characters).Count } else { 0 }
        $assignmentCount = if ($null -ne $metadata) { @($metadata.assignments).Count } else { 0 }
        $state = $recovery.finalization
        $finalizeComplete = $false
        $cleanupPending = $false
        $audioCopyCommitted = $false
        $parentCopyCommitted = $false
        if ($null -ne $state) {
            $finalizeComplete = [bool]$state.finalize_complete
            $cleanupPending = [bool]$state.cleanup_pending
            $audioCopyCommitted = [bool]$state.audio_copy_committed
            $parentCopyCommitted = [bool]$state.parent_copy_committed
        }
        Add-EvidenceStep -Steps $steps -Step ([ordered]@{
                step = 'finalization'
                statusText = [string]$complete
                folderName = $folderName
                innerPath = $innerPath
                parentPath = $parentPath
                innerExists = [bool]$innerFacts.exists
                parentExists = [bool]$parentFacts.exists
                innerBytes = [long]$innerFacts.bytes
                parentBytes = [long]$parentFacts.bytes
                innerSha256 = [string]$innerFacts.sha256
                parentSha256 = [string]$parentFacts.sha256
                identical = [bool]$identical
                metadataParsed = ($null -ne $metadata)
                schemaVersion = [int]$schemaVersion
                metadataConversionId = [string]$metadataConversionId
                conversionIdMatches = [bool]$conversionIdMatches
                metadataPartCount = [int]$metadataPartCount
                recoveryPartCount = [int]$recoveryPartCount
                partCountMatches = [bool]($metadataPartCount -eq $recoveryPartCount)
                chapterCount = [int]$chapterCount
                characterCount = [int]$characterCount
                assignmentCount = [int]$assignmentCount
                containsAbsolutePath = [bool]$containsAbsolutePath
                containsNativeReference = [bool]($metadataText -match '(?i)native[/\\]|\.mp3|\.tmp')
                recoveryPhase = [string]$recovery.phase
                finalizeComplete = [bool]$finalizeComplete
                cleanupPending = [bool]$cleanupPending
                audioCopyCommitted = [bool]$audioCopyCommitted
                parentCopyCommitted = [bool]$parentCopyCommitted
                nativeChunkCount = @(Get-ChildItem -LiteralPath $nativeDir -File -Filter '*.mp3' -ErrorAction SilentlyContinue).Count
            })

        # Reuse proof: intact audio unchanged, damaged audio regenerated, extras swept.
        $intactAfter = @(foreach ($entry in $intactInitial) {
                $facts = Get-FileFacts (Join-Path $nativeDir "$($entry.id).mp3")
                [ordered]@{
                    id = $entry.id
                    beforeSha256 = $entry.sha256; afterSha256 = $facts.sha256
                    beforeMtimeUtc = $entry.mtimeUtc; afterMtimeUtc = $facts.mtimeUtc
                    bytes = $facts.bytes
                }
            })
        $damagedAfter = @(foreach ($entry in $damagedInitial) {
                $facts = Get-FileFacts (Join-Path $nativeDir "$($entry.id).mp3")
                [ordered]@{
                    id = $entry.id
                    beforeExists = $entry.exists; beforeBytes = $entry.bytes; beforeSha256 = $entry.sha256
                    afterExists = $facts.exists; afterBytes = $facts.bytes
                    afterSha256 = $facts.sha256; afterMtimeUtc = $facts.mtimeUtc
                }
            })
        $extrasAfter = @(foreach ($entry in $extrasInitial) {
                [ordered]@{ relative = $entry.relative; exists = (Test-Path -LiteralPath (Join-Path $treesBeforeResume[0].FullName $entry.relative)) }
            })
        Add-EvidenceStep -Steps $steps -Step ([ordered]@{
                step = 'resume-files'
                intact = $intactAfter
                damaged = $damagedAfter
                extras = $extrasAfter
            })
        Save-UiaScreenshot -Driver $worker.Driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'recovery-resumed'

        # The fixture's synth log names exactly the chunks the resume asked it to speak.
        $logPath = Join-Path $edgeWorkerDir 'smoke-synth-log.txt'
        $logLines = @()
        if (Test-Path -LiteralPath $logPath) {
            $logLines = @(Get-Content -LiteralPath $logPath | Where-Object { $_.Trim().Length -gt 0 } | ForEach-Object { $_.Trim() })
        }
        $expectedIds = @(@($damagedIds) + @($missingIds) | Sort-Object -Unique)
        Add-EvidenceStep -Steps $steps -Step ([ordered]@{
                step = 'synth-log'
                lines = @($logLines)
                expectedIds = $expectedIds
                intactIds = $intactIds
            })

        # Discard removes exactly this conversion's work tree and nothing else.
        Invoke-ButtonById $mainHwnd 'DiscardConversionButton'
        $discardObserved = @{ noticeGone = $false; workTreeGone = $false; importEnabled = $false }
        $discarded = Wait-UiaCondition -Driver $worker.Driver -PollMilliseconds 400 -TimeoutSeconds 60 `
            -Description 'the offer to clear and the import button to enable after discard' `
            -Probe {
            $discardObserved.noticeGone = $null -eq (Find-ElementById $mainHwnd 'ConversionRecoveryNotice')
            $discardObserved.workTreeGone = -not (Test-Path -LiteralPath $treesBeforeResume[0].FullName)
            $discardObserved.importEnabled = Test-IsEnabled $mainHwnd 'ImportButton'
            if ($discardObserved.noticeGone -and $discardObserved.workTreeGone -and $discardObserved.importEnabled) {
                return [ordered]@{
                    noticeGone = $discardObserved.noticeGone
                    workTreeGone = $discardObserved.workTreeGone
                    importEnabled = $discardObserved.importEnabled
                }
            }
            return $null
        } -StateOf {
            param($value)
            "noticeGone=$($discardObserved.noticeGone), workTreeGone=$($discardObserved.workTreeGone), importEnabled=$($discardObserved.importEnabled)"
        } -EachPoll { Assert-NoFailureDialog }
        $protectedAfter = @(foreach ($relative in @(@([string]$job.ProtectedPaths) -split ',' | Where-Object { $_ })) {
                $facts = Get-FileFacts (Join-Path $job.DataRoot $relative)
                [ordered]@{ relative = $relative; exists = $facts.exists; bytes = $facts.bytes }
            })
        $treesAfterDiscard = @(Get-RecoveryTree $workParent)
        Add-EvidenceStep -Steps $steps -Step ([ordered]@{
                step = 'discard'
                workTreeGone = [bool]$discarded.workTreeGone
                noticeGone = [bool]$discarded.noticeGone
                importEnabled = [bool]$discarded.importEnabled
                workTreeName = $workTreeName
                protectedPaths = $protectedAfter
                remainingWorkTrees = @($treesAfterDiscard | ForEach-Object { [string]$_.Name })
            })
        Save-UiaScreenshot -Driver $worker.Driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'recovery-discarded'

        # The source EPUB survived: a brand-new book import works after the discard.
        Import-EpubThroughPicker $window $job.BookStem
        $checkBoxCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::CheckBox)
        $chapterRowPattern = '^\d+: '
        $seen = @{ count = 0; names = @() }
        $chapterRows = Wait-UiaCondition -Driver $worker.Driver -PollMilliseconds 400 -TimeoutSeconds 60 `
            -Description 'at least one chapter row after the new import' `
            -Probe {
            $live = [System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)
            if ($null -eq $live) { return @() }
            $found = @($live.FindAll([System.Windows.Automation.TreeScope]::Descendants, $checkBoxCondition) |
                Where-Object { $_.Current.Name -match $chapterRowPattern })
            $seen.count = $found.Count
            $seen.names = @($found | ForEach-Object { $_.Current.Name })
            if ($found.Count -ge 1) { return ,$found }
            return @()
        } -StateOf {
            param($value)
            "chapter row count $($seen.count)"
        } -EachPoll { Assert-NoFailureDialog }
        Add-EvidenceStep -Steps $steps -Step ([ordered]@{
                step = 'post-import'
                rows = [int]$seen.count
                names = @($seen.names)
                workTrees = @(Get-ChildItem -LiteralPath $workParent -Directory -ErrorAction SilentlyContinue | ForEach-Object { [string]$_.Name })
            })
        Save-UiaScreenshot -Driver $worker.Driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'recovery-post-import'

        # Ghost-desktop close: UIA WindowPattern.Close() is lossy there (docs/history.md), so post
        # WM_CLOSE and prove the window gone; the parent's exit code is the proof.
        Close-AppWindow $window
        Add-EvidenceStep -Steps $steps -Step (@{ step = 'window-closed' })
    } `
    -Verdict 'ConversionRecovery'
