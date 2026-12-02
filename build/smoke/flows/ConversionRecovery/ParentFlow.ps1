<#
.SYNOPSIS
    The ConversionRecovery parent flow: kill a mid-synthesis run, wait out the interrupted
    run's fixture workers, damage its work tree, then observe the resume, the blocked cleanup,
    the export, the discard, and a fresh import.
#>

<#
.SYNOPSIS
    Runs the ConversionRecovery parent flow and returns @{ Steps; Report }.

.PARAMETER smoke
    The scenario parent context.

.PARAMETER fixture
    The hashtable Invoke-ConversionRecoveryPrepare returned.
#>
function Invoke-ConversionRecoveryParentFlow {
    param($smoke, $fixture)
    $appDir = $fixture.AppDir
    $dataRoot = $fixture.DataRoot
    $workParent = Join-Path $dataRoot 'work'
    $protectedList = (@($fixture.Protected | ForEach-Object { [string]$_.relative }) -join ',')
    # One step list for both app runs, each with its own step names.
    $steps = New-EvidenceStepList

    # ---- First app: import, real analysis, the v4 cast, start, then a mid-synthesis kill. ----
    $startFields = @{
        WorkerModeFile  = $fixture.ModeFile
        Phase           = 'start'
        IntactChunkIds  = ''
        DamagedChunkIds = ''
        MissingChunkIds = ''
        ProtectedPaths  = $protectedList
    }
    $startRun = Invoke-SmokeReport -Smoke $smoke -Fixture $fixture -Name 'ConversionRecovery' `
        -Tag 'recovery-start' -WaitSeconds 120 -NoReport -KeepAppDir -Steps $steps `
        -ExitStepName 'killed-app-exit' -ExitStepFields @{ killed = $true } `
        -WorkerStepName 'worker-start' -WorkerFields $startFields
    # The worker kills the running app; the exit is not a clean one by design.
    $killedExit = $startRun.ExitCode

    # A hard kill orphans the one-shot fixture workers that were mid-synthesis. They finish
    # their sleep and exit on their own, but until they do they can still write their
    # partial destination files into the work tree; wait for the conversion workers by their
    # own command line, so a warm-up worker cannot stand in for one.
    $conversionWorkerMarker = 'workers\edge\worker.py'
    function Get-ConversionWorkerPids {
        $prefix = $appDir.TrimEnd('\').ToLowerInvariant()
        $marker = $conversionWorkerMarker.ToLowerInvariant()
        $pids = @()
        foreach ($process in @(Get-CimInstance Win32_Process -Filter "Name = 'python.exe'")) {
            $command = if ($process.CommandLine) { $process.CommandLine.ToLowerInvariant() } else { '' }
            if ($command.Contains($prefix) -and $command.Contains($marker)) { $pids += [int]$process.ProcessId }
        }
        return $pids
    }
    $stragglersAfterKill = @(Get-ConversionWorkerPids)
    $stragglerWatch = [System.Diagnostics.Stopwatch]::StartNew()
    $stragglerSeen = @{ pids = @($stragglersAfterKill) }
    $stragglerSettled = Wait-UiaCondition -Driver $driver -PollMilliseconds 500 -TimeoutSeconds 90 -Optional `
        -Description 'the interrupted run''s in-flight fixture conversion workers to exit' `
        -Probe {
        $stragglerSeen.pids = @(Get-ConversionWorkerPids)
        return ($stragglerSeen.pids.Count -eq 0)
    } -StateOf {
        param($value)
        "worker pids: $(@($stragglerSeen.pids) -join ', ')"
    }
    $stragglerWatch.Stop()

    # ---- Parent damage: choose the intact/damaged/missing sets the resume must tell apart. ----
    $trees = @(Get-ConversionTree $workParent)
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

    $nativeDir = Join-Path $workRoot 'native'
    # Damage two committed chunks and leave the rest intact, so the resumed run has to tell
    # reuse from regeneration. The resumed chunk bytes themselves are the workflow seam's
    # proof; what only this run shows is that the fixture was asked for exactly these chunks.
    Remove-Item -LiteralPath (Join-Path $nativeDir "$($damaged[0]).mp3") -Force
    Set-Content -LiteralPath (Join-Path $nativeDir "$($damaged[1]).mp3") -Value ('not-audio-' * 6) -Encoding ASCII -NoNewline

    # The resume must synthesize quickly: the slow delay was only for the kill window.
    Set-Content -Path $fixture.SynthLogFile -Value '' -Encoding Ascii
    Set-Content -Path $fixture.SynthModeFile -Value 'synthesize-mp3' -Encoding Ascii
    Set-Content -Path $fixture.SynthDelayFile -Value '0' -Encoding Ascii

    # ---- Second app: the offer, the locked shell, Resume, Discard, and a brand-new import. ----
    $resumeFields = @{
        WorkerModeFile  = $fixture.ModeFile
        Phase           = 'recover'
        IntactChunkIds  = ($intact -join ',')
        DamagedChunkIds = ($damaged -join ',')
        MissingChunkIds = ($missingIds -join ',')
        ProtectedPaths  = $protectedList
    }
    $resumeRun = Invoke-SmokeReport -Smoke $smoke -Fixture $fixture -Name 'ConversionRecovery' `
        -Tag 'recovery-resume' -WaitSeconds 60 -KeepAppDir -Steps $steps `
        -WorkerStepName 'worker-recover' -WorkerFields $resumeFields

    # ---- Parent observations after the run. ----
    $edgeWorkerDir = Join-Path $appDir 'workers/edge'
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
    $remainingTrees = @(Get-ConversionTree $workParent)
    $fixtureWorkerPresent = Test-Path (Join-Path $edgeWorkerDir 'edge_fixture_worker.py')
    $modeFilePresent = Test-Path $fixture.ModeFile
    $synthModeFilePresent = Test-Path $fixture.SynthModeFile

    # Observations only; the pure verdict decides the scenario.
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step           = 'straggler-workers'
            marker         = $conversionWorkerMarker
            pidsAfterKill  = @($stragglersAfterKill)
            pidsRemaining  = @($stragglerSeen.pids)
            settled        = ($null -ne $stragglerSettled)
            settledSeconds = [math]::Round($stragglerWatch.Elapsed.TotalSeconds, 2)
        })
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step            = 'damage'
            conversionId    = [string]$snapshot.conversion_id
            workTreeName    = [string]$trees[0].Name
            totalChunks     = $snapshotIds.Count
            committedAtKill = $committedIds.Count
            damagedIds      = $damaged
            intactIds       = $intact
            missingIds      = $missingIds
        })
    Add-EvidenceStep -Steps $steps -Step @{ step = 'protected-after'; paths = $protectedAfter }
    Add-EvidenceStep -Steps $steps -Step @{ step = 'orphan-workers'; pids = @($resumeRun.OrphanPids) }
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step                 = 'catalog-staging'
            fixtureWorkerPresent = $fixtureWorkerPresent
            modeFilePresent      = $modeFilePresent
            synthModeFilePresent = $synthModeFilePresent
            mode                 = (Get-Content $fixture.ModeFile -Raw).Trim()
            synthModeFile        = (Get-Content $fixture.SynthModeFile -Raw).Trim()
            synthDelayMs         = (Get-Content $fixture.SynthDelayFile -Raw).Trim()
            liveServiceExercised = $false
        })
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step                 = 'work-tree'
            abandonedTreePresent = Test-Path -LiteralPath $workRoot
            remainingWorkTrees   = @($remainingTrees | ForEach-Object { [string]$_.Name })
        })

    $reportData = $resumeRun.Report
    $reportData['isolation']['mechanism'] = 'both applications and every UIA driver start on the scenario''s per-run win32 desktop (CreateProcessW lpDesktop), so user focus, input, and alt-tab cannot reach the run and the run cannot steal focus'
    $reportData['catalog'] = [ordered]@{
        mechanism            = 'deterministic fixture worker staged over workers/edge/worker.py in this scenario''s app copy; the live Edge service and a real service catalog were NOT exercised'
        fixtureWorker        = 'tests/fixtures/workers/edge_fixture_worker.py'
        modeControl          = 'workers/edge/smoke-mode.txt (mixed) read per one-shot worker spawn; synthesize mode and delay from workers/edge/smoke-synth-mode.txt and smoke-synth-delay-ms.txt'
        fixtureWorkerPresent = $fixtureWorkerPresent
        modeFilePresent      = $modeFilePresent
        liveServiceExercised = $false
        sourceRevision       = 'fixture-edge-tts 1.0'
    }
    $reportData['analysis'] = [ordered]@{
        mechanism          = [string]$fixture.AnalysisSubstitution
        liveModelExercised = $false
    }
    $reportData['conversion'] = [ordered]@{
        conversionId            = [string]$snapshot.conversion_id
        workTree                = [string]$trees[0].Name
        totalChunks             = $snapshotIds.Count
        committedAtKill         = $committedIds.Count
        damaged                 = $damaged
        intact                  = $intact
        missing                 = $missingIds
        killedExitCode          = $killedExit
        conversionWorkerMarker  = $conversionWorkerMarker
        stragglerWorkerPids     = @($stragglersAfterKill)
        stragglersSettled       = ($null -ne $stragglerSettled)
        stragglerSettledSeconds = [math]::Round($stragglerWatch.Elapsed.TotalSeconds, 2)
    }
    $reportData['resume'] = [ordered]@{ exitCode = $resumeRun.ExitCode }
    $reportData['protected'] = $protectedAfter

    return @{ Steps = $steps; Report = $reportData }
}
