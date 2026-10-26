<#
.SYNOPSIS
    Verdict for the conversion resume and discard desktop-smoke scenario.
#>

# ConversionRecovery: one real book is imported, analysed, and cast; its conversion is killed
# mid-synthesis, its committed audio is deliberately damaged, and the relaunched application
# offers it. A file inside the analysis area is then held open, so the resume completes
# synthesis, export, and finalization but cannot delete that area: the run settles in the
# cleanup-pending state, which is where the blocking behaviour is observable. The verdict
# re-encodes every criterion from the raw observations: both workers succeeded, the offer
# appeared before any other book, intact audio was reused, damaged audio was regenerated,
# unrecorded and temporary files were swept, the fixture's synth log names exactly the damaged
# plus missing chunks, finalization wrote both metadata copies byte-identically and recorded
# finalize-complete with cleanup pending, the pending state kept the work tree and the offer and
# blocked a new book, the discard then removed only the work tree, the protected DATA-root files
# survived, and a brand-new import worked afterwards.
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
    $finalization = Get-VerdictStep -Steps $recoverSteps -Name 'finalization'
    $files = Get-VerdictStep -Steps $recoverSteps -Name 'resume-files'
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

    # ---- Export produced the planned parts through the bundled FFmpeg: Ogg Opus, mono,
    # ---- numeric player title, consecutive track numbers, no inherited source metadata, and
    # ---- the unfinished conversion retained every native chunk.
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
            [string]$part.codec -eq 'opus' -and
            [string]$part.container -match 'ogg' -and
            [int]$part.channels -eq 1 -and
            [int]$part.sampleRate -eq 48000 -and
            [double]$part.durationSeconds -gt 0 -and
            [string]$part.title -eq $stem -and
            [string]$part.track -eq ([string]($index + 1)) -and
            @($tagNames | Where-Object { @('encoder', 'title', 'track') -notcontains $_ }).Count -eq 0)
    }
    Add-VerdictFailure -Failed $Failed -Name 'export.nativeChunkCount' `
        -Condition ($null -ne $export -and [int]$export.nativeChunkCount -eq [int]$export.snapshotChunkCount)
    Add-VerdictFailure -Failed $Failed -Name 'export.tempFiles' `
        -Condition ($null -ne $export -and @($export.tempFiles).Count -eq 0)

    # ---- Finalization committed two byte-identical metadata copies, recorded a genuine
    # ---- finalize-complete and cleanup-pending state, and kept every native chunk.
    Add-VerdictFailure -Failed $Failed -Name 'finalization.statusText' `
        -Condition ($null -ne $finalization -and ([string]$finalization.statusText) -like 'Cleanup pending:*')
    Add-VerdictFailure -Failed $Failed -Name 'finalization.innerExists' `
        -Condition ($null -ne $finalization -and [bool]$finalization.innerExists)
    Add-VerdictFailure -Failed $Failed -Name 'finalization.parentExists' `
        -Condition ($null -ne $finalization -and [bool]$finalization.parentExists)
    Add-VerdictFailure -Failed $Failed -Name 'finalization.identical' `
        -Condition ($null -ne $finalization -and [bool]$finalization.identical)
    Add-VerdictFailure -Failed $Failed -Name 'finalization.innerBytes' `
        -Condition ($null -ne $finalization -and [long]$finalization.innerBytes -gt 0)
    Add-VerdictFailure -Failed $Failed -Name 'finalization.parentBytes' `
        -Condition ($null -ne $finalization -and [long]$finalization.parentBytes -gt 0)
    Add-VerdictFailure -Failed $Failed -Name 'finalization.metadataParsed' `
        -Condition ($null -ne $finalization -and [bool]$finalization.metadataParsed)
    Add-VerdictFailure -Failed $Failed -Name 'finalization.schemaVersion' `
        -Condition ($null -ne $finalization -and [int]$finalization.schemaVersion -eq 1)
    Add-VerdictFailure -Failed $Failed -Name 'finalization.conversionIdMatches' `
        -Condition ($null -ne $finalization -and [bool]$finalization.conversionIdMatches)
    Add-VerdictFailure -Failed $Failed -Name 'finalization.partCountMatches' `
        -Condition ($null -ne $finalization -and [bool]$finalization.partCountMatches)
    Add-VerdictFailure -Failed $Failed -Name 'finalization.metadataPartCount' `
        -Condition ($null -ne $finalization -and
            [int]$finalization.metadataPartCount -eq [int]$finalization.recoveryPartCount -and
            [int]$finalization.metadataPartCount -ge 1)
    Add-VerdictFailure -Failed $Failed -Name 'finalization.chapterCount' `
        -Condition ($null -ne $finalization -and [int]$finalization.chapterCount -gt 0)
    Add-VerdictFailure -Failed $Failed -Name 'finalization.characterCount' `
        -Condition ($null -ne $finalization -and [int]$finalization.characterCount -gt 0)
    Add-VerdictFailure -Failed $Failed -Name 'finalization.assignmentCount' `
        -Condition ($null -ne $finalization -and [int]$finalization.assignmentCount -gt 0)
    Add-VerdictFailure -Failed $Failed -Name 'finalization.containsAbsolutePath' `
        -Condition ($null -ne $finalization -and -not [bool]$finalization.containsAbsolutePath)
    Add-VerdictFailure -Failed $Failed -Name 'finalization.containsNativeReference' `
        -Condition ($null -ne $finalization -and -not [bool]$finalization.containsNativeReference)
    Add-VerdictFailure -Failed $Failed -Name 'finalization.recoveryPhase' `
        -Condition ($null -ne $finalization -and [string]$finalization.recoveryPhase -eq 'finalize')
    Add-VerdictFailure -Failed $Failed -Name 'finalization.finalizeComplete' `
        -Condition ($null -ne $finalization -and [bool]$finalization.finalizeComplete)
    Add-VerdictFailure -Failed $Failed -Name 'finalization.cleanupPending' `
        -Condition ($null -ne $finalization -and [bool]$finalization.cleanupPending)
    Add-VerdictFailure -Failed $Failed -Name 'finalization.audioCopyCommitted' `
        -Condition ($null -ne $finalization -and [bool]$finalization.audioCopyCommitted)
    Add-VerdictFailure -Failed $Failed -Name 'finalization.parentCopyCommitted' `
        -Condition ($null -ne $finalization -and [bool]$finalization.parentCopyCommitted)
    Add-VerdictFailure -Failed $Failed -Name 'finalization.nativeChunkCount' `
        -Condition ($null -ne $finalization -and $null -ne $export -and
            [int]$finalization.nativeChunkCount -eq [int]$export.snapshotChunkCount)

    # ---- Intact audio was reused byte for byte and left untouched on disk. ----
    $intactEntries = if ($null -ne $files) { @($files.intact) } else { @() }
    Add-VerdictFailure -Failed $Failed -Name 'resume-files.intactCount' `
        -Condition ($intactEntries.Count -gt 0 -and
            ($null -eq $damage -or $intactEntries.Count -eq @($damage.intactIds).Count))
    foreach ($entry in $intactEntries) {
        $name = 'resume-files.intact.' + [string]$entry.id
        Add-VerdictFailure -Failed $Failed -Name $name -Condition (
            -not [string]::IsNullOrEmpty([string]$entry.afterSha256) -and
            [string]$entry.beforeSha256 -eq [string]$entry.afterSha256 -and
            [string]$entry.beforeMtimeUtc -eq [string]$entry.afterMtimeUtc)
    }

    # ---- Damaged audio was regenerated: valid non-empty audio with new bytes and a new stamp. ----
    $damagedEntries = if ($null -ne $files) { @($files.damaged) } else { @() }
    Add-VerdictFailure -Failed $Failed -Name 'resume-files.damagedCount' `
        -Condition ($damagedEntries.Count -eq 2)
    foreach ($entry in $damagedEntries) {
        $name = 'resume-files.damaged.' + [string]$entry.id
        Add-VerdictFailure -Failed $Failed -Name $name -Condition (
            [bool]$entry.afterExists -and
            [long]$entry.afterBytes -gt 0 -and
            -not [string]::IsNullOrEmpty([string]$entry.afterSha256) -and
            [string]$entry.afterSha256 -ne [string]$entry.beforeSha256 -and
            -not [string]::IsNullOrEmpty([string]$entry.afterMtimeUtc))
    }

    # ---- Every planted unrecorded file and temporary file was swept. ----
    $extraEntries = if ($null -ne $files) { @($files.extras) } else { @() }
    Add-VerdictFailure -Failed $Failed -Name 'resume-files.extrasCount' `
        -Condition ($null -ne $damage -and $extraEntries.Count -gt 0 -and
            $extraEntries.Count -eq @($damage.extraFiles).Count)
    foreach ($entry in $extraEntries) {
        Add-VerdictFailure -Failed $Failed -Name ('resume-files.extras.' + [string]$entry.relative) `
            -Condition (-not [bool]$entry.exists)
    }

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
        -Condition ($damage -ne $null -and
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
