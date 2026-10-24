<#
.SYNOPSIS
    Real-application smoke scenarios for StoneText, run entirely on an isolated Windows desktop.

.DESCRIPTION
    Scenario names, opt-in status, and descriptions are owned by the scenario registry
    (build/smoke/ScenarioRegistry.ps1): list them with -ListScenarios. -Scenario takes a
    registry name or All, which selects every non-opt-in scenario in registry order.

    Each scenario runs on a throwaway per-run desktop and writes evidence (JSON, screenshots,
    logs) under .work/scratch/smoke/evidence. The harness appends each scenario's registered
    pure verdict to its report entry and derives the exit code from the verdicts.

    ImportInteraction, EdgePreview, and CastingManual launch on the caller's default desktop
    because their OS file-picker flow needs an interactive desktop; they never take focus (the
    launcher uses SW_SHOWNOACTIVATE and a background process cannot seize the foreground), and
    the run fails if any smoke process ends up owning the user's foreground window, sampled
    before and after. The analysis scenarios and CastingAutomatic run on their per-run desktop.

    EdgePreview is opt-in: it drives the real Edge TTS service (catalog
    fetch, audible MP3 previews of the fixed preview sentence, real synthesis cancellation)
    through the staged runtime/edge worker bundle and needs internet plus an audio output
    device. It records, with honest evidence fields: catalog voice count and source revision
    (through the app's real refresh and a direct worker-protocol probe), playback started via
    the WASAPI per-session peak meter of the app process, cancellation and the close-before-
    delete file release observed in the conversion's preview folder, PCM WAV playback through
    the same MediaPlayer class hosted by the smoke, and the committed 24 kHz/96 kbps mono MP3
    output probed by MP3 frame-walk arithmetic (the repo stages no pinned ffprobe; bundled
    FFmpeg arrives with the Opus export slice).
    Analysis scenarios run the published app with its staged worker bundle on a relocated
    (spaces + non-ASCII) application path, with the current directory elsewhere, over a
    representative public-domain book (tome 1 of Project Gutenberg #11, minutes-scale on the
    big model). BookAnalysis also drives the real WPF review controls once the result
    stabilizes: it selects one row, renames it through the name editor (ValuePattern), merges
    the two top-ranked rows through the selection checkboxes, and records before/after row
    state, alias unions, ranks, action gating, screenshots, and the worker-stayed-exited proof.
    CastingManual (opt-in by name, like EdgePreview, because its real BookNLP analysis makes
    it minutes-scale) drives the manual casting screen end to end: import, real offline
    analysis, review merge, catalog refresh, narrator/unknown-speaker/character assignments,
    the reserved-voice refusal, accent-filter toggling with out-of-filter retention, the
    casting preference editor, and the outage path (stale notice, blocked readiness, retained
    choices) followed by recovery to "The cast is ready.". Its catalog is NOT the live Edge
    service: the app has no provider override seam, so the scenario stages the deterministic
    fixture worker (tests/fixtures/workers/edge_fixture_worker.py) over the bundle's
    workers/edge/worker.py in its own app copy and dispatches catalog-ok / catalog-outage
    through a per-spawn control file. The substitution is recorded in the evidence.
    CastingAutomatic (opt-in by name like CastingManual) drives the same fixture-staged
    casting screen through the engine's automatic pass over a tiny engineered two-character
    dialogue: the standing fill-count text, a fully automatic vector under the default accent
    filter, a deliberately blocked pass (Other-only accents plus a Male preference, all three
    remedies named), the restore to the wide pool, narrator takeover of an automatically held
    voice (the holder relocates immediately, every other row keeps its voice), and a recast
    that keeps manual choices fixed and repeats identically.
    The worker runs the production offline path (HF_HUB_OFFLINE=1 et al.); the
    kernel-enforced network-block proof (no-capability AppContainer) is the opt-in container
    probe listed in the registry, which needs elevated traverse grants on this repo layout (see
    AGENTS.md, "AppContainer network-block").
    App launches run with DOTNET_ROOT poisoned and DOTNET_MULTILEVEL_LOOKUP=0, proving the
    self-contained bundle starts from its bundled runtime only.

    Registry audit: neither this script nor the application reads or writes the registry. The
    Windows shell itself maintains its per-user Open/Save dialog MRU (Explorer ComDlg32 keys
    under HKCU) for every application that shows such a dialog. That is shell-owned user state
    written by the OS dialog component, not an application or tooling registry change.

    The UI Automation primitives (waits, deadline arithmetic, pattern invocation, window and
    process close waits, element screenshots) live in build/UiaDriver.ps1.
    The parent-side interop lives in build/smoke/SmokeInterop.ps1, the shared helpers and
    fixtures in build/smoke/SmokeHelpers.ps1, and the worker-side UIA helpers in
    build/smoke/WorkerDesktop.ps1; this script keeps only the shared lifecycle and
    dot-sources them.

.PARAMETER Scenario
    Scenario name from the registry, or All (the default) for every non-opt-in scenario.
    Run -ListScenarios or read build/smoke/ScenarioRegistry.ps1 for names and descriptions.

.PARAMETER ListScenarios
    Prints the registry's scenario names and descriptions, then exits 0 without touching a
    desktop or launching the application.

.EXAMPLE
    powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/smoke/Invoke-DesktopSmoke.ps1 -ListScenarios

.EXAMPLE
    powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/smoke/Invoke-DesktopSmoke.ps1 -Scenario All
#>
[CmdletBinding()]
param(
    [string]$Scenario = 'All',
    [switch]$ListScenarios,
    [string]$PublishDir,
    [string]$SmokeRoot,
    [switch]$Worker,
    [string]$WorkerJson
)

$ErrorActionPreference = 'Stop'

# The harness sets every tool environment variable before anything runs, creates the scratch
# layout, and loads the one bounded process runner. Its temp dir is already redirected when the
# Add-Type block below compiles C# through csc.exe, and every child started later inherits it;
# worker mode re-runs this whole script, so the worker's own Add-Type calls are contained too.
. (Join-Path (Split-Path -Parent $PSScriptRoot) 'BuildHarness.ps1')
. (Join-Path $PSScriptRoot 'ScenarioRegistry.ps1')

if ($ListScenarios) {
    Write-Host (Get-SmokeScenarioHelpText)
    exit 0
}

# The registry owns the name set: validate -Scenario and resolve the ordered run list before
# any Add-Type, publish check, or desktop work.
$scenarios = Get-SmokeScenarioSelection -Scenario $Scenario

$paths = Initialize-BuildHarness -EntryPoint 'smoke'
$repo = $paths.Repo
if (-not $PublishDir) { $PublishDir = Join-Path $paths.ScratchRelease 'StoneText-win-x64' }
if (-not $SmokeRoot) { $SmokeRoot = $paths.ScratchSmoke }
$evidenceDir = Join-Path $SmokeRoot 'evidence'
$smokeTemp = $paths.Temp

. (Join-Path $PSScriptRoot 'SmokeInterop.ps1')

. (Join-Path $PSScriptRoot 'SmokeHelpers.ps1')

# ---------------- Worker mode: runs ON the isolated desktop, observes and interacts. ----------------

if ($Worker) {
    $job = [System.Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($WorkerJson)) | ConvertFrom-Json
    # Validate the decoded job before any desktop type or driver exists: an undeclared or
    # missing field fails here, naming the field, instead of surfacing as a UIA timeout.
    Assert-SmokeWorkerJob -Job $job -Stage worker | Out-Null
    Add-Type -AssemblyName UIAutomationClient
    Add-Type -AssemblyName UIAutomationTypes
    Add-Type -AssemblyName System.Drawing
    $driver = New-UiaDriver -ProcessId ([int]$job.ProcessId) -TimeoutSeconds ([int]$job.TimeoutSeconds) `
        -EvidenceDirectory $evidenceDir -Root ([System.Windows.Automation.AutomationElement]::RootElement)
    $steps = New-EvidenceStepList

    . (Join-Path $PSScriptRoot 'WorkerDesktop.ps1')


    try {
        $entry = Get-SmokeScenario -Name ([string]$job.Scenario)
        $workerFlow = $entry.Record.WorkerFlow
        if ($null -eq $workerFlow) {
            throw "Smoke scenario '$($entry.Name)' has no WorkerFlow."
        }
        # The worker context: the scenario record's WorkerFlow adds evidence steps for this
        # run; Repo and SmokeTemp are the harness roots the moved flows read.
        $workerContext = @{
            Name = $entry.Name; Job = $job; Driver = $driver; Steps = $steps
            Repo = $repo; SmokeTemp = $smokeTemp
        }
        & $workerFlow $workerContext
        Write-EvidenceDocument -Path $job.ResultFile -Steps $steps
    } catch {
        Write-EvidenceDocument -Path $job.ResultFile -Steps $steps -Ok $false -Error ([string]$_)
        exit 1
    }
    exit 0
}

# ---------------- Parent mode: orchestrates scenarios and the foreground proof. ----------------

New-Item -ItemType Directory -Force -Path $evidenceDir | Out-Null
if (-not (Test-Path (Join-Path $PublishDir 'StoneText.exe'))) { throw "Publish output not found: $PublishDir" }

# One driver owns every parent-side wait and deadline from here on.
$driver = New-UiaDriver -TimeoutSeconds 600 -EvidenceDirectory $evidenceDir

# Prove the self-contained bundle starts from its bundled runtime only: point DOTNET_ROOT at a
# directory that does not exist and disable multilevel lookup; every launched child inherits this.
$env:DOTNET_ROOT = $runtimeIsolation['DOTNET_ROOT']
$env:DOTNET_ROOT_X86 = $runtimeIsolation['DOTNET_ROOT_X86']
$env:DOTNET_MULTILEVEL_LOOKUP = $runtimeIsolation['DOTNET_MULTILEVEL_LOOKUP']

$foregroundBefore = [StoneTextSmoke.Launcher]::GetForegroundWindow()
$script:smokePids = @()
$report = [ordered]@{
    started = (Get-Date).ToString('o')
    foregroundBefore = $foregroundBefore.ToInt64()
    scenarios = [ordered]@{}
}
$script:containerUsed = $false
$workerScript = $PSCommandPath

# PS 5.1's ConvertFrom-Json builds a case-insensitive PSCustomObject and rejects
# case-differing duplicate keys; the analysis result's raw pronoun counts keep
# their surface casing and legitimately hold both 'ME' and 'me'. The in-box
# JavaScriptSerializer is case-sensitive and throws on malformed JSON; exact
# duplicate keys take the last value, which the app's Dictionary-backed writer
# cannot emit.
function ConvertFrom-JsonCaseSensitive {
    param([Parameter(Mandatory = $true, ValueFromPipeline = $true)] [string]$Json)
    if (-not ('System.Web.Script.Serialization.JavaScriptSerializer' -as [type])) {
        Add-Type -AssemblyName System.Web.Extensions
    }
    $serializer = New-Object System.Web.Script.Serialization.JavaScriptSerializer
    $serializer.MaxJsonLength = [int]::MaxValue
    return $serializer.DeserializeObject($Json)
}

function Invoke-WorkerOnDesktop {
    param([hashtable]$WorkerArgs, [string]$DesktopName)
    $resultFile = Join-Path $evidenceDir ("worker-{0}-{1}.json" -f $WorkerArgs.Scenario, [Guid]::NewGuid().ToString('N'))
    $WorkerArgs.ResultFile = $resultFile
    # The parent validates the assembled job (ResultFile included) before any worker process
    # starts; the worker re-validates the decoded job at its own boundary.
    Assert-SmokeWorkerJob -Job $WorkerArgs -Stage parent | Out-Null
    $encoded = [Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes(($WorkerArgs | ConvertTo-Json -Depth 4 -Compress)))
    $powershell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File `"$workerScript`" -Worker -WorkerJson $encoded"
    $handles = [StoneTextSmoke.Launcher]::StartOnDesktop(
        $DesktopName, $powershell, $arguments, $SmokeRoot,
        (Join-Path $evidenceDir 'worker.stdout.log'),
        (Join-Path $evidenceDir 'worker.stderr.log'))
    $workerApp = @{ Handle = $handles[0]; Pid = [int]$handles[1] }
    try {
        [void](Wait-UiaProcessClosed -Driver $driver -TimeoutSeconds ([int]$WorkerArgs.TimeoutSeconds + 30) -Optional `
            -ExitCodeProbe { [StoneTextSmoke.Launcher]::ExitCode($workerApp.Handle) } `
            -Description "the UIA worker for $($WorkerArgs.Scenario) to exit")
    } finally {
        [StoneTextSmoke.Launcher]::Kill($workerApp.Handle)
        [StoneTextSmoke.Launcher]::Close($workerApp.Handle)
    }
    if (-not (Test-Path $resultFile)) { throw "UIA worker produced no result file. stderr: $(Read-Log (Join-Path $evidenceDir 'worker.stderr.log'))" }
    return (Get-Content $resultFile -Raw | ConvertFrom-Json)
}

# Writes the scenario's parent-side evidence document, then hands the same document to the
# pure verdict. The smoke computes no criterion booleans here.
function Write-ScenarioEvidence {
    param([string]$Name, $Steps)
    $path = Join-Path $evidenceDir "scenario-$Name.json"
    Write-EvidenceDocument -Path $path -Steps $Steps
    return (Get-Content $path -Raw | ConvertFrom-Json)
}

$script:scenarioVerdicts = [ordered]@{}

# The parent context handed to scenario Prepare/ParentFlow. Scenario files start and stop
# their own apps only through these methods (and the shared recorder/UIA waits); child
# process creation and handle close stay here.
$script:smokeMethodTable = @{
    StartApp = {
        param([hashtable]$Options)
        $resolved = @{
            DesktopName      = $this.DesktopName
            AppDir           = $this.PublishDir
            DataRoot         = $Options['DataRoot']
            Tag              = $Options['Tag']
            Arguments        = ''
            WorkingDirectory = ''
        }
        if ($Options.ContainsKey('DesktopName')) { $resolved['DesktopName'] = [string]$Options['DesktopName'] }
        if ($Options.ContainsKey('AppDir')) { $resolved['AppDir'] = [string]$Options['AppDir'] }
        if ($Options.ContainsKey('Arguments')) { $resolved['Arguments'] = [string]$Options['Arguments'] }
        if ($Options.ContainsKey('WorkingDirectory')) { $resolved['WorkingDirectory'] = [string]$Options['WorkingDirectory'] }
        return Start-StoneText @resolved
    }
    StopApp = { param($App) Stop-App $App }
    WaitExit = { param($App, [int]$TimeoutSeconds) return Wait-Exit -App $App -TimeoutSeconds $TimeoutSeconds }
    InvokeWorker = {
        param([hashtable]$WorkerArgs, $DesktopName = $null)
        if ($null -eq $DesktopName) { $DesktopName = $this.DesktopName }
        return Invoke-WorkerOnDesktop -WorkerArgs $WorkerArgs -DesktopName ([string]$DesktopName)
    }
    KillApp = { param($App) [System.Diagnostics.Process]::GetProcessById([int]$App.Pid).Kill() }
    ExitCode = { param($App) return [StoneTextSmoke.Launcher]::ExitCode($App.Handle) }
    CloseApp = { param($App) [StoneTextSmoke.Launcher]::Close($App.Handle) }
    ContainerSid = { return [StoneTextSmoke.Container]::SidString($this.ContainerName) }
    GrantContainerAccess = { param([string]$Sid, [string[]]$Paths) Grant-ContainerAccess -Sid $Sid -Paths $Paths }
    ProbeSockets = { param([string]$AppDir, [string]$Mode) return Invoke-SocketProbe -AppDir $AppDir -Mode $Mode }
}

foreach ($scenario in $scenarios) {
    $entry = Get-SmokeScenario -Name $scenario
    $desktopName = "StoneTextSmoke_$([Guid]::NewGuid().ToString('N').Substring(0, 12))"
    $desktopHandle = [StoneTextSmoke.Launcher]::CreateDesktop($desktopName)
    $smoke = [pscustomobject]@{
        Name              = $entry.Name
        Description       = $entry.Description
        DesktopName       = $desktopName
        SmokeRoot         = $SmokeRoot
        PublishDir        = $PublishDir
        EvidenceDirectory = $evidenceDir
        SmokeTemp         = $smokeTemp
        Driver            = $driver
        ContainerName     = $script:containerName
        ContainerUsed     = $false
    }
    foreach ($methodName in $script:smokeMethodTable.Keys) {
        $smoke | Add-Member -MemberType ScriptMethod -Name $methodName -Value $script:smokeMethodTable[$methodName]
    }
    try {
        $prepare = $entry.Record.Prepare
        $parentFlow = $entry.Record.ParentFlow
        $fixture = $null
        if ($null -ne $prepare) { $fixture = & $prepare $smoke }
        $result = & $parentFlow $smoke $fixture
        $verdict = Invoke-ScenarioVerdict -Scenario $entry.Record.Verdict `
            -Evidence (Write-ScenarioEvidence -Name $entry.Name -Steps $result.Steps)
        $script:scenarioVerdicts[$entry.Name] = $verdict
        $reportData = $result.Report
        $reportData['verdict'] = $verdict
        $report.scenarios[$entry.Name] = $reportData
    } finally {
        if ($smoke.ContainerUsed) { $script:containerUsed = $true }
        [StoneTextSmoke.Launcher]::CloseDesktopHandle($desktopHandle)
    }
}

$foregroundAfter = [StoneTextSmoke.Launcher]::GetForegroundWindow()
$report.foregroundAfter = $foregroundAfter.ToInt64()
# The user may legitimately switch windows during the run; a failure is only when a
# process launched by this smoke owns the user's foreground window.
$foregroundPid = [uint32]0
[void][StoneTextSmoke.Launcher]::GetWindowThreadProcessId($foregroundAfter, [ref]$foregroundPid)
$report.focusPreserved = ($script:smokePids -notcontains [int]$foregroundPid)
$report.finished = (Get-Date).ToString('o')

# The AppContainer profile is per-user contained state; it exists only for the smoke.
if ($script:containerUsed) {
    try { [StoneTextSmoke.Container]::DeleteProfile($script:containerName) } catch { }
}

$report | ConvertTo-Json -Depth 12 | Set-Content -Path (Join-Path $SmokeRoot 'smoke-report.json') -Encoding UTF8

Write-Host "Focus preserved: $($report.focusPreserved)"
$failed = -not $report.focusPreserved
foreach ($key in $report.scenarios.Keys) {
    # Every scenario is decided by the pure verdict it recorded; a missing verdict is a
    # named failure, never a silent pass.
    if (-not $script:scenarioVerdicts.Contains($key)) {
        throw "No verdict was recorded for scenario '$key'"
    }
    $verdict = $script:scenarioVerdicts[$key]
    Write-Host "Scenario ${key}: $(if ($verdict.Passed) { 'PASS' } else { 'FAIL' })"
    if (-not $verdict.Passed) {
        Write-Host "  failing criteria: $(@($verdict.FailedCriteria) -join ', ')"
        $failed = $true
    }
}
if ($failed) { exit 1 }
Write-Host 'All smoke scenarios passed.'
