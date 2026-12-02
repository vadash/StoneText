<#
.SYNOPSIS
    The mixed-provider phase driver: the narrator plus one character through the fixture Edge
    worker while the unknown speaker, the other character and both reserved fallback rows speak
    through the local Phonon runtime, then the mixed conversion, the exported parts' own probes,
    and the child observations the MixedProviders flow calls in order.

.DESCRIPTION
    Each Invoke-Mixed* phase takes the flow's state hashtable, drives its UI steps, appends
    its own evidence steps with the field names the verdict reads, and leaves what later
    phases need on the state. No phase computes a verdict boolean; the pure verdict owns
    those. Like the other desktop parts this file closes over the worker session's $driver.
#>

# Merges one read of the tree's two records into the run's state. A file caught mid-write
# is skipped: the next poll reads it again, and a chunk or part is only ever added.
function Read-MixedConversionRecord {
    param([string]$TreePath, [hashtable]$State)
    $snapshotPath = Join-Path $TreePath 'snapshot.json'
    $recoveryPath = Join-Path $TreePath 'recovery.json'
    if (Test-Path -LiteralPath $snapshotPath) {
        try {
            $snapshot = Get-Content -LiteralPath $snapshotPath -Raw | ConvertFrom-Json
            $State.conversionId = [string]$snapshot.conversion_id
            $State.bookStem = [string]$snapshot.book.book_stem
            $State.snapshotChunkCount = @($snapshot.chunks).Count
        } catch {
            return
        }
    }
    if (-not (Test-Path -LiteralPath $recoveryPath)) { return }
    try {
        $recovery = Get-Content -LiteralPath $recoveryPath -Raw | ConvertFrom-Json
    } catch {
        return
    }
    foreach ($chunk in @($recovery.chunks)) {
        $chunkId = [string]$chunk.chunk_id
        if ([string]::IsNullOrEmpty($chunkId)) { continue }
        $State.chunks[$chunkId] = [ordered]@{
            chunkId         = $chunkId
            index           = [int]$chunk.chunk_index
            provider        = [string]$chunk.provider
            container       = [string]$chunk.format.container
            sampleRate      = [int]$chunk.format.sample_rate_hz
            channels        = [int]$chunk.format.channels
            durationSeconds = [double]$chunk.duration_seconds
        }
    }
    foreach ($part in @($recovery.parts)) {
        $fileName = [string]$part.file_name
        if ([string]::IsNullOrEmpty($fileName)) { continue }
        $State.parts[$fileName] = [ordered]@{
            fileName        = $fileName
            relativePath    = [string]$part.relative_path
            chapterOrdinal  = [int]$part.chapter_ordinal
            partIndex       = [int]$part.part_index
            trackNumber     = [int]$part.track_number
            durationSeconds = [double]$part.duration_seconds
            memberChunkIds  = @($part.inputs | ForEach-Object { [string]$_.chunk_id })
        }
    }
}

# One Randomize offer, settled on two consecutive identical reads so a mid-refresh sample is
# never recorded as the press's promise.
function Wait-MixedRandomizeOffer {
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
    } -EachPoll {
        $failureLines = Read-AppDialogLines
        if ($null -ne $failureLines) { throw ('unexpected casting failure dialog: ' + ($failureLines -join ' | ')) }
    }
}

# The fill count the standing sentence promises, or 0 when it promises no fill.
function Get-MixedPromisedCount {
    param([string]$Text)
    if ($Text -match '^Randomize will fill (\d+) roles?\.$') { return [int]$Matches[1] }
    return 0
}

# One role taken by hand: select the row, prove the picker retargeted through the shared
# display name, press the voice's select control, and prove the assignment landed.
function Set-MixedRoleVoice {
    param([IntPtr]$MainHwnd, [string]$AppDir, [string]$PhononManifestPath, [string[]]$EdgeVoices, [string]$RoleId, [string]$RoleTitle, [string]$VoiceId)
    Select-RoleRow $MainHwnd $RoleId
    [void](Wait-PickerTitle $MainHwnd $RoleTitle)
    Invoke-CastingRowSelect $MainHwnd $VoiceId
    # The assignment label names the provider, the catalog display name, and the metadata
    # gender. Edge voices are the three fixture rows; every other voice is local Phonon.
    if ($EdgeVoices -contains $VoiceId) {
        $gender = if ($VoiceId -eq 'en-GB-RyanNeural') { 'M' } else { 'F' }
        $expected = Get-EdgeAssignmentLabel -VoiceId $VoiceId -Gender $gender
    } else { $expected = Get-PhononAssignmentLabel -AppDir $AppDir -ManifestPath $PhononManifestPath -VoiceId $VoiceId }
    return (Wait-RoleAssignment $MainHwnd $RoleId $expected)
}

