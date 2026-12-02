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

    Every scenario runs its app and worker on that scenario's per-run desktop, so no smoke
    window ever appears on the user's desktop and scenarios cannot choose a desktop. The run
    still fails if any smoke process ends up owning the user's foreground window, sampled
    before and after.

    EdgePreview is opt-in: it drives the real Edge TTS service (catalog
    fetch, audible MP3 previews of the fixed preview sentence, real synthesis cancellation)
    through the staged runtime/edge worker bundle and needs internet plus an audio output
    device. Its preview speech and the committed 440 Hz WAV fixture are audible on the
    default audio device even though the windows live on the ghost desktop: the desktop
    hides windows and input, not sound. It records, with honest evidence fields: catalog voice count and source revision
    (through the app's real refresh and a direct worker-protocol probe), playback started via
    the WASAPI per-session peak meter of the app process, cancellation and the close-before-
    delete file release observed in the conversion's preview folder, the production preview
    player decoding the committed fixture with the bundled FFmpeg and playing it on the
    wave-output device, and the committed 24 kHz/96 kbps mono MP3
    output probed by MP3 frame-walk arithmetic (the export slice stages the pinned FFmpeg pair
    under runtime/ffmpeg, so newer scenarios probe with that bundled FFprobe).
    Analysis scenarios run the published app with its staged worker bundle on a relocated
    (spaces + non-ASCII) application path, with the current directory elsewhere, over a
    representative public-domain book (tome 1 of Project Gutenberg #11, minutes-scale on the
    big model). BookAnalysis also drives the real WPF review controls once the result
    stabilizes: it selects one row, renames it through the name editor (ValuePattern), merges
    the two top-ranked rows through the selection checkboxes, and records before/after row
    state, alias unions, ranks, action gating, screenshots, and the worker-stayed-exited proof.
    The same run reads the Activity dock's UIA surface: the dock, the toggle, the state, the row
    list, and the Copy button. It also reads the live worker-load gauge while the offline analysis
    runs and its cleared settled state, the rail's unnumbered Carry-over entry beside markers 1 to
    4, and the fixture-served conversion's completion receipt naming the resolved output folder
    with its two buttons. BookAnalysis and AnalysisInterrupt are opt-in by name.
    CastingManual (opt-in by name, like EdgePreview, because its real BookNLP analysis makes
    it minutes-scale) drives the manual casting screen end to end: import, real offline
    analysis, review merge, catalog refresh, the assignment modal (one row per character in
    the frozen order; its Assign button retargets the picker and closes the window),
    narrator/unknown-speaker/character assignments landed through the picker, the
    reserved-voice refusal, accent-filter toggling with out-of-filter retention, the casting
    preference editor, and an outage refresh that keeps the held catalog: every assignment
    and the ready verdict survive it unchanged, with no notice and no dialog, and the
    successful refresh after it changes nothing either. Its catalog is NOT the live Edge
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
    MixedProviders (opt-in by name like the other casting scenarios) casts one book across
    both providers in a single run: the same fixture-staged catalog puts the narrator and one
    character on the fixture Edge worker while the unknown speaker, that character's partner
    and both reserved fallback rows take staged Phonon voices, so the conversion produces Edge
    MP3 and Phonon WAV chunks in one book. It records the staged runtime's ptts --version line
    and pinned assets, the committed chunk set, every exported part's own container probe and
    non-empty audio, the observed speech and export children's real scheduling class while the
    host stayed out of it, and the network state.
    The worker runs the production offline path (HF_HUB_OFFLINE=1 et al.). Kernel-enforced
    network denial needs elevated ancestor traverse grants on this layout, so no scenario
    attempts it (docs/agents/smoke.md, Honesty fields); the analysis scenarios record the
    block as unexercised. App launches run with DOTNET_ROOT poisoned and
    DOTNET_MULTILEVEL_LOOKUP=0, proving the self-contained bundle starts from its bundled runtime only.

    Registry audit: neither this script nor the application reads or writes the registry. The
    Windows shell itself maintains its per-user Open/Save dialog MRU (Explorer ComDlg32 keys
    under HKCU) for every application that shows such a dialog. That is shell-owned user state
    written by the OS dialog component, not an application or tooling registry change.

    The UI Automation primitives (waits, deadline arithmetic, pattern invocation, window and
    process close waits, element screenshots) live in build/core/UiaDriver.ps1.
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
    pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/smoke/Invoke-DesktopSmoke.ps1 -ListScenarios

.EXAMPLE
    pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/smoke/Invoke-DesktopSmoke.ps1 -Scenario All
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

# The build environment sets every tool environment variable before anything runs, creates the
# scratch layout, and loads the one bounded process runner. Its temp dir is already redirected
# when the Add-Type blocks below compile, and every child started later inherits it; worker mode
# re-runs this whole script, so the worker's own Add-Type calls are contained too.
. (Join-Path (Split-Path -Parent $PSScriptRoot) 'BuildKit.ps1')
# The registry validates every scenario record against the verdict seam, so the seam loads first.
if (-not (Get-Command Assert-VerdictScenarioRecord -ErrorAction SilentlyContinue)) {
    . (Join-Path (Split-Path -Parent $PSScriptRoot) 'core/Verdicts.ps1')
}
. (Join-Path $PSScriptRoot 'ScenarioRegistry.ps1')

if ($ListScenarios) {
    Write-Host (Get-SmokeScenarioHelpText)
    exit 0
}

# The registry owns the name set: validate -Scenario and resolve the ordered run list before
# any Add-Type, publish check, or desktop work.
$scenarios = @(Get-SmokeScenarioSelection -Scenario $Scenario)

$paths = Initialize-BuildEnv -EntryPoint 'smoke'
$repo = $paths.Repo
if (-not $PublishDir) {
    $PublishDir = Join-Path $paths.Portable $script:BuildPortableFolder
}
if (-not $SmokeRoot) { $SmokeRoot = Join-Path $paths.Scratch 'smoke' }
$evidenceRoot = Join-Path $SmokeRoot 'evidence'
$evidenceDir = $evidenceRoot
if (-not $Worker) {
    # One evidence directory per invocation: earlier runs leave nothing behind, so a run's
    # JSON, screenshots, and logs are exactly this invocation's. The worker skips this: it
    # re-runs this head and takes its directory from the result file the parent assigned.
    if (Test-Path -LiteralPath $evidenceRoot) { Remove-Item -LiteralPath $evidenceRoot -Recurse -Force }
    $runId = '{0:yyyyMMdd-HHmmss}-{1}' -f [DateTime]::UtcNow, ([Guid]::NewGuid().ToString('N').Substring(0, 8))
    $evidenceDir = Join-Path $evidenceRoot $runId
}
$smokeTemp = $paths.Temp

# One bundle copy per scenario is large: a passing scenario in a multi-scenario run leaves its
# app copy and data roots under the smoke root. Remove everything except the evidence directory
# so the next scenario starts clean and only one copy is on disk at a time. A failing scenario
# keeps its scratch for diagnosis.
function Remove-ScenarioScratch {
    if (-not (Test-Path -LiteralPath $SmokeRoot)) { return }
    foreach ($item in @(Get-ChildItem -LiteralPath $SmokeRoot -Force)) {
        if ($item.Name -eq 'evidence') { continue }
        Remove-Item -LiteralPath $item.FullName -Recurse -Force -ErrorAction SilentlyContinue
    }
}

. (Join-Path $PSScriptRoot 'SmokeInterop.ps1')

. (Join-Path $PSScriptRoot 'SmokeHelpers.ps1')

# ---------------- Worker mode: runs ON the isolated desktop, observes and interacts. ----------------

if ($Worker) {
    $job = [System.Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($WorkerJson)) | ConvertFrom-Json
    # Validate the decoded job before any desktop type or driver exists: an undeclared or
    # missing field fails here, naming the field, instead of surfacing as a UIA timeout.
    Assert-SmokeWorkerJob -Job $job -Stage worker | Out-Null
    # The worker shares the parent's run directory through the assigned result file.
    $evidenceDir = Split-Path -Parent ([string]$job.ResultFile)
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
        Write-EvidenceDocument -Path $job.ResultFile -Steps $steps -Ok $false -ErrorText (([string]$_) + [Environment]::NewLine + $_.ScriptStackTrace)
        exit 1
    }
    exit 0
}

