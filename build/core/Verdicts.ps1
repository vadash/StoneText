<#
.SYNOPSIS
    One pure verdict seam for the desktop-smoke scenarios.

.DESCRIPTION
    Each smoke scenario writes one evidence document and this module decides it. A verdict
    is a pure function of that document: no file reads, no child processes, no UI Automation,
    no application, no network. The smoke, the fast check suite, and the self-test all call
    the same Invoke-ScenarioVerdict, so a scenario cannot pass one path and fail another.

    Evidence-document shape (exactly what build/core/EvidenceRecorder.ps1 writes):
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
    Invoke-VerdictSuite / Invoke-VerdictsSelfTest. A sample is only ever the report of a live
    run; a scenario with no live recording is declared unproven and reported by name, never
    passed, and nothing hand-written stands in for one. Provenance is deliberately explicit:
      - ConfigFailure, SecondCopy, CrashRelease, ImportInteraction: captured from live
        smoke runs in this environment after the verdict migration; each file is the exact
        scenario-<Name>.json document that run wrote. The ImportInteraction capture is a
        passing run on the scenario's per-run ghost desktop (its edge-row probe is scoped to
        the chapter rows: the 12-spine fixture renders the first five and last five); the
        check suite loads the capture but never reruns the scenario, which needs a publish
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
      - MixedProviders: LIVE recording, captured from a passing run in this environment
        (`-Scenario MixedProviders`, 2026-10-29). The file is the exact
        scenario-MixedProviders.json that run wrote: the real bundled BookNLP worker analyzed
        casting-automatic.epub offline, the cast held Edge voices served by the deterministic
        fixture worker and local Phonon voices from the pinned runtime, and both providers
        committed chunks that the export joined into two chapter parts. It needs a publish
        directory, so the check suite loads the capture and never reruns the scenario. Its Edge
        side is the fixture worker (the live Edge service was not exercised); its analysis and
        its Phonon synthesis are real.
      - CastingManual: LIVE recording, captured from a passing run in this environment
        (`-Scenario CastingManual`, 2026-10-29). The file is the exact
        scenario-CastingManual.json that run wrote: the real bundled BookNLP worker analyzed
        casting-automatic.epub offline, the manual casting screen took Edge voices served by
        the deterministic fixture worker staged over the bundled Edge worker, both reserved
        fallback rows took the pinned runtime's Phonon voices, and the accent-filter sweeps and
        outage/recovery refreshes held every assignment. It needs a publish directory, so the
        check suite loads the capture and never reruns the scenario. Its Edge side is the
        fixture worker (the live Edge service was not exercised); its analysis and its Phonon
        voices are real.
      - CastingAutomatic: LIVE recording, captured from a passing run in this environment
        (`-Scenario CastingAutomatic`, 2026-10-29). The file is the exact
        scenario-CastingAutomatic.json that run wrote: the real bundled BookNLP worker analyzed
        the same book offline, the automatic pass filled both character rows with fixture-served
        Edge voices while the narrator and unknown speaker stayed unassigned, the Other-only
        pool blocked the narrowed character naming all three remedies, the narrator took an
        automatically held voice, and a recast repeated identically. It needs a publish
        directory, so the check suite loads the capture and never reruns the scenario. Its Edge
        side is the fixture worker (the live Edge service was not exercised); its analysis is
        real.

    The remaining four registered scenarios carry no sample because no live recording exists
    here: BookAnalysis, AnalysisAssets and AnalysisInterrupt each need a publish tree plus a
    minutes-scale real BookNLP analysis, and EdgePreview additionally needs a reachable live
    Edge TTS service and an audio render device. They are
    named in $script:UnprovenScenarios and still run live when those prerequisites exist.
    Recording one means running the scenario for real, committing the report that run wrote,
    and deleting the name from that list.

    Verdict functions live under build/verdicts, one family per file; this loader
    dot-sources every *.ps1 there (sorted by name), so a desktop-free machine can load
    the module without resolving UI Automation or drawing types.
#>

# Each family file only defines functions; nothing resolves a desktop-only type at load.
$verdictFamilies = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot '../verdicts') -Filter '*.ps1' -File -ErrorAction SilentlyContinue |
        Sort-Object -Property Name)
foreach ($family in $verdictFamilies) { . $family.FullName }

