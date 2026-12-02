# Attempt 3 — Stage 2 contracts only (kept)

- Date: 2026-12-02
- Capture: `tools/online-eval/runs/attempt-3/`
- Report: `tools/online-eval/reports/attempt-3.json`
- Duration: 244 s
- Prompt set: Stage 1 unchanged from attempt 1. Stage 2 no longer receives a phantom `reasoning` field, uses English enum language rules, and uses condition-first decisions with the volatile filters next to the schema.

## Attribution score

| Run | Fixed | Regressed | Baseline errors | Fixed / 100 | Regressed / 100 | Passes cap |
| --- | ---: | ---: | ---: | ---: | ---: | :---: |
| sky-pride-14 | 1 | 0 | 1 | 100 | 0 | yes |
| metaworld-1 | 1 | 0 | 2 | 50 | 0 | yes |
| villain-12 | 0 | 0 | 0 | 0 | 0 | yes |
| princess-void-4-26 | 0 | 0 | 0 | 0 | 0 | yes |
| princess-void-4-37 | 0 | 0 | 0 | 0 | 0 | yes |
| sky-pride-22-23 | 0 | 0 | 0 | 0 | 0 | yes |
| hundred-reigns-252 | 0 | 1 | 0 | 0 | 0 | no |
| wave-1-12 | 0 | 0 | 1 | 0 | 0 | yes |
| **Overall** | 2 | 1 | 4 | 50 | 25 | **no** |

## Marker result

Fixed: `sky-pride-14` N, `metaworld-1` N.

| Run | Expected | Baseline | Candidate |
| --- | --- | --- | --- |
| metaworld-1 | Doctor Mills | Nurse Bessey | Nurse Bessey |
| hundred-reigns-252 | Jym | Jym | Coil |
| wave-1-12 | N | John Rue | John Rue |

Zero failed blocks. No expected speaker became N, U, or UNK. `metaworld-1` recovered to 0 unknown spans.

## Rating: 60 / 100

Rubric (same as attempt 1):

- marker accuracy: 40 × correct / 26
- gate: 20 if `PassesCap`, else 0
- N safety: 15 if no expected speaker became N, U, or UNK
- regression control: 15 if regressed = 0
- failed blocks: 10 if failed = 0

Attempt 3: `40 × 23/26 + 0 + 15 + 0 + 10 = 60.4 -> 60`.

Verdict: keep the Stage 2 contract fixes. The +1 over attempt 1 is one marker and inside one-run variance. The stable Jym → Coil regression and the ch 9 N miss remain. The gate still fails.
