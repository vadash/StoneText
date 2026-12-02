<#
.SYNOPSIS
    CudaFloor: the CUDA device mode reports the Phonon provider unavailable with the named
    compute-capability floor, and the same book still converts under the CPU device mode.
#>

New-SmokeScenario -Name 'CudaFloor' -OptIn -TimeoutSeconds 720 `
    -WorkerFields @('AppDir', 'DataRoot', 'BookStem', 'Phase') `
    -Description 'CUDA device mode reports the Phonon provider unavailable with the named compute-capability floor for this machine, and the same book then converts under the CPU device mode.' `
    -Prepare {
    param($smoke)
    # The same staged skeleton as MixedProviders: both provider runtimes and the analysis worker.
    # The CUDA launch below proves the floor reason only when every CUDA asset is present, so a
    # missing component must fail here by name instead of becoming a different availability
    # reason. 'mixed' serves the fixture catalog and reads its synthesize mode per one-shot spawn,
    # so the live Edge service is never exercised; the CPU conversion is Phonon-only but the
    # staged worker keeps the app copy identical between the two launches.
    $phononPin = Get-Content -LiteralPath (Join-Path $smoke.Repo 'build/phonon-manifest.json') -Raw | ConvertFrom-Json
    $bundle = [System.Collections.Generic.List[string]]::new()
    foreach ($component in @($phononPin.components)) { $bundle.Add([string]$component.staged_path) }
    $bundle.Add('runtime/booknlp/python.exe')
    $bundle.Add('runtime/ffmpeg/ffprobe.exe')
    return (New-SmokeStage -Smoke $smoke -Tag 'cuda-floor' -Book 'casting-automatic.epub' `
            -WorkerMode 'mixed' `
            -Bundle @($bundle) `
            -ExtraFiles @{
            SynthModeFile  = @{ Path = 'workers/edge/smoke-synth-mode.txt'; Value = 'synthesize-mp3' }
            SynthDelayFile = @{ Path = 'workers/edge/smoke-synth-delay-ms.txt'; Value = '0' }
        })
} `
    -ParentFlow {
    param($smoke, $fixture)
    # Two launches over the same app copy. Start-StoneText rewrites config.json on every launch,
    # so each launch runs in exactly the device mode this scenario selected; only the second
    # launch gets a data root of its own, because its conversion creates a fresh work tree.
    $capabilityJob = $null
    $conversionJob = $null

    $cudaApp = $smoke.StartApp(@{
            AppDir           = $fixture.AppDir
            DataRoot         = $fixture.DataRoot
            PhononDevice     = 'cuda'
            Tag              = 'cuda-floor-cuda'
            WorkingDirectory = $fixture.LaunchDir
        })
    try {
        $capabilityJob = $smoke.InvokeWorker(@{
                Scenario       = 'CudaFloor'
                ProcessId      = $cudaApp.Pid
                TimeoutSeconds = 180
                AppDir         = $fixture.AppDir
                DataRoot       = $fixture.DataRoot
                BookStem       = $fixture.BookStem
                Phase          = 'capability'
            })
        $cudaExit = $smoke.WaitExit($cudaApp, 60)
    } finally {
        $smoke.StopApp($cudaApp)
    }

    # The two launches get separate data roots: the CUDA launch imports the book before its
    # provider refusal, and the CPU launch then imports and converts a book of its own rather
    # than reusing another launch's unfinished work tree.
    $cpuDataRoot = Join-Path $smoke.SmokeRoot 'cuda-floor-data-cpu'
    if (Test-Path -LiteralPath $cpuDataRoot) { Remove-Item -LiteralPath $cpuDataRoot -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $cpuDataRoot | Out-Null
    $cpuApp = $smoke.StartApp(@{
            AppDir           = $fixture.AppDir
            DataRoot         = $cpuDataRoot
            PhononDevice     = 'cpu'
            Tag              = 'cuda-floor-cpu'
            WorkingDirectory = $fixture.LaunchDir
        })
    try {
        $conversionJob = $smoke.InvokeWorker(@{
                Scenario       = 'CudaFloor'
                ProcessId      = $cpuApp.Pid
                TimeoutSeconds = 600
                AppDir         = $fixture.AppDir
                DataRoot       = $fixture.DataRoot
                BookStem       = $fixture.BookStem
                Phase          = 'conversion'
            })
        $cpuExit = $smoke.WaitExit($cpuApp, 60)
    } finally {
        $smoke.StopApp($cpuApp)
    }

    # The exported parts survive the CPU launch under that launch's own data root.
    $booksRoot = Join-Path $cpuDataRoot 'books'
    $partFiles = @()
    if (Test-Path -LiteralPath $booksRoot) {
        $partFiles = @(Get-ChildItem -LiteralPath $booksRoot -File -Filter '*.opus' -Recurse -ErrorAction SilentlyContinue |
                Sort-Object -Property FullName)
    }
    $partFileNames = @($partFiles | ForEach-Object { [string]$_.Name })

    # The parent records only what it observed: each launch's exit code, the worker job as the
    # worker wrote it, and the parts on disk. Anything inside a worker's steps is judged by the
    # verdict against that worker's own step names, never projected into a new parent step.
    $capabilityOk = $false
    $capabilityError = ''
    $capabilitySteps = @()
    if ($null -ne $capabilityJob) {
        $capabilityOk = [bool]$capabilityJob.ok
        $capabilityError = [string]$capabilityJob.error
        $capabilitySteps = @($capabilityJob.steps)
    }
    $conversionOk = $false
    $conversionError = ''
    $conversionSteps = @()
    if ($null -ne $conversionJob) {
        $conversionOk = [bool]$conversionJob.ok
        $conversionError = [string]$conversionJob.error
        $conversionSteps = @($conversionJob.steps)
    }

    $steps = New-EvidenceStepList
    Add-EvidenceStep -Steps $steps -Step @{ step = 'cuda-exit'; exitCode = $cudaExit }
    Add-EvidenceStep -Steps $steps -Step @{ step = 'cuda-worker'; ok = $capabilityOk; error = $capabilityError; steps = $capabilitySteps }
    Add-EvidenceStep -Steps $steps -Step @{ step = 'cpu-exit'; exitCode = $cpuExit }
    Add-EvidenceStep -Steps $steps -Step @{ step = 'cpu-worker'; ok = $conversionOk; error = $conversionError; steps = $conversionSteps }
    Add-EvidenceStep -Steps $steps -Step @{ step = 'export'; partFileNames = $partFileNames }

    return @{
        Steps  = $steps
        Report = [ordered]@{
            cudaExitCode  = $cudaExit
            cpuExitCode   = $cpuExit
            partFileNames = $partFileNames
        }
    }
} `
    -WorkerFlow {
    param($worker)
    $job = $worker.Job
    $driver = $worker.Driver
    $steps = $worker.Steps
    $phase = [string]$job.Phase

    if ($phase -eq 'capability') {
        # The CUDA launch imports the book and refreshes the catalog. The Phonon provider's own
        # startup declaration is unavailable, so the screen names it in the catalog problem text
        # and no child is started: there is nothing to synthesize.
        $window = Get-MainWindow
        $mainHwnd = [IntPtr]$window.Current.NativeWindowHandle
        Import-EpubThroughPicker $window ([string]$job.BookStem)
        # The cast controls live on the Casting screen; the import leaves the shell on Book.
        $null = Invoke-RailEntry $mainHwnd 'RailCasting' 'CastingHeader'
        # Import is asynchronous: the refresh command turns enabled only once the imported book
        # is in the snapshot, so invoking earlier would throw instead of refreshing.
        $wait = @{ enabled = $false }
        $refreshButton = Wait-UiaCondition -Driver $driver -PollMilliseconds 200 `
            -Description 'the casting refresh button to enable after the import' `
            -Probe {
            $live = [System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)
            if ($null -eq $live) { return $null }
            $condition = New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CastingRefreshButton')
            $candidate = $live.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
            $wait.enabled = ($null -ne $candidate -and [bool]$candidate.Current.IsEnabled)
            if ($wait.enabled) { return $candidate }
            return $null
        } -StateOf {
            param($value)
            "refresh button enabled: $([bool]$value)"
        }
        Add-EvidenceStep -Steps $steps -Step (@{ step = 'casting-refresh-enabled' })
        Invoke-UiaElement -Element $refreshButton
        $reason = [string](Wait-CastingCatalogProblem $mainHwnd { param($text) $text -match 'phonon:' })
        Add-EvidenceStep -Steps $steps -Step (@{ step = 'capability-reason'; text = $reason })
        Close-AppWindow $window
        Add-EvidenceStep -Steps $steps -Step (@{ step = 'window-closed' })
        return
    }
    if ($phase -ne 'conversion') {
        throw "CudaFloor has no worker phase '$phase'; phases are 'capability' and 'conversion'."
    }

    # The CPU launch runs the production offline analysis, casts every role to a staged Phonon
    # voice, and converts the same book the CUDA launch refused.
    $appDir = [string]$job.AppDir
    $phononManifestPath = Join-Path $worker.Repo 'build/phonon-manifest.json'

    $window = Get-MainWindow
    $mainHwnd = [IntPtr]$window.Current.NativeWindowHandle
    Import-EpubThroughPicker $window ([string]$job.BookStem)
    Invoke-AppButton ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'AnalyzeButton'
    $reviewRows = Wait-ReviewRows $mainHwnd { param($all) $all.Count -ge 1 }
    $reviewNames = @($reviewRows | ForEach-Object { if ($_.parsed) { [string]$_.parsed.name } else { '' } })
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'review-rows'; count = $reviewRows.Count; names = $reviewNames })
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'analysis-worker-gone'; workerGone = (Wait-WorkerPythonGone 180) })

    # ---- The cast: every role takes a staged Phonon voice, and no fallback row is filled. ----
    # The cast controls live on the Casting screen; the analysis leaves the shell on Book.
    $null = Invoke-RailEntry $mainHwnd 'RailCasting' 'CastingHeader'
    Invoke-ButtonById $mainHwnd 'CastingRefreshButton'
    $narratorId = 'CastingRoleRow:narrator'
    $unknownId = 'CastingRoleRow:unknown-speaker'
    $fallbackIds = @('CastingRoleRow:fallback-female', 'CastingRoleRow:fallback-male')
    $specialIds = @($narratorId, $unknownId) + $fallbackIds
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
        Select-RoleRow $mainHwnd $role.Id
        [void](Wait-PickerTitle $mainHwnd $role.Title)
        Invoke-CastingRowSelect $mainHwnd $role.Voice
        # The assignment label names the provider, the catalog display name, and the metadata
        # gender; every voice below is a local Phonon voice.
        $expectedLabel = Get-PhononAssignmentLabel -AppDir $appDir -ManifestPath $phononManifestPath -VoiceId $role.Voice
        $assignments[$role.Id] = [string](Wait-RoleAssignment $mainHwnd $role.Id $expectedLabel)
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

    # ---- The conversion. ----
    $poll = @{ status = '' }
    # Start lives on the Conversion screen; the rail moves there first.
    $null = Invoke-RailEntry $mainHwnd 'RailConversion' 'StartConvertingButton'
    # The dock opens on the Problems filter; the conversion notes are hidden until it is off.
    Set-FilterToggle $mainHwnd 'ActivityProblemsOnly' $false
    Invoke-AppButton ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'StartConvertingButton'
    $statusText = [string](Wait-UiaCondition -Driver $driver -PollMilliseconds 150 -TimeoutSeconds 420 `
            -Description 'the CPU-device conversion to finish' `
            -Probe {
            $poll.status = @(Read-ActivityDockLines $mainHwnd | Where-Object {
                    $_ -like 'Book complete:*' -or $_ -like 'The conversion ended after*' -or
                    $_ -like 'Conversion cancelled after*' -or $_ -like '*could not be removed*'
                }) | Select-Object -Last 1
            if ($null -ne $poll.status) { return $poll.status }
            return $null
        } -StateOf {
            param($value)
            "status line '$($poll.status)'"
        } -EachPoll {
            $lines = Read-AppDialogLines
            if ($null -ne $lines) { throw ('unexpected failure dialog: ' + ($lines -join ' | ')) }
        })
    Add-EvidenceStep -Steps $steps -Step ([ordered]@{ step = 'conversion-status'; statusText = $statusText })
    $failureElement = Find-ElementById $mainHwnd 'ConversionFailure'
    $failureText = if ($null -ne $failureElement) { [string]$failureElement.Current.Name } else { '' }
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'conversion-failure'; failureText = $failureText })

    # Ghost-desktop close: UIA WindowPattern.Close() is lossy there, so post WM_CLOSE and prove
    # the window gone; the parent's exit code is the process proof.
    Close-AppWindow $window
    Add-EvidenceStep -Steps $steps -Step (@{ step = 'window-closed' })
} `
    -Verdict 'Invoke-CudaFloorVerdict' -Sample 'CudaFloor.json' `
    -Mutation @{ Step = 'cuda-worker'; Field = 'ok'; Value = $false; Criterion = 'cuda-worker.ok' }
