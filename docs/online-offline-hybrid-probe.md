# Offline-evidence-for-online probe: all six ideas tested live

Date: 2026-11-26. Book: `01_Wisher_Beware - TEST.epub` (13 chapters, 230,592 chars Calibre TXT).
Question: does BookNLP offline evidence improve the online (LLM) attribution pipeline?
Verdict: no idea helped; two harmed directionally; one parked; three neutral-within-noise.
No production code was changed. Raw probe material is gitignored under
`.work/scratch/online-probe/` and `.work/scratch/offline-e2a-probe/`; only this report is committed.

## Background

The offline comparison (same book) ended in a deterministic tie: StoneText
`entity,coref,quote` vs E2A `entity,quote,supersense,event,coref` agree 827/827 quotes
with 100% cluster agreement once the input is the same Calibre TXT. Attribution
differences live only in the online pipeline now, so six offline-to-online ideas were
proposed (idea numbers from that session):

1. Quote-exact assign units (assign per BookNLP quote, not per regex sentence).
2. Per-sentence dialogue flag from exact quote overlap (replace the paragraph-level
   quote-char heuristic in `SentenceSplitter.HasQuoteOverlap`).
3. Speaker priors (BookNLP cluster + mention evidence) as advisory context in the
   single assign pass.
4. Roster seeding: BookNLP proper-name inventory as extract hints; skip extract on
   quote-free blocks.
5. Quote-aware block edges (cut/pad blocks at quote gaps).
6. Ambiguity flag: mention-less BookNLP clusters bias assign toward Unknown.

## Method

### Harness

`.work/scratch/online-probe/` (gitignored) holds a dotnet console app referencing
`src/StoneText.App`. Modes:

| Mode | What it runs |
|---|---|
| `p1` | Unmodified `OnlineAnalysisRunner.AnalyzeAsync` (production code path). |
| `replica` | Probe-local replica of the runner (extract/parse/cull/merge/dedupe/assign/group) with hooks. |
| `measure` | No LLM: sentence/block counts, heuristic vs exact dialogue rate, block edges inside quotes. |
| `v_skip` | Replica, assignable = exact BookNLP overlap (idea 2). |
| `v_units` | Assign units are exact offline quote spans; narration rides as unassignable context (idea 1). |
| `v_seed` | Replica, extract prompt + BookNLP name hints (idea 4). |
| `v_edges` | Parked, never run (see P0). |
| `v_priors` | Replica, assign transport appends per-key cluster evidence (idea 3). |
| `v_ambig` | Replica, assign transport appends unresolved-speaker advisories (idea 6). |

Key mechanism for ideas 3/6: `AssignStage.AssignBlockAsync` accepts a custom
`transport`, and sentence keys are visible in the numbered-paragraph prompt lines
(`[key] sentence`), so the probe matches keys back to units by text and appends one
advisory user message. No prompt files were touched; all variant logic is probe-local.

Known replica deviations from production (calibration target, not hidden):

- Own 1-char roster codes (`A..Z,AA..`) instead of the shuffled base36 map
  (`OnlineAttribution.NameToCode` is internal; codes are arbitrary labels either way).
- No `ExtractOutput` identity (`OnlineCharacter.ExtractOutput` is internal init);
  the merge link gate treats every probe entry as its own output, so the probe may
  link slightly more aggressively than production.
- `NameBlocklist` sets copied into the probe (version-pinned to this tree in code).

### Key allocation and parallelism

19 entries (`nvidia-01..19`, unlimited quota) in the local `.env` (never committed,
never logged). Each probe dir got its own 2-line `.env` subset, copied silently by
the harness: p1 `0,2`, replica `2,2`, v_skip `4,2`, v_units `6,2`, v_seed `8,2`,
v_priors `10,2`, v_ambig `12,2`. Extract cap 4; assign is single-flight by design.
Seven live runs fanned out in parallel; each finished in 330–437 s wall.

### Calibration and judging protocol