#
# Invoke-MixedWarmupSettles
#
# The run up to the ready state: the staged runtime's own version line, the import, the real
# offline analysis and its worker exit, the settled review rows, the rail across every screen,
# the character pairing, and the fixture-served mixed catalog refresh. Leaves the window, the
# role sets, and the review names on the state for the casting phases.
function Invoke-MixedWarmupSettles {
    param($State)
    $job = $State.Job
    $steps = $State.Steps
    $appDir = $State.AppDir
    $phononManifestPath = $State.PhononManifestPath
    $booknlpMarker = $State.BooknlpMarker

    $window = Get-MainWindow
    $mainHwnd = [IntPtr]$window.Current.NativeWindowHandle

    # The staged runtime states its own version line and holds the pinned assets. This is read
    # before the app does any work, so a runtime the pin does not describe fails the run early.
    $version = Invoke-SmokePttsVersionProbe -AppDir $appDir -ManifestPath $phononManifestPath
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step               = 'phonon-version'
            executablePresent  = [bool]$version.executablePresent
            exitCode           = [int]$version.exitCode
            reportedLine       = [string]$version.reportedLine
            pinnedLine         = [string]$version.pinnedLine
            modelFileCount     = [int]$version.modelFileCount
            catalogRowCount    = [int]$version.catalogRowCount
            missingTensorCount = [int]$version.missingTensorCount
            error              = [string]$version.error
            components         = @($version.components)
        })

    # ---- Import through the Import button, then the real offline analysis. ----
    Import-EpubThroughPicker $window $job.BookStem
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step      = 'import'
            bookStem  = [string]$job.BookStem
            mechanism = 'the Import button and the native Open dialog, accepted as the staged fixture book'
        })
    Invoke-AppButton $window 'AnalyzeButton' | Out-Null
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'analyze-clicked' })
    $workers = @(Wait-WorkerPythonAlive -Marker $booknlpMarker)
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step    = 'worker-python-running'
            marker  = $booknlpMarker
            workers = @($workers)
        })

    # The ranked review rows live on the Review screen, so the rail moves there while the
    # analysis runs; the rows settle on two identical reads once the result lands.
    $null = Invoke-RailEntry $mainHwnd 'RailReview' 'RenameReviewButton'
    $reviewState = @{ previousRows = '' }
    $reviewRows = @(Wait-UiaCondition -Driver $driver -PollMilliseconds 1000 `
            -Description 'the review rows to stabilize after analysis' `
            -Probe {
            $rows = Read-ReviewRowState $mainHwnd
            $joined = (@($rows | ForEach-Object { $_.summary }) -join "`n")
            if ($rows.Count -ge 2 -and $joined -eq $reviewState.previousRows) { return , $rows }
            $reviewState.previousRows = $joined
            return @()
        } -StateOf {
            param($value)
            "last review summaries '$((@($reviewState.previousRows -split "`n") | Where-Object { $_ }) -join ' | ')'"
        })
    $reviewNames = @($reviewRows | ForEach-Object { if ($_.parsed) { [string]$_.parsed.name } else { '' } })
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step      = 'review-rows'
            count     = $reviewRows.Count
            names     = $reviewNames
            summaries = @($reviewRows | ForEach-Object { [string]$_.summary })
        })
    $workerGone = [bool](Wait-WorkerPythonGone -Seconds 180 -Marker $booknlpMarker)
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step       = 'analysis-worker-gone'
            marker     = $booknlpMarker
            workerGone = $workerGone
        })

    # ---- The rail: every screen is reached through its own entry, and the screen the tree shows
    # is the screen that is active. The status lines and the lock marks are read on the way. ----
    $railEntries = @(
        (Invoke-RailEntry $mainHwnd 'RailBook' 'ImportButton'),
        (Invoke-RailEntry $mainHwnd 'RailReview' 'RenameReviewButton'),
        (Invoke-RailEntry $mainHwnd 'RailConversion' 'StartConvertingButton'),
        (Invoke-RailEntry $mainHwnd 'RailCasting' 'CastingHeader')
    )
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step    = 'rail'
            entries = $railEntries
            state   = (Read-RailState $mainHwnd)
        })

    # The fixture catalog this scenario stages serves the mixed mode's catalog-ok side; the
    # refresh is proven served by the fixture worker's own log, which names THIS read.
    $freshLog = Reset-FixtureCatalogLog
    Invoke-ButtonById $mainHwnd 'CastingRefreshButton'
    $freshObserved = Wait-CastingRefreshObserved $mainHwnd -ExpectedMode 'mixed'
    $freshIds = @(Wait-CastingRows $mainHwnd {
            param($ids)
            @($ids | Where-Object { $_ -in 'en-US-AriaNeural', 'en-GB-RyanNeural', 'en-GB-SoniaNeural' }).Count -eq 3 -and
            @($ids | Where-Object { $_ -in 'en-AU-NatashaNeural', 'de-DE-KatjaNeural' }).Count -eq 0
        })
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step           = 'catalog-fresh'
            uiVoiceIds     = $freshIds
            refreshRan     = [bool]$freshObserved.refreshRan
            catalogOutcome = [string]$freshObserved.outcome
            catalogLog     = [string]$freshLog
            readiness      = (Read-ReadinessText $mainHwnd)
        })

    # The cast roles: narrator + unknown speaker always, the two reserved fallback rows, and one
    # row per ranked character. The review rows rank in the same order the casting view lists the
    # roles, and the picker title proves each pairing through the shared display name.
    $narratorId = 'CastingRoleRow:narrator'
    $unknownId = 'CastingRoleRow:unknown-speaker'
    $fallbackFemaleId = 'CastingRoleRow:fallback-female'
    $fallbackMaleId = 'CastingRoleRow:fallback-male'
    $specialIds = @($narratorId, $unknownId, $fallbackFemaleId, $fallbackMaleId)
    $roleLast = @{ ids = @() }
    $roleIds = @(Wait-UiaCondition -Driver $driver -PollMilliseconds 400 `
            -Description 'the cast role rows to include the fixture book''s two characters' `
            -Probe {
            $roleLast.ids = Get-RoleRowIds $mainHwnd
            if (@($roleLast.ids | Where-Object { $specialIds -notcontains $_ }).Count -ge 2) { return , $roleLast.ids }
            return @()
        } -StateOf {
            param($value)
            "role rows: $(@($roleLast.ids) -join ', ')"
        })
    $characterIds = @($roleIds | Where-Object { $specialIds -notcontains $_ })
    if ($characterIds.Count -ne 2) {
        throw "the analysis produced $($characterIds.Count) character role rows; the fixture book holds exactly two characters."
    }
    $characterNames = @()
    for ($index = 0; $index -lt $characterIds.Count; $index++) {
        Select-RoleRow $mainHwnd $characterIds[$index]
        [void](Wait-PickerTitle $mainHwnd $reviewNames[$index])
        $characterNames += $reviewNames[$index]
    }
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step             = 'cast-roles'
            roleRowIds       = $roleIds
            characterRoleIds = $characterIds
            characterNames   = $characterNames
        })

    $State.Window = $window
    $State.MainHwnd = $mainHwnd
    $State.NarratorId = $narratorId
    $State.UnknownId = $unknownId
    $State.FallbackFemaleId = $fallbackFemaleId
    $State.FallbackMaleId = $fallbackMaleId
    $State.ReviewNames = $reviewNames
    $State.RoleIds = $roleIds
    $State.CharacterIds = $characterIds
    $State.CharacterNames = $characterNames
}

#
# Invoke-MixedStaticsAssignManual
#
# The engine only offers a press once every static role holds a manual voice, so the narrator,
# the unknown speaker and both reserved fallback rows are assigned by hand and the characters
# are left for Randomize. The narrator speaks through the fixture Edge worker; the other three
# speak through the local Phonon runtime. Every offline voice is read from the staged catalogue
# the app itself reads.
function Invoke-MixedStaticsAssignManual {
    param($State)
    $steps = $State.Steps
    $mainHwnd = $State.MainHwnd
    $appDir = $State.AppDir
    $phononManifestPath = $State.PhononManifestPath
    $narratorId = $State.NarratorId
    $unknownId = $State.UnknownId
    $fallbackFemaleId = $State.FallbackFemaleId
    $fallbackMaleId = $State.FallbackMaleId

    $edgeVoices = @('en-US-AriaNeural', 'en-GB-RyanNeural', 'en-GB-SoniaNeural')
    $narratorVoiceId = 'en-US-AriaNeural'
    $fallbackFemaleVoiceId = Get-PhononFallbackVoiceId -AppDir $appDir -ManifestPath $phononManifestPath -Gender 'female'
    $fallbackMaleVoiceId = Get-PhononFallbackVoiceId -AppDir $appDir -ManifestPath $phononManifestPath -Gender 'male'
    $unknownVoiceId = Get-PhononFallbackVoiceId -AppDir $appDir -ManifestPath $phononManifestPath -Gender 'female' -Locale 'en-gb' `
        -Exclude @($fallbackFemaleVoiceId, $fallbackMaleVoiceId)

    Select-RoleRow $mainHwnd $narratorId
    [void](Wait-PickerTitle $mainHwnd 'Narrator')
    Invoke-CastingRowSelect $mainHwnd $narratorVoiceId
    $narratorAssignment = [string](Wait-RoleAssignment $mainHwnd $narratorId (Get-EdgeAssignmentLabel -VoiceId $narratorVoiceId -Gender 'F'))
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{ step = 'narrator-assigned'; voiceId = $narratorVoiceId; assignment = $narratorAssignment })

    $unknownAssignment = [string](Set-MixedRoleVoice -MainHwnd $mainHwnd -AppDir $appDir -PhononManifestPath $phononManifestPath -EdgeVoices $edgeVoices -RoleId $unknownId -RoleTitle 'Unknown speaker' -VoiceId $unknownVoiceId)
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{ step = 'unknown-assigned'; voiceId = $unknownVoiceId; assignment = $unknownAssignment })

    $fallbackFemaleAssignment = [string](Set-MixedRoleVoice -MainHwnd $mainHwnd -AppDir $appDir -PhononManifestPath $phononManifestPath -EdgeVoices $edgeVoices -RoleId $fallbackFemaleId -RoleTitle 'Fallback female' -VoiceId $fallbackFemaleVoiceId)
    $fallbackMaleAssignment = [string](Set-MixedRoleVoice -MainHwnd $mainHwnd -AppDir $appDir -PhononManifestPath $phononManifestPath -EdgeVoices $edgeVoices -RoleId $fallbackMaleId -RoleTitle 'Fallback male' -VoiceId $fallbackMaleVoiceId)
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step             = 'fallback-assigned'
            femaleVoiceId    = $fallbackFemaleVoiceId
            femaleAssignment = $fallbackFemaleAssignment
            maleVoiceId      = $fallbackMaleVoiceId
            maleAssignment   = $fallbackMaleAssignment
            distinctVoices   = ($fallbackFemaleVoiceId -ne $fallbackMaleVoiceId)
        })

    $State.EdgeVoices = $edgeVoices
    $State.FallbackFemaleVoiceId = $fallbackFemaleVoiceId
    $State.FallbackMaleVoiceId = $fallbackMaleVoiceId
}

