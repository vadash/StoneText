# Online eval

Manual harness for the live online-analysis pipeline. It never runs in CI and contains no
credentials.

## Capture

`capture` reads `tests/fixtures/online-chapters/manifest.json`, runs every manifest run through
`OnlineAnalysisRunner`, and writes one baseline-shaped JSON per run plus `index.json`.

```powershell
dotnet run --project tools/online-eval -c Debug -- capture `
  --out tools/online-eval/baselines/candidate `
  --env-dir <directory-with-.env> `
  --concurrency 4
```

The entry file is `.env` (JSONL, one OpenAI-compatible entry per line) in the directory named by
`--env-dir`, which defaults to the current directory. Never commit the file: it contains API keys.

## Score

`score` compares a pre-change baseline capture with a candidate capture against the
hand-adjudicated truth markers, then calls `AttributionScorer.Score` unchanged.

```powershell
dotnet run --project tools/online-eval -c Debug -- score `
  --baseline tools/online-eval/baselines/pre-change `
  --candidate tools/online-eval/baselines/candidate `
  --truth tools/online-eval/truth/markers.json `
  --report tools/online-eval/report.json
```

The report prints a full Markdown scorecard: per-run and overall Fixed/Regressed/cap, stats for
every candidate run (including runs without truth markers), every marker with expected, baseline,
candidate, and outcome, and the gate/ranking breakdown. Redirect it to keep the record:

```powershell
dotnet run --project tools/online-eval -c Debug -- score `
  --baseline tools/online-eval/baselines/pre-change `
  --candidate tools/online-eval/runs/attempt-N `
  --truth tools/online-eval/truth/markers.json `
  > tools/online-eval/reports/attempt-N.scorecard.md
```

`PassesCap` is the acceptance gate. The ranking score is a comparison scalar only; a failed gate
means not shippable. The records for attempts 1-3 are in
`tools/online-eval/reports/scorecard-matrix.md`.

## Rating

The scorecard weights marker accuracy 40, the gate 20, speaker safety 15, regression control 15,
and failed blocks 10. Each component is printed with its exact numerator and denominator. The gate
stays binary and is the acceptance result.

A marker offset resolves to the character whose span covers it (`U` for an unknown span). When
only the run's keyed spans cover it, the pre-change baseline reports `ABSENT` and the candidate
reports `N`; otherwise the marker is `UNKEYED`. `N` is a keyed sentence with no character and no
unknown span, and the candidate count is reported per run.

Markers live in `tools/online-eval/truth/markers.json`. Each marker substring must occur exactly
once in its fixture; `score` fails loudly otherwise.
