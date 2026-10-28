<#
.SYNOPSIS
    MixedProviders worker phase: the real offline analysis, a cast holding one role per
    provider, the conversion that synthesizes through both, and the observations only a live
    run can make.

.DESCRIPTION
    The work tree is deleted when the run's cleanup completes, so every read of the snapshot and
    recovery pair happens while the conversion still owns it and merges into this run's own
    state. The verdict then compares the exported parts with the chunk durations recorded here.
#>

function Invoke-MixedProvidersWorkerFlow {
    param($worker)
    $job = $worker.Job
    $driver = $worker.Driver
    $steps = $worker.Steps
    $appDir = [string]$job.AppDir
    $dataRoot = [string]$job.DataRoot
    $workParent = Join-Path $dataRoot 'work'

    function Get-ConversionTree {
        param([string]$Parent)
        if (-not (Test-Path -LiteralPath $Parent)) { return @() }
        return @(Get-ChildItem -LiteralPath $Parent -Directory | Where-Object {
                (Test-Path -LiteralPath (Join-Path $_.FullName 'snapshot.json')) -and
                (Test-Path -LiteralPath (Join-Path $_.FullName 'recovery.json'))
            })
    }

    function Read-ConversionRecord {
        # Merges one read of the tree's two records into the run's state. A file caught mid-write
        # is skipped: the next poll reads it again, and a chunk or part is only ever added.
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

    function Read-ConversionStatus {
        param([IntPtr]$MainHwnd)
        $element = Find-ElementById $MainHwnd 'ConversionStatus'
        if ($null -eq $element) { return '' }
        return [string]$element.Current.Name
    }

    $window = Get-MainWindow
    $mainHwnd = [IntPtr]$window.Current.NativeWindowHandle
    Save-UiaScreenshot -Driver $driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'mixed-providers-empty'

    # The staged runtime states its own version line and holds the pinned assets. This is read
    # before the app does any work, so a runtime the pin does not describe fails the run early.
    $version = Invoke-SmokePttsVersionProbe -AppDir $appDir -ManifestPath (Join-Path $worker.Repo 'build/phonon-manifest.json')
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
        })

    # ---- Import and the real offline analysis. ----
    Import-EpubThroughPicker $window $job.BookStem
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'import'; bookStem = [string]$job.BookStem })
    Invoke-AppButton ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'AnalyzeButton'
    $workers = Wait-WorkerPythonAlive
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'worker-python-running'; workers = $workers })

    $reviewRows = Wait-ReviewRows $mainHwnd { param($all) $all.Count -ge 1 }
    $reviewNames = @($reviewRows | ForEach-Object { if ($_.parsed) { [string]$_.parsed.name } else { '' } })
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'review-rows'; count = $reviewRows.Count; names = $reviewNames })
    Save-UiaScreenshot -Driver $driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'mixed-providers-review-rows'
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'analysis-worker-gone'; workerGone = (Wait-WorkerPythonGone 180) })

    # ---- Casting: the fixture Edge catalog, then one role per provider. ----
    Invoke-ButtonById $mainHwnd 'CastingRefreshButton'
    $edgeVoices = @('en-US-AriaNeural', 'en-GB-RyanNeural')
    $freshIds = Wait-CastingRows $mainHwnd { param($ids) @($ids | Where-Object { $_ -in $edgeVoices }).Count -eq 2 }
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'catalog-fresh'; uiVoiceIds = $freshIds; readiness = (Read-ReadinessText $mainHwnd) })

    $narratorId = 'CastingRoleRow:narrator'
    $unknownId = 'CastingRoleRow:unknown-speaker'
    $fallbackFemaleId = 'CastingRoleRow:fallback-female'
    $fallbackMaleId = 'CastingRoleRow:fallback-male'
    $specialIds = @($narratorId, $unknownId, $fallbackFemaleId, $fallbackMaleId)
    $roleLast = @{ ids = @() }
    $roleIds = Wait-UiaCondition -Driver $driver -PollMilliseconds 300 `
        -Description 'the cast role rows to include the fixture book''s two characters' `
        -Probe {
        $roleLast.ids = Get-RoleRowIds $mainHwnd
        if (@($roleLast.ids | Where-Object { $specialIds -notcontains $_ }).Count -ge 2) { return , $roleLast.ids }
        return @()
    } -StateOf {
        param($value)
        "role rows: $(@($roleLast.ids) -join ', ')"
    }
    $characterIds = @($roleIds | Where-Object { $specialIds -notcontains $_ })
    if ($characterIds.Count -ne 2) {
        throw "the analysis produced $($characterIds.Count) character role rows; the fixture book holds exactly two characters."
    }
    $characterNames = @()
    for ($index = 0; $index -lt $characterIds.Count; $index++) {
        Select-RoleRow $mainHwnd $characterIds[$index]
        $characterNames += [string](Wait-PickerTitle $mainHwnd $reviewNames[$index])
    }
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'cast-roles'; roleRowIds = $roleIds; characterRoleIds = $characterIds; characterNames = $characterNames })
    Save-UiaScreenshot -Driver $driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'mixed-providers-roles'

    function Set-RoleVoice {
        param([IntPtr]$MainHwnd, [string]$RoleId, [string]$RoleTitle, [string]$VoiceId)
        Select-RoleRow $MainHwnd $RoleId
        [void](Wait-PickerTitle $MainHwnd $RoleTitle)
        Invoke-CastingRowSelect $MainHwnd $VoiceId
        # The assignment label names the provider after the id, so the wait matches the whole
        # label; a voice the fixture catalog served is an Edge voice and every other one is local.
        $provider = if ($edgeVoices -contains $VoiceId) { 'edge' } else { 'phonon' }
        return (Wait-RoleAssignment $MainHwnd $RoleId "$VoiceId ($provider)")
    }

    # The narrator speaks the narration through the fixture Edge worker; the unknown speaker and
    # one character speak through the local Phonon runtime, so both providers own chunks. The two
    # reserved fallback rows take Phonon voices because a cast holding an Edge role needs them.
    $narratorVoiceId = 'en-US-AriaNeural'
    $characterEdgeVoiceId = 'en-GB-RyanNeural'
    $fallbackFemaleVoiceId = Get-PhononFallbackVoiceId -AppDir $appDir -Gender 'female'
    $fallbackMaleVoiceId = Get-PhononFallbackVoiceId -AppDir $appDir -Gender 'male'
    $unknownVoiceId = Get-SmokeStagedPhononVoiceId -AppDir $appDir -Locale 'en-gb' -Gender 'female' `
        -Exclude @($fallbackFemaleVoiceId, $fallbackMaleVoiceId)
    $characterPhononVoiceId = Get-SmokeStagedPhononVoiceId -AppDir $appDir -Locale 'en-gb' -Gender 'male' `
        -Exclude @($fallbackFemaleVoiceId, $fallbackMaleVoiceId)

    Select-RoleRow $mainHwnd $narratorId
    [void](Wait-PickerTitle $mainHwnd 'Narrator')
    Invoke-CastingRowSelect $mainHwnd $narratorVoiceId
    $narratorAssignment = [string](Wait-RoleAssignment $mainHwnd $narratorId "$narratorVoiceId (edge)")
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'narrator-assigned'; voiceId = $narratorVoiceId; assignment = $narratorAssignment })

    $unknownAssignment = [string](Set-RoleVoice -MainHwnd $mainHwnd -RoleId $unknownId -RoleTitle 'Unknown speaker' -VoiceId $unknownVoiceId)
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'unknown-assigned'; voiceId = $unknownVoiceId; assignment = $unknownAssignment })

    $fallbackFemaleAssignment = [string](Set-RoleVoice -MainHwnd $mainHwnd -RoleId $fallbackFemaleId -RoleTitle 'Edge fallback female' -VoiceId $fallbackFemaleVoiceId)
    $fallbackMaleAssignment = [string](Set-RoleVoice -MainHwnd $mainHwnd -RoleId $fallbackMaleId -RoleTitle 'Edge fallback male' -VoiceId $fallbackMaleVoiceId)
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step             = 'fallback-assigned'
            femaleVoiceId    = $fallbackFemaleVoiceId
            femaleAssignment = $fallbackFemaleAssignment
            maleVoiceId      = $fallbackMaleVoiceId
            maleAssignment   = $fallbackMaleAssignment
            distinctVoices   = ($fallbackFemaleVoiceId -ne $fallbackMaleVoiceId)
        })

    $characterAssignment = [string](Set-RoleVoice -MainHwnd $mainHwnd -RoleId $characterIds[0] -RoleTitle $characterNames[0] -VoiceId $characterEdgeVoiceId)
    $secondAssignment = [string](Set-RoleVoice -MainHwnd $mainHwnd -RoleId $characterIds[1] -RoleTitle $characterNames[1] -VoiceId $characterPhononVoiceId)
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
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'cast-ready'; readinessText = $ready })
    Save-UiaScreenshot -Driver $driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'mixed-providers-cast-ready'

    # ---- The conversion, sampled while it runs. ----
    $state = @{
        chunks = @{}; parts = @{}
        conversionId = ''; bookStem = ''; snapshotChunkCount = 0; reads = 0
    }
    $childSeen = @{}
    $poll = @{ status = ''; samples = 0 }

    Invoke-AppButton ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'StartConvertingButton'
    $statusText = [string](Wait-UiaCondition -Driver $driver -PollMilliseconds 150 -TimeoutSeconds 420 `
            -Description 'the mixed-provider conversion to finish' `
            -Probe {
            $poll.status = Read-ConversionStatus $mainHwnd
            $poll.samples++
            foreach ($tree in @(Get-ConversionTree $workParent)) {
                Read-ConversionRecord -TreePath $tree.FullName -State $state
            }
            $null = Get-SmokeChildObservation -AppDir $appDir -Seen $childSeen
            if ($poll.status -like 'Exporting chapter parts:*' -or $poll.status -like 'Finalizing the book:*' -or
                $poll.status -like 'Book finalized:*') {
                # One FFmpeg encode of a tiny part is short-lived; a short burst is how the export
                # children are seen rather than missed between two polls. The same burst reads the
                # record again, because a part exists only between its commit and the cleanup that
                # removes the work tree before the run reports the book complete.
                for ($sample = 0; $sample -lt 8; $sample++) {
                    Start-Sleep -Milliseconds 50
                    $null = Get-SmokeChildObservation -AppDir $appDir -Seen $childSeen
                    foreach ($tree in @(Get-ConversionTree $workParent)) {
                        Read-ConversionRecord -TreePath $tree.FullName -State $state
                    }
                }
            }
            if ($poll.status -like 'Book complete:*') { return $poll.status }
            if ($poll.status -like '*failed:*') { return $poll.status }
            return $null
        } -StateOf {
            param($value)
            "status line '$($poll.status)' after $($poll.samples) sample(s), $($state.chunks.Count) chunk(s) and $($state.parts.Count) part(s) recorded"
        } -EachPoll {
            $lines = Read-AppDialogLines
            if ($null -ne $lines) { throw ('unexpected failure dialog: ' + ($lines -join ' | ')) }
        })
    $state.reads = $poll.samples
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step               = 'conversion-status'
            statusText         = [string]$statusText
            samples            = [int]$state.reads
            conversionId       = [string]$state.conversionId
            bookStem           = [string]$state.bookStem
            snapshotChunkCount = [int]$state.snapshotChunkCount
        })
    Save-UiaScreenshot -Driver $driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'mixed-providers-conversion'

    # ---- The committed chunks, as the recovery record held them. ----
    $chunks = @($state.chunks.Values | Sort-Object -Property index)
    $providers = @($chunks | ForEach-Object { [string]$_.provider } | Sort-Object -Unique)
    $containers = @($chunks | ForEach-Object { [string]$_.container } | Sort-Object -Unique)
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step               = 'committed-chunks'
            conversionId       = [string]$state.conversionId
            snapshotChunkCount = [int]$state.snapshotChunkCount
            chunks             = @($chunks)
            providers          = $providers
            containers         = $containers
            parts              = @($state.parts.Values | Sort-Object -Property fileName)
        })

    # ---- The exported parts, decoded by the bundled FFprobe. ----
    $bookFolder = ''
    if ($state.conversionId) {
        $bookFolder = Join-Path $dataRoot (Join-Path 'books' ([string]$state.bookStem + '--' + [string]$state.conversionId))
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
        $recorded = $state.parts[$file.Name]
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

    # ---- The children the conversion started, and the plan they were launched with. ----
    $hostPriorityClass = ''
    try { $hostPriorityClass = [string](Get-Process -Id $PID).PriorityClass } catch { $hostPriorityClass = '' }
    $appPriorityClass = ''
    try { $appPriorityClass = [string](Get-Process -Id ([int]$job.ProcessId)).PriorityClass } catch { $appPriorityClass = '' }
    # The plan probe hands back its mask list as one object, so a pipeline flattens it; wrapping
    # the call in @() would record the list inside another array.
    $plan = Get-SmokeSynthesisPlanMasks -AppDir $appDir
    $plannedMasks = @($plan | ForEach-Object { [long]$_ })
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step              = 'children'
            hostPriorityClass = $hostPriorityClass
            appPriorityClass  = $appPriorityClass
            plannedMasks      = @($plannedMasks)
            observed          = @($childSeen.Values | Sort-Object -Property pid)
        })

    # Ghost-desktop close: UIA WindowPattern.Close() is lossy there, so post WM_CLOSE and prove
    # the window gone; the parent's exit code is the proof.
    Close-AppWindow $window
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'window-closed' })
}
