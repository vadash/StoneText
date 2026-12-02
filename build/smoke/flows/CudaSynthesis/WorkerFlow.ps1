<#
.SYNOPSIS
    CudaSynthesis worker phase: the fixture analysis over the tiny book, a cast on staged Phonon voices, and one
    conversion whose synthesis device and started children only a live run can show.
#>

<#
.SYNOPSIS
    Runs the CudaSynthesis worker flow, adding its evidence steps to $worker.Steps.

.PARAMETER worker
    The worker context: Name, Job, Driver, Steps, Repo, SmokeTemp.
#>
function Invoke-CudaSynthesisWorkerFlow {
    param($worker)
    $job = $worker.Job
    $driver = $worker.Driver
    $steps = $worker.Steps
    $appDir = [string]$job.AppDir
    $dataRoot = [string]$job.DataRoot
    $workParent = Join-Path $dataRoot 'work'
    $phononManifestPath = Join-Path $worker.Repo 'build/phonon-manifest.json'
    $phononPin = Get-Content -LiteralPath $phononManifestPath -Raw | ConvertFrom-Json
    $cudaPin = @($phononPin.components | Where-Object { [string]$_.id -eq 'cuda' }) | Select-Object -First 1
    $cudaDirectory = if ($null -ne $cudaPin) { Join-Path $appDir ([string]$cudaPin.staged_path) } else { '' }
    $phononToolNames = @(foreach ($component in @($phononPin.components)) {
            foreach ($tool in @($component.tools)) {
                [System.IO.Path]::GetFileNameWithoutExtension([string]$tool.name)
            }
        })

    # The staged CUDA component proves itself before the app does any work: the version line the
    # pin records is the one the decided runtime variant must report.
    $version = Invoke-SmokePttsVersionProbe -AppDir $appDir -ManifestPath $phononManifestPath
    $cudaComponent = @($version.components | Where-Object { [string]$_.id -eq 'cuda' }) | Select-Object -First 1
    if ($null -ne $cudaComponent) {
        Add-EvidenceStep -Steps $steps -Step ([ordered]@{
                step              = 'cuda-component'
                id                = [string]$cudaComponent.id
                directory         = [string]$cudaComponent.directory
                executablePresent = [bool]$cudaComponent.executablePresent
                toolNames         = @($cudaComponent.toolNames)
                reportedLine      = [string]$cudaComponent.reportedLine
                pinnedLine        = [string]$cudaComponent.pinnedLine
                error             = [string]$cudaComponent.error
            })
    } else {
        Add-EvidenceStep -Steps $steps -Step ([ordered]@{
                step              = 'cuda-component'
                id                = 'cuda'
                directory         = $cudaDirectory
                executablePresent = $false
                toolNames         = @()
                reportedLine      = ''
                pinnedLine        = ''
                error             = "the Phonon pin's 'cuda' component is not staged under $appDir"
            })
    }

    $window = Get-MainWindow
    $mainHwnd = [IntPtr]$window.Current.NativeWindowHandle
    # No full-window shots: the ghost desktop's frames are blank by design, so the UIA reads
    # below are this scenario's evidence of record.

    # ---- Import and the fixture analysis (no BookNLP run to observe). ----
    # The canned two-character worker answers the handshake in under a second, so there is no
    # minutes-long worker to catch alive: the stabilized Review rows are the proof the run
    # finished, and the gone-wait below still guards against a leaked worker.
    Import-EpubThroughPicker $window ([string]$job.BookStem)
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'import'; bookStem = [string]$job.BookStem })
    Invoke-AppButton ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'AnalyzeButton'
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'analyze-clicked'; analysisWorker = 'fixture' })

    $reviewRows = Wait-ReviewRows $mainHwnd { param($all) $all.Count -ge 1 }
    $reviewNames = @($reviewRows | ForEach-Object { if ($_.parsed) { [string]$_.parsed.name } else { '' } })
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'review-rows'; count = $reviewRows.Count; names = $reviewNames })
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'analysis-worker-gone'; workerGone = (Wait-WorkerPythonGone 180) })

    # ---- The cast: every role takes a staged Phonon voice. ----
    # The cast controls live on the Casting screen; the analysis leaves the shell on Book.
    $null = Invoke-RailEntry $mainHwnd 'RailCasting' 'CastingHeader'
    Invoke-ButtonById $mainHwnd 'CastingRefreshButton'
    $narratorId = 'CastingRoleRow:narrator'
    $unknownId = 'CastingRoleRow:unknown-speaker'
    $fallbackIds = @('CastingRoleRow:fallback-female', 'CastingRoleRow:fallback-male')
    $specialIds = @($narratorId, $unknownId) + $fallbackIds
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

    $narratorVoiceId = Get-PhononFallbackVoiceId -AppDir $appDir -ManifestPath $phononManifestPath -Gender 'female'
    $unknownVoiceId = Get-PhononFallbackVoiceId -AppDir $appDir -ManifestPath $phononManifestPath -Gender 'female' -Locale 'en-gb' `
        -Exclude @($narratorVoiceId)
    $firstCharacterVoiceId = Get-PhononFallbackVoiceId -AppDir $appDir -ManifestPath $phononManifestPath -Gender 'male'
    $secondCharacterVoiceId = Get-PhononFallbackVoiceId -AppDir $appDir -ManifestPath $phononManifestPath -Gender 'male' -Locale 'en-gb' `
        -Exclude @($narratorVoiceId, $unknownVoiceId, $firstCharacterVoiceId)
    $fallbackFemaleVoiceId = Get-PhononFallbackVoiceId -AppDir $appDir -ManifestPath $phononManifestPath -Gender 'female' `
        -Exclude @($narratorVoiceId, $unknownVoiceId)
    $fallbackMaleVoiceId = Get-PhononFallbackVoiceId -AppDir $appDir -ManifestPath $phononManifestPath -Gender 'male' `
        -Exclude @($firstCharacterVoiceId, $secondCharacterVoiceId)

    $assignments = @{}
    foreach ($role in @(
            @{ Id = $narratorId; Title = 'Narrator'; Voice = $narratorVoiceId },
            @{ Id = $unknownId; Title = 'Unknown speaker'; Voice = $unknownVoiceId },
            @{ Id = 'CastingRoleRow:fallback-female'; Title = 'Fallback female'; Voice = $fallbackFemaleVoiceId },
            @{ Id = 'CastingRoleRow:fallback-male'; Title = 'Fallback male'; Voice = $fallbackMaleVoiceId },
            @{ Id = $characterIds[0]; Title = $characterNames[0]; Voice = $firstCharacterVoiceId },
            @{ Id = $characterIds[1]; Title = $characterNames[1]; Voice = $secondCharacterVoiceId }
        )) {
        # The assignment label names the provider, the catalog display name, and the metadata
        # gender; every voice below is a local Phonon voice.
        $expectedLabel = Get-PhononAssignmentLabel -AppDir $appDir -ManifestPath $phononManifestPath -VoiceId $role.Voice
        $assignments[$role.Id] = Set-SmokeRoleVoice -MainHwnd $mainHwnd -RoleId $role.Id -RoleTitle $role.Title -VoiceId $role.Voice -ExpectedLabel $expectedLabel
    }

    # Both reserved fallback rows are filled with Phonon voices too: the conversion freeze
    # requires them even though a Phonon-only cast declares no fallback requirement.
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step                     = 'cast-roles'
            roleRowIds               = @($roleIds)
            characterRoleIds         = @($characterIds)
            characterNames           = @($characterNames)
            narratorVoiceId          = $narratorVoiceId
            narratorAssignment       = $assignments[$narratorId]
            unknownVoiceId           = $unknownVoiceId
            unknownAssignment        = $assignments[$unknownId]
            fallbackFemaleVoiceId    = $fallbackFemaleVoiceId
            fallbackFemaleAssignment = $assignments['CastingRoleRow:fallback-female']
            fallbackMaleVoiceId      = $fallbackMaleVoiceId
            fallbackMaleAssignment   = $assignments['CastingRoleRow:fallback-male']
            firstVoiceId             = $firstCharacterVoiceId
            firstAssignment          = $assignments[$characterIds[0]]
            secondVoiceId            = $secondCharacterVoiceId
            secondAssignment         = $assignments[$characterIds[1]]
        })

    $ready = Wait-ReadinessText $mainHwnd { param($text) $text -eq 'The cast is ready.' }
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'cast-ready'; readinessText = $ready })

    # ---- The conversion, sampled while it runs. ----
    $state = @{
        chunks = @{}; parts = @{}; providers = @()
        conversionId = ''; bookStem = ''; snapshotChunkCount = 0; reads = 0
    }
    # The staged runtime's pinned tool names drive the sampling, so a component that ships its
    # tool under another name is still observed as the verdict's ptts role.
    $childSeen = @{}
    $poll = @{ status = ''; samples = 0 }

    # The dock opens on the Problems filter; the conversion notes are hidden until it is off.
    # Start lives on the Conversion screen; the rail moves there first.
    $null = Invoke-RailEntry $mainHwnd 'RailConversion' 'StartConvertingButton'
    Set-FilterToggle $mainHwnd 'ActivityProblemsOnly' $false
    Invoke-AppButton ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'StartConvertingButton'
    $statusText = [string](Wait-UiaCondition -Driver $driver -PollMilliseconds 150 -TimeoutSeconds 420 `
            -Description 'the CUDA-device conversion to finish' `
            -Probe {
            $lines = @(Read-ActivityDockLines $mainHwnd)
            $poll.status = @($lines | Where-Object {
                    $_ -like 'Book complete:*' -or $_ -like 'The conversion ended after*' -or
                    $_ -like 'Conversion cancelled after*' -or $_ -like '*could not be removed*'
                }) | Select-Object -Last 1
            $poll.samples++
            foreach ($tree in @(Get-ConversionTree $workParent)) {
                Read-SmokeConversionRecord -TreePath $tree.FullName -State $state -CaptureProviders
            }
            $null = Get-SmokeChildObservation -AppDir $appDir -Seen $childSeen -PhononToolNames $phononToolNames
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

    # ---- The device the frozen synthesis plan names for the Phonon provider. ----
    $synthesisProviders = @($state.providers)
    $synthesisDevice = ''
    foreach ($provider in $synthesisProviders) {
        if ([string]$provider.providerId -eq 'phonon') { $synthesisDevice = [string]$provider.device }
    }
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{
            step      = 'synthesis-device'
            device    = $synthesisDevice
            providers = $synthesisProviders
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

    # Ghost-desktop close: UIA WindowPattern.Close() is lossy there, so post WM_CLOSE and prove
    # the window gone; the parent's exit code is the proof.
    Close-AppWindow $window
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'window-closed' })
}
