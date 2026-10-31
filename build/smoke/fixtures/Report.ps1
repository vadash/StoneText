# ---------------- Run lifecycle and report. ----------------

<#
.SYNOPSIS
    Launches the scenario app, runs its one worker job, waits for the app to exit, records the
    shared evidence skeleton, and returns the run report the parent flow extends.

.DESCRIPTION
    Every desktop-smoke parent flow performs the same lifecycle: launch the staged app copy on
    the scenario's ghost desktop, dispatch the one worker job, wait for the app to exit, record
    the app exit and the worker job as recorded, and free the app copy afterwards. Only the
    observations differ, so this helper is that sequence once and a parent flow declares its own
    steps and report facts and nothing else.

    The worker-job timeout is the scenario record's TimeoutSeconds, the same value that bounds
    the worker process at dispatch. The parent-side app-exit wait stays the flow's choice.

    The isolation block is written here for every scenario that uses the helper. A context
    without a desktop name is refused before anything launches, because the launch would fall
    back to the user's desktop and the run would silently stop being isolated.

    The staged app copy is removed after the app is stopped unless -KeepAppDir, because a flow
    that observes the run tree (the recovery flow's damaged work tree, the mixed-provider
    control files) needs it to outlive the run.

.PARAMETER Smoke
    The scenario parent context.

.PARAMETER Fixture
    The staged fixture map: AppDir, DataRoot, BookStem, LaunchDir, Book, and the scenario's own
    control-file keys.

.PARAMETER Name
    Registry scenario name. It is the worker job's Scenario, and the default Tag derives from it.

.PARAMETER Tag
    Launch tag naming the app copy in the evidence logs; defaults to the kebab-case scenario name.

.PARAMETER WaitSeconds
    How long the parent waits for the app to exit after the worker job returns.

.PARAMETER WorkerFields
    The scenario's own worker job fields, merged over the shared Scenario, ProcessId,
    TimeoutSeconds, AppDir, DataRoot, and BookStem.

.PARAMETER WorkerStepName
    Name of the evidence step carrying the worker job as recorded.

.PARAMETER ExitStepName
    Name of the evidence step carrying the app exit code.

.PARAMETER ExitStepFields
    Extra fields for the app-exit step, merged over its step name and exit code.

.PARAMETER KeepAppDir
    Keep the staged app copy after the app is stopped.

.PARAMETER NoReport
    Record the evidence steps but return no report, for a run that will not be the scenario's
    report (the first of two app runs).

.PARAMETER PhononDevice
    The Phonon device mode written into the launched app's config; 'cpu' unless a scenario needs
    the CUDA variant.

.PARAMETER Steps
    An existing evidence step list to append to; a new one is created when omitted.

.OUTPUT
    Hashtable with Steps (the list as appended), Report (the ordered report, or $null with
    -NoReport), ExitCode, Job, OrphanPids, and AppDir.
#>
function Invoke-SmokeReport {
    param(
        [Parameter(Mandatory)] $Smoke,
        [Parameter(Mandatory)] $Fixture,
        [Parameter(Mandatory)] [string]$Name,
        [string]$Tag,
        [int]$WaitSeconds = 60,
        [hashtable]$WorkerFields = @{},
        [string]$WorkerStepName = 'worker',
        [string]$ExitStepName = 'app-exit',
        [hashtable]$ExitStepFields = @{},
        [switch]$KeepAppDir,
        [switch]$NoReport,
        [string]$PhononDevice = 'cpu',
        $Steps
    )

    if ([string]::IsNullOrWhiteSpace([string]$Smoke.DesktopName)) {
        throw "Smoke scenario '$Name' has no ghost desktop: the parent context must supply DesktopName for the isolation evidence."
    }
    if (-not $Tag) {
        $Tag = ($Name -creplace '(?<=[a-z0-9])([A-Z])', '-$1').ToLowerInvariant()
    }
    if ($null -eq $Steps) { $Steps = New-EvidenceStepList }
    $appDir = $Fixture.AppDir
    $timeoutSeconds = [int](Get-SmokeScenario -Name $Name).TimeoutSeconds

    $app = $Smoke.StartApp(@{
            AppDir = $appDir; DataRoot = $Fixture.DataRoot; Tag = $Tag
            WorkingDirectory = $Fixture.LaunchDir; PhononDevice = $PhononDevice
        })
    try {
        $workerArgs = @{
            Scenario = $Name; ProcessId = $app.Pid; TimeoutSeconds = $timeoutSeconds
            AppDir = $appDir; DataRoot = $Fixture.DataRoot; BookStem = $Fixture.BookStem
        }
        foreach ($key in $WorkerFields.Keys) { $workerArgs[$key] = $WorkerFields[$key] }
        $job = $Smoke.InvokeWorker($workerArgs)
        $exitCode = $Smoke.WaitExit($app, $WaitSeconds)
        $orphanPids = @(Get-WorkerPythonPids -AppDir $appDir)

        $exitStep = [ordered]@{ step = $ExitStepName; exitCode = $exitCode }
        foreach ($key in $ExitStepFields.Keys) { $exitStep[$key] = $ExitStepFields[$key] }
        Add-EvidenceStep -Steps $Steps -Step $exitStep
        Add-EvidenceStep -Steps $Steps -Step @{
            step = $WorkerStepName; ok = [bool]$job.ok; error = $job.error; steps = $job.steps
        }

        $reportData = $null
        if (-not $NoReport) {
            $reportData = [ordered]@{
                book             = $Fixture.Book
                appPath          = $appDir
                release          = [ordered]@{
                    stoneTextDllLastWriteUtc = (Get-Item (Join-Path $Smoke.PublishDir 'StoneText.dll')).LastWriteTimeUtc.ToString('o')
                }
                worker           = $job
                exitCode         = $exitCode
                isolation        = [ordered]@{
                    ghostDesktop = $Smoke.DesktopName
                    mechanism    = 'the app and the UIA driver both start on the scenario''s per-run win32 desktop (CreateProcessW lpDesktop), so user focus, input, and alt-tab cannot reach the run and the run cannot steal focus'
                    screenshots  = 'captured by the driver from inside the ghost desktop; a headless desktop can yield black frames, so the JSON steps are the evidence of record'
                }
                orphanWorkerPids = @($orphanPids)
            }
        }

        return @{
            Steps      = $Steps
            Report     = $reportData
            ExitCode   = $exitCode
            Job        = $job
            OrphanPids = @($orphanPids)
            AppDir     = $appDir
        }
    } finally {
        $Smoke.StopApp($app)
        if (-not $KeepAppDir) {
            Remove-Item $appDir -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}
