# Attempt 2 — broad prompt tightening (rejected)

- Date: 2026-12-02
- Capture: `tools/online-eval/runs/attempt-2/`
- Report: `tools/online-eval/reports/attempt-2.json`
- Duration: 368 s
- Prompt set: Stage 1 role trimmed to a pointer, hard example given a reasoning trace, reasoning limit 15 words; Stage 2 phantom `reasoning` removed, English enum language rule, condition-first decisions.

## Attribution score

| Run | Fixed | Regressed | Baseline errors | Fixed / 100 | Regressed / 100 | Passes cap |
| --- | ---: | ---: | ---: | ---: | ---: | :---: |
| sky-pride-14 | 1 | 0 | 1 | 100 | 0 | yes |
| metaworld-1 | 1 | 1 | 2 | 50 | 50 | no |
| villain-12 | 0 | 0 | 0 | 0 | 0 | yes |
| princess-void-4-26 | 0 | 0 | 0 | 0 | 0 | yes |
| princess-void-4-37 | 0 | 1 | 0 | 0 | 0 | no |
| sky-pride-22-23 | 0 | 0 | 0 | 0 | 0 | yes |
| hundred-reigns-252 | 0 | 1 | 0 | 0 | 0 | no |
| wave-1-12 | 0 | 0 | 1 | 0 | 0 | yes |
| **Overall** | 2 | 3 | 4 | 50 | 75 | **no** |

## Marker result

Fixed: `sky-pride-14` N, `metaworld-1` N.

| Run | Expected | Baseline | Candidate |
| --- | --- | --- | --- |
| metaworld-1 | Lana Zacanissian | Lana Zacanissian | U |
| metaworld-1 | Doctor Mills | Nurse Bessey | Nurse Bessey |
| princess-void-4-37 | Brother Tymar of Indrik | Brother Tymar of Indrik | U |
| hundred-reigns-252 | Jym | Jym | Coil |
| wave-1-12 | N | John Rue | John Rue |

`metaworld-1` produced 41 unknown spans and one failed block. Two expected speakers became U. This is a real recall loss, not a marker-only swap.

## Rating: 32 / 100

Rubric (same as attempt 1):

- marker accuracy: 40 × correct / 26
- gate: 20 if `PassesCap`, else 0
- N safety: 15 if no expected speaker became N, U, or UNK
- regression control: 15 if regressed = 0
- failed blocks: 10 if failed = 0

Attempt 2: `40 × 21/26 + 0 + 0 + 0 + 0 = 32.3 -> 32`.

Verdict: reject this prompt set. The Stage 1 trim and longer reasoning cost more than they gained.
