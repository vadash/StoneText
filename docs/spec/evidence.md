# Evidence

What has actually been observed, and what each observation does **not** cover. One entry per area, newest last. A number here is a measurement from a named run, never a specification; the requirements are in [acceptance.md](acceptance.md) and the product in [v1.md](v1.md).

Rule for this file: state the measurement, the run it came from, and its limit. Narrative of how a bug was found belongs in the commit that fixed it.

## Build and bundle (2026-10-26, development host)

Host: Windows 11 IoT Enterprise LTSC, build 26100, 17,098,334,208 bytes RAM, non-admin. Not a clean-Windows observation.

- Release: `.work/scratch/release/StoneText-win-x64`, published under pinned SDK 10.0.303 and runtime 10.0.13, self-contained `win-x64`.
- Totals from `bundle-manifest.json`: 23,002 files, 3,958,626,086 bytes recorded. A recursive walk counts 23,003 files / 3,958,730,608 bytes including the manifest itself. Areas: runtime 22,555 files / 1,888,726,695 B, models 38 / 1,922,747,445 B, app 402 / 147,107,735 B, workers 7 / 44,211 B. Three independent publishes agreed.
- Publish wall time 167–203 s; `build/Invoke-Build.ps1 -WorkerManifest` alone ~90 s and re-derives 125 pins.
- Runtime versions reported by the bundle probe: python 3.12.10, torch 2.14.1, transformers 5.20.2, spacy 3.8.16, booknlp 1.0.8.
- Purity: zero `__pycache__` directories and zero `.pyc` files in the release.
- Containment: a publish (167 s) followed by the `BundleRelocation` smoke (97 s) left machine state identical across seven sampled areas — zero differences. The probe is a **bounded sample** of plausible write locations, not a syscall audit; it cannot see a write to an unprobed path or registry key, and it samples the contained `%TEMP%`, not the real one.
- Limit: `site_imported_after_imports: true` in the relocation record. `weasel` performs a late `import site`; `site_user_site_enabled: false`, `site_path_unchanged: true`, and an empty `path_outside_app` prove it enables nothing.

## Phonon bundle (2026-10-28, development host)

`build/Invoke-Checks.ps1 -Mode Publish` exit 0 in 124 s on this host: it staged the pin, re-verified the stage without network, wrote `bundle-manifest.json` by hashing the release, and re-verified every section including the new `phonon` one.

- Staged tree `.work/scratch/release/StoneText-win-x64/runtime/phonon`: 34 files, 92,863,859 bytes. The manifest records `ptts.exe` 21,335,552 bytes, sha256 `bfdba41c71aee5ef893d1c3a53d8ae8ef2dc7da0b5f006d550b00377fe127499`; 7 model files; `voices.jsonl` 7,806 bytes, sha256 `7a146500496e9959c009bf2f5c06a381b5b3e2cf82a5b53226d7b36e7f93a173`.
- Catalog: 25 voices, each tensor 256,136 bytes, listed in the catalog in source order and recorded one record per voice with its own sha256.
- `& '.\runtime\phonon\ptts.exe' --version` run from the published folder printed `ptts 0.5.0`, which the manifest records as `reported_version`.
- Limit: the development host with the network available at build time. Staging is build-time only; the product performs no download. No relocation or offline run of this stage was performed here, so this proves the stage matches its pin, not that it synthesizes speech on a machine with nothing else installed.

## Relocation (2026-10-26)

`build/smoke/Invoke-DesktopSmoke.ps1 -Scenario BundleRelocation` is in the default selection and must run. App at `.work/scratch/smoke/bundle-relocation/Stöne Böök Äpp 27` (space and non-ASCII), cwd `.work/scratch/smoke/neutral cwd 27`, separate data root. 144 s on the first run, 97 s on the containment rerun. Through the real workflow: OS file picker import, real offline analysis of `casting-automatic`, two review rows, exit 0. The app folder was byte-identical afterwards (23,003 files, four pinned sha256, `config.json` excluded because the harness writes it). FFmpeg probe from the relocated folder with PATH replaced by an empty directory: `ffmpeg version 8.1.2-essentials_build-www.gyan.dev`, libopus present. Zero new executables in every temp root, zero orphan worker pids.

Limit: development host with global Python, FFmpeg and .NET present. This proves the bundle did not *add* to the machine, not that it runs where nothing exists.

## BookNLP analysis (2026-10-23, Alice tome 1, chapters 1–2)

Peak working set 2,159,968,256 B (≈2.16 GB); analysis elapsed 44.22 s; analysis work-disk sampled peak 261,208 B on a 5 s cadence (largest sample, not an unsampled maximum). Thread policy: `OMP_NUM_THREADS`/`MKL_NUM_THREADS`/`OPENBLAS_NUM_THREADS` = 4, runtime-reported `at::get_num_threads()` = 4, inter-op 1. One worker process, `-B -I -X utf8`.

Result quality: 4 review rows — Alice 36 passages (alias "poor Alice"), then three 1-passage clusters. Chapter 2 was excluded and its probe sentence is absent from analysis input, source spans, and model input.

Network: `network.exercised = false`. Production offline env (`HF_HUB_OFFLINE=1` et al.) is env-only, not kernel enforcement; nothing downloaded.

Limit: tome-scale, not a whole-book envelope. Kernel-enforced network denial was not exercised — see [history.md, AppContainer](../history.md).

## Casting (2026-10-24, `CastingManual` and `CastingAutomatic` smokes)

Both ran on a per-run ghost desktop against the deterministic six-voice fixture catalog, not the live Edge service. Observations: catalog normalization by metadata field only (deprecated voices listed but unavailable); refresh landing a fresh catalog, replacing a held one on success, and changing nothing when the read fails while a catalog is held, the two held-catalog refreshes proven by the fixture's catalog-request log rather than inferred from button state; reservations refused at both the assignment and the container-selection path with the checked box returning to the owner's choice; accent narrowing hiding only unowned off-filter rows; preference edits surviving refresh; readiness text naming deficient roles before the catalog and before assignments; automatic fill taking the character's previous automatic choice first, then the provider, then the voice id, so an identical recast reproduces the identical cast.

Screen-capture limit: per-state screenshots show a blank WPF client area because `PrintWindow` cannot capture the hardware-rendered surface. State evidence is the report JSON and UIA reads; the images prove window presence only.

## Conversion (2026-10-26, `ConversionRecovery` smoke, 134 s wall)

Killed the real application after 4 of 23 chunks committed. Relaunch offered the interrupted conversion naming the book, with import disabled and both recovery controls present; the fixture's synth log then names exactly the two damaged plus 19 missing chunks and neither of the two intact ones, so only the work that needed redoing was requested. Resume reached 23 of 23 with its one recorded failure being the blocked cleanup.

The resumed chunks' own bytes, the two metadata copies, and their byte identity are the workflow seam's proof ([FinalizationWorkflowTests](../../tests/StoneText.App.Tests/Conversion/FinalizationWorkflowTests.cs), `FinalizationRecoveryTests`, `ConversionRecoveryTests`); this run no longer restates them.

