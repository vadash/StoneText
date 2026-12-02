# Golden eval stability — three fresh captures

The scorer and the 902 golden labels are deterministic. The online pipeline is not.

Reference: `attempt-3` capture. Fresh runs: `run-1`, `run-2`, `run-3`, each captured with the
new `tools/golden-eval/capture` and scored against the same golden labels.

## Overall

| Run | Exact | Speaker | N | U | Coverage | Failed blocks |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| attempt-3 (reference) | 84.15% | 93.00% | 24.35% | 0.00% | 100% | 0 |
| run-1 | 78.94% | 88.68% | 13.04% | 0.00% | 100% | 0 |
| run-2 | 78.94% | 88.04% | 17.39% | 0.00% | 100% | 0 |
| run-3 | 76.94% | 86.13% | 14.78% | 0.00% | 100% | 0 |

Fresh trio: exact **78.27% ± 0.94** (range 2.00), speaker **87.62% ± 1.08** (range 2.55),
N **15.07% ± 2.18** (range 4.35). Coverage and failed blocks are stable.

`attempt-3` is outside the fresh trio: +5.9 points exact, +5.4 speaker, +9.3 N. Do not use it
as the baseline; the current baseline is ~78.3% exact.

## Per-run exact accuracy

| Run | run-1 | run-2 | run-3 | Range |
| --- | ---: | ---: | ---: | ---: |
| gate-traveler-14 | 22.86% | 22.86% | 22.86% | 0.00 |
| gate-traveler-interlude-1 | 94.12% | 94.12% | 88.24% | 5.88 |
| hundred-reigns-252 | 95.37% | 89.81% | 87.96% | 7.41 |
| metaworld-1 | 88.75% | 90.00% | 88.75% | 1.25 |
| metaworld-17-19 | 64.50% | 67.46% | 66.27% | 2.96 |
| princess-void-4-26 | 90.91% | 90.15% | 88.64% | 2.27 |
| princess-void-4-37 | 88.89% | 88.89% | 87.88% | 1.01 |
| sky-pride-14 | 100.00% | 90.00% | 90.00% | 10.00 |
| sky-pride-22-23 | 88.06% | 95.52% | 88.06% | 7.46 |
| villain-12 | 100.00% | 100.00% | 100.00% | 0.00 |
| wave-1-12 | 61.22% | 59.86% | 57.14% | 4.08 |

Aggregate exact accuracy is stable to ~1 point. Per-run accuracy is not: single chapters move
up to 10 points. `gate-traveler-14` is stably terrible at 22.86% in all three fresh runs.
`wave-1-12` and `metaworld-17-19` stay low; `villain-12` and `sky-pride-14` stay high.

## N is the stable failure

Fresh N accuracy: 13.04%, 17.39%, 14.78%. Speaker accuracy is 86-89%. The pipeline identifies
the right speaker when it decides a line is speech, but it almost never recognizes
non-utterance N lines. Of the 44 N lines in `wave-1-12`, 43, 43, and 41 resolve to John Rue
across the three fresh runs.
