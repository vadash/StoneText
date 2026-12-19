# Build

For anything that compiles, stages, or publishes. `build/BuildKit.ps1` owns the work-root layout, the environment redirect, the bounded child runner, the robocopy rule, the ready markers, and the portable folder name. Never re-create any of them by hand.

## Prerequisites

Two installs; Fetch downloads the rest into `.work/cache`.

```powershell
winget install Microsoft.DotNet.SDK.10   # 10.x (global.json)
winget install Microsoft.PowerShell      # 7.4 or later, as pwsh
```

- Define `GH_TOKEN` (or `GITHUB_TOKEN`) with `repo` scope before Fetch when the pinned CUDA Phonon release is private: `[Environment]::SetEnvironmentVariable('GH_TOKEN', (gh auth token), 'User')`. Without it that download fails.
- Define `HF_TOKEN` (or `HUGGING_FACE_HUB_TOKEN`) before Fetch, with the pyannote model terms accepted on the Hub: the speaker-diarization snapshot is gated, so its one build-time download needs the user's token. The build reads it from the environment only; it is never written to the cache, the manifest, or a log.
- The CUDA toolkit, `nvcc`, Rust and Visual Studio are not needed: the pinned component ships its own executable and runtime DLLs.
- `build/tools/Set-GitHooks.ps1` needs no pinned tool; it writes the hook files and sets `core.hooksPath`.

First fetch cheatsheet, in the shell that will run Fetch (`User`-scope variables reach only processes started after the set):