# Ordered registry: scenario name -> verdict function name.
$script:VerdictRegistry = [ordered]@{
    ConfigFailure      = 'Invoke-ConfigFailureVerdict'
    SecondCopy         = 'Invoke-SecondCopyVerdict'
    CrashRelease       = 'Invoke-CrashReleaseVerdict'
    ImportInteraction  = 'Invoke-ImportInteractionVerdict'
    BookAnalysis       = 'Invoke-BookAnalysisVerdict'
    BundleRelocation   = 'Invoke-BundleRelocationVerdict'
    AnalysisAssets     = 'Invoke-AnalysisAssetsVerdict'
    AnalysisInterrupt  = 'Invoke-AnalysisInterruptVerdict'
    EdgePreview        = 'Invoke-EdgePreviewVerdict'
    CastingManual      = 'Invoke-CastingManualVerdict'
    CastingAutomatic   = 'Invoke-CastingAutomaticVerdict'
    ConversionRecovery = 'Invoke-ConversionRecoveryVerdict'
    MixedProviders     = 'Invoke-MixedProvidersVerdict'
}

# Registered scenarios with no live recording in this environment. They carry no committed
# sample, so the suite reports them as unproven instead of passing or failing them; recording
# one for real means committing that run's report and removing the name here.
$script:UnprovenScenarios = @(
    'BookAnalysis'
    'AnalysisAssets'
    'AnalysisInterrupt'
    'EdgePreview'
)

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
    Registered scenario names with no live sample, in registration order.

.OUTPUT
    string[].
