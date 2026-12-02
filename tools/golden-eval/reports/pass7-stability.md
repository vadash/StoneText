# Pass 7 final evaluation — universal Stage 1 prompt

Three fresh captures after Pass 6 (`c02b84a`). Pass 7 is the universal final pass:

- Removes every benchmark-specific name and fixture phrase from `StageOnePrompt`
  (`Guar Shum`, `Grandpa`, `Senior`, `Senior Brother`, `Paramedic`, `Lawyer`, `Mara`,
  `Mara's father`, `Mara's mother`, `Dr. Rue`).
- Reduces `Role` from ~1,950 to ~880 characters, keeping the goal and five method steps.
- Splits `Rules` into four sections of 2-6 short, single-rule bullets.
- Drops the duplicated `SchemaText` prose; only the block-local id note remains.
- Keeps `GetExamples()` byte-for-byte unchanged.

The two universal principles survive: elect the **primary personal name** used in speech
tags and narration, and capitalize a **standalone** role noun while preserving source
casing on descriptive or possessive phrases.

## Method

- Captures: `.work/scratch/golden-eval/pass7-1..3`, written by
  `dotnet run --project tools/golden-eval/capture -c Debug -- capture --concurrency 4`.
- Same `.env`, same 19-entry round-robin, model `nvidia/nemotron-3-ultra-550b-a55b`,
  temperature 0, thinking off, `response_format: json_object`.
- Scores: `tools/golden-eval/score.py` against the same 902 golden labels.
- All three runs have 100% label coverage and **zero failed blocks**.

## Overall

| Capture | Exact | Speaker | N | U | Coverage | Failed blocks | Sum run time |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| baseline mean | 78.27% | 87.62% | 15.07% | 0.00% | 100% | 0 | 157.7 s |
| Pass 2+3 mean | 80.16% | 89.27% | 18.55% | 0.00% | 100% | 1 | 199.3 s |
| Pass 4 mean | 80.01% | 86.69% | 35.07% | 0.00% | 100% | 0 | 167.2 s |
| Pass 5 mean | 77.64% | 83.59% | 37.68% | 0.00% | 100% | 1 | 196.1 s |
| Pass 6 mean | 81.34% | 88.81% | 31.02% | 0.00% | 100% | 3 | 151.0 s |
| pass7-1 | 83.81% | 88.30% | 53.91% | 0.00% | 100% | 0 | 141.3 s |
| pass7-2 | 83.59% | 88.04% | 53.91% | 0.00% | 100% | 0 | 116.4 s |
| pass7-3 | 84.37% | 88.17% | 59.13% | 0.00% | 100% | 0 | 161.5 s |
| **Pass 7 mean** | **83.92% ± 0.33** | **88.17% ± 0.10** | **55.65% ± 2.46** | 0.00% | 100% | **0** | 139.7 s |

| Experiment | Exact | Speaker | N |
| --- | ---: | ---: | ---: |
| baseline | 78.27% ± 0.94 | 87.62% ± 1.08 | 15.07% ± 1.79 |
| Pass 2+3 | 80.16% ± 0.82 | 89.27% ± 0.32 | 18.55% ± 5.24 |
| Pass 4 | 80.01% ± 1.62 | 86.69% ± 1.84 | 35.07% ± 1.79 |
| Pass 5 | 77.64% ± 1.30 | 83.59% ± 0.36 | 37.68% ± 8.82 |
| Pass 6 | 81.34% ± 1.83 | 88.81% ± 1.37 | 31.02% ± 5.42 |
| **Pass 7** | **83.92% ± 0.33** | **88.17% ± 0.10** | **55.65% ± 2.46** |
| delta vs baseline | **+5.65** | **+0.55** | **+40.58** |
| delta vs Pass 2+3 | **+3.76** | -1.10 | **+37.10** |
| delta vs Pass 6 | **+2.58** | -0.64 | **+24.63** |

Line counts over the three runs:

| Metric | Baseline | Pass 2+3 | Pass 4 | Pass 5 | Pass 6 | Pass 7 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| exact correct | 2118 / 2706 | 2169 / 2706 | 2165 / 2706 | 2101 / 2706 | 2201 / 2706 | **2271 / 2706** |
| speaker correct | 2066 / 2358 | 2105 / 2358 | 2044 / 2358 | 1971 / 2358 | 2094 / 2358 | **2079 / 2358** |
| N correct | 52 / 345 | 64 / 345 | 121 / 345 | 130 / 345 | 107 / 345 | **192 / 345** |

## Per-chapter exact accuracy

