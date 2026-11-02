# Build

Steps for anything that compiles, stages, or publishes. The commands are the interface; `build/BuildHarness.ps1` owns the work-root layout and the environment redirection, so run them from a background console under the [local rules](../../AGENTS.md) and never re-create the layout by hand.

## Prerequisites

A fresh machine needs two installs; everything else is downloaded into `.work/cache` by the build.

```powershell
winget install Microsoft.DotNet.SDK.10   # 10.x at or above 10.0.303 (global.json)
winget install Microsoft.PowerShell      # 7.4 or later, as pwsh
```

- `-Mode Publish` downloads the private CUDA component, so export `GH_TOKEN` (or `GITHUB_TOKEN`) with `repo` scope: `[Environment]::SetEnvironmentVariable('GH_TOKEN', (gh auth token), 'User')`. Without it the download is expected to fail.
- The CUDA toolkit, `nvcc`, Rust and Visual Studio are not needed: the pinned component ships its own executable and runtime DLLs. Only `.github/workflows/phonon-cuda.yml` rebuilds it.
- Run `build/tools/Set-GitHooks.ps1` once per clone to install the pre-commit gate. It needs the pinned PSScriptAnalyzer, which the first `-Mode Verify` stages.

## Entry points

Run every one from the repository root, under `pwsh` (PowerShell 7.4 or later). Each loads `build/BuildHarness.ps1` before its first child, so containment and deadlines hold for the whole tree, and that load refuses a Windows PowerShell host by name rather than failing later inside a dot-sourced part.

| Command | Does | Wall time |
| --- | --- | --- |
| `build/Invoke-Checks.ps1 -Mode Verify` | self-tests, then `Invoke-Build -AppOnly`, `dotnet format --verify-no-changes`, PowerShell format and lint, the source-size gate, the fast test tier, and the line-count report | ~2 min |
| `build/Invoke-Checks.ps1 -Mode Verify -Slow` | the same, then the slow tier | +8 test files |
| `build/Invoke-Checks.ps1 -Mode Publish` | clears the release folder, then a self-contained `win-x64` publish, worker runtimes, FFmpeg, Phonon, bundle manifest, and re-verify every number; prints the exe path | 124–203 s warm; 19 min on this host after a release clear |
| `build/Invoke-Portable.ps1` | hard-link the current release into `.work/portable/StoneText-<version>-win-x64`; the release need not match its manifest totals; copies the shipped `config.json` sample and ships an empty `data` folder; stages the tree, verifies it against the release, clears the whole portable root with the guarded clear, then swaps | ~7 min for 53k files on this host |
| `build/Invoke-Build.ps1` | download every pinned tool into `.work/cache`, then restore and build | ~3 min cold cache |
| `build/Invoke-Build.ps1 -AppOnly` | FFmpeg and PSScriptAnalyzer only, then restore and build | seconds warm |
| `build/Invoke-Build.ps1 -WorkerManifest` | re-derive `build/worker-manifest.json` from its pins | ~90 s |
| `build/smoke/Invoke-DesktopSmoke.ps1 -ListScenarios` | list smoke scenarios | instant |
| `build/smoke/Invoke-DesktopSmoke.ps1 -Scenario <Name\|All>` | run smoke scenarios; see [smoke.md](smoke.md) | per scenario |
| `build/Clear-Work.ps1` | delete `.work/scratch` and `.work/portable`, keep the cache | seconds |
| `build/Clear-Work.ps1 -Force` | delete `.work/cache` after printing the re-download cost | seconds |
| `build/tools/Invoke-ContainmentProbe.ps1 -Phase Before\|After\|Compare` | capture machine state, then diff the captures | seconds |
| `build/checks/Format-PowerShell.ps1` | rewrite every tracked PowerShell file to the settings layout; `-Check` reports instead | ~25 s |
| `build/tools/Set-GitHooks.ps1` | point `core.hooksPath` at the generated `build/git-hooks` pre-commit gate | instant |

