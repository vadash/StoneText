# StoneText

An audiobook app: C# WPF on .NET 10, with pinned CPython workers for BookNLP and Edge TTS. [CONTEXT.md](CONTEXT.md) holds the vocabulary; it is not required before a code edit.

## Containment

Every agent-created build, test, research, and prototype artifact goes under `.work/`. It is the single build and probe location, git-ignored, and it has three roots: `.work/cache` survives a clear, `.work/scratch` is disposable, and `.work/portable` holds the assembled portable bundle — throwaway, deleted with the scratch root on a clear, regenerated rather than edited. Only `build/Invoke-Portable.ps1` rebuilds it, from the release that `-Mode Publish -Manual` stages; publishing alone never assembles it.

Every entry point loads `build/BuildHarness.ps1`, which redirects the tool caches, homes, and temp into those roots before any child runs and gives each entry point its own temp directory. Run entry points through it; do not set cache or temp paths by hand, and do not install a global tool, change a global toolchain default, or build outside the repository to work around a missing one. A tool that cannot stay contained is a prerequisite to report, not an exception to make.

Clear with `build/Invoke-Check.ps1 -Clear` (cache kept) or `build/Invoke-Check.ps1 -Clear -Force` (cache too, after printing what a rebuild re-downloads). Both delete with one `robocopy /MIR` pass, and both delete `.work/portable`.

## Deadlines

Every agent-started run and every subprocess it spawns starts with a finite positive hard wall-clock deadline, enforced by the tool's timeout plus a whole-tree terminate and reap on expiry. Never launch with an unbounded wait or a runner that cannot enforce the deadline; if enforcement is impossible, stop before launch and report the prerequisite.

Expiry is a named failure, never completion and never partial success. A rerun with a longer deadline is a deliberate, stated choice.

## Focus

Start every test, build, and smoke run from a background or hidden console, so nothing steals focus from the user's active window. UI work runs on a separate Windows desktop or as a never-activating background process; only a step that genuinely needs the interactive desktop's render pipeline or OS file picker may show a window there, launched background and never activated, and the run fails if any smoke process ends up owning the user's foreground window.

Every run finishes inside 10 minutes wall clock; aim for 5. Keep only the most important end-to-end proofs in routine loops. A live-service scenario (Edge catalog, Edge synthesis, BookNLP big-model analysis) is once-and-done: it is not re-run unless the code it exercises changed.

## Verification lanes

Three entry points, three jobs. Details: [build](docs/agents/build.md), [tests](docs/agents/tests.md), [smoke](docs/agents/smoke.md).

- **Fast lane, the default and the pre-push gate.** `build/Invoke-Fast.ps1` runs one Debug build and the `Tier!=Slow` test tier with `--no-build`, inside one fixed 180 s budget; expiry is a named failure, never a pass. It skips formatting, PSSA, source size, the line-count report, and every self-test, and it needs a tree that `build/Invoke-Build.ps1` already bootstrapped.
- **Done means `build/Invoke-Checks.ps1 -Mode Verify`.** It runs the named self-tests, the build, `dotnet format`, PowerShell format and lint, the source-size gate, the fast tier, and the line-count report.
- **The slow tier closes a big ticket.** Add `-Slow -EndOfBigTicket` to Verify only at the end of a big ticket, when you changed process lifetime, worker bootstrap, worker-runtime launch arguments, FFmpeg invocation, or the real-import path; `-Slow` without `-EndOfBigTicket` is refused by name.
- **One release path: `build/Invoke-Checks.ps1 -Mode Publish -Manual`.** Publish without `-Manual` is refused by name. Verify, the pre-push fast lane, and smoke never publish.

Tests alone do not prove a UI surface — a claim about the app, provider availability and the selected device mode included, is earned by a smoke run. Smoke is neither lane: it drives the published application, so it needs a release that only `-Mode Publish -Manual` produces, and it refuses a missing one by name.

A pre-commit hook runs on every commit once `build/tools/Set-GitHooks.ps1` has been run in the clone: it formats and lints staged PowerShell, refuses an oversized staged blob, and never builds. The same script installs a pre-push hook that runs the fast lane only. Verify is still the full gate, because a clone that skips the install has no hook.

Each rule is proven once, by the layer that can see it ([ADR-0002](docs/adr/0002-prove-each-rule-once.md)); delete a proof when you cannot name a plausible consumer-visible bug it alone catches. The verification-to-product line ratio is printed, never enforced, because a gate on a ratio buys tests written to pass a gate.

## Helper surface

The custom-voice helper ships lightly tested: unit coverage for slicing, normalization, and package merge only. No UI-simulation or full end-to-end proofs for helper flows; helper failures surface as in-window lines, never dialogs.

## C# style

Read [DESIGN.md](DESIGN.md) before any UI or XAML edit: it owns the palette, type scale, control styles, and the visual rules an agent must not re-invent.

Read [docs/code-style.md](docs/code-style.md) before editing C#. Two rules bind every change: no `//` comment inside a multi-line expression body, argument list, or literal (`dotnet format` reports a phantom `WHITESPACE` error for it that no re-indent fixes), and LF line endings everywhere.

A C# file is split at 750 lines: a `partial` part when the members are another skin over one state bag, a real type when the members are independent, a parent plus listed parts for PowerShell. A part that crosses 750 splits again. The gate is `build/checks/SourceSize.ps1` — warn past 750, fail past the language's error threshold ([code-style.md](docs/code-style.md#size-not-style)).

## Dependency injection

Accept collaborators in constructors at real seams (`ApplicationFolder`, `IPreviewPlayer`, `ITtsProvider`); keep pure modules (`SafeStem`, `NamingPlan`, `OutputPolicy`) dependency-free. Never read ambient state (`AppContext.BaseDirectory`, `Dispatcher.CurrentDispatcher`) inside a module, and never add a DI container: compose once at the root (`AppBootstrap` / `App.OnStartup`) with an explicit dependency record.

## Resolved failures

[docs/history.md](docs/history.md) indexes every failure that is already guarded, names the guard, and records the constraints a test cannot state. Read the entry whose guard you are about to touch; do not re-debug any of them.

## Skills

Track issues and specs in GitHub Issues — read [issue-tracker](docs/agents/issue-tracker.md) before a ticket operation. Use the five default triage labels — read [triage-labels](docs/agents/triage-labels.md) before triage. Use single-context domain docs — read [domain](docs/agents/domain.md) before codebase exploration, and keep the glossary and ADRs current as decisions land.
