<#
.SYNOPSIS
    One pure verdict seam for the desktop-smoke scenarios.

.DESCRIPTION
    Each smoke scenario writes one evidence document and this module decides it. A verdict
    is a pure function of that document: no file reads, no child processes, no UI Automation,
    no application, no network. The smoke, the fast check suite, and the self-test all call
    the same Invoke-ScenarioVerdict, so a scenario cannot pass one path and fail another.

    Evidence-document shape (exactly what build/EvidenceRecorder.ps1 writes):
        {
          "ok": true,                     # omitted error only on success
          "error": "<worker failure>",    # optional
          "steps": [                      # named observation steps, ordered
            { "step": "<name>", ...fields }
          ]
        }
    A step is matched by its case-insensitive `step` name. A missing step is never an
    exception: every criterion that reads it is listed as failed. A malformed document
    (null, or no `steps` property) yields the single failed criterion `evidence.steps`.

    Every failed criterion is listed as `<step>.<field>` for direct evidence checks; a
    derived comparison names the step/fields it reads (for example
    `review-edits.merge.countSumPreserved`). All failures are collected; nothing is
    short-circuited.

    Committed samples live under build/smoke/samples and are loaded by
    Invoke-VerdictSuite / Invoke-VerdictsSelfTest. Provenance is deliberately explicit:
      - ConfigFailure, SecondCopy, CrashRelease, ImportInteraction: captured from live
        smoke runs in this environment after the verdict migration; each file is the exact
        scenario-<Name>.json document that run wrote. The ImportInteraction capture is a
        passing run on the scenario's per-run ghost desktop (its edge-row probe is scoped to
        the chapter rows: the 12-spine fixture renders the first five and last five); the
        check suite loads the capture but never reruns the scenario, which needs a publish
      - ContainerProbe: DERIVED, not a live recording. It is not runnable here: the
        AppContainer launch needs elevated traverse grants on this repository's ancestor
        chain (AGENTS.md, "AppContainer network-block"). The sample mirrors the raw
        socket-probe shape Invoke-SocketProbe records.
      - BookAnalysis, AnalysisAssets, AnalysisInterrupt: DERIVED, not live recordings.
        A real run is minutes-scale (BookNLP big model, worker bundle, model checkpoints),
        so these mirror the exact step/field contract the scenario and worker code record,
        including the application's shipped failure texts for AnalysisAssets ('Missing
        worker bundle assets', and the manifest-pin hash mismatch 'has sha256 ...; the
        manifest pins ...' for corrupt content).
      - EdgePreview: DERIVED, not a live recording. It is not run here: the scenario's
        prerequisites are a reachable live Edge TTS service and an audio render device, and
        neither is exercised in this environment. The committed sample mirrors the exact
        worker step contract in build/smoke/Invoke-DesktopSmoke.ps1 (catalog probe,
        cancellation, release, playback, format probe) plus the parent observations the
        scenario records (app exit code, orphan-worker pids).
      - CastingManual, CastingAutomatic: DERIVED, not live recordings. Each needs a real
        BookNLP analysis of minutes-scale before the casting controls become reachable, so
        neither runs here. The samples mirror the exact worker step/field contract and the
        parent observations (app exit code, orphan worker pids, staged fixture-catalog
        presence), including the fixture worker's staged-over-the-bundle arrangement.
      - ConversionRecovery: LIVE recording, captured from a passing run in this environment
        (`-Scenario ConversionRecovery`, 2026-10-25). The file is the exact
        scenario-ConversionRecovery.json that run wrote. The run needs a publish directory
        and a real offline analysis, so the check suite loads the capture and never reruns
        the scenario. Its catalog and synthesis are the deterministic fixture worker staged
        over the bundle worker (the live Edge service was not exercised); its analysis is the
        real bundled BookNLP worker offline.
      - BundleRelocation: LIVE recording, captured from a passing run in this environment
        (`-Scenario BundleRelocation`, 2026-10-26). The file is the exact
        scenario-BundleRelocation.json that run wrote: a real publish tree copied to
        'Stöne Böök Äpp 27' under the smoke root, launched from 'neutral cwd 27' against the
        separate data root 'Däta Røøt 27', with the real bundled BookNLP worker analyzing
        casting-automatic.epub offline. It needs a publish directory, so the check suite
        loads the capture and never reruns the scenario.
    Do not present a derived sample as a live recording.

    Verdict functions live under build/verdicts, one family per file; this loader
    dot-sources every *.ps1 there (sorted by name), so a desktop-free machine can load
    the module without resolving UI Automation or drawing types.