- Calibration: `replica` vs `p1` quote-level agreement = the combined
  replica-deviation + LLM-noise floor. Variants (replica-based) beat `p1` only
  beyond that floor.
- Quote-level mapping: every online span votes for each overlapping offline quote
  (827). Sentence granularity differs per mode, so quotes are the common unit.
- Blind judging: one shared stratified sample, 53 quotes (~5%/chapter, min 3),
  seed 20261127. The judge (me) named each quote's speaker from context only; run
  votes were hidden until scoring. Answer key at
  `.work/scratch/online-probe/judge-answers.json` (5 quotes carry 2 acceptable
  answers where the text is genuinely ambiguous). Scoring is normalized-name match
  against the accepted set; pairwise exact McNemar vs `p1`.

## P0: free offline simulation (no LLM)

`measure` on all 13 chapters:

| Measure | Value |
|---|---|
| Sentences | 3,185 |
| Heuristic-assignable (production) | 1,227 |
| Exact-dialogue (BookNLP overlap) | 798 |
| Implied skip rate | 0.7495 |
| Assign blocks | 13 |
| Block edges landing inside a quote | **0** |

Consequences, decided before spending tokens:

- Idea 5 parked: with 0/12 edges inside quotes on this book there is nothing to
  fix. Revisit only on dialogue-dense books if edge splits are ever observed.
- Idea 2 reframed: flagging alone changes no prompt bytes (unassignable sentences
  still ride as `(narration)` context lines) and no block/call counts, so the live
  `v_skip` tests correctness only, not cost. True token saving needs dropping
  non-dialogue from prompts, which was not built.

## Live runs

| Run | Wall s | Wire calls | Characters | Unknown spans |
|---|---|---:|---:|---:|
| p1 (baseline) | 356.6 | — (runner-direct) | 12 | 2,105 |
| replica | 361.5 | 34 | 10 | 2,062 |
| v_skip | 330.4 | 34 | 12 | 2,393 |
| v_units | 362.1 | 38 | 10 | 6 (quotes, not sentences) |
| v_seed | 436.9 | 34 | 11 | 2,128 |
| v_priors | 379.5 | 34 | 10 | 2,368 |
| v_ambig | 401.0 | 34 | 9 | 2,219 |

Note: unknown-span counts are sentence-level except `v_units` (quote-level: 6 of 827
quotes unattributed). `v_units` used 38 calls (quote-unit blocks pack differently).

## Calibration: the noise floor is the story

Quote-level agreement vs `p1` (827 quotes):

| Run | Agree | Rate |
|---|---|---:|
| replica | 518 | 0.626 |
| v_skip | 570 | 0.689 |
| v_seed | 563 | 0.681 |
| v_ambig | 560 | 0.677 |
| v_units | 454 | 0.549 |
| v_priors | 284 | 0.343 |

The unmodified replica agrees with production only 62.6% — LLM run-to-run variance
plus the two documented replica deviations. Concretely, `p1` splits the
protagonist's lines across `Erf` (346) and `Protagonist` (187) while `replica`
pools them as `Protagonist` (538); both read the same text. Any variant effect
smaller than this noise needs a judged sample to be visible at all, which is why
nothing below is claimed on agreement rates.

## Blind-judge scores (53 quotes)

| Run | Correct / 53 | Fixes vs p1 | Regressions vs p1 | Exact McNemar p |
|---|---:|---:|---:|---:|
| p1 | 44 | — | — | — |
| replica | 47 | 4 | 1 | 0.375 |
| v_skip | 46 | 4 | 2 | 0.688 |
| v_seed | 44 | 2 | 2 | 1.0 |
| v_units | 40 | 3 | 7 | 0.344 |
| v_priors | 37 | 4 | 11 | 0.119 |
| v_ambig | 36 | 3 | 11 | 0.057 |

The replica outscoring `p1` (47 vs 44) is pure noise and sets the bar: no variant
cleared it. Nothing reaches significance; `v_ambig` is closest (p = 0.057) in the
wrong direction.