# ---------------- Parent mode: orchestrates scenarios and the foreground proof. ----------------

New-Item -ItemType Directory -Force -Path $evidenceDir | Out-Null
if (-not (Test-Path (Join-Path $PublishDir 'StoneText.exe'))) { throw "Publish output not found: $PublishDir" }

# The provider probes are bounded-child readers, not UIA helpers: a parent flow queries the
# machine itself (the GPU facts a CUDA scenario records), so this part loads in parent mode too.
. (Join-Path $PSScriptRoot 'desktop/Providers.ps1')

# One driver owns every parent-side wait and deadline from here on.
$driver = New-UiaDriver -TimeoutSeconds 600 -EvidenceDirectory $evidenceDir

# Prove the self-contained bundle starts from its bundled runtime only: point DOTNET_ROOT at a
# directory that does not exist and disable multilevel lookup; every launched child inherits this.
$isolation = Get-RuntimeIsolationEnvironment
$env:DOTNET_ROOT = $isolation['DOTNET_ROOT']
$env:DOTNET_ROOT_X86 = $isolation['DOTNET_ROOT_X86']
$env:DOTNET_MULTILEVEL_LOOKUP = $isolation['DOTNET_MULTILEVEL_LOOKUP']

$foregroundBefore = [StoneTextSmoke.Launcher]::GetForegroundWindow()
$script:smokePids = @()
$report = [ordered]@{
    started          = (Get-Date).ToString('o')
    foregroundBefore = $foregroundBefore.ToInt64()
    scenarios        = [ordered]@{}
}
$workerScript = $PSCommandPath

