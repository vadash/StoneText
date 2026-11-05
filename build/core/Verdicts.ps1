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
    `review-edits.merge.rowCountReduced`). All failures are collected; nothing is
    short-circuited.

    Committed samples live under build/smoke/samples: Invoke-VerdictSuite replays them, the
    registry loader asserts every record's sample and mutation against them, and
    Invoke-VerdictsSelfTest proves each of those record refusals. A sample is only ever the
    report of a live run; a record with no live recording is unproven and reported by name,
    never passed, and nothing hand-written stands in for one. Provenance is deliberately
    explicit, and it lives on the scenario record: `Sample` names the committed file under
    that directory, and `Mutation` names the one-field corruption whose application must
    make the verdict emit its `Criterion`. A record carrying the pair is proven; a record
    carrying neither is unproven; the loader refuses half a pair. Provenance of each sample:
      - ConfigFailure, SecondCopy, ImportInteraction: captured from live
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
      - CudaFloor: LIVE recording, captured from a passing run in this environment
        (`-Scenario CudaFloor`, 2026-10-31): a 7.5 card reports the CUDA provider unavailable naming 8.0; the CPU mode converts the book.
      - OmniVoiceSynthesis: LIVE recording (`-Scenario OmniVoiceSynthesis`, 2026-10-31): the
        exact scenario-OmniVoiceSynthesis.json that run wrote; one resident CUDA worker served the
        designed-voice cast with empty fallback rows and committed native WAV.
      - EdgePreview: LIVE recording (`-Scenario EdgePreview`, 2026-11-02): live catalog (55 rows), warm-up 0 of 355, real drop/analysis, live miss/hit/keyboard, Replace; needs publish, internet and audio, so the capture is loaded, never rerun.
      - ThemeToggle: LIVE recording (`-Scenario ThemeToggle`, 2026-11-02, published 4.1.0 bundle): two launches on one empty data root; the toggle read Light at the first launch, Dark at the second, and `<DATA>/window.json` held `"themeMode": "light"` between them.
      - Settings: LIVE recording (`-Scenario Settings`, 2026-11-03, published 4.2.0 bundle): one launch on an empty data root; the rail Settings screen read the seeded Edge sockets 2, saved 3, the status line named the restart, and the rewritten `<APP>/config.json` held `"concurrency": 3` after a clean exit. It needs a publish directory, so the check suite loads the capture and never reruns the scenario.
      - CarryOverSurface: LIVE recording (`-Scenario CarryOverSurface`, 2026-11-06): the exact scenario-CarryOverSurface.json that run wrote; the fixture worker staged over the bundle worker answered the voice catalog with a deterministic 500-character carried layer, which the real BookNLP model did not analyze, and the app's own randomize preview read 124.913 ms at 500 characters while the 50 ms target stands as recorded evidence only.
    The remaining three records carry no Sample or Mutation: BookAnalysis, AnalysisAssets and AnalysisInterrupt need a real BookNLP analysis.

    Verdict functions live under build/verdicts, one family per file; this loader
    dot-sources every *.ps1 there (sorted by name), so a desktop-free machine can load
    the module without resolving UI Automation or drawing types.
#>

# Each family file only defines functions; nothing resolves a desktop-only type at load.
$verdictFamilies = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot '../verdicts') -Filter '*.ps1' -File -ErrorAction SilentlyContinue |
        Sort-Object -Property Name)
foreach ($family in $verdictFamilies) { . $family.FullName }

# Committed samples, owned here: every scenario record's Sample names a file in this directory.
$script:VerdictSampleDirectory = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../smoke/samples'))

<#
.SYNOPSIS
    The committed-sample directory every scenario record's Sample is relative to.

.OUTPUT
    string; a normalized full path.
#>
function Get-VerdictSampleDirectory {
    return $script:VerdictSampleDirectory
}

<#
.SYNOPSIS
    Scenario names from the smoke catalog, in catalog order.

.OUTPUT
    string[].
#>
function Get-VerdictScenarioNames {
    return [string[]]@(Get-SmokeScenarioCatalog | ForEach-Object { [string]$_.Name })
}

<#
.SYNOPSIS
    Catalog scenario names whose record carries no committed sample, in catalog order.

.OUTPUT
    string[].
