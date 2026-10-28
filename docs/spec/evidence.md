# Evidence

What has actually been observed, and what each observation does **not** cover. One entry per area, newest last. A number here is a measurement from a named run, never a specification; the requirements are in [acceptance.md](acceptance.md) and the product in [v1.md](v1.md).

Rule for this file: state the measurement, the run it came from, and its limit. Narrative of how a bug was found belongs in the commit that fixed it.

## Build and bundle (2026-10-26, development host)

Host: Windows 11 IoT Enterprise LTSC, build 26100, 17,098,334,208 bytes RAM, non-admin. Not a clean-Windows observation.

- Release: `.work/scratch/release/StoneText-win-x64`, published under pinned SDK 10.0.303 and runtime 10.0.13, self-contained `win-x64`.
- Totals from `bundle-manifest.json`: 23,002 files, 3,958,626,086 bytes recorded. A recursive walk counts 23,003 files / 3,958,730,608 bytes including the manifest itself. Areas: runtime 22,555 files / 1,888,726,695 B, models 38 / 1,922,747,445 B, app 402 / 147,107,735 B, workers 7 / 44,211 B. Three independent publishes agreed.
- Publish wall time 167–203 s; `build/Invoke-WorkerBundle.ps1` alone ~90 s and re-derives 125 pins.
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

## Never observed

Never publishable as proven: the pinned Python patch at runtime; clean-Windows execution of any kind; big-model RAM and time at whole-book scale; clean-Windows WPF playback; strict-checkpoint big-model loading; live Edge synthesis through the casting screen; cast persistence across restart ([#9][recovery]); and every row of [acceptance.md](acceptance.md) as a whole scenario.

[recovery]: https://github.com/vadash/StoneText/issues/9#issuecomment-6323867066
