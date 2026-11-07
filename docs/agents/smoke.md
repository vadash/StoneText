# Smoke

`build/smoke/Invoke-DesktopSmoke.ps1` drives the published application on a throwaway Windows desktop — the only proof that reaches the real WPF surface, the real workers, and the real process tree.

## What smoke drives

Smoke runs `.work/portable/StoneText-<version>-win-x64/StoneText.exe`, the bundle that `build/Invoke-Assemble.ps1` assembled from the cache and `build/Invoke-Publish.ps1` published. The version comes from `Directory.Build.props`. Smoke never builds, fetches, or publishes: a missing bundle or a missing file in it is a named refusal (`Publish output not found: <path>`, or `publish output has no <file>; run build/Invoke-Assemble.ps1 first`), not an implicit build.

Prepare it once:

```powershell
pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Fetch.ps1
pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Assemble.ps1
```

`Invoke-Assemble.ps1` links the cache, writes the bundle, and calls `Invoke-Publish.ps1`. An unchanged bundle skips the relink and only republishes, so a smoke run after an app-only change costs one publish.

## Which lane runs smoke

Smoke is neither the build nor the test lane. It is run after `build/Invoke-Test.ps1` is green, because a claim about the UI is earned by a smoke run and never by a passing test. Run the narrowest scenario that exercises your change, then confirm the exit code.

```powershell
pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/smoke/Invoke-DesktopSmoke.ps1 -ListScenarios
pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/smoke/Invoke-DesktopSmoke.ps1 -Scenario <name>
```

`-Scenario All` runs every non-opt-in scenario in registry order. `-PublishDir` overrides the bundle folder; the default is the source-version folder under `.work/portable`.

## Picking a scenario

`-ListScenarios` is the only source of truth for names, descriptions, and opt-in status; the registry (`build/smoke/ScenarioRegistry.ps1`) owns them, and its loader refuses an unlisted scenario file, a record whose name differs from its file, a duplicated name, a record of the wrong shape, a missing verdict function, a missing sample, a mutation naming a step or field the sample lacks, and a mutation whose criterion the verdict never emits. The verdict self-test proves each of those refusals once. The harness rejects a worker job carrying an undeclared field at dispatch.

Eight scenarios are opt-in because they are minutes-scale or need something the machine may not have: `CudaSynthesis` (a real BookNLP analysis plus an Ampere card at compute capability 8.0 or newer, so its synthesis runs on the CUDA Phonon runtime), `EdgePreview` (internet and an audio device), `CastingManual`, `CastingAutomatic`, `MixedProviders`, `ConversionRecovery`, and `CudaFloor` (each runs a real BookNLP analysis; `CudaFloor` also needs a card below compute capability 8.0 for its CUDA refusal), and `OmniVoiceSynthesis` (a real BookNLP analysis plus a CUDA card and the staged OmniVoice runtime, whose one resident worker serves every chunk).

Every run appends a registered pure verdict to its report entry, and the harness derives the exit code from those verdicts; a scenario that mutates its own success criterion has stopped proving anything.

## What a run produces

Evidence lands under `.work/scratch/smoke/evidence/` as JSON, screenshots, and logs, with a run summary in `.work/scratch/smoke/smoke-report.json`. A conversion's visible reason is the `ConversionFailure` element (AutomationId `ConversionFailure`); `ConversionStatus` carries only the stage and counts, so a status-only capture cannot name why it stopped. The casting and EdgePreview flows report the run facts their parent observed — book, app path, release identity, catalog mechanism and fixture presence, the worker job as recorded, exit code, and orphan pids — and no field projected from the worker's steps, so a renamed step fails by the criterion that names it instead of leaving a null report entry. A committed sample under `build/smoke/samples/` is the recorded evidence a verdict is proven against.

