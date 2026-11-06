# Voice clips match the golden clip's loudness with bundled loudnorm, no EQ stage

Kindle professional chapters carry one studio chain, so slice-to-slice variance is delivery, not mic or room. The helper therefore normalizes gain only: one measure scan of the golden clip freezes loudness, and each kept 5–9 s reference clip gets an in-graph two-pass `loudnorm` to those values plus `highpass=80, lowpass=10000, aresample=24000, aformat=mono`. The scan reads `loudnorm`'s JSON summary, which FFmpeg logs at INFO, so the scan never runs at `-v error`; a scan that still yields no finite values logs an error and the pool is encoded without `loudnorm` rather than failing the save. Golden targets are clamped into `loudnorm`'s own ranges. No EQ match, de-reverb, or denoise runs, and the `ffmpeg-normalize` wrapper package is refused: it shells the same two `loudnorm` passes while adding a Python env and PATH-ffmpeg dependency the pinned offline bundle avoids. Mixing chapters or mics breaks the promise (gain pumps, room steps at joints), so one voice ships from one chapter.

## Considered Options

- `ffmpeg-normalize` package plus EQ match and de-reverb: rejected, it duplicates bundled filters, adds an unpinned dependency, and flattens the delivery variance the random pool wants.
- Bundled `loudnorm` match-to-golden in-graph: picked, zero new binaries, consistent level at picks-only CPU.

## Consequences

- `Assert-FfmpegToolsRun` gains a `-filters` assertion that `loudnorm` and `ebur128` exist in the pinned essentials build, closing the docs-only proof gap.
- No LUFS target constant is hardcoded: golden's measured values are the target, frozen per voice.