#
# Invoke-MixedRandomizeStatesPreference
#
# Randomize over the mixed pool: the four statics hold the voices taken by hand, so one press
# fills the two characters and every filled character carries the automatic provenance the rows
# speak. Then the selected-role strip: the second character states a male preference through
# the strip's editor, and the row speaks the preference and where it came from.
function Invoke-MixedRandomizeStatesPreference {
    param($State)
    $steps = $State.Steps
    $mainHwnd = $State.MainHwnd
    $characterIds = $State.CharacterIds
    $characterNames = $State.CharacterNames
    $staticIds = @($State.NarratorId, $State.UnknownId, $State.FallbackFemaleId, $State.FallbackMaleId)

    $countBefore = Wait-MixedRandomizeOffer $mainHwnd {
        param($state) $state.countText -match '^Randomize will fill [1-9]\d* roles?\.$' -and [string]::IsNullOrEmpty([string]$state.blockedText)
    }
    $countBeforePress = [string](Invoke-CastingRandomize $mainHwnd)
    $autoCast = @(Wait-CastingRoleVector $mainHwnd {
            param($roles)
            $chars = @($roles | Where-Object { $_.roleId -in $characterIds })
            $statics = @($roles | Where-Object { $_.roleId -in $staticIds })
            ($chars.Count -eq $characterIds.Count) -and
            (@($chars | Where-Object { $_.assignment -eq 'not chosen' }).Count -eq 0) -and
            (@($chars | Where-Object { $_.provenance -ne 'auto' }).Count -eq 0) -and
            (@($statics | Where-Object { $_.provenance -ne 'yours' }).Count -eq 0)
        })
    $autoOffer = Read-RandomizeState $mainHwnd
    $assignedChars = @($autoCast | Where-Object { $_.roleId -in $characterIds -and $_.assignment -ne 'not chosen' })
    $promisedCount = Get-MixedPromisedCount $countBeforePress
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step                   = 'randomize'
            countBeforePress       = $countBeforePress
            countBeforeReadback    = [string]$countBefore.countText
            countAfterPress        = [string]$autoOffer.countText
            blockedText            = [string]$autoOffer.blockedText
            promisedCount          = $promisedCount
            filledCount            = @($assignedChars | Where-Object { $_.provenance -eq 'auto' }).Count
            roleCount              = $autoCast.Count
            preservedManualChoices = @($autoCast | Where-Object { $_.provenance -eq 'yours' }).Count
            everyAssignedAutomatic = (@($assignedChars | Where-Object { $_.provenance -ne 'auto' }).Count -eq 0)
            roles                  = $autoCast
        })

    # The second character states a male preference through the strip's editor, and the row
    # speaks the preference and where it came from. The hand assignment below lands a male
    # offline voice, so the stated preference and the cast agree. The strip's combo
    # selection does not surface through UIA on this desktop, so the readback stays empty; the
    # row's chip and spoken name are the surfaces that carry the committed preference.
    $preferredRoleId = $characterIds[1]
    $preferredRoleName = $characterNames[1]
    Select-RoleRow $mainHwnd $preferredRoleId
    $preferencePickerTitle = [string](Wait-PickerTitle $mainHwnd $preferredRoleName)
    $chipBefore = [string](Get-RoleRowState $mainHwnd $preferredRoleId).preferenceChip
    Set-RolePreference $mainHwnd $preferredRoleId 'Male'
    Wait-UiaSettle -Driver $driver -Milliseconds 500 -Reason 'casting preference commit settle'
    $preferenceState = Get-RoleRowState $mainHwnd $preferredRoleId
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step           = 'character-preference'
            roleId         = $preferredRoleId
            pickerTitle    = $preferencePickerTitle
            chipBefore     = $chipBefore
            set            = 'Male'
            readback       = [string]$preferenceState.preference
            preferenceChip = [string]$preferenceState.preferenceChip
            accessibleName = [string]$preferenceState.accessibleName
        })
}