```powershell
$env:HF_TOKEN  # must print the token; empty means this shell predates the set
# Accept terms as the token owner, then expect 200:
# https://huggingface.co/pyannote/speaker-diarization-3.1
# https://huggingface.co/pyannote/segmentation-3.0
curl.exe -H "Authorization: Bearer $env:HF_TOKEN" -o NUL -w "%{http_code}`n" https://huggingface.co/pyannote/speaker-diarization-3.1/resolve/main/config.yaml
build/Invoke-Fetch.ps1      # resumes after ready units; a 403 aborts the unit, fix the token/terms and rerun
build/Invoke-Assemble.ps1   # relinks and publishes; run alone for app-only changes
# A 403 followed by "adopting the existing cache" leaves a lying marker: Remove-Item .work/cache/.state/<unit>.ready, then Fetch again.
```

## Entry points

Run them from the repository root under `pwsh` (PowerShell 7.4 or later). Every one dot-sources `build/BuildKit.ps1` before its first child; that load refuses a Windows PowerShell host by name.

| Command | Does | Wall time |
| --- | --- | --- |
| `build/Invoke-Fetch.ps1` | materialize every fetch unit under `.work/cache`, once per unit; `-Force` runs every unit again; compacts each shipped tree with `Invoke-BuildCompact` unless `-NoCompact` or `STONETEXT_NO_COMPACT=1` | cold cache: download-bound; warm: seconds |
| `build/Invoke-Fetch.ps1 -Force` | rerun every unit, compact every shipped tree, and rewrite the worker manifest | download-bound |
| `build/Invoke-Fetch.ps1 -PruneDownloads` | after every unit is ready, delete unreferenced archives from `.work/cache/downloads` (hardlink count 1, except the Python embed zip) | seconds |
| `build/Invoke-Assemble.ps1` | relink the cache into `.work/portable/StoneText-win-x64` when a stamp moved, then publish; skip the relink when it did not | minutes warm; the 20-minute budget is shared with Publish |
| `build/Invoke-Publish.ps1` | one self-contained `win-x64` publish into the assembled folder and a top-level compaction pass; `-DeadlineSeconds` defaults to 1200, `-NoCompact` / `STONETEXT_NO_COMPACT=1` skip compaction | ~2-3 min warm |
| `build/Invoke-Test.ps1` | one Debug build, then the Fast in-process tier (`Tier!=Integration&Tier!=Slow`) with `--no-build` | seconds warm |
| `build/Invoke-Test.ps1 -Integration` | the same, plus `Tier=Integration` (fixture Python workers, Calibre, subprocesses) | ~1-2 min |
| `build/Invoke-Test.ps1 -Slow` | the same, plus `Tier=Slow` (full suite) | minutes-scale |
| `build/tools/Set-GitHooks.ps1` | point `core.hooksPath` at `build/git-hooks`; pre-commit scans staged paths for CRLF, ADR caps, and broken markdown links; pre-push runs full-worktree LF + doc scans (no tests) | instant |

The source version comes from `Directory.Build.props` (`<Version>`). It stamps the assembly and the window title and nothing else; it names no folder. The bundle folder is fixed at `.work/portable/StoneText-win-x64`, so no script derives a path from the version.

## Shared contracts

- `Get-BuildLayout` returns `Repo`, `Work`, `Cache`, `CacheDownloads`, `CacheVendor`, `CachePython`, `CacheWorker`, `Scratch`, `Temp`, `Portable`, `PortableState`, and `Generation`.
- `Initialize-BuildEnv -EntryPoint <name>` creates the layout and the per-entry-point temp at `.work/scratch/tmp/<name>`, then points `TEMP`, `TMP`, `DOTNET_CLI_HOME`, `DOTNET_BUNDLE_EXTRACT_BASE_DIR`, `NUGET_PACKAGES`, `NUGET_HTTP_CACHE_PATH`, `PIP_CACHE_DIR`, `HF_HOME`, and `HF_HUB_CACHE` into the cache. The per-entry-point temp keeps two runs from sharing a directory.
- `Invoke-Child` runs one child through `build/core/ProcessRunner.ps1` with a finite `-DeadlineSeconds`, throws on a nonzero exit, and prints a bounded output tail. `Invoke-Robocopy` runs one pass and fails only on exit 8 or higher.
- `Invoke-BuildCompact -Path [-Algorithm xpress8k] [-TopLevelOnly] [-DeadlineSeconds]` runs `compact.exe` through `Invoke-Child` and compresses a directory's files with NTFS WOF (`xpress4k`, `xpress8k`, `xpress16k`, or `lzx`). Without `-TopLevelOnly` it recurses; Publish uses `-TopLevelOnly` so an incremental publish does not rescan the hard-linked trees. New files never inherit compression, so every materializing unit compacts after writing its tree.
- `Get-BuildReady` / `Set-BuildReady` read and write a JSON marker with LF and no byte-order mark. An unreadable marker is a cache miss, never a failed build.
- `Remove-BuildChildren -Root [-ExcludeDirs]` removes a root's children with one `robocopy /MIR /XJ` pass from a fresh empty stage; the root itself stays, junctions are not traversed, and excluded directories stay in place.
- `New-BuildHardLink` / `New-BuildHardLinkTree` link one file or a whole tree through one in-memory C# `kernel32!CreateHardLinkW` helper (`build/core/HardLinks.ps1`), using `\\?\` extended paths and failing with both paths plus the Win32 error; `Move-BuildVendorTree` swaps a cache tree whole from a scratch tree on the same volume.

## Fetch units

Units run in this fixed order, each once, and the first failure aborts the run:

| Unit | Materializes |
| --- | --- |
| `downloads-python` | the Python embed zip, `get-pip.py`, the pip wheel, and the setuptools wheel (needed by the build interpreter's sdist seed) in `.work/cache/downloads`; runs before `python` |
| `python` | the build interpreter at `.work/cache/python/build/python.exe` |
| `downloads-booknlp` | the BookNLP checkpoints |
| `downloads-hf-bert` | the BERT snapshots |
| `downloads-hf-omni` | the OmniVoice snapshots |
| `downloads-hf-stt` | the STT snapshots |
| `downloads-spacy` | the spaCy wheel |
| `downloads-wheels` | every remaining pinned wheel |
| `runtime-booknlp` | `.work/cache/worker/runtime/booknlp` |
| `runtime-edge` | `.work/cache/worker/runtime/edge` |
| `runtime-shared-cu128` | `.work/cache/worker/runtime/shared-cu128/packages` (the single CUDA torch/torchaudio package tree shared by `omnivoice` and `stt`) |
| `runtime-omnivoice` | `.work/cache/worker/runtime/omnivoice` |
| `runtime-stt` | `.work/cache/worker/runtime/stt` |
| `models` | `.work/cache/worker/models` |
| `ffmpeg` | `.work/cache/vendor/ffmpeg/bin` |
| `calibre` | the complete Calibre2 tree under `.work/cache/vendor/calibre`, extracted from the hash-pinned MSI |
| `phonon-cpu` | `.work/cache/vendor/cpu` |
| `phonon-cuda` | `.work/cache/vendor/cuda` |

A unit is one marker, `.work/cache/.state/<unit>.ready`. The marker records the unit's deterministic `inputHash` alongside its time, computed from the unit's defining inputs (ordered pin URLs for downloads, the runtime spec plus its constraints/requirements file, patch source and rail code for runtimes, model names and HF snapshot map for `models`, and the manifest bytes plus `BuildKit.ps1` for `ffmpeg`/`calibre`/`phonon-*` because their units compact their trees). A unit is skipped only when the marker's `inputHash` matches the current unit and its final-artifact sentinel exists, so editing a pin, manifest, requirements file, or patch invalidates the affected unit automatically. When the marker is absent but the unit's final-artifact sentinel already exists (for a runtime: `workers/<spec>/protocol.py` and a non-empty `runtime/<spec>/packages`; for `models`: `spacy/en_core_web_sm/config.cfg`; for the vendor components: the last staged file), Fetch adopts it: the marker is written with the current `inputHash` and the unit is skipped, so a cache that predates the markers is not fetched again. Calibre sentinel adoption is intentionally unverified and records no version or hash; `-Force` reruns the hash check and administrative extraction. After a unit that actually ran, its shipped tree is compacted (except downloads and models, whose bytes are already compressed) and its marker is written; `.work/cache/.generation` is touched so Assemble sees the change.

Every runtime is resolved, patched, stripped, and scaffolded directly in `.work/scratch/tmp/fetch/runtime-stage/<name>` and moved whole into `.work/cache/worker/runtime/<name>`: two directory entries per file (cache runtime and bundle), no intermediate cache vendor tree. Legacy `.work/cache/vendor/{booknlp,edge,omnivoice,stt,shared-cu128}` trees are removed at Fetch start; existing files stay alive through their runtime hardlinks. `strip-build-artifacts` removes `*.lib`, `*.a`, and `*.pdb`, header-only `include/` trees, standalone C/C++ build sources under `include/` or `cmake/`, `__pycache__` directories, and package `tests/` directories, then drops the matching `RECORD` rows; it never removes `.py`/`.pyd`/`.dll`/`.so` data or the `testing` directories numpy, torch, and scipy import at runtime. The packages-only `runtime-shared-cu128` unit stages `torch==2.8.0+cu128` and `torchaudio==2.8.0+cu128` once; `omnivoice` and `stt` resolve the rest of their pinned closures with `--no-deps` and reach the shared tree through `../shared-cu128/packages` on their `._pth`.

Before a unit runs, its `EnsureDownloads` list restores missing archives through `Install-WorkerDownloadUnit` (for example `python`, `runtime-*` and `models`); `runtime-omnivoice` and `runtime-stt` restore both `wheels` and `python` because their pinned closures install `setuptools`, whose wheel belongs to the `python` download unit. FFmpeg, Calibre, and Phonon fetch through `Get-BuildDownload` directly. With `-PruneDownloads`, after every unit is ready, Fetch deletes `.whl`/`.zip`/`.msi`/`.gz` files under `.work/cache/downloads` whose hardlink count is 1, except the Python embed zip; hardlinked model files and anything the cache or bundle still shares are kept. A pruned download unit's marker is rewritten with `pruned: true` so the next Fetch skips it instead of re-downloading, while `EnsureDownloads` restores only the archives a later rebuild actually needs. Fetch checks every non-download unit's sentinel after pruning.

The worker manifest is rewritten at the end of every run from the cache tree to `.work/cache/worker/worker-manifest.json`; it carries paths only, with no hashes, so the walk is cheap. It pins the shared CUDA package `RECORD`s and records `layout.sharedCu128` alongside the four runtime sections. Assemble copies it to the bundle root.

One-time migration: `.work/scratch/worker-bundle` is moved to `.work/cache/worker` when the destination is absent. Both sit on one volume, so the move is a rename.

## Assemble and Publish

The target is `.work/portable/StoneText-win-x64`. The marker lives beside it at `.work/portable/.state/StoneText-win-x64.ready` and records three stamps: the newest write time under `workers/`, the newest write time of the pin files (`build/bundle/worker-install/Pins.ps1`, `build/bundle/WorkerRuntimes.ps1`, `build/ffmpeg-manifest.json`, `build/calibre-manifest.json`, `build/phonon-manifest.json`, `build/pip-booknlp-constraints.txt`, `build/pip-omnivoice-requirements.txt`, `build/pip-stt-requirements.txt`, `build/bundle/CalibreBundle.ps1`, and every file under `build/patches/`), and the cache generation. It records no version.

The bundle is up to date when the target exists and all three stamps match. Then Assemble prints `portable up to date`, relinks nothing, and calls Publish. Otherwise it:

1. removes any stray sibling under `.work/portable` other than the bundle folder and `.state`, then wipes the target's children with one `robocopy /MIR /XJ` pass that preserves `data/`;
2. hardlinks `.work/cache/worker/runtime`, `.work/cache/worker/models`, the FFmpeg bin tree, the complete Calibre2 tree, and both Phonon component trees from the cache into the target;
3. copies only the edited worker sources and the worker manifest, and writes Calibre's GPL license and third-party/corresponding-source notice into the linked Calibre tree; every vendor tree comes from the cache (`Get-CalibreStagedTree`, `Get-FfmpegStagedBin`, `Get-PhononStagedTree`), never an `Install-*` unit, so Assemble never touches the network;
4. creates `data/` when absent;
5. writes the marker, then calls Publish.

Publish is one `dotnet publish` of `src/StoneText.App` for `win-x64`, self-contained, at runtime `10.0.13`, into the target. It fails when the target carries no `StoneText.exe`. After it succeeds, `Invoke-BuildCompact -TopLevelOnly` compresses the top-level app files in place so the exe and managed DLLs share the WOF-compressed pages; the hard-linked trees are skipped because Fetch already compacted them in the cache. `-NoCompact` or `STONETEXT_NO_COMPACT=1` skips the pass. The build never publishes anywhere else, and the bundle is the only output.

An app-only change runs `Invoke-Publish.ps1` alone: it overwrites the app in the existing bundle and keeps its `data/`. A version-only change is an app-only change, because the version is not a relink input: Assemble prints `portable up to date` and only publishes over the existing hardlinked trees. An Assemble relink wipes the bundle's children except `data/`, so the portable data folder survives every relink.

## Budgets

Fetch has no whole-run budget: a cold cache is download-bound. Every fetch download still carries a finite deadline through `Get-BuildDownload`.

Every other run finishes inside 20 minutes, and the aim is 5 to 10. A rerun with a longer deadline is a deliberate, stated choice.

Assemble and Publish share one 1200-second wall-clock budget. Assemble computes the seconds left before calling Publish and passes them as Publish's child deadline; a run with less than a second left fails as `ASSEMBLE EXPIRED`. A direct Publish run defaults to 1200 seconds. Every robocopy pass has a 600-second deadline. The Calibre administrative installation has a 600-second deadline. The test entry gives the Debug build 900 seconds and the test run 1800. Expiry kills the whole process tree and reaps it; it is a named failure, never a pass or a partial result.

## Recovery

A suspected corrupt cache is answered by deleting `.work`, running `build/Invoke-Fetch.ps1`, then `build/Invoke-Assemble.ps1`. Fetch re-downloads; Assemble relinks and publishes. There is no clear script and no partial-cache repair.

## What the build no longer checks

No general SHA-256, byte count, manifest, release folder, staging move, version gate, SDK floor, reparse-point scan, or tree measure is written or verified. Calibre is the exception: its official MSI carries a SHA-256 pin that Fetch verifies before `msiexec /a` extraction. A pre-existing Calibre sentinel is adopted without a version or hash claim. There is no PowerShell formatter, analyzer, source-size, or line-count gate, and no self-test tier. A pin edited by hand reaches the downloader directly.

## The CUDA component

The `cuda` Phonon component has no upstream build: `.github/workflows/phonon-cuda.yml` builds it from the pinned upstream commit on a dispatch, publishes the archive as an immutable release tagged for that build, and commits the consuming pin in the same run. Nothing local builds it or writes its pin; a rebuild means another dispatch under a new `-rN` tag, since the run refuses an existing one.

Fetch downloads that archive like any other pinned asset; the private release resolves through GitHub's REST endpoint with `GH_TOKEN` (or `GITHUB_TOKEN`), since the browser URL alone answers a token with a not-found. Model, catalog and voice assets stay on the public Hub and take no token.

The pin records the archive by URL, archive root, staged path, tool and library names, reported version, model file names and catalog; it records no hash and no size. Two inputs live in the workflow and must move with the toolkit: the kernels compile as C++17 (`NVCC_APPEND_FLAGS`), and the executable delay-loads the CUDA driver so `--version` starts without a display driver while synthesis still requires one.

## Where the files live
`build/` root holds the three entry points, the test entry, `BuildKit.ps1`, and the pinned records. `build/core/` holds the build substrates every entry point loads — `ProcessRunner.ps1`, `Download.ps1` (the one downloader), and `HardLinks.ps1` — plus the smoke lane's `BuildParts.ps1`, `EvidenceRecorder.ps1`, `Verdicts.ps1`, `UiaDriver.ps1`, and `uia/` parts. `build/bundle/` holds the pinned artifacts and the worker staging: `WorkerInstall.ps1`, `PhononBundle.ps1`, `FfmpegBundle.ps1`, `CalibreBundle.ps1`, the `worker-install`, `rail`, and `phonon` parts. `build/verdicts/` holds the smoke verdict families. `build/phonon-cuda/` holds the CUDA pin composer and its self-test plus the entry point `.github/workflows/phonon-cuda.yml` runs. `build/smoke/` drives the built application, `build/tools/Set-GitHooks.ps1` installs the hook, and `build/patches/` owns the vendored patches.

## The work root

| Path | Writer | Cleaner |
| --- | --- | --- |
| `.work/cache/downloads` | Fetch Pins + Download.ps1 | Fetch `-PruneDownloads` deletes unreferenced archives (hardlink count 1, embed zip protected); hardlinked model files stay |
| `.work/cache/vendor` | Fetch Phonon/Ffmpeg/Calibre units | in-place replace only; Python runtime vendor trees are retired and removed by Fetch |
| `.work/cache/worker` runtime+models+manifest | Fetch Stage/Assembly.ps1 | whole-tree rebuild on refetch; runtime trees are resolved directly in scratch and swapped whole (2 directory entries per file) |
| `.work/cache` nuget/dotnet-home/pip/hf + `.state`/`.generation` | tooling / Set-BuildReady | none, overwrite-only |
| `.work/scratch/bin+obj` | MSBuild via Directory.Build.props | none, delete `.work` to reclaim |
| `.work/scratch/tmp/<entry>` | Initialize-BuildEnv per entry | none, overwritten; test entry wiped at lane start |
| `.work/scratch/tmp/tests` incl workflow-child | WorkflowChildFixture TEMP + child build | test lane wipe at start |
| `.work/scratch/test-run` incl worker-runtime/edge-runtime/omnivoice cases | WorkPaths.NewCaseDirectory + fixtures | test lane wipe at start |
| `.work/scratch/smoke` | smoke harness | leaf-only, none at root |
| `.work/portable` bundle | Assemble hardlink+copy, Publish overlay | Remove-BuildChildren in Assemble (target children except `data/`) |
| retired: `scratch/release`, `checks`, `probe-golden`, `containment`, `agent` | no writer anywhere | one-off delete |

Deleting `.work` is the full rebuild.

## Owned patches

Vendored packages stay upstream except for the narrow patches under `build/patches/`, each of which exists because a pinned dependency cannot meet a frozen contract. `build/patches/edge/select_96kbps_output.py` selects the 24 kHz 96 kbps mono MP3 output format that `edge-tts` hardcodes differently, and changes nothing else. Every patch fails loudly unless each target snippet matches exactly once, so an upstream release either matches or breaks at fetch time, never ships half-patched.

Prefer updating the dependency when the service changes; write a patch only for a contract upstream will not honour.

## Pinned facts

Versions and URLs live in the build records: `build/ffmpeg-manifest.json`, `build/calibre-manifest.json`, `build/phonon-manifest.json`, `build/bundle/worker-install/Pins.ps1`, `build/bundle/WorkerRuntimes.ps1`, `build/pip-booknlp-constraints.txt`, `build/pip-omnivoice-requirements.txt`, and `build/pip-stt-requirements.txt`. Read the record; never restate the number in prose.

## Vocabulary

**Build cache**:
The area `Invoke-Fetch` leaves its fetch units in; no clear deletes it.

**Fetch unit**:
One artifact group Fetch materializes as a single directory under the build cache.

**Worker bundle**:
The runtime, worker source, and model trees a portable bundle carries.

**Portable bundle**:
The distribution folder the build produces, named `StoneText-win-x64` under `.work/portable`; the name is fixed and carries no version, and the folder holds the hard-linked runtime, model, FFmpeg, Calibre, and Phonon trees and the published app.

**Portable data folder**:
The `data` folder beside a portable bundle's executable, chosen by an empty `data_root`.

**Application folder**:
The folder the StoneText executable runs from.

**Assemble marker**:
The file beside a portable bundle that records the input times that decide the next link pass.

**Test lane**:
The script that builds the solution once, runs the test tiers, and owns the test-run tree's disposal.

**Source version**:
The version in `Directory.Build.props` that stamps the assembly and the window title; it names no folder and never forces a relink.

**Smoke sample**:
The committed recording one smoke scenario declares as its proof.

**Smoke mutation**:
The one-field corruption of a smoke sample the verdict must fail.

**Smoke verdict**:
The pure function over recorded evidence that passes or fails one smoke scenario.

**Proof drift**:
One committed smoke sample, mutation, or verdict criterion that no longer matches the live app surface; the live surface wins by definition.
