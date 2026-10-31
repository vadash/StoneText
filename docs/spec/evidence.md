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
- Limit: this proves a real synthesis executed on this 8.6 Ampere card and that the frozen plan selected cuda with the CUDA folder's own children. It is not a benchmark: no CPU-versus-GPU timing was taken, and the decision that needs one stays unmeasured ([#98][gpu-benchmark]). It is not a whole-book envelope: the committed book is a synthetic 123-word, two-chapter fixture yielding 23 short chunks. It does not cover a pre-Ampere or a second Ampere card, so the 8.9 path stays expected, not measured. An earlier run of the same command failed while finalizing with `Access to the path is denied.` before either metadata copy existed; the rerun recorded here exited 0, so that failure's cause is unmeasured and no repeatability claim is made.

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
- Limit: this is not a benchmark — one synthetic chunk at one instruct string on one 8 GiB Ampere card, with no whole-book envelope, no CPU comparison, and load/generate times that are single warm-disk/OS-cache runs. It does not prove the 2060 SUPER named in the ticket, only an 8 GiB Ampere card on the same driver.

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
- Limit: one synthetic two-chapter fixture book and one synthetic 313-character check chunk on one 8 GiB Ampere card. Not a benchmark and not a whole-book envelope. The 2060 SUPER named by the ticket stays unexercised, and the 22 sampled chunk rows are a sampling result, not a launch count.

## Never observed

Never publishable as proven: the pinned Python patch at runtime; clean-Windows execution of any kind; big-model RAM and time at whole-book scale; clean-Windows WPF playback; strict-checkpoint big-model loading; live Edge synthesis through the casting screen; a Phonon voice preview through the desktop player; cast persistence across restart ([#9][recovery]); and every row of [acceptance.md](acceptance.md) as a whole scenario.

[recovery]: https://github.com/vadash/StoneText/issues/9#issuecomment-6323867066
[gpu-benchmark]: https://github.com/vadash/StoneText/issues/98
