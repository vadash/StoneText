# Attempt 1 — pre-tightening online eval

- Date: 2026-12-02
- Capture: `dotnet run --project tools/online-eval -- capture --out tools/online-eval/runs/attempt-1`
- Score: `dotnet run --project tools/online-eval -- score --baseline tools/online-eval/baselines/pre-change --candidate tools/online-eval/runs/attempt-1 --truth tools/online-eval/truth/markers.json --report tools/online-eval/reports/attempt-1.json`
- Runs: `tools/online-eval/runs/attempt-1/`
- Report: `tools/online-eval/reports/attempt-1.json`
- Duration: 248 s
- Models: repo-root `.env`, round robin

## Attribution score

| Run | Fixed | Regressed | Baseline errors | Fixed / 100 | Regressed / 100 | Passes cap |
| --- | ---: | ---: | ---: | ---: | ---: | :---: |
| sky-pride-14 | 0 | 0 | 1 | 0 | 0 | yes |
| metaworld-1 | 1 | 0 | 2 | 50 | 0 | yes |
| villain-12 | 0 | 0 | 0 | 0 | 0 | yes |
| princess-void-4-26 | 0 | 0 | 0 | 0 | 0 | yes |
| princess-void-4-37 | 0 | 0 | 0 | 0 | 0 | yes |
| sky-pride-22-23 | 0 | 0 | 0 | 0 | 0 | yes |
| hundred-reigns-252 | 0 | 1 | 0 | 0 | 0 | no |
| wave-1-12 | 0 | 0 | 1 | 0 | 0 | yes |
| **Overall** | 1 | 1 | 4 | 25 | 25 | **no** |

## Run stats

| Run | Characters | Unknown | Failed | Keyed | N |
| --- | ---: | ---: | ---: | ---: | ---: |
| sky-pride-14 | 2 | 0 | 0 | 20 | 0 |
| metaworld-1 | 4 | 0 | 0 | 80 | 2 |
| villain-12 | 3 | 0 | 0 | 28 | 0 |
| princess-void-4-26 | 6 | 4 | 0 | 132 | 0 |
| princess-void-4-37 | 3 | 1 | 0 | 99 | 0 |
| sky-pride-22-23 | 3 | 0 | 0 | 67 | 7 |
| hundred-reigns-252 | 5 | 7 | 0 | 108 | 0 |
| wave-1-12 | 12 | 5 | 0 | 147 | 1 |

Stats-only runs with no truth markers: `gate-traveler-14` (3 characters, 0 unknown, 0 failed), `gate-traveler-interlude-1` (2, 1, 0), `metaworld-17-19` (9, 6, 0).

## Marker misses

| Run | Expected | Baseline | Candidate |
| --- | --- | --- | --- |
| sky-pride-14 | N | Tian | Tian |
| metaworld-1 | Doctor Mills | Nurse Bessey | Nurse Bessey |
| hundred-reigns-252 | Jym | Jym | Coil |
| wave-1-12 | N | John Rue | John Rue |

The one fix: Metaworld `“St Marten’s…”` changed from Lana Zacanissian to N. No expected speaker became N, U, or UNK. Zero failed blocks.

## Rating: 59 / 100

Rubric, fixed before attempt 2:

- marker accuracy: 40 × correct / 26
- gate: 20 if `PassesCap`, else 0
- N safety: 15 if no expected speaker became N, U, or UNK
- regression control: 15 if regressed = 0
- failed blocks: 10 if failed = 0

Attempt 1: `40 × 22/26 + 0 + 15 + 0 + 10 = 58.8 -> 59`.

The rating is the comparison scalar. `PassesCap` remains the acceptance gate.
