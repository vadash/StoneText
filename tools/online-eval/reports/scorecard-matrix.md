# Online prompt scorecard — attempts 1–3

Every truth marker is recorded. The acceptance gate is `PassesCap`; the ranking score is only a comparison scalar. A failed gate is not shippable regardless of the ranking.

- Attempt 1: old prompts, `7db233c`
- Attempt 2: broad audit, rejected, `467ac88` evidence
- Attempt 3: Stage 2 contracts only, kept, `102d6af`
- Full per-attempt scorecards: `attempt-1.scorecard.md`, `attempt-2.scorecard.md`, `attempt-3.scorecard.md`

## Gate and components

| Attempt | Exact / 26 | Fixed | Regressed | Baseline errors | Failed blocks | Speakers lost to N/U/UNK | Marker 40 | Gate 20 | Safety 15 | Regression 15 | Failed 10 | Ranking | Gate |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | :---: |
| 1 | 22 | 1 | 1 | 4 | 0 | 0 | 33.85 | 0 | 15 | 0 | 10 | 58.85 | FAIL |
| 2 | 21 | 2 | 3 | 4 | 1 | 2 | 32.31 | 0 | 0 | 0 | 0 | 32.31 | FAIL |
| 3 | 23 | 2 | 1 | 4 | 0 | 0 | 35.38 | 0 | 15 | 0 | 10 | 60.38 | FAIL |

Gate rule: `3 * regressed <= fixed`. Attempt 3 fails because `3 * 1 > 2`.

## All markers

`Baseline` is the pre-change run. `Result` is the marker outcome for that attempt.

| Run | # | Expected | Baseline | A1 | A1 result | A2 | A2 result | A3 | A3 result |
| --- | ---: | --- | --- | --- | --- | --- | --- | --- | --- |
| sky-pride-14 | 0 | N | Tian | Tian | still-wrong | N | fixed | N | fixed |
| sky-pride-14 | 1 | Tian | Tian | Tian | ok | Tian | ok | Tian | ok |
| sky-pride-14 | 2 | Tian | Tian | Tian | ok | Tian | ok | Tian | ok |
| sky-pride-14 | 3 | Grandpa | Grandpa | Grandpa | ok | Grandpa | ok | Grandpa | ok |
| metaworld-1 | 0 | N | Lana Zacanissian | N | fixed | N | fixed | N | fixed |
| metaworld-1 | 1 | Lana Zacanissian | Lana Zacanissian | Lana Zacanissian | ok | U | regressed | Lana Zacanissian | ok |
| metaworld-1 | 2 | Doctor Mills | Doctor Mills | Doctor Mills | ok | Doctor Mills | ok | Doctor Mills | ok |
| metaworld-1 | 3 | Doctor Mills | Nurse Bessey | Nurse Bessey | still-wrong | Nurse Bessey | still-wrong | Nurse Bessey | still-wrong |
| villain-12 | 0 | UNKEYED | UNKEYED | UNKEYED | ok | UNKEYED | ok | UNKEYED | ok |
| villain-12 | 1 | Caesar | Caesar | Caesar | ok | Caesar | ok | Caesar | ok |
| princess-void-4-26 | 0 | Sykora | Sykora | Sykora | ok | Sykora | ok | Sykora | ok |
| princess-void-4-26 | 1 | Narika | Narika | Narika | ok | Narika | ok | Narika | ok |
| princess-void-4-26 | 2 | Grant | Grant | Grant | ok | Grant | ok | Grant | ok |
| princess-void-4-37 | 0 | UNKEYED | UNKEYED | UNKEYED | ok | UNKEYED | ok | UNKEYED | ok |
| princess-void-4-37 | 1 | Sykora | Sykora | Sykora | ok | Sykora | ok | Sykora | ok |
| princess-void-4-37 | 2 | Grant Hyde | Grant Hyde | Grant Hyde | ok | Grant Hyde | ok | Grant Hyde | ok |
| princess-void-4-37 | 3 | Brother Tymar of Indrik | Brother Tymar of Indrik | Brother Tymar of Indrik | ok | U | regressed | Brother Tymar of Indrik | ok |
| sky-pride-22-23 | 0 | Fan | Fan | Fan | ok | Fan | ok | Fan | ok |
| sky-pride-22-23 | 1 | Tian | Tian | Tian | ok | Tian | ok | Tian | ok |
| sky-pride-22-23 | 2 | Su | Su | Su | ok | Su | ok | Su | ok |
| hundred-reigns-252 | 0 | Magda | Magda | Magda | ok | Magda | ok | Magda | ok |
| hundred-reigns-252 | 1 | Simon | Simon | Simon | ok | Simon | ok | Simon | ok |
| hundred-reigns-252 | 2 | Jym | Jym | Coil | regressed | Coil | regressed | Coil | regressed |
| wave-1-12 | 0 | UNKEYED | UNKEYED | UNKEYED | ok | UNKEYED | ok | UNKEYED | ok |
| wave-1-12 | 1 | UNKEYED | UNKEYED | UNKEYED | ok | UNKEYED | ok | UNKEYED | ok |
| wave-1-12 | 2 | N | John Rue | John Rue | still-wrong | John Rue | still-wrong | John Rue | still-wrong |

## Stable failures

- `metaworld-1` marker 3: Doctor Mills resolves to Nurse Bessey in all three attempts.
- `hundred-reigns-252` marker 2: Jym resolves to Coil in all three attempts.
- `wave-1-12` marker 2: the scare-quote narration resolves to John Rue, not N, in all three attempts.

Attempt 2 is rejected because it turned Lana and Brother Tymar into U and produced one failed block. Attempt 3 keeps the Stage 2 fixes but does not solve the three stable failures above.