#>
function Get-VerdictUnprovenNames {
    return [string[]]@(Get-SmokeScenarioCatalog | Where-Object { $null -eq $_.Record.Sample } | ForEach-Object { [string]$_.Name })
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
    Invokes one verdict function against an evidence document, collecting failed criteria.

.PARAMETER Verdict
    Verdict function name, exactly as a scenario record declares it.

.PARAMETER Evidence
    The evidence document (or a malformed value).

.OUTPUT
    string[] failed criteria; a verdict-function exception becomes `evidence.<message>`.
#>
function Invoke-VerdictFunction {
    param(
        [Parameter(Mandatory)] [string]$Verdict,
        $Evidence
    )

    $failed = New-Object System.Collections.Generic.List[string]
    try {
        if (-not (Test-VerdictEvidence -Evidence $Evidence)) {
            $failed.Add('evidence.steps')
        } else {
            & $Verdict -Evidence $Evidence -Failed $failed
        }
    } catch {
        $message = [string]$_.Exception.Message
        if ([string]::IsNullOrWhiteSpace($message)) { $message = 'unreadable evidence' }
        $failed.Add("evidence.$message")
    }
    return [string[]]$failed.ToArray()
}

<#
.SYNOPSIS
    Refuses a scenario record whose verdict, sample, or mutation is not real.

.PARAMETER Name
    Scenario name, for the failure message.

.PARAMETER Verdict
    Verdict function name the record declares.

.PARAMETER Sample
    Sample file name relative to Get-VerdictSampleDirectory, or $null for an unproven record.

.PARAMETER Mutation
    The record's @{ Step; Field; Value; Criterion } corruption, or $null.

.NOTES
    The registry passes the values explicitly, so this never reads record internals. Each
    refusal names the scenario and the offending value: a verdict function that does not
    exist, a sample that does not exist, a mutation naming a step the sample lacks, a
    mutation naming a field the step lacks, and a mutation whose criterion the mutated
    evidence never fails.
#>
function Assert-VerdictScenarioRecord {
    param(
        [Parameter(Mandatory)] [string]$Name,
        [Parameter(Mandatory)] [string]$Verdict,
        [AllowNull()] $Sample,
        [AllowNull()] $Mutation
    )

    if ($null -eq (Get-Command -Name $Verdict -CommandType Function -ErrorAction SilentlyContinue)) {
        throw "Smoke scenario '$Name' declares verdict function '$Verdict', which does not exist."
    }
    if ($null -eq $Sample) { return }

    $directory = Get-VerdictSampleDirectory
    $path = Join-Path $directory ([string]$Sample)
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "Smoke scenario '$Name' declares sample '$Sample', which does not exist under $directory."
    }
    $evidence = $null
    try {
        $evidence = Get-Content -LiteralPath $path -Raw -Encoding UTF8 | ConvertFrom-Json
    } catch {
        $reason = [string]$_.Exception.Message
        if ([string]::IsNullOrWhiteSpace($reason)) { $reason = 'unreadable evidence' }
        throw "Smoke scenario '$Name' sample '$Sample' is not readable evidence: $reason"
    }

    $step = Get-VerdictStep -Steps $evidence.steps -Name ([string]$Mutation.Step)
    if ($null -eq $step) {
        throw "Smoke scenario '$Name' mutation names step '$($Mutation.Step)', which sample '$Sample' lacks."
    }
    $property = $step.PSObject.Properties[[string]$Mutation.Field]
    if ($null -eq $property) {
        throw "Smoke scenario '$Name' mutation names field '$($Mutation.Field)', which step '$($Mutation.Step)' of sample '$Sample' lacks."
    }
    $property.Value = $Mutation.Value
    $failed = @(Invoke-VerdictFunction -Verdict $Verdict -Evidence $evidence)
    if ($failed -notcontains [string]$Mutation.Criterion) {
        throw "Smoke scenario '$Name' mutation criterion '$($Mutation.Criterion)' is not failed by verdict '$Verdict' on sample '$Sample'."
    }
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

    $entry = @(Get-SmokeScenarioCatalog | Where-Object {
            [string]::Equals([string]$_.Name, $Scenario, [System.StringComparison]::OrdinalIgnoreCase)
        }) | Select-Object -First 1
    if ($null -eq $entry) {
        $registered = @(Get-VerdictScenarioNames)
        throw "Unknown verdict scenario '$Scenario'. Registered scenarios: $($registered -join ', ')."
    }

    $failed = @(Invoke-VerdictFunction -Verdict ([string]$entry.Record.Verdict) -Evidence $Evidence)
    return [pscustomobject]@{
        Scenario       = [string]$entry.Name
        Passed         = ($failed.Count -eq 0)
        FailedCriteria = [string[]]$failed
    }
}

