# Build Hardening & Footprint Reduction Plan

Self-contained execution plan for three independent phases. Each phase is designed to run in a fresh session (context cleared before and after) with explicit file targets, invariants, edge cases, and verification commands.

Baseline measured on `.work/` before Phase 1:

| Metric | Value |
| --- | --- |
| `.work` logical / on-disk (XPRESS8K) | 80.91 GB / 24.6 GB |
| `.work` total files / dirs | 289,160 / 34,505 |
| Shipped `StoneText-win-x64` logical / on-disk | 25.30 GB / 16.24 GB |
| Shipped `StoneText-win-x64` files | 82,021 |
| Duplicate on-disk waste (files ≥ 5 MB, distinct inodes) | 5.06 GB |

Target after all three phases:

| Metric | Target |
| --- | --- |
| Shipped `StoneText-win-x64` logical / on-disk | ~15.5 GB / ~11.5 GB (–4.7 GB on disk) |
| Shipped `StoneText-win-x64` files | ~34,000 (–48,000 files / –58%) |
| `.work` on-disk (without pruning downloads) | ~16–17 GB (–8 GB on disk) |
| `.work` on-disk (with optional `-PruneDownloads`) | ~12–13 GB (–12 GB on disk) |
| Assemble relink wall time | seconds (C# `CreateHardLinkW`, 2-hop layout) |

---

## Global Invariants (must hold across all phases)

Read `docs/agents/working-rules.md` and `docs/agents/build.md` before starting any phase.

1. **Line endings**: repository enforces **LF** on all tracked files (`pre-push` hook rejects CRLF). Write all edited/new `.ps1`, `.cs`, `.json`, `.md` files with LF and UTF-8 without BOM.
2. **Containment**: all build/test/probe artifacts stay under `.work/`. Never write to `$HOME` or system `%TEMP%`.
3. **Bounded children**: every child process runs through `build/core/ProcessRunner.ps1` (`Invoke-Child` / `Invoke-TreeProcess` / `Invoke-Robocopy`) with a finite deadline.
4. **Hardlinks, no admin**: `CreateHardLinkW` requires no admin and keeps `.work/portable/StoneText-win-x64` archive- and `robocopy`-transparent (required by `BundleRelocation` smoke).
5. **Existing test fixture paths that MUST remain valid**:
   - `.work/cache/downloads/python-3.12.10-embed-amd64.zip` — SHA-256 verified by `tests/StoneText.App.Tests/Infrastructure/WorkerRuntimeFixture.cs` and `EdgeRuntimeFixture.cs`. Never delete this file in any cleanup/prune path.
   - `.work/cache/vendor/ffmpeg/bin/{ffmpeg,ffprobe}.exe` — read by `tests/StoneText.App.Tests/Infrastructure/FfmpegFixture.cs` and `build/Invoke-Test.ps1`.
   - `.work/cache/vendor/cpu/` — read by `tests/StoneText.App.Tests/Infrastructure/PhononRuntimeFixture.cs`.
   - `.work/cache/worker/runtime/edge/packages/` — read by `tests/StoneText.App.Tests/Infrastructure/EdgeRuntimeFixture.cs`.
   - `.work/cache/worker/runtime/omnivoice/python.exe` and `.work/cache/worker/workers/omnivoice/worker.py` — read by `tests/StoneText.App.Tests/OmniVoice/OmniVoiceWorkerTests.cs`.
6. **App runtime validation**: `src/StoneText.App/Analysis/WorkerAssets.cs` checks that every `pin.path` in `worker-manifest.json` exists under `AppDirectory` and that `python312._pth` never contains `import site`. `build/smoke/fixtures/RelocationProbes.ps1` requires every `sys.path` entry to resolve inside `AppDirectory`.
7. **PowerShell host**: PowerShell 7.4+ (`pwsh`), never Windows PowerShell 5.1.

---

## Phase 1: Fix Build Bugs, Offline Safety & Cache Invalidation

**Goal**: Make cold `Invoke-Fetch.ps1`, warm `Invoke-Fetch.ps1 -Force`, offline `Invoke-Assemble.ps1`, and `Remove-BuildChildren` correct, deterministic, and safe against junction wipes and data loss.

### 1.1 Fix broken cold Fetch ordering (`downloads-python` + `setuptools`)
- **Files**: `build/Invoke-Fetch.ps1`, `build/bundle/worker-install/Pins.ps1`
- **Bug**:
  1. `build/Invoke-Fetch.ps1` registers `python` first without ever registering `downloads-python` (`Add-FetchDownloadUnit -FetchId 'python' -ModuleId 'python'` is missing). A cold `.work` immediately fails trying to expand a missing `python-3.12.10-embed-amd64.zip`.
  2. `Install-WorkerBuildPython` (`build/bundle/worker-install/Stage.ps1:73`) installs `setuptools==84.2.1` via `--no-index --find-links $downloads`, but `Pins.ps1:191` puts `setuptools-84.2.1-py3-none-any.whl` in the `wheels` download unit, which runs *after* `python`.
- **Change**:
  - In `build/bundle/worker-install/Pins.ps1` (`Get-WorkerDownloadUnits`), include `setuptools-84.2.1-py3-none-any.whl` (or `$name -like 'setuptools-*.whl'`) in the `python` download unit alongside `python-3.12.10-embed-amd64.zip`, `get-pip.py`, and `pip-*.whl`.
  - In `build/Invoke-Fetch.ps1`, register `Add-FetchDownloadUnit -FetchId 'python' -ModuleId 'python'` **before** the `python` unit.

### 1.2 Make `Remove-BuildChildren` safe against junctions and preserve `data/` on relink
- **Files**: `build/BuildKit.ps1`, `build/Invoke-Assemble.ps1`
- **Bug**:
  1. `Remove-BuildChildren` (`build/BuildKit.ps1:304`) runs `robocopy /MIR` without `/XJ`. If any junction exists inside `$Root`, `robocopy` traverses it and deletes the junction target.
  2. `Invoke-Assemble.ps1:111` calls `Remove-BuildChildren -Root $paths.Portable`, which destroys `.work/portable/StoneText-win-x64/data/` (user's local dev books/DB) whenever any file in `workers/` or a pin changes.
- **Change**:
  - Add `/XJ` to `Remove-BuildChildren`'s `robocopy` arguments (`@('/MIR', '/XJ', '/NFL', '/NDL', '/NJH', '/NJS', '/NP', '/R:1', '/W:1')`).
  - Add an optional `-ExcludeDirs [string[]]` parameter to `Remove-BuildChildren` that appends `/XD <dir>` when provided, OR in `Invoke-Assemble.ps1` wipe `$target` excluding `data` (and remove any stray sibling directories under `$paths.Portable` other than `$script:BuildPortableFolder` and `.state`). Specifically:
    - Ensure `$target` exists.
    - Clean any extra folders in `$paths.Portable` besides `$script:BuildPortableFolder` and `.state`.
    - Clean `$target` using `Remove-BuildChildren -Root $target -ExcludeDirs @('data')` (using `/XD (Join-Path $target 'data')` so `data/` and its contents survive relinks). Still keep `New-Item -ItemType Directory -Force -Path (Join-Path $target 'data')` for cold runs.
    - Note: do NOT preserve stale published `.dll`/`.exe` files if a relink runs; `Remove-BuildChildren -Root $target -ExcludeDirs @('data')` deletes everything at `$target` except `data/`, and then `Invoke-Publish.ps1` writes fresh app binaries.

### 1.3 Stop `Invoke-Assemble.ps1` from calling `Install-*` / live GitHub API
- **Files**: `build/bundle/FfmpegBundle.ps1`, `build/bundle/phonon/Install.ps1`, `build/Invoke-Assemble.ps1`
- **Bug**:
  - `Copy-PhononTree` (`build/bundle/phonon/Install.ps1:352`) calls `Install-PhononUnit`, which calls `Resolve-PhononArchiveSource` (`Invoke-RestMethod` to `api.github.com`) **before** checking whether the archive is already downloaded. Assemble fails offline or without `GH_TOKEN`.
  - `Copy-FfmpegTree` (`build/bundle/FfmpegBundle.ps1:100`) also calls `Install-FfmpegUnit` instead of reading from cache.
- **Change**:
  - Add `Get-FfmpegStagedBin` (mirroring `Get-CalibreStagedTree`): verify `.work/cache/vendor/ffmpeg/bin` has every tool in `ffmpeg-manifest.json`, else throw `'FFmpeg cache is not ready - run build/Invoke-Fetch.ps1'`. Have `Copy-FfmpegTree` call `Get-FfmpegStagedBin`, never `Install-FfmpegUnit`.
  - Add `Get-PhononStagedTree` (mirroring `Get-CalibreStagedTree`): verify `.work/cache/vendor/<id>` has every tool, library, model file, catalog, and voice in `phonon-manifest.json`, else throw `'Phonon <id> cache is not ready - run build/Invoke-Fetch.ps1'`. Have `Copy-PhononTree` call `Get-PhononStagedTree`, never `Install-PhononUnit`.
  - In `Install-PhononUnit`, check `(Test-Path -LiteralPath $archive -PathType Leaf) -and (Get-Item -LiteralPath $archive).Length -gt 0` **before** calling `Get-PhononAssetToken` and `Resolve-PhononArchiveSource`, so even `Invoke-Fetch.ps1 -Force` does not hit the GitHub REST API when the pinned archive is already in `.work/cache/downloads`.

### 1.4 Fix `Invoke-Fetch.ps1 -Force` silently keeping stale binaries + leaked `ffmpeg/extract/`
- **Files**: `build/bundle/FfmpegBundle.ps1`, `build/bundle/phonon/Install.ps1`, `build/bundle/worker-install/Stage.ps1`, `build/Invoke-Fetch.ps1`
- **Bug**:
  - `Install-FfmpegUnit` skips re-extraction if `ffmpeg.exe`/`ffprobe.exe` exist, and never deletes `.work/cache/vendor/ffmpeg/extract/` (~130 MB on-disk leak).
  - `Install-PhononUnit` skips re-extraction if `$assetsPresent` is true, and `Get-PhononAsset` skips already-existing model/voice files even if the pinned revision changed (because files are downloaded directly into `$root/model/` and `$root/voices/` rather than `$Paths.CacheDownloads` with versioned/clean rebuild).
  - `Install-WorkerBuildPython` skips re-extracting `python-3.12.10-embed-amd64.zip` if `python.exe` exists.
- **Change**:
  - `Install-FfmpegUnit`: always extract into `$Paths.Temp/ffmpeg-extract` (not inside `CacheVendor/ffmpeg/extract`), stage into a fresh scratch dir, swap cleanly into `.work/cache/vendor/ffmpeg/bin` via `Move-BuildVendorTree`, and delete any legacy `.work/cache/vendor/ffmpeg/extract` directory if present. (Always re-extracts when `Install-FfmpegUnit` is invoked, since `Invoke-Fetch.ps1` already gates skipping via `.ready` markers.)
  - `Install-PhononUnit`: stage into a fresh scratch directory `$Paths.Temp/phonon-$Component`, extract tools/libraries from `$archive`, download model files and voices (caching model/voice files in `.work/cache/downloads/phonon-<rev>-<name>` or downloading to scratch if absent, then hardlinking or placing cleanly — note `cpu` and `cuda` share the exact same `voices` revision `da6c9ec0...` and 6 of 7 model files, so caching them in `CacheDownloads` and hardlinking into `vendor/<id>` also deduplicates them and avoids re-downloading on `-Force`!), then atomically swap into `.work/cache/vendor/$Component` via `Move-BuildVendorTree`.
  - `Install-WorkerBuildPython`: accept `-Force` (or always rebuild cleanly into scratch and swap when invoked by `Invoke-Fetch.ps1`), so `-Force` actually rebuilds the build Python interpreter.

### 1.5 Fix input-hash invalidation, sentinels, and `$pinsNewest`
- **Files**: `build/Invoke-Fetch.ps1`, `build/Invoke-Assemble.ps1`
- **Bug**:
  1. Fetch `.ready` markers only record `{"time": ...}` — editing a manifest, requirements file, constraint file, or patch never invalidates the affected fetch unit.
  2. `models` sentinel is the directory `.work/cache/worker/models` (created before any file is linked); `runtime-<spec>` sentinel is `python.exe` (created in `scaffold` before `packages`/`cuda-dlls`/`native-dlls`). A mid-unit failure gets permanently adopted on retry.
  3. Assemble `$pinsNewest` omits `build/phonon-manifest.json`, `build/pip-booknlp-constraints.txt`, `build/pip-omnivoice-requirements.txt`, `build/pip-stt-requirements.txt`, and `build/patches/*`.
- **Change**:
  - In `build/Invoke-Fetch.ps1`:
    - Compute a deterministic SHA-256 `inputHash` per unit from its defining inputs (e.g., for download units: the ordered `name=url` list of that unit's pins; for `runtime-<spec>`: the spec's serialized definition + constraints/requirements file bytes + patch file bytes + `Assembly.ps1`/`Plan.ps1`; for `models`: BookNLP model names + HF snapshot map; for `ffmpeg`/`calibre`/`phonon-<comp>`: the manifest JSON bytes).
    - Skip a unit only when `-not $Force`, marker exists, `marker.inputHash -eq $unit.InputHash`, **and** `$unit.Sentinel` exists.
    - Keep adoption **only** when marker is absent AND a true *final-artifact* sentinel exists:
      - `runtime-<spec>`: `workers/<spec>/protocol.py` AND `runtime/<spec>/packages` non-empty (written in the last step, `worker-source`).
      - `models`: `models/spacy/en_core_web_sm/config.cfg` (the last file validated in `Install-WorkerModelsUnit`).
      - `calibre` / `ffmpeg` / `phonon-*`: keep existing last-file check (or all required files).
    - When adopting or completing a unit, store `inputHash` in `<unit>.ready`.
  - In `build/Invoke-Assemble.ps1`:
    - Add `build/phonon-manifest.json`, `build/pip-booknlp-constraints.txt`, `build/pip-omnivoice-requirements.txt`, `build/pip-stt-requirements.txt`, and all files under `build/patches/` to `$pinsNewest`.

### 1.6 Fix `ProcessRunner.ps1` argument quoting and `dedupe` version sorting
- **Files**: `build/core/ProcessRunner.ps1`, `build/bundle/rail/Assembly.ps1`
- **Bug**:
  1. `Format-TreeArgument` (`ProcessRunner.ps1:105-109`) breaks on empty args, quotes, trailing backslashes, and multi-line Python `-c` scripts.
  2. `Assembly.ps1:28-32` sorts `.dist-info` lexicographically (`9.0` > `10.0`).
- **Change**:
  - In `Start-TreeProcess` (`ProcessRunner.ps1:138-140`), use `$psi.ArgumentList.Add([string]$arg)` instead of building `$psi.Arguments` via `Format-TreeArgument` (keep `Format-TreeArgument` deleted if unused anywhere else — grep first). Note: .NET's `ProcessStartInfo.ArgumentList` properly escapes all Win32 command-line edge cases including empty strings, embedded quotes, spaces, trailing `\`, and newlines.
  - In `Assembly.ps1` `dedupe`, parse numeric version tuples (split version segment by `[.\-+_]`, pad/compare integers where numeric, strings otherwise) instead of raw lexicographical `Sort-Object Name`.

### 1.7 Update docs for Phase 1
- Update `docs/agents/build.md` to reflect:
  - `downloads-python` includes `setuptools` and runs before `python`.
  - Fetch `.ready` markers record `inputHash` and auto-invalidate on pin/manifest/patch edits.
  - Assemble relink preserves `.work/portable/StoneText-win-x64/data/` and never touches the network.
  - `Remove-BuildChildren` uses `/XJ`.

### Phase 1 Verification
Run after all Phase 1 edits are complete:
1. Delete legacy `.work/cache/vendor/ffmpeg/extract` if still present (or let `Install-FfmpegUnit` clean it).
2. Run warm `pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Fetch.ps1` — verify every unit either skips or updates markers with `inputHash` cleanly, and `downloads-python` appears in the unit list before `python`.
3. Verify offline Assemble relink: temporarily clear `GH_TOKEN`/`GITHUB_TOKEN` in a subshell, touch a file in `workers/` (or touch a pin file), place a sentinel file `.work/portable/StoneText-win-x64/data/_phase1_keep.txt`, run `build/Invoke-Assemble.ps1`:
   - Must succeed with no GitHub token / no network calls.
   - `_phase1_keep.txt` must still exist afterward (then delete `_phase1_keep.txt`).
4. Verify `Remove-BuildChildren` junction safety: in a throwaway dir under `.work/scratch/tmp/phase1-test/`, create a real target dir with a file and a junction inside a parent dir pointing to it; call `Remove-BuildChildren` on the parent dir; confirm the junction is removed and the target dir + its file are untouched; delete the throwaway dir.
5. Verify `ProcessRunner.ps1` quoting edge cases (empty string, embedded quotes, trailing backslash, multi-line `-c` script) via a quick `pwsh` invocation against `python.exe`.
6. Run `build/Invoke-Test.ps1` — verify default test tier passes.

---

## Phase 2: Shrink Shipped App (~4.7 GB On-Disk & ~48k Files Saved) + Eliminate Unnecessary Copies

**Goal**: Cut shipped `StoneText-win-x64` from ~16.2 GB / 82k files to ~11.5 GB / ~34k files, and eliminate ~3.5 GB of duplicate/dead bytes in `.work`.

### 2.1 Strip C++ build artifacts & test suites from `runtime/*/packages`
- **Savings**: ~2.9 GB logical / ~0.9 GB on disk (after torch dedup; ~1.6 GB before dedup) and **~40,000 files** (~49% of the entire bundle).
- **Files**: `build/bundle/PackageRecord.ps1`, `build/bundle/rail/Plan.ps1`, `build/bundle/rail/Assembly.ps1`
- **What to strip** (in scratch vendor tree *before* `vendor-swap`, right after `strip-console-scripts`):
  1. Static link libraries and debug symbols: `*.lib`, `*.a`, `*.pdb` (e.g., `torch/lib/dnnl.lib` is 2.17 GB logical / 584 MB on disk; `libprotoc.lib` 150 MB; `libprotobuf.lib` 110 MB; `kineto.lib` 95 MB — never loaded at runtime).
  2. C/C++ build headers: `torch/include/` (9,247–9,464 `.h`/`.cuh` files per torch copy), and any `include/` directory inside `packages/<pkg>/include/` containing only C/C++ headers (`*.h`, `*.hpp`, `*.cuh`, `*.inl`), plus standalone `*.h`, `*.hpp`, `*.cuh`, `*.pxd`, `*.pyx`, `*.c`, `*.cpp`, `*.cc`, `*.cu` files *only* inside known native build dirs (`include/`, `torch/share/cmake/`, `cmake/`) — **never** delete `.py`, `.pyd`, `.dll`, `.so`, `.json`, `.yaml`, `.txt`, `.jinja`, `.bin`, `.safetensors`, `.model`, `.cfg`, `.vocab`, `RECORD`, `METADATA`.
  3. Package test directories: `tests/` and `testing/` directories inside `packages/` **with an explicit allowlist/guard** — verify none of the 4 runtimes (`booknlp`, `edge`, `omnivoice`, `stt`) imports from a `tests` or `testing` submodule at runtime!
     - **Important**: `numpy.testing` and `scipy._lib._testutils` or `torch.testing` are sometimes imported by `scipy`/`sklearn`/`torch`/`transformers`/`lightning` at import time!
     - **Safe rule**: Keep `numpy/testing`, `torch/testing`, `scipy/_lib` (do **not** blindly delete every `testing/` dir). Specifically remove `tests/` directories under packages (and `torch/test` if present), then run an import smoke test for every runtime (`booknlp`, `edge`, `omnivoice`, `stt`) to prove zero broken imports!
  4. Update each package's `.dist-info/RECORD` to drop rows referencing stripped files (same pattern as `Remove-VendoredConsoleScripts` in `PackageRecord.ps1`), so `RECORD` stays internally consistent.
- **Add a new rail step** `'strip-build-artifacts'` in `Plan.ps1` / `Assembly.ps1` (implemented as `Remove-VendoredBuildArtifacts` in `PackageRecord.ps1`), reporting count and MB reclaimed.

### 2.2 Deduplicate `torch==2.8.0+cu128` + `torchaudio` into `runtime/shared-cu128/packages`
- **Savings**: ~6.88 GB logical / **~3.68 GB on disk**, ~11,500 files (after stripping `.lib`/`include`, still ~3.0 GB on disk saved!).
- **Why this works cleanly without links (survives ZIP / copy to another PC)**:
  - `omnivoice` and `stt` both pin exact `torch==2.8.0+cu128` and `torchaudio==2.8.0+cu128` (plus identical `sympy==1.14.0`, `mpmath==1.3.0`, `networkx==3.7`, `numpy==2.5.4`, `scipy==1.18.1`, etc. — start with `torch` + `torchaudio`, which account for 96% of the duplicate bytes, keeping version coupling minimal and obvious).
  - Neither `torch` nor `torchaudio` depends on `huggingface_hub` (the one package where `omnivoice` needs `2.4.0` and `stt` needs `0.25.2`).
- **Files**:
  - `build/bundle/WorkerRuntimes.ps1`
  - `build/bundle/rail/Plan.ps1`
  - `build/bundle/rail/Assembly.ps1`
  - `build/bundle/worker-install/Stage.ps1`
  - `build/Invoke-Fetch.ps1`
  - `build/pip-omnivoice-requirements.txt`
  - `build/pip-stt-requirements.txt`
- **Design**:
  1. Add a shared package unit `runtime-shared-cu128` (before `runtime-omnivoice` and `runtime-stt` in `Invoke-Fetch.ps1`):
     - Installs `torch==2.8.0+cu128` and `torchaudio==2.8.0+cu128` with `--no-index --no-deps --find-links {{Downloads}}` into scratch, runs `strip-console-scripts` and `strip-build-artifacts`, swaps into `.work/cache/worker/runtime/shared-cu128/packages` (or `.work/cache/vendor/shared-cu128` before Phase 3 collapses the 3rd hop).
     - No `python.exe` or `._pth` needed inside `shared-cu128` — it is purely a `packages/` directory.
  2. Update `omnivoice` and `stt` runtime specs in `WorkerRuntimes.ps1`:
     - Remove `torch==2.8.0+cu128` and `torchaudio==2.8.0+cu128` from `pip-omnivoice-requirements.txt` and `pip-stt-requirements.txt` (or install with `--no-deps` from the pinned closures — **check carefully**: `pip-omnivoice-requirements.txt` and `pip-stt-requirements.txt` already list the **complete** transitive closure! Passing `--no-deps` ensures pip does not complain about missing `torch`/`torchaudio` during install, while still installing every other pinned package). Verify by diffing installed `.dist-info` list before vs after so zero required packages are dropped!
     - Add `../shared-cu128/packages` to `PthLines` for both `omnivoice` and `stt`:
       - `omnivoice`: `@('python312.zip', '.', 'packages', '../shared-cu128/packages', '../../workers/omnivoice')`
       - `stt`: `@('python312.zip', '.', 'packages', '../shared-cu128/packages', '../../workers/stt')`
     - Update `stt`'s `CudaDlls.SourceDir` to point at `shared-cu128`'s `torch/lib` (e.g. `{{SharedCu128}}/torch/lib`).
     - Ensure `native-dlls` step (`msvcp140.dll` discovery) also searches `shared-cu128/packages` if `msvcp140.dll` came from `torch`.
  3. Update `Write-WorkerManifest` in `build/bundle/worker-install/Stage.ps1`:
     - Also emit `runtime/shared-cu128/packages/<dist-info>/RECORD` pins into `$manifest.pins` (and `layout.sharedCu128`), so `WorkerAssets.Validate` verifies the shared CUDA torch tree is present on startup.
     - Verify `OmniVoiceRuntimeTests` and `SttRuntimeTests` still pass (they read `omnivoice` and `stt` sections of `worker-manifest.json`).
  4. Verify `RelocationProbes.ps1` invariant: `../shared-cu128/packages` resolves to `<AppDir>\runtime\shared-cu128\packages`, which is inside `app_dir`.
  5. Verify Python DLL loading on Windows: PyTorch's `torch/__init__.py` calls `os.add_dll_directory(os.path.join(os.path.dirname(__file__), 'lib'))`, which resolves to `runtime/shared-cu128/packages/torch/lib` regardless of which `python.exe` imported it. Test `import torch, torchaudio, omnivoice` from `runtime/omnivoice/python.exe -B -I` and `import torch, torchaudio, faster_whisper, ctranslate2, pyannote.audio` from `runtime/stt/python.exe -B -I` under `SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_APPLICATION_DIR | LOAD_LIBRARY_SEARCH_USER_DIRS)` (same restricted DLL search as `RelocationProbes.ps1`)!

### 2.3 Hardlink vendor trees in Assemble + remove dead `.work/cache/hf`
- **Savings**: ~1.38 GB on disk in `.work` (`calibre` 422 MB + `phonon-cuda` 806 MB + `phonon` 68 MB + `ffmpeg` 87 MB) + **1.99 GB** on disk from dead `.work/cache/hf`.
- **Files**: `build/bundle/CalibreBundle.ps1`, `build/bundle/FfmpegBundle.ps1`, `build/bundle/phonon/Install.ps1`, `build/Invoke-Assemble.ps1`
- **Change**:
  - Switch `Copy-CalibreTree`, `Copy-FfmpegTree`, and `Copy-PhononTree` from `robocopy`/`Copy-Item` to `New-BuildHardLinkTree` (with `CalibreBundle.ps1` still writing its generated `THIRD_PARTY_NOTICES.txt` file directly in `$staged`).
  - Keep `Copy-WorkerSources` as a copy (tiny — 0.2 MB, and `workers/` is actively edited in git; hardlinking tracked repo files would risk mutating git sources or breaking git checkout).
  - Delete stale `.work/cache/hf` contents (verify nothing in `build/`, `src/`, or `tests/` depends on pre-existing `.work/cache/hf` contents — `Initialize-BuildEnv` creates an empty `.work/cache/hf/hub` dir, which stays empty during normal builds).

### 2.4 Optional: Pin `booknlp` wheels offline (check feasibility during Phase 2)
- Currently `booknlp` (`WorkerRuntimes.ps1:31-47`) is the only runtime that still resolves online from PyPI into `.work/cache/pip` (200 MB). If convenient, leave for a small follow-up or download `booknlp` wheels into `CacheDownloads` and add `--no-index --find-links {{Downloads}}` so all 4 runtimes are 100% offline-reproducible. (Do not block Phase 2 if wheel URL collection is large; note status in Phase 2 summary.)

### 2.5 Update docs for Phase 2
- Update `docs/agents/build.md` and `docs/adr/0088-build-and-release.md` to document `runtime/shared-cu128/packages`, build-artifact stripping, and hardlinking of `calibre`/`ffmpeg`/`phonon`/`phonon-cuda`.

### Phase 2 Verification
Run after all Phase 2 edits are complete:
1. Run `build/Invoke-Fetch.ps1 -Force` (or rebuild `runtime-shared-cu128`, `runtime-omnivoice`, `runtime-stt`, `runtime-booknlp`, `runtime-edge`) and `build/Invoke-Assemble.ps1`.
2. Run restricted-DLL-search import probes on **all 4 runtimes** in `.work/portable/StoneText-win-x64`:
   - `runtime/booknlp/python.exe -B -I`: import `torch, transformers, tokenizers, spacy, thinc, booknlp` + `spacy.load('models/spacy/en_core_web_sm')`
   - `runtime/edge/python.exe -B -I`: import `edge_tts, aiohttp`
   - `runtime/omnivoice/python.exe -B -I`: `workers/omnivoice/worker.py --self-check` (and with `CUDA_VISIBLE_DEVICES=-1` verify `"no usable CUDA device"` + `"2.8.0+cu128"`), plus `import omnivoice, torch, torchaudio, librosa, soundfile, transformers`
   - `runtime/stt/python.exe -B -I`: `import torch, torchaudio, faster_whisper, ctranslate2, onnxruntime, av, pyannote.audio` + `workers/stt/worker.py --self-check` (if supported)
3. Verify hardlink link counts (`st_nlink >= 2`) for `calibre`, `ffmpeg`, `phonon`, `phonon-cuda` inside `.work/portable/StoneText-win-x64/runtime/`.
4. Verify zero `.lib` files and zero `torch/include` dirs remain in `.work/portable/StoneText-win-x64/runtime/`.
5. Measure before/after logical size, on-disk size, and file count of `.work/portable/StoneText-win-x64` and `.work/`.
6. Run `build/Invoke-Test.ps1` (and `build/Invoke-Test.ps1 -Slow -Filter 'FullyQualifiedName~OmniVoiceWorkerTests|FullyQualifiedName~EdgeProductionWorkerTests'`).

---

## Phase 3: Collapse 3-Hop Layout, Fast C# Hardlinking, Automated WOF `XPRESS8K`, and Download Pruning

**Goal**: Simplify the cache layout from 3 hops to 2 hops, make Assemble hardlinking take ~1–2 seconds, automate NTFS WOF `XPRESS8K` compression so builds never silently bloat back up, and add optional `-PruneDownloads` to reclaim ~4.5 GB in `.work`.

### 3.1 Collapse 3-hop `cache/vendor/<rt>` → `cache/worker/runtime/<rt>` → `portable` to 2 hops
- **Problem**: Currently every Python runtime file exists as 3 NTFS directory entries (`cache/vendor/<rt>` + `cache/worker/runtime/<rt>/packages` + `portable/StoneText-win-x64/runtime/<rt>/packages`), inflating WizTree logical size to 81 GB and bloating NTFS MFT (~277k entries).
- **Files**: `build/bundle/WorkerRuntimes.ps1`, `build/bundle/rail/Plan.ps1`, `build/bundle/rail/Assembly.ps1`, `build/bundle/worker-install/Stage.ps1`, `build/Invoke-Fetch.ps1`
- **Design**:
  - Build each runtime directly in scratch `$Paths.Temp/runtime-stage/<name>`:
    1. `scaffold` (extract embeddable Python + write `python312._pth`) directly into `$scratchRuntime`.
    2. `resolve` (`pip install --target $scratchRuntime/packages`), `dedupe`, `patch`, `strip-console-scripts`, `strip-build-artifacts` directly on `$scratchRuntime/packages`.
    3. `cuda-dlls` (for `stt`, hardlink from `.work/cache/worker/runtime/shared-cu128/packages/torch/lib` into `$scratchRuntime`), `native-dlls`, and `worker-source` (into `$scratchWorkers`).
    4. Atomically swap `$scratchRuntime` → `.work/cache/worker/runtime/<name>` via `Move-BuildVendorTree` (and `$scratchWorkers` → `.work/cache/worker/workers/<name>`).
  - Do the same for `shared-cu128`: build in scratch, swap directly into `.work/cache/worker/runtime/shared-cu128`.
  - Remove legacy `.work/cache/vendor/{booknlp,edge,omnivoice,stt,shared-cu128}` directories when present (one-time cleanup during `Invoke-Fetch.ps1`).
  - **Keep** `.work/cache/vendor/{ffmpeg,calibre,cpu,cuda}` unchanged because `FfmpegFixture.cs`, `PhononRuntimeFixture.cs`, and `Invoke-Test.ps1` reference them directly.
  - Result: Every Python runtime file has only **2** directory entries total (`.work/cache/worker/runtime/<name>` and `.work/portable/StoneText-win-x64/runtime/<name>`), cutting ~80k–120k NTFS entries.

### 3.2 Replace PowerShell hardlink loop with native C# `CreateHardLinkW`
- **Problem**: `New-BuildHardLinkTree` (`build/core/HardLinks.ps1`) loops in PowerShell calling `Test-Path`, `Split-Path`, `New-Item -ItemType HardLink` per file (~320k cmdlet invocations for 80k files).
- **Files**: `build/core/HardLinks.ps1`
- **Design**:
  - Compile a small inline C# helper `StoneText.Build.HardLinkTree` via `Add-Type` (exact same pattern as `StoneText.Build.TreeJob` in `build/core/ProcessRunner.ps1`; `BuildKit.ps1` already redirects `TEMP`/`TMP` before loading `HardLinks.ps1`).
  - Use P/Invoke `kernel32.dll!CreateHardLinkW` with `\\?\` extended-length path prefix handling (so paths > 260 chars never fail!), `Directory.EnumerateFileSystemEntries`, `Directory.CreateDirectory` cached in a `HashSet<string>` so each destination directory is created once, and `HashSet<string>(OrdinalIgnoreCase)` for `ExcludeDirs`.
  - Keep exact failure semantics: throw with both source and destination paths and Win32 error code/message if `CreateHardLinkW` returns `false` (never silently copy). If destination file exists, delete it first; if destination is a directory, throw.
  - Keep the same PowerShell function signatures (`New-BuildHardLink`, `New-BuildHardLinkTree`, `Move-BuildVendorTree`) so all callers stay unchanged.

### 3.3 Automate NTFS WOF `XPRESS8K` compression in Fetch and Publish
- **Problem**: WOF compression (`compact /c /exe:xpress8k`) is **not** inherited by newly created/overwritten files. Every `Invoke-Fetch`, `Invoke-Assemble`, or `Invoke-Publish` writes uncompressed bytes unless `compact.exe` runs afterward.
- **Files**: `build/BuildKit.ps1`, `build/Invoke-Fetch.ps1`, `build/Invoke-Publish.ps1`
- **Design**:
  - Add `Invoke-BuildCompact -Path <dir> [-Algorithm 'xpress8k']` in `build/BuildKit.ps1`:
    - Runs `compact.exe /c /s:$Path /i /q /exe:$Algorithm` via `Invoke-Child` with a finite deadline (e.g. 600s).
    - Note: `compact.exe` skips files that don't compress well automatically, requires **no admin**, and compresses the underlying NTFS inode (so hardlinking into `portable/` preserves compression with zero extra work!).
    - Support an opt-out switch `-NoCompact` on `Invoke-Fetch.ps1` / `Invoke-Publish.ps1` (or env var `STONETEXT_NO_COMPACT=1`) for fast inner-loop testing if ever needed, defaulting to **enabled**.
    - Allow `-CompactAlgorithm` (`xpress8k` default; `lzx` optional for smallest distribution build).
  - Where to run `Invoke-BuildCompact`:
    - In `Invoke-Fetch.ps1`: run once on each **newly materialized** compressible cache unit right before writing its `.ready` marker:
      - `runtime-shared-cu128`, `runtime-booknlp`, `runtime-edge`, `runtime-omnivoice`, `runtime-stt` → compact `.work/cache/worker/runtime/<name>`
      - `calibre` → compact `.work/cache/vendor/calibre`
      - `ffmpeg` → compact `.work/cache/vendor/ffmpeg`
      - `phonon-cpu` → compact `.work/cache/vendor/cpu`
      - `phonon-cuda` → compact `.work/cache/vendor/cuda`
      - **Skip** `downloads-*` and `models` (already-compressed `.zip`/`.whl`/`.safetensors`/`.bin` weights compress <7% and take time for minimal gain).
    - In `Invoke-Publish.ps1`: run `compact.exe /c /i /q /exe:xpress8k` on the top-level published app files (not `/s:` over the whole bundle, which would rescan `runtime/` and `models/`!) — e.g. pass `$target\*` or compact `$target` without `/s:` plus locale subdirs if desired. That keeps incremental `Invoke-Publish.ps1` overhead under 1 second!

### 3.4 Add `Invoke-Fetch.ps1 -PruneDownloads` (opt-in disk reclamation)
- **Savings**: **~4.5 GB on disk** in `.work/cache/downloads` (deletes extracted `.whl`, `.tar.gz`, `.zip`, `.msi` archives after all units are ready).
- **Files**: `build/Invoke-Fetch.ps1`
- **Rules (critical for safety)**:
  - Opt-in switch `-PruneDownloads` (default off, so offline rebuilds keep archives by default).
  - Only runs after **all** fetch units are ready.
  - **NEVER delete**:
    1. Any file with hardlink count > 1 (all hardlinked model files: `omni_*`, `stt_*`, `hf_*`, `*.model` — deleting them wouldn't free disk space anyway and would break `models` re-linking).
    2. `python-3.12.10-embed-amd64.zip` — required by `WorkerRuntimeFixture.cs` and `EdgeRuntimeFixture.cs` tests!
  - Deletes only single-link (`nlink == 1`) extracted archives (`*.whl`, `*.tar.gz`, `*.zip`, `*.msi`) other than `python-3.12.10-embed-amd64.zip`, keeping `.ready` markers intact so a subsequent warm `Invoke-Fetch.ps1` remains a no-op.
  - Ensure on-demand re-fetch if a downstream unit ever rebuilds after pruning:
    - `ffmpeg`, `calibre`, and `phonon-*` already call `Get-BuildDownload` and re-fetch missing archives automatically.
    - Before running any `runtime-*` unit (`shared-cu128`, `booknlp`, `edge`, `omnivoice`, `stt`), verify its required downloads exist in `CacheDownloads` (or call `Install-WorkerDownloadUnit` for `wheels` / `spacy`, which skips already-present files), so editing a pin or running `-Force` after `-PruneDownloads` seamlessly re-fetches only missing archives.

### 3.5 Update docs for Phase 3
- Update `docs/agents/build.md` and `docs/adr/0088-build-and-release.md` to document:
  - 2-hop layout (`.work/cache/worker/runtime/<name>` direct staging, no `.work/cache/vendor/{booknlp,edge,omnivoice,stt}`).
  - Native C# `CreateHardLinkW` tree linker.
  - Automatic WOF `XPRESS8K` compression in Fetch and Publish (`-NoCompact`, `-CompactAlgorithm`).
  - `-PruneDownloads` switch and automatic on-demand wheel re-fetch if pruned.

### Phase 3 Verification
Run after all Phase 3 edits are complete:
1. Run `build/Invoke-Fetch.ps1` and verify legacy `.work/cache/vendor/{booknlp,edge,omnivoice,stt}` are removed and `.work/cache/worker/runtime/{shared-cu128,booknlp,edge,omnivoice,stt}` are materialized with `nlink == 2` once assembled.
2. Time a full relink via `build/Invoke-Assemble.ps1` (touch one file in `workers/` to force relink) — verify relink completes in seconds and `portable/StoneText-win-x64/data/` is preserved.
3. Verify WOF compression via `compact /q` on `.work/portable/StoneText-win-x64/StoneText.exe` and `.work/portable/StoneText-win-x64/runtime/shared-cu128/packages/torch/lib/torch_cuda.dll` — both must report compressed.
4. Measure final `.work/` and `.work/portable/StoneText-win-x64/` logical size, on-disk size, and file count; compare against baseline table at top of this doc.
5. Run `build/Invoke-Test.ps1` (full default tier) and `build/Invoke-Test.ps1 -Slow -Filter 'FullyQualifiedName~OmniVoiceWorkerTests|FullyQualifiedName~EdgeProductionWorkerTests'`.
6. Optional smoke check (if desired): `BundleRelocation` smoke scenario proves the relocated bundle stays self-contained, passes `inside_app(entry)` with `../shared-cu128/packages`, and writes zero bytecode.
