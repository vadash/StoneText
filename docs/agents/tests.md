# Tests

The default tier is the one that runs in `Invoke-Checks.ps1 -Mode Verify`. Get a change proven there; reach for the slow tier only when the code you touched is what makes the slow tier slow.

## Two tiers

| Tier | Filter | Holds | Cost |
| --- | --- | --- | --- |
| Fast (default) | `Tier!=Slow` | the workflow seam, the scripted-transport matrix, pure units, real files and real work trees, and fixture workers and providers that run through the pinned embeddable interpreter | fits inside the ~60 s Verify run |
| Slow | `Tier=Slow` | the proofs that need a production artifact or minutes: the real worker bootstrap and stdio handshake, job ownership and kill with orphan reaping, the production Edge worker, real FFmpeg encode and decode, and the real import process | 8 files, minutes-scale |

Declare slow with `[Trait("Tier", "Slow")]` on the class or method. That trait is the only one in the suite; there is no other category to filter on. The trait marks the production artifact or the minutes, not the mere fact of a child process: a fixture worker or provider driven through the pinned embeddable interpreter is `Tier!=Slow`.

Run the slow tier when you change process lifetime, worker bootstrap, worker-runtime launch arguments, FFmpeg invocation, or the real-import path. Run it with `build/Invoke-Checks.ps1 -Mode Verify -Slow`, never ad hoc — the harness supplies `STONETEXT_FFMPEG_DIR` and the fixture staging the slow tests expect.

## The seam

Test through `BookWorkflow`: import and inclusion, review, casting, conversion, resume and discard, export, finalization, cleanup. That is where a user-visible rule lives, so that is where its test belongs.

The deliberate exception is a contract the workflow cannot prove: the real worker bootstrap and stdio handshake, job-object ownership and kill, the production Edge worker, real FFmpeg encoding, native audio measurement, and the real-import process get their own file — and the slow trait when the production artifact or the minutes require it. Keep that list short; a new exception earns its place by naming what the workflow seam cannot observe.

Do not add a pass-through interface so a test can call a private step. If a rule is only observable past the seam, the module is the wrong shape — say so rather than adding a seam for one test.

## Which layer owns which rule

A rule is proven by exactly one layer, and a new rule goes to the layer that can see it ([ADR-0002](../adr/0002-prove-each-rule-once.md)).

- A seam test owns logic, state transitions, and invariants over real files, and process lifetime against the job object: assigning, closing, and killing a worker it owns.
- A smoke scenario owns only what a seam cannot see: the real WPF surface, UIA reachability, the published application's own process tree, and a real bundled binary.
- A verdict is a pure function over recorded evidence.

A smoke criterion that restates a seam assertion is a defect in the smoke, not extra safety.

## Adapters you get for free

- `ScriptedWorkerTransport` (`Infrastructure/`) satisfies the worker-client transport seam in-process: script malformed responses, version mismatches, EOF, out-of-order correlation, and cancel failures with no interpreter spawn. `Tier!=Slow`.
- `AnalysisFixtures.FixtureAnalyze` (`Analysis/AnalysisFixtures.cs`) feeds canned BookNLP output from `tests/fixtures/analysis/booknlp_output*` through the analysis seam, so review, merge, and casting tests never run NLP.
- Scripted synthesis outcomes over real work trees drive every conversion, resume, export, and finalization rule deterministically.
- `Fixtures/EpubBuilder.cs` writes small deterministic EPUB zips for tests; the committed set under `tests/fixtures/epub/` is written by `Fixtures/EpubFixtureSet.cs` through that same builder, so one builder serves the suite and the committed set ([#47](https://github.com/vadash/StoneText/issues/47)).

## What a permanent test asserts

Observable outcomes: output content and order, user-visible state and failure text that a criterion names, boundaries, invariants, precedence, and protected data. A fixture that reproduces the source text must reproduce it exactly; a resume test must prove the untouched bytes and write time rather than "the file exists".

Keep out of the suite: helper structure, copied fields, forwarding and mock echoes, source text, task-count implementation, and bare non-throw or non-empty assertions. Incidental wording and defaults are not pinned either — a test that re-asserts a settled sentence breaks on the next legitimate copy change and proves nothing.

A bug fix earns a regression test that goes red on the bug: reproduce first, then fix. Throwaway scripts are fine for a probe that must contact a live service; never promote one into a flaky permanent test.

Determinism is the bar: fixed inputs, no wall-clock dependence, no shared state between tests, safe in the full suite in any order.
