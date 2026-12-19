# Smoke

`build/smoke/Invoke-DesktopSmoke.ps1` runs small pass/fail packaging and hardware probes against the published portable bundle. C# tests in `tests/StoneText.App.Tests/` own every workflow, screen state, and ViewModel rule; smoke owns only what C# cannot prove: the published self-contained portable bundle booting cleanly on an isolated desktop and talking to real OS, native, and hardware runtimes.

## What smoke drives

Smoke runs against `.work/portable/StoneText-win-x64`, the bundle that `build/Invoke-Assemble.ps1` assembled from the cache and `build/Invoke-Publish.ps1` published. The folder name is fixed, not derived from a version. Smoke never builds, fetches, or publishes: a missing bundle or a missing file in it is a named refusal (`Publish output not found: <path>`, or `publish output has no <file>; run build/Invoke-Assemble.ps1 first`), not an implicit build.

Prepare it once:

```powershell
pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Fetch.ps1
pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Assemble.ps1
```

## Running smoke

```powershell
pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/smoke/Invoke-DesktopSmoke.ps1 -ListScenarios
pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/smoke/Invoke-DesktopSmoke.ps1 -Scenario BundleBoot
```

`-Scenario All` (the default) runs every non-opt-in probe in catalog order and exits non-zero on the first failure. `-PublishDir` overrides the bundle folder (default `.work/portable/StoneText-win-x64`). The runner snapshots `PublishDir/config.json` before running and restores it afterward as a belt-and-braces guard, and poisons `DOTNET_ROOT`, `DOTNET_ROOT_X86`, and `DOTNET_MULTILEVEL_LOOKUP=0` so every launch proves self-contained boot.

## Probes

Each probe is one plain PowerShell script under `build/smoke/scenarios/` (exit 0 on pass, throw on failure — no UIA AutomationId coupling, no samples, no mutations, no separate verdict scripts):

| Probe | Default / Opt-in | Proves |
| --- | --- | --- |
| `BundleBoot` | default | Relocated non-ASCII bundle boot from a foreign working directory, `DOTNET_ROOT` isolation, `.stonetext.lock` acquisition, clean `WM_CLOSE` shutdown, offline BookNLP worker handshake, bundled FFmpeg `libopus` with empty `PATH`, zero writes or bytecode into the application folder, second-copy single-instance refusal, and invalid-config refusal. |
| `CudaSynthesis` | opt-in | Ampere+ GPU (`compute_cap >= 8.0`): runs bundled `runtime/phonon-cuda/ptts.exe` directly and asserts GPU telemetry and non-empty WAV output via bundled `ffprobe`. |
| `OmniVoiceSynthesis` | opt-in | CUDA GPU: runs bundled `workers/omnivoice/worker.py --synth-check` directly and asserts GPU telemetry and non-empty WAV output. |
| `EdgePreview` | opt-in | Live Edge TTS service: drives bundled `workers/edge/worker.py` over stdio JSON for live catalog fetch and synthesis of the fixed preview sentence, asserting non-empty MP3 output via bundled `ffprobe`. |

Hardware and live-service probes (`CudaSynthesis`, `OmniVoiceSynthesis`, `EdgePreview`) are opt-in and direct — they invoke the bundled binary or worker directly without WPF UI automation. `EdgePreview` is once-and-done: rerun it only when the Edge worker or its dependencies change.

## Isolation

`BundleBoot` launches `StoneText.exe` on a throwaway Win32 ghost desktop (`CreateDesktopW` + `CreateProcessW` `lpDesktop`, same session, no `SwitchDesktop`) with kill-on-close job ownership (`StoneText.Build.TreeJob`), finds its visible top-level windows with `EnumDesktopWindows`, and closes them with `PostMessageW(WM_CLOSE)`. Start every run from a background or hidden console; if any launched smoke PID ends up owning the user's foreground window (`GetForegroundWindow`), the runner fails with `Focus preserved: False`.