## Per-idea verdicts

- Idea 1 (`v_units`, 40/53, net −4, p = 0.34): no gain. Quote-exact units do not
  transfer sentence-level context the assign prompt relies on, and unit repacking
  cost 4 extra calls. Dead as built.
- Idea 2 (`v_skip`, 46/53, net +2, p = 0.69): neutral-within-noise on correctness,
  zero cost effect (same 34 calls, same 13 blocks). The flag alone is cosmetic;
  keep only if a future variant drops non-dialogue from prompts and measures tokens.
- Idea 3 (`v_priors`, 37/53, net −7, p = 0.12): directional harm. Six judged
  regressions assign Irje/Domina/Sulla lines to a `She` roster entry (204
  passages); `She` exists in no other run. Whether the advisory or noise created
  `She`, priors did not prevent the failure they were built for, and the four
  fixes are all `Unknown→name` pickups any roster perturbation could produce.
  Do not pursue in this form.
- Idea 4 (`v_seed`, 44/53, net 0, p = 1.0): exactly neutral, slowest run
  (436.9 s). Name hints changed nothing measurable. Dead.
- Idea 5: parked by P0 (0 mid-quote edges). No run spent.
- Idea 6 (`v_ambig`, 36/53, net −8, p = 0.057): directional harm with a clean
  mechanism. The advisory works as designed — 5 clear quotes (`"Fell."`,
  `"Aeeeeeugh!"`, Sulla's `"As long as you won't waste my time…"`) flip to
  Unknown — but those suppressions are wrong: the surrounding text resolves them
  and `p1` got them right. Over-suppression plus 6 noise/confusion flips
  (Irje↔Erf swaps, `Domina→Sulla`). The Unknown-bias knob turns past correct
  attributions before it fixes ambiguous ones. Do not pursue.

P7 combination was skipped: no idea earned a slot (nothing beat the noise floor).

## ADR-0092 assessment

ADR-0092 rejected a post-hoc BookNLP→LLM correction stage (8 runs: corrected
nothing, removed good attributions). This probe tested the allowed alternative —
priors and advisories *inside* the single pass — and it also failed
(`v_priors` −7, `v_ambig` −8, mechanisms documented above). The rejection stands
and now covers both shapes on this evidence. The ADR's standing permission for
genuinely new proposals is unaffected, but the next proposal should not be
another advisory/prior flavor: the failure here is not prompt wording, it is that
offline clusters add no information the LLM does not already extract from text,
while the extra text actively misdirects it (over-suppression, pronoun roster
entries). A future case needs a different information channel (e.g. measured
token savings from prompt surgery, or cross-book character identity), not a
different hint format.

## Recommendations

1. Merge nothing. Close the hybrid line on this book.
2. If online cost ever matters: build the dropping (not flagging) variant of
   idea 2 and measure tokens, not accuracy — P0 says 75% of sentences carry no
   dialogue.
3. If a new book shows block edges splitting quotes (P0 counter = 0 here), revive
   idea 5 alone; it is the only idea whose premise is currently untested rather
   than refuted.
4. Keep the harness and protocol: shared stratified sample + blind answer key +
   exact McNemar separates variant signal from the ~35% LLM run-to-run noise that
   agreement rates alone cannot.

## Artifacts (gitignored, under `.work/`)

- Harness: `.work/scratch/online-probe/` (`Program.cs`, `Engine.cs`,
  `Evidence.cs`, `Probe.csproj`).
- Runs: `p1/`, `replica/`, `v_skip/`, `v_units/`, `v_seed/`, `v_priors/`,
  `v_ambig/` — each with `result.json`, `stats.json`, private 2-line `.env`.
- Analysis: `measure` output `p0/measure.json`, `quote-agreement.json`,
  `shared-sample.json`, `judge-answers.json`, `union-judge.json`,
  per-variant `samples-<run>.json`.
- Offline inputs reused: `.work/scratch/offline-e2a-probe/st-calibre/`.
