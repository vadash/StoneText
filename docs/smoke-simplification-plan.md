# Smoke Simplification Plan

## Why the current smoke suite is broken by design

- **13,923 LOC** of PowerShell across 82 `.ps1` files (`build/smoke/`, `build/verdicts/`, `build/core/{Uia,Verdicts,Evidence}`) plus **3,563 LOC** of committed sample JSON (**17,486 LOC total** — 5.8× the size of all XAML in `src/`).
- **Four-way lockstep coupling on every UI tweak:** 61 UIA AutomationIds, 20 live UI-copy regexes, 22 `Wait-UiaSettle`/`Start-Sleep` delays, plus coordinated edits across `WorkerFlow.ps1`, `build/verdicts/*.ps1`, `build/smoke/samples/*.json`, and `-Mutation` entries in `build/smoke/scenarios/*.ps1`.
- **Heavy duplication of C# tests:** UI-workflow scenarios click through screens and assert rules already proven by `BookWorkflow` and ViewModel tests in `tests/StoneText.App.Tests/`.
- **Low-value sample/mutation ceremony:** Replaying historical JSON samples with 1-field mutations verifies verdict script self-consistency against stale recordings, not the live app.
- **Ghost-desktop UIA flakiness:** Blank `PrintWindow` screenshots, custom `WM_CLOSE` workarounds, UIA tree miss retries, and focus sensitivity.

**Guiding rule:** Prefer **delete** over demote. A fragile test is worse than no test. C# owns every workflow, screen state, and ViewModel rule; smoke owns *only* what C# cannot prove: the published self-contained portable bundle booting cleanly and talking to real OS/native/hardware runtimes.

## Delete outright

### 1. UI-workflow duplicate scenarios (8 scenarios)

Delete scenarios, their `build/smoke/flows/<Name>/` folders, their verdicts, and their samples:

- `Settings` — covered by `ConfigStoreTests` and `SettingsScreenTests`
- `ThemeToggle` — covered by `WindowPlacementTests` and shell VM tests
- `ImportInteraction` — UIA file-picker wrapper over import logic already tested in `BookWorkflowImportTests` and `DropImportTests`
- `CarryOverSurface` — covered by `CarryOver/*Tests.cs` and `CarryOverScreen*Tests.cs`
- `ConversionRecovery` (785 LOC) — covered by `ConversionRecoveryTests`, `FinalizationRecoveryTests`, `CleanupWorkflowTests`, `ConversionViewModelTests`
- `MixedProviders` — covered by `Conversion/*Tests.cs`, `Phonon/*Tests.cs`, `Edge/*Tests.cs`
- `OnlineAnalysis` (264 LOC, unproven) — covered by `Analysis/Online/*Tests.cs`
- `BookAnalysis` (628 LOC, 45 min timeout, unproven) — real offline BookNLP + UIA review/dock clicking; replace the bundle-offline-worker check with `BundleRelocation` / direct worker probe

### 2. Sample + mutation + pure verdict bureaucracy (~6.6k+ LOC)

Delete completely:

- `build/smoke/samples/` (all committed historical JSON captures)
- `build/verdicts/` (all pure verdict families)
- `build/core/Verdicts.ps1` and `build/core/EvidenceRecorder.ps1`
- `build/smoke/ScenarioFlow.ps1` (`Assert-SmokeFlowParts` and the forced 3-file `Prepare.ps1` / `ParentFlow.ps1` / `WorkerFlow.ps1` split)
- `build/smoke/fixtures/CachedAnalysis.json` and `CachedAnalysis.sha256`
- `build/smoke/desktop/` UIA screen drivers (`CastingFlow/`, `ReviewRows.ps1`, `CarryOver.ps1`, `Casting.ps1`, `CastingShell.ps1`, `DragDrop.ps1`, `Dialog.ps1`)
- Stale references to already-removed scenarios (`CastingManual`, `CastingAutomatic`, `CudaFloor`, `AnalysisInterrupt`) in `build/smoke/Invoke-DesktopSmoke.ps1`

## Keep (shrink to ~4–5 small packaging & hardware probes)

Each kept probe is a single plain PowerShell script (exit 0 on pass, throw / non-zero on failure — no samples, no mutations, no separate verdict file):

1. **Bundle boot & isolation** (consolidate `ConfigFailure`, `SecondCopy`, `BundleRelocation`):
   - Launches published `.work/portable/StoneText-win-x64/StoneText.exe` from a relocated non-ASCII path with `DOTNET_ROOT` poisoned and `DOTNET_MULTILEVEL_LOOKUP=0`.
   - Verifies clean exit / error refusal on invalid `config.json`, single-instance data lock refusal on second copy, and zero writes into the application folder.
   - Optionally runs one minimal offline worker handshake against the relocated bundle without UIA screen clicking.
2. **Hardware-gated GPU probes (opt-in, direct bundled binary/worker — no WPF UIA):**
   - `CudaSynthesis` — runs bundled CUDA Phonon runtime on Ampere+ GPU, asserts non-empty audio output and GPU telemetry.
   - `OmniVoiceSynthesis` — runs bundled OmniVoice CUDA worker directly, asserts non-empty WAV output.
3. **Live-service / audio device probe (opt-in, manual pre-release):**
   - `EdgePreview` — verifies live Edge TTS catalog + synthesis through the bundled Edge worker (direct worker probe; optional audio playback check).

## Target shape

- **Size:** ~1–2k LOC total across ~5–8 focused `.ps1` files (down from 17.5k LOC across 94 files).
- **No UIA AutomationId coupling:** Packaging and runtime probes verify process exit codes, files written, worker stdio JSON, and audio probes — not WPF button IDs or status copy.
- **Simple runner:** `build/smoke/Invoke-DesktopSmoke.ps1 -Scenario <name|All>` runs the selected probe scripts directly on an isolated desktop (when a window is launched) and exits non-zero on the first failure.

## Execution checklist

1. Remove the 8 duplicate scenarios, `build/smoke/samples/`, `build/verdicts/`, `build/core/Verdicts.ps1`, `build/core/EvidenceRecorder.ps1`, `build/smoke/ScenarioFlow.ps1`, `build/smoke/fixtures/CachedAnalysis.*`, and unused `build/smoke/desktop/` + `build/core/uia/` helpers.
2. Rewrite `BundleBoot` (covering `ConfigFailure`, `SecondCopy`, `BundleRelocation`) and convert `CudaSynthesis`, `OmniVoiceSynthesis`, and `EdgePreview` into direct, self-contained pass/fail probe scripts.
3. Simplify `build/smoke/Invoke-DesktopSmoke.ps1` and `build/smoke/ScenarioRegistry.ps1` (or fold the 4-entry registry into the runner).
4. Update [docs/agents/smoke.md](agents/smoke.md) and [docs/agents/build.md](agents/build.md) (remove retired Smoke sample / mutation / verdict / proof-drift vocabulary).
5. Verify with `BundleBoot` against a published portable bundle and confirm `DocScan` + `LfScan` pass.
