<#
.SYNOPSIS
    The ConversionRecovery worker flow: phase 'start' drives an ordinary import through the v4
    shell into an interrupted conversion; every other phase drives the launch offer, the locked
    shell, Resume, the blocked cleanup, the export, the discard, and a new import.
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
    $driver = $worker.Driver
    $steps = $worker.Steps
    $edgeWorkerDir = Join-Path $job.AppDir 'workers/edge'
    $workParent = Join-Path $job.DataRoot 'work'
    # The v4 screen warms previews in the background, so every worker-lifetime wait names the
    # worker it means: the analysis worker here, and the fixture Edge one-shot workers after the
    # kill in the parent flow. An unnamed wait would see a warm-up worker and report it instead.
    $booknlpMarker = 'workers\booknlp\worker.py'

    function Test-IsEnabled {
        param([IntPtr]$MainHwnd, [string]$Id)
        $element = Find-ElementById $MainHwnd $Id
        if ($null -eq $element) { return $false }
        return [bool]$element.Current.IsEnabled
    }
    # The v4 shell reports every failure as a line on its owning screen, so a dialog is always
    # something the smoke did not anticipate; the conversion failure line is read as evidence.
    function Read-FailureText { param([IntPtr]$MainHwnd) return (Read-ElementName $MainHwnd 'ConversionFailure') }
    function Assert-NoAppDialog {
        $lines = Read-AppDialogLines
        if ($null -ne $lines) { throw ('unexpected failure dialog: ' + ($lines -join ' | ')) }
    }
    function Assert-NoConversionFailure {
        param([IntPtr]$MainHwnd)
        $text = Read-FailureText $MainHwnd
        if (-not [string]::IsNullOrWhiteSpace($text)) {
            throw ('the conversion reported a failure while it should have been running: ' + $text)
        }
    }
    # One Randomize offer, settled on two identical reads, so a mid-refresh sample is never
    # recorded as the press's promise.
    function Wait-RandomizeOffer {
        param([IntPtr]$MainHwnd, [scriptblock]$Predicate)
        $last = @{ state = $null }
        return Wait-UiaCondition -Driver $driver -PollMilliseconds 300 -RequiredReads 2 `
            -Description 'the Randomize offer to settle into the expected state' `
            -StableKey { param($state) $state.countText + '|' + $state.blockedText } `
            -Probe {
            $last.state = Read-RandomizeState $MainHwnd
            if ([bool](& $Predicate $last.state)) { $last.state } else { $null }
        } -StateOf {
            param($value)
            if ($null -eq $last.state) { 'no Randomize offer' } else { "count '$($last.state.countText)' blocked '$($last.state.blockedText)'" }
        } -EachPoll { Assert-NoAppDialog }
    }
    function Get-PromisedCount {
        param([string]$Text)
        if ($Text -match '^Randomize will fill (\d+) roles?\.$') { return [int]$Matches[1] }
        return 0
    }

    $window = Get-MainWindow
    $mainHwnd = [IntPtr]$window.Current.NativeWindowHandle
    # Closed world from the first read: the rail is present on every launch screen, while the
    # start run opens on Book and the recovery run opens on Conversion, so page buttons are
    # asserted by the phase that stands on their page. Failure lines route through
    # ConversionFailure below.
    Assert-SmokeAutomationIds -MainHwnd $mainHwnd -Ids @('RailBook', 'RailReview', 'RailCasting', 'RailConversion')

    if ([string]$job.Phase -eq 'start') {
        # ---- Phase 1: an ordinary book becomes an interrupted conversion through the rail. ----
        Import-EpubThroughPicker $window $job.BookStem
        $bookStatus = Wait-UiaCondition -Driver $driver -PollMilliseconds 200 -TimeoutSeconds 30 `
            -Description 'the imported book to reach the Book rail status' `
            -Probe {
            $text = Read-ElementName $mainHwnd 'RailBookStatus'
            if ($text -match '^\d+ of \d+ chapters included$') { return $text }
            return $null
        } -StateOf { param($value) "book rail status '$($value)'" }

        # Readiness lives on the Casting screen: the rail takes the run there before any analysis.
        $readinessEntry = Invoke-RailEntry $mainHwnd 'RailCasting' 'CastingHeader'
        $readyBefore = Wait-ReadinessText $mainHwnd { param($text) $text -like 'Not ready:*' }
        Add-EvidenceStep -Steps $steps -Step ([ordered]@{
                step = 'readiness-before-analysis'; text = $readyBefore; bookStatus = $bookStatus; rail = $readinessEntry 
            })

        # The analysis command lives on the Book screen.
        $null = Invoke-RailEntry $mainHwnd 'RailBook' 'ImportButton'
        Invoke-AppButton $window 'AnalyzeButton' | Out-Null
        Add-EvidenceStep -Steps $steps -Step (@{ step = 'analyze-clicked' })
        $workers = @(Wait-WorkerPythonAlive -Marker $booknlpMarker)
        Add-EvidenceStep -Steps $steps -Step ([ordered]@{
                step = 'worker-python-running'; marker = $booknlpMarker; workers = @($workers) 
            })

        # The ranked rows live on the Review screen; the rail moves there while the analysis runs.
        $reviewEntry = Invoke-RailEntry $mainHwnd 'RailReview' 'RenameReviewButton'
        $reviewRows = Wait-ReviewRows $mainHwnd { param($all) $all.Count -ge 2 }
        $reviewNames = @($reviewRows | ForEach-Object { if ($_.parsed) { [string]$_.parsed.name } else { '' } })
        Add-EvidenceStep -Steps $steps -Step ([ordered]@{
                step = 'review-rows'; count = $reviewRows.Count; names = $reviewNames
                summaries = @($reviewRows | ForEach-Object { [string]$_.summary }); rail = $reviewEntry 
            })

        # One character role keeps the fixture catalog's three default US+UK voices enough for the
        # cast, and merging is a Review command this run drives with every row selected: merge
        # opens and rename stays closed, because rename needs exactly one selected row.
        foreach ($row in $reviewRows) { Set-ReviewRowSelected $mainHwnd $row.rowId $true }
        [void](Wait-EditButtonState $mainHwnd $false $true)
        Invoke-AppButton $window 'MergeReviewButton'
        Invoke-AppButton $window 'ConfirmMergeButton'
        $mergedRows = Wait-ReviewRows $mainHwnd { param($all) $all.Count -eq 1 }
        $characterName = if ($mergedRows[0].parsed) { [string]$mergedRows[0].parsed.name } else { '' }
        Add-EvidenceStep -Steps $steps -Step ([ordered]@{
                step = 'review-merged'; rowsBefore = $reviewRows.Count; rowsAfter = $mergedRows.Count; mergedName = $characterName 
            })
        $workerGone = [bool](Wait-WorkerPythonGone -Seconds 180 -Marker $booknlpMarker)
        Add-EvidenceStep -Steps $steps -Step ([ordered]@{
                step = 'analysis-worker-gone'; marker = $booknlpMarker; workerGone = $workerGone 
            })

        # The rail: every screen is reached through its own entry, and the screen the tree shows
        # is the screen that is active. The status lines and the lock marks are read on the way.
        $railEntries = @(
            (Invoke-RailEntry $mainHwnd 'RailBook' 'ImportButton'),
            (Invoke-RailEntry $mainHwnd 'RailReview' 'RenameReviewButton'),
            (Invoke-RailEntry $mainHwnd 'RailConversion' 'StartConvertingButton'),
            (Invoke-RailEntry $mainHwnd 'RailCasting' 'CastingHeader')
        )
        Add-EvidenceStep -Steps $steps -Step ([ordered]@{
                step = 'rail'; entries = $railEntries; state = (Read-RailState $mainHwnd) 
            })

        # Fixture catalog (mixed mode serves catalog-ok), proven by the fixture worker's own log.
        $freshLog = Reset-FixtureCatalogLog
        Invoke-ButtonById $mainHwnd 'CastingRefreshButton'
        $freshObserved = Wait-CastingRefreshObserved $mainHwnd -ExpectedMode 'mixed'
        $freshIds = @(Wait-CastingRows $mainHwnd {
                param($ids)
                @($ids | Where-Object { $_ -in 'en-US-AriaNeural', 'en-GB-RyanNeural', 'en-GB-SoniaNeural' }).Count -eq 3 -and
                @($ids | Where-Object { $_ -in 'en-AU-NatashaNeural', 'de-DE-KatjaNeural' }).Count -eq 0
            })
        Add-EvidenceStep -Steps $steps -Step ([ordered]@{
                step = 'catalog-fresh'; uiVoiceIds = $freshIds; refreshRan = [bool]$freshObserved.refreshRan
                catalogOutcome = [string]$freshObserved.outcome; catalogLog = [string]$freshLog
                readiness = (Read-ReadinessText $mainHwnd) 
            })

        # The role list: narrator, unknown speaker, both reserved fallback rows, and the one merged
        # character. Selecting each row retargets the shared picker, whose title proves the row.
        $narratorId = 'CastingRoleRow:narrator'
        $unknownId = 'CastingRoleRow:unknown-speaker'
        $fallbackFemaleId = 'CastingRoleRow:fallback-female'
        $fallbackMaleId = 'CastingRoleRow:fallback-male'
        $fixedRoleIds = @($narratorId, $unknownId, $fallbackFemaleId, $fallbackMaleId)
        $roleLast = @{ ids = @() }
        $roleIds = @(Wait-UiaCondition -Driver $driver -PollMilliseconds 400 `
                -Description 'the four fixed role rows and the merged character row' `
                -Probe {
                $roleLast.ids = Get-RoleRowIds $mainHwnd
                $characters = @($roleLast.ids | Where-Object { $fixedRoleIds -notcontains $_ })
                if (@($fixedRoleIds | Where-Object { $roleLast.ids -notcontains $_ }).Count -eq 0 -and $characters.Count -ge 1) {
                    return , $roleLast.ids
                }
                return @()
            } -StateOf { param($value) "role rows: $(@($roleLast.ids) -join ', ')" })
        $characterIds = @($roleIds | Where-Object { $fixedRoleIds -notcontains $_ })
        if ($characterIds.Count -ne 1) {
            throw "the merged review produced $($characterIds.Count) character role rows; this scenario needs exactly one."
        }
        $characterId = $characterIds[0]
        $pickerTitles = [ordered]@{}
        foreach ($pair in @(
                @($narratorId, 'Narrator'), @($unknownId, 'Unknown speaker'),
                @($fallbackFemaleId, 'Fallback female'), @($fallbackMaleId, 'Fallback male'),
                @($characterId, $characterName))) {
            Select-RoleRow $mainHwnd $pair[0]
            $pickerTitles[$pair[0]] = [string](Wait-PickerTitle $mainHwnd $pair[1])
        }
        Add-EvidenceStep -Steps $steps -Step ([ordered]@{
                step = 'cast-roles'; roleRowIds = $roleIds; characterRoleIds = $characterIds
                characterNames = @($characterName); pickerTitles = $pickerTitles 
            })

        # The three speaking roles take the fixture catalog's default US+UK voices; the reserved
        # fallback rows are what Randomize fills below.
        function Set-RoleVoice {
            param([string]$RoleId, [string]$RoleTitle, [string]$VoiceId, [string]$Gender)
            Select-RoleRow $mainHwnd $RoleId
            [void](Wait-PickerTitle $mainHwnd $RoleTitle)
            Invoke-CastingRowSelect $mainHwnd $VoiceId
            return [string](Wait-RoleAssignment $mainHwnd $RoleId (Get-EdgeAssignmentLabel -VoiceId $VoiceId -Gender $Gender))
        }

        $narratorAssignment = Set-RoleVoice -RoleId $narratorId -RoleTitle 'Narrator' -VoiceId 'en-US-AriaNeural' -Gender 'F'
        Add-EvidenceStep -Steps $steps -Step ([ordered]@{ step = 'narrator-assigned'; roleId = $narratorId; voiceId = 'en-US-AriaNeural'; assignment = $narratorAssignment })
        $unknownAssignment = Set-RoleVoice -RoleId $unknownId -RoleTitle 'Unknown speaker' -VoiceId 'en-GB-RyanNeural' -Gender 'M'
        Add-EvidenceStep -Steps $steps -Step ([ordered]@{ step = 'unknown-assigned'; roleId = $unknownId; voiceId = 'en-GB-RyanNeural'; assignment = $unknownAssignment })
        # The default US+UK set's third fixture voice is the Deprecated Sonia row, which the
        # picker offers but refuses to assign; the character takes the available Australia voice,
        # so the filter widens first. The row itself proves the role is active, because the picker
        # only renders Natasha once the selected role is retargeted and Other accents is on.
        Select-RoleRow $mainHwnd $characterId
        [void](Wait-PickerTitle $mainHwnd $characterName)
        Set-FilterToggle $mainHwnd 'CastingFilterOtherAccents' $true
        Wait-CastingRows $mainHwnd { param($ids) @($ids -contains 'en-AU-NatashaNeural') } | Out-Null
        Invoke-CastingRowSelect $mainHwnd 'en-AU-NatashaNeural'
        $characterAssignment = [string](Wait-RoleAssignment $mainHwnd $characterId (Get-EdgeAssignmentLabel -VoiceId 'en-AU-NatashaNeural' -Gender 'F'))
        Add-EvidenceStep -Steps $steps -Step ([ordered]@{ step = 'character-assigned'; roleId = $characterId; voiceId = 'en-AU-NatashaNeural'; assignment = $characterAssignment })

        # Randomize requires a manual voice on every static role, so both fallback rows take one
        # through the picker like the narrator and the unknown speaker above. The casting flows
        # prove Randomize itself; this run only needs a ready cast before it starts converting.
        foreach ($fallback in @(
                @('CastingRoleRow:fallback-female', 'Fallback female'),
                @('CastingRoleRow:fallback-male', 'Fallback male'))) {
            $fallbackId = $fallback[0]
            Select-RoleRow $mainHwnd $fallbackId
            [void](Wait-PickerTitle $mainHwnd $fallback[1])
            $voiceIds = @(Wait-CastingRows $mainHwnd { param($ids) $ids.Count -ge 1 })
            $chosen = ''
            foreach ($voiceId in $voiceIds) {
                $rowState = Get-CastingRowState $mainHwnd $voiceId
                if ($null -eq $rowState -or -not $rowState.selectEnabled -or $rowState.heldByOther -or $rowState.currentChoice) { continue }
                Invoke-CastingRowSelect $mainHwnd $voiceId
                Wait-UiaSettle -Driver $driver -Milliseconds 300 -Reason "manual voice settle for $fallbackId"
                $chosen = [string]$voiceId
                break
            }
            if ($chosen.Length -eq 0) { throw "no free voice row was selectable for $fallbackId." }
        }
        $fallbackCast = @(Wait-CastingRoleVector $mainHwnd {
                param($roles)
                $fallbacks = @($roles | Where-Object { $_.roleId -like '*fallback*' })
                ($fallbacks.Count -eq 2) -and (@($fallbacks | Where-Object { $_.assignment -eq 'not chosen' }).Count -eq 0)
            })
        Add-EvidenceStep -Steps $steps -Step ([ordered]@{
                step = 'static-voices'
                fallbackAssignments = @($fallbackCast | Where-Object { $_.roleId -like '*fallback*' } | ForEach-Object { [string]$_.assignment })
            })

        $ready = Wait-ReadinessText $mainHwnd { param($text) $text -eq 'The cast is ready.' }
        Add-EvidenceStep -Steps $steps -Step ([ordered]@{ step = 'cast-ready'; readinessText = $ready })

        # Slow synthesis with a 4s delay, so the kill lands mid-synthesis.
        Set-Content -Path (Join-Path $edgeWorkerDir 'smoke-synth-mode.txt') -Value 'synthesize-slow' -Encoding Ascii
        Set-Content -Path (Join-Path $edgeWorkerDir 'smoke-synth-delay-ms.txt') -Value '4000' -Encoding Ascii
        Add-EvidenceStep -Steps $steps -Step ([ordered]@{
                step = 'synth-controls'; mode = (Get-Content (Join-Path $edgeWorkerDir 'smoke-synth-mode.txt') -Raw).Trim()
                delayMs = (Get-Content (Join-Path $edgeWorkerDir 'smoke-synth-delay-ms.txt') -Raw).Trim() 
            })

        # Start is its own screen in the v4 shell: the rail moves there first.
        $conversionEntry = Invoke-RailEntry $mainHwnd 'RailConversion' 'StartConvertingButton'
        Add-EvidenceStep -Steps $steps -Step ([ordered]@{ step = 'conversion-rail'; entry = $conversionEntry })
        Invoke-AppButton $window 'StartConvertingButton'
        $observed = @{ status = ''; committed = 0 }
        $mid = Wait-UiaCondition -Driver $driver -PollMilliseconds 400 -TimeoutSeconds 120 `
            -Description 'three committed chunks with the status line synthesizing' `
            -Probe {
            $trees = @(Get-ConversionTree $workParent)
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
            if ($observed.committed -ge 3 -and $observed.status -like 'Synthesizing speech*') {
                return [ordered]@{ statusText = $observed.status; committedCount = $ids.Count; committedIds = $ids }
            }
            return $null
        } -StateOf { param($value) "committed $($observed.committed) chunk(s), status '$($observed.status)'" } `
            -EachPoll { Assert-NoConversionFailure $mainHwnd }
        Add-EvidenceStep -Steps $steps -Step ([ordered]@{
                step = 'mid-synthesis'; statusText = [string]$mid.statusText
                committedCount = [int]$mid.committedCount; committedIds = @($mid.committedIds) 
            })

        # Kill the whole application process: the interruption the offer recovers from.
        [System.Diagnostics.Process]::GetProcessById([int]$job.ProcessId).Kill()
        Add-EvidenceStep -Steps $steps -Step ([ordered]@{
                step = 'kill'; killed = $true; committedCount = [int]$mid.committedCount
                committedIds = @($mid.committedIds); statusText = [string]$mid.statusText 
            })
        return
    }

    # ---- Phase 2: the launch offer on the Conversion screen, the locked shell, Resume, Discard,
    # ---- and a new book. ----
    $notice = Wait-ElementById $mainHwnd 'ConversionRecoveryNotice' -Seconds 60
    $noticeText = [string]$notice.Current.Name
    $launchRailState = Read-RailState $mainHwnd
    Assert-SmokeAutomationIds -MainHwnd $mainHwnd -Ids @('RailBook', 'RailReview', 'RailCasting', 'RailConversion')

    # The launch proves the Conversion screen through its own marker, the offer's controls, and
    # the lock's one reason line; Book, Review, and Casting stay readable under the lock.
    $conversionEntry = Invoke-RailEntry $mainHwnd 'RailConversion' 'StartConvertingButton'
    $resumePresent = $null -ne (Find-ElementById $mainHwnd 'ResumeConversionButton')
    $discardPresent = $null -ne (Find-ElementById $mainHwnd 'DiscardConversionButton')
    $lockedNotice = Read-ElementName $mainHwnd 'ConversionLockedNotice'
    $bookEntry = Invoke-RailEntry $mainHwnd 'RailBook' 'ImportButton'
    $importEnabledAtLaunch = Test-IsEnabled $mainHwnd 'ImportButton'
    $bookFailure = Read-ImportFailureText $mainHwnd
    $reviewEntry = Invoke-RailEntry $mainHwnd 'RailReview' 'RenameReviewButton'
    # Both reads return an array through the unary comma, so they are assigned directly: an @()
    # around them would wrap the array itself and turn "no rows" into one empty element.
    $lockedReviewRows = Read-ReviewRowState $mainHwnd
    $castingEntry = Invoke-RailEntry $mainHwnd 'RailCasting' 'CastingHeader'
    $lockedRoleIds = Get-RoleRowIds $mainHwnd
    $lockedRoleListPrompt = Read-ElementName $mainHwnd 'CastingRoleListPrompt'
    $lockedReadiness = Read-ReadinessText $mainHwnd
    $returnEntry = Invoke-RailEntry $mainHwnd 'RailConversion' 'StartConvertingButton'
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step = 'recovery-lock'; conversionEntry = $conversionEntry; notice = $noticeText
            resumeButtonPresent = $resumePresent; discardButtonPresent = $discardPresent; lockedNotice = $lockedNotice
            railState = $launchRailState; bookEntry = $bookEntry; importEnabled = $importEnabledAtLaunch
            bookFailure = $bookFailure; reviewEntry = $reviewEntry; reviewRowCount = $lockedReviewRows.Count
            castingEntry = $castingEntry; roleRowIds = $lockedRoleIds; roleListPrompt = $lockedRoleListPrompt
            readinessText = $lockedReadiness; returnEntry = $returnEntry 
        })

    $treesBeforeResume = @(Get-ConversionTree $workParent)
    if ($treesBeforeResume.Count -ne 1) {
        throw "Expected exactly one unfinished conversion work tree at launch; found $($treesBeforeResume.Count): $(@($treesBeforeResume | ForEach-Object Name) -join ', ')."
    }
    $workTreeName = [string]$treesBeforeResume[0].Name
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step = 'offer-shown'; notice = $noticeText; noticeNamesBook = $noticeText.Contains($job.BookStem + '.epub')
            importEnabled = $importEnabledAtLaunch; resumeButtonPresent = $resumePresent
            discardButtonPresent = $discardPresent; workTreeName = $workTreeName; workTreeCount = $treesBeforeResume.Count 
        })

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
    $complete = Wait-UiaCondition -Driver $driver -PollMilliseconds 400 -TimeoutSeconds 300 `
        -Description 'the resumed conversion to report cleanup pending' `
        -Probe {
        $status = Read-ConversionRailStatus $mainHwnd
        if ($status -eq 'Cleanup pending') { return $status }
        return $null
    } -StateOf { param($value) "rail status: '$(Read-ConversionRailStatus $mainHwnd)'" } `
        -EachPoll { Assert-NoAppDialog }
    $failureText = Read-FailureText $mainHwnd
    $lockedNoticePending = Read-ElementName $mainHwnd 'ConversionLockedNotice'
    $recovery = Get-Content -LiteralPath (Join-Path $treesBeforeResume[0].FullName 'recovery.json') -Raw | ConvertFrom-Json
    $snapshot = Get-Content -LiteralPath (Join-Path $treesBeforeResume[0].FullName 'snapshot.json') -Raw | ConvertFrom-Json
    $committedAfter = @($recovery.chunks | Sort-Object chunk_index | ForEach-Object { [string]$_.chunk_id })
    $snapshotIds = @($snapshot.chunks | Sort-Object index | ForEach-Object { [string]$_.chunk_id })
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step = 'resume-complete'; statusText = [string]$complete
            recoveryChunkCount = $committedAfter.Count; snapshotChunkCount = $snapshotIds.Count
            failureStage  = if ($null -ne $recovery.failure) { [string]$recovery.failure.stage } else { '' }
            failureReason = if ($null -ne $recovery.failure) { [string]$recovery.failure.reason } else { '' }
            failureText = $failureText; partCount = @($recovery.parts).Count 
        })

    # The pending state must keep blocking: the work tree is still there, the offer still
    # stands, and the shell still holds the lock and refuses another conversion.
    $pendingTreePresent = Test-Path -LiteralPath $treesBeforeResume[0].FullName
    $pendingNotice = Find-ElementById $mainHwnd 'ConversionRecoveryNotice'
    $startEnabled = Test-IsEnabled $mainHwnd 'StartConvertingButton'
    $pendingRailState = Read-RailState $mainHwnd
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step = 'cleanup-blocked'; workTreePresent = [bool]$pendingTreePresent
            noticePresent  = ($null -ne $pendingNotice)
            noticeText     = if ($null -ne $pendingNotice) { [string]$pendingNotice.Current.Name } else { '' }
            lockedNotice = $lockedNoticePending; startEnabled = $startEnabled; railState = $pendingRailState
            resumePresent  = ($null -ne (Find-ElementById $mainHwnd 'ResumeConversionButton'))
            discardPresent = ($null -ne (Find-ElementById $mainHwnd 'DiscardConversionButton')) 
        })
    # Release the handle so the discard's own cleanup can finish.
    $lockStream.Dispose()

    # ---- Export evidence: the resumed run finished synthesis and exported the book's ready
    # ---- chapters through the bundled FFmpeg. Every part is decoded by the bundled FFprobe
    # ---- through the bounded child runner, so the probe has its own deadline.
    $bookFolder = Join-Path $job.DataRoot (Join-Path 'books' ([string]$snapshot.book.book_stem + '--' + [string]$snapshot.conversion_id))
    $partFiles = @()
    if (Test-Path -LiteralPath $bookFolder) {
        $partFiles = @(Get-ChildItem -LiteralPath $bookFolder -File -Filter '*.opus' | Sort-Object Name)
    }
    $probedParts = @(foreach ($file in $partFiles) { Get-SmokeOpusPartProbe -AppDir $job.AppDir -PartPath $file.FullName })
    $tempLeftovers = @()
    if (Test-Path -LiteralPath $bookFolder) {
        $tempLeftovers = @(Get-ChildItem -LiteralPath $bookFolder -File -Filter '*.tmp' -ErrorAction SilentlyContinue)
    }
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step = 'export'; statusText = [string]$complete; bookFolder = $bookFolder
            bookFolderPresent  = (Test-Path -LiteralPath $bookFolder)
            partFileNames = @($partFiles | ForEach-Object { [string]$_.Name }); parts = @($probedParts)
            recoveryPartCount  = @($recovery.parts).Count
            nativeChunkCount   = @(Get-ChildItem -LiteralPath $nativeDir -File -Filter '*.mp3' -ErrorAction SilentlyContinue).Count
            snapshotChunkCount = $snapshotIds.Count
            tempFiles          = @($tempLeftovers | ForEach-Object { [string]$_.Name })
            ffprobePresent     = (@($probedParts | Where-Object { [bool]$_.ffprobePresent }).Count -eq @($probedParts).Count) 
        })

    # ---- Finalization's own artifacts — both metadata copies, their byte identity, the parsed
    # ---- record, and the retained native chunks — are proven at the finalization and recovery
    # ---- seams (FinalizationWorkflowTests, FinalizationRecoveryTests, ConversionRecoveryTests).
    # ---- Only the export path and the work tree this live run leaves behind are observed here.
    # The fixture's synth log names exactly the chunks the resume asked it to speak.
    $logPath = Join-Path $edgeWorkerDir 'smoke-synth-log.txt'
    $logLines = @()
    if (Test-Path -LiteralPath $logPath) {
        $logLines = @(Get-Content -LiteralPath $logPath | Where-Object { $_.Trim().Length -gt 0 } | ForEach-Object { $_.Trim() })
    }
    $expectedIds = @(@($damagedIds) + @($missingIds) | Sort-Object -Unique)
    # The same log also records the background warm-up's preview recordings, named by their
    # preview-cache hash. The chunk-shaped lines are the conversion's own requests, so those are
    # the ids compared with the damaged+missing set; the raw lines stay recorded for honesty.
    $chunkLogLines = @($logLines | Where-Object { $_ -match '^chunk-\d+$' } | Sort-Object -Unique)
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step = 'synth-log'; marker = 'workers\edge\worker.py'; lines = @($logLines)
            requestedIds = @($chunkLogLines); expectedIds = $expectedIds; intactIds = $intactIds 
        })

    # Discard removes exactly this conversion's work tree and nothing else.
    Invoke-ButtonById $mainHwnd 'DiscardConversionButton'
    $discardObserved = @{ noticeGone = $false; workTreeGone = $false }
    $discarded = Wait-UiaCondition -Driver $driver -PollMilliseconds 400 -TimeoutSeconds 60 `
        -Description 'the offer to clear and the work tree to be removed after discard' `
        -Probe {
        $discardObserved.noticeGone = $null -eq (Find-ElementById $mainHwnd 'ConversionRecoveryNotice')
        $discardObserved.workTreeGone = -not (Test-Path -LiteralPath $treesBeforeResume[0].FullName)
        if ($discardObserved.noticeGone -and $discardObserved.workTreeGone) {
            return [ordered]@{ noticeGone = $discardObserved.noticeGone; workTreeGone = $discardObserved.workTreeGone }
        }
        return $null
    } -StateOf {
        param($value)
        "noticeGone=$($discardObserved.noticeGone), workTreeGone=$($discardObserved.workTreeGone)"
    } -EachPoll { Assert-NoAppDialog }
    # The import gate is the Book screen's own control, so the run reads it there.
    $bookAfterDiscard = Invoke-RailEntry $mainHwnd 'RailBook' 'ImportButton'
    $importEnabledAfterDiscard = Test-IsEnabled $mainHwnd 'ImportButton'
    $protectedAfter = @(foreach ($relative in @(@([string]$job.ProtectedPaths) -split ',' | Where-Object { $_ })) {
            $path = Join-Path $job.DataRoot $relative
            $item = if (Test-Path -LiteralPath $path -PathType Leaf) { Get-Item -LiteralPath $path } else { $null }
            [ordered]@{ relative = $relative; exists = ($null -ne $item); bytes = if ($null -ne $item) { [long]$item.Length } else { [long]0 } }
        })
    $treesAfterDiscard = @(Get-ConversionTree $workParent)
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step = 'discard'; workTreeGone = [bool]$discarded.workTreeGone; noticeGone = [bool]$discarded.noticeGone
            importEnabled = $importEnabledAfterDiscard; workTreeName = $workTreeName
            protectedPaths = $protectedAfter
            remainingWorkTrees = @($treesAfterDiscard | ForEach-Object { [string]$_.Name }); rail = $bookAfterDiscard 
        })

    # The source EPUB survived: a brand-new book import works after the discard.
    Import-EpubThroughPicker $window $job.BookStem
    $checkBoxCondition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::CheckBox)
    $chapterRowPattern = '^\d+: '
    $seen = @{ count = 0; names = @() }
    $null = Wait-UiaCondition -Driver $driver -PollMilliseconds 400 -TimeoutSeconds 60 `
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
    } -StateOf { param($value) "chapter row count $($seen.count)" } -EachPoll { Assert-NoAppDialog }
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step = 'post-import'; rows = [int]$seen.count; names = @($seen.names)
            workTrees = @(Get-ChildItem -LiteralPath $workParent -Directory -ErrorAction SilentlyContinue | ForEach-Object { [string]$_.Name }) 
        })

    # Ghost-desktop close: UIA WindowPattern.Close() is lossy there (docs/agents/smoke.md,
    # Isolation), so post WM_CLOSE and prove the window gone; the parent's exit code is the proof.
    Close-AppWindow $window
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'window-closed' })
}
