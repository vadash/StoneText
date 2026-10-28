# Smoke

`build/smoke/Invoke-DesktopSmoke.ps1` drives the published application on a throwaway Windows desktop. It is the only proof that reaches the real WPF surface, the real workers, and the real process tree, so it is where a UI or process claim is earned.

## Picking a scenario

`-ListScenarios` is the current list and the only source of truth for names, descriptions, and opt-in status — the registry (`build/smoke/ScenarioRegistry.ps1`) owns them, and its loader refuses an unlisted scenario file, a record whose name differs from its file, a duplicated name, and an unregistered verdict.

A scenario file is the record and nothing else: `-Prepare`, `-ParentFlow`, and `-WorkerFlow` each dot-source the one part holding their body from `build/smoke/flows/<Name>/` and call it. The parts cannot live beside the record because the scenarios directory must hold exactly one listed file per record, and each phase loads its own part because the registry invokes a record with `&`, so the scope it was created in is gone by the time a phase runs. The shared desktop helpers live in `build/smoke/desktop/` behind `build/smoke/WorkerDesktop.ps1`, and the fixtures behind `build/smoke/SmokeHelpers.ps1` in `build/smoke/fixtures/`.

`-Scenario All` runs every **non-opt-in** scenario in registry order. Four are opt-in because they are minutes-scale or need something the machine may not have: `EdgePreview` (internet and an audio device), `CastingManual`, `CastingAutomatic`, and `ConversionRecovery` (each runs a real BookNLP analysis).

Choose the narrowest scenario that exercises your change, then confirm the exit code. Every run appends a registered pure verdict to its report entry and the harness derives the exit code from those verdicts; a scenario that mutates its own success criterion has stopped proving anything.

## What a run produces

Evidence lands under `.work/scratch/smoke/evidence/` as JSON, screenshots, and logs, with a run summary in `.work/scratch/smoke/smoke-report.json`. A committed sample under `build/smoke/samples/<Name>.json` is the recorded report of a passing run; the verdict suite replays those samples in `-Mode Verify`, so a sample is executable truth, not decoration.

Regenerating a sample means running the scenario for real. Hand-editing recorded evidence is forbidden — if the app's behaviour legitimately changed, the scenario and its verdict change first, then a run produces the new sample.

A sample exists only if a live run produced it. `BookAnalysis`, `AnalysisAssets`, `AnalysisInterrupt`, `EdgePreview`, `CastingManual`, and `CastingAutomatic` have never been recorded on this machine's prerequisites, so they carry no sample and the suite prints `unproven: 6 scenarios have no live sample: <names>`. Unproven is neither a pass nor a failure: those scenarios still run live when their prerequisites are present, and recording one means committing that run's report and deleting the name from `$script:UnprovenScenarios` in `build/Verdicts.ps1`. The other six scenarios are proven by their committed recordings, and a missing sample for one of those still fails the suite loudly.

## Isolation, and what it does not cover

Every scenario's app and UIA driver run on that scenario's own ghost win32 desktop (`CreateDesktopW` + `CreateProcessW` `lpDesktop`, same session, no `SwitchDesktop`), so the user's desktop never changes and input cannot reach the run. The run still fails if any smoke process ends up owning the user's foreground window, sampled before and after. Start the run from a background or hidden console, per the [local rules](../../AGENTS.md).

Two facts follow from the ghost desktop and must stay: close the app through `Request-AppClose` / `Close-AppWindow` (a raw `WM_CLOSE`), because `WindowPattern.Close()` returns success without closing there; and expect screenshots to show a blank WPF client area, because `PrintWindow` cannot capture the hardware-rendered surface. State evidence is the report JSON and UIA reads.

Sound is not isolated. `EdgePreview`'s preview speech and the 440 Hz WAV fixture are audible on the default audio device; the desktop hides windows and input, not audio.

## Honesty fields

An evidence record states what was and was not exercised, in fields the verdict can read: `network.exercised` is `$false` for the offline analysis path; the fixture-staged catalog is recorded as a substitution wherever the app would otherwise reach the live Edge service; `ConversionRecovery` records the orphaned workers its hard kill left, so the wait that reclaims them is visible rather than assumed; `CastingManual` proves a catalog refresh happened by reading the fixture's catalog-request log in the app copy's `workers/edge/`, not by catching the refresh button disabled.

Never round a substitution up to a proof. A deterministic fixture worker proves the workflow, never the service; the analysis being real and offline does not make the synthesis real.

## Adding a scenario

Declare it with `New-SmokeScenario` in `build/smoke/scenarios/`, giving it a description, an opt-in choice, a positive timeout when it has a worker flow, and the worker fields it needs. Write its parent flow to record named steps with the shared evidence recorder and the shared UIA driver rather than a private helper. Write its pure verdict in `build/verdicts/` so the pass/fail decision is a function of the recorded observations, then run it once and commit the sample.

A scenario whose prerequisites this machine lacks ships with no sample and its name in `$script:UnprovenScenarios`; that is a recorded gap, not a licence to hand-write evidence.

The registry loader rejects a scenario file that is not listed in its manifest, a record whose name differs from its file, a duplicated scenario name, and a record whose shape or verdict registration is wrong; the harness rejects a worker job carrying an undeclared field at dispatch. The registry self-test keeps one rejection proof for a malformed record and one for a duplicated name.