# ConvertFrom-Json builds a case-insensitive object and rejects case-differing
# duplicate keys; the analysis result's raw pronoun counts keep their surface
# casing and legitimately hold both 'ME' and 'me'. JsonDocument is case-sensitive
# (it holds every property, so a duplicate of an exact key takes the last value,
# which the app's Dictionary-backed writer cannot emit) and throws on malformed
# JSON. The old System.Web JavaScriptSerializer is gone: this host's System.Web
# facade cannot load WebResourceAttribute, so the type never resolves. Objects
# become Dictionary[string, object] with the ordinal comparer, the shape that
# serializer returned: a plain @{} is case-insensitive and would collapse 'ME'
# onto 'me' -- the exact collision this reader exists to avoid.
function ConvertFrom-JsonCaseSensitive {
    param([Parameter(Mandatory = $true, ValueFromPipeline = $true)] [string]$Json)
    process {
        function ConvertFrom-JsonElement {
            param([System.Text.Json.JsonElement]$Element)
            switch ($Element.ValueKind) {
                'Object' {
                    $map = [System.Collections.Generic.Dictionary[string, object]]::new([System.StringComparer]::Ordinal)
                    foreach ($property in $Element.EnumerateObject()) {
                        $map[$property.Name] = ConvertFrom-JsonElement -Element $property.Value
                    }
                    return $map
                }
                'Array' {
                    $items = [System.Collections.Generic.List[object]]::new()
                    foreach ($item in $Element.EnumerateArray()) {
                        $items.Add((ConvertFrom-JsonElement -Element $item))
                    }
                    # The comma keeps an empty or one-item array an array through the pipeline.
                    return , $items.ToArray()
                }
                'String' { return $Element.GetString() }
                'Number' {
                    $integral = [long]0
                    if ($Element.TryGetInt64([ref]$integral)) { return $integral }
                    return $Element.GetDouble()
                }
                'True' { return $true }
                'False' { return $false }
                default { return $null }
            }
        }
        $document = [System.Text.Json.JsonDocument]::Parse($Json)
        try {
            return ConvertFrom-JsonElement -Element $document.RootElement
        } finally {
            $document.Dispose()
        }
    }
}

function Invoke-WorkerOnDesktop {
    param([hashtable]$WorkerArgs, [string]$DesktopName)
    $resultFile = Join-Path $evidenceDir ("worker-{0}-{1}.json" -f $WorkerArgs.Scenario, [Guid]::NewGuid().ToString('N'))
    $WorkerArgs.ResultFile = $resultFile
    # The parent validates the assembled job (ResultFile included) before any worker process
    # starts; the worker re-validates the decoded job at its own boundary.
    Assert-SmokeWorkerJob -Job $WorkerArgs -Stage parent | Out-Null
    $encoded = [Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes(($WorkerArgs | ConvertTo-Json -Depth 4 -Compress)))
    # The worker is a child process because it must run on the isolated desktop, so it starts
    # from this host's own executable rather than a version-specific path.
    $powershell = Get-PowerShellHostPath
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
    StartApp     = {
        param([hashtable]$Options)
        $resolved = @{
            DesktopName      = $this.DesktopName
            AppDir           = $this.PublishDir
            DataRoot         = $Options['DataRoot']
            Tag              = $Options['Tag']
            Arguments        = ''
            WorkingDirectory = ''
            PhononDevice     = 'cpu'
        }
        if ($Options.ContainsKey('AppDir')) { $resolved['AppDir'] = [string]$Options['AppDir'] }
        if ($Options.ContainsKey('Arguments')) { $resolved['Arguments'] = [string]$Options['Arguments'] }
        if ($Options.ContainsKey('WorkingDirectory')) { $resolved['WorkingDirectory'] = [string]$Options['WorkingDirectory'] }
        if ($Options.ContainsKey('PhononDevice')) { $resolved['PhononDevice'] = [string]$Options['PhononDevice'] }
        return Start-StoneText @resolved
    }
    StopApp      = { param($App) Stop-App $App }
    WaitExit     = { param($App, [int]$TimeoutSeconds) return Wait-Exit -App $App -TimeoutSeconds $TimeoutSeconds }
    InvokeWorker = {
        param([hashtable]$WorkerArgs)
        return Invoke-WorkerOnDesktop -WorkerArgs $WorkerArgs -DesktopName ([string]$this.DesktopName)
    }
    KillApp      = { param($App) [System.Diagnostics.Process]::GetProcessById([int]$App.Pid).Kill() }
    ExitCode     = { param($App) return [StoneTextSmoke.Launcher]::ExitCode($App.Handle) }
    CloseApp     = { param($App) [StoneTextSmoke.Launcher]::Close($App.Handle) }
}

