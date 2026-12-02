# Golden online eval

This replaces the old sampled-marker eval. The truth is the golden
keyed-line dataset: 11 runs, 902 keyed lines, 100% coverage. Each label was adjudicated by a
separate LLM worker from the fixture source, using the candidate capture only as a hint.

## Score

```powershell
python tools/golden-eval/score.py `
  --capture tools/golden-eval/captures/attempt-3 `
  --golden tools/golden-eval/golden `
  --report tools/golden-eval/reports/attempt-3.json `
  --markdown tools/golden-eval/reports/attempt-3.md
```

The scorer resolves each golden label to the captured character span, unknown span, or N.
It reports exact keyed-line accuracy, speaker accuracy, N accuracy, U accuracy, per-run
coverage, every label, and every confusion pair. A run below `--min-coverage` (default 50%)
fails the coverage gate.

Current result for `attempt-3`:

| Metric | Correct | Total | Score |
| --- | ---: | ---: | ---: |
| exact keyed line | 759 | 902 | 84.15% |
| speaker | 731 | 786 | 93.00% |
| N | 28 | 115 | 24.35% |
| U | 0 | 1 | 0.00% |
| coverage | 902 | 902 | 100.00% |

The dominant error is N: 44 N lines in `wave-1-12` resolve to John Rue, 24 in
`metaworld-17-19` resolve to Eppie, and six more resolve to U. The old 26 markers had 22/22
agreement and hid this.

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
