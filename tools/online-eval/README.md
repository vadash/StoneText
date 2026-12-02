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

The report prints a Markdown table (per-run and overall Fixed, Regressed, and cap verdict, run
counts, and every marker) and optionally writes the same data as JSON.

A marker offset resolves to the character whose span covers it (`U` for an unknown span). When
only the run's keyed spans cover it, the pre-change baseline reports `ABSENT` and the candidate
reports `N`; otherwise the marker is `UNKEYED`. `N` is a keyed sentence with no character and no
unknown span, and the candidate count is reported per run.

Markers live in `tools/online-eval/truth/markers.json`. Each marker substring must occur exactly
once in its fixture; `score` fails loudly otherwise.