<#
.SYNOPSIS
    Runs every catalog verdict against its record's committed sample; seconds, no app or desktop.

.NOTES
    Each catalog scenario lands in exactly one tier: PROVEN when its record's Sample passes
    its verdict, UNPROVEN when the record carries no Sample, or FAIL when its declared sample
    is missing, malformed, or fails a criterion. A sample file no record declares also fails:
    a live recording is never silently dropped. Prints one line per scenario plus a summary
    naming the unproven scenarios, then throws on any failure.
#>
function Invoke-VerdictSuite {
    $samplesDir = Get-VerdictSampleDirectory
    if (-not (Test-Path -LiteralPath $samplesDir -PathType Container)) {
        throw "Verdict samples directory not found: $samplesDir"
    }

    $catalog = @(Get-SmokeScenarioCatalog)
    $declared = @($catalog | ForEach-Object { [string]$_.Record.Sample } | Where-Object { $_ })
    $failures = New-Object System.Collections.Generic.List[string]
    $passed = 0
    $unprovenSeen = New-Object System.Collections.Generic.List[string]
    $stopwatch = [System.Diagnostics.Stopwatch]::StartNew()

    foreach ($entry in $catalog) {
        $name = [string]$entry.Name
        if ($null -eq $entry.Record.Sample) {
            $unprovenSeen.Add($name)
            Write-Host "Scenario ${name}: UNPROVEN: no live sample"
            continue
        }
        $path = Join-Path $samplesDir ([string]$entry.Record.Sample)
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

    foreach ($file in @(Get-ChildItem -LiteralPath $samplesDir -Filter '*.json' -File)) {
        if ($declared -notcontains $file.Name) {
            $failures.Add("unknown sample $($file.Name)")
            Write-Host "Sample $($file.Name): FAIL: no scenario record declares it"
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

<#
.SYNOPSIS
    Proves a refusal is thrown, and that its message names the scenario and the offending value.

.PARAMETER Action
    The call expected to throw.

.PARAMETER Pattern
    Regular expression the thrown message must match.

.PARAMETER Description
    What the call should have refused, used in the failure messages.
#>
function Assert-VerdictSelfTestRefusal {
    param(
        [Parameter(Mandatory)] [scriptblock]$Action,
        [Parameter(Mandatory)] [string]$Pattern,
        [Parameter(Mandatory)] [string]$Description
    )

    $message = ''
    try { & $Action } catch { $message = [string]$_.Exception.Message }
    if ([string]::IsNullOrWhiteSpace($message)) {
        throw "Verdict self-test: $Description was accepted; the assertion does not refuse it."
    }
    if ($message -notmatch $Pattern) {
        throw "Verdict self-test: $Description was refused for the wrong reason: $message"
    }
}

<#
.SYNOPSIS
    Proves the verdict refuses corrupted evidence and each scenario-record load refusal, once.

.NOTES
    The registry loader asserts every record on every load, so its five record refusals are
    proven here once each, by name, against Assert-VerdictScenarioRecord: a verdict function
    that does not exist, a sample that does not exist, a mutation naming a step the sample
    lacks, a mutation naming a field the step lacks, and a mutation whose criterion the
    mutated evidence never fails. Each record proof starts from real files, so only one
    argument under test is synthetic. The CastingAutomatic sample proves a renamed catalog-staging
    step fails as catalog-staging.fixtureWorkerPresent. No app, publish directory, or desktop is
    touched.
#>
function Invoke-VerdictsSelfTest {
    # Corrupted evidence is a failed verdict naming the evidence, never a crash.
    $corrupt = Invoke-ScenarioVerdict -Scenario 'ConfigFailure' -Evidence '{"ok":true,"steps":['
    if ($corrupt.Passed -or @($corrupt.FailedCriteria) -notcontains 'evidence.steps') { throw 'Verdict self-test: corrupted evidence did not fail as evidence.steps.' }

    # One synthetic refusal per class, each built from the real ConfigFailure record and its
    # sample: only the argument under test is synthetic, so every proof meets real files.
    $record = (Get-SmokeScenario -Name 'ConfigFailure').Record
    $real = @{ Verdict = [string]$record.Verdict; Sample = $record.Sample; Mutation = $record.Mutation }
    $badStep = @{ Step = 'no-such-step'; Field = 'exitCode'; Value = 0; Criterion = 'no-such-step.exitCode' }
    $badField = @{ Step = 'app-exit'; Field = 'no-such-field'; Value = 0; Criterion = 'app-exit.no-such-field' }
    $badCriterion = @{ Step = 'app-exit'; Field = 'exitCode'; Value = 0; Criterion = 'app-exit.no-such-criterion' }

    Assert-VerdictSelfTestRefusal -Description 'missing verdict function' `
        -Pattern "Smoke scenario 'ConfigFailure' declares verdict function 'Invoke-NoSuchVerdict', which does not exist" `
        -Action { Assert-VerdictScenarioRecord -Name 'ConfigFailure' -Verdict 'Invoke-NoSuchVerdict' -Sample $real.Sample -Mutation $real.Mutation }
    Assert-VerdictSelfTestRefusal -Description 'missing sample' `
        -Pattern "Smoke scenario 'ConfigFailure' declares sample 'NoSuchSample\.json', which does not exist under" `
        -Action { Assert-VerdictScenarioRecord -Name 'ConfigFailure' -Verdict $real.Verdict -Sample 'NoSuchSample.json' -Mutation $real.Mutation }
    Assert-VerdictSelfTestRefusal -Description 'missing mutation step' `
        -Pattern "Smoke scenario 'ConfigFailure' mutation names step 'no-such-step', which sample 'ConfigFailure\.json' lacks" `
        -Action { Assert-VerdictScenarioRecord -Name 'ConfigFailure' -Verdict $real.Verdict -Sample $real.Sample -Mutation $badStep }
    Assert-VerdictSelfTestRefusal -Description 'missing mutation field' `
        -Pattern "Smoke scenario 'ConfigFailure' mutation names field 'no-such-field', which step 'app-exit' of sample 'ConfigFailure\.json' lacks" `
        -Action { Assert-VerdictScenarioRecord -Name 'ConfigFailure' -Verdict $real.Verdict -Sample $real.Sample -Mutation $badField }
    # The mutation is applied and the verdict runs, so this refusal IS the "mutation must fail
    # its criterion" rule: the mutated evidence fails app-exit.exitCode, never this criterion.
    Assert-VerdictSelfTestRefusal -Description 'criterion the mutation never fails' `
        -Pattern "Smoke scenario 'ConfigFailure' mutation criterion 'app-exit\.no-such-criterion' is not failed by verdict 'Invoke-ConfigFailureVerdict' on sample 'ConfigFailure\.json'" `
        -Action { Assert-VerdictScenarioRecord -Name 'ConfigFailure' -Verdict $real.Verdict -Sample $real.Sample -Mutation $badCriterion }

    # A step renamed in the recorded evidence fails the scenario by the criterion that reads
    # it; the parent report carries the steps as recorded, so nothing hides the rename.
    $renameSample = Join-Path (Get-VerdictSampleDirectory) 'CastingAutomatic.json'
    $evidence = Get-Content -LiteralPath $renameSample -Raw -Encoding UTF8 | ConvertFrom-Json
    $staging = Get-VerdictStep -Steps $evidence.steps -Name 'catalog-staging'
    $staging.step = 'catalog-staging-renamed'
    $renamed = Invoke-ScenarioVerdict -Scenario 'CastingAutomatic' -Evidence $evidence
    if ($renamed.Passed -or @($renamed.FailedCriteria) -notcontains 'catalog-staging.fixtureWorkerPresent') {
        throw 'Verdict self-test: a renamed step did not fail as catalog-staging.fixtureWorkerPresent.'
    }

    Write-Host 'Verdict self-test passed: corrupted evidence, 5 record refusals, and a renamed step failing its criterion by name.'
}