This run also forces the one outcome the success path hides: the scenario holds one file in the analysis area open without sharing, so the single deletion site cannot remove it and the conversion settles at `Cleanup pending` instead of `Completed`. Recorded: the settled line names cleanup as pending and both remedies; the failed delete reached `recovery.json` as stage `cleanup` with its reason; the offer named the book, said only cleanup remains, and repeated the reason; import stayed disabled while both recovery controls stayed present; and the audit dialog fired once. Releasing the handle and discarding removed the work tree only — the notice cleared, import re-enabled, and all four seeded protected DATA-root files kept their exact bytes.

Export produced `000100.opus` 19.6625 s and `000200.opus` 15.1265 s — Ogg Opus, mono, 48 kHz, `title` equal to the numeric stem, tracks 1 and 2, only encoder/title/track tags — before the finalization seam's own record was asserted.

Fixture worker is deterministic: live Edge synthesis and a real service catalog were **not** exercised, and the analysis was real offline BookNLP. Because this run's finalization followed a mixed interruption, export-only offline resume is proven at the workflow seam with a throwing provider rather than with the network physically disabled.

## Test tiers

The default tier (`Tier!=Slow`) runs in ~58–60 s with the whole self-test suite. Real-process proofs carry `[Trait("Tier","Slow")]`: worker bootstrap, job ownership and kill, the production Edge offline probe, real FFmpeg encode, real import.

## Verification ratio after the trims (2026-10-27, `build/Invoke-Checks.ps1 -Mode Verify`)

Printed by the `line-count` step of `build/Invoke-Checks.ps1 -Mode Verify`, which reports and never gates. Counts are the working tree; the baseline is `build/line-count-baseline.json`, measured from `git ls-tree -r ce48f0d` on 2026-10-26.

| Layer | At `ce48f0d` | Now | Delta |
| --- | --- | --- | --- |
| Product (`src` `*.cs`/`*.xaml`, `workers` `*.py`) | 13,067 | 13,067 | 0 |
| Seam tests (`tests` `*.cs`) | 13,569 | 13,372 | −197 |
| Smoke + verdicts (`build/smoke`, `build/verdicts`) | 10,093 | 7,726 | −2,367 |
| Other build tooling (`build` `*.ps1`/`*.py`) | 8,315 | 7,607 | −708 |

Verification (seam + smoke + verdicts) fell from 23,662 to 21,098 lines: **−2,564 lines**, ratio **1.81× → 1.61×**. Seam tests alone fell 13,569 → 13,372 (−197 lines), ratio 1.04× → 1.02×.

Limit: the acceptance criterion "ratio below 1.2×" is met only by the seam-only reading (1.02×). With smoke and verdicts counted as verification, the ratio is 1.61× — the whole-desktop-scenario suite does not fit under a 1.2× budget that includes it. Build tooling is reported as context and never counted as verification.

## v2 provider-neutral pipeline (2026-10-29, development host)

Host as in the first entry. `build/smoke/Invoke-DesktopSmoke.ps1 -Scenario MixedProviders` exit 0 on `casting-automatic.epub`: the app exited 0, no orphaned worker remained, and the user's foreground window was unchanged. Limit: the harness does not record a wall time in the sample, so the figures below are the ones the committed recording carries and no run duration is claimed for it. The committed recordings are `build/smoke/samples/MixedProviders.json` and, for the casting runs below, `CastingManual.json` and `CastingAutomatic.json`.

- One conversion, two providers: 23 committed chunks (`snapshotChunkCount` 23) — 17 Edge `mp3` at 1.512 s each from the deterministic fixture worker and 6 Phonon `wav` at 2.32–2.80 s, which contributed 15.04 s of the run's 40.744 s. Each chunk record carries its provider, container, 24 kHz, mono, and nothing transcodes one provider's audio into the other's format. Limit: the Edge durations are the fixture worker's fixed 1.512 s output, so the provider mix is real and the Edge audio content is not.
- Chapter parts: `000100.opus` (13 members) probes 23.6145 s against a member sum of 23.608 s; `000200.opus` (10 members) 17.1425 s against 17.136 s. Both deltas are 0.0065 s, inside the export's one 0.05 s duration tolerance. The residue is Ogg page padding, which is what the app's own `CommittedAudio.VerifyPart` allows, so this is a sum within tolerance, not sample-exact equality. Limit: one bundled FFprobe reading per part, taken after the encode.
- Children: host and app both `Normal`; every speech and export child `BelowNormal` — 4 Edge workers and 2 FFmpeg unpinned (affinity 0), and 6 `ptts` at masks {12, 12, 48, 48, 192, 768}, a subset of the planned {12, 48, 192, 768} for `phonon.concurrency = 4`, core 0 free, two threads per child. Limit: the record holds priority class and affinity, not IO priority or the suspended start, which stay the child launch plan's own proof, and it holds only children whose class read succeeded, so these are the sampled children and not a launch count. Priority alone did not thin the batch: all 17 Edge and all 6 Phonon chunks committed in that one run.
- Pinned runtime: `ptts.exe` printed `ptts 0.5.0`, equal to the manifest's pinned line, exit 0, 7 model files, 25 catalog rows, 0 missing tensors. Limit: the staged runtime in the scenario's own app copy, not a fresh install on another machine.
- Network: `network.exercised = false`. The bundled BookNLP worker ran its production offline path (`HF_HUB_OFFLINE=1`) and the Edge side was the fixture worker; no kernel-level denial was attempted, because the AppContainer prerequisite in [history.md](../history.md) is still unmet. This records that no service was reached, not that the machine could not have reached one.
- Substitutions: live Edge synthesis was **not** exercised — a deterministic fixture worker was staged over `workers/edge/worker.py` in `mixed` mode with `synthesize-mp3`, and the record states `catalog-staging.liveServiceExercised = false`. The analysis was real offline BookNLP and the Phonon synthesis was the real pinned runtime. The run used its own ghost win32 desktop, and its screenshots show a blank WPF client area for the `PrintWindow` reason recorded above.
- Bundle these runs used: `build/Invoke-Checks.ps1 -Mode Publish` exit 0 in 2 m 47 s, 23,089 files, Phonon 0.5.0 with 25 voices, FFmpeg 8.1.2. Limit: the development host with the network available at build time, as the Phonon bundle entry states.

### Synthesis rate (2026-10-29, staged runtime)

- Pinned width 4 (masks {12, 48, 192, 768}, two threads each): 8 chunk-like lines from `casting-automatic.epub` produced 19.68 s of audio in 3.02 s wall, or 6.53 audio-s per wall-s. One unpinned process with `--threads 12` produced 19.60 s in 4.95 s, or 3.96 audio-s per wall-s. The pinned width is 1.65× the single process.
- In the run itself `ptts` reported `generated 2.56s in 0.59s (RTF=0.2315, first chunk 152ms)` for `chunk-000019`, whose committed duration is exactly 2.56 s.
- Method, so the number can be reproduced: `.work/scratch/phonon-bench.ps1` calls the staged `runtime/phonon/ptts.exe` with the model, voice, language, device, and quantization arguments the app uses, once per line, and sums the produced WAV durations with the bundled `runtime/ffmpeg/ffprobe.exe`. The script lives in scratch and is not committed.
- Limit: 8 short lines through one staged runtime, wall time of separate processes; not a whole-book envelope and not the app's own scheduling path.