# Start-StoneText rewrites the bundle's config.json in place (data_root points at the
# run's scratch root), so snapshot it before the first scenario and give it back after
# the last: the harness leaves the portable bundle config exactly as it found it.
$portableConfigPath = Join-Path $PublishDir 'config.json'
$portableConfigExisted = Test-Path -LiteralPath $portableConfigPath -PathType Leaf
$portableConfigBackup = $null
$portableConfigWasDirt = $false
if ($portableConfigExisted) {
    $portableConfigBackup = [System.IO.File]::ReadAllBytes($portableConfigPath)
    try {
        $beforeRoot = [string](([System.Text.Encoding]::UTF8.GetString($portableConfigBackup) | ConvertFrom-Json).data_root)
        $beforeKey = Get-DataRootKey $beforeRoot
        # Dirt is any data_root under a smoke scratch root: the current SmokeRoot prefix
        # plus the 'scratch/smoke' segment, which also catches stale dirt from an older
        # work/scratch layout after the tree moved to .work/scratch. A stale absolute
        # root breaks the next portable launch, so it heals to the repo default here.
        if ($beforeRoot -ne '' -and ($beforeKey.StartsWith((Get-DataRootKey $SmokeRoot) + '/', [System.StringComparison]::OrdinalIgnoreCase) -or $beforeKey -like '*scratch/smoke/*')) {
            $portableConfigWasDirt = $true
        }
    } catch {
    }
}
function Restore-PortableConfig {
    if ($portableConfigExisted -and -not $portableConfigWasDirt) {
        [System.IO.File]::WriteAllBytes($portableConfigPath, $portableConfigBackup)
    } elseif ($portableConfigWasDirt) {
        $pristine = Join-Path $repo 'src/StoneText.App/config.json'
        if (Test-Path -LiteralPath $pristine -PathType Leaf) {
            Copy-Item -LiteralPath $pristine -Destination $portableConfigPath -Force
            Write-Warning "portable config.json pointed into a previous smoke root; reset it to the repo default."
        }
    } elseif (Test-Path -LiteralPath $portableConfigPath -PathType Leaf) {
        Remove-Item -LiteralPath $portableConfigPath -Force
    }
}
try {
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
        Repo              = $repo
        Driver            = $driver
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
        $verdict = Invoke-ScenarioVerdict -Scenario $entry.Name `
            -Evidence (Write-ScenarioEvidence -Name $entry.Name -Steps $result.Steps)
        $script:scenarioVerdicts[$entry.Name] = $verdict
        $reportData = $result.Report
        $reportData['verdict'] = $verdict
        $report.scenarios[$entry.Name] = $reportData
        # A passing scenario in a multi-scenario run leaves its full bundle copy behind; clean it
        # before the next one so the disk holds a single copy. The evidence directory survives.
        if ($verdict.Passed -and $scenario -ne $scenarios[-1]) { Remove-ScenarioScratch }
    } finally {
        [StoneTextSmoke.Launcher]::CloseDesktopHandle($desktopHandle)
    }
}
} finally {
    Restore-PortableConfig
}

$foregroundAfter = [StoneTextSmoke.Launcher]::GetForegroundWindow()
$report.foregroundAfter = $foregroundAfter.ToInt64()
# The user may legitimately switch windows during the run; a failure is only when a
# process launched by this smoke owns the user's foreground window.
$foregroundPid = [uint32]0
[void][StoneTextSmoke.Launcher]::GetWindowThreadProcessId($foregroundAfter, [ref]$foregroundPid)
$report.focusPreserved = ($script:smokePids -notcontains [int]$foregroundPid)
$report.finished = (Get-Date).ToString('o')

$report | ConvertTo-Json -Depth 12 | Set-Content -Path (Join-Path $evidenceDir 'smoke-report.json') -Encoding UTF8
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