| Chapter | Pass 6 | Pass 7 | Delta | Pass 7 range |
| --- | ---: | ---: | ---: | ---: |
| gate-traveler-14 | 68.57% | 91.43% | +22.86 | 0.00 |
| gate-traveler-interlude-1 | 98.04% | 98.04% | 0.00 | 5.88 |
| hundred-reigns-252 | 90.12% | 89.20% | -0.93 | 0.93 |
| metaworld-1 | 87.50% | 85.00% | -2.50 | 3.75 |
| metaworld-17-19 | 73.77% | 75.54% | +1.78 | 4.14 |
| princess-void-4-26 | 90.91% | 91.92% | +1.01 | 3.79 |
| princess-void-4-37 | 88.55% | 89.23% | +0.67 | 1.01 |
| sky-pride-14 | 100.00% | 96.67% | -3.33 | 10.00 |
| sky-pride-22-23 | 94.53% | 88.56% | -5.97 | 7.46 |
| villain-12 | 100.00% | 100.00% | 0.00 | 0.00 |
| wave-1-12 | 55.78% | 68.03% | +12.24 | 5.44 |

Speaker and N by chapter:

| Chapter | Speaker | N |
| --- | ---: | ---: |
| gate-traveler-14 | 90.32% | 12 / 12 |
| gate-traveler-interlude-1 | 98.04% | 0 / 0 |
| hundred-reigns-252 | 90.03% | 0 / 3 |
| metaworld-1 | 85.14% | 15 / 18 |
| metaworld-17-19 | 80.28% | 94 / 147 |
| princess-void-4-26 | 91.92% | 0 / 0 |
| princess-void-4-37 | 89.23% | 0 / 0 |
| sky-pride-14 | 96.08% | 9 / 9 |
| sky-pride-22-23 | 94.35% | 11 / 24 |
| villain-12 | 100.00% | 0 / 0 |
| wave-1-12 | 81.37% | 51 / 132 |

## The two Pass 6 failures are resolved

- **`wave-1-12` block 11 passes in all three runs.** Unknown spans drop from 16 to
  6 / 5 / 4; failed blocks drop from 3 to 0. Wave exact rises from 55.78% to 68.03%,
  and wave N from 4 / 132 to 51 / 132. The deterministic failure was prompt bloat and
  duplication, not block content.
- **`gate-traveler-14` is stable at 91.43% and `Dr. John Rue` in all three runs.** The
  `Dr. Rue` short-form election is gone; the universal primary-name rule holds.

## N

| N outcome | Baseline | Pass 4 | Pass 5 | Pass 6 | Pass 7 |
| --- | ---: | ---: | ---: | ---: | ---: |
| correct | 52 | 121 | 130 | 107 | **192** |
| N -> John Rue | 127 | 82 | 94 | 120 | 66 |
| N -> Eppie | 93 | 83 | 79 | 75 | 41 |
| N -> U | 27 | 14 | 15 | 14 | 21 |
| N -> Guar Shum | 0 | 12 | 12 | 8 | 9 |
| N -> Tian | 10 | 6 | 6 | 6 | 6 |
| N -> System | 9 | 3 | 6 | 6 | 7 |
| other | 27 | 24 | 3 | 9 | 3 |

N is 55.65%, up 24.63 points from Pass 6 and 40.58 from baseline. `N -> John Rue` and
`N -> Eppie` are the lowest they have been, so the two dominant confusions are largely
resolved. `N -> U` rises to 21; the remaining misses are mostly ambiguous narrator-coded
lines, not name elections.

## Residual speaker errors

Speaker is 88.17%, 0.64 below Pass 6 and 1.10 below Pass 2+3. The largest single
confusion is `System -> N` (22 lines): system notices that are still read as narrator
text. Other visible errors are name-cluster splits (`Simone Goode -> Simone` 15,
`Grant Hyde -> Sykora` 14, `Sykora -> Grant Hyde` 12, `Sophie -> full name` 11) and one
new one-span `Grandpa Jun` speaker in two `sky-pride-22-23` runs.

`sky-pride-22-23` is the one chapter regression (88.56% vs 94.53%). The universal rules
do not contain a `Grandpa`-specific line, so the extra one-span speaker is the price of
removing the benchmark patch. It costs about 4 exact lines per run and is the only
remaining book-specific noise.

## Stability and decision

| Metric | Pass 6 range | Pass 7 range | Pass 7 standard deviation |
| --- | ---: | ---: | ---: |
| exact | 4.43 | 0.78 | 0.33 |
| speaker | 3.18 | 0.25 | 0.10 |
| N | 13.04 | 5.22 | 2.46 |

Pass 7 is the tightest and best run overall:

- **Exact 83.92%**, best by 2.58 points over Pass 6 and 3.76 over Pass 2+3.
- **N 55.65%**, best by 24.63 points over Pass 6.
- **Zero failed blocks** in all three runs.
- **Speaker 88.17%**, within 1.1 points of the best speaker result, with the remaining
  gap concentrated in `System -> N` and name-cluster splits rather than failed blocks.

This is the final candidate. The exact and N targets are exceeded, the deterministic
block-11 failure is gone, and the remaining speaker loss is small and non-blocking.
A future pass could separate `system notice` from over-broad `italicized narrative
emphasis -> N`, but that is a new experiment, not a blocker for this prompt.

## Artifacts

Temporary only, under `.work/scratch/golden-eval/`:

- Captures: `pass7-1..3`
- Capture logs: `pass7-1..3.capture.log`
- Full scores and per-label detail: `pass7-1..3.{json,md}`

This report: `tools/golden-eval/reports/pass7-stability.md`.
