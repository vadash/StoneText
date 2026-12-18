# Tests

`build/Invoke-Test.ps1` is the test lane. It builds the solution once in Debug, then runs the default tier against that build with `--no-build`, so the single build is the build for the whole run. It never downloads and never assembles: it needs a cache that `build/Invoke-Fetch.ps1` already materialized, and it points `STONETEXT_FFMPEG_DIR` at `.work/cache/vendor/ffmpeg/bin`.

```powershell
pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Test.ps1
pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Test.ps1 -Slow
```

A fresh clone runs `build/Invoke-Fetch.ps1` once before its first test run. A change is proven by the default tier; reach for `-Slow` only when the code you touched is what makes the slow tier slow.

A green fast-tier run is cached in `.work/cache/test-cache.json`, keyed by the exact tree (a throwaway-index `write-tree` of the worktree, uncommitted changes included), the effective filter, the FFmpeg binary hash, the cache generation stamp, the `.env` hash, and the SDK version. A repeat run on an unchanged tree prints the cached pass instead of rebuilding. Failures are never cached, `-Slow` never reads or writes the cache (its bundle state lives outside the tree), entries older than seven days are pruned on write, and `-NoCache` bypasses it. A corrupt cache file degrades to a normal run.

## -Filter

Narrow a run with `-Filter '<vstest expression>'`, e.g. a Conversion-only run:

```powershell
pwsh -NoProfile -NonInteractive -ExecutionPolicy Bypass -File build/Invoke-Test.ps1 -Filter 'FullyQualifiedName~Conversion'
```

Without `-Slow` the filter narrows the default tier (`(<Filter>)&(Tier!=Slow)`); with `-Slow` it narrows the full suite, so `-Slow` still means every test unless `-Filter` narrows it.

## Two tiers

| Tier | Filter | Holds | Cost |
| --- | --- | --- | --- |
| Fast (default) | `Tier!=Slow` | the workflow seam, the scripted-transport matrix, pure units, real files and real work trees, and fixture workers and providers that run through the pinned embeddable interpreter | seconds to a couple of minutes |
| Slow | `Tier=Slow` | the proofs that need a production artifact or minutes: the real worker bootstrap and stdio handshake, job ownership and kill with orphan reaping, the production Edge worker, real FFmpeg encode and decode, and the real import process | minutes-scale |

Declare slow with `[Trait("Tier", "Slow")]` on the class or method; it is the only trait in the suite. It marks the production artifact or the minutes, not the mere fact of a child process: a fixture worker or provider driven through the pinned embeddable interpreter is `Tier!=Slow`.

Run `-Slow` to close a big ticket, not ad hoc, when you change process lifetime, worker bootstrap, worker-runtime launch arguments, FFmpeg invocation, or the real-import path. It runs every test, fast and slow together, and needs the same fetched cache the default tier uses.

## The git hooks

`build/tools/Set-GitHooks.ps1` installs two hooks sharing one LF scan (`build/git-hooks/LfScan.ps1`, generated; do not edit the generated files). Pre-commit scans the worktree bytes of staged paths only and rejects CRLF there, so an editor that writes CRLF on Windows is caught by the commit that stages the file. Pre-push scans the whole tracked worktree as a backstop (it also catches a file committed with `--no-verify`), then checks `.work/portable/.state/StoneText-win-x64.ready` and exits 0 with `no portable bundle; skipping tests` when that marker is absent; when the marker exists it runs `build/Invoke-Test.ps1` and propagates the result as the hook's exit code. The hooks are a convenience; run the test entry directly when you want the proof. The shims resolve `pwsh` from PATH then the standard install location (git clients can inherit a stale PATH): a machine without PowerShell 7 skips loudly (exit 0 with a reason) instead of blocking the commit or push.

## The seam

Test through `BookWorkflow`: import and inclusion, review, casting, conversion, resume and discard, export, finalization, cleanup. That is where a user-visible rule lives, so that is where its test belongs.

The deliberate exception is a contract the workflow cannot prove — the slow tier's production-artifact proofs plus native audio measurement — in its own file. Keep that list short; a new exception earns its place by naming what the workflow seam cannot observe.

Do not add a pass-through interface so a test can call a private step. If a rule is only observable past the seam, the module is the wrong shape — say so rather than adding a seam for one test.

## Which layer owns which rule

- A seam test owns logic, state transitions, and invariants over real files, and process lifetime against the job object: assigning, closing, and killing a worker it owns.
- A smoke scenario owns only what a seam cannot see: the real WPF surface, UIA reachability, the published application's own process tree, and a real bundled binary.
- A verdict is a pure function over recorded evidence.

A smoke criterion that restates a seam assertion is a defect in the smoke, not extra safety.

Test helpers call the seam under test, never mirror its logic locally — a mirror passes while disagreeing with the seam.

## Adapters you get for free

- `ScriptedWorkerTransport` (`Infrastructure/`) satisfies the worker-client transport seam in-process: script malformed responses, version mismatches, EOF, out-of-order correlation, and cancel failures with no interpreter spawn. `Tier!=Slow`.
- `AnalysisFixtures.FixtureAnalyze` (`Analysis/AnalysisFixtures.cs`) feeds canned BookNLP output from `tests/fixtures/analysis/booknlp_output*` through the analysis seam, so review, merge, and casting tests never run NLP.
- Scripted synthesis outcomes over real work trees drive every conversion, resume, export, and finalization rule deterministically.
- `Fixtures/EpubBuilder.cs` writes small deterministic EPUB zips for tests; the committed set under `tests/fixtures/epub/` is written by `Fixtures/EpubFixtureSet.cs` through that same builder, so one builder serves the suite and the committed set ([#47](https://github.com/vadash/StoneText/issues/47)).

## What a permanent test asserts

Observable outcomes: output content and order, user-visible state and failure text that a criterion names, boundaries, invariants, precedence, and protected data. A fixture that reproduces the source text must reproduce it exactly; a resume test must prove the untouched bytes and write time rather than "the file exists".

Keep out of the suite: helper structure, copied fields, forwarding and mock echoes, source text, task-count implementation, and bare non-throw or non-empty assertions. Incidental wording and defaults are not pinned either — a test that re-asserts a settled sentence breaks on the next legitimate copy change and proves nothing.

A bug fix earns a regression test that goes red on the bug: reproduce first, then fix. A throwaway script may probe a live service; never promote one into a flaky permanent test.

Determinism is the bar: fixed inputs, no wall-clock dependence, no shared state between tests, safe in the full suite in any order.
