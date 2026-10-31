# Smoke

`build/smoke/Invoke-DesktopSmoke.ps1` drives the published application on a throwaway Windows desktop. It is the only proof that reaches the real WPF surface, the real workers, and the real process tree, so it is where a UI or process claim is earned.

## Picking a scenario

`-ListScenarios` is the current list and the only source of truth for names, descriptions, and opt-in status — the registry (`build/smoke/ScenarioRegistry.ps1`) owns them, and its loader refuses an unlisted scenario file, a record whose name differs from its file, a duplicated name, and a record whose verdict function, sample, or mutation is not real: a missing verdict function, a missing sample, a mutation naming a step or field the sample lacks, and a mutation whose criterion the verdict never emits.

A scenario file is the record and nothing else: it declares its name and, when the scenario has flow parts, makes one load-time `$null = Assert-SmokeFlowParts -Name '<Name>'` call, and the registry owns the convention. That call validates the scenario's three parts — `Prepare.ps1`, `ParentFlow.ps1`, and `WorkerFlow.ps1` under `build/smoke/flows/<Name>/` — through the one build-part loader, so a missing part or an extra unlisted file fails the registry by name. The helpers live in `build/smoke/ScenarioFlow.ps1`, which the registry loads before any record. Each phase scriptblock is a one-line `Invoke-SmokeFlowPhase` call naming the scenario and phase; the helper dot-sources the named part when the phase runs and calls it, because the registry invokes a record with `&`, so the scope the record was created in is gone by then. The parts cannot live beside the record because the scenarios directory must hold exactly one listed file per record. The shared desktop helpers live in `build/smoke/desktop/` behind `build/smoke/WorkerDesktop.ps1`, and the fixtures behind `build/smoke/SmokeHelpers.ps1` in `build/smoke/fixtures/`.

`-Scenario All` runs every **non-opt-in** scenario in registry order. Six are opt-in because they are minutes-scale or need something the machine may not have: `EdgePreview` (internet and an audio device), `CastingManual`, `CastingAutomatic`, `MixedProviders`, `ConversionRecovery`, and `CudaFloor` (each runs a real BookNLP analysis; `CudaFloor` also needs a card below compute capability 8.0 for its CUDA refusal).

Choose the narrowest scenario that exercises your change, then confirm the exit code. Every run appends a registered pure verdict to its report entry and the harness derives the exit code from those verdicts; a scenario that mutates its own success criterion has stopped proving anything.

## What a run produces

Evidence lands under `.work/scratch/smoke/evidence/` as JSON, screenshots, and logs, with a run summary in `.work/scratch/smoke/smoke-report.json`. A conversion's visible reason is the `ConversionFailure` element (AutomationId `ConversionFailure`); `ConversionStatus` carries only the stage and counts, so a status-only capture cannot name why it stopped. The casting and EdgePreview flows report the run facts their parent observed — book, app path, release identity, catalog mechanism and fixture presence, the worker job as recorded, exit code, and orphan pids — and no field projected from the worker's steps, so a renamed step fails by the criterion that names it instead of leaving a null report entry. A committed sample under `build/smoke/samples/` is the recorded report of a passing run, and the scenario's record declares it by file name (`-Sample 'ConfigFailure.json'`); the verdict suite replays those samples in `-Mode Verify`, so a sample is executable truth, not decoration.

Regenerating a sample means running the scenario for real and committing the report under the file name its record declares, written by the final scenario code: any change to the scenario's evidence steps or verdict means rerunning before copying. Hand-editing recorded evidence is forbidden — if the app's behaviour legitimately changed, the scenario and its verdict change first, then a run produces the new sample.