#>

# Each family file only defines functions; nothing resolves a desktop-only type at load.
$verdictFamilies = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'verdicts') -Filter '*.ps1' -File -ErrorAction SilentlyContinue |
    Sort-Object -Property Name)
foreach ($family in $verdictFamilies) { . $family.FullName }

# Ordered registry: scenario name -> verdict function name.
$script:VerdictRegistry = [ordered]@{
    ConfigFailure     = 'Invoke-ConfigFailureVerdict'
    SecondCopy        = 'Invoke-SecondCopyVerdict'
    CrashRelease      = 'Invoke-CrashReleaseVerdict'
    ImportInteraction = 'Invoke-ImportInteractionVerdict'
    ContainerProbe    = 'Invoke-ContainerProbeVerdict'
    BookAnalysis      = 'Invoke-BookAnalysisVerdict'
    BundleRelocation  = 'Invoke-BundleRelocationVerdict'
    AnalysisAssets    = 'Invoke-AnalysisAssetsVerdict'
    AnalysisInterrupt = 'Invoke-AnalysisInterruptVerdict'
    EdgePreview       = 'Invoke-EdgePreviewVerdict'
    CastingManual     = 'Invoke-CastingManualVerdict'
    CastingAutomatic  = 'Invoke-CastingAutomaticVerdict'
    ConversionRecovery = 'Invoke-ConversionRecoveryVerdict'
}

<#
.SYNOPSIS
    Scenario names in registration order.

.OUTPUT
    string[].
#>
function Get-VerdictScenarioNames {
    return [string[]]@($script:VerdictRegistry.Keys)
}

<#
.SYNOPSIS
    Non-throwing step lookup used by every verdict function.

.PARAMETER Steps
    The document's step array; may be null or a single object.

.PARAMETER Name
    Case-insensitive step name.

.OUTPUT
    The matching step, or $null when absent. A missing step makes its criteria fail by name.
#>
function Get-VerdictStep {
    param($Steps, [string]$Name)
    if ($null -eq $Steps) { return $null }
    foreach ($step in @($Steps)) {
        if ($null -ne $step -and [string]::Equals([string]$step.step, $Name, [System.StringComparison]::OrdinalIgnoreCase)) {
            return $step
        }
    }
    return $null
}

<#
.SYNOPSIS
    Records one failed criterion name when the condition is false; never short-circuits.

.PARAMETER Failed
    List[string] the caller collects failures into.

.PARAMETER Name
    Stable criterion name (`<step>.<field>` or a derived comparison name).

.PARAMETER Condition
    True when the criterion holds.
#>
function Add-VerdictFailure {
    param($Failed, [string]$Name, [bool]$Condition)
    if (-not $Condition) { $Failed.Add($Name) }
}

<#
.SYNOPSIS
    True when the evidence is a document carrying a non-null `steps` value.
#>
function Test-VerdictEvidence {
    param($Evidence)
    if ($null -eq $Evidence) { return $false }
    if ($Evidence -is [System.Collections.IDictionary]) {
        return ($Evidence.Contains('steps') -and $null -ne $Evidence['steps'])
    }
    $property = $Evidence.PSObject.Properties['steps']
    return ($null -ne $property -and $null -ne $property.Value)
}

<#
.SYNOPSIS
    Decides one scenario from its evidence document.

.PARAMETER Scenario
    A name returned by Get-VerdictScenarioNames.

.PARAMETER Evidence
    The evidence document (or a malformed value: it becomes a failed verdict, not a crash).

.OUTPUT
    [pscustomobject] with Scenario, Passed ([bool]), and FailedCriteria ([string[]]).

.NOTES
    A verdict-function exception is converted to one failed criterion naming the evidence
    problem (`evidence.<message>`), so it can never kill the smoke.
