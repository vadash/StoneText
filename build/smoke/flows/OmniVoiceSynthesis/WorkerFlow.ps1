<#
.SYNOPSIS
    OmniVoiceSynthesis worker phase: the real offline analysis, a cast on the pinned designed
    voices, and one conversion served by a single resident CUDA worker whose device, runtime
    revision, committed native audio and child count only a live run can show.
#>

<#
.SYNOPSIS
    Runs the OmniVoiceSynthesis worker flow, adding its evidence steps to $worker.Steps.

.PARAMETER worker
    The worker context: Name, Job, Driver, Steps, Repo, SmokeTemp.
#>
function Invoke-OmniVoiceSynthesisWorkerFlow {
    param($worker)
    $job = $worker.Job
    $driver = $worker.Driver
    $steps = $worker.Steps
    $appDir = [string]$job.AppDir
    $dataRoot = [string]$job.DataRoot
    $workParent = Join-Path $dataRoot 'work'

    function Read-ConversionRecord {
        # Merges one read of the tree's two records into the run's state. A file caught mid-write
        # is skipped: the next poll reads it again, and a chunk, part, or provider section is only
        # ever added.
        param([string]$TreePath, [hashtable]$State)
        $snapshotPath = Join-Path $TreePath 'snapshot.json'
        $recoveryPath = Join-Path $TreePath 'recovery.json'
        if (Test-Path -LiteralPath $snapshotPath) {
            try {
                $snapshot = Get-Content -LiteralPath $snapshotPath -Raw | ConvertFrom-Json
                $State.conversionId = [string]$snapshot.conversion_id
                $State.bookStem = [string]$snapshot.book.book_stem
                $State.snapshotChunkCount = @($snapshot.chunks).Count
                # The frozen synthesis plan carries each participating provider's device and
                # runtime revision, which is what a resume compares.
                $synthesisProviders = @(foreach ($provider in @($snapshot.synthesis.providers)) {
                        [ordered]@{
                            providerId      = [string]$provider.provider_id
                            device          = [string]$provider.device
                            runtimeRevision = [string]$provider.runtime_revision
                        }
                    })
                if ($synthesisProviders.Count -gt 0) { $State.providers = $synthesisProviders }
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

    $window = Get-MainWindow
    $mainHwnd = [IntPtr]$window.Current.NativeWindowHandle
    # No full-window shots: the ghost desktop's frames are blank by design, so the UIA reads
    # below are this scenario's evidence of record.

    # ---- Import and the real offline analysis. ----
    Import-EpubThroughPicker $window ([string]$job.BookStem)
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'import'; bookStem = [string]$job.BookStem })
    Invoke-AppButton ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'AnalyzeButton'
    $workers = Wait-WorkerPythonAlive
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'worker-python-running'; workers = $workers })

    $reviewRows = Wait-ReviewRows $mainHwnd { param($all) $all.Count -ge 1 }
    $reviewNames = @($reviewRows | ForEach-Object { if ($_.parsed) { [string]$_.parsed.name } else { '' } })
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'review-rows'; count = $reviewRows.Count; names = $reviewNames })
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'analysis-worker-gone'; workerGone = (Wait-WorkerPythonGone 180) })

    # ---- The cast: every role takes a pinned designed OmniVoice voice. ----
    # The cast controls live on the Casting screen; the analysis leaves the shell on Book.
    $null = Invoke-RailEntry $mainHwnd 'RailCasting' 'CastingHeader'
    Invoke-ButtonById $mainHwnd 'CastingRefreshButton'
    $narratorId = 'CastingRoleRow:narrator'
    $unknownId = 'CastingRoleRow:unknown-speaker'
    $fallbackFemaleId = 'CastingRoleRow:fallback-female'
    $fallbackMaleId = 'CastingRoleRow:fallback-male'
    $specialIds = @($narratorId, $unknownId, $fallbackFemaleId, $fallbackMaleId)
    $roleLast = @{ ids = @() }
    $roleIds = Wait-UiaCondition -Driver $driver -PollMilliseconds 300 `
        -Description 'the cast role rows to include the fixture book''s two characters plus the four special rows' `
        -Probe {
        $roleLast.ids = Get-RoleRowIds $mainHwnd
        $characters = @($roleLast.ids | Where-Object { $specialIds -notcontains $_ })
        $specials = @($specialIds | Where-Object { $roleLast.ids -contains $_ })
        if ($characters.Count -ge 2 -and $specials.Count -eq $specialIds.Count) { return , $roleLast.ids }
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
        $roleTitle = if ($index -lt $reviewNames.Count) { [string]$reviewNames[$index] } else { '' }
        if ([string]::IsNullOrWhiteSpace($roleTitle)) {
            throw "the analysis named no review row for character role '$($characterIds[$index])'."
        }
        Select-RoleRow $mainHwnd $characterIds[$index]
        $characterNames += [string](Wait-PickerTitle $mainHwnd $roleTitle)
    }

    $narratorVoiceId = Get-DesignedVoiceId -AppDir $appDir -Gender 'female'
    $unknownVoiceId = Get-DesignedVoiceId -AppDir $appDir -Gender 'female' -Locale 'en-gb' `
        -Exclude @($narratorVoiceId)
    $firstCharacterVoiceId = Get-DesignedVoiceId -AppDir $appDir -Gender 'male'
    $secondCharacterVoiceId = Get-DesignedVoiceId -AppDir $appDir -Gender 'male' -Locale 'en-gb' `
        -Exclude @($narratorVoiceId, $unknownVoiceId, $firstCharacterVoiceId)
    # Readiness requires both fallback rows for every cast, so each takes the next designed
    # voice of its gender that the four speaking roles do not already hold.
    $fallbackFemaleVoiceId = Get-DesignedVoiceId -AppDir $appDir -Gender 'female' `
        -Exclude @($narratorVoiceId, $unknownVoiceId)
    $fallbackMaleVoiceId = Get-DesignedVoiceId -AppDir $appDir -Gender 'male' `
        -Exclude @($firstCharacterVoiceId, $secondCharacterVoiceId)

    $assignments = @{}
    foreach ($role in @(
            @{ Id = $narratorId; Title = 'Narrator'; Voice = $narratorVoiceId },
            @{ Id = $unknownId; Title = 'Unknown speaker'; Voice = $unknownVoiceId },
            @{ Id = $fallbackFemaleId; Title = 'Fallback female'; Voice = $fallbackFemaleVoiceId },
            @{ Id = $fallbackMaleId; Title = 'Fallback male'; Voice = $fallbackMaleVoiceId },
            @{ Id = $characterIds[0]; Title = $characterNames[0]; Voice = $firstCharacterVoiceId },
            @{ Id = $characterIds[1]; Title = $characterNames[1]; Voice = $secondCharacterVoiceId }
        )) {
        Select-RoleRow $mainHwnd $role.Id
        [void](Wait-PickerTitle $mainHwnd $role.Title)
        Invoke-CastingRowSelect $mainHwnd $role.Voice
        # The assignment label names the provider, the catalog display name, and the metadata
        # gender; every voice below is from the pinned OmniVoice catalog.
        $expectedLabel = Get-DesignedAssignmentLabel -AppDir $appDir -VoiceId $role.Voice
        $assignments[$role.Id] = [string](Wait-RoleAssignment $mainHwnd $role.Id $expectedLabel)
    }
    $fallbackFemale = Get-RoleRowState $mainHwnd $fallbackFemaleId
    $fallbackMale = Get-RoleRowState $mainHwnd $fallbackMaleId
    $voiceIds = @($narratorVoiceId, $unknownVoiceId, $firstCharacterVoiceId, $secondCharacterVoiceId)
    $assignmentTexts = @(
        $assignments[$narratorId], $assignments[$unknownId],
        $assignments[$characterIds[0]], $assignments[$characterIds[1]]
    )

    # Both reserved fallback rows take a designed voice too: readiness requires every cast to be
    # able to fall back. The four speaking assignments remain the verdict's four distinct voices.
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step                     = 'cast-roles'
            roleRowIds               = @($roleIds)
            characterRoleIds         = @($characterIds)
            characterNames           = @($characterNames)
            narratorVoiceId          = $narratorVoiceId
            narratorAssignment       = $assignments[$narratorId]
            unknownVoiceId           = $unknownVoiceId
            unknownAssignment        = $assignments[$unknownId]
            firstVoiceId             = $firstCharacterVoiceId
            firstAssignment          = $assignments[$characterIds[0]]
            secondVoiceId            = $secondCharacterVoiceId
            secondAssignment         = $assignments[$characterIds[1]]
            voiceIds                 = $voiceIds
            assignments              = $assignmentTexts
            fallbackFemaleAssignment = if ($null -ne $fallbackFemale) { [string]$fallbackFemale.assignment } else { '' }
            fallbackMaleAssignment   = if ($null -ne $fallbackMale) { [string]$fallbackMale.assignment } else { '' }
        })

    $ready = Wait-ReadinessText $mainHwnd { param($text) $text -eq 'The cast is ready.' }
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'cast-ready'; readinessText = $ready })

    # ---- The conversion, sampled while it runs. ----
    $state = @{
        chunks = @{}; parts = @{}; providers = @()
        conversionId = ''; bookStem = ''; snapshotChunkCount = 0; reads = 0
    }
    # No pinned tool names: the OmniVoice worker is the staged runtime's python.exe, and the
    # exporter is the staged FFmpeg, so the generic python/ffmpeg sample covers both.
    $childSeen = @{}
    $poll = @{ status = ''; samples = 0 }

    # The dock opens on the Problems filter; the conversion notes are hidden until it is off.
    # Start lives on the Conversion screen; the rail moves there first.
    $null = Invoke-RailEntry $mainHwnd 'RailConversion' 'StartConvertingButton'
    Set-FilterToggle $mainHwnd 'ActivityProblemsOnly' $false
    Invoke-AppButton ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'StartConvertingButton'
    $statusText = [string](Wait-UiaCondition -Driver $driver -PollMilliseconds 150 -TimeoutSeconds 600 `
            -Description 'the OmniVoice conversion to finish' `
            -Probe {
            $lines = @(Read-ActivityDockLines $mainHwnd)
            $poll.status = @($lines | Where-Object {
                    $_ -like 'Book complete:*' -or $_ -like 'The conversion ended after*' -or
                    $_ -like 'Conversion cancelled after*' -or $_ -like '*could not be removed*'
                }) | Select-Object -Last 1
            $poll.samples++
            foreach ($tree in @(Get-ConversionTree $workParent)) {
                Read-ConversionRecord -TreePath $tree.FullName -State $state
            }
            $null = Get-SmokeChildObservation -AppDir $appDir -Seen $childSeen -PhononToolNames @()
            if (@($lines | Where-Object { $_ -like 'Exporting chapter parts:*' -or $_ -like 'Finalizing the book:*' -or
                        $_ -like 'Book finalized:*' }).Count -gt 0) {
                # One FFmpeg encode of a tiny part is short-lived; a short burst is how the export
                # children are seen rather than missed between two polls. The same burst reads the
                # record again, because a part exists only between its commit and the cleanup that
                # removes the work tree before the run reports the book complete.
                for ($sample = 0; $sample -lt 8; $sample++) {
                    Start-Sleep -Milliseconds 50
                    $null = Get-SmokeChildObservation -AppDir $appDir -Seen $childSeen -PhononToolNames @()
                    foreach ($tree in @(Get-ConversionTree $workParent)) {
                        Read-ConversionRecord -TreePath $tree.FullName -State $state
                    }
                }
            }
            if ($poll.status -like 'Book complete:*') { return $poll.status }
            if ($null -ne $poll.status) { return $poll.status }
            return $null
        } -StateOf {
            param($value)
            "status line '$($poll.status)' after $($poll.samples) sample(s), $($state.chunks.Count) chunk(s) and $($state.parts.Count) part(s) recorded"
        } -EachPoll {
            $lines = Read-AppDialogLines
            if ($null -ne $lines) { throw ('unexpected failure dialog: ' + ($lines -join ' | ')) }
        })
    $state.reads = $poll.samples

    # ---- The children the conversion started. ----
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step     = 'children'
            observed = @($childSeen.Values | Sort-Object -Property pid)
        })

    # ---- The device and runtime revision the frozen synthesis plan names. ----
    $synthesisProviders = @($state.providers)
    $synthesisDevice = ''
    $runtimeRevision = ''
    foreach ($provider in $synthesisProviders) {
        if ([string]$provider.providerId -eq 'omnivoice') {
            $synthesisDevice = [string]$provider.device
            $runtimeRevision = [string]$provider.runtimeRevision
        }
    }
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step            = 'synthesis-device'
            providerId      = 'omnivoice'
            device          = $synthesisDevice
            runtimeRevision = $runtimeRevision
            providers       = $synthesisProviders
        })

    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step               = 'conversion-status'
            statusText         = [string]$statusText
            samples            = [int]$state.reads
            conversionId       = [string]$state.conversionId
            bookStem           = [string]$state.bookStem
            snapshotChunkCount = [int]$state.snapshotChunkCount
        })

    # ---- The committed chunks and parts, as the recovery record held them. ----
    $chunks = @($state.chunks.Values | Sort-Object -Property index)
    $providers = @($chunks | ForEach-Object { [string]$_.provider } | Sort-Object -Unique)
    $containers = @($chunks | ForEach-Object { [string]$_.container } | Sort-Object -Unique)
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step       = 'committed-chunks'
            chunks     = @($chunks)
            providers  = $providers
            containers = $containers
            parts      = @($state.parts.Values | Sort-Object -Property fileName)
        })

    # ---- The one resident worker: every chunk came from this process, not one per chunk. ----
    $resident = @($childSeen.Values | Where-Object {
            [string]$_.executable -like '*\runtime\omnivoice\*'
        })
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step        = 'resident-worker'
            pids        = @($resident | ForEach-Object { [int]$_.pid })
            executables = @($resident | ForEach-Object { [string]$_.executable })
        })

    # Ghost-desktop close: UIA WindowPattern.Close() is lossy there, so post WM_CLOSE and prove
    # the window gone; the parent's exit code is the proof.
    Close-AppWindow $window
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'window-closed' })
}
