# StoneText

An audiobook app: C# WPF on .NET 10, with pinned CPython workers for BookNLP and Edge TTS. [GLOSSARY.md](GLOSSARY.md) holds the vocabulary; it is not required before a code edit.

## Containment

Every agent-created build, test, research, and prototype artifact goes under `.work/`. It is the single build and probe location, git-ignored, and it has three roots: `.work/cache` survives a new run, `.work/scratch` is MSBuild's `obj` and `bin` plus a per-entry-point temp directory, and `.work/portable` is the output — the assembled, published bundle. A full rebuild is deleting `.work`; there is no clear script. `build/Invoke-Assemble.ps1` owns `.work/portable` and regenerates it from the cache.
Ad-hoc artifacts are build artifacts too: write throwaway scripts, dumps, extracts, and probes under `.work/scratch/<topic>/`, never `/tmp`, `$TEMP`, or `$HOME`.
Every build entry point loads `build/BuildKit.ps1`, which redirects the tool caches, homes, and temp into those roots before any child runs and gives each entry point its own temp directory. Run entry points through it; do not set cache or temp paths by hand, and do not install a global tool, change a global toolchain default, or build outside the repository to work around a missing one. A tool that cannot stay contained is a prerequisite to report, not an exception to make.

## Deadlines

Every child a build script starts runs through `build/core/ProcessRunner.ps1` with a finite wall-clock deadline, kill-on-close job ownership, and a whole-tree terminate and reap on expiry. Never launch with an unbounded wait or a runner that cannot enforce the deadline; if enforcement is impossible, stop before launch and report the prerequisite.

Every run finishes inside 20 minutes, and the aim is 5 to 10. `build/Invoke-Fetch.ps1` is exempt from a run budget because a cold cache downloads gigabytes, but each of its downloads still carries a deadline. Expiry is a named failure (`ASSEMBLE EXPIRED`, for example), never completion and never partial success. A rerun with a longer deadline is a deliberate, stated choice.

## Focus

Start every test, build, and smoke run from a background or hidden console, so nothing steals focus from the user's active window. UI work runs on a separate Windows desktop or as a never-activating background process; only a step that genuinely needs the interactive desktop's render pipeline or OS file picker may show a window there, launched background and never activated, and the run fails if any smoke process ends up owning the user's foreground window.

Write experiment programs with the file tool and run them by path; cap inline `python -`/`powershell -c` at ~10 lines. A program worth re-running is a file.
Persist shared probe fixtures (chapter text, normalized analysis, harnesses) under `.work/scratch/<topic>/` across waves; clean only true disposables.

Keep only the most important end-to-end proofs in routine loops. A live-service scenario (Edge catalog, Edge synthesis, BookNLP big-model analysis) is once-and-done: it is not re-run unless the code it exercises changed.

## Verification lanes

Three build scripts and one test entry; details: [build](docs/agents/build.md), [tests](docs/agents/tests.md), [smoke](docs/agents/smoke.md).

- **`build/Invoke-Fetch.ps1` materializes the cache.** It downloads every pinned asset under `.work/cache` once, writes a `.ready` marker per unit, and skips a unit whose marker exists. It is the only build script that downloads, and `-Force` runs every unit again.
- **`build/Invoke-Assemble.ps1` builds the portable bundle.** It hardlinks the cache's worker runtime and model trees into `.work/portable/StoneText-<version>-win-x64`, copies the worker sources, FFmpeg, Phonon and the worker manifest in, creates an empty `data/`, and calls `build/Invoke-Publish.ps1`. An unchanged bundle skips the relink and only publishes.
- **`build/Invoke-Publish.ps1` publishes the app.** One `dotnet publish` writes the self-contained application into the assembled folder. Assemble always calls it, and it can run alone when only the app changed.
- **`build/Invoke-Test.ps1` runs the tests.** One Debug build, then the `Tier!=Slow` tier with `--no-build`; `-Slow` runs every test. It needs a fetched cache and never downloads or assembles.

Tests alone do not prove a UI surface — a claim about the app, provider availability and the selected device mode included, is earned by a smoke run. Smoke is neither lane: it drives the portable bundle that Assemble and Publish produced, and it never publishes.

`build/tools/Set-GitHooks.ps1` installs one hook, pre-push. When the assemble marker for the source version exists it runs `build/Invoke-Test.ps1`; otherwise it prints `no portable bundle; skipping tests` and exits 0. There is no pre-commit hook, no PowerShell formatter or analyzer gate, and no source-size or line-count gate. The hook is a convenience; run the test entry directly.

Each rule is proven once, by the layer that can see it ([ADR-0002](docs/adr/0002-prove-each-rule-once.md)); delete a proof when you cannot name a plausible consumer-visible bug it alone catches.

## Helper surface

The custom-voice helper ships lightly tested: unit coverage for slicing, normalization, and package merge only. No UI-simulation or full end-to-end proofs for helper flows; helper failures surface as in-window lines, never dialogs.

## C# style

Read [DESIGN.md](DESIGN.md) before any UI or XAML edit: it owns the palette, type scale, control styles, and the visual rules an agent must not re-invent.

Read [docs/code-style.md](docs/code-style.md) before editing C#. Two rules bind every change: no `//` comment inside a multi-line expression body, argument list, or literal (`dotnet format` reports a phantom `WHITESPACE` error for it that no re-indent fixes), and LF line endings everywhere.

A C# file is split at 750 lines: a `partial` part when the members are another skin over one state bag, a real type when the members are independent, a parent plus listed parts for PowerShell. A part that crosses 750 splits again. Past 750 is a review prompt, not a tool gate ([code-style.md](docs/code-style.md#size-not-style)).

## Dependency injection

Accept collaborators in constructors at real seams (`ApplicationFolder`, `IPreviewPlayer`, `ITtsProvider`); keep pure modules (`SafeStem`, `NamingPlan`, `OutputPolicy`) dependency-free. Never read ambient state (`AppContext.BaseDirectory`, `Dispatcher.CurrentDispatcher`) inside a module, and never add a DI container: compose once at the root (`AppBootstrap` / `App.OnStartup`) with an explicit dependency record.

## Resolved failures

Each failure lives where its guard lives: the module comment states the constraint, the test pins the regression, the ADR records the trade-off a future reader would re-litigate, and the agent doc owns the lane's durable rules. Read the guard you are about to touch; do not re-debug it.

## Skills

Track issues and specs in GitHub Issues — read [issue-tracker](docs/agents/issue-tracker.md) before a ticket operation. Use the five default triage labels — read [triage-labels](docs/agents/triage-labels.md) before triage. Use single-context domain docs — read [domain](docs/agents/domain.md) before codebase exploration, and keep the glossary and ADRs current as decisions land.
