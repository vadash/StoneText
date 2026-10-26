<#
.SYNOPSIS
    EdgePreview: the live Edge TTS catalog, previews, cancellation, and MP3 output on the
    scenario's per-run ghost desktop.
#>

New-SmokeScenario -Name 'EdgePreview' -OptIn -TimeoutSeconds 600 `
    -WorkerFields @('AppDir', 'DataRoot', 'BookStem') `
    -Description 'Drives the real Edge TTS catalog, audible previews, cancellation, and MP3 output (needs internet and audio).' `
    -Prepare {
        param($smoke)
        $appDir = Join-Path $smoke.SmokeRoot 'edge-preview-app'
        New-Item -ItemType Directory -Force -Path $appDir | Out-Null
        Invoke-BuildRobocopy -Name 'edge preview app staging' -ArgumentList @(
            $smoke.PublishDir, $appDir,
            '/MIR', '/NFL', '/NDL', '/NJH', '/NJS', '/NP') -DeadlineSeconds 1800
        if (-not (Test-Path (Join-Path $appDir 'runtime/edge/python.exe'))) {
            throw "publish output has no staged edge worker bundle; run build/Invoke-Checks.ps1 -Mode Publish first."
        }
        $dataRoot = Join-Path $smoke.SmokeRoot 'edge-preview-data'
        if (Test-Path $dataRoot) { Remove-Item $dataRoot -Recurse -Force }
        New-Item -ItemType Directory -Force -Path $dataRoot | Out-Null
        # Any EPUB works: the casting phases need only a live import, no analysis. The
        # committed fixture tome keeps the run offline and the picker staging honest.
        $bookInfo = Install-FixtureBook -Name 'alice-tome1.epub' -DestinationDir (Join-Path $smoke.SmokeRoot 'book-launch')
        return @{
            AppDir = $appDir; DataRoot = $dataRoot; BookStem = 'alice-tome1'
            LaunchDir = (Join-Path $smoke.SmokeRoot 'book-launch'); Book = $bookInfo
        }
    } `
    -ParentFlow {
        param($smoke, $fixture)
        $appDir = $fixture.AppDir
        $dataRoot = $fixture.DataRoot

        $app = $smoke.StartApp(@{
            AppDir = $appDir; DataRoot = $dataRoot; Tag = 'edge-preview'
            WorkingDirectory = $fixture.LaunchDir
        })
        try {
            $job = $smoke.InvokeWorker(@{
                Scenario = 'EdgePreview'; ProcessId = $app.Pid; TimeoutSeconds = 600
                AppDir = $appDir; DataRoot = $dataRoot; BookStem = $fixture.BookStem
            })
            $exitCode = $smoke.WaitExit($app, 60)

            $catalogStep = Get-VerdictStep -Steps $job.steps -Name 'live-catalog'
            $deviceStep = Get-VerdictStep -Steps $job.steps -Name 'media-device'
            $cancelStep = Get-VerdictStep -Steps $job.steps -Name 'cancel-preview'
            $releaseStep = Get-VerdictStep -Steps $job.steps -Name 'release-previous-preview'
            $mp3PlaybackStep = Get-VerdictStep -Steps $job.steps -Name 'preview-b-playback'
            $wavStep = Get-VerdictStep -Steps $job.steps -Name 'wav-playback'
            $formatStep = Get-VerdictStep -Steps $job.steps -Name 'format-probe'
            $orphanPids = @(Get-WorkerPythonPids -AppDir $appDir)

            $wavAudibleSituation = if (-not [bool]$deviceStep.renderDevicePresent) {
                'no active render device present: playback proven by MediaOpened and duration only, no audible claim possible'
            } else {
                'render device present; audibility rests on the real synthesis and playback pipeline, not on peak metering (driver-dependent, often zero)'
            }

            # Observations only; the pure verdict decides the scenario.
            $steps = New-EvidenceStepList
            Add-EvidenceStep -Steps $steps -Step @{ step = 'app-exit'; exitCode = $exitCode }
            Add-EvidenceStep -Steps $steps -Step @{ step = 'worker'; ok = [bool]$job.ok; error = $job.error; steps = $job.steps }
            $reportData = [ordered]@{
                appPath = $appDir
                book = $fixture.Book
                worker = $job
                exitCode = $exitCode
                catalog = [ordered]@{
                    uiRowCount = [int]$catalogStep.uiRowCount
                    uiVoiceIds = $catalogStep.uiVoiceIds
                    workerVoiceCount = [int]$catalogStep.workerVoiceCount
                    workerAvailableCount = [int]$catalogStep.workerAvailableCount
                    sourceRevision = [string]$catalogStep.sourceRevision
                    staleNotice = [string]$catalogStep.staleNotice
                    previewSentenceSpecFixed = 'The quick brown fox jumps over the lazy dog.'
                }
                prerequisite = [ordered]@{
                    mediaDevicePresent = [bool]$deviceStep.renderDevicePresent
                    policy = 'unreachable live service or missing media device is a clearly reported prerequisite failure, never a silent pass'
                }
                cancel = [ordered]@{
                    voiceId = [string]$cancelStep.voiceId
                    aWorkerPids = $cancelStep.aWorkerPids
                    aWorkerSeen = [bool]$cancelStep.aWorkerSeen
                    aWorkerExited = [bool]$cancelStep.aWorkerExited
                    aCommittedBeforeCancelClick = [bool]$cancelStep.aCommittedBeforeCancelClick
                    aPartOrOutputLeft = [bool]$cancelStep.aPartOrOutputLeft
                    bVoiceId = [string]$cancelStep.bVoiceId
                    bCommitted = [bool]$cancelStep.bCommitted
                    filesWhenCancelQueued = $cancelStep.filesWhenCancelQueued
                    filesAfterBCancelSettled = $cancelStep.filesAfterBCancelSettled
                }
                release = [ordered]@{
                    previousVoiceId = [string]$releaseStep.previousVoiceId
                    previousFilePresent = [bool]$releaseStep.previousFilePresent
                    previousFileDeleted = [bool]$releaseStep.previousFileDeleted
                    newVoiceId = [string]$releaseStep.newVoiceId
                    newFileCommitted = [bool]$releaseStep.newFileCommitted
                    filesAfter = $releaseStep.filesAfter
                }
                playback = [ordered]@{
                    mp3 = [ordered]@{
                        voiceId = [string]$mp3PlaybackStep.voiceId
                        file = [string]$mp3PlaybackStep.file
                        bytes = [long]$mp3PlaybackStep.bytes
                    }
                    wav = [ordered]@{
                        mediaOpened = [bool]$wavStep.mediaOpened
                        durationSeconds = [double]$wavStep.durationSeconds
                        positionAdvanced = [bool]$wavStep.positionAdvanced
                        maxPositionSeconds = [double]$wavStep.maxPositionSeconds
                        mediaFailed = [string]$wavStep.mediaFailed
                        copyReleasedAfterClose = [bool]$wavStep.copyReleasedAfterClose
                        playerHost = [string]$wavStep.playerHost
                        audibleDeviceSituation = $wavAudibleSituation
                    }
                }
                format = [ordered]@{
                    method = [string]$formatStep.method
                    ffprobeStaged = [bool]$formatStep.ffprobeStaged
                    file = [string]$formatStep.file
                    bytes = [long]$formatStep.bytes
                    frames = [int]$formatStep.frames
                    durationSeconds = [double]$formatStep.durationSeconds
                    arithmeticBitrateBps = [int]$formatStep.arithmeticBitrateBps
                    headerBitrateBps = [int]$formatStep.headerBitrateBps
                    headerSampleRateHz = [int]$formatStep.headerSampleRateHz
                    headerChannelMode = [string]$formatStep.headerChannelMode
                    headerMpegVersion = [string]$formatStep.headerMpegVersion
                }
                orphanWorkerPids = @($orphanPids)
            }

            return @{ Steps = $steps; Report = $reportData }
        } finally {
            $smoke.StopApp($app)
            # The staged copy is proof scaffolding (like the asset-apps variant copies);
            # the evidence is in the report, the worker JSON, and the screenshots. Free
            # the disk immediately.
            Remove-Item $appDir -Recurse -Force -ErrorAction SilentlyContinue
        }
    } `
    -WorkerFlow {
        param($worker)
        $job = $worker.Job
        $driver = $worker.Driver
        $steps = $worker.Steps
        # Opt-in live-service scenario: real catalog fetch, real MP3 previews of the
        # fixed preview sentence, real synthesis cancellation, the close-before-delete
        # file release, PCM WAV playback through the production MediaPlayer class, and
        # the committed 24 kHz/96 kbps mono MP3 probed by frame-walk arithmetic.
        Add-Type -AssemblyName WindowsBase
        Add-Type -AssemblyName PresentationCore

        function Get-PreviewFileNames {
            param([string]$Directory)
            if (-not (Test-Path $Directory)) { return @() }
            return @(Get-ChildItem $Directory -File -ErrorAction SilentlyContinue | ForEach-Object Name)
        }

        function Find-CastingRow {
            param([IntPtr]$MainHwnd, [string]$VoiceId)
            return Find-ElementById $MainHwnd "CastingRow:$VoiceId"
        }

        function Invoke-CastingRowPlay {
            param([IntPtr]$MainHwnd, [string]$VoiceId)
            $row = Find-CastingRow $MainHwnd $VoiceId
            if ($null -eq $row) { throw "casting row not found: $VoiceId" }
            $playCondition = New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CastingRowPlay')
            $play = $row.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $playCondition)
            if ($null -eq $play) { throw "play button not found in casting row $VoiceId" }
            if (-not $play.Current.IsEnabled) { throw "play button disabled for casting row $VoiceId" }
            Invoke-UiaElement -Element $play
        }

        function Wait-ProcessIdsGone {
            param([int[]]$Ids, [int]$Seconds = 60)
            $gone = Wait-UiaCondition -Driver $driver -Description "processes $($Ids -join ', ') to exit" `
                -TimeoutSeconds $Seconds -Optional -Probe {
                @($Ids | Where-Object { Get-Process -Id $_ -ErrorAction SilentlyContinue }).Count -eq 0
            } -StateOf {
                param($value)
                if ($value) { 'processes gone' } else { 'processes still alive' }
            }
            return ($null -ne $gone)
        }

        # Edge workers only: a BookNLP analysis worker (started by a stray Analyze
        # activation) also runs python.exe under the app directory, so the preview
        # phases match on the worker script path, never on the app directory alone.
        function Get-EdgeWorkerProcesses {
            return @(Get-CimInstance Win32_Process -Filter "Name = 'python.exe'" | Where-Object {
                    $_.CommandLine -and $_.CommandLine.ToLowerInvariant().Contains('workers\edge\worker.py')
                })
        }

        # The one-shot preview worker lives only a few seconds, so the sighting poll uses
        # Get-Process (millisecond snapshots); a WMI Win32_Process query is seconds late on
        # its first call and can miss the whole lifetime. Sampling starts immediately after
        # the click, so the replacement click lands while the worker is still mid-flight.
        function Wait-EdgeWorkerAlive {
            param([string]$AppDir, [int]$Seconds = 30)
            return Wait-UiaCondition -Driver $driver -Description 'an edge worker python process' `
                -TimeoutSeconds $Seconds -PollMilliseconds 100 -Probe {
                $workers = @(Get-Process python -ErrorAction SilentlyContinue | Where-Object {
                        $_.Path -and $_.Path -like "$AppDir*"
                    })
                if ($workers.Count -eq 0) { return @() }
                return @($workers | ForEach-Object { "{0}: {1}" -f $_.Id, $_.Path })
            } -StateOf {
                param($value)
                if ($null -eq $value) { 'no edge worker process' } else { "$($value.Count) edge worker processes" }
            } -EachPoll {
                # A failed spawn surfaces as the app's preview-failure dialog; waiting on
                # past it would burn the whole phase deadline, so fail with its real text.
                $failureLines = Read-AppDialogLines
                if ($null -ne $failureLines) { throw ('preview failure dialog before any worker appeared: ' + ($failureLines -join ' | ')) }
            }
        }

        function Wait-EdgeWorkerGone {
            param([int]$Seconds = 90)
            $gone = Wait-UiaCondition -Driver $driver -Description 'the edge worker processes to exit' `
                -TimeoutSeconds $Seconds -Optional -PollMilliseconds 500 -Probe {
                (Get-EdgeWorkerProcesses).Count -eq 0
            } -StateOf {
                param($value)
                if ($value) { 'no edge worker process' } else { 'edge worker process running' }
            }
            return ($null -ne $gone)
        }

        $window = Get-MainWindow
        $mainHwnd = [IntPtr]$window.Current.NativeWindowHandle
        Save-UiaScreenshot -Driver $driver -Element $window -Name 'edge-preview-main-window'
        Import-EpubThroughPicker $window $job.BookStem

        $renderDevicePresent = [StoneTextSmoke.AudioMeter]::HasRenderDevice()
        Add-EvidenceStep -Steps $steps -Step (@{ step = 'media-device'; renderDevicePresent = $renderDevicePresent })

        # (a) Live catalog through the application's real provider path: one refresh,
        # then the rendered rows are the normalized catalog records.
        Invoke-ButtonById $mainHwnd 'CastingRefreshButton' -Seconds 60
        Add-EvidenceStep -Steps $steps -Step (@{ step = 'casting-refresh-clicked' })
        $uiVoiceIds = Wait-CastingRows $mainHwnd { param($ids) $true }
        $staleElement = ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)).FindFirst(
            [System.Windows.Automation.TreeScope]::Descendants,
            (New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CastingStaleNotice')))
        $staleNotice = if ($null -ne $staleElement) { [string]$staleElement.Current.Name } else { '' }
        Save-UiaScreenshot -Driver $driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'edge-preview-casting-rows'

        $catalogProbe = Invoke-EdgeCatalogProbe -AppDir $job.AppDir
        Add-EvidenceStep -Steps $steps -Step (@{
            step = 'live-catalog'
            uiRowCount = $uiVoiceIds.Count
            uiVoiceIds = @($uiVoiceIds | Select-Object -First 20)
            workerVoiceCount = $catalogProbe.voiceCount
            workerAvailableCount = $catalogProbe.availableCount
            sourceRevision = $catalogProbe.sourceRevision
            staleNotice = $staleNotice
        })

        $preferred = @('en-US-GuyNeural', 'en-US-AriaNeural', 'en-US-JennyNeural')
        $pool = @($preferred | Where-Object { $catalogProbe.availableShortNames -contains $_ })
        foreach ($candidate in $catalogProbe.availableShortNames) {
            if ($pool.Count -ge 3) { break }
            if ($pool -notcontains $candidate) { $pool += $candidate }
        }
        if ($pool.Count -lt 3) { throw 'catalog has fewer than three available voices for the preview phases.' }
        $voiceA = $pool[0]
        $voiceB = $pool[1]
        $voiceC = $pool[2]

        $workRoot = @(Get-ChildItem (Join-Path $job.DataRoot 'work') -Directory)[0].FullName
        $previewDir = Join-Path $workRoot 'preview'

        # (c1) Real cancellation: click A, prove A's one-shot worker is live, then click
        # B immediately so A's in-flight synthesis is cancelled through the provider's
        # real async path.
        Invoke-CastingRowPlay $mainHwnd $voiceA
        Add-EvidenceStep -Steps $steps -Step (@{ step = 'preview-a-clicked'; voiceId = $voiceA })
        $workersA = Wait-EdgeWorkerAlive -AppDir $job.AppDir
        $aPids = @($workersA | ForEach-Object { [int]($_ -replace ':.*', '') })
        Add-EvidenceStep -Steps $steps -Step (@{ step = 'preview-a-worker-running'; workers = $workersA })
        $namesWhenCancelQueued = Get-PreviewFileNames $previewDir
        Invoke-CastingRowPlay $mainHwnd $voiceB
        Add-EvidenceStep -Steps $steps -Step (@{ step = 'preview-b-clicked-immediately'; voiceId = $voiceB })

        $bFile = $null
        $namesAfterBCancelSettled = $null
        $commitState = @{ namesAfterBCancelSettled = $null }
        $bFile = Wait-UiaCondition -Driver $driver -TimeoutSeconds 120 -PollMilliseconds 100 `
            -Description "the preview B ($voiceB) MP3 commit" `
            -Probe {
            if ($null -eq $commitState.namesAfterBCancelSettled) { $commitState.namesAfterBCancelSettled = Get-PreviewFileNames $previewDir }
            $committed = @(Get-ChildItem $previewDir -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -like "preview-*-$voiceB.mp3" })
            if ($committed.Count -ge 1) { return $committed[0] }
            return $null
        } -StateOf {
            param($value)
            if ($null -eq $value) { 'no committed MP3' } else { "committed $($value.Name)" }
        } -EachPoll {
            $failureLines = Read-AppDialogLines
            if ($null -ne $failureLines) { throw ('preview failure dialog: ' + ($failureLines -join ' | ')) }
        }
        $namesAfterBCancelSettled = $commitState.namesAfterBCancelSettled
        Save-UiaScreenshot -Driver $driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'edge-preview-playing'
        Add-EvidenceStep -Steps $steps -Step (@{
            step = 'preview-b-playback'
            voiceId = $voiceB
            file = $bFile.Name
            bytes = $bFile.Length
        })

        $aWorkerExited = Wait-ProcessIdsGone $aPids 90
        $aNamesLeft = @(Get-PreviewFileNames $previewDir | Where-Object { $_ -like "preview-*-$voiceA*" })
        Add-EvidenceStep -Steps $steps -Step (@{
            step = 'cancel-preview'
            voiceId = $voiceA
            aWorkerPids = $aPids
            aWorkerSeen = $true
            aCommittedBeforeCancelClick = ((@($namesWhenCancelQueued | Where-Object { $_ -like "preview-*-$voiceA.mp3" })).Count -gt 0)
            aPartOrOutputLeft = ($aNamesLeft.Count -gt 0)
            aNamesLeft = $aNamesLeft
            aWorkerExited = $aWorkerExited
            bVoiceId = $voiceB
            bCommitted = $true
            filesWhenCancelQueued = $namesWhenCancelQueued
            filesAfterBCancelSettled = $namesAfterBCancelSettled
        })

        # (e) The committed output format: MP3 frame walk through the production
        # measurement code (worker.measure_mp3) plus a first-header parse, and exact
        # size/duration arithmetic. The later export slice stages the pinned bundled FFmpeg;
        # arrives with the Opus export slice, so the probe method is stated honestly.
        $formatProbeSource = @'
import json, os, sys
sys.path.insert(0, os.environ["SMOKE_WORKER_DIR"])
import worker
path = os.environ["SMOKE_MP3"]
frames, duration = worker.measure_mp3(path)
size = os.path.getsize(path)
header = {}
with open(path, "rb") as audio:
    data = audio.read(64 * 1024)
for index in range(len(data) - 4):
    if data[index] == 0xFF and (data[index + 1] & 0xE0) == 0xE0:
        b1, b2, b3 = data[index + 1], data[index + 2], data[index + 3]
        version = worker.MPEG_VERSION_BITS.get(str((b1 >> 3) & 0x03))
        layer = (b1 >> 1) & 0x03
        rate_index = (b2 >> 2) & 0x03
        if version and layer == 1 and rate_index != 3:
            header = {
                "mpegVersion": version,
                "bitrateBps": worker.MPEG_BITRATE_KBPS["1" if version == "1" else "2"][b2 >> 4] * 1000,
                "sampleRateHz": worker.MPEG_SAMPLE_RATES[version][rate_index],
                "channelMode": "mono" if ((b3 >> 6) & 0x03) == 3 else "stereo",
            }
        break
print(json.dumps({
    "bytes": size,
    "frames": frames,
    "durationSeconds": round(duration, 3),
    "arithmeticBitrateBps": int(size * 8 / duration) if duration > 0 else 0,
    "header": header,
}))
'@
        $formatProbe = Invoke-RuntimeProbe -RuntimeDir (Join-Path $job.AppDir 'runtime/edge') `
            -Script $formatProbeSource -ScriptName 'edge-format' `
            -Environment @{
                SMOKE_WORKER_DIR = (Join-Path $job.AppDir 'workers/edge')
                SMOKE_MP3 = $bFile.FullName
            }
        Add-EvidenceStep -Steps $steps -Step (@{
            step = 'format-probe'
            method = 'MP3 frame walk (worker.measure_mp3) plus first-header parse through the staged runtime/edge interpreter; bitrate from exact size/duration arithmetic'
            ffprobeStaged = (Test-Path (Join-Path $job.AppDir 'runtime/ffmpeg/ffprobe.exe'))
            file = $bFile.Name
            bytes = [long]$formatProbe.bytes
            frames = [int]$formatProbe.frames
            durationSeconds = [double]$formatProbe.durationSeconds
            arithmeticBitrateBps = [int]$formatProbe.arithmeticBitrateBps
            headerBitrateBps = [int]$formatProbe.header.bitrateBps
            headerSampleRateHz = [int]$formatProbe.header.sampleRateHz
            headerChannelMode = [string]$formatProbe.header.channelMode
            headerMpegVersion = [string]$formatProbe.header.mpegVersion
        })

        # (c2) Close-before-delete file release: B is playing; clicking C stops it,
        # closes the player so the file is released, deletes it, then commits C.
        $namesBeforeC = Get-PreviewFileNames $previewDir
        $bPresentBeforeC = ((@($namesBeforeC | Where-Object { $_ -like "preview-*-$voiceB.mp3" })).Count -gt 0)
        Invoke-CastingRowPlay $mainHwnd $voiceC
        Add-EvidenceStep -Steps $steps -Step (@{ step = 'preview-c-clicked'; voiceId = $voiceC; filesBefore = $namesBeforeC })
        $cFile = $null
        $bGone = $false
        $releaseState = @{ bGone = $false }
        $cFile = Wait-UiaCondition -Driver $driver -TimeoutSeconds 180 -PollMilliseconds 100 `
            -Description "preview C ($voiceC) to commit after preview B is released" `
            -Probe {
            $lateA = @(Get-PreviewFileNames $previewDir | Where-Object { $_ -like "preview-*-$voiceA.mp3" })
            if ($lateA.Count -gt 0) { throw "late commit of cancelled preview A: $($lateA -join ', ')" }
            $names = Get-PreviewFileNames $previewDir
            if ((@($names | Where-Object { $_ -like "preview-*-$voiceB.mp3" })).Count -eq 0) { $releaseState.bGone = $true }
            $committed = @(Get-ChildItem $previewDir -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -like "preview-*-$voiceC.mp3" })
            if ($committed.Count -ge 1 -and $releaseState.bGone) { return $committed[0] }
            return $null
        } -StateOf {
            param($value)
            if ($null -eq $value) { "no C commit yet, previous file deleted=$($releaseState.bGone)" } else { "committed $($value.Name)" }
        } -EachPoll {
            $failureLines = Read-AppDialogLines
            if ($null -ne $failureLines) { throw ('preview failure dialog: ' + ($failureLines -join ' | ')) }
        }
        $bGone = $releaseState.bGone
        Add-EvidenceStep -Steps $steps -Step (@{
            step = 'release-previous-preview'
            previousVoiceId = $voiceB
            previousFilePresent = $bPresentBeforeC
            previousFileDeleted = $bGone
            newVoiceId = $voiceC
            newFileCommitted = $true
            newFileBytes = $cFile.Length
            filesAfter = (Get-PreviewFileNames $previewDir)
        })

        Add-EvidenceStep -Steps $steps -Step (@{ step = 'workers-gone'; workerGone = (Wait-EdgeWorkerGone 90) })

        # Ghost-desktop close: UIA WindowPattern.Close() is lossy there (docs/history.md),
        # so post WM_CLOSE and prove the window gone; the parent's exit code is the proof.
        Close-AppWindow $window
        Add-EvidenceStep -Steps $steps -Step (@{ step = 'window-closed' })

        # (d) PCM WAV through the production player class, hosted by this smoke process:
        # the committed 24 kHz mono 16-bit fixture, MediaOpened plus positive duration,
        # position advancement while playing, and the honest audible-device situation.
        $wavFixture = Join-Path $worker.Repo 'tests/fixtures/audio/preview-fixture.wav'
        if (-not (Test-Path $wavFixture)) { throw "committed WAV fixture missing: $wavFixture" }
        $wavCopy = Join-Path $worker.SmokeTemp "preview-fixture-$PID.wav"
        Copy-Item $wavFixture $wavCopy -Force
        $script:wavOpened = $false
        $script:wavFailed = ''
        $wavPlayer = New-Object System.Windows.Media.MediaPlayer
        $wavPlayer.add_MediaOpened({ $script:wavOpened = $true })
        $wavPlayer.add_MediaFailed({ param($mediaSender, $mediaArgs) $script:wavFailed = $mediaArgs.ErrorException.Message })
        $emptyAction = [Action]{ }
        $pump = {
            [void][System.Windows.Threading.Dispatcher]::CurrentDispatcher.Invoke(
                $emptyAction, [System.Windows.Threading.DispatcherPriority]::Background)
        }
        try {
            $wavPlayer.Open((New-Object System.Uri($wavCopy)))
            [void](Wait-UiaCondition -Driver $driver -Description 'the WAV fixture to open' `
                    -TimeoutSeconds 30 -PollMilliseconds 50 -Optional -Probe {
                & $pump
                $script:wavOpened
            } -StateOf {
                param($value)
                if ($value) { 'media opened' } else { "media not opened ($script:wavFailed)" }
            })
            $wavDuration = 0.0
            if ($script:wavOpened -and $wavPlayer.NaturalDuration.HasTimeSpan) {
                $wavDuration = $wavPlayer.NaturalDuration.TimeSpan.TotalSeconds
            }
            $playState = @{ max = [TimeSpan]::Zero }
            if ($script:wavOpened) {
                $wavPlayer.Position = [TimeSpan]::Zero
                $wavPlayer.Play()
                # Bounded sampling window: the driver owns the polling and the 40 ms pace.
                [void](Wait-UiaCondition -Driver $driver -Description 'the WAV playback position sampling window' `
                        -TimeoutSeconds 3 -PollMilliseconds 40 -Optional -Probe {
                    & $pump
                    if ($wavPlayer.Position -gt $playState.max) { $playState.max = $wavPlayer.Position }
                    $false
                } -StateOf {
                    param($value)
                    "max position $($playState.max.TotalSeconds)s"
                })
                $wavPlayer.Stop()
            }
            $maxPosition = $playState.max
        } finally {
            $wavPlayer.Close()
            Remove-Item $wavCopy -Force -ErrorAction SilentlyContinue
            $script:wavCopyReleased = (-not (Test-Path $wavCopy))
        }
        Add-EvidenceStep -Steps $steps -Step (@{
            step = 'wav-playback'
            mediaOpened = $script:wavOpened
            durationSeconds = $wavDuration
            maxPositionSeconds = $maxPosition.TotalSeconds
            positionAdvanced = ($maxPosition.Ticks -gt 0)
            mediaFailed = $script:wavFailed
            copyReleasedAfterClose = $script:wavCopyReleased
            playerHost = 'smoke worker process hosting System.Windows.Media.MediaPlayer (the production preview player class)'
            fixture = 'tests/fixtures/audio/preview-fixture.wav (24 kHz mono 16-bit PCM), copied into the smoke temp'
        })
    } `
    -Verdict 'EdgePreview'
