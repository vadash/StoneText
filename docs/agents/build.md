# Build

For anything that compiles, stages, or publishes. `build/BuildHarness.ps1` owns the work-root layout and environment redirection; never re-create either by hand.

## Prerequisites

Two installs; the build downloads the rest into `.work/cache`.

```powershell
winget install Microsoft.DotNet.SDK.10   # 10.x at or above 10.0.303 (global.json)
winget install Microsoft.PowerShell      # 7.4 or later, as pwsh
```

- `-Mode Publish -Manual` downloads the private CUDA component, so set `GH_TOKEN` (or `GITHUB_TOKEN`) with `repo` scope: `[Environment]::SetEnvironmentVariable('GH_TOKEN', (gh auth token), 'User')`. Without it the download fails.
- The CUDA toolkit, `nvcc`, Rust and Visual Studio are not needed: the pinned component ships its own executable and runtime DLLs.
- `build/tools/Set-GitHooks.ps1` needs the pinned PSScriptAnalyzer, which the first `build/Invoke-Init.ps1` stages.

## Entry points

Run them from the repository root under `pwsh` (PowerShell 7.4 or later). Each loads `build/BuildHarness.ps1` before its first child, and that load refuses a Windows PowerShell host by name rather than failing later inside a dot-sourced part.

| Command | Does | Wall time |
| --- | --- | --- |
| `build/Invoke-Fast.ps1` | one Debug build, then the `Tier!=Slow` tier with `--no-build`, inside one 180 s budget (`-BudgetSeconds` 1..180); needs a tree `build/Invoke-Build.ps1` already bootstrapped; evidence lands in `.work/scratch/tmp/fast` | ≤180 s |
| `build/Invoke-Checks.ps1 -Mode Verify` | self-tests, then `Invoke-Build -AppOnly`, `dotnet format --verify-no-changes`, PowerShell format and lint, the source-size gate, the fast test tier, and the line-count report | ~2 min |
| `build/Invoke-Checks.ps1 -Mode Verify -Slow -EndOfBigTicket` | the same, then the slow tier | +8 test files |
| `build/Invoke-Checks.ps1 -Mode Publish -Manual` | clears the release folder, then a self-contained `win-x64` publish, worker runtimes, FFmpeg, Phonon, bundle manifest, and re-verify every number; prints the exe path | 124–203 s warm; 19 min on this host after a release clear |
| `build/Invoke-Portable.ps1` | hard-link the current release into `.work/portable/StoneText-<version>-win-x64`; the release need not match its manifest totals; copies the shipped `config.json` sample and ships an empty `data` folder; stages the tree, verifies it against the release, clears the whole portable root with the guarded clear, then swaps | ~7 min for 53k files on this host |
| `build/Invoke-Init.ps1` | download every pinned tool into `.work/cache`, seed the cache on empty `.work` | ~3 min cold cache |
| `build/Invoke-Init.ps1 -WorkerManifest` | re-derive `build/worker-manifest.json` from its pins | ~90 s |
| `build/Invoke-Check.ps1` | one size-plus-mtime pass over the release inside a fixed 120 s budget (`-BudgetSeconds` 1..120); refuses a missing release by name | seconds warm |
| `build/Invoke-Check.ps1 -Clear` | delete `.work/scratch` and `.work/portable`, keep the cache | seconds |
| `build/Invoke-Ship.ps1` | publish the app and assemble the portable bundle from the source version; clears staging trash first, refuses a stale release with run-publish and never auto-publishes; a no-change publish re-verifies within 120 s (portable assembly is untimed) | 120 s publish, portable untimed |
| `build/tools/Invoke-ContainmentProbe.ps1 -Phase Before\|After\|Compare` | capture machine state, then diff the captures | seconds |
| `build/checks/Format-PowerShell.ps1` | rewrite every tracked PowerShell file to the settings layout; `-Check` reports instead | ~25 s |
| `build/tools/Set-GitHooks.ps1` | point `core.hooksPath` at the generated `build/git-hooks`: pre-commit formats, lints and size-checks the staged files, pre-push runs the fast lane | instant |

Only `-Mode Publish -Manual` produces a release; Verify, the pre-push fast lane, and smoke never publish. Both modes require a .NET 10 SDK at or above 10.0.303, selected by `global.json`; Publish refuses one outside that range by name.

Release staging hard-links the immutable worker assets and copies the rest ([ADR-0009](../adr/0009-hardlink-staging.md)): each worker runtime's packages link from its `.work/cache/vendor/<runtime>` tree, which a rebuild replaces whole by one move from `.work/scratch`, and the release links from that staged bundle. Publish clears its release folder before `dotnet publish`, so the folder is a delete-and-replace source and `build/Invoke-Portable.ps1` can hard-link the whole tree into `.work/portable` without copying a byte ([ADR-0024](../adr/0024-portable-assembly-trusts-the-release-folder.md)).

`-Mode Verify` calls `Invoke-Build.ps1 -AppOnly` for its build step, so one script owns every download. A cold `.work/cache` downloads the pinned Python, model, wheel and toolset assets; later runs stage only changes, and a staged worker bundle is reused until `-ForceResolve`.

## The CUDA component

The `cuda` Phonon component has no upstream build: `.github/workflows/phonon-cuda.yml` builds it from the pinned upstream commit on a dispatch, publishes the archive as an immutable release tagged for that build, and commits the consuming pin in the same run. Nothing local builds it or writes its pin; a rebuild means another dispatch under a new `-rN` tag, since the run refuses an existing one.

`-Mode Publish -Manual` downloads that archive like any other pinned asset; the private release resolves through GitHub's REST endpoint with `GH_TOKEN` (or `GITHUB_TOKEN`), since the browser URL alone answers a token with a not-found. Model, catalog and voice assets stay on the public Hub and take no token.

