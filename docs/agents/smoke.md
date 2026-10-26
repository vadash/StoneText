# Smoke

`build/smoke/Invoke-DesktopSmoke.ps1` drives the published application on a throwaway Windows desktop. It is the only proof that reaches the real WPF surface, the real workers, and the real process tree, so it is where a UI or process claim is earned.

## Picking a scenario

`-ListScenarios` is the current list and the only source of truth for names, descriptions, and opt-in status — the registry (`build/smoke/ScenarioRegistry.ps1`) owns them, and its self-test fails the build if a scenario's declared worker fields or timeout drift.

`-Scenario All` runs every **non-opt-in** scenario in registry order. Five are opt-in because they are minutes-scale or need something the machine may not have: `EdgePreview` (internet and an audio device), `ContainerProbe` (elevated grants — see [history.md, AppContainer](../history.md)), `CastingManual`, `CastingAutomatic`, and `ConversionRecovery` (each runs a real BookNLP analysis).

Choose the narrowest scenario that exercises your change, then confirm the exit code. Every run appends a registered pure verdict to its report entry and the harness derives the exit code from those verdicts; a scenario that mutates its own success criterion has stopped proving anything.

## What a run produces

Evidence lands under `.work/scratch/smoke/evidence/` as JSON, screenshots, and logs, with a run summary in `.work/scratch/smoke/smoke-report.json`. A committed sample under `build/smoke/samples/<Name>.json` is the recorded report of a passing run; the verdict suite replays those samples in `-Mode Verify`, so a sample is executable truth, not decoration.

Regenerating a sample means running the scenario for real. Hand-editing recorded evidence is forbidden — if the app's behaviour legitimately changed, the scenario and its verdict change first, then a run produces the new sample.

## Isolation, and what it does not cover

Every scenario's app and UIA driver run on that scenario's own ghost win32 desktop (`CreateDesktopW` + `CreateProcessW` `lpDesktop`, same session, no `SwitchDesktop`), so the user's desktop never changes and input cannot reach the run. The run still fails if any smoke process ends up owning the user's foreground window, sampled before and after. Start the run from a background or hidden console, per the [local rules](../../AGENTS.md).

Two facts follow from the ghost desktop and must stay: close the app through `Request-AppClose` / `Close-AppWindow` (a raw `WM_CLOSE`), because `WindowPattern.Close()` returns success without closing there; and expect screenshots to show a blank WPF client area, because `PrintWindow` cannot capture the hardware-rendered surface. State evidence is the report JSON and UIA reads.

Sound is not isolated. `EdgePreview`'s preview speech and the 440 Hz WAV fixture are audible on the default audio device; the desktop hides windows and input, not audio.

## Honesty fields

An evidence record states what was and was not exercised, in fields the verdict can read: `network.exercised` is `$false` for the offline analysis path; the fixture-staged catalog is recorded as a substitution wherever the app would otherwise reach the live Edge service; a hard kill's leftover files are recorded as sweep cases rather than cleaned up silently.

Never round a substitution up to a proof. A deterministic fixture worker proves the workflow, never the service; the analysis being real and offline does not make the synthesis real.

## Adding a scenario

Declare it with `New-SmokeScenario` in `build/smoke/scenarios/`, giving it a description, an opt-in choice, a positive timeout when it has a worker flow, and the worker fields it needs. Write its parent flow to record named steps with the shared evidence recorder and the shared UIA driver rather than a private helper. Write its pure verdict in `build/verdicts/` so the pass/fail decision is a function of the recorded observations, then run it once and commit the sample.

The registry self-test rejects a scenario whose required keys are missing, whose timeout contradicts its worker flow, whose worker fields collide with the reserved job fields, or whose recorded sample has drifted from its verdict.