Only `-Mode Publish` produces a release, and its last line prints the exe path. Both modes require a .NET 10 SDK at or above 10.0.303, and `global.json` selects it. Publish refuses a version outside that range by name.

Release staging hard-links the immutable worker assets and copies the rest, as [ADR-0009](../adr/0009-hardlink-staging.md) decides. Each worker runtime's packages link from its `.work/cache/vendor/<runtime>` tree, which a rebuild replaces whole by one move from `.work/scratch`; the release links from the staged bundle. Publish clears its release folder before `dotnet publish`, so the folder is a delete-and-replace source, and `build/Invoke-Portable.ps1` can hard-link the whole release tree into `.work/portable` without copying a byte ([ADR-0024](../adr/0024-portable-assembly-trusts-the-release-folder.md)).

`Invoke-Checks -Mode Verify` calls `Invoke-Build.ps1 -AppOnly` for its build step, so one script owns every download and the gate never re-implements one. The first run on a cold `.work/cache` downloads the pinned Python, model, wheel and toolset assets; later runs stage only what changed, and an already staged worker bundle is reused until `-ForceResolve` asks otherwise.

## The CUDA component

The `cuda` Phonon component has no upstream build, so `.github/workflows/phonon-cuda.yml` builds it from the pinned upstream commit on a dispatch, publishes the archive as an immutable release tagged for that build, and commits the pin that consumes it in the same run. Nothing local builds it and nothing local writes its pin: to rebuild, dispatch again under a new `-rN` tag, because the run refuses a tag that already exists.

`-Mode Publish` then downloads that archive like any other pinned asset. The release lives in this private repository, so the download resolves the asset through GitHub's REST endpoint with `GH_TOKEN` (or `GITHUB_TOKEN`) and needs one of them in the environment; the archive's browser URL alone answers a token with a not-found. Model, catalog and voice assets stay on the public Hub and take no token.

The build's two non-obvious inputs live in the workflow and must move with the toolkit: the kernels are compiled as C++17 (`NVCC_APPEND_FLAGS`), and the executable delay-loads the CUDA driver so `--version` starts on a machine without a display driver while synthesis still requires one. The archive carries the executable's import closure, so the recorded `libraries` are what the binary loads rather than a hand-written list.

## Where the files live

`build/` root holds the entry points and the pinned records. Everything else is grouped by role, and each group's loader is the only file its callers dot-source.

- `build/core/`: the substrate every entry point loads — the process runner, the one downloader (`Download.ps1`), the step helpers (`Step.ps1`), evidence, verdicts, UIA, the part loader, and `core/harness/` for the work-root layout, the guarded clears and the environment redirection.
- `build/bundle/`: the pinned artifacts and the release bundle — worker runtimes and their rail, FFmpeg, Phonon, and the bundle manifest.
- `build/phonon-cuda/`: the CUDA component's composer and self-test, plus the entry point `.github/workflows/phonon-cuda.yml` runs to record the archive it published. Nothing local runs that entry point; the workflow owns the build and the release.
- `build/checks/`: the gates — PowerShell format and lint, the pre-commit hook, the source-size limit, and the line-count report.
- `build/tools/`: one-shot tools — the containment probe and the git-hook installer.
- `build/smoke/`, `build/verdicts/`, `build/containment/`, `build/patches/`: unchanged locations.

## The work root

Three roots, all driven by `Get-BuildLayout` in `build/BuildHarness.ps1`. Everything generated goes under them.

- `.work/cache` survives scratch clears: `downloads`, `pip`, `hf`, `nuget`, `nuget-http`, `dotnet-home`, `python`, `vendor`.
- `.work/scratch` is disposable: `checks`, `release`, `worker-bundle`, `smoke`, `test-run`, `probe`, `containment`, `obj`, `bin`, `agent`, and `tmp/<entry point>`.
- `.work/portable` is the assembled portable bundle; a default clear deletes it, because the next publish rebuilds it.

