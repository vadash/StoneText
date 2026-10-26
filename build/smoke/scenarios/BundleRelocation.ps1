<#
.SYNOPSIS
    BundleRelocation: a published bundle copied to a spaced non-ASCII path, launched from a
    foreign working directory against a separate data root, completes a real whole-book run.
#>

New-SmokeScenario -Name 'BundleRelocation' -TimeoutSeconds 600 `
    -WorkerFields @('AppDir', 'DataRoot', 'BookStem', 'Cwd') `
    -Description 'Copies the publish to a spaced non-ASCII path, launches it from a foreign cwd against a separate data root, and proves a real analysis writes nothing into the application folder (no bytecode, no installs, no downloads).' `
    -Prepare {
        param($smoke)
        # The relocated application folder: spaces AND non-ASCII in one path, which is what a
        # user's "Program Files"-style or non-English folder looks like. /MIR makes the copy
        # exactly the publish tree, so the invariance claim below is about this run only.
        $appDir = Join-Path $smoke.SmokeRoot 'bundle-relocation\Stöne Böök Äpp 27'
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $appDir) | Out-Null
        Invoke-BuildRobocopy -Name 'relocated bundle staging' -ArgumentList @(
            $smoke.PublishDir, $appDir,
            '/MIR', '/NFL', '/NDL', '/NJH', '/NJS', '/NP') -DeadlineSeconds 1800
        if (-not (Test-Path (Join-Path $appDir 'runtime/booknlp/python.exe'))) {
            throw "publish output has no staged worker bundle; run build/Invoke-Checks.ps1 -Mode Publish first."
        }

        # The data root is its own spaced non-ASCII folder, deliberately NOT under the
        # application folder: nothing but the executable-adjacent config.json points at it.
        $dataRoot = Join-Path $smoke.SmokeRoot 'relocated-data\Däta Røøt 27'
        if (Test-Path -LiteralPath $dataRoot) { Remove-Item -LiteralPath $dataRoot -Recurse -Force }
        New-Item -ItemType Directory -Force -Path $dataRoot | Out-Null

        # The launch working directory is neither the application folder nor the data root.
        # It holds exactly one file, the fixture book, because the app's picker opens in the
        # launch directory and its list is virtualized: one book per folder is the readable
        # arrangement. No bundle file lives here, so a relative-path assumption in the product
        # cannot be satisfied by accident.
        $cwd = Join-Path $smoke.SmokeRoot 'neutral cwd 27'
        if (Test-Path -LiteralPath $cwd) { Remove-Item -LiteralPath $cwd -Recurse -Force }
        New-Item -ItemType Directory -Force -Path $cwd | Out-Null
        $bookInfo = Install-FixtureBook -Name 'casting-automatic.epub' -DestinationDir $cwd
        foreach ($probe in @('StoneText.exe', 'runtime/booknlp/python.exe', 'workers/booknlp/worker.py')) {
            if (Test-Path -LiteralPath (Join-Path $cwd ($probe -replace '/', '\'))) {
                throw "the launch working directory must not hold bundle files; found '$probe' in $cwd."
            }
        }

        # The only configuration input: an executable-adjacent config.json carrying the
        # absolute data root. Re-read the file so the evidence is the literal stored value,
        # not the value this script intended to write.
        Write-AppConfig -AppDir $appDir -DataRoot $dataRoot
        $config = Get-Content (Join-Path $appDir 'config.json') -Raw -Encoding UTF8 | ConvertFrom-Json
        $configDataRoot = [string]$config.data_root

        # The whole-tree state stays in the fixture (23k files); only its diff is evidence.
        $treeBefore = Get-AppTreeState -AppDir $appDir
        $tempBefore = Get-TempExecutableState

        return @{
            AppDir = $appDir; DataRoot = $dataRoot; Cwd = $cwd; BookStem = 'casting-automatic'
            Book = $bookInfo; ConfigDataRoot = $configDataRoot
            TreeBefore = $treeBefore; TempBefore = $tempBefore
        }
    } `
    -ParentFlow {
        param($smoke, $fixture)
        $appDir = $fixture.AppDir
        $dataRoot = $fixture.DataRoot
        $cwd = $fixture.Cwd
        $configDataRoot = $fixture.ConfigDataRoot

        function Test-UnderPath {
            param([string]$Child, [string]$Parent)
            $childFull = [System.IO.Path]::GetFullPath($Child).TrimEnd('\', '/')
            $parentFull = [System.IO.Path]::GetFullPath($Parent).TrimEnd('\', '/')
            return ($childFull.Equals($parentFull, [System.StringComparison]::OrdinalIgnoreCase) -or
                $childFull.StartsWith($parentFull + '\', [System.StringComparison]::OrdinalIgnoreCase))
        }
        function Test-NonAscii {
            param([string]$Text)
            foreach ($character in $Text.ToCharArray()) {
                if ([int]$character -gt 126) { return $true }
            }
            return $false
        }
        # The harness writes data_root with forward slashes; the fixture value is a backslash
        # path. Identity, not spelling, is the criterion, so both sides resolve to one
        # canonical full path before comparison (the literal values stay in the evidence).
        function Get-CanonicalPath {
            param([string]$Path)
            return [System.IO.Path]::GetFullPath(($Path -replace '/', '\')).TrimEnd('\')
        }

        # The app is started the way the harness starts every app (DOTNET_ROOT poisoned), with
        # its own AppDir and a working directory that is not the application folder.
        $app = $smoke.StartApp(@{
            AppDir = $appDir; DataRoot = $dataRoot; Tag = 'relocation-run'
            WorkingDirectory = $cwd
        })
        try {
            $job = $smoke.InvokeWorker(@{
                Scenario = 'BundleRelocation'; ProcessId = $app.Pid; TimeoutSeconds = 600
                AppDir = $appDir; DataRoot = $dataRoot; BookStem = 'casting-automatic'; Cwd = $cwd
            })
            $exitCode = $smoke.WaitExit($app, 60)

            # After the window is gone the shipped runtimes must still answer from the relocated
            # copy: the production import stack under a restricted DLL search, and FFmpeg with
            # an empty PATH so only the bundled binary can satisfy the version query.
            $runtimeProbe = Invoke-RelocationRuntimeProbe -AppDir $appDir
            $ffmpegProbe = Invoke-RelocationFfmpegProbe -AppDir $appDir

            # -B/-I must keep the copy pristine; a bytecode directory here is an application-
            # folder write and fails loudly instead of showing up only as a tree diff count.
            $bytecode = @(Get-AppBytecodePaths -AppDir $appDir)
            if ($bytecode.Count -gt 0) {
                throw ('the relocated application folder gained Python bytecode; the published copy must stay pristine: ' +
                    (@($bytecode | Select-Object -First 10) -join '; '))
            }

            $tempAfter = Get-TempExecutableState
            $newExecutables = Compare-TempExecutableState -Before $fixture.TempBefore -After $tempAfter
            $orphanPids = @(Get-WorkerPythonPids -AppDir $appDir)

            # config.json is excluded from the tree diff because the harness rewrites it (with the
            # same content) immediately before launch; the app itself must leave it alone, which
            # the recorded data_root after the run proves.
            $treeAfter = Get-AppTreeState -AppDir $appDir
            $treeDiff = Compare-AppTreeState -Before $fixture.TreeBefore -After $treeAfter -Excluded @('config.json')

            $configAfter = Get-Content (Join-Path $appDir 'config.json') -Raw -Encoding UTF8 | ConvertFrom-Json
            $dataRootAfter = [string]$configAfter.data_root

            $workerStep = Get-VerdictStep -Steps $job.steps -Name 'worker-python-running'
            $workerPidsObserved = if ($null -ne $workerStep -and $null -ne $workerStep.workers) {
                @($workerStep.workers)
            } else {
                @()
            }

            $probeStep = [ordered]@{ step = 'runtime-probe' }
            foreach ($property in @($runtimeProbe.PSObject.Properties)) {
                $probeStep[$property.Name] = $property.Value
            }

            $steps = New-EvidenceStepList
            Add-EvidenceStep -Steps $steps -Step ([ordered]@{
                step = 'relocation'
                appPath = $appDir
                appPathHasSpace = $appDir.Contains(' ')
                appPathHasNonAscii = (Test-NonAscii $appDir)
                cwd = $cwd
                cwdOutsideApp = -not (Test-UnderPath -Child $cwd -Parent $appDir)
                dataRoot = $dataRoot
                dataRootOutsideApp = -not (Test-UnderPath -Child $dataRoot -Parent $appDir)
                dataRootIsAbsolute = [System.IO.Path]::IsPathRooted($dataRoot)
                configDataRoot = $configDataRoot
                configDataRootIsAbsolute = [System.IO.Path]::IsPathRooted($configDataRoot)
                configDataRootEqualsDataRoot = ((Get-CanonicalPath $configDataRoot) -eq (Get-CanonicalPath $dataRoot))
            })
            Add-EvidenceStep -Steps $steps -Step ([ordered]@{ step = 'app-exit'; exitCode = $exitCode })
            Add-EvidenceStep -Steps $steps -Step ([ordered]@{
                step = 'worker'; ok = [bool]$job.ok; error = $job.error; steps = $job.steps
            })
            Add-EvidenceStep -Steps $steps -Step ([ordered]@{
                step = 'app-tree'
                fileCountBefore = $treeDiff.fileCountBefore
                fileCountAfter = $treeDiff.fileCountAfter
                totalBytesBefore = $treeDiff.totalBytesBefore
                totalBytesAfter = $treeDiff.totalBytesAfter
                addedFiles = @($treeDiff.addedFiles | Select-Object -First 10)
                addedFileCount = @($treeDiff.addedFiles).Count
                removedFiles = @($treeDiff.removedFiles | Select-Object -First 10)
                removedFileCount = @($treeDiff.removedFiles).Count
                changedFiles = @($treeDiff.changedFiles | Select-Object -First 10)
                changedFileCount = @($treeDiff.changedFiles).Count
                pinnedHashes = [ordered]@{ before = $fixture.TreeBefore.pinnedHashes; after = $treeAfter.pinnedHashes }
                excluded = @('config.json')
            })
            Add-EvidenceStep -Steps $steps -Step $probeStep
            Add-EvidenceStep -Steps $steps -Step ([ordered]@{
                step = 'ffmpeg-probe'
                exitCode = $ffmpegProbe.exitCode
                hasLibopus = [bool]$ffmpegProbe.hasLibopus
                versionLine = [string]$ffmpegProbe.versionLine
                pathEmptied = [bool]$ffmpegProbe.pathEmptied
            })
            Add-EvidenceStep -Steps $steps -Step ([ordered]@{
                step = 'temp-scan'
                scope = 'top-level *.exe/*.dll names per temp root (a recursive walk of a real user temp is unbounded, so it is deliberately not attempted)'
                before = @($fixture.TempBefore)
                after = @($tempAfter)
                newExecutables = @($newExecutables)
            })
            Add-EvidenceStep -Steps $steps -Step ([ordered]@{ step = 'orphan-workers'; pids = @($orphanPids) })
            Add-EvidenceStep -Steps $steps -Step ([ordered]@{
                step = 'config-after'; dataRoot = $dataRootAfter
                unchanged = ((Get-CanonicalPath $dataRootAfter) -eq (Get-CanonicalPath $configDataRoot))
            })

            $rowStep = Get-VerdictStep -Steps $job.steps -Name 'review-rows'
            return @{
                Steps  = $steps
                Report = [ordered]@{
                    book = $fixture.Book
                    appPath = $appDir
                    cwd = $cwd
                    dataRoot = $dataRoot
                    configDataRoot = $configDataRoot
                    dataRootAfter = $dataRootAfter
                    exitCode = $exitCode
                    reviewRowCount = if ($null -ne $rowStep) { @($rowStep.rows).Count } else { 0 }
                    reviewRows = if ($null -ne $rowStep) { @($rowStep.rows) } else { @() }
                    workerPidsObserved = @($workerPidsObserved)
                    orphanWorkerPids = @($orphanPids)
                    appFolderUnchanged = [ordered]@{
                        fileCountBefore = $treeDiff.fileCountBefore
                        fileCountAfter = $treeDiff.fileCountAfter
                        totalBytesBefore = $treeDiff.totalBytesBefore
                        totalBytesAfter = $treeDiff.totalBytesAfter
                        added = @($treeDiff.addedFiles)
                        removed = @($treeDiff.removedFiles)
                        changed = @($treeDiff.changedFiles)
                        excluded = @('config.json')
                    }
                    runtimeProbe = $runtimeProbe
                    ffmpegProbe = $ffmpegProbe
                    tempScan = [ordered]@{
                        scope = 'top-level *.exe/*.dll names per temp root'
                        roots = @(@($tempAfter) | ForEach-Object { [string]$_.root })
                        newExecutables = @($newExecutables)
                    }
                    network = [ordered]@{
                        exercised = $false
                        mechanism = 'kernel-enforced AppContainer block NOT exercised this run: it needs elevated ancestor traverse grants and no scenario attempts it (docs/history.md, Prerequisite: the AppContainer network block)'
                        thisRun = 'sys.addaudithook counted socket.connect/socket.getaddrinfo/urllib.Request/http.client.connect across the real import stack (recorded, not blocked); the probe ran with HF_HUB_OFFLINE=1/TRANSFORMERS_OFFLINE=1, and the worker sets the same offline flags plus HF_DATASETS_OFFLINE=1 before any transformers import; the application folder is byte-for-byte unchanged, so no first-run download landed'
                    }
                }
            }
        } finally {
            $smoke.StopApp($app)
        }
    } `
    -WorkerFlow {
        param($worker)
        $window = Get-MainWindow
        $mainHwnd = [IntPtr]$window.Current.NativeWindowHandle
        Import-EpubThroughPicker $window ([string]$worker.Job.BookStem)

        Invoke-AppButton ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) 'AnalyzeButton'
        Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'analyze-clicked' })

        # The worker the app spawns must be the relocated copy's interpreter and script: its
        # command line points into the application folder under proof. Bounded, and an absent
        # worker is recorded honestly rather than thrown (the review rows below are the proof
        # the analysis happened at all).
        $alive = Wait-UiaCondition -Driver $worker.Driver -TimeoutSeconds 120 -PollMilliseconds 500 -Optional `
            -Description 'a live worker python process whose command line points into the relocated application folder' `
            -Probe {
            $prefix = ([string]$worker.Job.AppDir).TrimEnd('\').ToLowerInvariant()
            $found = @(Get-CimInstance Win32_Process -Filter "Name = 'python.exe'" | Where-Object {
                    -not $prefix -or ($_.CommandLine -and $_.CommandLine.ToLowerInvariant().Contains($prefix))
                } | ForEach-Object { "{0}: {1}" -f $_.ProcessId, $_.CommandLine })
            if ($found.Count -eq 0) { return @() }
            return ,$found
        } -StateOf {
            param($value)
            if ($null -eq $value) { 'no worker python process' } else { "$($value.Count) worker python processes" }
        }
        $workers = if ($null -ne $alive) { @($alive) } else { @() }
        Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'worker-python-running'; workers = @($workers) })

        # The real whole-book result: the ranked review rows the analysis produced, read from
        # the live WPF list. Bounded poll at the analysis cadence, with the count in the state.
        $rowNames = Wait-UiaCondition -Driver $worker.Driver -TimeoutSeconds 420 -PollMilliseconds 2000 `
            -Description 'the review rows to appear after the relocated analysis' `
            -Probe {
            $liveWindow = [System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)
            if ($null -eq $liveWindow) { return @() }
            $names = Get-ReviewRowsOnce $liveWindow
            if ($names.Count -ge 1) { return ,$names }
            return @()
        } -StateOf {
            param($value)
            if ($null -eq $value) { 'review row count 0' } else { "review row count $($value.Count)" }
        }
        $rows = @($rowNames)
        Add-EvidenceStep -Steps $worker.Steps -Step (@{
            step = 'review-rows'; count = $rows.Count; rows = @($rows | Select-Object -First 5)
        })

        # A repair / missing-asset prompt is the failure this scenario exists to exclude, so a
        # present dialog is recorded with its text and left for the verdict to fail: throwing
        # here would lose the evidence that explains it.
        $dialog = Wait-UiaDialog -Driver $worker.Driver -TimeoutSeconds 3 -Optional
        $dialogLines = @()
        if ($null -ne $dialog) {
            $textCondition = New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                [System.Windows.Automation.ControlType]::Text)
            foreach ($text in $dialog.FindAll([System.Windows.Automation.TreeScope]::Descendants, $textCondition)) {
                $dialogLines += $text.Current.Name
            }
            Save-UiaScreenshot -Driver $worker.Driver -Element $dialog -Name 'relocation-failure-dialog'
        }
        Add-EvidenceStep -Steps $worker.Steps -Step (@{
            step = 'no-failure-dialog'; present = ($null -ne $dialog); text = ($dialogLines -join ' | ')
        })

        # The worker exits before the review is on screen in this product; proving it exited
        # also proves the rows above are a completed analysis, not an in-flight placeholder.
        Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'worker-exited'; workerGone = (Wait-WorkerPythonGone 90) })

        Save-UiaScreenshot -Driver $worker.Driver -Element ([System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)) -Name 'relocation-review-rows'
        Close-AppWindow $window
        Add-EvidenceStep -Steps $worker.Steps -Step (@{ step = 'window-closed' })
    } `
    -Verdict 'BundleRelocation'