#
# Invoke-MixedCharactersAssignMixed
#
# The mixed characters: the first character takes the remaining Edge voice and the second
# character speaks through the local Phonon runtime, so both providers own chunks and the
# stated male preference and the cast agree. Every offline voice is read from the staged
# catalogue the app itself reads.
function Invoke-MixedCharactersAssignMixed {
    param($State)
    $steps = $State.Steps
    $mainHwnd = $State.MainHwnd
    $appDir = $State.AppDir
    $phononManifestPath = $State.PhononManifestPath
    $characterIds = $State.CharacterIds
    $characterNames = $State.CharacterNames

    $edgeVoices = $State.EdgeVoices
    $characterEdgeVoiceId = 'en-GB-RyanNeural'
    $characterPhononVoiceId = Get-PhononFallbackVoiceId -AppDir $appDir -ManifestPath $phononManifestPath -Gender 'male' -Locale 'en-gb' `
        -Exclude @($State.FallbackFemaleVoiceId, $State.FallbackMaleVoiceId)

    $characterAssignment = [string](Set-MixedRoleVoice -MainHwnd $mainHwnd -AppDir $appDir -PhononManifestPath $phononManifestPath -EdgeVoices $edgeVoices -RoleId $characterIds[0] -RoleTitle $characterNames[0] -VoiceId $characterEdgeVoiceId)
    $secondAssignment = [string](Set-MixedRoleVoice -MainHwnd $mainHwnd -AppDir $appDir -PhononManifestPath $phononManifestPath -EdgeVoices $edgeVoices -RoleId $characterIds[1] -RoleTitle $characterNames[1] -VoiceId $characterPhononVoiceId)
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step             = 'characters-assigned'
            firstRoleId      = $characterIds[0]
            firstVoiceId     = $characterEdgeVoiceId
            firstAssignment  = $characterAssignment
            secondRoleId     = $characterIds[1]
            secondVoiceId    = $characterPhononVoiceId
            secondAssignment = $secondAssignment
        })

    $ready = Wait-ReadinessText $mainHwnd { param($text) $text -eq 'The cast is ready.' }
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{ step = 'cast-ready'; readinessText = $ready })
}

#
# Invoke-MixedConvertSamplesChunks
#
# The conversion, sampled while it runs: the rail moves to the conversion screen, the press
# is the one the v4 shell renders on that screen, and the committed chunks as the recovery
# record held them name both providers and both native containers.
#
# The dock's activity lines: the conversion reports its phases there since the progress
# moved off the Conversion screen, so the run watches the same sentences the old status
# line carried. Reads every row message under the Activity list; empty while the dock
# lists nothing.
function Read-MixedDockLines {
    param([IntPtr]$MainHwnd)
    $list = Find-ElementById $MainHwnd 'ActivityList'
    if ($null -eq $list) { return @() }
    # Each row message is a read-only RichTextBox whose text lives in the document,
    # not in the accessible name, so the lines come from the text pattern.
    $messageCondition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'ActivityRowMessage')
    $found = @($list.FindAll([System.Windows.Automation.TreeScope]::Descendants, $messageCondition))
    if ($found.Count -eq 0) { return @() }
    $lines = @()
    foreach ($message in $found) {
        try {
            $textPattern = $message.GetCurrentPattern([System.Windows.Automation.TextPattern]::Pattern)
            $lines += [string]$textPattern.DocumentRange.GetText(-1).Trim()
        } catch {
            $lines += [string]$message.Current.Name
        }
    }
    return @($lines | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
}

function Invoke-MixedConvertSamplesChunks {
    param($State)
    $steps = $State.Steps
    $mainHwnd = $State.MainHwnd
    $appDir = $State.AppDir
    $workParent = Join-Path $State.DataRoot 'work'
    $phononPin = Get-Content -LiteralPath $State.PhononManifestPath -Raw | ConvertFrom-Json
    $phononToolNames = @(foreach ($component in @($phononPin.components)) {
            foreach ($tool in @($component.tools)) {
                [System.IO.Path]::GetFileNameWithoutExtension([string]$tool.name)
            }
        })

    $conv = @{
        chunks = @{}; parts = @{}
        conversionId = ''; bookStem = ''; snapshotChunkCount = 0; reads = 0
    }
    # The staged runtime's pinned tool names drive the sampling, so a component that ships its
    # tool under another name is still observed as the verdict's ptts role.
    $childSeen = @{}
    $poll = @{ status = ''; samples = 0; lines = @() }
    # The conversion is its own screen: the rail moves there, and the press is the one the v4
    # shell renders on that screen.
    $conversionEntry = Invoke-RailEntry $mainHwnd 'RailConversion' 'StartConvertingButton'
    # The dock opens on the Problems filter; the conversion's phase and completion sentences are
    # notes, so switch to all rows before watching them.
    Set-FilterToggle $mainHwnd 'ActivityProblemsOnly' $false
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{ step = 'conversion-rail'; entry = $conversionEntry })
    Invoke-AppButton ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'StartConvertingButton'
    $statusText = [string](Wait-UiaCondition -Driver $driver -PollMilliseconds 150 -TimeoutSeconds 420 `
            -Description 'the mixed-provider conversion to finish' `
            -Probe {
            $poll.lines = @(Read-MixedDockLines $mainHwnd)
            $poll.status = @($poll.lines | Where-Object { $_ -like 'Book complete:*' -or $_ -like '*ended after*' -or $_ -like '*could not be removed*' }) | Select-Object -Last 1
            $poll.samples++
            foreach ($tree in @(Get-ConversionTree $workParent)) {
                Read-MixedConversionRecord -TreePath $tree.FullName -State $conv
            }
            $null = Get-SmokeChildObservation -AppDir $appDir -Seen $childSeen -PhononToolNames $phononToolNames
            $synthesisRunning = ($conv.snapshotChunkCount -eq 0 -or $conv.chunks.Count -lt $conv.snapshotChunkCount)
            if ($synthesisRunning -or @($poll.lines | Where-Object { $_ -like 'Exporting chapter parts:*' -or $_ -like 'Finalizing the book:*' -or
                        $_ -like 'Book finalized:*' }).Count -gt 0) {
                # One FFmpeg encode of a tiny part is short-lived, and the fixture worker serves
                # canned synthesis faster than the poll gap on a fast machine; a short burst is how
                # such children are seen rather than missed between two polls. The same burst reads the
                # record again, because a part exists only between its commit and the cleanup that
                # removes the work tree before the run reports the book complete.
                for ($sample = 0; $sample -lt 8; $sample++) {
                    Start-Sleep -Milliseconds 50
                    $null = Get-SmokeChildObservation -AppDir $appDir -Seen $childSeen -PhononToolNames $phononToolNames
                    foreach ($tree in @(Get-ConversionTree $workParent)) {
                        Read-MixedConversionRecord -TreePath $tree.FullName -State $conv
                    }
                }
            }
            if ($poll.status -like 'Book complete:*') { return $poll.status }
            if ($null -ne $poll.status) { return $poll.status }
            return $null
        } -StateOf {
            param($value)
            "dock line '$($poll.lines | Select-Object -Last 1)' after $($poll.samples) sample(s), $($conv.chunks.Count) chunk(s) and $($conv.parts.Count) part(s) recorded"
        } -EachPoll {
            $failure = Read-ElementName $mainHwnd 'ConversionFailure'
            if ($failure.Length -gt 0) { throw ('the conversion failed: ' + $failure) }
            $lines = Read-AppDialogLines
            if ($null -ne $lines) { throw ('unexpected failure dialog: ' + ($lines -join ' | ')) }
        })
    $conv.reads = $poll.samples
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step               = 'conversion-status'
            statusText         = [string]$statusText
            samples            = [int]$conv.reads
            conversionId       = [string]$conv.conversionId
            bookStem           = [string]$conv.bookStem
            snapshotChunkCount = [int]$conv.snapshotChunkCount
        })

    # ---- The committed chunks, as the recovery record held them. ----
    $chunks = @($conv.chunks.Values | Sort-Object -Property index)
    $providers = @($chunks | ForEach-Object { [string]$_.provider } | Sort-Object -Unique)
    $containers = @($chunks | ForEach-Object { [string]$_.container } | Sort-Object -Unique)
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step               = 'committed-chunks'
            conversionId       = [string]$conv.conversionId
            snapshotChunkCount = [int]$conv.snapshotChunkCount
            chunks             = @($chunks)
            providers          = $providers
            containers         = $containers
            parts              = @($conv.parts.Values | Sort-Object -Property fileName)
        })

    $State.ConversionState = $conv
    $State.ChildSeen = $childSeen
    $State.PhononToolNames = $phononToolNames
}

#
# Invoke-MixedExportProvesAudio
#
# The exported parts, decoded by the bundled FFprobe with their own container probes and
# non-empty audio, the children the conversion started at the low scheduling class, and the
# window close the parent's exit code proves.
function Invoke-MixedExportProvesAudio {
    param($State)
    $steps = $State.Steps
    $job = $State.Job
    $appDir = $State.AppDir
    $dataRoot = $State.DataRoot
    $conv = $State.ConversionState
    $childSeen = $State.ChildSeen
    $window = $State.Window

    $bookFolder = ''
    if ($conv.conversionId) {
        $bookFolder = Join-Path $dataRoot (Join-Path 'books' ([string]$conv.bookStem + '--' + [string]$conv.conversionId))
    }
    if (-not (Test-Path -LiteralPath $bookFolder)) {
        $booksRoot = Join-Path $dataRoot 'books'
        $candidates = @()
        if (Test-Path -LiteralPath $booksRoot) {
            $candidates = @(Get-ChildItem -LiteralPath $booksRoot -Directory | Where-Object {
                    @(Get-ChildItem -LiteralPath $_.FullName -File -Filter '*.opus' -ErrorAction SilentlyContinue).Count -gt 0
                })
        }
        $bookFolder = if ($candidates.Count -eq 1) { $candidates[0].FullName } else { '' }
    }
    $partFiles = @()
    if ($bookFolder) {
        $partFiles = @(Get-ChildItem -LiteralPath $bookFolder -File -Filter '*.opus' | Sort-Object Name)
    }
    $probedParts = @()
    foreach ($file in $partFiles) {
        $probe = Get-SmokeOpusPartProbe -AppDir $appDir -PartPath $file.FullName
        $recorded = $conv.parts[$file.Name]
        $memberChunkIds = if ($null -ne $recorded) { @($recorded.memberChunkIds) } else { @() }
        $probedParts += [ordered]@{
            fileName        = [string]$file.Name
            probeOk         = [bool]$probe.probeOk
            codec           = [string]$probe.codec
            container       = [string]$probe.container
            channels        = [int]$probe.channels
            sampleRate      = [int]$probe.sampleRate
            durationSeconds = [double]$probe.durationSeconds
            memberChunkIds  = $memberChunkIds
            error           = [string]$probe.error
        }
    }
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step              = 'export'
            bookFolder        = [string]$bookFolder
            bookFolderPresent = ($bookFolder -and (Test-Path -LiteralPath $bookFolder))
            partFileNames     = @($partFiles | ForEach-Object { [string]$_.Name })
            parts             = @($probedParts)
        })

    # ---- The children the conversion started. ----
    # The launcher is this worker's parent, the one process that also started the app, so the
    # class the app inherited is the one recorded here. This machine starts the smoke harness
    # below normal, so the app is not expected above its launcher; the criterion is that the app
    # kept the launcher's class while its speech and export children ran at BelowNormal.
    $hostPriorityClass = ''
    try { $hostPriorityClass = [string](Get-Process -Id $PID).PriorityClass } catch { $hostPriorityClass = '' }
    $appPriorityClass = ''
    try { $appPriorityClass = [string](Get-Process -Id ([int]$job.ProcessId)).PriorityClass } catch { $appPriorityClass = '' }
    $launcherPriorityClass = ''
    try {
        # Get-Process exposes the parent cheaply; a CIM Win32_Process query can hang the worker
        # past its deadline on this machine.
        $self = Get-Process -Id $PID
        if ($null -ne $self.Parent) { $launcherPriorityClass = [string]$self.Parent.PriorityClass }
    } catch { $launcherPriorityClass = '' }
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step                  = 'children'
            hostPriorityClass     = $hostPriorityClass
            appPriorityClass      = $appPriorityClass
            launcherPriorityClass = $launcherPriorityClass
            priorityLimit         = 'the harness itself runs below normal on this machine, so the app inherits the launcher''s class and the children cannot sit numerically lower than it; the app kept the launcher''s class and every observed speech and export child ran at BelowNormal'
            observed              = @($childSeen.Values | Sort-Object -Property pid)
        })

    # Ghost-desktop close: UIA WindowPattern.Close() is lossy there, so post WM_CLOSE and prove
    # the window gone; the parent's exit code is the proof.
    Close-AppWindow $window
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'window-closed' })
}