`Initialize-BuildHarness` creates those directories, migrates any legacy single-root path, and points `TEMP`, `TMP`, `DOTNET_CLI_HOME`, `DOTNET_BUNDLE_EXTRACT_BASE_DIR`, `NUGET_PACKAGES`, `NUGET_HTTP_CACHE_PATH`, `PIP_CACHE_DIR`, `HF_HOME`, `HF_HUB_CACHE`, `PYTHONDONTWRITEBYTECODE`, and the pip and dotnet no-prompt variables into them. Each entry point gets its own `tmp` child, so two runs cannot share a temp directory.

The clear script deletes with one `robocopy /MIR` pass from `.work/.clear` — seconds for several GB, where Explorer or `Remove-Item` can take minutes — and refuse any target that is not the absolute layout root, a strict child of `.work`, inside this repository, and not a reparse point. Leftover entries after a clear are a named failure listing them.

## Deadlines

Every child starts through `build/core/ProcessRunner.ps1` with a finite positive wall-clock deadline and kill-on-close job ownership. Expiry terminates the whole process tree and is a **named failure** — never a success, a report, or a partial result. When adding a step, pass a `-DeadlineSeconds`; there is no unbounded form.

## Adding a self-test

`Invoke-Checks.ps1 -Mode Verify` runs thirteen named checks before the build: the process-tree runner, build clear, build harness, evidence recorder, the verdict suite and its self-test, the smoke flow parts self-test, the bundle manifest, the Phonon bundle, the CUDA pin, the worker manifest's spaCy pin, the containment probe, and the hard-link self-test.

One more runs after the PSSA import rather than with the others, because the formatter and the linter both resolve their rules from the pin: `Invoke-HookSelfTest` proves the pre-commit gate's rejections — an unformatted file, a stray byte-order mark, a lint finding, an oversized staged blob, and a partially staged file whose unstaged half must survive.

`-Mode Publish` runs the hard-link self-test before the first staging step, so the mode that links the worker assets into the release proves the rule each link depends on; Verify runs the same `Invoke-HardLinkSelfTest` with the named checks before the build.

A new guard belongs in that block: write `Invoke-<Thing>SelfTest` in its module, call it beside the others, and prove the rejection that guard exists to make, one per defect class. A guard that only re-states what the production path already refuses on every run is not a self-test; delete it.

## Pinned facts

Doctrine, not discovery: versions, hashes, pins, and thresholds live in the build records and the manifest — `build/publish.json`, `build/worker-manifest.json`, `build/ffmpeg-manifest.json`, `build/phonon-manifest.json`, `build/bundle/WorkerRuntimes.ps1`, `build/pip-booknlp-constraints.txt`. Read the record; never restate the number in prose. Every number in `bundle-manifest.json` is computed by hashing the release's own bytes at write time, and `build/bundle/BundleManifest.ps1` re-verifies every section in the same run, so a record that disagrees with the release fails the publish instead of shipping.

Two record formats matter when you touch them: the layout table (`Get-BundleRequiredLayoutElements`) feeds both the writer and `Assert-BundleLayout`, so the record and the verifier cannot describe two layouts; and a manifest written before a section existed is a named failure telling you to re-publish, never a crash.

`build/worker-manifest.json` is committed, so every field in it must be a function of the pins alone: the resolve drops pip's console-script launchers, whose bytes embed the installing interpreter's absolute path and whose RECORD rows would otherwise hash differently per machine, and the writer carries no timestamp. A rebuild on a second machine reproduces the file byte for byte; a rebuild that would change it means a pin moved.

## Owned patches

Vendored packages stay upstream except for the narrow patches under `build/patches/`, each of which exists because a pinned dependency cannot meet a frozen contract. `build/patches/edge/select_96kbps_output.py` selects the 24 kHz 96 kbps mono MP3 output format that `edge-tts` hardcodes differently, and changes nothing else. Every patch fails loudly unless each target snippet matches exactly once, compiles, and is verified by the staging step — so an upstream release either matches or breaks the bundle at build time, never ships half-patched.

Prefer updating the dependency when the service changes; write a patch only for a contract upstream will not honour.

