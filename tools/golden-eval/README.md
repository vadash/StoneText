# Golden online eval

This replaces the old sampled-marker eval. The truth is the golden
keyed-line dataset: 11 runs, 902 keyed lines, 100% coverage. Each label was adjudicated by a
separate LLM worker from the fixture source, using the candidate capture only as a hint.

## Score

```powershell
python tools/golden-eval/score.py `
  --capture tools/golden-eval/captures/my-run `
  --golden tools/golden-eval/golden `
  --report tools/golden-eval/reports/my-run.json `
  --markdown tools/golden-eval/reports/my-run.md
```

The scorer resolves each golden label to the captured character span, unknown span, or N.
It reports exact keyed-line accuracy, speaker accuracy, N accuracy, U accuracy, per-run
coverage, every label, and every confusion pair. A run below `--min-coverage` (default 50%)
fails the coverage gate.

## Baseline

`golden/` is the fixed truth. Do not replace it with model output: that would score
self-agreement instead of accuracy. A baseline is the committed prompt plus a fresh
three-capture run scored against `golden/`.

Current baseline: `9557115` (universal Stage 1 prompt, Pass 7), three fresh captures,
100% coverage, zero failed blocks.

| Metric | Correct | Total | Score |
| --- | ---: | ---: | ---: |
| exact keyed line | 2271 | 2706 | 83.92% |
| speaker | 2079 | 2358 | 88.17% |
| N | 192 | 345 | 55.65% |
| U | 0 | 3 | 0.00% |
| coverage | 2706 | 2706 | 100.00% |

Run spread: exact 83.59-84.37%, speaker 88.04-88.30%, N 53.91-59.13%. To compare a
change, capture three fresh runs and compare the aggregate and spread. Keep `golden/`
fixed; update this section only when a new prompt becomes the reference.

## Golden format

`golden/<run>.json`:

```json
{
  "run": "sky-pride-14",
  "canon": { "Tian Zihao": "Tian" },
  "labels": [
    {
      "fixture": "sky-pride/14-dressing-human.json",
      "spineIndex": 0,
      "charStart": 149,
      "charEnd": 230,
      "text": "“Really, Grandpa. Why do we keep getting attacked? Even the rabbits attacked us.”",
      "expected": "Tian",
      "confidence": "high",
      "why": "Tian asks Grandpa."
    }
  ]
}
```

Every label must match a keyed record in the capture exactly. `expected` is a canonical
character name, `N`, or `U`. `canon` maps source names and aliases to the candidate display
name.

## Capture

The capture project is the only C# part. It writes the same run JSON shape the scorer reads.

```powershell
dotnet run --project tools/golden-eval/capture -c Debug -- capture `
  --out tools/golden-eval/captures/attempt-N `
  --env-dir <directory-with-.env> `
  --concurrency 4
```

`--env-dir` defaults to the current directory. The `.env` file is JSONL and must never be
committed.

## Helper

`helpers/extract_keyed.py --run <run>` prints a template with every keyed line, its fixture
offsets, surrounding source text, and the candidate assignment. Fill `expected` for at least
50% of the lines, then save it under `golden/`.