#>
function Invoke-ScenarioVerdict {
    param(
        [Parameter(Mandatory)] [string]$Scenario,
        $Evidence
    )

    $registered = @(Get-VerdictScenarioNames)
    if (-not $script:VerdictRegistry.Contains($Scenario)) {
        throw "Unknown verdict scenario '$Scenario'. Registered scenarios: $($registered -join ', ')."
    }

    $failed = New-Object System.Collections.Generic.List[string]
    try {
        if (-not (Test-VerdictEvidence -Evidence $Evidence)) {
            $failed.Add('evidence.steps')
        } else {
            $functionName = [string]$script:VerdictRegistry[$Scenario]
            & $functionName -Evidence $Evidence -Failed $failed
        }
    } catch {
        $message = [string]$_.Exception.Message
        if ([string]::IsNullOrWhiteSpace($message)) { $message = 'unreadable evidence' }
        $failed.Add("evidence.$message")
    }

    return [pscustomobject]@{
        Scenario       = $Scenario
        Passed         = ($failed.Count -eq 0)
        FailedCriteria = [string[]]$failed.ToArray()
    }
}

<#
.SYNOPSIS
    Runs every registered verdict against its committed sample; seconds, no app or desktop.

.PARAMETER SamplesDir
    Directory holding `<Scenario>.json` for every registered scenario.

.NOTES
    Requires a sample for every registered scenario and rejects unknown *.json sample files.
    Prints one PASS/FAIL line per scenario and the suite wall time, then throws on any failure
    listing scenario plus failing criteria. Touches nothing outside SamplesDir.
#>
function Invoke-VerdictSuite {
    param([Parameter(Mandatory)] [string]$SamplesDir)

    if (-not (Test-Path -LiteralPath $SamplesDir -PathType Container)) {
        throw "Verdict samples directory not found: $SamplesDir"
    }

    $names = @(Get-VerdictScenarioNames)
    $failures = New-Object System.Collections.Generic.List[string]
    $passed = 0
    $stopwatch = [System.Diagnostics.Stopwatch]::StartNew()

    foreach ($name in $names) {
        $path = Join-Path $SamplesDir "$name.json"
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
            $failures.Add("$name (missing sample $path)")
            Write-Host "Scenario ${name}: FAIL: missing sample $path"
            continue
        }
        $evidence = $null
        try {
            $evidence = Get-Content -LiteralPath $path -Raw -Encoding UTF8 | ConvertFrom-Json
        } catch {
            # A malformed sample is a failed verdict, never a suite crash.
            $evidence = $null
        }
        $verdict = Invoke-ScenarioVerdict -Scenario $name -Evidence $evidence
        if ($verdict.Passed) {
            $passed++
            Write-Host "Scenario ${name}: PASS"
        } else {
            $criteria = @($verdict.FailedCriteria)
            $failures.Add("$name ($($criteria -join ', '))")
            Write-Host "Scenario ${name}: FAIL: $($criteria -join ', ')"
        }
    }

    foreach ($file in @(Get-ChildItem -LiteralPath $SamplesDir -Filter '*.json' -File)) {
        $base = [System.IO.Path]::GetFileNameWithoutExtension($file.Name)
        if ($names -notcontains $base) {
            $failures.Add("unknown sample $($file.Name)")
            Write-Host "Sample $($file.Name): FAIL: unknown scenario"
        }
    }

    $stopwatch.Stop()
    $elapsed = [string]::Format([System.Globalization.CultureInfo]::InvariantCulture, '{0:F2}', $stopwatch.Elapsed.TotalSeconds)
    Write-Host "Verdict suite: $passed scenarios passed in ${elapsed}s."
    if ($failures.Count -gt 0) {
        throw "Verdict suite failed: $($failures -join '; ')"
    }
}

