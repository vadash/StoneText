<#
.SYNOPSIS
    Verdict for the conversion resume and discard desktop-smoke scenario.
#>

# ConversionRecovery: one real book is imported, analysed, and cast; its conversion is killed
# mid-synthesis, its committed audio is deliberately damaged, and the relaunched application
# offers it. A file inside the analysis area is then held open, so the resume completes
# synthesis, export, and finalization but cannot delete that area: the run settles in the
# cleanup-pending state, which is where the blocking behaviour is observable. The verdict
# re-encodes only what a seam cannot see: both workers succeeded, the killed application's lock
# was released, orphaned workers were reclaimed, the offer appeared before any other book and
# named the book, the resumed run settled at cleanup pending with its one failure recorded and
# surfaced on screen, export produced the planned parts, the fixture's synth log names exactly
# the damaged plus missing chunks, the pending state kept the work tree and the offer and blocked
# a new book, the discard then removed only the work tree, the protected DATA-root files
# survived, and a brand-new import worked afterwards. Metadata copy identity, the finalized
# record's content, the resumed chunks' own bytes, and the exported parts' codec name, channel
# count, and sample rate belong to the workflow and output seams
# (FinalizationWorkflowTests, FinalizationRecoveryTests, ConversionRecoveryTests,
# OutputPolicyTests, OpusPartEncoderTests) and are not restated here.
function Invoke-ConversionRecoveryVerdict {
    param($Evidence, $Failed)
    $steps = $Evidence.steps
    $startWorker = Get-VerdictStep -Steps $steps -Name 'worker-start'
    $recoverWorker = Get-VerdictStep -Steps $steps -Name 'worker-recover'
    $startSteps = if ($null -ne $startWorker) { $startWorker.steps } else { $null }
    $recoverSteps = if ($null -ne $recoverWorker) { $recoverWorker.steps } else { $null }

    $killedExit = Get-VerdictStep -Steps $steps -Name 'killed-app-exit'
    $exit = Get-VerdictStep -Steps $steps -Name 'app-exit'
    $damage = Get-VerdictStep -Steps $steps -Name 'damage'
    $orphans = Get-VerdictStep -Steps $steps -Name 'orphan-workers'
    $staging = Get-VerdictStep -Steps $steps -Name 'catalog-staging'
    $protected = Get-VerdictStep -Steps $steps -Name 'protected-after'
    $workTree = Get-VerdictStep -Steps $steps -Name 'work-tree'

    $workerGone = Get-VerdictStep -Steps $startSteps -Name 'analysis-worker-gone'
    $castReady = Get-VerdictStep -Steps $startSteps -Name 'cast-ready'
    $mid = Get-VerdictStep -Steps $startSteps -Name 'mid-synthesis'
    $kill = Get-VerdictStep -Steps $startSteps -Name 'kill'

    $offer = Get-VerdictStep -Steps $recoverSteps -Name 'offer-shown'
    $complete = Get-VerdictStep -Steps $recoverSteps -Name 'resume-complete'
    $export = Get-VerdictStep -Steps $recoverSteps -Name 'export'
    $log = Get-VerdictStep -Steps $recoverSteps -Name 'synth-log'
    $discard = Get-VerdictStep -Steps $recoverSteps -Name 'discard'
    $blocked = Get-VerdictStep -Steps $recoverSteps -Name 'cleanup-blocked'
    $postImport = Get-VerdictStep -Steps $recoverSteps -Name 'post-import'

    # ---- Both workers and both application exits. ----
    Add-VerdictFailure -Failed $Failed -Name 'worker-start.ok' `
        -Condition ($null -ne $startWorker -and [bool]$startWorker.ok)
    Add-VerdictFailure -Failed $Failed -Name 'worker-recover.ok' `
        -Condition ($null -ne $recoverWorker -and [bool]$recoverWorker.ok)
    Add-VerdictFailure -Failed $Failed -Name 'app-exit.exitCode' `
        -Condition ($null -ne $exit -and $null -ne $exit.exitCode -and [int]$exit.exitCode -eq 0)
    Add-VerdictFailure -Failed $Failed -Name 'killed-app-exit.killed' `
        -Condition ($null -ne $killedExit -and [bool]$killedExit.killed)
    Add-VerdictFailure -Failed $Failed -Name 'catalog-staging.fixtureWorkerPresent' `
        -Condition ($null -ne $staging -and [bool]$staging.fixtureWorkerPresent)
    Add-VerdictFailure -Failed $Failed -Name 'catalog-staging.modeFilePresent' `
        -Condition ($null -ne $staging -and [bool]$staging.modeFilePresent)

    # ---- The interrupted run was a real conversion: analysis finished, the cast was ready,
    # ---- and the kill landed after at least two chunks committed while synthesizing.
    Add-VerdictFailure -Failed $Failed -Name 'analysis-worker-gone.workerGone' `
        -Condition ($null -ne $workerGone -and [bool]$workerGone.workerGone)
    Add-VerdictFailure -Failed $Failed -Name 'cast-ready.readinessText' `
        -Condition ($null -ne $castReady -and [string]$castReady.readinessText -eq 'The cast is ready.')
    Add-VerdictFailure -Failed $Failed -Name 'mid-synthesis.committedCount' `
        -Condition ($null -ne $mid -and [int]$mid.committedCount -ge 2)
    Add-VerdictFailure -Failed $Failed -Name 'mid-synthesis.statusText' `
        -Condition ($null -ne $mid -and ([string]$mid.statusText) -like 'Synthesizing speech:*')
    Add-VerdictFailure -Failed $Failed -Name 'kill.killed' `
        -Condition ($null -ne $kill -and [bool]$kill.killed)

    # ---- The launch offer names the frozen book and blocks any other book. ----
    Add-VerdictFailure -Failed $Failed -Name 'offer-shown.notice' `
        -Condition ($null -ne $offer -and -not [string]::IsNullOrWhiteSpace([string]$offer.notice))
    Add-VerdictFailure -Failed $Failed -Name 'offer-shown.noticeNamesBook' `
        -Condition ($null -ne $offer -and [bool]$offer.noticeNamesBook)
    Add-VerdictFailure -Failed $Failed -Name 'offer-shown.importEnabled' `
        -Condition ($null -ne $offer -and -not [bool]$offer.importEnabled)
    Add-VerdictFailure -Failed $Failed -Name 'offer-shown.resumeButtonPresent' `
        -Condition ($null -ne $offer -and [bool]$offer.resumeButtonPresent)
    Add-VerdictFailure -Failed $Failed -Name 'offer-shown.discardButtonPresent' `
        -Condition ($null -ne $offer -and [bool]$offer.discardButtonPresent)

    # ---- Resume completed the whole snapshot, exported the book, and recorded no failure. ----
    Add-VerdictFailure -Failed $Failed -Name 'resume-complete.statusText' `
        -Condition ($null -ne $complete -and ([string]$complete.statusText) -like 'Cleanup pending:*')
    Add-VerdictFailure -Failed $Failed -Name 'resume-complete.allCommitted' `
        -Condition ($null -ne $complete -and [int]$complete.recoveryChunkCount -gt 0 -and
        [int]$complete.recoveryChunkCount -eq [int]$complete.snapshotChunkCount -and
        ($null -eq $damage -or [int]$complete.recoveryChunkCount -eq [int]$damage.totalChunks))
    # Every chunk committed; the only recorded failure is the blocked cleanup, naming its stage
    # and the file it could not delete. A synthesis or export failure would name a different stage.
    Add-VerdictFailure -Failed $Failed -Name 'resume-complete.failureStage' `
        -Condition ($null -ne $complete -and [string]$complete.failureStage -eq 'cleanup')
    Add-VerdictFailure -Failed $Failed -Name 'resume-complete.failureReason' `
        -Condition ($null -ne $complete -and ([string]$complete.failureReason) -match 'cleanup-lock')
    # The blocked delete surfaced as one visible failure naming the reason, never silently.
    Add-VerdictFailure -Failed $Failed -Name 'resume-complete.cleanupDialogSeen' `
        -Condition ($null -ne $complete -and [bool]$complete.cleanupDialogSeen -and
        @($complete.cleanupDialogLines).Count -gt 0 -and
        ((@($complete.cleanupDialogLines) -join ' ') -match 'Cleanup failed'))

    # ---- Export produced the planned parts through the bundled FFmpeg: each part probes cleanly
    # ---- into the Ogg container with a positive duration, the numeric player title, a
    # ---- consecutive track number, and no inherited source metadata, and the unfinished
    # ---- conversion retained every native chunk. The parts' codec name, channel count, and
    # ---- sample rate are the output seam's contract (OutputPolicyTests, OpusPartEncoderTests),
    # ---- not restated here.
    $partList = if ($null -ne $export) { @($export.parts) } else { @() }
    Add-VerdictFailure -Failed $Failed -Name 'export.statusText' `
        -Condition ($null -ne $export -and ([string]$export.statusText) -like 'Cleanup pending:*')
    Add-VerdictFailure -Failed $Failed -Name 'export.ffprobePresent' `
        -Condition ($null -ne $export -and [bool]$export.ffprobePresent)
    Add-VerdictFailure -Failed $Failed -Name 'export.bookFolderPresent' `
        -Condition ($null -ne $export -and [bool]$export.bookFolderPresent)
    Add-VerdictFailure -Failed $Failed -Name 'export.partCount' `
        -Condition ($null -ne $export -and $partList.Count -ge 1 -and
        $partList.Count -eq [int]$export.recoveryPartCount -and
        @($export.partFileNames).Count -eq $partList.Count)
    for ($index = 0; $index -lt $partList.Count; $index++) {
        $part = $partList[$index]
        $stem = [System.IO.Path]::GetFileNameWithoutExtension([string]$part.fileName)
        $tagNames = @($part.tagNames | ForEach-Object { [string]$_ })
        Add-VerdictFailure -Failed $Failed -Name ('export.part.' + [string]$part.fileName) -Condition (
            [bool]$part.probeOk -and
            [string]$part.container -match 'ogg' -and
            [double]$part.durationSeconds -gt 0 -and
            [string]$part.title -eq $stem -and
            [string]$part.track -eq ([string]($index + 1)) -and
            @($tagNames | Where-Object { @('encoder', 'title', 'track') -notcontains $_ }).Count -eq 0)
    }
    Add-VerdictFailure -Failed $Failed -Name 'export.nativeChunkCount' `
        -Condition ($null -ne $export -and [int]$export.nativeChunkCount -eq [int]$export.snapshotChunkCount)
    Add-VerdictFailure -Failed $Failed -Name 'export.tempFiles' `
        -Condition ($null -ne $export -and @($export.tempFiles).Count -eq 0)

    # ---- Finalization's own record, both metadata copies, their byte identity, and the resumed
    # ---- chunks' bytes belong to the workflow seam (FinalizationWorkflowTests,
    # ---- FinalizationRecoveryTests, ConversionRecoveryTests) and are not restated here. What
    # ---- only a live run shows is that the export path completed with real parts, above, and
    # ---- that the pending state kept its work tree, below.

    # ---- Only the missing and damaged chunks were synthesized again. ----
    $logLines = if ($null -ne $log) { @($log.lines | ForEach-Object { [string]$_ }) } else { @() }
    $expected = if ($null -ne $log) { @($log.expectedIds | ForEach-Object { [string]$_ }) } else { @() }
    $expectedFromDamage = if ($null -ne $damage) {
        @(@($damage.damagedIds) + @($damage.missingIds) | ForEach-Object { [string]$_ } | Sort-Object -Unique)
    } else { @() }
    Add-VerdictFailure -Failed $Failed -Name 'synth-log.exact' `
        -Condition ($logLines.Count -gt 0 -and
        (@($logLines | Sort-Object -Unique) -join ',') -eq (@($expected | Sort-Object -Unique) -join ','))
    Add-VerdictFailure -Failed $Failed -Name 'synth-log.matchesDamage' `
        -Condition ($null -ne $damage -and
        (@($expected | Sort-Object -Unique) -join ',') -eq (@($expectedFromDamage | Sort-Object -Unique) -join ','))
    Add-VerdictFailure -Failed $Failed -Name 'synth-log.noIntact' `
        -Condition (@($logLines | Where-Object { @($log.intactIds) -contains $_ }).Count -eq 0)

    # ---- The cleanup-pending state keeps everything it must: the audio, both copies, the work
    # ---- tree, the offer, and the refusal of another book.
    Add-VerdictFailure -Failed $Failed -Name 'cleanup-blocked.workTreePresent' `
        -Condition ($null -ne $blocked -and [bool]$blocked.workTreePresent)
    Add-VerdictFailure -Failed $Failed -Name 'cleanup-blocked.noticePresent' `
        -Condition ($null -ne $blocked -and [bool]$blocked.noticePresent)
    Add-VerdictFailure -Failed $Failed -Name 'cleanup-blocked.noticeNamesRemedy' `
        -Condition ($null -ne $blocked -and
        (([string]$blocked.noticeText) -match '(?i)cleanup') -and
        (([string]$blocked.noticeText) -match '(?i)resume|discard'))
    Add-VerdictFailure -Failed $Failed -Name 'cleanup-blocked.importEnabled' `
        -Condition ($null -ne $blocked -and -not [bool]$blocked.importEnabled)
    Add-VerdictFailure -Failed $Failed -Name 'cleanup-blocked.resumePresent' `
        -Condition ($null -ne $blocked -and [bool]$blocked.resumePresent)
    Add-VerdictFailure -Failed $Failed -Name 'cleanup-blocked.discardPresent' `
        -Condition ($null -ne $blocked -and [bool]$blocked.discardPresent)

    # ---- Discard deleted exactly the abandoned work tree and nothing else. ----
    Add-VerdictFailure -Failed $Failed -Name 'discard.workTreeGone' `
        -Condition ($null -ne $discard -and [bool]$discard.workTreeGone)
    Add-VerdictFailure -Failed $Failed -Name 'discard.noticeGone' `
        -Condition ($null -ne $discard -and [bool]$discard.noticeGone)
    Add-VerdictFailure -Failed $Failed -Name 'discard.importEnabled' `
        -Condition ($null -ne $discard -and [bool]$discard.importEnabled)
    Add-VerdictFailure -Failed $Failed -Name 'discard.workTreeName' `
        -Condition ($null -ne $discard -and $null -ne $damage -and
        [string]$discard.workTreeName -eq [string]$damage.workTreeName)
    Add-VerdictFailure -Failed $Failed -Name 'discard.remainingWorkTrees' `
        -Condition ($null -ne $discard -and @($discard.remainingWorkTrees).Count -eq 0)
    $discardProtected = if ($null -ne $discard) { @($discard.protectedPaths) } else { @() }
    Add-VerdictFailure -Failed $Failed -Name 'discard.protectedPaths' `
        -Condition ($discardProtected.Count -gt 0)
    foreach ($entry in $discardProtected) {
        Add-VerdictFailure -Failed $Failed -Name ('discard.protected.' + [string]$entry.relative) `
            -Condition ([bool]$entry.exists -and [long]$entry.bytes -gt 0)
    }

    # ---- The DATA root kept its protected files with the exact bytes that were seeded. ----
    $protectedPaths = if ($null -ne $protected) { @($protected.paths) } else { @() }
    Add-VerdictFailure -Failed $Failed -Name 'protected-after.paths' `
        -Condition ($protectedPaths.Count -gt 0)
    foreach ($entry in $protectedPaths) {
        Add-VerdictFailure -Failed $Failed -Name ('protected-after.' + [string]$entry.relative) `
            -Condition ([bool]$entry.exists -and [bool]$entry.matchesSeed)
    }
    Add-VerdictFailure -Failed $Failed -Name 'work-tree.abandonedTreePresent' `
        -Condition ($null -ne $workTree -and -not [bool]$workTree.abandonedTreePresent)
    Add-VerdictFailure -Failed $Failed -Name 'work-tree.remainingWorkTrees' `
        -Condition ($null -ne $workTree -and @($workTree.remainingWorkTrees).Count -eq 0)

    # ---- The source book survived the discard: a new import renders chapter rows. ----
    Add-VerdictFailure -Failed $Failed -Name 'post-import.rows' `
        -Condition ($null -ne $postImport -and [int]$postImport.rows -ge 1)
    Add-VerdictFailure -Failed $Failed -Name 'post-import.freshWorkTree' `
        -Condition ($null -ne $postImport -and @($postImport.workTrees).Count -ge 1 -and
        ($null -eq $damage -or @($postImport.workTrees) -notcontains [string]$damage.workTreeName))

    Add-VerdictFailure -Failed $Failed -Name 'orphan-workers.pids' `
        -Condition ($null -ne $orphans -and $null -ne $orphans.pids -and @($orphans.pids).Count -eq 0)
}