Two inputs live in the workflow and must move with the toolkit: the kernels compile as C++17 (`NVCC_APPEND_FLAGS`), and the executable delay-loads the CUDA driver so `--version` starts without a display driver while synthesis still requires one. The archive carries the executable's import closure, so the recorded `libraries` are what the binary loads, not a hand-written list.

## Where the files live

`build/` root holds the entry points and pinned records; each group's loader is the only file its callers dot-source. `build/core/` is the substrate every entry point loads — the process runner, `Download.ps1` (the one downloader), `Step.ps1`, evidence, verdicts, UIA, the part loader, and `core/harness/` for the layout, guarded clears and environment redirection. `build/bundle/` holds the pinned artifacts and release bundle, `build/phonon-cuda/` the CUDA composer and its self-test plus the entry point `.github/workflows/phonon-cuda.yml` runs to record its archive, `build/checks/` the gates, `build/tools/` the containment probe and git-hook installer. `build/smoke/`, `build/verdicts/`, `build/containment/` and `build/patches/` are unchanged locations.

## The work root

`Get-BuildLayout` in `build/BuildHarness.ps1` drives the child directories: `.work/cache` keeps `downloads`, `pip`, `hf`, `nuget`, `nuget-http`, `dotnet-home`, `python`, `vendor`; `.work/scratch` holds `checks`, `release`, `worker-bundle`, `smoke`, `test-run`, `probe`, `containment`, `obj`, `bin`, `agent`, and `tmp/<entry point>`.

`Initialize-BuildHarness` creates them all, migrates any legacy single-root path, and points `TEMP`, `TMP`, `DOTNET_CLI_HOME`, `DOTNET_BUNDLE_EXTRACT_BASE_DIR`, `NUGET_PACKAGES`, `NUGET_HTTP_CACHE_PATH`, `PIP_CACHE_DIR`, `HF_HOME`, `HF_HUB_CACHE`, `PYTHONDONTWRITEBYTECODE`, and the pip and dotnet no-prompt variables into them. The per-entry-point `tmp` child keeps two runs from sharing a temp directory.

The clear stages from `.work/.clear` and refuses any target that is not the absolute layout root, a strict child of `.work`, inside this repository, and not a reparse point; leftover entries after a clear are a named failure listing them.

## Deadlines

Every child starts through `build/core/ProcessRunner.ps1` with kill-on-close job ownership and a `-DeadlineSeconds`; a new step without one is a defect.

`build/Invoke-Fast.ps1` spends one budget for the whole invocation: it recomputes the seconds left before each step and passes that as the step's deadline, so the build and the test can never add up to more than `-BudgetSeconds`. A step that cannot start with at least one second left fails as `FAST LANE EXPIRED`. Expiry terminates the whole process tree and reaps it; it is a named failure, never a pass or a partial result.

## Adding a self-test

`Invoke-Checks.ps1 -Mode Verify` runs thirteen named checks before the build: the process-tree runner, build clear, build harness, evidence recorder, the verdict suite and its self-test, the smoke flow parts self-test, the bundle manifest, the Phonon bundle, the CUDA pin, the worker manifest's spaCy pin, the containment probe, and the hard-link self-test.

`Invoke-HookSelfTest` runs after the PSSA import, not with the others, because the formatter and the linter resolve their rules from the pin; it proves the pre-commit gate's rejections — an unformatted file, a stray byte-order mark, a lint finding, an oversized staged blob, and a partially staged file whose unstaged half must survive.

`-Mode Publish -Manual` runs `Invoke-HardLinkSelfTest` before the first staging step, so the linking mode proves the rule each link depends on; Verify runs it with the named checks before the build.

A new guard belongs in that block: write `Invoke-<Thing>SelfTest` in its module, call it beside the others, and prove the rejection that guard exists to make, one per defect class. A guard that only re-states what the production path already refuses on every run is not a self-test; delete it.

## Pinned facts

Versions, hashes, pins, and thresholds live in the build records — `build/publish.json`, `build/worker-manifest.json`, `build/ffmpeg-manifest.json`, `build/phonon-manifest.json`, `build/bundle/WorkerRuntimes.ps1`, `build/pip-booknlp-constraints.txt`. Read the record; never restate the number in prose. Every number in `bundle-manifest.json` is computed by hashing the release's own bytes at write time, and `build/bundle/BundleManifest.ps1` re-verifies every hashed section in the same run, so a record that disagrees with the release fails the publish.

Two record formats matter when you touch them: the layout table (`Get-BundleRequiredLayoutElements`) feeds both the writer and `Assert-BundleLayout`, so the record and the verifier cannot describe two layouts; and a manifest written before a section existed is a named failure telling you to re-publish, never a crash.

`build/worker-manifest.json` is committed, so every field must follow from the pins alone: the resolve drops pip's console-script launchers, whose bytes embed the installing interpreter's absolute path and whose RECORD rows would otherwise hash per machine, and the writer carries no timestamp. A rebuild on a second machine reproduces the file byte for byte; a change means a pin moved.

## Owned patches

Vendored packages stay upstream except for the narrow patches under `build/patches/`, each of which exists because a pinned dependency cannot meet a frozen contract. `build/patches/edge/select_96kbps_output.py` selects the 24 kHz 96 kbps mono MP3 output format that `edge-tts` hardcodes differently, and changes nothing else. Every patch fails loudly unless each target snippet matches exactly once, compiles, and passes the staging step, so an upstream release either matches or breaks the bundle at build time, never ships half-patched.

Prefer updating the dependency when the service changes; write a patch only for a contract upstream will not honour.