# One-field mutation per scenario: step name, field, replacement value, expected criterion.
$script:VerdictMutations = [ordered]@{
    ConfigFailure     = @{ Step = 'app-exit'; Field = 'exitCode'; Value = 0; Criterion = 'app-exit.exitCode' }
    SecondCopy        = @{ Step = 'second-exit'; Field = 'exitCode'; Value = 0; Criterion = 'second-exit.exitCode' }
    CrashRelease      = @{ Step = 'lock-after-crash'; Field = 'free'; Value = $false; Criterion = 'lock-after-crash.free' }
    ImportInteraction = @{ Step = 'app-exit'; Field = 'exitCode'; Value = $null; Criterion = 'app-exit.exitCode' }
    ContainerProbe    = @{ Step = 'outside-probe'; Field = 'probes'; Value = @(); Criterion = 'outside-probe.probes' }
    BookAnalysis      = @{ Step = 'app-exit'; Field = 'exitCode'; Value = 1; Criterion = 'app-exit.exitCode' }
    BundleRelocation  = @{ Step = 'app-tree'; Field = 'addedFileCount'; Value = 1; Criterion = 'app-tree.addedFileCount' }
    AnalysisAssets    = @{ Step = 'missing'; Field = 'analyzeGated'; Value = $false; Criterion = 'missing.analyzeGated' }
    AnalysisInterrupt = @{ Step = 'cancel'; Field = 'committedResults'; Value = @('late-result.json'); Criterion = 'cancel.committedResults' }
    EdgePreview       = @{ Step = 'app-exit'; Field = 'exitCode'; Value = 1; Criterion = 'app-exit.exitCode' }
    CastingManual     = @{ Step = 'catalog-staging'; Field = 'modeFilePresent'; Value = $false; Criterion = 'catalog-staging.modeFilePresent' }
    CastingAutomatic  = @{ Step = 'catalog-staging'; Field = 'fixtureWorkerPresent'; Value = $false; Criterion = 'catalog-staging.fixtureWorkerPresent' }
    ConversionRecovery = @{ Step = 'work-tree'; Field = 'abandonedTreePresent'; Value = $true; Criterion = 'work-tree.abandonedTreePresent' }
}

<#
.SYNOPSIS
    Proves the verdict contract per registered scenario: pristine sample passes, one-field
    mutation fails and names that field.

.PARAMETER SamplesDir
    Directory holding `<Scenario>.json` for every registered scenario.

.NOTES
    No app, publish directory, file picker, or desktop is touched. Prints one summary line
    with elapsed time; throws on the first contract violation.
#>
function Invoke-VerdictsSelfTest {
    param([Parameter(Mandatory)] [string]$SamplesDir)

    if (-not (Test-Path -LiteralPath $SamplesDir -PathType Container)) {
        throw "Verdict samples directory not found: $SamplesDir"
    }

    $stopwatch = [System.Diagnostics.Stopwatch]::StartNew()
    foreach ($name in @(Get-VerdictScenarioNames)) {
        $path = Join-Path $SamplesDir "$name.json"
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
            throw "Verdict self-test: missing sample for '$name' at $path"
        }
        $pristine = Invoke-ScenarioVerdict -Scenario $name -Evidence (Get-Content -LiteralPath $path -Raw -Encoding UTF8 | ConvertFrom-Json)
        if (-not $pristine.Passed) {
            throw "Verdict self-test: pristine sample for '$name' failed: $(@($pristine.FailedCriteria) -join ', ')"
        }
        if (@($pristine.FailedCriteria).Count -ne 0) {
            throw "Verdict self-test: pristine sample for '$name' reported failed criteria while passing."
        }

        $mutation = $script:VerdictMutations[$name]
        if ($null -eq $mutation) {
            throw "Verdict self-test: no mutation is registered for '$name'."
        }
        $mutated = Get-Content -LiteralPath $path -Raw -Encoding UTF8 | ConvertFrom-Json
        $step = Get-VerdictStep -Steps $mutated.steps -Name $mutation.Step
        if ($null -eq $step) {
            throw "Verdict self-test: sample for '$name' has no step '$($mutation.Step)' to mutate."
        }
        $property = $step.PSObject.Properties[$mutation.Field]
        if ($null -eq $property) {
            throw "Verdict self-test: step '$($mutation.Step)' in '$name' has no field '$($mutation.Field)' to mutate."
        }
        $property.Value = $mutation.Value

        $verdict = Invoke-ScenarioVerdict -Scenario $name -Evidence $mutated
        if ($verdict.Passed) {
            throw "Verdict self-test: '$name' passed after $($mutation.Step).$($mutation.Field) was mutated."
        }
        if (@($verdict.FailedCriteria) -notcontains $mutation.Criterion) {
            throw ("Verdict self-test: '$name' mutation $($mutation.Step).$($mutation.Field) did not name " +
                "'$($mutation.Criterion)'; failed criteria: $(@($verdict.FailedCriteria) -join ', ')")
        }
    }

    $stopwatch.Stop()
    $elapsed = [string]::Format([System.Globalization.CultureInfo]::InvariantCulture, '{0:F2}', $stopwatch.Elapsed.TotalSeconds)
    $count = @(Get-VerdictScenarioNames).Count
    Write-Host "Verdict self-test passed: $count scenarios, pristine samples pass and one-field mutations name the broken field, in ${elapsed}s."
}