A sample exists only if a live run produced it, and a scenario is proven exactly when its record declares one. `BookAnalysis`, `AnalysisAssets`, `AnalysisInterrupt`, and `EdgePreview` have never been recorded on this machine's prerequisites, so their records carry no `-Sample`/`-Mutation` pair and the suite prints `unproven: 4 scenarios have no live sample: <names>`. Unproven is neither a pass nor a failure: those scenarios still run live when their prerequisites are present, and recording one means committing that run's report and adding its `-Sample` and `-Mutation` to the record in `build/smoke/scenarios/`. The other nine scenarios are proven by their committed recordings, and a record whose declared sample is missing is refused by the registry loader before the suite runs.

## Isolation, and what it does not cover

Every scenario's app and UIA driver run on that scenario's own ghost win32 desktop (`CreateDesktopW` + `CreateProcessW` `lpDesktop`, same session, no `SwitchDesktop`), so the user's desktop never changes and input cannot reach the run. The run still fails if any smoke process ends up owning the user's foreground window, sampled before and after. Start the run from a background or hidden console, per the [local rules](../../AGENTS.md).

Two facts follow from the ghost desktop and must stay: close the app through `Request-AppClose` / `Close-AppWindow` (a raw `WM_CLOSE`), because `WindowPattern.Close()` returns success without closing there; and expect screenshots to show a blank WPF client area, because `PrintWindow` cannot capture the hardware-rendered surface. State evidence is the report JSON and UIA reads.

Sound is not isolated. `EdgePreview`'s preview speech and the 440 Hz WAV fixture are audible on the default audio device; the desktop hides windows and input, not audio.

## Honesty fields

An evidence record states what was and was not exercised, in fields the verdict can read: `network.exercised` is `$false` for the offline analysis path; the fixture-staged catalog is recorded as a substitution wherever the app would otherwise reach the live Edge service; `ConversionRecovery` records the orphaned workers its hard kill left, so the wait that reclaims them is visible rather than assumed; `CastingManual` proves a catalog refresh happened by reading the fixture's catalog-request log in the app copy's `workers/edge/`, not by catching the refresh button disabled.

Never round a substitution up to a proof. A deterministic fixture worker proves the workflow, never the service; the analysis being real and offline does not make the synthesis real.

## Adding a scenario

Adding a scenario is one record file under `build/smoke/scenarios/` — declared with `New-SmokeScenario` with a description, an opt-in choice, a positive timeout when it has a worker flow, the worker fields it needs, and its verdict function name — plus, when the scenario has a recording, exactly one sample file under `build/smoke/samples/` that the record declares by name. List the record file in `$script:ScenarioFiles` in catalog order. When the scenario has flow parts, give it `build/smoke/flows/<Name>/` with exactly `Prepare.ps1`, `ParentFlow.ps1`, and `WorkerFlow.ps1`, and add the one load-time `$null = Assert-SmokeFlowParts -Name '<Name>'` call so the registry validates that list by name; each record phase is then a one-line `Invoke-SmokeFlowPhase` call naming the scenario and phase. Write its parent flow to record named steps with the shared evidence recorder and the shared UIA driver rather than a private helper. Write its pure verdict in `build/verdicts/` so the pass/fail decision is a function of the recorded observations.

To prove it, run the scenario for real, commit the report the run wrote as that sample file, and declare the pair on the record: `-Sample '<file>.json'` and `-Mutation @{ Step = '<step>'; Field = '<field>'; Value = <value>; Criterion = '<step>.<field>' }`. The mutation is the one-field corruption the verdict must fail, so its criterion must appear among the verdict's failures once the corruption is applied.

A scenario whose prerequisites this machine lacks ships with no sample: its record carries no `-Sample`/`-Mutation`, which is what makes it unproven. That is a recorded gap, not a licence to hand-write evidence.

The registry loader rejects a scenario file that is not listed in its manifest, a record whose name differs from its file, a duplicated scenario name, and a record whose shape is wrong or whose verdict function, sample, or mutation is not real — a missing verdict function, a missing sample, a mutation naming a step or field the sample lacks, or a mutation whose criterion the verdict never emits. The verdict self-test proves each of those record refusals once. The harness rejects a worker job carrying an undeclared field at dispatch.
