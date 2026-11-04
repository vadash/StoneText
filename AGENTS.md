# StoneText

An audiobook app: C# WPF on .NET 10, with pinned CPython workers for BookNLP and Edge TTS. [CONTEXT.md](CONTEXT.md) holds the vocabulary; it is not required before a code edit.

## Containment

Every agent-created build, test, research, and prototype artifact goes under `.work/`. It is the single build and probe location, git-ignored, and it has three roots: `.work/cache` survives a clear, `.work/scratch` is disposable, and `.work/portable` holds the assembled portable bundle — throwaway, deleted with the scratch root on a clear, regenerated rather than edited. Only `build/Invoke-Portable.ps1` rebuilds it, from the release that `-Mode Publish` stages; publishing alone never assembles it.

Every entry point loads `build/BuildHarness.ps1`, which redirects the tool caches, homes, and temp into those roots before any child runs and gives each entry point its own temp directory. Run entry points through it; do not set cache or temp paths by hand, and do not install a global tool, change a global toolchain default, or build outside the repository to work around a missing one. A tool that cannot stay contained is a prerequisite to report, not an exception to make.

Clear with `build/Clear-Work.ps1` (cache kept) or `build/Clear-Work.ps1 -Force` (cache too, after printing what a rebuild re-downloads). Both delete with one `robocopy /MIR` pass, and both delete `.work/portable`.

## Deadlines

Every agent-started run and every subprocess it spawns starts with a finite positive hard wall-clock deadline, enforced by the tool's timeout plus a whole-tree terminate and reap on expiry. Never launch with an unbounded wait or a runner that cannot enforce the deadline; if enforcement is impossible, stop before launch and report the prerequisite.

Expiry is a named failure, never completion and never partial success. A rerun with a longer deadline is a deliberate, stated choice.

## Focus

Start every test, build, and smoke run from a background or hidden console, so nothing steals focus from the user's active window. UI work runs on a separate Windows desktop or as a never-activating background process; only a step that genuinely needs the interactive desktop's render pipeline or OS file picker may show a window there, launched background and never activated, and the run fails if any smoke process ends up owning the user's foreground window.

Every run finishes inside 10 minutes wall clock; aim for 5. Keep only the most important end-to-end proofs in routine loops. A live-service scenario (Edge catalog, Edge synthesis, BookNLP big-model analysis) is once-and-done: it is not re-run unless the code it exercises changed.

## Verification

Run `build/Invoke-Checks.ps1 -Mode Verify` before calling work done; add `-Slow` when you changed process lifetime, worker bootstrap, or worker-runtime launch code. Tests alone do not prove a UI surface — a claim about the app, provider availability and the selected device mode included, is earned by a smoke run. Details: [build](docs/agents/build.md), [tests](docs/agents/tests.md), [smoke](docs/agents/smoke.md).

A pre-commit hook exists and runs on every commit once `build/tools/Set-GitHooks.ps1` has been run in the clone: it formats and lints staged PowerShell, refuses an oversized staged blob, and never builds, so Verify is still the full gate.

Each rule is proven once, by the layer that can see it ([ADR-0002](docs/adr/0002-prove-each-rule-once.md)); delete a proof when you cannot name a plausible consumer-visible bug it alone catches. The verification-to-product line ratio is printed, never enforced, because a gate on a ratio buys tests written to pass a gate.

## C# style

Read [DESIGN.md](DESIGN.md) before any UI or XAML edit: it owns the palette, type scale, control styles, and the visual rules an agent must not re-invent.

Read [docs/code-style.md](docs/code-style.md) before editing C#. Two rules bind every change: no `//` comment inside a multi-line expression body, argument list, or literal (`dotnet format` reports a phantom `WHITESPACE` error for it that no re-indent fixes), and LF line endings everywhere.

A C# file is split at 500 lines: a `partial` part when the members are another skin over one state bag, a real type when the members are independent, a parent plus listed parts for PowerShell. A part that crosses 500 splits again. The gate is `build/checks/SourceSize.ps1` — warn past 500, fail past the language's error threshold ([code-style.md](docs/code-style.md#size-not-style)).

## Dependency injection

Accept collaborators in constructors at real seams (`ApplicationFolder`, `IPreviewPlayer`, `ITtsProvider`); keep pure modules (`SafeStem`, `NamingPlan`, `OutputPolicy`) dependency-free. Never read ambient state (`AppContext.BaseDirectory`, `Dispatcher.CurrentDispatcher`) inside a module, and never add a DI container: compose once at the root (`AppBootstrap` / `App.OnStartup`) with an explicit dependency record.

## Resolved failures

[docs/history.md](docs/history.md) indexes every failure that is already guarded, names the guard, and records the constraints a test cannot state. Read the entry whose guard you are about to touch; do not re-debug any of them.

## Skills

Track issues and specs in GitHub Issues — read [issue-tracker](docs/agents/issue-tracker.md) before a ticket operation. Use the five default triage labels — read [triage-labels](docs/agents/triage-labels.md) before triage. Use single-context domain docs — read [domain](docs/agents/domain.md) before codebase exploration, and keep the glossary and ADRs current as decisions land.