### Export graph cost (2026-10-29, bundled FFmpeg)

The graph shape the app encodes one chapter part with: one normalize link per member chunk, one concat, one libopus encode.

- 13 inputs: 0.22 s, 162,565 B, 16.6 ms per input.
- 200 inputs: 2.37 s, 2,528,568 B, 11.9 ms per input.
- Method: `.work/scratch/export-bench.ps1` builds that graph with the bundled `runtime/ffmpeg/ffmpeg.exe` over generated 24 kHz mono chunks and times the encode. Scratch, not committed.
- Limit: one graph per size, a single run, encode time only, over generated sine audio. The shape is the app's; the input is not a book, and this is not a whole-book envelope.

### Casting on the v2 surface (2026-10-29)

- `CastingManual` exit 0 in 269.30 s and `CastingAutomatic` exit 0 in 233.05 s, both on the stated prerequisites: real offline BookNLP analysis, the deterministic fixture Edge catalog, and the pinned Phonon voices for the two reserved fallback rows, which the record names `(phonon)` and distinct.
- Limit: the live Edge service was not exercised in either casting run, exactly as the Casting entry above records. These samples prove the surface and the recorded cast, never the service.
- Not observed: a Phonon voice preview through the preview player. No desktop preview of Phonon audio was exercised, so preview across the two containers stays unproven here.

## Phonon CUDA component, r2 (2026-10-31, run 10)

`Phonon CUDA` run 41192851668 (`workflow_dispatch` on `main` at `9d924fb`) published `phonon-cuda-0.6.0-r2` and committed the pin as `57d7be1`. Upstream `gradium-ai/xn-ptts` at `95bf24d1ca5e94f0f62abe588b1ccb6f093bcc9c` (v0.6.0), toolkit CUDA 12.9.2, targeted compute capability 80 (printed by the build step; the release notes and the pin carry the same values).

- Archive `ptts-0.6.0-cuda-sm80-x86_64-pc-windows-msvc.zip`: 710,132,227 bytes, sha256 `fdb090996ec09809d839987ef1b6ceae8987ba91771e61c174d3747b4b95326f`.
- Files: `cublas64_12.dll` 102,518,272; `cublasLt64_12.dll` 668,673,536; `cudart64_12.dll` 583,680; `curand64_10.dll` 79,197,696; `nvrtc-builtins64_129.dll` 7,217,664; `nvrtc64_120_0.alt.dll` 89,899,520; `nvrtc64_120_0.dll` 89,832,960; `ptts.exe` 25,144,320, sha256 `490894bbff68775d4068875f1f6fa8eb736ad48a9bdc66f4724aea67e9581c69`.
- The seven DLLs are byte-identical to `-r1`, compared before that release was removed; only the executable changed, which is why the repin's tool record changed and its library records did not.
- `ptts.exe --version` printed `ptts 0.6.0`, both in the publication gate and from the staged `runtime/phonon-cuda`.
- The staged executable carries ten `sm_80` architecture markers and no `sm_75` or `compute_75` marker, so the bf16 kernels are in the artifact rather than only in the build target.
- `build/Invoke-Checks.ps1 -Mode Publish` exit 0 in 397 s: it downloaded the r2 archive through the release REST endpoint, staged both components, wrote `bundle-manifest.json` (22,985 files, 4,383,808,630 bytes; two Phonon components, 50 voices, 125 pinned paths) and re-verified every section.
- `-r1` was 710,126,099 bytes, sha256 `4e9cf2737e5e31613b0f72d6fc60caedd3bb9f54337d7ce757b233191eb01df8`; the owner removed that release and tag after the repin, so the values above are the record and no build reads them.
- Limit: at publication no GPU had executed the archive, so the bf16 path was proven present in the binary and the build target, not by a synthesis run; the 8.6 synthesis record below is the later execution. The RTX 2060 SUPER still cannot run it by design, and execution on 8.9 through forward-compatible PTX JIT stays expected, not measured.

## Both Phonon device variants staged (2026-10-31, development host)

`build/Invoke-Checks.ps1 -Mode Publish` exit 0 in 167.8 s on a warm cache (warmed by `build/Invoke-Build.ps1`, exit 0 in 499.4 s), both started from a hidden console under finite hard deadlines of 900 s and 600 s. Host: Windows 11 10.0.22631, 24 processors, NVIDIA GeForce RTX 3070 Ti, driver 621.01, compute capability 8.6. No run used the GPU.

- Release `.work/scratch/release/StoneText-win-x64`: `bundle-manifest.json` records 22,963 files / 4,381,396,263 bytes; a recursive walk including the manifest counts 22,964 files / 4,381,472,198 bytes (the 75,935-byte manifest is the only difference).
- Layout table entries that were verified: `runtime/phonon` (dir), `runtime/phonon/ptts.exe`; `runtime/phonon-cuda` (dir), `runtime/phonon-cuda/ptts.exe`, and the seven CUDA libraries below.
- Component `cpu`, staged at `runtime/phonon`: 34 files / 92,863,859 bytes on disk, equal to the manifest's `component.bytes`; 1 tool `ptts.exe` (21,335,552 bytes), 0 libraries, 25 catalog voices, weight file `model.q8.gguf` (64,512,352 bytes). Archive `ptts-0.5.0-x86_64-pc-windows-msvc.zip` 7,759,298 bytes, sha256 `6118d42bdf60dacabb909ddef4232648ea2927678b07e206ce11f80e732294fe`.
- Component `cuda`, staged at `runtime/phonon-cuda`: 41 files / 1,172,907,523 bytes on disk, equal to the manifest's `component.bytes`; 1 tool `ptts.exe` (25,144,320 bytes), 7 libraries (`cublas64_12.dll`, `cublasLt64_12.dll`, `cudart64_12.dll`, `curand64_10.dll`, `nvrtc-builtins64_129.dll`, `nvrtc64_120_0.alt.dll`, `nvrtc64_120_0.dll`), 25 catalog voices, weight file `model.safetensors` (102,823,920 bytes). Archive `ptts-0.6.0-cuda-sm80-x86_64-pc-windows-msvc.zip` 710,132,227 bytes, sha256 `fdb090996ec09809d839987ef1b6ceae8987ba91771e61c174d3747b4b95326f`.
- `build/Invoke-Checks.ps1` (default `-Mode Verify`) exit 0 in 68.5 s on the same warm cache, including the bundle-manifest self-test that accepts the two Phonon components.
- Staging and verification: `stage-phonon` and `verify-phonon` both exited 0. The stage step ran `Assert-PhononStage` and one `Assert-PhononToolsRun` per component, then the separate verify step re-read the release from disk alone. Its exact-path proof passed for both staged folders and their files. `verify-bundle-manifest` then reported 2 Phonon components (`cpu`, `cuda`), 50 voices, 125 pinned paths, and exited 0; the manifest records both components.
- Added release size: the CUDA component adds 1,172,907,523 bytes. Subtracting its recorded bytes from the manifest total gives a CPU-only release of 22,922 files / 3,208,488,740 bytes, against 22,963 files / 4,381,396,263 bytes for the shipped two-variant release.
- Per-variant disk cost on this host: `cpu` 7,759,298 archive + 92,863,859 extracted vendor tree + 92,863,859 release stage = 193,487,016 bytes; `cuda` 710,132,227 + 1,172,907,523 + 1,172,907,523 = 3,055,947,273 bytes. Each archive is cached once per component under `.work/cache/downloads`, so the archive is not duplicated per stage.
- Method: component file and byte counts are a recursive walk of the release folder; archive bytes and sha256 are the cached archive's own bytes; the remaining figures are `bundle-manifest.json`, `phonon-staging.json`, and the publish log's own records.
- Limit: no GPU synthesis was run in this staging pass, so it proves both components were staged and re-verified at their production paths, not that inference runs on this 8.6 card; the CUDA synthesis record below is that later execution. The CUDA artifact targets compute capability 8.0 (`sm_80`), and the executable loading its libraries on a machine without a driver stays unexercised.