A scenario is proven exactly when its record declares a sample. `BookAnalysis` and `AnalysisInterrupt` have never been recorded on this machine's prerequisites, so their records carry no `-Sample`/`-Mutation` and the suite prints `unproven: 2 scenarios have no live sample: <names>`; unproven is neither a pass nor a failure, those scenarios still run live when their prerequisites are present, and recording one adds the pair to the record in `build/smoke/scenarios/`. `EdgePreview` was recorded live on 2026-11-02, `Settings` on 2026-11-03, and `CarryOverSurface` on 2026-11-06, so the other twelve scenarios are proven by their committed recordings.

## Isolation, and what it does not cover

Every scenario's app and UIA driver run on that scenario's own ghost win32 desktop (`CreateDesktopW` + `CreateProcessW` `lpDesktop`, same session, no `SwitchDesktop`), and the foreground-window check samples before and after. Two facts follow and must stay: close the app through `Request-AppClose` / `Close-AppWindow` (a raw `WM_CLOSE`), because `WindowPattern.Close()` returns success without closing there; and expect screenshots to show a blank WPF client area, because `PrintWindow` cannot capture the hardware-rendered surface. State evidence is the report JSON and UIA reads.

Sound is not isolated. `EdgePreview`'s preview speech and the 440 Hz WAV fixture are audible on the default audio device; the desktop hides windows and input, not audio.

## Honesty fields

An evidence record states what was and was not exercised, in fields the verdict reads: `network.exercised` is `$false` for the offline analysis path; the fixture-staged catalog is recorded as a substitution wherever the app would otherwise reach the live Edge service; `ConversionRecovery` records the orphaned workers its hard kill left, so the wait that reclaims them is visible rather than assumed; `CastingManual` proves a catalog refresh by reading the fixture's catalog-request log in the app copy's `workers/edge/`, not by catching the refresh button disabled. `ConversionRecovery` reaches `Cleanup pending` by holding `analysis/cleanup-lock.bin` open without sharing while synthesis, export, and finalization complete: a cleanup that succeeds is invisible (the success path ends at `Completed` with the work tree gone), so the blocked run is the only proof the single deletion site refuses a partial delete. Do not "fix" a pending result by removing the lock: a run that reaches `Book complete` there proved nothing about cleanup failure.

Never round a substitution up to a proof: a deterministic fixture worker proves the workflow, never the service, and a real offline analysis does not make the synthesis real.

## Adding a scenario

A scenario is one record file under `build/smoke/scenarios/` and nothing else: it is declared with `New-SmokeScenario` with a description, an opt-in choice, a positive timeout when it has a worker flow, the worker fields it needs, and its verdict function name, and the file is listed in `$script:ScenarioFiles` in catalog order. When the scenario has a recording, it also has exactly one sample file under `build/smoke/samples/` that the record declares by name.

It declares its name and, when it has flow parts, one load-time `$null = Assert-SmokeFlowParts -Name '<Name>'` call for exactly `Prepare.ps1`, `ParentFlow.ps1`, and `WorkerFlow.ps1` under `build/smoke/flows/<Name>/`; the part loader fails by name on a missing part or an extra unlisted file. Each record phase is a one-line `Invoke-SmokeFlowPhase` call naming the scenario and phase, and the helper dot-sources the part when the phase runs because the registry invokes a record with `&`, so the scope it was created in is gone. The parts cannot live beside the record, because the scenarios directory holds exactly one listed file per record.

Write its parent flow to record named steps with the shared evidence recorder and the shared UIA driver, never a private helper, and its pure verdict as a function the smoke module exports, so pass or fail is a function of the recorded observations. The helpers live in `build/smoke/ScenarioFlow.ps1`, which the registry loads before any record; the desktop helpers in `build/smoke/desktop/` behind `build/smoke/WorkerDesktop.ps1`, and the fixtures behind `build/smoke/SmokeHelpers.ps1` in `build/smoke/fixtures/`.

Prove it by declaring the pair on the record: `-Sample '<file>.json'` and `-Mutation @{ Step = '<step>'; Field = '<field>'; Value = <value>; Criterion = '<step>.<field>' }`. The mutation is the one-field corruption the verdict must fail, so its criterion must appear among the verdict's failures once the corruption is applied. A scenario whose prerequisites this machine lacks ships with no sample — a recorded gap, not a licence to hand-write evidence.
