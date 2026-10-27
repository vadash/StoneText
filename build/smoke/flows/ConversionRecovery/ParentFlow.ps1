<#
.SYNOPSIS
    The ConversionRecovery parent flow: kill a mid-synthesis run, damage its work tree, then
    observe the resume, the blocked cleanup, the export, the discard, and a fresh import.
#>

<#
.SYNOPSIS
    Runs the ConversionRecovery parent flow and returns @{ Steps; Report }.

.PARAMETER smoke
    The scenario parent context.

.PARAMETER fixture
    The hashtable New-ConversionRecoveryFixture returned.
#>
function Invoke-ConversionRecoveryParentFlow {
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
    $null = Wait-UiaCondition -Driver $driver -PollMilliseconds 500 -TimeoutSeconds 90 `
        -Description 'the interrupted run''s in-flight fixture workers to exit' `
        -Probe {
        $stragglerSeen.pids = @(Get-WorkerPythonPids -AppDir $appDir)
        return ($stragglerSeen.pids.Count -eq 0)
    } -StateOf {
        param($value)
        "worker pids: $(@($stragglerSeen.pids) -join ', ')"
    }
    $stragglerWatch.Stop()

    # ---- Parent damage: choose the intact/damaged/missing sets the resume must tell apart. ----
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
                IntactChunkIds  = ($intact -join ',')
                DamagedChunkIds = ($damaged -join ',')
                MissingChunkIds = ($missingIds -join ',')
                ProtectedPaths  = $protectedList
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
            step           = 'straggler-workers'
            pidsAfterKill  = @($stragglersAfterKill)
            settledSeconds = [math]::Round($stragglerWatch.Elapsed.TotalSeconds, 2)
        })
    Add-EvidenceStep -Steps $steps -Step @{ step = 'worker-start'; ok = [bool]$startJob.ok; error = $startJob.error; steps = $startJob.steps }
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step            = 'damage'
            conversionId    = [string]$snapshot.conversion_id
            workTreeName    = [string]$trees[0].Name
            totalChunks     = $snapshotIds.Count
            committedAtKill = $committedIds.Count
            damagedIds      = $damaged
            missingIds      = $missingIds
        })
    Add-EvidenceStep -Steps $steps -Step @{ step = 'worker-recover'; ok = [bool]$recoverJob.ok; error = $recoverJob.error; steps = $recoverJob.steps }
    Add-EvidenceStep -Steps $steps -Step @{ step = 'app-exit'; exitCode = $exitCode }
    Add-EvidenceStep -Steps $steps -Step @{ step = 'protected-after'; paths = $protectedAfter }
    Add-EvidenceStep -Steps $steps -Step @{ step = 'orphan-workers'; pids = @($orphanPids) }
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step                 = 'catalog-staging'
            fixtureWorkerPresent = $fixtureWorkerPresent
            modeFilePresent      = $modeFilePresent
            synthModeFilePresent = $synthModeFilePresent
            mode                 = (Get-Content $modeFile -Raw).Trim()
            synthModeFile        = (Get-Content $fixture.SynthModeFile -Raw).Trim()
            synthDelayMs         = (Get-Content $fixture.SynthDelayFile -Raw).Trim()
        })
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step                 = 'work-tree'
            abandonedTreePresent = Test-Path -LiteralPath $workRoot
            remainingWorkTrees   = @($remainingTrees | ForEach-Object { [string]$_.Name })
        })

    $reportData = [ordered]@{
        book             = $fixture.Book
        appPath          = $appDir
        release          = [ordered]@{
            stoneTextDllLastWriteUtc = (Get-Item (Join-Path $smoke.PublishDir 'StoneText.dll')).LastWriteTimeUtc.ToString('o')
        }
        catalog          = [ordered]@{
            mechanism            = 'deterministic fixture worker staged over workers/edge/worker.py in this scenario''s app copy; the live Edge service and a real service catalog were NOT exercised'
            fixtureWorker        = 'tests/fixtures/workers/edge_fixture_worker.py'
            modeControl          = 'workers/edge/smoke-mode.txt (mixed) read per one-shot worker spawn; synthesize mode and delay from workers/edge/smoke-synth-mode.txt and smoke-synth-delay-ms.txt'
            fixtureWorkerPresent = $fixtureWorkerPresent
            modeFilePresent      = $modeFilePresent
            sourceRevision       = 'fixture-edge-tts 1.0'
        }
        conversion       = [ordered]@{
            conversionId        = [string]$snapshot.conversion_id
            workTree            = [string]$trees[0].Name
            totalChunks         = $snapshotIds.Count
            committedAtKill     = $committedIds.Count
            damaged             = $damaged
            intact              = $intact
            missing             = $missingIds
            killedExitCode      = $killedExit
            stragglerWorkerPids = @($stragglersAfterKill)
        }
        resume           = [ordered]@{ exitCode = $exitCode }
        protected        = $protectedAfter
        orphanWorkerPids = @($orphanPids)
        isolation        = [ordered]@{
            ghostDesktop = $smoke.DesktopName
            mechanism    = 'both applications and every UIA driver start on the scenario''s per-run win32 desktop (CreateProcessW lpDesktop), so user focus, input, and alt-tab cannot reach the run and the run cannot steal focus'
            screenshots  = 'captured by the driver from inside the ghost desktop; a headless desktop can yield black frames, so the JSON steps are the evidence of record'
        }
    }

    return @{ Steps = $steps; Report = $reportData }
}