#>
function Get-VerdictUnprovenNames {
    return [string[]]@($script:UnprovenScenarios)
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
    Directory holding `<Scenario>.json` for every proven scenario.

.NOTES
    Each registered scenario lands in exactly one tier: PROVEN when its committed sample
    passes its verdict, UNPROVEN when it is listed in Get-VerdictUnprovenNames (and therefore
    carries no sample), or FAIL when its sample is missing, malformed, or fails a criterion.
    A sample file with no registered scenario also fails. A missing sample for a scenario that
    is not declared unproven is still a loud failure: a live recording is never silently
    dropped. Prints one line per scenario plus a summary naming the unproven scenarios, then
    throws on any failure.
#>
function Invoke-VerdictSuite {
    param([Parameter(Mandatory)] [string]$SamplesDir)

    if (-not (Test-Path -LiteralPath $SamplesDir -PathType Container)) {
        throw "Verdict samples directory not found: $SamplesDir"
    }

    $names = @(Get-VerdictScenarioNames)
    $unproven = @(Get-VerdictUnprovenNames)
    $failures = New-Object System.Collections.Generic.List[string]
    $passed = 0
    $unprovenSeen = New-Object System.Collections.Generic.List[string]
    $stopwatch = [System.Diagnostics.Stopwatch]::StartNew()

    foreach ($name in $names) {
        $path = Join-Path $SamplesDir "$name.json"
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
            if ($unproven -contains $name) {
                $unprovenSeen.Add($name)
                Write-Host "Scenario ${name}: UNPROVEN: no live sample"
                continue
            }
            $failures.Add("$name (missing sample $path)")
            Write-Host "Scenario ${name}: FAIL: missing sample $path"
            continue
        }
        if ($unproven -contains $name) {
            $failures.Add("$name (sample exists but the scenario is declared unproven)")
            Write-Host "Scenario ${name}: FAIL: sample $path exists but the scenario is declared unproven"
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
    $unprovenLine = if ($unprovenSeen.Count -eq 0) {
        'unproven: none - every registered scenario has a live sample'
    } else {
        "unproven: $($unprovenSeen.Count) scenarios have no live sample: $($unprovenSeen -join ', ')"
    }
    Write-Host "Verdict suite: $passed scenarios passed, $($unprovenSeen.Count) unproven in ${elapsed}s."
    Write-Host $unprovenLine
    if ($failures.Count -gt 0) {
        throw "Verdict suite failed: $($failures -join '; ')"
    }
}

# One-field mutation per proven scenario: step name, field, replacement value, expected
# criterion. A scenario with no committed sample has no entry: a mutation is only meaningful
# against the recording it breaks, so recording one means adding its entry here.
$script:VerdictMutations = [ordered]@{
    ConfigFailure      = @{ Step = 'app-exit'; Field = 'exitCode'; Value = 0; Criterion = 'app-exit.exitCode' }
    SecondCopy         = @{ Step = 'second-exit'; Field = 'exitCode'; Value = 0; Criterion = 'second-exit.exitCode' }
    CrashRelease       = @{ Step = 'lock-after-crash'; Field = 'free'; Value = $false; Criterion = 'lock-after-crash.free' }
    ImportInteraction  = @{ Step = 'app-exit'; Field = 'exitCode'; Value = $null; Criterion = 'app-exit.exitCode' }
    BundleRelocation   = @{ Step = 'app-tree'; Field = 'addedFileCount'; Value = 1; Criterion = 'app-tree.addedFileCount' }
    ConversionRecovery = @{ Step = 'work-tree'; Field = 'abandonedTreePresent'; Value = $true; Criterion = 'work-tree.abandonedTreePresent' }
    # The honesty field: a document that claims the network was exercised cannot pass, because
    # this scenario's whole offline claim rests on that statement.
    MixedProviders     = @{ Step = 'network'; Field = 'exercised'; Value = $true; Criterion = 'network.exercised' }
    # Both casting scenarios rest on the staged fixture worker standing in for the live Edge
    # service; a recording that claims the staging did not happen cannot pass.
    CastingManual      = @{ Step = 'catalog-staging'; Field = 'modeFilePresent'; Value = $false; Criterion = 'catalog-staging.modeFilePresent' }
    CastingAutomatic   = @{ Step = 'catalog-staging'; Field = 'fixtureWorkerPresent'; Value = $false; Criterion = 'catalog-staging.fixtureWorkerPresent' }
}

<#
.SYNOPSIS
    Proves the verdict refuses corrupted evidence, an unproven name that is no longer
    registered, and a mutation entry the sample no longer matches.

.PARAMETER SamplesDir
    Directory holding `<Scenario>.json` for every proven scenario.

.NOTES
    Covers the proven scenarios only: an unproven scenario carries no sample, so it has
    nothing to mutate. No app, publish directory, file picker, or desktop is touched.
#>
function Invoke-VerdictsSelfTest {
    param([Parameter(Mandatory)] [string]$SamplesDir)

    # Corrupted evidence is a failed verdict naming the evidence, never a crash.
    $corrupt = Invoke-ScenarioVerdict -Scenario 'ConfigFailure' -Evidence '{"ok":true,"steps":['
    if ($corrupt.Passed -or @($corrupt.FailedCriteria) -notcontains 'evidence.steps') { throw 'Verdict self-test: corrupted evidence did not fail as evidence.steps.' }
    # An unproven name that is no longer registered would excuse a scenario that no longer
    # exists: the suite never reaches it, so this is the only place the stale entry surfaces.
    $names = @(Get-VerdictScenarioNames)
    $unproven = @(Get-VerdictUnprovenNames)
    $stale = @($unproven | Where-Object { $names -notcontains $_ })
    if ($stale) { throw "Verdict self-test: unproven scenario $(@($stale) -join ', ') is not registered." }
    foreach ($name in $names | Where-Object { $unproven -notcontains $_ }) {
        $mutation = $script:VerdictMutations[$name]
        $sample = Get-Content -LiteralPath (Join-Path $SamplesDir "$name.json") -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($null -eq $mutation -or -not (Invoke-ScenarioVerdict -Scenario $name -Evidence $sample).Passed) { throw "Verdict self-test: '$name' has no mutation, or its pristine sample does not pass." }
        $step = Get-VerdictStep -Steps $sample.steps -Name $mutation.Step
        $property = if ($step) { $step.PSObject.Properties[$mutation.Field] } else { $null }
        if ($null -eq $property) { throw "Verdict self-test: '$name' has no $($mutation.Step).$($mutation.Field); the entry is stale." }
        $property.Value = $mutation.Value
        $verdict = Invoke-ScenarioVerdict -Scenario $name -Evidence $sample
        if ($verdict.Passed -or @($verdict.FailedCriteria) -notcontains $mutation.Criterion) {
            throw "Verdict self-test: mutating $($mutation.Step).$($mutation.Field) in '$name' did not fail '$($mutation.Criterion)'."
        }
    }

    Write-Host 'Verdict self-test passed: corrupted evidence, a stale unproven name and a stale mutation entry are refused.'
}
