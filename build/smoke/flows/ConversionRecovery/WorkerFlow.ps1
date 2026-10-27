<#
.SYNOPSIS
    The ConversionRecovery worker flow: phase 'start' drives an ordinary import into an
    interrupted conversion; every other phase drives the launch offer, Resume, the blocked
    cleanup, the export, the discard, and a new import.
#>

<#
.SYNOPSIS
    Runs the ConversionRecovery worker flow, adding its evidence steps to $worker.Steps.

.PARAMETER worker
    The worker context: Name, Job, Driver, Steps, Repo, SmokeTemp.
#>
function Invoke-ConversionRecoveryWorkerFlow {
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
            exists   = $true
            bytes    = [long]$item.Length
            sha256   = Get-BuildSha256 $Path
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
            if ($roleLast.ids.Count -ge 3) { return , $roleLast.ids }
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
                step    = 'synth-controls'
                mode    = (Get-Content (Join-Path $edgeWorkerDir 'smoke-synth-mode.txt') -Raw).Trim()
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
                step           = 'mid-synthesis'
                statusText     = [string]$mid.statusText
                committedCount = [int]$mid.committedCount
                committedIds   = @($mid.committedIds)
            })

        # Kill the whole application process: the interruption the offer recovers from.
        [System.Diagnostics.Process]::GetProcessById([int]$job.ProcessId).Kill()
        Add-EvidenceStep -Steps $steps -Step ([ordered]@{
                step           = 'kill'
                killed         = $true
                committedCount = [int]$mid.committedCount
                committedIds   = @($mid.committedIds)
                statusText     = [string]$mid.statusText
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
            step                 = 'offer-shown'
            notice               = $noticeText
            noticeNamesBook      = $noticeText.Contains($job.BookStem + '.epub')
            importEnabled        = (Test-IsEnabled $mainHwnd 'ImportButton')
            resumeButtonPresent  = $resumePresent
            discardButtonPresent = $discardPresent
            workTreeName         = $workTreeName
            workTreeCount        = $treesBeforeResume.Count
        })
    Save-UiaScreenshot -Driver $worker.Driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'recovery-offer'

    # Initial chunk sets: which chunks must be regenerated and which must be reused. The
    # fixture's synth log, below, is what proves the resume asked for exactly the first set.
    $intactIds = @(@([string]$job.IntactChunkIds) -split ',' | Where-Object { $_ })
    $damagedIds = @(@([string]$job.DamagedChunkIds) -split ',' | Where-Object { $_ })
    $missingIds = @(@([string]$job.MissingChunkIds) -split ',' | Where-Object { $_ })
    $nativeDir = Join-Path $treesBeforeResume[0].FullName 'native'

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
            step               = 'resume-complete'
            statusText         = [string]$complete
            recoveryChunkCount = $committedAfter.Count
            snapshotChunkCount = $snapshotIds.Count
            failureStage       = if ($null -ne $recovery.failure) { [string]$recovery.failure.stage } else { '' }
            failureReason      = if ($null -ne $recovery.failure) { [string]$recovery.failure.reason } else { '' }
            partCount          = @($recovery.parts).Count
            cleanupDialogSeen  = [bool]$cleanupDialog.seen
            cleanupDialogLines = @($cleanupDialog.lines)
        })

    # The pending state must keep blocking: the work tree is still there, the offer still
    # stands, and no other book can start.
    $pendingTreePresent = Test-Path -LiteralPath $treesBeforeResume[0].FullName
    $pendingNotice = Find-ElementById $mainHwnd 'ConversionRecoveryNotice'
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step            = 'cleanup-blocked'
            workTreePresent = [bool]$pendingTreePresent
            noticePresent   = ($null -ne $pendingNotice)
            noticeText      = if ($null -ne $pendingNotice) { [string]$pendingNotice.Current.Name } else { '' }
            importEnabled   = (Test-IsEnabled $mainHwnd 'ImportButton')
            resumePresent   = ($null -ne (Find-ElementById $mainHwnd 'ResumeConversionButton'))
            discardPresent  = ($null -ne (Find-ElementById $mainHwnd 'DiscardConversionButton'))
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
            step               = 'export'
            statusText         = [string]$complete
            bookFolder         = $bookFolder
            bookFolderPresent  = (Test-Path -LiteralPath $bookFolder)
            ffprobePath        = $ffprobePath
            ffprobePresent     = $ffprobePresent
            partFileNames      = @($partFiles | ForEach-Object { [string]$_.Name })
            parts              = @($probedParts)
            recoveryPartCount  = @($recovery.parts).Count
            nativeChunkCount   = @(Get-ChildItem -LiteralPath $nativeDir -File -Filter '*.mp3' -ErrorAction SilentlyContinue).Count
            snapshotChunkCount = $snapshotIds.Count
            tempFiles          = @($tempLeftovers | ForEach-Object { [string]$_.Name })
        })

    # ---- Finalization's own artifacts — both metadata copies, their byte identity, the
    # ---- parsed record, and the retained native chunks — are proven at the finalization and
    # ---- recovery seams (FinalizationWorkflowTests, FinalizationRecoveryTests,
    # ---- ConversionRecoveryTests). Only the export path and the work tree this live run
    # ---- leaves behind are observed here.
    Save-UiaScreenshot -Driver $worker.Driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'recovery-resumed'

    # The fixture's synth log names exactly the chunks the resume asked it to speak.
    $logPath = Join-Path $edgeWorkerDir 'smoke-synth-log.txt'
    $logLines = @()
    if (Test-Path -LiteralPath $logPath) {
        $logLines = @(Get-Content -LiteralPath $logPath | Where-Object { $_.Trim().Length -gt 0 } | ForEach-Object { $_.Trim() })
    }
    $expectedIds = @(@($damagedIds) + @($missingIds) | Sort-Object -Unique)
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step        = 'synth-log'
            lines       = @($logLines)
            expectedIds = $expectedIds
            intactIds   = $intactIds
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
                noticeGone    = $discardObserved.noticeGone
                workTreeGone  = $discardObserved.workTreeGone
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
            step               = 'discard'
            workTreeGone       = [bool]$discarded.workTreeGone
            noticeGone         = [bool]$discarded.noticeGone
            importEnabled      = [bool]$discarded.importEnabled
            workTreeName       = $workTreeName
            protectedPaths     = $protectedAfter
            remainingWorkTrees = @($treesAfterDiscard | ForEach-Object { [string]$_.Name })
        })
    Save-UiaScreenshot -Driver $worker.Driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'recovery-discarded'

    # The source EPUB survived: a brand-new book import works after the discard.
    Import-EpubThroughPicker $window $job.BookStem
    $checkBoxCondition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::CheckBox)
    $chapterRowPattern = '^\d+: '
    $seen = @{ count = 0; names = @() }
    $null = Wait-UiaCondition -Driver $worker.Driver -PollMilliseconds 400 -TimeoutSeconds 60 `
        -Description 'at least one chapter row after the new import' `
        -Probe {
        $live = [System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)
        if ($null -eq $live) { return @() }
        $found = @($live.FindAll([System.Windows.Automation.TreeScope]::Descendants, $checkBoxCondition) |
                Where-Object { $_.Current.Name -match $chapterRowPattern })
        $seen.count = $found.Count
        $seen.names = @($found | ForEach-Object { $_.Current.Name })
        if ($found.Count -ge 1) { return , $found }
        return @()
    } -StateOf {
        param($value)
        "chapter row count $($seen.count)"
    } -EachPoll { Assert-NoFailureDialog }
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step      = 'post-import'
            rows      = [int]$seen.count
            names     = @($seen.names)
            workTrees = @(Get-ChildItem -LiteralPath $workParent -Directory -ErrorAction SilentlyContinue | ForEach-Object { [string]$_.Name })
        })
    Save-UiaScreenshot -Driver $worker.Driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'recovery-post-import'

    # Ghost-desktop close: UIA WindowPattern.Close() is lossy there (docs/history.md), so post
    # WM_CLOSE and prove the window gone; the parent's exit code is the proof.
    Close-AppWindow $window
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'window-closed' })
}