## CUDA Phonon synthesis on this host (2026-10-31)

`build/smoke/Invoke-DesktopSmoke.ps1 -Scenario CudaSynthesis` exit 0 in 85.9 s, started from a hidden console under a finite hard deadline of 960 s (the record's own timeout is 900 s). Host: Windows 11 10.0.22631, NVIDIA GeForce RTX 3070 Ti, driver 621.01, compute capability 8.6, read by `nvidia-smi --query-gpu=name,driver_version,compute_cap` (exit 0). The run's own evidence document is committed verbatim as `build/smoke/samples/CudaSynthesis.json` (sha256 `36e54ea8b959dbbfef7e70b9513f0a27f952d97e2da9e48c38054ddb8126dac1`, the run's document with its line endings normalized to the repository's LF).

- Config-selected cuda component: the app copy at `.work/scratch/smoke/cuda-synthesis-app` launched with `phonon.device = cuda`. Its staged `runtime/phonon-cuda` folder reported `ptts 0.6.0`, equal to the pin's line, with `ptts.exe` present and no error. Both components stayed staged; the CPU component only served the cast catalog.
- Device the conversion froze: the `synthesis-device` step records `device: cuda` for provider `phonon`, so the checkpoint named the CUDA device for every chunk, and the status line reported the book complete with both metadata copies saved.
- Children: 25 observed. 23 `ptts` children ran `runtime/phonon-cuda/ptts.exe` (priority BelowNormal, affinity masks 12, 48, 192, and 768), and 2 `ffmpeg` children ran the staged FFmpeg. No child ran the CPU component's `ptts.exe`.
- Chunks and parts: 23 committed chunks, all provider `phonon` and container `wav`, 24 kHz mono, 1.52 to 4.72 s; 2 parts `000100.opus` and `000200.opus`; the app exited 0.
- Limit: this proves a real synthesis executed on this 8.6 Ampere card and that the frozen plan selected cuda with the CUDA folder's own children. It is not a benchmark: the CPU-versus-CUDA timing this decision needs is the synthesis benchmark entry below ([#98][gpu-benchmark]). It is not a whole-book envelope: the committed book is a synthetic 123-word, two-chapter fixture yielding 23 short chunks. It does not cover a pre-Ampere or a second Ampere card, so the 8.9 path stays expected, not measured. An earlier run of the same command failed while finalizing with `Access to the path is denied.` before either metadata copy existed; the rerun recorded here exited 0, so that failure's cause is unmeasured and no repeatability claim is made.

## OmniVoice CUDA worker runtime staged and measured (2026-10-31)

The ticket names an RTX 2060 SUPER with 8 GiB and driver 621.01 as the proving machine. This run executed on the development host instead: Windows 11 10.0.22631, NVIDIA GeForce RTX 3070 Ti, 8192 MiB, driver 621.01, compute capability 8.6. That is the same driver and the same 8 GiB ceiling but a different card, and the card below is the one the self-check and the measurement printed; the 2060 SUPER was not exercised here.

- Staged and pinned: torch 2.8.0+cu128, torchaudio 2.8.0+cu128, omnivoice 0.2.1, model `k2-fsa/OmniVoice` at commit `c5fdb5ccb189668d56333f77ba2629f4cd7535f4`, staged under `models/huggingface/hub/models--k2-fsa--OmniVoice` with `refs/main` carrying that commit and 8 files in `snapshots/<commit>/`. The self-checks after the 92-wheel closure report 230 manifest pins and 92 vendored distributions.
- Warm-cache staging: `Publish-WorkerBundleStage` downloaded nothing — no download line appears in its log — so the staged bytes came from the existing cache. `build/Invoke-Checks.ps1 -Mode Publish` exit 0 in 347 s; `-Mode Verify -Slow` exit 0 in 145 s including `OmniVoiceWorkerTests`; the earlier `-Mode Verify` exit 0 in ~69 s. Together those are the offline staging proof and both gates.
- Positive self-check, printed verbatim by the assembly `PostCheck`: `omnivoice worker self-check ok: torch 2.8.0+cu128, torchaudio 2.8.0+cu128, CUDA NVIDIA GeForce RTX 3070 Ti (8.6, 8191 MiB)`.
- Negative self-check with `CUDA_VISIBLE_DEVICES=-1`: exit 1 with `omnivoice worker self-check failed: no usable CUDA device (torch 2.8.0+cu128)`, and no CPU path was offered.
- Offline GPU chunk, run from the published release with `HF_HOME=<release>/models/huggingface`, `HF_HUB_OFFLINE=1`, `TRANSFORMERS_OFFLINE=1`, `CUDA_VISIBLE_DEVICES` unset and `reset_peak_memory_stats()` before load: a 313-character audiobook chunk loaded in 2.88 s and generated in 2.21 s, producing 18.8 s of 24 kHz mono 16-bit WAV. Load allocated 1.892 GiB and reserved 1.914 GiB; peak after generation was 2.15 GiB allocated / 2.557 GiB reserved.
- 8 GiB ceiling: 2.557 GiB peak reserved leaves the ceiling clear, so this runtime has no VRAM blocker on an 8 GiB card at this chunk size.
- Release size: the previously recorded release was 22,963 files / 4,381,396,263 bytes; it is now 52,918 files / 15,681,882,932 bytes, so the runtime plus model added 29,955 files / 11,300,486,669 bytes. The model subtree alone is 9 files / 3,267,443,442 bytes — the 8 downloaded files (3,267,443,402 bytes) plus the 40-byte `refs/main`. The weights are hard-linked, not copied: link count 3 across cache, bundle and release, so no second copy of the model exists.
- Method: file and byte counts are a recursive walk of the release; the runtime and model versions are the staged and installed packages' own records; the self-check lines, gate exit codes and wall times are the commands' own output and the publish logs; the load, generate and VRAM figures are the offline chunk run's own instrumentation. No figure here is a rounded paraphrase of a recorded byte or second value.
- Limit: this is not a benchmark — one synthetic chunk at one instruct string on one 8 GiB Ampere card, with no whole-book envelope, no CPU comparison, and load/generate times that are single warm-disk/OS-cache runs. It does not prove the 2060 SUPER named in the ticket, only an 8 GiB Ampere card on the same driver. The Turing card is exercised below, in the entry "OmniVoice CUDA synthesis on the RTX 2060 SUPER".

## OmniVoice CUDA synthesis through the desktop (2026-10-31)

The ticket names an RTX 2060 SUPER with 8 GiB and driver 621.01 as the proving machine. This run executed on the development host instead: Windows 11 10.0.22631, NVIDIA GeForce RTX 3070 Ti, 8192 MiB, driver 621.01, compute capability 8.6. The 2060 SUPER was not exercised, and every value below is the 3070 Ti's own.

`build/Invoke-Checks.ps1 -Mode Publish` exit 0 in 356.00 s from a hidden console under a finite hard deadline, writing a release of 52,919 files / 15,681,929,537 bytes. `build/smoke/Invoke-DesktopSmoke.ps1 -Scenario OmniVoiceSynthesis` exit 0 in 151.05 s under a finite hard deadline of 1,500 s (the record's own timeout is 900 s), focus preserved. The run's evidence document is committed verbatim with LF line endings as `build/smoke/samples/OmniVoiceSynthesis.json` (sha256 `794d4a1ec8b19a56ebb2e22a094957420be683ab83e311bfe32179efa685f5f2`).

- GPU step: `nvidia-smi --query-gpu=name,driver_version,compute_cap` exit 0, `NVIDIA GeForce RTX 3070 Ti`, driver `621.01`, capability `8.6`.
- Cast: `stone-elowen`, `stone-iris`, `stone-edmund`, and `stone-jasper` from the staged catalog, four distinct ids, every assignment label ending `(omnivoice)`; both fallback rows read `not chosen` and readiness read `The cast is ready.`
- Frozen synthesis section: provider `omnivoice`, device `cuda`, runtime revision `sha256:b2fb4240d4f18088811555423a469369cf1652e14c3e368f59c2a4b289d45c52`.
- Conversion: the snapshot planned 23 chunks; the recovery record was sampled up to 22 committed chunks before cleanup removed the tree, all provider `omnivoice`, container `wav`, 24 kHz mono, 1.1 s to 4.49 s, 43.94 s in total. Status: `Book complete: 2 of 2 chapter parts and both metadata copies saved. The working data was removed; import an EPUB to start another book.` Export produced `000100.opus` (13 member chunks, 25.2265 s) and `000200.opus`.
- One resident worker: exactly one sampled pid, 23144, whose executable is the app copy's `runtime\omnivoice\python.exe`, priority BelowNormal. One FFmpeg child, 19532, ran the staged FFmpeg. The 23-chunk plan used one worker process, not one per chunk.
- The same runtime's one-chunk check, run from the app copy after it exited with `HF_HOME=<appCopy>/models/huggingface`, `HF_HUB_OFFLINE=1`, `TRANSFORMERS_OFFLINE=1` and no `HF_HUB_CACHE`: exit 0, torch `2.8.0+cu128`, torchaudio `2.8.0+cu128`, device `NVIDIA GeForce RTX 3070 Ti`, capability `8.6`, driver `621.01`, 18.8 s of 24 kHz mono WAV, peak reserved VRAM `2.557 GiB`.
- Two product corrections preceded the passing run: six catalog design strings used descriptors outside the runtime's instruct vocabulary (`warm tone`, `bright voice`, `mature voice`, `deep voice`) and were replaced with supported ones, and the checkpoint no longer requires a fallback row the cast's providers do not demand. The pinned catalog test and a new snapshot test cover both.
- Method: the GPU, cast, identity, status, chunk and child figures are the run's own evidence steps; the peak VRAM and audio duration are the staged runtime's own JSON report; the publish figures are the publish log's records.
- Limit: one synthetic two-chapter fixture book and one synthetic 313-character check chunk on one 8 GiB Ampere card. Not a benchmark and not a whole-book envelope. The 2060 SUPER named by the ticket stays unexercised by this run; it is exercised below, in the entry "OmniVoice CUDA synthesis on the RTX 2060 SUPER", and the 22 sampled chunk rows are a sampling result, not a launch count.

## OmniVoice CUDA synthesis on the RTX 2060 SUPER (2026-11-01)

Host: Windows 11 IoT Enterprise LTSC 10.0.26100 (24H2), AMD Ryzen 5 1600 (6 physical cores, 12 logical), 16,697,592 B visible RAM, NVIDIA GeForce RTX 2060 SUPER with 8192 MiB, driver 621.01, compute capability 7.5, read by `nvidia-smi --query-gpu=name,driver_version,memory.total,compute_cap` (exit 0). Every run started from a hidden console under a finite hard deadline.

- Staging: `build/Invoke-Build.ps1 -WorkerManifest` exit 0 in 1121.91 s under a 3600 s deadline. It downloaded the cu128 wheel closure, `omnivoice 0.2.1` and the pinned snapshot, re-resolved the two vendored trees, and staged the 230-asset worker bundle. `build/worker-manifest.json` reproduced byte-identically, so the pins stayed machine-independent.
- Publish: a first attempt expired at its 900 s wall inside `verify-bundle-manifest` — a named failure. The rerun under a stated 1800 s deadline exited 0 in 1136.05 s: release 52,919 files / 15,681,929,561 bytes, manifest verified, 2 Phonon components with 50 voices and 230 pinned paths. This release is 24 bytes larger than the 3070 Ti's recorded 15,681,929,537 with the same file count; the bundle manifest records host facts and no cross-host manifest comparison was made, so the difference is recorded, not explained.
- Smoke: `build/smoke/Invoke-DesktopSmoke.ps1 -Scenario OmniVoiceSynthesis` exit 0 in 371.60 s under a 1200 s deadline, focus preserved. The run's evidence document is committed as `build/smoke/samples/OmniVoiceSynthesis.json` (sha256 `7ef96f3b0718c11730ab505f5834614616f5509dc0abb90a755586185a27f649`). The run recorded the card as NVIDIA GeForce RTX 2060 SUPER, driver 621.01, capability 7.5; the runtime's own one-chunk check reported torch and torchaudio `2.8.0+cu128`, 18.8 s of 24 kHz mono WAV, and 2.547 GiB reserved.
- Conversion: the frozen plan named provider `omnivoice`, device `cuda`, runtime revision `sha256:b2fb4240d4f18088811555423a469369cf1652e14c3e368f59c2a4b289d45c52`. 23 chunks committed, every one provider `omnivoice` and container `wav`, 24 kHz mono, 1.03–4.47 s; 2 parts, `000100.opus` 25.8565 s and `000200.opus` 21.4365 s. One resident worker pid ran `runtime/omnivoice/python.exe`, the app exited 0, and the status line reported both metadata copies saved with the work data removed.
- One-chunk timing, from a throwaway script (`.work/scratch/bench/omni_timing.py`, not committed) on the published runtime, alone, with the same 313-character paragraph and design string as the check: probe and torch import 6.483 s, model load 16.613 s, generate 3.971 s for 18.8 s of audio (RTF 0.2112, 78.82 chars/s), WAV write 0.002 s, total 27.069 s; peak 2.547 GiB reserved, 2.15 GiB allocated. Projection: 72,000 s of audio at that rate is 15,206 s ≈ 4.2 h of generation plus one model load; it excludes analysis, export and per-chunk variance.
- Limit: one synthetic two-chapter, 123-word fixture book, 23 short chunks, one design voice, one language, and one chunk behind the rate. The timing run sat alone on the GPU but its model load was a single warm-ordering read. Not a whole-book envelope and not a benchmark across chunk sizes. The 3070 Ti recorded load 2.88 s, generate 2.21 s and 2.557 GiB reserved for the same text, so this card generates about 1.8× slower.

## The CUDA floor on the RTX 2060 SUPER, and the CPU path unchanged (2026-11-01)

Host: as in the entry above. `build/smoke/Invoke-DesktopSmoke.ps1 -Scenario CudaFloor` exit 0 in 287.39 s under a 1200 s deadline, focus preserved. Its evidence document is committed as `build/smoke/samples/CudaFloor.json` (sha256 `a1d73ad87ebe48e22cc3e17c896f5516e237766cfd6bcf4e0ddab23f8521c464`), replacing a recording that carried the 7.5 value without a host identity.

- CUDA launch (`phonon.device = cuda`): the casting screen recorded `phonon: The CUDA Phonon runtime needs compute capability 8.0 or newer; this machine reports 7.5.` That is the declared floor from [ADR-0011](../adr/0011-cuda-is-the-only-gpu-backend.md), reported before any chunk is attempted.
- CPU launch (`phonon.device = cpu`): the same fixture book was analyzed, cast to staged voices and converted to 2 exported parts, with the app exiting 0.
- Limit: this proves the availability declaration and the unchanged CPU path. It does not attempt Phonon synthesis on 7.5 and cannot: the pinned component is built for `sm_80`, and the bf16 kernels exist only from Ampere. The CUDA Phonon synthesis record remains the 3070 Ti's.

## Phonon CPU-versus-CUDA synthesis benchmark (2026-10-31, development host)

Host: Windows 11 Enterprise 10.0.22631, AMD Ryzen 9 5900X (12 physical cores, 24 logical), NVIDIA GeForce RTX 3070 Ti with 8192 MiB, driver 621.01, compute capability 8.6, read by `nvidia-smi --query-gpu=name,driver_version,memory.total,compute_cap` (exit 0). CPU runs used the staged `.work/cache/vendor/cpu` tree: `ptts 0.5.0`, model directory `model/`, weights `model/model.q8.gguf`, `--quant q8_0`. CUDA runs used `.work/cache/vendor/cuda`: `ptts 0.6.0`, model directory `model/`, weights `model/model.safetensors`, no quantization flag. Voice `NbpkqMVS3CJeq2j8` exists in both catalogs. Concurrency was the number of live `ptts` children: 1 and 4. Every child received the app's own argument shape ([PhononCommandLine.cs:19](../../src/StoneText.App/Phonon/PhononCommandLine.cs)) with `--threads 2`.

- Chapter and chunk set: chapter 1 of `tests/fixtures/epub/alice-tome1.epub`, document `OEBPS/Text/ch01.xhtml`, taken as the first XHTML document in the package's spine order (read from the OPF, not guessed from a file name). Its 11,319 scalars of plain text split at the app's 2,000-scalar limit by `Split` ([SynthesisChunk.cs:114](../../src/StoneText.App/Conversion/SynthesisChunk.cs): last sentence period before the limit, else last comma, else last space, else the hard limit, separator kept) into 7 chunks of 1835, 1892, 1873, 1932, 1685, 1337 and 765 characters. One list fed all four runs; `.work/scratch/bench98/chunks.json` holds the index, character count, first 40 characters and full text of every chunk.
- Child shape exactly as the app plans it for `phonon.concurrency = 4` ([config.json:5](../../src/StoneText.App/config.json)): width `max(1, min(4, physical cores − 1)) = 4` ([ChildLaunchPlan.cs:77](../../src/StoneText.App/ProcessControl/ChildLaunchPlan.cs)), one child per chunk ([PhononChild.cs:11](../../src/StoneText.App/Phonon/PhononChild.cs)), masks {12, 48, 192, 768} taken round-robin over the cores after core 0 ([ChildLaunchPlan.cs:54](../../src/StoneText.App/ProcessControl/ChildLaunchPlan.cs)), two threads per child, priority `BelowNormal`. Width 1 used mask 12 for every chunk.

### CPU, width 1 (one child at a time, mask 12, two threads)

| chunk | chars | wall s | RTF | audio s | chars/s |
|---:|---:|---:|---:|---:|---:|
| 0 | 1835 | 17.405 | 0.1767 | 97.76 | 105.43 |
| 1 | 1892 | 18.594 | 0.1749 | 105.52 | 101.75 |
| 2 | 1873 | 19.566 | 0.1733 | 112.16 | 95.73 |
| 3 | 1932 | 17.933 | 0.1764 | 100.88 | 107.74 |
| 4 | 1685 | 17.006 | 0.1778 | 94.96 | 99.09 |
| 5 | 1337 | 13.059 | 0.1749 | 73.84 | 102.38 |
| 6 | 765 | 6.847 | 0.1748 | 38.40 | 111.73 |

### CPU, width 4 (masks 12, 48, 192, 768)

| chunk | chars | wall s | RTF | audio s | chars/s |
|---:|---:|---:|---:|---:|---:|
| 0 | 1835 | 25.276 | 0.2573 | 97.76 | 72.60 |
| 1 | 1892 | 25.305 | 0.2229 | 105.52 | 74.77 |
| 2 | 1873 | 25.308 | 0.2197 | 112.16 | 74.01 |
| 3 | 1932 | 25.310 | 0.2257 | 100.88 | 76.33 |
| 4 | 1685 | 19.315 | 0.2018 | 94.96 | 87.24 |
| 5 | 1337 | 19.312 | 0.1966 | 73.84 | 69.23 |
| 6 | 765 | 19.299 | 0.2076 | 38.40 | 39.64 |

### CUDA, width 1 (one child at a time, mask 12, two threads)

| chunk | chars | wall s | RTF | audio s | chars/s |
|---:|---:|---:|---:|---:|---:|
| 0 | 1835 | 7.720 | 0.0743 | 97.68 | 237.70 |
| 1 | 1892 | 8.563 | 0.0741 | 103.60 | 220.96 |
| 2 | 1873 | 9.833 | 0.0743 | 112.00 | 190.48 |
| 3 | 1932 | 8.539 | 0.0736 | 100.72 | 226.26 |
| 4 | 1685 | 8.566 | 0.0765 | 94.72 | 196.71 |
| 5 | 1337 | 6.134 | 0.0743 | 73.84 | 217.96 |
| 6 | 765 | 3.685 | 0.0737 | 38.80 | 207.59 |

### CUDA, width 4 (masks 12, 48, 192, 768)

| chunk | chars | wall s | RTF | audio s | chars/s |
|---:|---:|---:|---:|---:|---:|
| 0 | 1835 | 32.309 | 0.3204 | 97.68 | 56.80 |
| 1 | 1892 | 34.762 | 0.3228 | 103.60 | 54.43 |
| 2 | 1873 | 37.228 | 0.3207 | 112.00 | 50.31 |
| 3 | 1932 | 37.227 | 0.3303 | 100.72 | 51.90 |
| 4 | 1685 | 19.619 | 0.2005 | 94.72 | 85.89 |
| 5 | 1337 | 17.176 | 0.2160 | 73.84 | 77.84 |
| 6 | 765 | 14.702 | 0.2532 | 38.80 | 52.03 |

- Aggregate: whole-run wall time covers first launch to last exit, and the rate is the run's summed WAV duration over that wall time. The two runtimes agree on the text closely enough for the comparison: 623.52 s of audio from the CPU variant and 621.36 s from the CUDA variant over the same seven chunks.

| configuration | run wall s | audio s | audio-s per wall-s | 20 h of audio (72,000 s) |
|---|---:|---:|---:|---:|
| CPU, width 1 | 110.47 | 623.52 | 5.644 | 12,757 s = 3.54 h |
| CPU, width 4 | 44.66 | 623.52 | 13.962 | 5,157 s = 1.43 h |
| CUDA, width 1 | 53.14 | 621.36 | 11.693 | 6,158 s = 1.71 h |
| CUDA, width 4 | 51.98 | 621.36 | 11.954 | 6,023 s = 1.67 h |

- Width buys CPU throughput and buys the GPU almost nothing: four CPU children are 2.47× one, while four CUDA children are 1.02× one, and each CUDA child's own RTF more than quadruples (0.074 → 0.320). The card serializes the children; the CPU does not.
- Peak VRAM, CUDA width 1: 343.2 MiB over the run's own children (never more than one alive), with device-wide `memory.used` reaching 1,629 MiB against a 1,286 MiB pre-run baseline. Peak VRAM, CUDA width 4: 1,276.8 MiB summed across the four concurrent children (311.2–343.2 MiB each), device-wide 2,562 MiB against the same 1,286 MiB baseline. Both figures are dedicated GPU memory of this run's `ptts` children only, from `Get-Counter '\GPU Process Memory(*)\Dedicated Usage'` filtered to their pids, 43 and 42 samples per run; `nvidia-smi` reports `used_memory` as `[N/A]` for every compute app on this WDDM host, and this run's child pids did appear in `--query-compute-apps`.
- Per-chunk non-generate time, launch to exit minus `ptts`'s own generate seconds, at width 1: 0.125–0.144 s CPU and 0.460–1.513 s CUDA. The CPU figure is the launch and file tail; the CUDA figure also contains this run's sampler latency, which is at most one sampling interval, so the smallest observed CUDA figure (0.46 s) is the closest reading of its context and model start. At width 4 the difference stops being startup at all: children queue behind siblings, and the last CPU chunk's 19.30 s wall contains 11.33 s in which `ptts` was not generating.
- Not decided here: this section measures the four configurations only. The child-shape decision this run settles — one pinned child per chunk rather than a resident worker — is recorded in [ADR 0013](../adr/0013-phonon-keeps-one-pinned-child-per-chunk.md), and the resident-shape question is settled there against these timings.
- Method: `.work/scratch/bench98/phonon-bench98.ps1` (scratch, not committed) builds the chunk list once and runs one configuration per invocation; each invocation was launched from a hidden console under a 660 s launcher deadline, and every `ptts` child ran through `Invoke-TreeProcess` with a 600 s hard deadline ([ProcessRunner.ps1](../../build/core/ProcessRunner.ps1)). Priority and affinity were applied immediately after start and read back into each chunk record. Wall seconds are a `Stopwatch` around start to exit; audio seconds come from each WAV's own RIFF header and equal `ptts`'s `generated <x>s` on every chunk; RTF, generated and first-chunk milliseconds are `ptts`'s own log line. Host facts, versions, weights, chunk lengths and concurrency are in every `results/{cpu1,cpu4,cuda1,cuda4}.json`.
- Limit: chapter 1 of one real fixture book, one voice, one language, one machine, one run per configuration. The chunk boundaries come from the split rule over the chapter's plain text, not from a frozen conversion snapshot, and a real conversion also breaks first at analysed dialogue and speaker boundaries, so a conversion's chunks are not these chunks. Priority and affinity are applied after start rather than through the app's suspended start with a read-back before the first instruction, and the masks are the plan's values applied by the benchmark, not read from a live plan. The CUDA wall times carry the memory sampler's cost: it runs in the same loop that waits for children and takes about 1.2 s per sample, so a CUDA chunk can be reported up to one interval late; against an earlier sampler-free pass of the same CUDA width-1 configuration (50.21 s wall, 12.375 audio-s per wall-s) the sampler added 2.93 s, about 0.42 s per chunk. The peak VRAM figures are sampled maxima at that same interval, not unsampled maxima. The CPU width-1 aggregate moved about 6% between passes on this desktop (6.01 and 5.64 audio-s per wall-s), so no repeatability claim is made. The two variants are also two releases — upstream `ptts 0.5.0` for CPU ([phonon-manifest.json:6](../../build/phonon-manifest.json)) and this repository's `ptts 0.6.0` CUDA build ([phonon-manifest.json:228](../../build/phonon-manifest.json)) — so the comparison spans versions as well as devices, and no pre-Ampere card ran this comparison; the Turing card above ran OmniVoice, a different provider.

## v4 shell re-recording (2026-11-02, development host)

Host: Windows 11 build 26100, the development host; not a clean-Windows observation. Five `build/smoke/Invoke-DesktopSmoke.ps1` runs, each started from a hidden console under its scenario's finite deadline, each exiting 0 with `Focus preserved: True` and `orphan-workers.pids: []`. Every sample is committed under `build/smoke/samples/`, and each is the run's own report document. The casts are the app's; every run reached its own verdicts.

| Command | Edge side | Command wall | Committed sample |
| --- | --- | ---: | --- |
| `build/smoke/Invoke-DesktopSmoke.ps1 -Scenario CastingManual` | fixture worker, `catalog-ok` mode | ≈546 s (app run inside the 540 s scenario deadline) | `CastingManual.json` |
| `build/smoke/Invoke-DesktopSmoke.ps1 -Scenario CastingAutomatic` | fixture worker | ≈371 s | `CastingAutomatic.json` |
| `build/smoke/Invoke-DesktopSmoke.ps1 -Scenario MixedProviders` | fixture worker, `mixed` / `synthesize-mp3` | ≈198 s | `MixedProviders.json` |
| `build/smoke/Invoke-DesktopSmoke.ps1 -Scenario ConversionRecovery` | fixture worker, `mixed` / `synthesize-mp3` | ≈205 s | `ConversionRecovery.json` |
| `build/smoke/Invoke-DesktopSmoke.ps1 -Scenario EdgePreview` | **live Edge service**, no fixture worker | ≈544 s (600 s deadline) | `EdgePreview.json` |

- CastingManual: real offline BookNLP analysis of `alice-tome1.epub` (`HF_HUB_OFFLINE=1`), the deterministic Edge worker staged over `workers/edge/worker.py` in `catalog-ok` mode. Steps the record carries: the rail with all four screens and their status lines; one dropped EPUB delivered and imported; a second drop refused during the analysis with `Import refused: an analysis is running; wait for it to finish or cancel it.` and nothing changed; the replace bar staged by the Import button, dismissed, restaged by the drop, and accepted; warm-up observed at `Preparing previews: 0 of 38.`; three Randomize presses (the first two over `Randomize will fill 3 roles.` and a genuinely different cast, the third after a manual narrator kept that choice as `yours` and moved the four other roles); preview miss (Preparing, then Stop), explicit stop, and a hit with no Preparing; keyboard arrows, Space, and Enter; role and picker accessible names. Limit: the warm-up pass is observed while it runs, not completed.
- CastingAutomatic: one Randomize press filled 6 roles with the fallback rows joined under provider policy, the count line falling from `Randomize will fill 6 roles.` to `4`; blocked roles named with remedies (`Marcus: No unused voice for Marcus: ... Remedies: Broaden the accent filter. Change the casting preference. Change a manual voice reservation.`); a manual takeover that kept the user's voice; a second press as a new round that recast the auto roles; and a repeat press that reproduced the same cast with stable counts. Limit: the Edge catalog was the fixture's, so the cast proves the planner and the surface, not the service.
- MixedProviders: real offline analysis, the fixture Edge worker, and the pinned Phonon runtime. 23 committed chunks — 17 Edge `mp3` at the fixture's 1.512 s and 6 Phonon `wav` at 2.32–2.80 s — exported as `000100.opus` and `000200.opus`, both probing container `ogg`, codec `opus`, mono, 48 kHz. The provider mix, part sums, and child priorities are the v2 section's figures and unchanged; this slice's sample is the re-recorded one.
- ConversionRecovery: the conversion was hard-killed with 3 of 23 chunks committed; relaunch opened Conversion with the offer naming the book and both Resume and Discard, the rail locked with its reason; resume reached 23 of 23 and settled at `Cleanup pending` because the scenario-held file blocked the one deletion site; discard then removed only that working tree. The straggler reclaim settled at 0.05 s with no pid remaining, and the abandoned work tree was gone at the end. Limit: the timing, the damaged-chunk set (`chunk-000000`, `chunk-000001` damaged, `chunk-000002` intact), and the work-tree facts are that one run's.
- EdgePreview: the live Edge TTS service through the bundled `runtime/edge` worker, no fixture. The startup read plus one Refresh press realized 55 US/UK rows with `sourceRevision edge-tts 7.3.1`; the warm-up line read `Preparing previews: 0 of 355.` and, after that refresh, `8 of 355`; a real drop and Replace ran; a first preview of `zh-HK-WanLungNeural` missed (Preparing, then Stop) and a second click replayed the committed entry with no Preparing; keyboard Down moved to `zh-CN-YunjianNeural`, Space played then stopped it, Enter assigned it; the picker row carried `held by Marcus`. The sample's record declares `-Sample 'EdgePreview.json'` with `-Mutation @{ Step = 'live-catalog'; Field = 'uiRowCount'; ... }`. Limit: this capture is once-and-done and is loaded, never rerun in routine loops; the four fixture runs below do not exercise live Edge synthesis.

Limits for all five:

- A drop is delivered as Windows' classic `WM_DROPFILES` message to the window on the ghost desktop: no cursor and no activation exist there, so the OLE drop target cannot be reached across processes. The handler calls the same `DropAsync` gate the OLE `OnWindowDrop` path uses; the record names that mechanism.
- The casting runs carry no screenshots of state: a ghost-desktop `PrintWindow` frame is blank, so the UIA reads and the report JSON are the evidence.
- Warm-up is observed while it runs, never completed, in the four fixture runs; the live run observed `0 of 355` and `8 of 355`, not a finished cache.
- The four fixture runs record their Edge side as a staged worker (`catalog-staging`, `liveServiceExercised: false` / `network.exercised: false`); their analysis is real offline BookNLP, not a network-free kernel.
- Audio plays on the default render device. The live service's audio content beyond the playback and format probes is not asserted.
- Every run has a finite scenario deadline, and no run left an orphan worker or stole focus; that is a property of these five runs, not of an unbounded command.

### Theme toggle recording (4.1.0, 2026-11-02, development host)

Host: Windows 11 build 26100, the development host; not a clean-Windows observation. One `build/smoke/Invoke-DesktopSmoke.ps1 -Scenario ThemeToggle` run on the published 4.1.0 bundle, started from a hidden console under the scenario's 90 s deadline; it exited 0 with `Focus preserved: True` in about 17 s, and its report is the committed `build/smoke/samples/ThemeToggle.json`. Two launches shared one empty data root with no `window.json`.

- The first launch's rail toggle read `Switch to light mode`; the worker invoked it and read `Switch to dark mode`.
- The graceful close exited 0 and left `"themeMode": "light"` in `<DATA>/window.json`.
- The second launch on the same data root read `Switch to dark mode` at startup, proving the saved Light mode was applied, then exited 0.
- The record declares `-Sample 'ThemeToggle.json'` with `-Mutation @{ Step = 'second-toggle'; Field = 'name'; ... }`, so the verdict fails on the second launch's toggle name when the sample is corrupted.
- Limit: no recorded run reads theme pixels, so this proves the declared mode, the toggle name, and the saved state, not the colour. The book-lock clause of U1 is seam-owned by `The_theme_toggle_stays_available_under_a_book_lock` ([ShellScreenTests.cs](../../tests/StoneText.App.Tests/ViewModels/ShellScreenTests.cs)). The Windows theme and Windows high contrast were not varied on this host, so both remain declared by ADR-0023 rather than observed.

## Never observed

Never publishable as proven: the pinned Python patch at runtime; clean-Windows execution of any kind; big-model RAM and time at whole-book scale; clean-Windows WPF playback; strict-checkpoint big-model loading; a Phonon voice preview through the desktop player; cast persistence across restart ([#9][recovery]); and every row of [acceptance.md](acceptance.md) as a whole scenario. The v4 rows U1 to U9 are no longer on this list: the re-recordings above (the five v4 runs and the ThemeToggle run) observe them, each cited to its sample and, where no sample can see the rule, to the named seam test. Two clauses stay open there: no recorded run reads theme pixels (the samples' screenshots are blank), and no run or test exercises a bundle replacement against the preview cache. Live Edge synthesis is now observed once, through the live EdgePreview run's casting screen, and that single capture is loaded rather than rerun; the four fixture runs still prove the workflow, never the service.

[recovery]: https://github.com/vadash/StoneText/issues/9#issuecomment-6323867066
[gpu-benchmark]: https://github.com/vadash/StoneText/issues/98
